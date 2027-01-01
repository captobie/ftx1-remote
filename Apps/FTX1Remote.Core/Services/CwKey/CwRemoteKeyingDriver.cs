using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FTX1RemoteWindows.Services.CwKey;

/// The relayed straight-key messages of docs/cw-protocol.md, as sent to the
/// Pi's ftx1-cwkey.py (newline-delimited JSON on TCP 8534).
public static class CwKeyWire
{
    public const int ProtocolVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public sealed record Hello(uint Seq, string Id, string Line, bool Inverted,
        int PlayoutDelayMs, int HeartbeatTimeoutMs, int MaxKeyDownMs)
    {
        public string Type => "cw_hello";
        public int Version => ProtocolVersion;
    }

    /// T is the key interface's own millisecond clock, passed through.
    public sealed record Key(uint Seq, uint T, string State)
    {
        public string Type => "cw";
    }

    public sealed record Heartbeat(uint Seq, uint T)
    {
        public string Type => "cw_hb";
    }

    public sealed record Bye(uint Seq)
    {
        public string Type => "cw_bye";
    }

    public sealed record Status
    {
        public string Type { get; init; } = "";
        public bool Armed { get; init; }
        public bool Keyed { get; init; }
        public bool Holder { get; init; }
        public string? Cutoff { get; init; }
        public string? Latched { get; init; }
        public string? Error { get; init; }
        public int? PlayoutDelayMs { get; init; }
    }

    public static string Json<T>(T message) => JsonSerializer.Serialize(message, Options);

    /// One JSON line (with its newline).
    public static byte[] Line<T>(T message) => Encoding.UTF8.GetBytes(Json(message) + "\n");

    public static Status? ParseStatus(string line)
    {
        try
        {
            var status = JsonSerializer.Deserialize<Status>(line, Options);
            return status?.Type == "cw_status" ? status : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public sealed record CwRemoteSettings(CwKeyingLine Line, bool InvertedPolarity, double PlayoutDelay,
    double HeartbeatTimeout, double MaxKeyDown);

/// Straight key in Remote and Hub mode (Swift's CWRemoteKeyingDriver): the rig's
/// keying port is on the Pi, so the key interface's events are forwarded —
/// device timestamps untouched — and the Pi does the clock sync, playout and
/// line toggling. A hub passes them on to it, with its own gate in between.
///
/// The session exists only while armed, the interface is connected and
/// nothing blocks transmitting. Losing any of them sends cw_bye and closes,
/// and the Pi keys up at once; if this app or the network dies, it keys up on
/// the closed socket or its heartbeat timeout. Events that arrive before the
/// Pi has the session are dropped, so a held key never keys on connecting.
public sealed class CwRemoteKeyingDriver : ICwKeyingDriver
{
    public const int DefaultPort = 8534;

    public TimeSpan RetryInterval { get; set; } = TimeSpan.FromSeconds(2);
    /// The keying service serves one key at a time. Null: hold it while armed. Else a
    /// key press takes it, and it is given back after this long without one.
    public TimeSpan? ReleaseWhenIdle { get; init; }
    /// How long a press waits for the service before it is dropped: later, a held key
    /// would come as a surprise.
    private static readonly TimeSpan PressWaits = TimeSpan.FromMilliseconds(500);

    private readonly ICwKeySource _source;
    private readonly string _host;
    private readonly int _port;
    private readonly bool _throughHub;
    private readonly string _clientId;
    private readonly Action<CwKeySnapshot> _onSnapshot;
    private readonly CwKeyThread _thread;

    // Thread-confined.
    private CwRemoteSettings _settings;
    private CwKeyLinkState _link = CwKeyLinkState.Closed;
    private bool _armed;
    private string? _blockReason;
    private bool _operatorKeyDown;
    /// With ReleaseWhenIdle: someone is sending; since when, the last key event, and
    /// what was keyed before the service was there.
    private bool _inUse;
    private long _pressedAt;
    private long _lastKeyAt;
    private readonly List<(uint Ms, bool Down)> _early = [];
    private string? _loggedRefusal;
    private CwKeyDeviceStatus? _deviceStatus;
    private ICwKeyLink? _client;
    private bool _ready;
    private string? _connectionError;
    private CwKeyWire.Status? _piStatus;
    private uint _seq;
    private bool _retryPending;
    private bool _started;
    private bool _shutDown;
    private CwKeySnapshot? _lastSnapshot;
    /// RF feedback check on the operator's events: a trip disarms, which ends
    /// the Pi session (key-up there).
    private readonly CwDeviceClockUnwrapper _deviceClock = new();
    private readonly CwFeedbackDetector _feedback;
    private string? _feedbackMessage;

    public CwRemoteKeyingDriver(ICwKeySource source, string host, string clientId, CwRemoteSettings settings,
        Action<CwKeySnapshot> onSnapshot, int port = DefaultPort, bool throughHub = false)
    {
        _throughHub = throughHub;
        _source = source;
        _host = host;
        _port = port;
        _clientId = clientId;
        _settings = settings;
        _onSnapshot = onSnapshot;
        _feedback = new CwFeedbackDetector(settings.PlayoutDelay);
        _thread = new CwKeyThread("cw-remote-keying", () => { });
    }

    private bool Ready => _ready;

    private bool MayKey => !_shutDown && _armed && _blockReason is null && _link.IsConnected;
    private bool Wanted => MayKey && (ReleaseWhenIdle is null || _inUse);

    public void Start() => _thread.Post(() =>
    {
        if (_started || _shutDown)
        {
            return;
        }
        _started = true;
        _source.Event += OnSourceEvent;
        _source.Start();
        Publish();
    });

    public void SetArmed(bool armed) => _thread.Post(() =>
    {
        _armed = armed;
        if (armed)
        {
            _feedback.Reset();
            _feedbackMessage = null;
        }
        AppLog.Write($"cw-key: {(armed ? "armed" : "disarmed")} ({Keyer} {_host})");
        Reconcile();
    });

    public void SetBlockReason(string? reason) => _thread.Post(() =>
    {
        _blockReason = reason;
        Reconcile();
    });

    /// Applies to the session in hand too (the Pi takes them in cw_hello).
    public void SetSettings(CwRemoteSettings settings) => _thread.Post(() =>
    {
        _settings = settings;
        _feedback.LoopDelay = settings.PlayoutDelay;
        if (Ready)
        {
            SendHello();
        }
    });

    public void SetPlayoutDelay(double seconds) => _thread.Post(() =>
    {
        _settings = _settings with { PlayoutDelay = seconds };
        _feedback.LoopDelay = seconds;
        if (Ready)
        {
            SendHello();
        }
    });

    public void SetMaxKeyDown(double seconds) => _thread.Post(() =>
    {
        _settings = _settings with { MaxKeyDown = seconds };
        if (Ready)
        {
            SendHello();
        }
    });

    public void Shutdown()
    {
        _thread.Invoke(() =>
        {
            _shutDown = true;
            _armed = false;
            CloseSession("shutting down");
            _source.Event -= OnSourceEvent;
            _source.Stop();
        });
        _thread.Dispose();
    }

    // Thread-confined from here on.

    private void Reconcile()
    {
        if (Wanted && _client is null && !_retryPending)
        {
            Connect();
        }
        else if (!Wanted && _client is not null)
        {
            CloseSession(_blockReason ?? (!_armed ? "disarmed" : _link.IsConnected ? "idle" : "key interface not connected"));
        }
        if (!Wanted)
        {
            EndUse();
        }
        Publish();
    }

    private void EndUse()
    {
        _inUse = false;
        _early.Clear();
    }

    /// With ReleaseWhenIdle: a press takes the service, if it may.
    private void TakeForPress()
    {
        _lastKeyAt = Environment.TickCount64;
        if (_inUse || _retryPending)
        {
            return;
        }
        if (!MayKey)
        {
            var why = _blockReason ?? "disarmed";
            if (why != _loggedRefusal)
            {
                _loggedRefusal = why;
                AppLog.Write($"cw-key: not keying: {why}");
            }
            return;
        }
        _loggedRefusal = null;
        _inUse = true;
        _pressedAt = _lastKeyAt;
        Reconcile();
    }

    /// What was keyed while the service was being reached.
    private void SendEarly()
    {
        if (Environment.TickCount64 - _pressedAt <= PressWaits.TotalMilliseconds)
        {
            foreach (var (ms, down) in _early)
            {
                Send(new CwKeyWire.Key(++_seq, ms, down ? "down" : "up"));
            }
        }
        _early.Clear();
    }

    private void Connect()
    {
        ICwKeyLink client = _throughHub ? new CwKeyHubLink(_host, _port) : new CwKeyTcpLink(_host, _port);
        _client = client;
        _ready = false;
        _connectionError = null;
        _piStatus = null;
        AppLog.Write($"cw-key: connecting to {_host}:{_port}");
        _ = Task.Run(async () =>
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await client.ConnectAsync(timeout.Token);
                _thread.Post(() => Connected(client));
                while (await client.ReadAsync() is { } message)
                {
                    if (CwKeyWire.ParseStatus(message) is { } status)
                    {
                        _thread.Post(() => StatusReceived(client, status));
                    }
                }
                _thread.Post(() => Dropped(client, Loc.S(_throughHub ? "cwRemoteKeyingDriver.hubClosedThe" : "cwRemoteKeyingDriver.piKeyerClosedThe")));
            }
            catch (CwKeyNotSupportedException ex)
            {
                _thread.Post(() => Dropped(client, ex.Message));
            }
            catch (Exception ex)
            {
                _thread.Post(() => Dropped(client, Problem(ex)));
            }
        });
    }

    /// For the log.
    private string Keyer => _throughHub ? "the hub" : "the Pi keyer";

    private string Problem(Exception ex) => Loc.F(_throughHub ? "cwRemoteKeyingDriver.hub" : "cwRemoteKeyingDriver.piKeyer", ex.Message);

    private void Connected(ICwKeyLink client)
    {
        if (!ReferenceEquals(client, _client))
        {
            return;
        }
        _ready = true;
        AppLog.Write($"cw-key: connected to {Keyer}");
        SendHello();
        SendEarly();
        Publish();
    }

    private void StatusReceived(ICwKeyLink client, CwKeyWire.Status status)
    {
        if (!ReferenceEquals(client, _client))
        {
            return;
        }
        if (!status.Holder && _piStatus is null)
        {
            AppLog.Write($"cw-key: refused: {status.Cutoff}");
        }
        if (status.Error is { } error && error != _piStatus?.Error)
        {
            AppLog.Write($"cw-key: {Keyer}: {error}");
        }
        _piStatus = status;
        Publish();
    }

    private void Dropped(ICwKeyLink client, string message)
    {
        if (!ReferenceEquals(client, _client))
        {
            return;
        }
        AppLog.Write($"cw-key: {message}");
        client.Dispose();
        _client = null;
        _ready = false;
        _connectionError = message;
        _piStatus = null;
        var again = Wanted;
        EndUse();   // with ReleaseWhenIdle, the next press tries again
        if (again)
        {
            _retryPending = true;
            _ = Task.Delay(RetryInterval).ContinueWith(_ => _thread.Post(() =>
            {
                _retryPending = false;
                Reconcile();
            }));
        }
        Publish();
    }

    private void SendHello()
    {
        _seq = 0;
        Send(new CwKeyWire.Hello(_seq, _clientId, _settings.Line.WireName(), _settings.InvertedPolarity,
            (int)Math.Round(_settings.PlayoutDelay * 1000),
            (int)Math.Round(_settings.HeartbeatTimeout * 1000),
            (int)Math.Round(_settings.MaxKeyDown * 1000)));
    }

    private void Send<T>(T message)
    {
        if (!_ready || _client is not { } client)
        {
            return;
        }
        try
        {
            client.Send(CwKeyWire.Json(message));
        }
        catch (Exception ex)
        {
            Dropped(client, Problem(ex));
        }
    }

    /// Ends the session: cw_bye as the stream's last data, then a FIN — the
    /// Pi keys up on either.
    private void CloseSession(string reason)
    {
        if (_client is not { } client)
        {
            return;
        }
        AppLog.Write($"cw-key: session closed: {reason}");
        var wasReady = _ready;
        _client = null;
        _ready = false;
        _piStatus = null;
        if (wasReady)
        {
            try
            {
                client.Finish(CwKeyWire.Json(new CwKeyWire.Bye(++_seq)));
            }
            catch (Exception ex)
            {
                AppLog.Write($"cw-key: cw_bye not sent: {ex.Message}");
            }
        }
        client.Dispose();
    }

    private void OnSourceEvent(CwKeySourceEvent sourceEvent) => _thread.Post(() => Ingest(sourceEvent));

    private void Ingest(CwKeySourceEvent sourceEvent)
    {
        if (_shutDown)
        {
            return;
        }
        if (sourceEvent.Link is { } link)
        {
            _link = link;
            if (!link.IsConnected)
            {
                _operatorKeyDown = false;
            }
            Reconcile();
            return;
        }
        if (sourceEvent.Line is not { } line)
        {
            return;
        }
        switch (line.Kind)
        {
            case CwKeyLineKind.Banner:
                _operatorKeyDown = false;
                _deviceClock.Reset();
                _feedback.ClearHistory();
                if (Ready)
                {
                    SendHello();   // device restarted: new session on the Pi
                }
                break;
            case CwKeyLineKind.KeyDown or CwKeyLineKind.KeyUp:
                var down = line.Kind == CwKeyLineKind.KeyDown;
                var ms = line.DeviceMs!.Value;
                _operatorKeyDown = down;
                if (ReleaseWhenIdle is not null)
                {
                    if (down)
                    {
                        TakeForPress();
                    }
                    _lastKeyAt = Environment.TickCount64;
                    if (_inUse && !Ready)
                    {
                        _early.Add((ms, down));
                    }
                }
                Send(new CwKeyWire.Key(++_seq, ms, down ? "down" : "up"));
                CheckFeedback(down, ms);
                break;
            case CwKeyLineKind.Heartbeat:
                _deviceClock.Unwrap(line.DeviceMs!.Value);
                Send(new CwKeyWire.Heartbeat(++_seq, line.DeviceMs!.Value));
                if (_inUse && !_operatorKeyDown && Environment.TickCount64 - _lastKeyAt > ReleaseWhenIdle?.TotalMilliseconds)
                {
                    _inUse = false;
                    Reconcile();
                }
                break;
            case CwKeyLineKind.Status:
                _deviceStatus = line.Status;
                _feedback.KeyerWpm = line.Status!.Wpm;
                break;
        }
        Publish();
    }

    private void CheckFeedback(bool down, uint ms)
    {
        var unwrapped = _deviceClock.Unwrap(ms);
        if (unwrapped.Restarted)
        {
            _feedback.ClearHistory();
        }
        if (!_armed || !_feedback.OperatorChanged(down, unwrapped.Ms / 1000.0))
        {
            return;
        }
        AppLog.Write("cw-key: RF feedback detected: the key input is following the rig's own keying — disarmed");
        _feedbackMessage = CwKeyingDriver.FeedbackMessage;
        _armed = false;
        Reconcile();   // cw_bye: the Pi keys up
    }

    private void Publish()
    {
        CwCutoff? cutoff;
        if (!_armed)
        {
            cutoff = CwCutoff.Disarmed;
        }
        else if (!_link.IsConnected)
        {
            cutoff = CwCutoff.LinkDown;
        }
        else if (_blockReason is { } reason)
        {
            cutoff = CwCutoff.Blocked(reason);
        }
        else if (!Ready || _piStatus is null)
        {
            cutoff = CwCutoff.Remote(_connectionError ?? Loc.S(_throughHub ? "cwRemoteKeyingDriver.connectingToTheHub" : "cwRemoteKeyingDriver.connectingToThePi"));
        }
        else
        {
            cutoff = _piStatus.Cutoff is { } piCutoff ? CwCutoff.Remote(piCutoff) : null;
        }
        var snapshot = new CwKeySnapshot
        {
            Link = _link,
            Armed = _armed,
            Keyed = Ready && (_piStatus?.Keyed ?? false),
            OperatorKeyDown = _operatorKeyDown,
            DeviceStatus = _deviceStatus,
            Cutoff = cutoff,
            Latch = _piStatus?.Latched is { } latched ? CwCutoff.Remote(latched) : null,
            KeyerError = _feedbackMessage ?? _piStatus?.Error ?? (_armed ? _connectionError : null),
        };
        if (snapshot == _lastSnapshot)
        {
            return;
        }
        _lastSnapshot = snapshot;
        _onSnapshot(snapshot);
    }
}
