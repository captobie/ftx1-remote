using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// What the Integrated View does, on the fake radio. The SDR itself isn't connected here
/// (the Linux app's IntegratedTests do that).
public sealed class IntegratedModelTests
{
    private sealed record Bench(RigSession Session, FakeRigctld Radio, IntegratedModel Model, LocalSdrData Sdr, IntegratedData Settings, List<long> Tuned)
    {
        public int Since { get; set; }
        public string[] Sent(string verb) => [.. Radio.Since(Since).Where(line => line.StartsWith(verb, StringComparison.Ordinal))];
    }

    private static async Task RunAsync(Func<Bench, Task> test, IntegratedData? saved = null)
    {
        using var radio = new FakeRigctld();
        radio.Rig.FrontPanel("main usb");
        using var context = new SingleThreadContext("integrated test");
        await context.InvokeAsync(async () =>
        {
            using var session = new RigSession(new RigSessionOptions { SlowPollEvery = () => 1 });
            var client = new RigctldClient("127.0.0.1", radio.Port);
            await client.ConnectAsync();
            session.Attach(client);
            await session.SetMainFrequencyAsync(14_250_000);
            await session.PollOnceAsync();
            var data = new LocalSdrData { Host = "kiwi.example:8073", FollowRig = false, TuneRig = false };
            var settings = saved ?? new IntegratedData();
            var tuned = new List<long>();
            var sdr = new LocalSdrModel(new LocalSdrRigLink
            {
                Current = () => new RigSnapshot(session.State.FrequencyHz, session.State.Mode, session.State.Ptt, session.State.InMemoryMode),
                Connected = () => session.IsConnected,
                Tune = (_, hz, _) => tuned.Add(hz ?? 0),
                SetAudioActive = (_, _) => { },
                RigFilter = _ => null,
                Source = new LocalSdrAudioSource(),
            }, new LocalSdrOptions
            {
                Settings = data, Save = () => { }, StartPlayer = _ => throw new InvalidOperationException("nothing plays here"),
                ReadPassword = () => "", Callsign = () => "", PausesWaterfallOnTransmit = () => true,
            }, lockedRigLink: true);
            var model = new IntegratedModel(session, sdr, data, settings, () => { });
            session.Changed += _ => model.OnRigState();
            await test(new Bench(session, radio, model, data, settings, tuned) { Since = radio.Since(0).Count() });
            model.Close();
            // The SDR window's own choices are left alone.
            Assert.False(data.FollowRig || data.TuneRig);
        });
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
    public Task TheOffsetTakesAPointOrAComma() => RunAsync(b =>
    {
        Assert.Equal((-2_500, "-2.5"), (b.Model.OffsetHz, b.Model.OffsetText));
        Assert.Equal(IntegratedLinkMode.Offset, b.Model.LinkMode);
        foreach (var (typed, hz) in new[] { ("+3", 3_000), (" 1,25 ", 1_250), ("-0.1", -100), ("x", -100), ("", -100), ("NaN", -100), ("500", 100_000), ("-1e9", 100_000) })
        {
            b.Model.SetOffset(typed);
            Assert.Equal(hz, b.Model.OffsetHz);
        }
        Assert.Equal(100_000, b.Settings.OffsetHz);
        b.Model.TransmitMoved!(b.Model.Sdr.FrequencyHz - 700);
        Assert.Equal(-700, b.Model.OffsetHz);
        Assert.Empty(b.Sent("F "));   // that is the link's, once an SDR is connected
        return Task.CompletedTask;
    }, new IntegratedData { LinkMode = "offset", OffsetHz = -2_500 });

    [Fact]
    public Task FreeMovesTheVfoThatTransmits() => RunAsync(async b =>
    {
        Assert.Null(b.Model.TransmitMoved);   // Locked
        b.Model.LinkMode = IntegratedLinkMode.Free;
        Assert.Equal("free", b.Settings.LinkMode);
        // A drag asks for many; the last one counts.
        for (var hz = 14_260_000; hz <= 14_261_000; hz += 10)
        {
            b.Model.TransmitMoved!(hz);
        }
        await UntilAsync(() => b.Sent("F ") is [.., "F Main 14261000"], "the last one");
        Assert.True(b.Sent("F ").Length <= 4);

        b.Radio.Rig.FrontPanel("tx sub");
        await b.Session.PollOnceAsync();
        Assert.True(b.Model.TransmitsElsewhere);
        b.Model.MoveTransmit(145_500_000);
        await UntilAsync(() => b.Sent("F ") is [.., "F Sub 145500000"], "SUB");
        b.Model.LinkMode = IntegratedLinkMode.Locked;
        Assert.Equal(Loc.S("integrated.link.mainOnly"), b.Model.LinkProblem);
    });

    [Fact]
    public Task NothingMovesWhileKeyedOrInAChannel() => RunAsync(async b =>
    {
        b.Model.LinkMode = IntegratedLinkMode.Free;
        b.Radio.Rig.FrontPanel("key");
        await b.Session.PollOnceAsync();
        Assert.True(b.Model.IsKeyed);
        Assert.Equal(Loc.S("integrated.txRefused.transmitting"), b.Model.TransmitRefusal());
        b.Model.MoveTransmit(14_260_000);
        b.Radio.Rig.FrontPanel("unkey");
        b.Radio.Rig.FrontPanel("main memory");
        await b.Session.PollOnceAsync();
        Assert.Equal(Loc.S("integrated.txRefused.memory"), b.Model.TransmitRefusal());
        b.Model.MoveTransmit(14_260_000);
        await Task.Delay(300);
        Assert.Empty(b.Sent("F "));
    });

    [Fact]
    public Task TheBandPicksTheReceiver() => RunAsync(async b =>
    {
        Assert.Equal((SdrReceiver.KiwiSdr, "kiwi.example:8073"), (b.Model.Receiver, b.Model.ReceiverHost));
        b.Sdr.RtlHost = "rtl.example";
        await b.Session.SetMainFrequencyAsync(145_000_000);
        await b.Session.PollOnceAsync();
        Assert.Equal((SdrReceiver.RtlSdr, "RTL-SDR"), (b.Model.Receiver, b.Model.ReceiverName));
        b.Model.Choice = SdrReceiverChoice.KiwiSdr;
        Assert.Equal((SdrReceiver.KiwiSdr, "kiwiSDR"), (b.Model.Receiver, b.Settings.Receiver));
        // Nothing connects before Connect.
        await Task.Delay(1_200);
        Assert.False(b.Model.IsLive);
    });

    [Fact]
    public Task TheFilterStaysOnMain() => RunAsync(async b =>
    {
        b.Session.Filter.SelectSide(FilterSide.Sub);
        await b.Session.PollOnceAsync();
        Assert.Equal(FilterSide.Main, b.Session.State.FilterSide);
    });

    [Fact]
    public Task TheTransmitSettingsAreReadForTheModeTransmittedIn() => RunAsync(async b =>
    {
        var menu = b.Session.Menu;
        menu.Page = MenuPage.Fm;
        await b.Session.SetMainModeAsync(RigMode.Cw);
        await b.Session.PollOnceAsync();
        menu.TransmitMode = (RigMode.Cw, false);
        (menu.State.VoxGain, menu.State.BreakIn) = (null, null);
        await menu.RefreshFromRigAsync(b.Session.Client!);
        Assert.True(menu.State.VoxGain is null && menu.State.BreakIn is null);
        menu.ReadsTransmitSettings = true;
        await menu.RefreshFromRigAsync(b.Session.Client!);
        Assert.True(menu.State.VoxGain is not null && menu.State.BreakIn is not null);
    });
}
