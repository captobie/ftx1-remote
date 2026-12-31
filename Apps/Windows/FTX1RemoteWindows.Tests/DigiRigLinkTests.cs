using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Digi;
using FTX1RemoteWindows.Services.Hub;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The RTTY/PSK sender on the fake radio: when it is keyed, and that it is always
/// unkeyed. And the receiver on its own.
public class DigiRigLinkTests
{
    private sealed class FakeAudioLink : ITxAudioLink
    {
        public readonly TaskCompletionSource<string?> Opening = new();
        public volatile bool Finished;
        public long Bytes;
        public Task<string?> Connected => Opening.Task;
        public string? Failure { get; set; }
        public void Send(byte[] pcm) => Interlocked.Add(ref Bytes, pcm.Length);
        public void Finish() => Finished = true;
    }

    private sealed class Source : IDigiTxSource
    {
        public DigiMode Mode => DigiMode.Bpsk63;
        public double TrackedHz => 1000;
        public double CenterHz => 1000;
        public RttySettings Rtty => new();
    }

    private sealed record Bench(RigSession Session, FakeRigctld Radio, DigiSender Sender, FakeAudioLink Audio, DigiRigLink Link)
    {
        public bool Enabled { get; set; } = true;
        public bool OthersTransmit { get; set; }
        public string? NoAudio { get; set; }
        public int Count(string line) => Radio.Since(0).Count(l => l == line);
        public int Keyed => Count("T currVFO 1");
        public int Unkeyed => Count("T currVFO 0");
    }

    private static async Task RunAsync(Func<Bench, Task> test, bool opens = true)
    {
        using var radio = new FakeRigctld();
        radio.Rig.FrontPanel("main usb");
        using var context = new SingleThreadContext("digi test");
        await context.InvokeAsync(async () =>
        {
            using var session = new RigSession(new RigSessionOptions { SlowPollEvery = () => 1 });
            var audio = new FakeAudioLink();
            if (opens)
            {
                audio.Opening.SetResult(null);
            }
            Bench? bench = null;
            var link = new DigiRigLink(session, () => (audio, null)) { OthersTransmit = () => bench!.OthersTransmit, AudioProblem = () => bench!.NoAudio };
            bench = new Bench(session, radio, new DigiSender(link, new Source(), () => "TE5T", () => "FN31", -6), audio, link);
            session.Options.TransmitEnabled = () => bench.Enabled;
            session.Options.SenderTransmits = () => bench.Sender.IsTransmitting;
            session.StopSenders += (_, reason) => bench.Sender.Stop(reason);
            var client = new RigctldClient("127.0.0.1", radio.Port);
            await client.ConnectAsync();
            session.Attach(client);
            await session.SetMainFrequencyAsync(14_070_000);
            await session.PollOnceAsync();
            await test(bench);
            bench.Sender.Stop();
            await UntilAsync(() => bench.Unkeyed >= Math.Min(1, bench.Keyed), "the unkey");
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
    public Task KeysOnceTheAudioHasSomewhereToGo() => RunAsync(async b =>
    {
        b.Sender.Transmit();
        await Task.Delay(200);
        Assert.Equal(0, b.Keyed);
        b.Audio.Opening.SetResult(null);
        await UntilAsync(() => b.Keyed == 1 && b.Audio.Bytes > 4000, "the key");
        b.Sender.Finish();
        await UntilAsync(() => !b.Sender.IsTransmitting && b.Unkeyed == 1, "the end");
        Assert.Null(b.Sender.Message);
        Assert.True(b.Audio.Finished);
    }, opens: false);

    [Fact]
    public Task NeverKeysWithoutAudio() => RunAsync(async b =>
    {
        b.Sender.Transmit();
        b.Audio.Opening.SetResult("refused");
        await UntilAsync(() => !b.Sender.IsTransmitting, "the end");
        Assert.Equal(Loc.F("digiLink.audioLinkFailed", "refused"), b.Sender.Message);
        await Task.Delay(100);
        Assert.Equal(0, b.Keyed);
    }, opens: false);

    /// Stop while the audio is still being connected: it mustn't key afterwards.
    [Fact]
    public Task StopBeforeTheKeyWins() => RunAsync(async b =>
    {
        b.Sender.Transmit();
        await Task.Delay(50);
        b.Sender.Stop();
        b.Audio.Opening.SetResult(null);
        await Task.Delay(300);
        Assert.Equal(0, b.Keyed);
        Assert.False(b.Session.State.Ptt);
    }, opens: false);

    [Fact]
    public Task UnkeysWhenTheAudioBreaks() => RunAsync(async b =>
    {
        b.Sender.Transmit();
        await UntilAsync(() => b.Keyed == 1, "the key");
        b.Audio.Failure = "gone";
        await UntilAsync(() => b.Unkeyed == 1, "the unkey");
        Assert.Equal(Loc.F("digiLink.audioLinkFailed", "gone"), b.Sender.Message);
    });

    [Fact]
    public Task TheLockAndTheLicenseEndIt() => RunAsync(async b =>
    {
        b.Sender.Transmit();
        await UntilAsync(() => b.Keyed == 1, "the key");
        b.Enabled = false;
        await b.Session.TransmitEnabledChangedAsync(false);
        Assert.False(b.Sender.IsTransmitting);
        await UntilAsync(() => b.Unkeyed > 0, "the unkey");
        b.Sender.Transmit();
        Assert.False(b.Sender.IsTransmitting);
        Assert.Equal(Loc.S("transmitGate.transmitDisabled"), b.Sender.Message);

        b.Enabled = true;
        await b.Session.PollOnceAsync();
        await b.Session.SetMainModeAsync(RigMode.DataUsb);
        await b.Session.PollOnceAsync();
        b.Session.Privileges = PrivilegePresets.ByRawValue("us.general")!.Profile;
        b.Sender.Transmit();
        await UntilAsync(() => b.Keyed == 2, "the key");
        await b.Session.SetMainFrequencyAsync(14_010_000);
        await b.Session.PollOnceAsync();
        await UntilAsync(() => !b.Sender.IsTransmitting, "the license's end");
    });

    [Fact]
    public Task OneTransmissionAtATime() => RunAsync(async b =>
    {
        var already = Loc.S("digiLink.alreadyTransmitting");
        b.OthersTransmit = true;
        Assert.Equal(already, b.Sender.BlockReason);
        b.OthersTransmit = false;
        b.NoAudio = "none";
        Assert.Equal("none", b.Sender.BlockReason);
        b.NoAudio = null;
        Assert.Null(b.Sender.BlockReason);
        await b.Session.PressPttAsync();
        Assert.Equal(already, b.Sender.BlockReason);
        await b.Session.ReleasePttAsync();
        b.Radio.Rig.FrontPanel("key");
        await b.Session.PollOnceAsync();
        Assert.Equal(already, b.Sender.BlockReason);
        b.Radio.Rig.FrontPanel("unkey");
        await b.Session.PollOnceAsync();
        await b.Session.SetMainModeAsync(RigMode.Cw);
        await b.Session.PollOnceAsync();
        Assert.Equal(Loc.F("digiSender.wrongMode", "CW"), b.Sender.BlockReason);
        await b.Session.SetMainModeAsync(RigMode.DataUsb);
        await b.Session.PollOnceAsync();

        b.Sender.Transmit();
        await UntilAsync(() => b.Keyed == 2, "the key");
        Assert.NotNull(b.Session.TuneBlockReason());
    });

    /// The fake radio's menu items are all 0: MIC.
    [Fact]
    public Task WarnsOfAnotherModSource() => RunAsync(async b =>
    {
        Assert.Equal(Loc.F("digiLink.modSourceWarning", "SSB", "MIC"), await b.Link.ModSourceWarningAsync());
        await b.Session.Client!.SetMenuItemAsync(1, 1, 13, "1");
        Assert.Null(await b.Link.ModSourceWarningAsync());
        Assert.Equal("1", await b.Link.ReadMenuItemAsync(1, 1, 13));
    });

    // The receiver

    private static async Task ReceiveAsync(DigiSettings settings, Func<DigiReceiver, Task> test)
    {
        using var context = new SingleThreadContext("digi receiver");
        await context.InvokeAsync(async () =>
        {
            using var receiver = new DigiReceiver(new DigiReceiverOptions { Settings = settings, SaveSettings = () => { } });
            await test(receiver);
        });
    }

    [Fact]
    public Task FollowsTheSelectedReceiver() => ReceiveAsync(new DigiSettings { Mode = DigiMode.Bpsk63 }, async receiver =>
    {
        var signal = DigiSignal.Make(DigiMode.Bpsk63, "cq de te5t", 1000);
        void Play()
        {
            foreach (var chunk in signal.Chunk(1024))
            {
                receiver.Ingest(new float[chunk.Length], chunk, 8000);
            }
        }
        Play();   // the window is closed
        receiver.Start();
        Play();   // MAIN is silent
        Assert.True(receiver.IsSubAudioAvailable);
        receiver.Channel = CwAudioChannel.Sub;
        await Task.Delay(100);
        Assert.False(receiver.HasText);
        Play();
        await UntilAsync(() => receiver.DecodedText.Contains("cq de te5t"), "the text");
        Assert.True(receiver.Meters.RowSerial > 0);
        receiver.TuneTo(990);
        Assert.InRange(receiver.CenterHz, 975, 1005);
        receiver.AppendTransmitted("73");
        Assert.Equal((true, "73"), (receiver.Runs[^1].IsTransmit, receiver.Runs[^1].Text));
        receiver.RigInfoChanged(new DigiRigInfo(false, RigMode.Usb, RigMode.Fm));
        Assert.Equal(RigMode.Fm, receiver.UnsuitableSourceMode);
        for (var i = 0; i < 30; i++)
        {
            receiver.AppendTransmitted(new string('x', 4000));
        }
        Assert.InRange(receiver.DecodedText.Length, 85_000, 100_000);
    });

    [Fact]
    public void SnapsToTheSignal()
    {
        var row = new float[768];
        const double bin = 3000.0 / 768;
        row[(int)Math.Round(1000 / bin)] = 1;
        Assert.InRange(DigiReceiver.Snap(row, 1010, DigiMode.Bpsk31, 170), 990, 1006);
        Assert.Equal(1010, DigiReceiver.Snap([], 1010, DigiMode.Bpsk31, 170));
        row[(int)Math.Round(1170 / bin)] = 1;
        Assert.InRange(DigiReceiver.Snap(row, 1130, DigiMode.Rtty, 170), 1077, 1093);
    }

    [Fact]
    public Task TakesTheRigsTones() => ReceiveAsync(new DigiSettings(), async receiver =>
    {
        Assert.False(await receiver.UseRigTonesAsync((_, _, _) => Task.FromResult<string?>(null)));
        Assert.Equal(2210, receiver.CenterHz);
        Assert.True(await receiver.UseRigTonesAsync((_, _, p3) => Task.FromResult<string?>(p3 == 14 ? "0" : "1")));
        Assert.Equal((200, 1375), (receiver.RttyShiftHz, receiver.CenterHz));
        receiver.Mode = DigiMode.Bpsk31;
        Assert.True(await receiver.UseRigTonesAsync((_, _, _) => Task.FromResult<string?>("1")));
        Assert.Equal(1500, receiver.CenterHz);
        receiver.Mode = DigiMode.Rtty;
        Assert.Equal(1375, receiver.CenterHz);
    });

    [Theory]
    [InlineData(RigMode.DataUsb, DigiMode.Bpsk31, 14_071_000, "PSK", "PSK31", "BPSK31")]
    [InlineData(RigMode.Lsb, DigiMode.Rtty, 14_069_000, "RTTY", "", "RTTY")]
    [InlineData(RigMode.Rtty, DigiMode.Bpsk63, 14_070_000, "PSK", "PSK63", "BPSK63")]
    public void LogsTheSignalNotTheDial(RigMode rig, DigiMode mode, long hz, string adif, string submode, string title)
    {
        var tx = new CwTransmitter(14_070_000, rig, false, 0.1).WithSignal(mode, 1000);
        Assert.Equal((hz, title), (tx.FrequencyHz, tx.ModeTitle));
        var (qso, _) = QsoLogging.Make(new QsoLogging.Fields("K6NA", null, "599", "599", "", "", "TE5T", "FN31"), tx);
        Assert.Equal((hz, adif, submode), (qso!.FrequencyHz, qso.Mode, qso.Submode));
    }
}
