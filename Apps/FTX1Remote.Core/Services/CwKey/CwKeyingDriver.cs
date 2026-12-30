namespace FTX1RemoteWindows.Services.CwKey;

/// What the window shows.
public sealed record CwKeySnapshot
{
    public CwKeyLinkState Link { get; init; } = CwKeyLinkState.Closed;
    public bool Armed { get; init; }
    /// The keying line.
    public bool Keyed { get; init; }
    /// The operator's key, as played out.
    public bool OperatorKeyDown { get; init; }
    /// What currently stops keying (null = would key).
    public CwCutoff? Cutoff { get; init; }
    /// The cutoff holding the current press up until the key is released.
    public CwCutoff? Latch { get; init; }
    public string? KeyerError { get; init; }
    public CwKeyDeviceStatus? DeviceStatus { get; init; }
    public int RestartCount { get; init; }
}

/// What CwKeyController drives: the local RTS/DTR driver below, or
/// CwRemoteKeyingDriver (keying on the Pi).
public interface ICwKeyingDriver
{
    void Start();
    void SetArmed(bool armed);
    void SetBlockReason(string? reason);
    void SetPlayoutDelay(double seconds);
    void SetMaxKeyDown(double seconds);
    /// Unkeys and closes everything, synchronously. The driver does nothing
    /// after this.
    void Shutdown();
}

/// Runs a CwStraightKeyEngine against real time (Swift's CWKeyingDriver):
/// consumes a key source's events, sets the keyer line after every change and
/// wakes at the engine's next deadline, all on one CwKeyThread so the UI can't
/// delay a transition.
///
/// The keyer is opened when armed and closed when disarmed. Every key-up is
/// confirmed; if setting or confirming the line fails, keying stops and the
/// keyer is retried until the line reads up — through disarm, with arming
/// refused meanwhile.
public sealed class CwKeyingDriver : ICwKeyingDriver
{
    public const double ReleaseRetry = 0.02;
    public const int ReleaseReopenEvery = 5;

    public static string FeedbackMessage => Loc.S("cwKeyingDriver.rfFeedbackDetectedThe");

    private sealed class Releasing
    {
        public required ICwKeyer Keyer;
        public required string Reason;
        public int Tries;
        public double Since;
        public double NextAt;
        public double LoggedAt;
    }

    private readonly ICwKeySource _source;
    private readonly Func<ICwKeyer?> _makeKeyer;
    private readonly Action<CwKeySnapshot> _onSnapshot;
    private readonly ICwHostClock _clock = CwMonotonicClock.Shared;
    private readonly CwKeyThread _thread;

    // Thread-confined.
    private readonly CwStraightKeyEngine _engine;
    private ICwKeyer? _keyer;
    private bool _lineKeyed;
    private string? _keyerError;
    private CwKeySnapshot? _lastSnapshot;
    private Releasing? _releasing;
    private bool _started;
    private bool _shutDown;

    /// makeKeyer builds the keyer for the current settings each time the
    /// driver is armed (null = none configured: arming fails). onSnapshot
    /// runs on the driver's thread.
    public CwKeyingDriver(ICwKeySource source, Func<ICwKeyer?> makeKeyer, Action<CwKeySnapshot> onSnapshot,
        CwStraightKeyEngine? engine = null)
    {
        _source = source;
        _makeKeyer = makeKeyer;
        _onSnapshot = onSnapshot;
        _engine = engine ?? new CwStraightKeyEngine();
        _thread = new CwKeyThread("cw-keying", TimerFired);
    }

    public void Start() => _thread.Post(() =>
    {
        if (_started || _shutDown)
        {
            return;
        }
        _started = true;
        _source.Event += OnSourceEvent;
        _source.Start();
        Update();
    });

    public void SetArmed(bool armed) => _thread.Post(() =>
    {
        if (_shutDown)
        {
            return;
        }
        if (armed)
        {
            Arm();
        }
        else
        {
            var now = _clock.Now();
            _engine.SetArmed(false, now);
            Apply();
            CloseKeyer();
            _engine.SetKeyerReady(false, now);
            AppLog.Write("cw-key: disarmed");
        }
        Update();
    });

    private void Arm()
    {
        if (_keyer is not null)
        {
            return;
        }
        if (_releasing is not null)
        {
            _keyerError = Loc.S("cwKeyingDriver.stillReleasingTheKeying");
            return;
        }
        if (_makeKeyer() is not { } keyer)
        {
            _keyerError = Loc.S("cwKeyingDriver.noKeyingPortSelected");
            return;
        }
        try
        {
            keyer.Open();
        }
        catch (Exception ex)
        {
            _keyerError = ex.Message;
            AppLog.Write($"cw-key: arming failed: {ex.Message}");
            return;
        }
        _keyer = keyer;
        _lineKeyed = false;
        _keyerError = null;
        var now = _clock.Now();
        _engine.SetKeyerReady(true, now);
        _engine.SetArmed(true, now);
        AppLog.Write("cw-key: armed");
    }

    public void SetBlockReason(string? reason) => _thread.Post(() =>
    {
        _engine.SetBlockReason(reason, _clock.Now());
        Update();
    });

    public void SetPlayoutDelay(double seconds) => _thread.Post(() =>
    {
        _engine.SetPlayoutDelay(seconds);
        Update();
    });

    public void SetMaxKeyDown(double seconds) => _thread.Post(() =>
    {
        _engine.SetMaxKeyDown(seconds, _clock.Now());
        Update();
    });

    public void Shutdown()
    {
        _thread.Invoke(() =>
        {
            _shutDown = true;
            _engine.SetArmed(false, _clock.Now());
            Apply();
            CloseKeyer();
            // Don't quit with a line we couldn't confirm up (bounded; closing
            // the port drops it anyway).
            var giveUp = _clock.Now() + 3;
            while (_releasing is not null && _clock.Now() < giveUp)
            {
                ReleaseTick(_clock.Now());
                if (_releasing is not null)
                {
                    Thread.Sleep((int)(ReleaseRetry * 1000));
                }
            }
            _source.Event -= OnSourceEvent;
            _source.Stop();
            _thread.Schedule(null);
        });
        _thread.Dispose();
    }

    // Thread-confined from here on.

    private void OnSourceEvent(CwKeySourceEvent sourceEvent) => _thread.Post(() =>
    {
        if (_shutDown)
        {
            return;
        }
        if (sourceEvent.Link is { } link)
        {
            AppLog.Write($"cw-key: link {link.Phase} {link.DeviceId}{link.Message}");
        }
        _engine.Ingest(sourceEvent, _clock.Now());
        HandleFeedback();
        Update();
    });

    /// The engine disarmed itself on RF feedback: finish the disarm here.
    private void HandleFeedback()
    {
        if (!_engine.FeedbackDetected || _keyer is null)
        {
            return;
        }
        AppLog.Write("cw-key: RF feedback detected: the key input is following the rig's own keying — disarmed");
        Apply();
        CloseKeyer();
        _engine.SetKeyerReady(false, _clock.Now());
        _keyerError = FeedbackMessage;
    }

    private void TimerFired()
    {
        if (_shutDown)
        {
            return;
        }
        var now = _clock.Now();
        if (_engine.NextDeadline is { } due && now - due > 0.005)
        {
            AppLog.Write($"cw-key: timer late by {(now - due) * 1000:0.0} ms");
        }
        ReleaseTick(now);
        _engine.Tick(now);
        Update();
    }

    /// Applies the engine's key state, reschedules the timer, publishes.
    private void Update()
    {
        Apply();
        _thread.Schedule(CwDeadline.Earliest(_engine.NextDeadline, _releasing?.NextAt));
        Publish();
    }

    private void Apply()
    {
        var wanted = _engine.Keyed;
        if (wanted == _lineKeyed)
        {
            return;
        }
        if (_keyer is not { } keyer)
        {
            _lineKeyed = false;
            return;
        }
        try
        {
            if (wanted)
            {
                keyer.SetKeyed(true);
            }
            else
            {
                keyer.Release();   // read back
            }
            _lineKeyed = wanted;
        }
        catch (Exception ex)
        {
            // The line state is unknown: stop keying until re-armed, and keep
            // at it until the line reads up.
            AppLog.Write($"cw-key: keying failed: {ex.Message}");
            _keyer = null;
            _lineKeyed = false;
            StartReleasing(keyer, ex.Message);
            _engine.SetKeyerReady(false, _clock.Now());
        }
    }

    /// Closes the keyer with its line confirmed up, else keeps it for
    /// ReleaseTick.
    private void CloseKeyer()
    {
        _lineKeyed = false;
        if (_keyer is not { } keyer)
        {
            return;
        }
        _keyer = null;
        try
        {
            keyer.Release();
            keyer.Close();
        }
        catch (Exception ex)
        {
            StartReleasing(keyer, ex.Message);
        }
    }

    private void StartReleasing(ICwKeyer keyer, string reason)
    {
        var now = _clock.Now();
        AppLog.Write($"cw-key: releasing the keying line ({reason})");
        _keyerError = Loc.F("cwKeyingDriver.keyingPortFailedReleasing", reason);
        _releasing = new Releasing { Keyer = keyer, Reason = reason, Since = now, NextAt = now, LoggedAt = now };
    }

    private void ReleaseTick(double now)
    {
        if (_releasing is not { } entry || now < entry.NextAt)
        {
            return;
        }
        entry.Tries++;
        try
        {
            if (entry.Tries % ReleaseReopenEvery == 0)
            {
                entry.Keyer.Reopen();
            }
            entry.Keyer.Release();
        }
        catch (Exception ex)
        {
            entry.NextAt = now + ReleaseRetry;
            if (now - entry.LoggedAt >= 1)
            {
                entry.LoggedAt = now;
                AppLog.Write($"cw-key: keying line still not confirmed up after {entry.Tries} tries: {ex.Message}");
                _keyerError = Loc.P("cwKeyingDriver.keyingPortFailedStill", entry.Tries, entry.Reason);
            }
            return;
        }
        entry.Keyer.Close();
        _releasing = null;
        AppLog.Write($"cw-key: keying line released and confirmed after {entry.Tries} tries ({(now - entry.Since) * 1000:0} ms)");
        _keyerError = Loc.F("cwKeyingDriver.keyingPortFailedThe", entry.Reason);
    }

    private void Publish()
    {
        var snapshot = new CwKeySnapshot
        {
            Link = _engine.Link,
            Armed = _engine.Safety.Armed,
            Keyed = _lineKeyed,
            OperatorKeyDown = _engine.OperatorKeyDown,
            Cutoff = _engine.Safety.Cutoff(_clock.Now()),
            Latch = _engine.Safety.Latch,
            KeyerError = _keyerError,
            DeviceStatus = _engine.DeviceStatus,
            RestartCount = _engine.RestartCount,
        };
        if (snapshot == _lastSnapshot)
        {
            return;
        }
        _lastSnapshot = snapshot;
        _onSnapshot(snapshot);
    }
}
