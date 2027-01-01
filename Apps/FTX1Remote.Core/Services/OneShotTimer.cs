namespace FTX1RemoteWindows.Services;

/// Runs an action once after a delay, on the SynchronizationContext it was created on.
/// Once stopped there, it no longer runs, even if it was already on its way.
internal sealed class OneShotTimer
{
    private readonly Timer _timer;
    private bool _stopped;

    public OneShotTimer(TimeSpan delay, Action action)
    {
        var context = SynchronizationContext.Current
            ?? throw new InvalidOperationException("A OneShotTimer needs a SynchronizationContext to run on.");
        _timer = new Timer(_ => context.Post(_ =>
        {
            if (!_stopped)
            {
                Stop();
                action();
            }
        }, null));
        _timer.Change(delay < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : delay, Timeout.InfiniteTimeSpan);
    }

    public void Stop()
    {
        _stopped = true;
        _timer.Dispose();
    }
}
