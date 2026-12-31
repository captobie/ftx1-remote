using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The APRS sender on the fake radio: which receiver is keyed, only once the audio is
/// open, and that both are put back.
[Collection("AprsTransmitSettings")]
public class AprsRigLinkTests
{
    private sealed class FakeAudioLink : ITxAudioLink
    {
        public readonly TaskCompletionSource<string?> Opening = new();
        public bool Finished;
        public long Bytes;
        public Task<string?> Connected => Opening.Task;
        public string? Failure { get; set; }
        public void Send(byte[] pcm) => Bytes += pcm.Length;
        public void Finish() => Finished = true;
    }

    private sealed record Bench(RigSession Session, FakeRigctld Radio, AprsTransmitter Sender, AprsMessaging Messaging, AprsStore Store, FakeAudioLink Audio, AprsRigLink Link)
    {
        public bool Enabled { get; set; } = true;
        public bool OthersTransmit { get; set; }
        public int Opened { get; set; }
        /// What keys and switches, in order.
        public List<string> Keying => [.. Radio.Since(0).Where(l => l is "T currVFO 1" or "T currVFO 0" || l is ['W', ' ', 'F', 'T', '0' or '1', ';', ..])
            .Select(l => l[0] == 'W' ? l[2..5] : l[^1] == '1' ? "key" : "unkey")];
    }

    private static async Task RunAsync(Func<Bench, Task> test, bool opens = true)
    {
        var folder = Directory.CreateTempSubdirectory("ftx1-aprs-link");
        var before = AprsTransmitSettings.Config;
        try
        {
            AprsTransmitSettings.Config = new AprsTransmitConfigData { Enabled = true, Ssid = 7, Latitude = 41.7, Longitude = -72.7, StationCallsign = "TE5T", TxDelayMs = 300 };
            using var radio = new FakeRigctld();
            radio.Rig.FrontPanel("main usb");
            using var context = new SingleThreadContext("aprs test");
            await context.InvokeAsync(async () =>
            {
                using var session = new RigSession(new RigSessionOptions { SlowPollEvery = () => 1 });
                var audio = new FakeAudioLink();
                if (opens)
                {
                    audio.Opening.SetResult(null);
                }
                Bench? bench = null;
                var store = new AprsStore(Path.Combine(folder.FullName, "aprs.json"), () => 100, () => 100);
                using var receiver = new AprsReceiver(session, store, hz => hz == 144_390_000);
                var link = new AprsRigLink(session, receiver, () => { bench!.Opened++; return (audio, null); }, () => (144_390_000, 5000)) { OthersTransmit = () => bench!.OthersTransmit };
                var sender = new AprsTransmitter(link);
                bench = new Bench(session, radio, sender, new AprsMessaging(store, sender), store, audio, link);
                session.Options.TransmitEnabled = () => bench.Enabled;
                session.Options.SenderTransmits = () => sender.IsTransmitting;
                session.StopSenders += (_, reason) => sender.StopAll(reason);
                var client = new RigctldClient("127.0.0.1", radio.Port);
                await client.ConnectAsync();
                session.Attach(client);
                await session.SetMainFrequencyAsync(14_093_000);
                await session.SetSubFrequencyAsync(144_390_000);
                await session.SetSubModeAsync(RigMode.Fm, false);
                await session.PollOnceAsync();
                Assert.Equal((144_390_000L, RigMode.Fm), (session.State.SecondaryFrequencyHz, session.State.SubMode));
                await test(bench);
                sender.StopAll("the test ends");
                await UntilAsync(() => bench.Keying.LastOrDefault(k => k.EndsWith("key")) != "key", "the unkey");
            });
        }
        finally
        {
            AprsTransmitSettings.Config = before;
            folder.Delete(recursive: true);
        }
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
    public Task KeysSubOnceTheAudioIsOpenAndPutsMainBack() => RunAsync(async b =>
    {
        b.Messaging.BeaconNow();
        await UntilAsync(() => b.Opened == 1, "the packet");
        await Task.Delay(700);
        Assert.Empty(b.Keying);
        b.Audio.Opening.SetResult(null);
        await UntilAsync(() => b.Keying.Count == 4, "the end");
        Assert.Equal(["FT1", "key", "unkey", "FT0"], b.Keying);
        Assert.True(b.Audio is { Finished: true, Bytes: > 8000 });
        Assert.Equal(Loc.F("aprsMessaging.beaconSent", "SUB"), b.Messaging.BeaconStatus);
    }, opens: false);

    [Fact]
    public Task NeverKeysWithoutAudio() => RunAsync(async b =>
    {
        b.Messaging.BeaconNow();
        await UntilAsync(() => b.Opened == 1, "the packet");
        b.Audio.Opening.SetResult("refused");
        await UntilAsync(() => b.Messaging.BeaconStatus == Loc.F("aprsMessaging.beaconNotSent", Loc.F("digiLink.audioLinkFailed", "refused")), "the word about it");
        Assert.Empty(b.Keying);
        Assert.True(b.Audio.Finished);
    }, opens: false);

    /// The lock while the audio is still being connected: it mustn't key afterwards.
    [Fact]
    public Task StopBeforeTheKeyWins() => RunAsync(async b =>
    {
        b.Messaging.BeaconNow();
        await Task.Delay(700);
        b.Enabled = false;
        await b.Session.TransmitEnabledChangedAsync(false);
        b.Audio.Opening.SetResult(null);
        await Task.Delay(400);
        Assert.DoesNotContain("key", b.Keying);
        Assert.False(b.Sender.IsTransmitting);
        Assert.True(b.Audio.Finished);
    }, opens: false);

    [Fact]
    public Task UnkeysWhenTheAudioBreaks() => RunAsync(async b =>
    {
        b.Messaging.BeaconNow();
        await UntilAsync(() => b.Keying.Contains("key"), "the key");
        b.Audio.Failure = "gone";
        await UntilAsync(() => b.Keying.Count == 4, "the unkey");
        Assert.Equal(["FT1", "key", "unkey", "FT0"], b.Keying);
    });

    [Fact]
    public Task OneTransmissionAtATime() => RunAsync(async b =>
    {
        var already = Loc.S("digiLink.alreadyTransmitting");
        Assert.Null(b.Link.PlanTransmit().BlockedReason);
        b.OthersTransmit = true;
        Assert.Equal(already, b.Link.PlanTransmit().BlockedReason);
        b.OthersTransmit = false;
        await b.Session.PressPttAsync();
        Assert.Equal(already, b.Link.PlanTransmit().BlockedReason);
        await b.Session.ReleasePttAsync();
        b.Radio.Rig.FrontPanel("key");
        await b.Session.PollOnceAsync();
        Assert.Equal(already, b.Link.PlanTransmit().BlockedReason);
        b.Radio.Rig.FrontPanel("unkey");
        await b.Session.PollOnceAsync();
        b.Radio.Rig.FrontPanel("split");
        await b.Session.PollOnceAsync();
        Assert.NotNull(b.Link.PlanTransmit().BlockedReason);
    });

    [Fact]
    public Task ListsWhatIsForTheOperator() => RunAsync(b =>
    {
        b.Messaging.Received("TE5T-7", "W1AW", "our own, repeated", "1", AprsSource.Sub);
        b.Messaging.Received("W1AW", "TE5T-7", "ack1", null, AprsSource.Sub);
        b.Messaging.Received("W1AW", "TE5T-7", "hello", null, AprsSource.Sub);
        b.Messaging.Received("W1AW", "K6NA", "ack5", null, AprsSource.Main);
        Assert.Equal(["ack5", "hello"], b.Store.Messages.Select(m => m.Text).Order());
        Assert.False(b.Sender.IsQueued(AprsPacketKind.Ack("W1AW", "1")));
        return Task.CompletedTask;
    });

    [Fact]
    public Task TheBoxesSayAprsAndWho() => RunAsync(async b =>
    {
        var tags = new HubAprsTags(Main: false, Sub: true, SubCallsign: "W1AW-9");
        Assert.Equal(("W1AW-9", "APRS"), (VfoBox.For(b.Session, true, tags).Caller, VfoBox.For(b.Session, true, tags).Reflector));
        Assert.Equal((null, null), (VfoBox.For(b.Session, false, tags).Caller, VfoBox.For(b.Session, false, tags).Reflector));
        Assert.Null(VfoBox.For(b.Session, true).Reflector);
        b.Radio.Rig.FrontPanel("split");
        await b.Session.PollOnceAsync();
        Assert.Null(VfoBox.For(b.Session, true, tags).Reflector);
    });

    [Fact]
    public void ReadsCoordinatesInEitherWriting()
    {
        Assert.True(AprsTexts.ParseCoordinate("48,137", 90, out var latitude));
        Assert.Equal(48.137, latitude);
        Assert.True(AprsTexts.ParseCoordinate(" ", 90, out latitude));
        Assert.Null(latitude);
        Assert.False(AprsTexts.ParseCoordinate("91", 90, out _));
        Assert.False(AprsTexts.ParseCoordinate("north", 90, out _));
        Assert.True(AprsTexts.IsSymbol("/-"));
        Assert.False(AprsTexts.IsSymbol("/") || AprsTexts.IsSymbol("/é"));
    }
}
