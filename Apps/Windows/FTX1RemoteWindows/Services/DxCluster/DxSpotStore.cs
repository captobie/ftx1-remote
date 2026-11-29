namespace FTX1RemoteWindows.Services.DxCluster;

/// The DX spots the MyKiwiSDR waterfall shows — the Mac's DXSpotStore: a
/// DxClusterClient while Enabled (the window's Spots switch — off whenever the
/// window opens, as with every outside connection), its spots kept for MaxAge
/// with one entry per call and signal (a re-spot within DxSpot.SameSignalHz
/// replaces the older one and counts up). Changed is raised through post (the
/// window's dispatcher) at most twice a second, from Tick.
///
/// The host and callsign are read at each Enable (a Settings change applies
/// on the next one). WinUI-free (unit-tested).
public sealed class DxSpotStore : IDisposable
{
    public enum State { Off, NeedsCallsign, BadHost, Connecting, LoggingIn, Connected, Failed }

    public const string DefaultHost = "dxc.ve7cc.net:23";
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(30);
    internal const int MaxSpots = 1_000;

    private readonly Func<string> _host;
    private readonly Func<string> _callsign;
    private readonly Action<Action> _post;
    private readonly Func<DateTime> _nowUtc;
    private readonly Action<string> _log;
    private DxClusterClient? _client;
    private readonly List<DxSpot> _all = [];
    private bool _dirty;

    public event Action? Changed;

    public bool Enabled { get; private set; }
    public State Status { get; private set; } = State.Off;
    public DxClusterProblem Problem { get; private set; }
    public string ProblemDetail { get; private set; } = "";
    public bool Retrying { get; private set; }
    /// Sorted by frequency.
    public IReadOnlyList<DxSpot> Spots { get; private set; } = [];
    public string HostShown => SavedHost(_host());

    /// <param name="host">The saved node (empty = DefaultHost).</param>
    /// <param name="post">Runs an action on the UI thread.</param>
    public DxSpotStore(Func<string> host, Func<string> callsign, Action<Action> post,
        Func<DateTime>? nowUtc = null, Action<string>? log = null)
    {
        _host = host;
        _callsign = callsign;
        _post = post;
        _nowUtc = nowUtc ?? (() => DateTime.UtcNow);
        _log = log ?? (_ => { });
    }

    public static string SavedHost(string saved) =>
        string.IsNullOrWhiteSpace(saved) ? DefaultHost : saved.Trim();

    /// "host", "host:port" or "[v6]:port" → host and port (23 if none).
    public static (string Host, int Port)? ParseHost(string text)
    {
        text = text.Trim();
        if (text.StartsWith("telnet://", StringComparison.OrdinalIgnoreCase))
        {
            text = text["telnet://".Length..];
        }
        if (text.Length == 0 || text.Contains(' '))
        {
            return null;
        }
        if (text.StartsWith('['))
        {
            var close = text.IndexOf(']');
            if (close < 0)
            {
                return null;
            }
            var host = text[1..close];
            var rest = text[(close + 1)..];
            if (rest.Length == 0)
            {
                return host.Length == 0 ? null : (host, 23);
            }
            return rest.StartsWith(':') && int.TryParse(rest[1..], out var p6) && p6 is > 0 and <= 65535
                ? (host, p6)
                : null;
        }
        var parts = text.Split(':');
        return parts.Length switch
        {
            1 => (text, 23),
            2 when parts[0].Length > 0 && int.TryParse(parts[1], out var port) && port is > 0 and <= 65535 => (parts[0], port),
            _ => null,
        };
    }

    public void SetEnabled(bool on)
    {
        if (on == Enabled)
        {
            return;
        }
        Enabled = on;
        if (on)
        {
            Connect();
        }
        else
        {
            StopClient();
            Status = State.Off;
            _all.Clear();
            Spots = [];
        }
        Changed?.Invoke();
    }

    /// The spots between lowHz and highHz.
    public List<DxSpot> SpotsIn(double lowHz, double highHz) =>
        Spots.Where(s => s.FrequencyHz >= lowHz && s.FrequencyHz <= highHz).ToList();

    private void Connect()
    {
        StopClient();
        var callsign = _callsign().Trim().ToUpperInvariant();
        if (callsign.Length == 0)
        {
            Status = State.NeedsCallsign;
            return;
        }
        if (ParseHost(SavedHost(_host())) is not { } target)
        {
            Status = State.BadHost;
            return;
        }
        Status = State.Connecting;
        DxClusterClient? client = null;
        client = new DxClusterClient(target.Host, target.Port, callsign,
            e => _post(() => Handle(client!, e)), _nowUtc, _log);
        _client = client;
        client.Start();
    }

    private void StopClient()
    {
        _client?.Stop();
        _client = null;
    }

    private void Handle(DxClusterClient from, DxClusterClient.Event e)
    {
        if (!Enabled || from != _client)
        {
            return;
        }
        switch (e)
        {
            case DxClusterClient.Connecting:
                if (Status != State.Failed)
                {
                    Status = State.Connecting;
                }
                break;
            case DxClusterClient.LoggingIn:
                Status = State.LoggingIn;
                break;
            case DxClusterClient.Connected:
                Status = State.Connected;
                break;
            case DxClusterClient.Disconnected d:
                Status = State.Failed;
                Problem = d.Problem;
                ProblemDetail = d.Detail;
                Retrying = d.RetryIn is not null;
                break;
            case DxClusterClient.Spotted s:
                Status = State.Connected;
                Add(s.Spot);
                return;  // published by Tick
        }
        Changed?.Invoke();
    }

    internal void Add(DxSpot spot)
    {
        var index = _all.FindIndex(s => s.DxCall == spot.DxCall && Math.Abs(s.FrequencyHz - spot.FrequencyHz) < DxSpot.SameSignalHz);
        if (index >= 0)
        {
            _all[index] = spot with { Count = _all[index].Count + 1 };
        }
        else
        {
            _all.Add(spot);
            if (_all.Count > MaxSpots)
            {
                _all.Sort((a, b) => a.ReceivedAtUtc.CompareTo(b.ReceivedAtUtc));
                _all.RemoveRange(0, _all.Count - MaxSpots);
            }
        }
        _dirty = true;
    }

    /// Call every 0.5 s on the UI thread while Enabled: drops old spots and
    /// publishes any change.
    public void Tick()
    {
        var cutoff = _nowUtc() - MaxAge;
        if (_all.RemoveAll(s => s.ReceivedAtUtc < cutoff) > 0)
        {
            _dirty = true;
        }
        if (!_dirty)
        {
            return;
        }
        _dirty = false;
        Spots = _all.OrderBy(s => s.FrequencyHz).ToList();
        Changed?.Invoke();
    }

    public void Dispose() => StopClient();
}
