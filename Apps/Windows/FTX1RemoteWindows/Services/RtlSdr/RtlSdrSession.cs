using System.Net.Sockets;
using System.Threading.Channels;

namespace FTX1RemoteWindows.Services;

/// What LocalSdrModel drives for audio: a KiwiSDR's sound stream or an
/// RTL-SDR session's channel receiver. Events in the Kiwi's shapes.
public interface ISdrSoundStream
{
    ChannelReader<KiwiSdrEvent> Events { get; }
    void Start();
    void Stop();
    void Tune(KiwiTuning tuning);
    void SetReceiver(KiwiReceiverSettings settings);
}

/// What LocalSdrModel drives for the waterfall.
public interface ISdrWaterfallStream
{
    ChannelReader<KiwiWaterfallEvent> Events { get; }
    void Start();
    void Stop();
    void SetView(int zoom, int start);
}

/// rtl_tcp's wire format (librtlsdr's rtl_tcp.c): the server sends a 12-byte
/// header ("RTL0", tuner type, gain count, big-endian), then unsigned 8-bit
/// interleaved I/Q forever; the client sends 5-byte commands (one command
/// byte, a big-endian UInt32). Port of RTLTCPProtocol in RTLSDRSession.swift.
public static class RtlTcpProtocol
{
    public const string Scheme = "rtl_tcp://";

    public sealed record Header(uint TunerType, uint GainCount)
    {
        public static Header? TryParse(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length < 12 || bytes[0] != 0x52 || bytes[1] != 0x54 || bytes[2] != 0x4C || bytes[3] != 0x30)
            {
                return null;
            }
            return new Header(U32(bytes, 4), U32(bytes, 8));
        }

        private static uint U32(ReadOnlySpan<byte> b, int at) =>
            (uint)b[at] << 24 | (uint)b[at + 1] << 16 | (uint)b[at + 2] << 8 | b[at + 3];

        public string TunerName => TunerType switch
        {
            1 => "E4000",
            2 => "FC0012",
            3 => "FC0013",
            4 => "FC2580",
            5 => "R820T",
            6 => "R828D",
            _ => "unknown",
        };
    }

    public enum Command : byte
    {
        Frequency = 0x01,
        SampleRate = 0x02,
        /// 0 = automatic tuner gain, 1 = manual.
        GainMode = 0x03,
        /// Tenths of a dB, one of the tuner's steps.
        Gain = 0x04,
        FrequencyCorrection = 0x05,
        /// The RTL2832's own digital AGC.
        RtlAgc = 0x08,
    }

    public static byte[] Build(Command command, uint value) =>
        [(byte)command, (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    public static byte[] Build(Command command, int signedValue) => Build(command, unchecked((uint)signedValue));

    /// The R820T/R828D's gain steps, tenths of a dB (librtlsdr's r82xx_gains).
    public static readonly int[] R820tGains =
    [
        0, 9, 14, 27, 37, 77, 87, 125, 144, 157, 166, 197, 207, 229, 254, 280, 297,
        328, 338, 364, 372, 386, 402, 421, 434, 439, 445, 480, 496,
    ];

    /// "host" or "host:port" (1234 when absent); an "rtl_tcp://" or
    /// "tcp://" prefix is dropped.
    public static (string Host, int Port)? Endpoint(string hostPort)
    {
        var text = hostPort.Trim();
        foreach (var prefix in new[] { Scheme, "tcp://" })
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                text = text[prefix.Length..];
            }
        }
        text = text.TrimEnd('/');
        if (text.Length == 0 || text.Contains(' '))
        {
            return null;
        }
        var colon = text.LastIndexOf(':');
        if (colon >= 0 && !text.StartsWith('['))
        {
            var host = text[..colon];
            if (host.Length == 0 || !int.TryParse(text[(colon + 1)..], out var port) || port <= 0 || port > 65535)
            {
                return null;
            }
            return (host, port);
        }
        return (text, 1234);
    }

    /// Whether a host field names an rtl_tcp server (by its scheme).
    public static bool IsRtlHost(string hostPort) =>
        hostPort.Trim().StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);
}

/// An RTL-SDR on rtl_tcp (the dongle on a Pi, raw IQ over TCP), seen through
/// the same two streams a KiwiSDR gives LocalSdrModel: Sound (audio frames +
/// S-meter) and a waterfall from MakeWaterfall() (rows in a
/// KiwiWaterfallGeometry spanning the tuner's whole range, zoom limited to one
/// capture). The demodulating and the FFT happen here (RtlChannelReceiver,
/// RtlSpectrum), on the session's read loop under one lock. The tuner's centre
/// moves only when the view (or, with no waterfall, the carrier) leaves the
/// current capture. rtl_tcp serves one client at a time; a second connection
/// waits without a header — reported as busy. Port of RTLSDRSession.swift.
public sealed class RtlSdrSession
{
    public const int SampleRate = 1_024_000;
    /// 2^11 captures fill the geometry; zoom 11 shows one capture (1.024 MHz),
    /// zoom 17 a 64th of it (16 kHz).
    public static readonly KiwiWaterfallGeometry Geometry = new(
        BandwidthHz: (double)SampleRate * 2_048, FftSize: 1024, ZoomMax: 17, ZoomMin: 11,
        LowHz: 24_000_000, HighLimitHz: 1_766_000_000);
    public const int MinFrequencyHz = 24_000_000;
    public const int MaxFrequencyHz = 1_766_000_000;
    public const double AudioRate = RtlChannelReceiver.AudioRate;
    private const int RowSamples = 65_536;
    private const int FrameSamples = 1_024;
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SilenceTimeout = TimeSpan.FromSeconds(10);

    public SoundStream Sound { get; }
    private readonly object _lock = new();
    private readonly string _host;
    private readonly int _port;
    private int _ppm;

    // Under _lock.
    private TcpClient? _client;
    private NetworkStream? _stream;
    private CancellationTokenSource? _cts;
    private bool _started, _finished;
    private RtlTcpProtocol.Header? _header;
    private int _centreHz;
    private int? _gainTenths;
    private KiwiTuning _tuning;
    private readonly RtlChannelReceiver _channel = new(SampleRate);
    private readonly RtlSpectrum _spectrum = new();
    private WaterfallStream? _waterfall;
    private (int Zoom, int Start)? _view;
    private readonly List<short> _pendingAudio = new();
    private uint _sequence;
    private bool _overload;
    private long _lastDataTicks;
    private long _startedTicks;

    /// gainTenthsDb: null = the tuner's automatic gain. squelch: the FM noise
    /// squelch, 0 (open) … 1.
    public RtlSdrSession(string hostPort, KiwiTuning tuning, int? gainTenthsDb, int ppm, double squelch = 0)
    {
        var endpoint = RtlTcpProtocol.Endpoint(hostPort);
        _host = endpoint?.Host ?? "";
        _port = endpoint?.Port ?? 1234;
        _ppm = ppm;
        _tuning = tuning;
        _gainTenths = gainTenthsDb;
        Sound = new SoundStream(this);
        _channel.SetTuning(tuning);
        _channel.Squelch = Math.Clamp(squelch, 0, 1);
    }

    /// A waterfall stream for this session.
    public WaterfallStream MakeWaterfall() => new(this);

    private static void Log(string message) => AppLog.Write($"rtlsdr: {message}");

    // MARK: Connection

    private void Start()
    {
        CancellationToken token;
        lock (_lock)
        {
            if (_started || _finished)
            {
                return;
            }
            _started = true;
            if (_host.Length == 0)
            {
                FinishLocked(new KiwiSdrError(KiwiErrorKind.InvalidHost));
                return;
            }
            _cts = new CancellationTokenSource();
            token = _cts.Token;
            _startedTicks = Environment.TickCount64;
            _lastDataTicks = _startedTicks;
        }
        Log($"connecting to {_host}:{_port}");
        _ = RunAsync(token);
        _ = WatchdogAsync(token);
    }

    /// Closes the connection (rtl_tcp takes the next client).
    private void Stop()
    {
        lock (_lock)
        {
            if (_finished)
            {
                return;
            }
            Log("stop()");
            FinishLocked(null);
        }
    }

    private async Task RunAsync(CancellationToken token)
    {
        var client = new TcpClient { NoDelay = true, ReceiveBufferSize = 1 << 18 };
        try
        {
            using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                connectTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                await client.ConnectAsync(_host, _port, connectTimeout.Token).ConfigureAwait(false);
            }
            NetworkStream stream;
            lock (_lock)
            {
                if (_finished)
                {
                    client.Dispose();
                    return;
                }
                _client = client;
                _stream = stream = client.GetStream();
            }
            Log("TCP connected, waiting for the rtl_tcp header");
            var buffer = new byte[1 << 16];
            var headerBytes = new List<byte>(12);
            byte? carry = null;
            while (!token.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read <= 0)
                {
                    Log("rtl_tcp closed the connection");
                    Fail(new KiwiSdrError(KiwiErrorKind.Unreachable, Loc.S("rtlSDR.error.closed")));
                    return;
                }
                lock (_lock)
                {
                    if (_finished)
                    {
                        return;
                    }
                    _lastDataTicks = Environment.TickCount64;
                    var offset = 0;
                    if (_header is null)
                    {
                        var take = Math.Min(12 - headerBytes.Count, read);
                        for (var k = 0; k < take; k++)
                        {
                            headerBytes.Add(buffer[k]);
                        }
                        offset = take;
                        if (headerBytes.Count < 12)
                        {
                            continue;
                        }
                        if (RtlTcpProtocol.Header.TryParse(headerBytes.ToArray()) is not { } header)
                        {
                            Log("not an rtl_tcp server (bad header)");
                            FinishLocked(new KiwiSdrError(KiwiErrorKind.Unreachable, Loc.S("rtlSDR.error.notRTLTCP")));
                            return;
                        }
                        HeaderArrivedLocked(header);
                    }
                    var length = read - offset;
                    if (length <= 0)
                    {
                        continue;
                    }
                    var bytes = new byte[length + (carry is null ? 0 : 1)];
                    var at = 0;
                    if (carry is { } c)
                    {
                        bytes[at++] = c;
                        carry = null;
                    }
                    Buffer.BlockCopy(buffer, offset, bytes, at, length);
                    var usable = bytes.Length;
                    if (usable % 2 == 1)
                    {
                        carry = bytes[usable - 1];
                        usable--;
                    }
                    if (usable > 0)
                    {
                        ProcessIqLocked(bytes, usable);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Stop(), or the connect timed out with the session stopped.
        }
        catch (Exception ex)
        {
            Log($"connection failed: {ex.Message}");
            Fail(new KiwiSdrError(KiwiErrorKind.Unreachable, ex.Message));
        }
        finally
        {
            lock (_lock)
            {
                if (_client != client)
                {
                    client.Dispose();
                }
            }
        }
    }

    private async Task WatchdogAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(1000, token).ConfigureAwait(false);
                lock (_lock)
                {
                    if (_finished)
                    {
                        return;
                    }
                    var now = Environment.TickCount64;
                    if (_header is null && now - _startedTicks > HeaderTimeout.TotalMilliseconds)
                    {
                        // rtl_tcp accepts a second client but never answers it.
                        Log("no rtl_tcp header in 5 s — another client has the dongle?");
                        FinishLocked(new KiwiSdrError(KiwiErrorKind.Busy));
                        return;
                    }
                    if (_header is not null && now - _lastDataTicks > SilenceTimeout.TotalMilliseconds)
                    {
                        Log("no IQ for 10 s");
                        FinishLocked(new KiwiSdrError(KiwiErrorKind.NoResponse));
                        return;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Fail(KiwiSdrError error)
    {
        lock (_lock)
        {
            FinishLocked(error);
        }
    }

    private void FinishLocked(KiwiSdrError? error)
    {
        if (_finished)
        {
            return;
        }
        _finished = true;
        _cts?.Cancel();
        try
        {
            _client?.Dispose();
        }
        catch
        {
            // Closing anyway.
        }
        _client = null;
        _stream = null;
        _waterfall?.Finish(null);
        _waterfall = null;
        Sound.Writer.TryWrite(new KiwiSdrEvent.Closed(error));
        Sound.Writer.TryComplete();
    }

    private void SendLocked(byte[] command)
    {
        try
        {
            _stream?.Write(command, 0, command.Length);
        }
        catch (Exception ex)
        {
            Log($"send failed: {ex.Message}");
        }
    }

    // MARK: Setup

    private void HeaderArrivedLocked(RtlTcpProtocol.Header header)
    {
        _header = header;
        Log($"tuner {header.TunerName}, {header.GainCount} gain steps");
        SendLocked(RtlTcpProtocol.Build(RtlTcpProtocol.Command.SampleRate, (uint)SampleRate));
        SendLocked(RtlTcpProtocol.Build(RtlTcpProtocol.Command.FrequencyCorrection, _ppm));
        SendLocked(RtlTcpProtocol.Build(RtlTcpProtocol.Command.RtlAgc, 0u));
        ApplyGainLocked();
        RetuneLocked(ClampedCentre(_tuning.CarrierHz), force: true);
        Sound.Writer.TryWrite(new KiwiSdrEvent.Ready(AudioRate));
        _waterfall?.Announce();
    }

    private void ApplyGainLocked()
    {
        if (_gainTenths is { } tenths)
        {
            SendLocked(RtlTcpProtocol.Build(RtlTcpProtocol.Command.GainMode, 1u));
            SendLocked(RtlTcpProtocol.Build(RtlTcpProtocol.Command.Gain, (uint)Math.Max(tenths, 0)));
        }
        else
        {
            SendLocked(RtlTcpProtocol.Build(RtlTcpProtocol.Command.GainMode, 0u));
        }
    }

    private static int ClampedCentre(int hz) => Math.Clamp(hz, MinFrequencyHz, MaxFrequencyHz);

    private void RetuneLocked(int hz, bool force = false)
    {
        if (!force && hz == _centreHz)
        {
            return;
        }
        _centreHz = hz;
        _channel.CentreHz = hz;
        _channel.ResetForRetune();
        // Samples still on their way are from the old centre.
        _spectrum.Restart(SampleRate / 25);
        SendLocked(RtlTcpProtocol.Build(RtlTcpProtocol.Command.Frequency, (uint)hz));
    }

    // MARK: Tuning and view

    private void SetTuning(KiwiTuning tuning)
    {
        lock (_lock)
        {
            _tuning = tuning;
            _channel.SetTuning(tuning);
            if (_header is null)
            {
                return;
            }
            // Keep the carrier inside the capture; with a waterfall the view's
            // pan normally moves the centre first.
            const int margin = SampleRate / 2 - 20_000;
            if (Math.Abs(tuning.CarrierHz - _centreHz) > margin)
            {
                RetuneLocked(ClampedCentre(tuning.CarrierHz));
                PlaceViewIfNeededLocked();
            }
        }
    }

    /// The dongle's frequency correction, ppm; applied at once (librtlsdr
    /// retunes with it).
    public void SetPpm(int value)
    {
        lock (_lock)
        {
            if (value == _ppm)
            {
                return;
            }
            _ppm = value;
            if (_header is null)
            {
                return;
            }
            SendLocked(RtlTcpProtocol.Build(RtlTcpProtocol.Command.FrequencyCorrection, value));
            _spectrum.Restart(SampleRate / 25);
        }
    }

    /// The FM noise squelch, 0 (always open) … 1.
    public void SetSquelch(double level)
    {
        lock (_lock)
        {
            _channel.Squelch = Math.Clamp(level, 0, 1);
        }
    }

    /// null = the tuner's automatic gain.
    public void SetGain(int? tenthsDb)
    {
        lock (_lock)
        {
            _gainTenths = tenthsDb;
            if (_header is not null)
            {
                ApplyGainLocked();
            }
        }
    }

    private void Attach(WaterfallStream stream)
    {
        lock (_lock)
        {
            if (_waterfall is { } old && old != stream)
            {
                old.Finish(null);
            }
            _waterfall = stream;
            if (_header is not null)
            {
                stream.Announce();
            }
        }
    }

    private void Detach(WaterfallStream stream)
    {
        lock (_lock)
        {
            if (_waterfall == stream)
            {
                _waterfall = null;
            }
        }
        stream.Finish(null);
    }

    private void SetView(int zoom, int start)
    {
        lock (_lock)
        {
            var z = Geometry.ClampZoom(zoom);
            _view = (z, start);
            _spectrum.Configure(Geometry.FftSize << (z - Geometry.ZoomMin));
            PlaceViewIfNeededLocked();
        }
    }

    /// The view's first bin in the shifted spectrum, null if it isn't inside
    /// the current capture.
    private int? FirstBin((int Zoom, int Start) view)
    {
        var size = _spectrum.FftSize;
        if (size <= 0)
        {
            return null;
        }
        var lowHz = Geometry.Hz(view.Start);
        var binHz = (double)SampleRate / size;
        var captureLow = _centreHz - SampleRate / 2.0;
        var first = (int)Math.Round((lowHz - captureLow) / binHz, MidpointRounding.AwayFromZero);
        return first >= 0 && first + Geometry.FftSize <= size ? first : null;
    }

    /// Moves the tuner to the view's centre if the view left the capture.
    private void PlaceViewIfNeededLocked()
    {
        if (_view is not { } view || _header is null || FirstBin(view) is not null)
        {
            return;
        }
        var centre = Geometry.HzAtColumn(Geometry.FftSize / 2.0, view.Start, view.Zoom);
        RetuneLocked(ClampedCentre((int)Math.Round(centre)));
    }

    // MARK: Samples

    private void ProcessIqLocked(byte[] bytes, int count)
    {
        var pairs = count / 2;
        var i = new float[pairs];
        var q = new float[pairs];
        for (var k = 0; k < pairs; k++)
        {
            i[k] = (bytes[2 * k] - 127.4f) * (1f / 128);
            q[k] = (bytes[2 * k + 1] - 127.4f) * (1f / 128);
        }
        for (var k = 0; k < count; k += 64)
        {
            if (bytes[k] == 0 || bytes[k] == 255)
            {
                _overload = true;
                break;
            }
        }

        if (_waterfall is { } waterfall && _view is { } view
            && _spectrum.Process(i, q, RowSamples) is { } row && FirstBin(view) is { } first)
        {
            var bins = RtlSpectrum.Bytes(row, first, Geometry.FftSize);
            _sequence++;
            waterfall.Writer.TryWrite(new KiwiWaterfallEvent.Row(
                new KiwiWaterfallFrame(view.Start, view.Zoom, 0, _sequence, bins)));
        }

        var audio = _channel.Process(i, q);
        foreach (var sample in audio)
        {
            _pendingAudio.Add((short)(Math.Clamp(sample, -1f, 1f) * 32_000));
        }
        while (_pendingAudio.Count >= FrameSamples)
        {
            var frame = _pendingAudio.GetRange(0, FrameSamples).ToArray();
            _pendingAudio.RemoveRange(0, FrameSamples);
            EmitLocked(frame);
        }
    }

    private void EmitLocked(short[] samples)
    {
        // Uncalibrated: dBFS in the passband, placed so a quiet band at
        // moderate gain reads around S1–S3 (an RTL-SDR has no reference).
        var dbfs = _channel.TakePowerDbfs() ?? -140;
        var gainDb = (_gainTenths ?? 300) / 10.0;
        var dbm = dbfs - gainDb - 35;
        var flags = _overload ? KiwiSoundFlags.AdcOverflow : KiwiSoundFlags.None;
        _overload = false;
        _sequence++;
        Sound.Writer.TryWrite(new KiwiSdrEvent.Audio(new KiwiAudioChunk(samples, AudioRate, dbm, flags, _sequence)));
    }

    // MARK: The two streams

    /// The audio side, for LocalSdrModel as an ISdrSoundStream.
    public sealed class SoundStream : ISdrSoundStream
    {
        private readonly RtlSdrSession _session;
        private readonly Channel<KiwiSdrEvent> _events = Channel.CreateBounded<KiwiSdrEvent>(
            new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

        internal SoundStream(RtlSdrSession session) => _session = session;
        internal ChannelWriter<KiwiSdrEvent> Writer => _events.Writer;
        public ChannelReader<KiwiSdrEvent> Events => _events.Reader;
        public void Start() => _session.Start();
        public void Stop() => _session.Stop();
        public void Tune(KiwiTuning tuning) => _session.SetTuning(tuning);
        /// The Kiwi's receiver controls don't apply to an RTL-SDR.
        public void SetReceiver(KiwiReceiverSettings settings)
        {
        }
    }

    /// The waterfall side, for LocalSdrModel as an ISdrWaterfallStream.
    public sealed class WaterfallStream : ISdrWaterfallStream
    {
        private readonly RtlSdrSession _session;
        private readonly Channel<KiwiWaterfallEvent> _events = Channel.CreateBounded<KiwiWaterfallEvent>(
            new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        private int _announced;
        private int _finished;

        internal WaterfallStream(RtlSdrSession session) => _session = session;
        internal ChannelWriter<KiwiWaterfallEvent> Writer => _events.Writer;
        public ChannelReader<KiwiWaterfallEvent> Events => _events.Reader;
        public void Start() => _session.Attach(this);
        public void Stop() => _session.Detach(this);
        public void SetView(int zoom, int start) => _session.SetView(zoom, start);

        internal void Announce()
        {
            if (Interlocked.Exchange(ref _announced, 1) == 0)
            {
                _events.Writer.TryWrite(new KiwiWaterfallEvent.Ready(Geometry, 0));
            }
        }

        internal void Finish(KiwiSdrError? error)
        {
            if (Interlocked.Exchange(ref _finished, 1) == 0)
            {
                _events.Writer.TryWrite(new KiwiWaterfallEvent.Closed(error));
                _events.Writer.TryComplete();
            }
        }
    }
}
