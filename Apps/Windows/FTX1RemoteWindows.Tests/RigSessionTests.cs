using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// RigSession with no window, on a thread of its own as the Pi's hub runs it,
/// over the real client and the fake radio. What each command sends is in
/// Tests/RigRecordings; this is the rest.
public class RigSessionTests
{
    /// Runs the test on the session's thread, connected and polled once. The
    /// poll timer isn't running unless the test starts it.
    private static async Task RunAsync(Func<RigSession, FakeRigctld, Task> test, RigSessionOptions? options = null, params string[] panel)
    {
        using var server = new FakeRigctld();
        foreach (var action in panel)
        {
            server.Rig.FrontPanel(action);
        }
        using var context = new SingleThreadContext("rig session test");
        var run = context.InvokeAsync(async () =>
        {
            using var session = new RigSession(options ?? new RigSessionOptions());
            session.Changed += _ => Assert.True(context.IsCurrent);
            var client = new RigctldClient("127.0.0.1", server.Port);
            await client.ConnectAsync();
            session.Attach(client);
            await session.PollOnceAsync();
            await test(session, server);
        });
        await run.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static async Task UntilAsync(Func<bool> done, string what)
    {
        for (var i = 0; !done(); i++)
        {
            Assert.True(i < 500, "waited 10 s for " + what);
            await Task.Delay(20);
        }
    }

    [Fact]
    public Task TheFirstPollReadsEverything() => RunAsync((session, _) =>
    {
        Assert.True(session.IsConnected);
        Assert.True(session.State.FrequencyHz > 0);
        Assert.True(session.State.SecondaryFrequencyHz > 0);
        Assert.NotNull(session.State.Mode);
        Assert.NotNull(session.State.SubMode);
        Assert.NotNull(session.State.PowerLevel);
        Assert.NotNull(session.State.VoxGain);
        Assert.Equal((false, false, false), (session.SplitOn, session.TxSideSub, session.SingleReceive));
        return Task.CompletedTask;
    });

    [Fact]
    public Task PollsRunOnTheirOwnUntilStopped() => RunAsync(async (session, server) =>
    {
        var polls = 0;
        session.Changed += change => polls += change == RigChange.PollDone ? 1 : 0;
        session.StartPolling();
        await UntilAsync(() => polls >= 3, "three polls");
        session.StopPolling();
        await UntilAsync(() => server.Quiet > TimeSpan.FromMilliseconds(200), "the last poll to end");
        var sent = server.Count;
        await Task.Delay(200);
        Assert.Equal(sent, server.Count);
    }, new RigSessionOptions { PollIntervalMs = () => 40 });

    [Fact]
    public Task DisconnectingForgetsTheRadio() => RunAsync(async (session, server) =>
    {
        session.StartPolling();
        var changes = new List<RigChange>();
        session.Changed += changes.Add;
        session.StopPolling();
        var client = session.Detach();
        Assert.NotNull(client);
        await client.DisposeAsync();
        Assert.Contains(RigChange.Session, changes);
        Assert.False(session.IsConnected);
        Assert.Null(session.Menu.Client);
        Assert.Null(session.Filter.Client);
        Assert.Null(session.SplitOn);
        Assert.Null(session.State.VfoMemoryRaw);
        Assert.Null(session.State.MainIsC4fm);

        // Nothing is sent, and nothing fails, with no radio.
        var sent = server.Count;
        await session.PollOnceAsync();
        await session.SetMainFrequencyAsync(7_000_000);
        await session.SwapVfoAsync();
        await session.StartMemoryScanAsync(sub: false, up: true);
        await session.StopMemoryScanBeforeTransmitAsync();
        await Task.Delay(100);
        Assert.Equal(sent, server.Count);
    });

    [Fact]
    public Task DisconnectingInTheMiddleOfAPollIsHarmless() => RunAsync(async (session, _) =>
    {
        var polling = session.PollOnceAsync();
        await session.Detach()!.DisposeAsync();
        await polling;
        Assert.False(session.IsConnected);
        Assert.False(session.LinkLost);
    });

    [Fact]
    public Task ALostLinkIsReportedOnceAndComesBack() => RunAsync(async (session, server) =>
    {
        var seen = new List<bool>();
        session.Changed += change =>
        {
            if (change == RigChange.Link)
            {
                seen.Add(session.LinkLost);
            }
        };
        // rigctld is gone for a while, as when the Pi restarts it.
        server.Dispose();
        session.StartPolling();
        await UntilAsync(() => seen.Count >= 1, "the loss to show");
        using var back = new FakeRigctld(port: server.Port);
        await UntilAsync(() => seen.Count >= 2, "the link to come back");
        Assert.Equal([true, false], seen);
    }, new RigSessionOptions { PollIntervalMs = () => 100 });

    [Fact]
    public Task APollCutOffHalfwayStopsTryingToReconnect() => RunAsync(async (session, server) =>
    {
        server.Dispose();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await session.PollOnceAsync();
        Assert.True(session.LinkLost);
        // One failed try, 2 s at most; it was over 2 minutes on Windows.
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 6);
    }, new RigSessionOptions { SlowPollEvery = () => 1 });

    [Fact]
    public Task TheAppsSwapMovesTheAudioAndTheModes() => RunAsync(async (session, _) =>
    {
        var before = (session.State.FrequencyHz, session.State.SecondaryFrequencyHz, session.State.Mode, session.State.SubMode);
        await session.SwapVfoAsync();
        Assert.True(session.SwapTracker.Swapped);
        Assert.Equal(before.SecondaryFrequencyHz, session.State.FrequencyHz);
        Assert.Equal(before.FrequencyHz, session.State.SecondaryFrequencyHz);
        Assert.Equal((before.SubMode, before.Mode), (session.State.Mode, session.State.SubMode));
        // The poll reads the swapped pair: not a second swap.
        await session.PollOnceAsync();
        Assert.True(session.SwapTracker.Swapped);
    });

    [Fact]
    public Task ASwapAtTheRadioMovesTheAudio() => RunAsync(async (session, server) =>
    {
        server.Rig.FrontPanel("swap");
        await session.PollOnceAsync();
        Assert.True(session.SwapTracker.Swapped);
    });

    [Fact]
    public Task LeavingMemoryPutsTheVfoBack() => RunAsync(async (session, _) =>
    {
        var vfo = (session.State.FrequencyHz, session.State.Mode);
        await session.SetVfoMemoryModeAsync(true);
        await session.PollOnceAsync();
        Assert.Equal(11, session.State.VfoMemoryRaw);
        Assert.NotNull(session.State.MemoryChannel);
        await session.SetVfoMemoryModeAsync(false);
        await session.PollOnceAsync();
        Assert.Equal(vfo, (session.State.FrequencyHz, session.State.Mode));
        Assert.Null(session.State.MemoryChannel);
    });

    [Fact]
    public Task APollThatACommandOvertookDoesntUndoIt() => RunAsync(async (session, _) =>
    {
        var polling = session.PollOnceAsync();
        var entering = session.SetVfoMemoryModeAsync(true);
        await polling;
        Assert.Equal(11, session.State.VfoMemoryRaw);
        await entering;
    });

    [Fact]
    public Task AScanNeedsMemoryMode() => RunAsync(async (session, server) =>
    {
        var messages = new List<string>();
        session.Message += messages.Add;
        await session.StartMemoryScanAsync(sub: false, up: true);
        Assert.False(server.Rig.IsScanning);
        Assert.NotEqual("", Assert.Single(messages));
    });

    [Fact]
    public Task StoppingAScanPutsTheTransmitSideBack() => RunAsync(async (session, server) =>
    {
        await session.StartMemoryScanAsync(sub: true, up: true);
        Assert.True(server.Rig.IsScanning);
        Assert.True(session.TxSideSub);
        await session.StopMemoryScanFromButtonAsync();
        Assert.False(server.Rig.IsScanning);
        Assert.False(session.TxSideSub);
        await session.PollOnceAsync();
        Assert.Equal(MemoryScanState.Stopped, session.State.MemoryScan);
        Assert.Equal(0, await session.Client!.GetRawDigitAsync("FT"));
    }, null, "main memory", "sub memory");

    [Fact]
    public Task AScanStoppedToTransmitKeepsTheSideShown() => RunAsync(async (session, server) =>
    {
        await session.StartMemoryScanAsync(sub: true, up: true);
        await session.StopMemoryScanBeforeTransmitAsync();
        Assert.False(server.Rig.IsScanning);
        Assert.True(session.TxSideSub);
        Assert.Equal(1, await session.Client!.GetRawDigitAsync("FT"));
    }, null, "main memory", "sub memory");

    [Fact]
    public Task AProfileKeepsTheSlowReadsAway() => RunAsync(async (session, server) =>
    {
        session.ProfileBusy = true;
        var mark = server.Count;
        await session.PollOnceAsync();
        Assert.DoesNotContain("W FR; ;", server.Since(mark));
        session.ProfileBusy = false;
        mark = server.Count;
        await session.PollOnceAsync();
        Assert.Contains("W FR; ;", server.Since(mark));
    }, new RigSessionOptions { SlowPollEvery = () => 1 });

    [Fact]
    public Task APowerLevelJustSentIsntOverwritten()
    {
        var hold = false;
        return RunAsync(async (session, _) =>
        {
            var rig = session.State.PowerLevel;
            hold = true;
            session.State.PowerLevel = 0.42;
            await session.PollOnceAsync();
            Assert.Equal(0.42, session.State.PowerLevel);
            hold = false;
            await session.PollOnceAsync();
            Assert.Equal(rig, session.State.PowerLevel);
        }, new RigSessionOptions { HoldsPower = () => hold });
    }

    [Fact]
    public void ASessionNeedsAThreadToRunOn()
    {
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            Assert.Throws<InvalidOperationException>(() => new RigSession(new RigSessionOptions()));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }
    }

    [Fact]
    public async Task TheContextRunsInOrderAndSurvivesAnError()
    {
        using var context = new SingleThreadContext("context test");
        var errors = new List<Exception>();
        context.UnhandledException += errors.Add;
        var order = new List<int>();
        for (var i = 0; i < 50; i++)
        {
            var n = i;
            context.Post(_ => order.Add(n), null);
        }
        context.Post(_ => throw new IOException("boom"), null);
        await context.InvokeAsync(async () =>
        {
            await Task.Delay(5);
            Assert.True(context.IsCurrent);
        });
        Assert.Equal(Enumerable.Range(0, 50), order);
        Assert.Equal("boom", Assert.Single(errors).Message);
        await Assert.ThrowsAsync<IOException>(() => context.InvokeAsync(() => throw new IOException()));
    }
}
