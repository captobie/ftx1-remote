using System.Collections.Concurrent;
using System.Diagnostics;
using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

public sealed class TransmitHoldTests
{
    /// Runs what is posted when the test says so.
    private sealed class Queue : SynchronizationContext
    {
        private readonly ConcurrentQueue<Action> _posted = new();
        public override void Post(SendOrPostCallback d, object? state) => _posted.Enqueue(() => d(state));

        public void RunWaiting()
        {
            while (_posted.TryDequeue(out var action))
            {
                action();
            }
        }
    }

    private readonly Queue _queue = new();

    private TransmitHold Make(double cwSeconds)
    {
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_queue);
        try
        {
            return new TransmitHold(() => cwSeconds);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }
    }

    private TimeSpan UntilReleased(TransmitHold hold)
    {
        var clock = Stopwatch.StartNew();
        while (hold.IsHeld && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            Thread.Sleep(5);
            _queue.RunWaiting();
        }
        Assert.False(hold.IsHeld);
        return clock.Elapsed;
    }

    [Fact]
    public void ItLetsGoAWhileAfterPttAndLaterInCw()
    {
        var hold = Make(cwSeconds: 1);
        var changes = 0;
        hold.Changed += () => changes++;
        hold.Update(ptt: true, cw: false);
        Assert.True(hold.IsHeld);
        hold.Update(ptt: false, cw: false);
        Assert.True(hold.IsHeld);
        Assert.InRange(UntilReleased(hold).TotalSeconds, 0.4, 0.95);
        Assert.Equal(2, changes);

        hold.Update(ptt: true, cw: true);
        hold.Update(ptt: false, cw: true);
        Assert.True(UntilReleased(hold).TotalSeconds > 0.9);
    }

    [Fact]
    public void AnotherWordKeepsItHeldAlsoWhenTheReleaseWasAlreadyWaiting()
    {
        var hold = Make(cwSeconds: 0.2);
        hold.Update(ptt: true, cw: true);
        hold.Update(ptt: false, cw: true);
        Thread.Sleep(400);   // the release is posted, not run
        hold.Update(ptt: true, cw: true);
        _queue.RunWaiting();
        Assert.True(hold.IsHeld);
        hold.Update(ptt: false, cw: true);
        _queue.RunWaiting();
        Assert.True(hold.IsHeld);
        UntilReleased(hold);

        hold.Update(ptt: true, cw: true);
        hold.Reset();
        Assert.False(hold.IsHeld);
    }
}
