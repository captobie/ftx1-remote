namespace FTX1RemoteWindows.Services;

/// A repeating timer whose ticks run on the SynchronizationContext it was
/// created on. A tick that is still waiting to run there isn't queued twice.
internal sealed class RigPollTimer
{
    private readonly SynchronizationContext _context = SynchronizationContext.Current
        ?? throw new InvalidOperationException("A RigSession needs a SynchronizationContext to run on.");
    private readonly Func<Task> _tick;
    private readonly Timer _timer;
    private volatile bool _running;
    private int _queued;

    public RigPollTimer(Func<Task> tick)
    {
        _tick = tick;
        _timer = new Timer(_ => Fire());
    }

    /// A new value counts from the next tick on; the one already pending keeps
    /// its time. The recordings pin this: it's how the window's own timer
    /// (WinUI's DispatcherQueueTimer) did it.
    public TimeSpan Interval { get; set; } = TimeSpan.FromMilliseconds(500);

    public void Start()
    {
        _running = true;
        _timer.Change(Interval, Timeout.InfiniteTimeSpan);
    }

    public void Stop()
    {
        _running = false;
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private void Fire()
    {
        if (!_running)
        {
            return;
        }
        _timer.Change(Interval, Timeout.InfiniteTimeSpan);
        if (Interlocked.Exchange(ref _queued, 1) == 0)
        {
            _context.Post(async _ =>
            {
                Volatile.Write(ref _queued, 0);
                if (_running)
                {
                    await _tick();
                }
            }, null);
        }
    }
}
