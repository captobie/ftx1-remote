namespace FTX1RemoteWindows.Services.CwKey;

// Swift's CWKeyingSafety, CWStraightKeyEngine and CWFeedbackDetector. No
// threads or timers: the driver feeds events and host times, calls Tick at
// NextDeadline, and sets the key line to Keyed after every call.

public enum CwCutoffKind
{
    Disarmed,
    LinkDown,
    HeartbeatTimeout,
    KeyerUnavailable,
    Blocked,
    MaxKeyDown,
    /// Reported by the far end (the Pi's keyer), as display text.
    Remote,
}

public sealed record CwCutoff(CwCutoffKind Kind, string Reason = "")
{
    public static readonly CwCutoff Disarmed = new(CwCutoffKind.Disarmed);
    public static readonly CwCutoff LinkDown = new(CwCutoffKind.LinkDown);
    public static readonly CwCutoff HeartbeatTimeout = new(CwCutoffKind.HeartbeatTimeout);
    public static readonly CwCutoff KeyerUnavailable = new(CwCutoffKind.KeyerUnavailable);
    public static readonly CwCutoff MaxKeyDown = new(CwCutoffKind.MaxKeyDown);
    public static CwCutoff Blocked(string reason) => new(CwCutoffKind.Blocked, reason);
    public static CwCutoff Remote(string reason) => new(CwCutoffKind.Remote, reason);

    /// For the UI.
    public string Description => Kind switch
    {
        CwCutoffKind.Disarmed => Loc.S("cwKeyingSafety.notArmed"),
        CwCutoffKind.LinkDown => Loc.S("cwKeyingSafety.keyInterfaceNotConnected"),
        CwCutoffKind.HeartbeatTimeout => Loc.S("cwKeyingSafety.keyInterfaceStoppedResponding"),
        CwCutoffKind.KeyerUnavailable => Loc.S("cwKeyingSafety.keyingPortNotOpen"),
        CwCutoffKind.MaxKeyDown => Loc.S("cwKeyingSafety.keyHeldTooLong"),
        _ => Reason,
    };
}

/// Whether the keying line may be down. The operator's played-out key only
/// keys the rig while armed, the interface is heard from, the port works and
/// nothing blocks transmitting. Latch: a hold that was refused or cut off
/// stays up until the next key-up, even if the condition comes back.
public sealed class CwKeyingSafety
{
    public const double DefaultHeartbeatTimeout = 0.5;
    public const double DefaultMaxKeyDown = 5.0;

    public double HeartbeatTimeout { get; set; }
    public double MaxKeyDown { get; set; }

    public bool Armed { get; private set; }
    public bool LinkUp { get; private set; }
    public bool KeyerReady { get; private set; }
    public string? BlockReason { get; private set; }
    /// The operator's key, as played out.
    public bool Requested { get; private set; }
    /// The keying line's state.
    public bool Keyed { get; private set; }
    public CwCutoff? Latch { get; private set; }

    private double? _lastHeard;
    private bool _heartbeatExpired;
    private double? _keyedSince;

    public CwKeyingSafety(double heartbeatTimeout = DefaultHeartbeatTimeout, double maxKeyDown = DefaultMaxKeyDown)
    {
        HeartbeatTimeout = heartbeatTimeout;
        MaxKeyDown = maxKeyDown;
    }

    public void SetArmed(bool armed, double now)
    {
        Armed = armed;
        Update(now);
    }

    public void SetLinkUp(bool up, double now)
    {
        LinkUp = up;
        if (!up)
        {
            _lastHeard = null;
        }
        Update(now);
    }

    /// Any line received from the interface, at its receive time.
    public void Heard(double time, double now)
    {
        _lastHeard = Math.Max(_lastHeard ?? time, time);
        Update(now);
    }

    public void SetKeyerReady(bool ready, double now)
    {
        KeyerReady = ready;
        Update(now);
    }

    /// Null when transmitting is allowed, else why not.
    public void SetBlockReason(string? reason, double now)
    {
        BlockReason = reason;
        Update(now);
    }

    public void Request(bool down, double now)
    {
        Requested = down;
        if (!down)
        {
            Latch = null;
        }
        Update(now);
    }

    public void Tick(double now) => Update(now);

    /// The first condition currently stopping keying, ignoring the latch.
    public CwCutoff? Cutoff(double now)
    {
        if (!Armed) return CwCutoff.Disarmed;
        if (!KeyerReady) return CwCutoff.KeyerUnavailable;
        if (!LinkUp) return CwCutoff.LinkDown;
        if (_lastHeard is not { } heard || now - heard >= HeartbeatTimeout) return CwCutoff.HeartbeatTimeout;
        return BlockReason is { } reason ? CwCutoff.Blocked(reason) : null;
    }

    /// When Tick next has to run for a timeout to fire on time.
    public double? NextDeadline
    {
        get
        {
            double? heartbeat = LinkUp && !_heartbeatExpired && _lastHeard is { } heard ? heard + HeartbeatTimeout : null;
            double? keyDown = Keyed && _keyedSince is { } since ? since + MaxKeyDown : null;
            return CwDeadline.Earliest(heartbeat, keyDown);
        }
    }

    private void Update(double now)
    {
        _heartbeatExpired = _lastHeard is not { } heard || now - heard >= HeartbeatTimeout;
        if (Requested && Latch is null)
        {
            if (Cutoff(now) is { } cutoff)
            {
                Latch = cutoff;
            }
            else if (Keyed && _keyedSince is { } since && now - since >= MaxKeyDown)
            {
                Latch = CwCutoff.MaxKeyDown;
            }
        }
        var shouldKey = Requested && Latch is null;
        if (shouldKey != Keyed)
        {
            Keyed = shouldKey;
            _keyedSince = shouldKey ? now : null;
        }
    }
}

public static class CwDeadline
{
    public static double? Earliest(double? a, double? b) =>
        a is null ? b : b is null ? a : Math.Min(a.Value, b.Value);
}

/// Key events in, keying-line state out: device clock unwrap → clock sync →
/// jitter buffer → safety.
public sealed class CwStraightKeyEngine
{
    public CwKeyingSafety Safety { get; }
    public CwJitterBuffer Buffer { get; }
    private readonly CwDeviceClockUnwrapper _clock = new();
    private readonly CwClockSync _sync = new();
    private bool _sessionStarted;

    public CwKeyLinkState Link { get; private set; } = CwKeyLinkState.Closed;
    public CwKeyDeviceStatus? DeviceStatus { get; private set; }
    public int RestartCount { get; private set; }
    /// RF feedback check: a trip disarms the engine until re-armed.
    public CwFeedbackDetector Feedback { get; }
    public bool FeedbackDetected => Feedback.Tripped;

    public CwStraightKeyEngine(double playoutDelay = CwJitterBuffer.DefaultPlayoutDelay,
        double heartbeatTimeout = CwKeyingSafety.DefaultHeartbeatTimeout,
        double maxKeyDown = CwKeyingSafety.DefaultMaxKeyDown)
    {
        Buffer = new CwJitterBuffer(playoutDelay);
        Feedback = new CwFeedbackDetector(playoutDelay);
        Safety = new CwKeyingSafety(heartbeatTimeout, maxKeyDown);
    }

    public bool Keyed => Safety.Keyed;
    public bool OperatorKeyDown => Safety.Requested;
    public double? NextDeadline => CwDeadline.Earliest(Buffer.NextDeadline, Safety.NextDeadline);

    public void SetPlayoutDelay(double seconds)
    {
        Buffer.PlayoutDelay = seconds;
        Feedback.LoopDelay = seconds;
    }

    public void SetMaxKeyDown(double seconds, double now)
    {
        Safety.MaxKeyDown = seconds;
        Safety.Tick(now);
    }

    public void SetArmed(bool armed, double now)
    {
        if (armed)
        {
            Feedback.Reset();
        }
        Safety.SetArmed(armed, now);
    }

    public void SetKeyerReady(bool ready, double now) => Safety.SetKeyerReady(ready, now);

    public void SetBlockReason(string? reason, double now) => Safety.SetBlockReason(reason, now);

    public void Ingest(CwKeySourceEvent sourceEvent, double now)
    {
        if (sourceEvent.Link is { } link)
        {
            Link = link;
            if (!link.IsConnected)
            {
                Restart(now);
            }
            Safety.SetLinkUp(link.IsConnected, now);
        }
        else if (sourceEvent.Line is { } line)
        {
            Ingest(line, sourceEvent.HostReceived, now);
        }
        Tick(now);
    }

    /// Plays out what's due. A late call that finds a down and its up both
    /// due leaves only the final state: the element is dropped rather than
    /// sent as a glitch.
    public void Tick(double now)
    {
        foreach (var transition in Buffer.PopDue(now))
        {
            Safety.Request(transition.Down, transition.PlayAt);
        }
        Safety.Tick(now);
    }

    private void Ingest(CwKeyLine line, double received, double now)
    {
        if (line.Kind == CwKeyLineKind.Banner)
        {
            // A (re)booted device: its clock restarts at 0.
            if (_sessionStarted)
            {
                RestartCount++;
            }
            Restart(now);
        }
        if (line.Status is { } status)
        {
            DeviceStatus = status;
            Feedback.KeyerWpm = status.Wpm;
        }
        if (line.DeviceMs is not { } deviceMs)
        {
            Safety.Heard(received, now);
            return;
        }
        var unwrapped = _clock.Unwrap(deviceMs);
        _sessionStarted = true;
        if (unwrapped.Restarted)
        {
            RestartCount++;
            Restart(now, keepingClock: true);
        }
        _sync.Add(unwrapped.Ms, received);
        Safety.Heard(received, now);
        if (_sync.Offset is not { } offset || line.Kind is not (CwKeyLineKind.KeyDown or CwKeyLineKind.KeyUp))
        {
            return;
        }
        var down = line.Kind == CwKeyLineKind.KeyDown;
        Buffer.Enqueue(down, unwrapped.Ms, offset, now);
        if (Feedback.OperatorChanged(down, unwrapped.Ms / 1000.0))
        {
            // The rig is keying itself through the key lead: stop.
            Buffer.Flush();
            Safety.SetArmed(false, now);
        }
    }

    /// Forgets the device session, releasing the operator's key.
    private void Restart(double now, bool keepingClock = false)
    {
        if (!keepingClock)
        {
            _clock.Reset();
            _sessionStarted = false;
        }
        _sync.Reset();
        Buffer.Flush();
        Feedback.ClearHistory();   // a new clock; a trip stays until re-armed
        if (Safety.Requested)
        {
            Safety.Request(false, now);
        }
    }
}

/// Spots RF feedback: the rig's own transmission coming back as key presses
/// one loop later. Trips on RequiredPeriods consecutive mark periods that are
/// steady within Spread on both edges and lie between the playout delay and
/// delay + MaxTransport — unless the marks look like the interface's own
/// iambic keyer at KeyerWpm.
public sealed class CwFeedbackDetector
{
    public const double DefaultSpread = 0.006;
    public const int DefaultRequiredPeriods = 4;
    public const double DefaultMaxTransport = 0.25;
    public const double KeyerTolerance = 0.003;

    public double LoopDelay { get; set; }
    public int? KeyerWpm { get; set; }
    public bool Tripped { get; private set; }

    private readonly double _spread;
    private readonly int _requiredPeriods;
    private readonly double _maxTransport;
    private readonly List<(double Down, double Up)> _marks = [];
    private double? _openDown;

    public CwFeedbackDetector(double loopDelay, double spread = DefaultSpread,
        int requiredPeriods = DefaultRequiredPeriods, double maxTransport = DefaultMaxTransport)
    {
        LoopDelay = loopDelay;
        _spread = spread;
        _requiredPeriods = requiredPeriods;
        _maxTransport = maxTransport;
    }

    /// The operator's key changed at time (interface seconds, unwrapped).
    /// Returns true once tripped.
    public bool OperatorChanged(bool down, double time)
    {
        if (down)
        {
            _openDown = time;
            return Tripped;
        }
        if (_openDown is not { } start)
        {
            return Tripped;
        }
        _openDown = null;
        _marks.Add((start, time));
        if (_marks.Count > _requiredPeriods + 1)
        {
            _marks.RemoveRange(0, _marks.Count - _requiredPeriods - 1);
        }
        if (_marks.Count != _requiredPeriods + 1)
        {
            return Tripped;
        }
        var downPeriods = _marks.Zip(_marks.Skip(1), (a, b) => b.Down - a.Down).ToList();
        var upPeriods = _marks.Zip(_marks.Skip(1), (a, b) => b.Up - a.Up).ToList();
        if (downPeriods.Concat(upPeriods).All(p => p >= LoopDelay && p <= LoopDelay + _maxTransport)
            && downPeriods.Max() - downPeriods.Min() <= _spread
            && upPeriods.Max() - upPeriods.Min() <= _spread
            && !LooksLikeKeyer())
        {
            Tripped = true;
        }
        return Tripped;
    }

    private bool LooksLikeKeyer()
    {
        if (KeyerWpm is not { } wpm || wpm <= 0)
        {
            return false;
        }
        var dit = 1.2 / wpm;
        static bool Near(double value, double target) => Math.Abs(value - target) <= KeyerTolerance;
        return _marks.All(m => Near(m.Up - m.Down, dit) || Near(m.Up - m.Down, 3 * dit))
            && _marks.Zip(_marks.Skip(1), (a, b) => b.Down - a.Up).All(gap => Near(gap, dit));
    }

    /// Forgets the marks but not a trip.
    public void ClearHistory()
    {
        _marks.Clear();
        _openDown = null;
    }

    public void Reset()
    {
        ClearHistory();
        Tripped = false;
    }
}
