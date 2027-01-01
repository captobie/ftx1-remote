using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// RigSession's transmit side against the fake radio: what the window's own
/// buttons send, in order (the recordings only cover the hub's commands), and
/// every way a transmission is refused or ended.
public class RigSessionTransmitTests
{
    private sealed class Bench
    {
        public required RigSession Session { get; init; }
        public required FakeRigctld Server { get; init; }
        public bool Enabled = true;
        public bool SenderTransmits;
        public List<string> Stops { get; } = [];
        public List<string> Messages { get; } = [];
        private int _mark;

        public void Mark() => _mark = Server.Count;

        /// What was sent since Mark, reads left out.
        public List<string> Sets => Server.Since(_mark).Where(l =>
            l.StartsWith("T ", StringComparison.Ordinal) || l.StartsWith("L ", StringComparison.Ordinal)
            || l.StartsWith("F ", StringComparison.Ordinal) || l.EndsWith("; 0", StringComparison.Ordinal)).ToList();

        public async Task<bool> IsKeyedAsync() => await Session.Client!.GetPttAsync();
    }

    /// Connected on MAIN 14.074 (or as asked) with the lock open and one poll done.
    private static async Task RunAsync(Func<Bench, Task> test, string[]? panel = null, long? mainHz = 14_074_000)
    {
        using var server = new FakeRigctld();
        foreach (var action in panel ?? [])
        {
            server.Rig.FrontPanel(action);
        }
        using var context = new SingleThreadContext("transmit test");
        await context.InvokeAsync(async () =>
        {
            using var session = new RigSession(new RigSessionOptions { SlowPollEvery = () => 1 });
            var bench = new Bench { Session = session, Server = server };
            session.Options.TransmitEnabled = () => bench.Enabled;
            session.Options.SenderTransmits = () => bench.SenderTransmits;
            session.StopSenders += (why, reason) => bench.Stops.Add($"{why}: {reason}");
            session.StopHubKeyerAsync = reason => { bench.Stops.Add("keyer: " + reason); return Task.CompletedTask; };
            session.Message += bench.Messages.Add;
            var client = new RigctldClient("127.0.0.1", server.Port);
            await client.ConnectAsync();
            session.Attach(client);
            await session.PollOnceAsync();
            if (mainHz is { } hz)
            {
                await session.SetMainFrequencyAsync(hz);
                await session.PollOnceAsync();
            }
            bench.Messages.Clear();
            bench.Mark();
            await test(bench);
        }).WaitAsync(TimeSpan.FromSeconds(40));
    }

    private static readonly string[] Memory = ["main memory", "sub memory"];

    [Fact]
    public Task PttKeysWhileHeld() => RunAsync(async b =>
    {
        var pressing = b.Session.PressPttAsync();
        Assert.True(b.Session.PttHeld);
        Assert.True(await pressing);
        Assert.True(await b.IsKeyedAsync());
        await b.Session.ReleasePttAsync();
        Assert.False(b.Session.PttHeld);
        Assert.False(await b.IsKeyedAsync());
        Assert.Equal(["T currVFO 1", "T currVFO 0"], b.Sets);
    });

    [Fact]
    public Task AQuickTapEndsUnkeyed() => RunAsync(async b =>
    {
        var pressing = b.Session.PressPttAsync();
        await b.Session.ReleasePttAsync();
        await pressing;
        Assert.False(await b.IsKeyedAsync());
        Assert.Equal("T currVFO 0", b.Sets[^1]);
    });

    [Fact]
    public Task TheLockRefusesPttButNotTheRelease() => RunAsync(async b =>
    {
        b.Enabled = false;
        Assert.False(await b.Session.PressPttAsync());
        Assert.False(b.Session.PttHeld);
        Assert.Empty(b.Sets);
        Assert.Single(b.Messages);
        await b.Session.ReleasePttAsync();
        Assert.Equal(["T currVFO 0"], b.Sets);
    });

    [Fact]
    public Task NothingKeysOutsideABandOrWithoutSettings() => RunAsync(async b =>
    {
        Assert.False(await b.Session.PressPttAsync());
        await b.Session.ToggleTuneAsync();
        Assert.False(b.Session.IsTuning);
        await b.Session.SetMainFrequencyAsync(14_074_000);
        await b.Session.PollOnceAsync();
        // A program that never said transmitting is allowed can't.
        b.Session.Options.TransmitEnabled = new RigSessionOptions().TransmitEnabled;
        Assert.False(await b.Session.PressPttAsync());
        Assert.DoesNotContain(b.Sets, s => s.StartsWith('T'));
    }, mainHz: 10_000_000);

    [Fact]
    public Task PttDuringAScanStopsItAndKeepsTheSideShown() => RunAsync(async b =>
    {
        await b.Session.StartMemoryScanAsync(sub: true, up: true);
        b.Mark();
        b.Session.Privileges = null;
        await b.Session.KeyForSenderAsync(() => true);
        Assert.Equal(["W SC10; 0", "T currVFO 1"], b.Sets);
        Assert.True(b.Session.TxSideSub);
        await b.Session.SendPttOffAsync();
    }, Memory, mainHz: null);

    [Fact]
    public Task ASenderThatStoppedMeanwhileDoesntKey() => RunAsync(async b =>
    {
        await b.Session.KeyForSenderAsync(() => false);
        Assert.Empty(b.Sets);
    });

    [Fact]
    public Task TheLockUnkeysAndStopsEverySender() => RunAsync(async b =>
    {
        await b.Session.PressPttAsync();
        b.Mark();
        b.Enabled = false;
        await b.Session.TransmitEnabledChangedAsync(false);
        Assert.Equal(["T currVFO 0", "W MX0; 0"], b.Sets);
        Assert.False(b.Session.PttHeld);
        Assert.Equal(2, b.Stops.Count);
        Assert.StartsWith("Locked: ", b.Stops[0]);
        Assert.Equal("keyer: lock: Enable Transmit turned off", b.Stops[1]);

        // Switching it on sends nothing.
        b.Mark();
        b.Enabled = true;
        await b.Session.TransmitEnabledChangedAsync(true);
        Assert.Empty(b.Sets);
        Assert.Equal(2, b.Stops.Count);
    });

    [Fact]
    public Task LeavingThePrivilegesUnkeysOnce() => RunAsync(async b =>
    {
        b.Session.Privileges = PrivilegePresets.ByRawValue("us.general")!.Profile;
        await b.Session.SetMainModeAsync(RigMode.Cw);
        await b.Session.PollOnceAsync();
        Assert.True(await b.Session.PressPttAsync());
        b.Mark();
        // General has no 14.010: tuned there at the radio's own knob.
        await b.Session.Client!.SetFrequencyAsync(14_010_000);
        await b.Session.PollOnceAsync();
        await UntilAsync(() => b.Stops.Count == 2);
        Assert.Equal(["W KY00; 0", "T currVFO 0", "W MX0; 0"], b.Sets.Where(s => !s.StartsWith("F ")));
        Assert.StartsWith("Privileges: ", b.Stops[0]);
        Assert.Equal("keyer: left the license privileges", b.Stops[1]);
        Assert.False(b.Session.PttHeld);
        await b.Session.PollOnceAsync();
        Assert.Equal(2, b.Stops.Count);
        Assert.False(await b.Session.PressPttAsync());
    });

    [Fact]
    public Task WithNoPrivilegesTuningAwayDoesntUnkey() => RunAsync(async b =>
    {
        await b.Session.PressPttAsync();
        await b.Session.Client!.SetFrequencyAsync(10_000_000);
        await b.Session.PollOnceAsync();
        Assert.Empty(b.Stops);
        Assert.True(await b.IsKeyedAsync());
        await b.Session.ReleasePttAsync();
    });

    [Fact]
    public Task DisconnectingWhileKeyedUnkeysFirst() => RunAsync(async b =>
    {
        await b.Session.PressPttAsync();
        var check = new RigctldClient("127.0.0.1", b.Server.Port);
        await check.ConnectAsync();
        b.Session.UnkeyBeforeDetach();
        await b.Session.Detach()!.DisposeAsync();
        Assert.False(await check.GetPttAsync());
        Assert.Equal(["Disconnecting: disconnecting from the rig"], b.Stops);
        Assert.False(b.Session.PttHeld);
        await check.DisposeAsync();
    });

    [Fact]
    public Task DisconnectingSwitchesOffAMoxOfOurs() => RunAsync(async b =>
    {
        await b.Session.Menu.SetMoxAsync(true);
        b.Mark();
        b.Session.UnkeyBeforeDetach();
        Assert.Equal(["T currVFO 0", "W MX0; 0"], b.Sets);
        Assert.False(b.Session.Menu.MoxIsOurs);
        b.Mark();
        b.Session.UnkeyBeforeDetach();
        Assert.Empty(b.Sets);
    });

    [Fact]
    public Task AMoxLeftOnByALostLinkGoesOffOnceItIsBack() => RunAsync(async b =>
    {
        await b.Session.Menu.SetMoxAsync(true);
        b.Server.Dispose();
        await b.Session.PollOnceAsync();
        Assert.True(b.Session.LinkLost);
        using var back = new FakeRigctld(port: b.Server.Port);
        for (var i = 0; i < 60 && b.Session.Menu.MoxIsOurs; i++)
        {
            await b.Session.PollOnceAsync();
            await Task.Delay(100);
        }
        Assert.Contains("W MX0; 0", back.Since(0));
        Assert.False(b.Session.Menu.MoxIsOurs);
    });

    [Fact]
    public Task DisconnectingUnkeysForASenderToo() => RunAsync(async b =>
    {
        b.SenderTransmits = true;
        // The sender stops when told, before the unkey is decided on.
        b.Session.StopSenders += (_, _) => b.SenderTransmits = false;
        await b.Session.KeyForSenderAsync(() => true);
        b.Mark();
        b.Session.UnkeyBeforeDetach();
        Assert.Equal(["T currVFO 0"], b.Sets);
    });

    [Fact]
    public Task DisconnectingWhileReceivingSendsNothing() => RunAsync(b =>
    {
        b.Session.UnkeyBeforeDetach();
        Assert.Empty(b.Sets);
        return Task.CompletedTask;
    });

    // TUNE

    [Fact]
    public Task TuneKeysACarrierAt15WAndPutsEverythingBack() => RunAsync(async b =>
    {
        await b.Session.SetMainModeAsync(RigMode.Usb);
        await b.Session.SetPowerLevelAsync(0.5);
        await b.Session.PollOnceAsync();
        b.Mark();
        await b.Session.ToggleTuneAsync();
        Assert.True(b.Session.IsTuning);
        Assert.Equal((RigMode.Cw, 0.15), (b.Session.State.Mode, b.Session.State.PowerLevel));
        Assert.True(await b.IsKeyedAsync());
        await b.Session.ToggleTuneAsync();
        Assert.False(b.Session.IsTuning);
        Assert.Null(b.Session.TuneMessage);
        Assert.Equal(["W MD03; 0", "L currVFO RFPOWER 0.15", "T currVFO 1", "T currVFO 0", "W MD02; 0", "L currVFO RFPOWER 0.5"],
            b.Sets.Select(ShortPower));
        Assert.Equal((RigMode.Usb, 0.5), (b.Session.State.Mode, b.Session.State.PowerLevel));
    });

    [Fact]
    public Task TuneKeepsWhatTheOperatorChangedMeanwhile() => RunAsync(async b =>
    {
        await b.Session.SetMainModeAsync(RigMode.Usb);
        await b.Session.SetPowerLevelAsync(0.5);
        await b.Session.PollOnceAsync();
        await b.Session.ToggleTuneAsync();
        b.Session.State.Mode = RigMode.Lsb;
        b.Session.State.PowerLevel = 0.3;
        b.Mark();
        await b.Session.ToggleTuneAsync();
        Assert.Equal(["T currVFO 0"], b.Sets);
    });

    [Fact]
    public Task TuneIsRefusedOnSubLockedOrKeyed() => RunAsync(async b =>
    {
        b.Enabled = false;
        await b.Session.ToggleTuneAsync();
        b.Enabled = true;
        b.SenderTransmits = true;
        await b.Session.ToggleTuneAsync();
        b.SenderTransmits = false;
        await b.Session.SetTxSideAsync(true);
        await b.Session.ToggleTuneAsync();
        Assert.False(b.Session.IsTuning);
        Assert.Equal(3, b.Messages.Distinct().Count());
        Assert.Equal(["W FT1; 0"], b.Sets);
    });

    [Fact]
    public Task TheLockStopsTune() => RunAsync(async b =>
    {
        await b.Session.ToggleTuneAsync();
        b.Enabled = false;
        await UntilAsync(() => !b.Session.IsTuning);
        await UntilAsync(() => b.Sets.Contains("T currVFO 0"));
        Assert.False(await b.IsKeyedAsync());
        Assert.NotNull(b.Session.TuneMessage);
    });

    [Fact]
    public Task TuneEndsWhenTheRadioStopsTransmitting() => RunAsync(async b =>
    {
        await b.Session.ToggleTuneAsync();
        b.Server.Rig.FrontPanel("unkey");
        await b.Session.PollOnceAsync();
        await UntilAsync(() => !b.Session.IsTuning);
        Assert.NotNull(b.Session.TuneMessage);
    });

    [Fact]
    public Task DisconnectingDuringTuneUnkeysAndPutsItBack() => RunAsync(async b =>
    {
        await b.Session.SetMainModeAsync(RigMode.Usb);
        await b.Session.SetPowerLevelAsync(0.5);
        await b.Session.PollOnceAsync();
        await b.Session.ToggleTuneAsync();
        b.Mark();
        b.Session.UnkeyBeforeDetach();
        Assert.False(b.Session.IsTuning);
        Assert.Equal(["T currVFO 0", "W MD02; 0", "L currVFO RFPOWER 0.5"], b.Sets.Select(ShortPower));
    });

    // Split

    [Fact]
    public Task QuickSplitTurnsSplitOnBeforeTuning() => RunAsync(async b =>
    {
        await b.Session.QuickSplitAsync(5000);
        Assert.Equal(["W ST1; 0", "F Sub 14079000"], b.Sets);
        Assert.True(b.Session.SplitOn);
        Assert.Equal(14_079_000, b.Session.State.SecondaryFrequencyHz);
        Assert.Equal(14_079_000, b.Session.Transmitter.FrequencyHz);
        Assert.Equal(b.Session.State.Mode, b.Session.Transmitter.Mode);
        await b.Session.SetSplitAsync(false);
        Assert.False(b.Session.SplitOn);
    });

    [Fact]
    public Task SplitDoesntChangeWhileKeyed() => RunAsync(async b =>
    {
        await b.Session.PressPttAsync();
        b.Mark();
        Assert.False(b.Session.CanChangeSplit);
        await b.Session.SetSplitAsync(true);
        await b.Session.QuickSplitAsync(1000);
        Assert.Empty(b.Sets);
        await b.Session.ReleasePttAsync();
    });

    // RF POWER

    [Fact]
    public Task APollDoesntPutTheOldPowerBack() => RunAsync(async b =>
    {
        await b.Session.SetPowerLevelAsync(0.5);
        await b.Session.Client!.SetPowerLevelAsync(0.2);
        await b.Session.PollOnceAsync();
        Assert.Equal(0.5, b.Session.State.PowerLevel);
        await Task.Delay(2100);
        await b.Session.PollOnceAsync();
        Assert.Equal(0.2, b.Session.State.PowerLevel);

        // The MENU grid's RF POWER shows its level at once and holds it too.
        double? shown = null;
        b.Session.Changed += change => shown = change == RigChange.Power ? b.Session.State.PowerLevel : shown;
        await b.Session.Menu.SetPowerLevelAsync(0.4);
        Assert.Equal(0.4, shown);
    });

    /// "L currVFO RFPOWER 0.500000" → "… 0.5".
    private static string ShortPower(string line) => line.StartsWith("L ", StringComparison.Ordinal)
        ? line[..(line.LastIndexOf(' ') + 1)] + double.Parse(line[(line.LastIndexOf(' ') + 1)..], System.Globalization.CultureInfo.InvariantCulture)
            .ToString(System.Globalization.CultureInfo.InvariantCulture)
        : line;

    private static async Task UntilAsync(Func<bool> done)
    {
        for (var i = 0; !done(); i++)
        {
            Assert.True(i < 500, "waited 10 s");
            await Task.Delay(20);
        }
    }

    // TUNE's guard: silence on the transmit audio link

    private static VoicePttTests.FakeTxAudio GuardTune(Bench b)
    {
        var audio = new VoicePttTests.FakeTxAudio();
        b.Session.Options.OpenTuneLink = () =>
        {
            var link = new RemoteTxAudioClient("127.0.0.1", audio.Port);
            link.Start();
            return link;
        };
        return audio;
    }

    private static async Task UntilAsync(Func<bool> done, string what)
    {
        for (var i = 0; !done(); i++)
        {
            Assert.True(i < 500, $"waited 10 s for {what}");
            await Task.Delay(20);
        }
    }

    [Fact]
    public Task TuneKeepsSilenceOnTheLinkUntilItIsUnkeyed() => RunAsync(async b =>
    {
        using var audio = GuardTune(b);
        b.Mark();
        await b.Session.ToggleTuneAsync();
        Assert.True(await b.IsKeyedAsync());
        Assert.Equal(1, audio.Connections);
        await Task.Delay(700);
        // Real-time pace, with a little ahead.
        Assert.InRange(audio.Samples.Length, 5_000, 24_000);
        Assert.All(audio.Samples, sample => Assert.Equal(0, sample));
        Assert.Equal(0, audio.Ended);
        await b.Session.ToggleTuneAsync();
        Assert.Contains("T currVFO 0", b.Sets);
        await UntilAsync(() => audio.Ended == 1, "the link to end");
    });

    [Fact]
    public Task TuneIsRefusedWithoutTheLink() => RunAsync(async b =>
    {
        GuardTune(b).Dispose();   // nobody listens there now
        b.Mark();
        await b.Session.ToggleTuneAsync();
        Assert.False(b.Session.IsTuning);
        Assert.Empty(b.Sets);
        Assert.NotNull(b.Session.TuneMessage);
    });

    /// The link can take seconds to open.
    [Fact]
    public Task LockedOrTakenBackWhileTheLinkOpensNothingIsKeyed() => RunAsync(async b =>
    {
        SlowLink? link = null;
        b.Session.Options.OpenTuneLink = () => link = new SlowLink();
        b.Mark();
        var start = b.Session.ToggleTuneAsync();
        var enabled = b.Session.Options.TransmitEnabled;
        b.Session.Options.TransmitEnabled = () => false;
        link!.Opened.SetResult(null);
        await start;
        Assert.False(b.Session.IsTuning);
        Assert.True(link.Finished);
        Assert.Empty(b.Sets);
        Assert.Equal(Loc.S("transmitGate.transmitDisabled"), b.Session.TuneMessage);

        b.Session.Options.TransmitEnabled = enabled;
        start = b.Session.ToggleTuneAsync();
        await b.Session.ToggleTuneAsync();
        link.Opened.SetResult(null);
        await start;
        Assert.True(link.Finished);
        Assert.DoesNotContain("T currVFO 1", b.Sets);
    });

    private sealed class SlowLink : FTX1RemoteWindows.Services.Hub.ITxAudioLink
    {
        public readonly TaskCompletionSource<string?> Opened = new();
        public bool Finished;
        public Task<string?> Connected => Opened.Task;
        public string? Failure => null;
        public void Send(byte[] pcm) { }
        public void Finish() => Finished = true;
    }

    [Fact]
    public Task TuneStopsWhenTheLinkBreaks() => RunAsync(async b =>
    {
        using var audio = GuardTune(b);
        await b.Session.ToggleTuneAsync();
        Assert.True(await b.IsKeyedAsync());
        audio.Drop();
        await UntilAsync(() => !b.Session.IsTuning, "TUNE to stop");
        await UntilAsync(() => b.Sets.Contains("T currVFO 0"), "the unkey");
        Assert.NotNull(b.Session.TuneMessage);
    });

    [Fact]
    public Task DisconnectingMidTuneEndsTheLinkToo() => RunAsync(async b =>
    {
        using var audio = GuardTune(b);
        await b.Session.ToggleTuneAsync();
        b.Mark();
        b.Session.UnkeyBeforeDetach();
        Assert.Equal("T currVFO 0", b.Sets[0]);
        await UntilAsync(() => audio.Ended == 1, "the link to end");
    });

    /// The program closes while a poll waits for a slow answer: the unkey doesn't
    /// wait behind it.
    [Fact]
    public Task ClosingUnkeysPastACommandThatIsStuck() => RunAsync(async b =>
    {
        await b.Session.PressPttAsync();
        b.Server.SlowCommand = "f Sub";
        var stuck = b.Session.Client!.GetSubFrequencyAsync();
        b.Session.UnkeyBeforeDetach();
        Assert.Contains("T currVFO 0", b.Sets);
        Assert.False(stuck.IsCompleted);
        await stuck;
    });

    /// A sender has just stopped, and its own unkey is still waiting its turn.
    [Fact]
    public Task ClosingDoesNotOvertakeAnUnkeyStillWaiting() => RunAsync(async b =>
    {
        await b.Session.KeyForAprsAsync(null);
        b.Server.SlowCommand = "f Sub";
        var stuck = b.Session.Client!.GetSubFrequencyAsync();
        b.Mark();
        var unkey = b.Session.SendPttOffAsync();
        b.Session.UnkeyBeforeDetach();
        Assert.Contains("T currVFO 0", b.Sets);
        await stuck;
        await unkey;
        b.Server.SlowCommand = null;
        await b.Session.Client!.GetSubFrequencyAsync();   // behind the other unkey
        // Answered: nothing is left to do.
        b.Mark();
        b.Session.UnkeyBeforeDetach();
        Assert.Empty(b.Sets);
    });
}
