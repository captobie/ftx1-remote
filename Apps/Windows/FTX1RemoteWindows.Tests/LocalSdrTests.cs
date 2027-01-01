using System.Collections.Concurrent;
using System.Text.Json;
using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// What the SDR windows of the Windows and Linux apps share.
public class LocalSdrTests
{
    /// One thread's loop, as a window has.
    private sealed class Loop : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Work, object? State)> _queue = [];

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public static void Run(Func<Task> work)
        {
            var (before, loop) = (Current, new Loop());
            SetSynchronizationContext(loop);
            try
            {
                var task = work();
                task.ContinueWith(_ => loop._queue.CompleteAdding(), TaskScheduler.Default);
                foreach (var (next, state) in loop._queue.GetConsumingEnumerable())
                {
                    next(state);
                }
                task.GetAwaiter().GetResult();
            }
            finally
            {
                SetSynchronizationContext(before);
            }
        }
    }

    [Fact]
    public void AOneShotTimerRunsOnceOnItsThread() => Loop.Run(async () =>
    {
        var thread = Environment.CurrentManagedThreadId;
        var runs = new List<int>();
        _ = new OneShotTimer(TimeSpan.FromMilliseconds(20), () => runs.Add(Environment.CurrentManagedThreadId));
        _ = new OneShotTimer(TimeSpan.Zero, () => runs.Add(Environment.CurrentManagedThreadId));
        for (var i = 0; runs.Count < 2 && i < 250; i++)
        {
            await Task.Delay(20);
        }
        await Task.Delay(100);
        Assert.Equal([thread, thread], runs);
    });

    [Fact]
    public void AStoppedOneShotTimerDoesNotRun() => Loop.Run(async () =>
    {
        var ran = false;
        var timer = new OneShotTimer(TimeSpan.FromMilliseconds(5), () => ran = true);
        Thread.Sleep(100);   // it is on its way: waiting for this thread
        timer.Stop();
        await Task.Delay(50);
        Assert.False(ran);
    });

    /// The Windows app's settings file from before they moved.
    [Fact]
    public void ReadsTheSettingsAsTheyWere()
    {
        var data = JsonSerializer.Deserialize<LocalSdrData>("""
            {"Host":" kiwi.local ","Enabled":null,"FrequencyHz":7100000,"Mode":"lsb","Passbands":{"lsb":[-2400,-200]},
             "Receiver":{"Agc":false},"FollowSide":"sub","RtlHost":"pi:1234","Display":2}
            """)!;
        Assert.Equal((7_100_000, "lsb", "sub"), (data.FrequencyHz, data.Mode, data.FollowSide));
        Assert.Equal([-2400, -200], data.Passbands["lsb"]);
        Assert.False(data.Receiver.Agc);
        Assert.Equal(("kiwi.local", "rtl_tcp://pi:1234"), (data.SavedHostPort, data.SavedRtlHostPort));
        Assert.True(data is { HasOwnKiwi: true, HasOwnRtl: true });
        Assert.DoesNotContain("Saved", JsonSerializer.Serialize(data));
        data.Enabled = false;
        Assert.False(data.HasOwnKiwi);

        data = JsonSerializer.Deserialize<LocalSdrData>("""{"Host":null,"Passbands":{"usb":null},"Receiver":null,"RtlHost":null}""")!;
        data.Mend();
        Assert.True(data is { Host: "", RtlHost: "", Receiver: not null } && data.Passbands.Count == 0);
    }

    [Theory]
    [InlineData("14074", 14_074_000)]
    [InlineData(" 7100,5 ", 7_100_500)]
    [InlineData("7.030125", 7_030)]
    [InlineData("", null)]
    [InlineData("-5", null)]
    [InlineData("1e12", null)]
    [InlineData("NaN", null)]
    public void ReadsAFrequencyInKilohertz(string text, int? hz) => Assert.Equal(hz, SdrTexts.ParseKHz(text));

    [Theory]
    [InlineData(-73, "S9")]
    [InlineData(-53.2, "S9+20")]
    [InlineData(-79, "S8")]
    [InlineData(-140, "S0")]
    public void SaysTheStrengthInSUnits(double dbm, string units) => Assert.Equal(units, SdrTexts.SUnits(dbm));
}
