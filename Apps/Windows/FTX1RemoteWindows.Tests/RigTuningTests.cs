using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// Tuning by steps, and what a VFO box shows, against the fake radio.
public class RigTuningTests
{
    private static async Task RunAsync(Func<RigSession, FakeRigctld, Task> test)
    {
        using var context = new SingleThreadContext("rig tuning test");
        var run = context.InvokeAsync(async () =>
        {
            using var server = new FakeRigctld();
            using var session = new RigSession(new RigSessionOptions { PollIntervalMs = () => 50, SlowPollEvery = () => 1 });
            var connection = new RigConnection(session, TimeSpan.FromMilliseconds(100));
            connection.Start("127.0.0.1", server.Port);
            await PollsAsync(session, 2);
            await test(session, server);
            await connection.StopAsync();
        });
        await run.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static async Task PollsAsync(RigSession session, int polls)
    {
        var done = new TaskCompletionSource();
        void Count(RigChange change)
        {
            if (change == RigChange.PollDone && --polls == 0)
            {
                done.SetResult();
            }
        }
        session.Changed += Count;
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        session.Changed -= Count;
    }

    private static string[] Sent(FakeRigctld server, int since, string verb) =>
        server.Since(since).Where(line => line.StartsWith(verb, StringComparison.Ordinal)).ToArray();

    [Fact]
    public Task FastStepsAddUpAndOnlyTheNewestIsSent() => RunAsync(async (session, server) =>
    {
        // The radio's answer to the first must not beat the other steps.
        server.SlowCommand = "F Main 14047600";
        var before = server.Count;
        var steps = Enumerable.Range(0, 40).Select(_ => session.StepFrequencyAsync(sub: false, 100)).ToArray();
        // Shown at once, before the radio has it.
        Assert.Equal(14_051_500, session.ShownFrequencyHz(sub: false));
        await Task.WhenAll(steps);
        Assert.Equal(["F Main 14047600", "F Main 14051500"], Sent(server, before, "F "));
        await PollsAsync(session, 2);
        Assert.Equal(14_051_500, session.ShownFrequencyHz(sub: false));
        Assert.Equal(14_051_500, session.State.FrequencyHz);
    });

    [Fact]
    public Task SubStepsOnItsOwn() => RunAsync(async (session, server) =>
    {
        await session.StepFrequencyAsync(sub: true, -5_000);
        await PollsAsync(session, 2);
        Assert.Equal((14_047_500, 144_385_000), (session.ShownFrequencyHz(false), session.ShownFrequencyHz(true)));
    });

    /// "FA" includes the clarifier, "F" sets the VFO without it.
    [Fact]
    public Task TheClarifierIsNotAddedAgainOnEveryStep() => RunAsync(async (session, server) =>
    {
        await session.Client!.SendRawFireAndForgetAsync("CF001+0120");
        await session.Client!.SendRawFireAndForgetAsync("CF00010000");
        await PollsAsync(session, 2);
        Assert.Equal(14_047_620, session.ShownFrequencyHz(false));
        var before = server.Count;
        await session.StepFrequencyAsync(sub: false, 10);
        await session.StepFrequencyAsync(sub: false, 10);
        Assert.Equal(["F Main 14047510", "F Main 14047520"], Sent(server, before, "F "));
        Assert.Equal(14_047_640, session.ShownFrequencyHz(false));
        await PollsAsync(session, 2);
        Assert.Equal(14_047_640, session.ShownFrequencyHz(false));
    });

    /// The receivers changed places: the next step starts from the new frequency.
    [Fact]
    public Task ASwapDropsTheTarget() => RunAsync(async (session, server) =>
    {
        await session.StepFrequencyAsync(sub: false, 1_000);
        await session.SwapVfoAsync();
        Assert.Equal((144_390_000, 14_048_500), (session.ShownFrequencyHz(false), session.ShownFrequencyHz(true)));
        await session.StepFrequencyAsync(sub: false, 1_000);
        await PollsAsync(session, 2);
        Assert.Equal((144_391_000, 14_048_500), (session.ShownFrequencyHz(false), session.ShownFrequencyHz(true)));
    });

    [Fact]
    public Task NothingIsShownOnceDisconnected() => RunAsync(async (session, _) =>
    {
        Assert.NotNull(session.ShownFrequencyHz(false));
        session.StopPolling();
        var client = session.Detach();
        Assert.Null(session.ShownFrequencyHz(false));
        await session.StepFrequencyAsync(sub: false, 10);
        client?.Disconnect();
    });

    [Fact]
    public Task TheBoxesFollowTheRadio() => RunAsync(async (session, server) =>
    {
        VfoBox main = VfoBox.For(session, false), left = VfoBox.For(session, true);
        Assert.Equal(("MAIN", "TXRX", "CW", null), (main.Label, main.TxRx, main.Mode, main.Memory));
        Assert.Equal(("SUB", "RX", "FM", null), (left.Label, left.TxRx, left.Mode, left.Memory));
        Assert.True(main.Transmits && !left.Transmits);

        server.Rig.FrontPanel("tx sub");
        server.Rig.FrontPanel("sub memory");
        await PollsAsync(session, 2);
        (main, left) = (VfoBox.For(session, false), VfoBox.For(session, true));
        Assert.Equal(("RX", "TXRX", "CH 4 APRS"), (main.TxRx, left.TxRx, left.Memory));
        Assert.True(VfoBox.InMemoryMode(session, true) && !VfoBox.CanTune(session, true) && VfoBox.CanTune(session, false));

        server.Rig.FrontPanel("split");
        await PollsAsync(session, 2);
        (main, left) = (VfoBox.For(session, false), VfoBox.For(session, true));
        Assert.Equal(("SPLIT", "TX", "CW", null), (left.Label, left.TxRx, left.Mode, left.Memory));
        Assert.Equal("RX", main.TxRx);
        Assert.True(VfoBox.CanTune(session, true));
        Assert.Empty(VfoBox.ModeChoices(session, true));
        Assert.Equal("CW", VfoBox.ModeChoices(session, false).Single(choice => choice.Current).Name);
    });

    /// Only on the side in C4FM, and nothing in the split TX box or from a scan's
    /// random channel.
    [Fact]
    public Task TheHotspotsCallerIsInTheC4fmBox() => RunAsync(async (session, server) =>
    {
        (string?, string?) In(bool sub)
        {
            var box = VfoBox.For(session, sub);
            return (box.Caller, box.Reflector);
        }
        (session.State.C4fmCallsign, session.State.C4fmReflector) = ("DO2EN", "US-KCWide");
        Assert.Equal(((null, null), (null, null)), (In(false), In(true)));
        server.Rig.FrontPanel("main c4fm");
        await PollsAsync(session, 2);
        Assert.Equal((("DO2EN", "US-KCWide"), (null, null)), (In(false), In(true)));
        server.Rig.FrontPanel("split");
        await PollsAsync(session, 2);
        Assert.Equal((("DO2EN", "US-KCWide"), (null, null)), (In(false), In(true)));

        session.State.MemoryScan = MemoryScanState.Scanning;
        session.State.MemoryScanSub = false;
        Assert.Equal((null, null), In(false));
    });

    [Theory]
    [InlineData("14.074", 14_074_000)]
    [InlineData(" 7.0305 ", 7_030_500)]
    [InlineData("14.074.050", 14_074_050)]
    [InlineData("440", 440_000_000)]
    [InlineData("14,074", null)]
    [InlineData("-7", null)]
    [InlineData("", null)]
    public void TypedFrequencies(string typed, int? hz) => Assert.Equal(hz, (int?)FrequencyText.Parse(typed));
}
