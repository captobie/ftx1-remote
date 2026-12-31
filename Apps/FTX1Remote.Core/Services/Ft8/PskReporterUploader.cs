using System.Net;
using System.Net.Sockets;
using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services.Ft8;

public sealed class PskReporterOptions
{
    public required Ft8Settings Settings { get; init; }
    /// After each change to <see cref="Settings"/>.
    public required Action SaveSettings { get; init; }
    /// The operator's own callsign and grid square.
    public required Func<(string Callsign, string Grid)> Station { get; init; }
    /// This program's name and version, which PSK Reporter shows.
    public required string Software { get; init; }
    /// Where to; the tests have a receiver of their own.
    public string Host { get; set; } = PskReporterPacket.Host;
    public int Port { get; set; } = PskReporterPacket.Port;
}

/// Uploads the FT8 and FT4 windows' decodes to PSK Reporter (their "Upload
/// to PSK Reporter" checkbox — one setting, shared by both windows) — the
/// Mac's PSKReporterUploader, packets built by <see cref="PskReporterPacket"/>.
/// Runs only while at least one of those windows decodes
/// (<see cref="Start"/>/<see cref="Stop"/>) *and* the checkbox is on; the
/// checkbox is remembered, off by default.
///
/// Follows pskdev.html's rules: a callsign at most once per hour per band
/// (and mode — an FT4 and an FT8 reception are separate reports) unless it
/// newly carries a grid; one datagram every 5 minutes, timed from when
/// uploading started plus random jitter (never aligned to the clock), or
/// sooner once a full datagram's worth is waiting; the record descriptors in
/// the first 3 datagrams of a connection and hourly after; one UDP flow (one
/// source port) kept for the whole app session.
///
/// Belongs to the SynchronizationContext it is made on.
public sealed class PskReporterUploader : IDisposable
{
    public static readonly TimeSpan FlushInterval = TimeSpan.FromMinutes(5);
    public const double FlushJitterSeconds = 30;
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromHours(1);
    public static readonly TimeSpan TemplateInterval = TimeSpan.FromHours(1);
    public const int TemplatePackets = 3;

    private readonly PskReporterOptions _options;
    private readonly RigPollTimer _flushTimer;
    /// The modes whose windows are decoding; running while non-empty.
    private readonly HashSet<Ft8Mode> _activeModes = [];
    private readonly List<PskReporterPacket.Report> _pending = [];
    /// "CALL band mode" → when last queued, and whether that one had a grid.
    private readonly Dictionary<string, (DateTimeOffset At, bool HadGrid)> _lastQueued = [];
    private readonly uint _domainId = (uint)Random.Shared.NextInt64(1, uint.MaxValue);

    private UdpClient? _client;
    private int _datagramsOnConnection;
    private DateTimeOffset? _lastTemplatesAt;
    private uint _sequence;
    private bool _enabled;
    private bool _connecting;
    private bool _disposed;

    /// Last time PTT changed either way, so a slot the rig transmitted in
    /// can be skipped (its audio isn't off-air reception).
    private bool _isTransmitting;
    private DateTimeOffset? _lastPttChangeAt;

    public int PendingCount => _pending.Count;
    public DateTimeOffset? LastUploadAt { get; private set; }
    public DateTimeOffset? NextUploadAt { get; private set; }
    public int SentThisSession { get; private set; }
    public string? LastError { get; private set; }

    /// Status changed (UI thread).
    public event Action? Changed;

    public PskReporterUploader(PskReporterOptions options)
    {
        _options = options;
        _flushTimer = new RigPollTimer(() =>
        {
            Flush();
            ScheduleFlush();
            return Task.CompletedTask;
        });
        _enabled = options.Settings.PskReporterEnabled;
    }

    /// The app is closing: what is still queued goes out if that takes no time.
    public void Dispose()
    {
        _disposed = true;
        _flushTimer.Stop();
        try
        {
            if (_enabled && _pending.Count > 0 && StationIsSet)
            {
                if (_client is null)
                {
                    var addresses = Dns.GetHostAddressesAsync(_options.Host);
                    if (addresses.Wait(TimeSpan.FromSeconds(1)))
                    {
                        OpenConnection(addresses.Result);
                    }
                }
                if (_client is { } client)
                {
                    SendPending(client);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"pskreporter: last upload failed: {ex.Message}");
        }
        CloseConnection();
    }

    /// Callsign and grid from Settings → Station; nothing is sent without both.
    public bool StationIsSet =>
        _options.Station() is var (call, grid) && !string.IsNullOrWhiteSpace(call) && !string.IsNullOrWhiteSpace(grid);

    public bool IsRunning => _activeModes.Count > 0;

    public bool IsEnabled
    {
        get => _enabled;
        set
        {
            if (value == _enabled)
            {
                return;
            }
            _enabled = value;
            _options.Settings.PskReporterEnabled = value;
            _options.SaveSettings();
            AppLog.Write($"pskreporter: upload {(value ? "on" : "off")}");
            if (value)
            {
                ScheduleFlush();
            }
            else
            {
                // The connection stays: closing it right after a send can
                // drop that datagram, and the same source port is wanted for
                // the rest of the session anyway.
                Flush();
                _flushTimer.Stop();
                NextUploadAt = null;
            }
            Changed?.Invoke();
        }
    }

    public void Start(Ft8Mode mode)
    {
        var wasRunning = IsRunning;
        _activeModes.Add(mode);
        if (!wasRunning && _enabled)
        {
            ScheduleFlush();
        }
    }

    /// The last FT8/FT4 window closed (or the app quits): what's queued goes
    /// out now.
    public void Stop(Ft8Mode mode)
    {
        if (!_activeModes.Remove(mode) || IsRunning)
        {
            return;
        }
        _flushTimer.Stop();
        NextUploadAt = null;
        Flush();
        Changed?.Invoke();
    }

    /// PTT, on every rig-state update.
    public void NotePtt(bool transmitting)
    {
        if (transmitting == _isTransmitting)
        {
            return;
        }
        _lastPttChangeAt = DateTimeOffset.UtcNow;
        _isTransmitting = transmitting;
    }

    /// One decode cycle's spots, all from the slot starting at the first one's time.
    public void Enqueue(IReadOnlyList<Ft8Spot> spots)
    {
        if (!IsRunning || !_enabled || !StationIsSet || spots.Count == 0)
        {
            return;
        }
        var slotStart = spots[0].UtcTimestamp;
        if (_isTransmitting || (_lastPttChangeAt is { } changed && changed >= slotStart))
        {
            AppLog.Write($"pskreporter: slot {slotStart:HH:mm:ss}: rig transmitted, not reported");
            return;
        }
        var myCall = _options.Station().Callsign.Trim().ToUpperInvariant();
        foreach (var spot in spots)
        {
            if (PskReporterReports.From(spot.DialFrequencyHz, spot.AbsoluteFrequencyHz, spot.SpottedCallsign, spot.SpottedGrid, spot.Mode, spot.UtcTimestamp) is not { } report
                || report.Callsign == myCall)
            {
                continue;
            }
            var band = BandPlan.BandContaining(report.FrequencyHz)?.Name ?? $"{report.FrequencyHz / 1_000_000}MHz";
            var key = $"{report.Callsign} {band} {report.Mode}";
            if (_lastQueued.TryGetValue(key, out var previous)
                && report.Time - previous.At < RepeatWindow
                && (previous.HadGrid || report.Locator is null))
            {
                continue;
            }
            _lastQueued[key] = (report.Time, report.Locator is not null);
            _pending.Add(report);
        }
        var now = DateTimeOffset.UtcNow;
        foreach (var stale in _lastQueued.Where(p => now - p.Value.At >= RepeatWindow).Select(p => p.Key).ToList())
        {
            _lastQueued.Remove(stale);
        }

        // A full datagram waiting goes out now rather than at the timer.
        if (Encode(NeedsTemplates).Count > 1)
        {
            Flush();
        }
        Changed?.Invoke();
    }

    private bool NeedsTemplates =>
        _datagramsOnConnection < TemplatePackets
        || _lastTemplatesAt is not { } at
        || DateTimeOffset.UtcNow - at >= TemplateInterval;

    private PskReporterPacket.Receiver Receiver()
    {
        var (call, grid) = _options.Station();
        return new PskReporterPacket.Receiver(call.Trim().ToUpperInvariant(), grid.Trim(), _options.Software);
    }

    private List<PskReporterPacket.Datagram> Encode(bool includeTemplates) =>
        PskReporterPacket.Encode(Receiver(), _pending, includeTemplates, _sequence, _domainId, DateTimeOffset.UtcNow);

    private void ScheduleFlush()
    {
        if (!IsRunning || !_enabled)
        {
            return;
        }
        var delay = FlushInterval + TimeSpan.FromSeconds(Random.Shared.NextDouble() * FlushJitterSeconds);
        NextUploadAt = DateTimeOffset.Now + delay;
        _flushTimer.Interval = delay;
        _flushTimer.Start();
        Changed?.Invoke();
    }

    /// Finding the server the first time can take seconds, which nothing waits for.
    private async void Flush()
    {
        if (_pending.Count == 0 || _connecting || _disposed)
        {
            return;
        }
        if (!StationIsSet)
        {
            _pending.Clear();
            return;
        }
        try
        {
            if (_client is null)
            {
                _connecting = true;
                try
                {
                    var addresses = await Dns.GetHostAddressesAsync(_options.Host);
                    if (_disposed)
                    {
                        return;
                    }
                    OpenConnection(addresses);
                }
                finally
                {
                    _connecting = false;
                }
            }
            if (StationIsSet)
            {
                SendPending(_client!);
            }
        }
        catch (Exception ex)
        {
            SendFailed(ex);
        }
        Changed?.Invoke();
    }

    private void SendPending(UdpClient client)
    {
        // Each datagram decides templates for itself, so a split batch on
        // a fresh connection still carries them in its first three.
        while (_pending.Count > 0)
        {
            var withTemplates = NeedsTemplates;
            if (Encode(withTemplates).FirstOrDefault() is not { } datagram)
            {
                break;
            }
            client.Send(datagram.Data, datagram.Data.Length);
            AppLog.Write($"pskreporter: sent {datagram.ReportCount} report(s), {datagram.Data.Length} bytes, seq {_sequence}, templates {withTemplates}");
            if (withTemplates)
            {
                _lastTemplatesAt = DateTimeOffset.UtcNow;
            }
            _datagramsOnConnection++;
            unchecked { _sequence += (uint)datagram.ReportCount; }
            _pending.RemoveRange(0, datagram.ReportCount);
            SentThisSession += datagram.ReportCount;
        }
        LastUploadAt = DateTimeOffset.Now;
        LastError = null;
    }

    private void OpenConnection(IPAddress[] addresses)
    {
        var address = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses[0];
        var client = new UdpClient(address.AddressFamily);
        client.Connect(address, _options.Port);
        _client = client;
        _datagramsOnConnection = 0;
        AppLog.Write($"pskreporter: connection to {_options.Host}:{_options.Port}");
    }

    /// UDP gets no reply, so this only sees local failures (no route, DNS).
    /// The connection is dropped; the next upload opens a new one, with the
    /// descriptors again since the source port changes.
    private void SendFailed(Exception error)
    {
        AppLog.Write($"pskreporter: upload failed: {error.Message}");
        LastError = error.Message;
        CloseConnection();
    }

    private void CloseConnection()
    {
        _client?.Dispose();
        _client = null;
        _datagramsOnConnection = 0;
    }
}
