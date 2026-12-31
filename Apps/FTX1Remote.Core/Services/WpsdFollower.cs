namespace FTX1RemoteWindows.Services;

/// Keeps RigState's C4FM caller and reflector up to date from the WPSD
/// hotspot while a <see cref="RigSession"/> has either side in C4FM (the Mac's
/// updateWPSDMonitorState): there's one hotspot, whichever VFO happens to be
/// listening to it. Looks after every poll, so a changed setting or mode
/// takes effect without reconnecting. Belongs to the session's thread.
public sealed class WpsdFollower
{
    private readonly RigSession _session;
    private readonly Func<string?> _host;
    private readonly WpsdCallsignMonitor _monitor;
    /// True while the lookup is meant to be running; its updates are dropped
    /// otherwise, so a reply already in flight when it stopped can't bring a
    /// caller back.
    private bool _active;
    private bool _stopped;

    /// <param name="host">The hotspot; null or empty = off.</param>
    public WpsdFollower(RigSession session, Func<string?> host, Func<TimeSpan> callerInterval, Func<TimeSpan> reflectorInterval)
    {
        _session = session;
        _host = host;
        _monitor = new WpsdCallsignMonitor(callerInterval, reflectorInterval);
        var context = SynchronizationContext.Current
            ?? throw new InvalidOperationException("WpsdFollower needs the session's SynchronizationContext");
        _monitor.CallsignUpdated += callsign => context.Post(_ => Show("caller", callsign, _session.State.C4fmCallsign,
            value => _session.State.C4fmCallsign = value), null);
        _monitor.ReflectorUpdated += reflector => context.Post(_ => Show("reflector", reflector, _session.State.C4fmReflector,
            value => _session.State.C4fmReflector = value), null);
        session.Changed += change =>
        {
            if (change is RigChange.Session or RigChange.PollDone)
            {
                Update();
            }
        };
    }

    /// The caller or reflector may have changed, or the lookup stopped.
    public event Action? Updated;

    /// Starts or stops the lookup to match the settings and the rig; nothing
    /// if it already does.
    public void Update()
    {
        if (!_stopped && _session.Client is not null && _host() is { Length: > 0 } host
            && (_session.State.MainIsC4fm == true || _session.State.SubIsC4fm == true))
        {
            _active = true;
            _monitor.Start(host);
        }
        else
        {
            _active = false;
            _monitor.Stop();
            if (_session.Hub is null)   // whose own lookup they are
            {
                _session.State.C4fmCallsign = null;
                _session.State.C4fmReflector = null;
            }
        }
        Updated?.Invoke();
    }

    /// After a settings change: new intervals don't wait out an old delay.
    public void Restart()
    {
        _monitor.Stop();
        Update();
    }

    public void RefreshReflector() => _monitor.RefreshReflector();

    /// For good: the program is closing.
    public void Stop()
    {
        _stopped = true;
        _active = false;
        _monitor.Stop();
    }

    private void Show(string what, string? value, string? shown, Action<string?> set)
    {
        if (!_active)
        {
            return;
        }
        if (value != shown)
        {
            AppLog.Write($"wpsd: {what} {value ?? "none"}");
        }
        set(value);
        Updated?.Invoke();
    }
}
