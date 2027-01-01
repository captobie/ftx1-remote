using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.CwKey;
using FTX1RemoteWindows.Services.Hub;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// Transmitting in Hub mode. Only the fake radio is keyed.
public partial class HubClientTests
{
    private const string Key = "T currVFO 1", Unkey = "T currVFO 0";

    private sealed class Sink : ITxAudioSink
    {
        public readonly ConcurrentQueue<byte> Heard = new();
        public volatile bool Finished;
        public void Send(byte[] pcm) => Heard.Enqueue(pcm[0]);
        public void Finish() => Finished = true;
    }

    private static List<string> Keying(Bench bench) => bench.Radio.Since(0).Where(line => line is Key or Unkey).ToList();

    private static Task DoAsync(Bench bench, Action work) => bench.DoAsync(() =>
    {
        work();
        return Task.CompletedTask;
    });

    /// Another program on the same hub.
    private sealed class OtherClient(SingleThreadContext context, HubClient client) : IAsyncDisposable
    {
        public static async Task<OtherClient> ConnectAsync(int port)
        {
            var context = new SingleThreadContext("other");
            HubClient client = null!;
            var ready = false;
            await context.InvokeAsync(() =>
            {
                client = new HubClient("127.0.0.1", port, TimeSpan.FromMilliseconds(200));
                client.StateReceived += _ => ready = true;
                client.Start();
                return Task.CompletedTask;
            });
            await UntilAsync(() => Volatile.Read(ref ready), "the other client");
            return new OtherClient(context, client);
        }

        public Task SendAsync(RigCommand command) => context.InvokeAsync(() =>
        {
            Assert.True(client.Send(command));
            return Task.CompletedTask;
        });

        public async ValueTask DisposeAsync()
        {
            await context.InvokeAsync(client.StopAsync);
            context.Dispose();
        }
    }

    [Fact]
    public async Task PttCarriesItsSoundAndEndsInOrder()
    {
        Sink? sink = null;
        await using var bench = new Bench { OpenSink = () => sink = new Sink() };
        await bench.StartAsync();
        ITxAudioLink link = null!;
        await bench.DoAsync(async () =>
        {
            link = bench.Session.OpenHubAudio();
            Assert.Null(await link.Connected);
            link.Send([9, 0]);   // not keyed yet: stays here
            Assert.True(await bench.Session.PressPttAsync());
            Assert.True(bench.Session.State.Ptt);
            for (byte i = 1; i <= 20; i++)
            {
                link.Send([i, 0]);
            }
        });
        await UntilAsync(() => sink?.Heard.Count == 20, "the sound");
        Assert.Equal(Enumerable.Range(1, 20).Select(i => (byte)i), sink!.Heard);
        await Task.Delay(800);   // polled meanwhile
        Assert.True(await bench.GetAsync(() => bench.Session.State.Ptt));
        await bench.DoAsync(async () =>
        {
            link.Finish();
            await bench.Session.ReleasePttAsync();
            Assert.False(bench.Session.State.Ptt);
            link.Send([30, 0]);
        });
        await UntilAsync(() => Keying(bench).Contains(Unkey) && sink.Finished, "the unkey");
        Assert.Equal([Key, Unkey], Keying(bench));
        Assert.Equal(20, sink.Heard.Count);
        Assert.Null(link.Failure);
    }

    [Fact]
    public async Task AnothersTransmissionIsLeftAlone()
    {
        await using var bench = new Bench();
        await bench.StartAsync();
        await using var other = await OtherClient.ConnectAsync(bench.Port);
        await other.SendAsync(new SetPtt(true));
        await bench.UntilStateAsync(state => state.Ptt, "the other's PTT");
        await bench.DoAsync(async () =>
        {
            Assert.False(await bench.Session.PressPttAsync());
            await bench.Session.ReleasePttAsync();
            await bench.Session.ToggleTuneAsync();
            Assert.False(bench.Session.IsTuning);
            Assert.Equal(CwSendBlockKind.Transmitting, bench.Session.CwSendBlockReason()?.Kind);
            // This one's license isn't the other's business.
            bench.Session.Privileges = new PrivilegeProfile { Name = "none", Segments = [] };
            await bench.Connection.StopAsync();
        });
        await Task.Delay(400);
        Assert.Equal([Key], Keying(bench));
        await other.SendAsync(new SetPtt(false));
        await UntilAsync(() => Keying(bench).Contains(Unkey), "its own unkey");
    }

    [Theory]
    [InlineData("the other's lock"), InlineData("own lock"), InlineData("license"), InlineData("disconnect"), InlineData("hub stops")]
    public async Task ItStopsAndNothingStartsAgain(string how)
    {
        await using var bench = new Bench { OpenSink = () => new Sink() };
        await bench.StartAsync();
        await using var other = how == "hub stops" ? null : await OtherClient.ConnectAsync(bench.Port);
        List<TransmitStop> stops = [];
        ITxAudioLink link = null!;
        await bench.DoAsync(async () =>
        {
            bench.Session.StopSenders += (stop, _) => stops.Add(stop);
            link = bench.Session.OpenHubAudio();
            Assert.True(await bench.Session.PressPttAsync());
            link.Send([1, 0]);
        });
        await UntilAsync(() => Keying(bench).Count == 1, "the key");
        switch (how)
        {
            case "the other's lock":
                await other!.SendAsync(new SetTransmitEnabled(false));
                break;
            case "own lock":
                await DoAsync(bench, () => bench.Session.SetHubTransmitEnabled(false));
                break;
            case "license":
                await DoAsync(bench, () => bench.Session.Privileges = new PrivilegeProfile { Name = "none", Segments = [] });
                break;
            case "disconnect":
                await bench.DoAsync(() => bench.Connection.StopAsync());
                break;
            case "hub stops":
                await bench.StopHubAsync();
                break;
        }
        await UntilAsync(() => Keying(bench) is [Key, Unkey, ..], "the unkey");
        for (var i = 0; await bench.GetAsync(() => stops.Count == 0 || bench.Session.PttHeld || bench.Session.State.Ptt); i++)
        {
            Assert.True(i < 300, "the end here");
            await Task.Delay(20);
        }
        if (how == "hub stops")
        {
            Assert.NotNull(link.Failure);
            await bench.StartHubAsync();
            await bench.UntilStateAsync(_ => !bench.Session.LinkLost, "the hub again");
        }
        await DoAsync(bench, () => link.Send([2, 0]));
        await Task.Delay(400);
        Assert.Single(Keying(bench), Key);
        if (how.EndsWith("lock"))
        {
            Assert.False(await bench.GetAsync(() => bench.Session.TransmitEnabled));
            Assert.NotNull(await bench.GetAsync(() => bench.Session.TransmitBlockReason(TransmitAction.PttOn)));
            await DoAsync(bench, () => bench.Session.SetHubTransmitEnabled(true));
            await Task.Delay(300);
            Assert.True(await bench.GetAsync(() => bench.Session.TransmitEnabled));
            Assert.Single(Keying(bench), Key);
        }
    }

    [Fact]
    public async Task TheHubsOwnLicenseRefusesAndEndsThePress()
    {
        await using var bench = new Bench();
        await bench.StartAsync();
        await bench.Hub!.DoAsync((session, _) =>
        {
            session.Privileges = new PrivilegeProfile { Name = "none", Segments = [] };
            return Task.CompletedTask;
        });
        List<TransmitStop> stops = [];
        await bench.DoAsync(async () =>
        {
            bench.Session.StopSenders += (stop, _) => stops.Add(stop);
            Assert.True(await bench.Session.PressPttAsync());
        });
        await bench.UntilStateAsync(state => !state.Ptt, "the refusal");
        Assert.False(await bench.GetAsync(() => bench.Session.PttHeld));
        Assert.Equal([TransmitStop.Locked], stops);
        Assert.StartsWith("The hub refused: ", bench.Messages.Last(message => message.Length > 0));
        Assert.DoesNotContain(Key, bench.Radio.Since(0));
    }

    [Fact]
    public async Task TuneStaysKeyedOnSilenceAndPutsEverythingBack()
    {
        await using var bench = new Bench { OpenSink = () => new Sink() };
        await bench.StartAsync();
        await bench.DoAsync(async () =>
        {
            bench.Session.Options.OpenTuneLink = bench.Session.OpenHubAudio;
            await bench.Session.SetMainModeAsync(RigMode.Usb);
            await bench.Session.SetPowerLevelAsync(0.5);
        });
        await bench.UntilSameAsync("USB");
        var from = bench.Radio.Count;
        await bench.DoAsync(bench.Session.ToggleTuneAsync);
        // Longer than the hub goes without sound, before the first and after.
        await Task.Delay(7000);
        Assert.True(await bench.GetAsync(() => bench.Session.IsTuning && bench.Session.State.Ptt));
        await bench.DoAsync(bench.Session.ToggleTuneAsync);
        await bench.UntilStateAsync(state => state is { Ptt: false, Mode: RigMode.Usb, PowerLevel: 0.5 }, "it to be put back");
        await bench.UntilSameAsync("TUNE");
        var sent = bench.Radio.Since(from).Where(line => line is Key or Unkey || line.Contains("RFPOWER 0.") || line.StartsWith("W MD0") && !line.EndsWith("; ;")).ToList();
        Assert.True(sent.Count == 6, string.Join(" | ", sent));
        Assert.StartsWith("W MD03", sent[0]);
        Assert.Contains("RFPOWER 0.15", sent[1]);
        Assert.Equal([Key, Unkey], sent[2..4]);
        Assert.StartsWith("W MD02", sent[4]);
        Assert.Contains("RFPOWER 0.5", sent[5]);
    }

    [Fact]
    public async Task MoxGoesOffWithTheOneWhoSwitchedItOn()
    {
        await using var bench = new Bench();
        await bench.StartAsync();
        await using var other = await OtherClient.ConnectAsync(bench.Port);
        string[] Mox() => [.. bench.Radio.Since(0).Where(line => line.StartsWith("W MX0;") || line.StartsWith("W MX1;"))];

        await bench.DoAsync(() => bench.Session.Menu.SetMoxAsync(true));
        await UntilAsync(() => Mox().Length == 1, "MOX");
        await Task.Delay(1200);
        Assert.True(await bench.GetAsync(() => bench.Session.State.MoxEnabled == true && bench.Session.Menu.MoxIsOurs));
        await bench.DoAsync(() => bench.Connection.StopAsync());
        await UntilAsync(() => Mox().Length == 2, "MOX off");
        Assert.StartsWith("W MX0", Mox()[1]);

        // The other's stays when this one goes.
        await bench.ConnectAsync();
        await other.SendAsync(new SetMox(true));
        await bench.UntilStateAsync(state => state.MoxEnabled == true, "the other's MOX");
        await bench.DoAsync(() => bench.Connection.StopAsync());
        await Task.Delay(400);
        Assert.Equal(3, Mox().Length);
        await other.SendAsync(new SetMox(false));
        await UntilAsync(() => Mox().Length == 4, "MOX off");
    }

    private static CwSender Sender(RigSession session) => new(new CwRigLink
    {
        Client = () => session.CwKeyer, BlockReason = session.CwSendBlockReason, SpeedWpm = () => session.State.CwSpeedWpm,
        Ptt = () => session.State.Ptt, PitchHz = () => 600, BeforeKeyAsync = session.StopMemoryScanBeforeTransmitAsync,
        Station = () => ("TE5T", "FN31"),
    });

    [Fact]
    public async Task CwGoesThroughTheHubsKeyerAndStops()
    {
        await using var bench = new Bench();
        await bench.StartAsync();
        CwSender sender = null!;
        await DoAsync(bench, () =>
        {
            sender = Sender(bench.Session);
            bench.Session.Options.SenderTransmits = () => sender.IsKeying;
            bench.Session.StopSenders += (_, _) => sender.Stop();
            Assert.Null(sender.Enqueue("cq cq cq de te5t te5t te5t k"));
        });
        await UntilAsync(() => bench.Radio.Since(0).Any(line => line.StartsWith("W KY01")), "the keyer");
        Assert.Contains("w KM1CQ CQ CQ DE TE5T TE5T TE5T K;", bench.Radio.Since(0));
        await DoAsync(bench, () => bench.Session.SetHubTransmitEnabled(false));
        await UntilAsync(() => bench.Radio.Since(0).Any(line => line.StartsWith("W KY00")), "the stop");
        Assert.Equal(CwSendState.Stopped, await bench.GetAsync(() => sender.Items.Single().State));
        Assert.Equal(CwSendBlockKind.TransmitBlocked, await bench.GetAsync(() => bench.Session.CwSendBlockReason()?.Kind));
    }

    [Fact]
    public async Task ItWaitsForAMacsKeyerAndGivesItBack()
    {
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        List<string> got = [];
        var acquires = 0;
        _ = Task.Run(async () =>
        {
            var socket = (await (await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;
            Task Say(object message) => socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, default);
            await Say(new { type = "state", state = new { frequencyHz = 14_030_000, mode = "CW", ptt = false, transmitEnabled = true, breakIn = true, cwSpeedWpm = 40 } });
            var buffer = new byte[4096];
            while (true)
            {
                var part = await socket.ReceiveAsync(buffer, default);
                if (part.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }
                var text = Encoding.UTF8.GetString(buffer, 0, part.Count);
                var message = JsonDocument.Parse(text).RootElement;
                var isKeyer = message.TryGetProperty("type", out var type) && type.GetString() == "cw_keyer";
                var action = message.TryGetProperty("action", out var a) ? a.GetString() : null;
                lock (got)
                {
                    got.Add(!isKeyer ? message.GetProperty("cmd").GetString() + " " + message.GetProperty("value") : action ?? (message.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? "write" : "check"));
                }
                if (isKeyer)
                {
                    var id = message.GetProperty("id").GetInt32();
                    await (action == "acquire" && ++acquires == 1
                        ? Say(new { type = "cw_keyer_reply", id, busy = "the Mac's CW window", busyCode = "mac_cw_window" })
                        : Say(new { type = "cw_keyer_reply", id, stored = "E" }));
                }
            }
        });
        using var context = new SingleThreadContext("client");
        CwSender sender = null!;
        RigConnection connection = null!;
        List<string?> activities = [];
        await context.InvokeAsync(() =>
        {
            var session = new RigSession(new RigSessionOptions(), audioChannelsSwapped: false);
            connection = new RigConnection(session, TimeSpan.FromMilliseconds(200));
            connection.StartHub("127.0.0.1", port);
            sender = Sender(session);
            sender.Changed += () => activities.Add(sender.Activity);
            sender.Enqueue("e");
            return Task.CompletedTask;
        });
        string[] Got() { lock (got) { return [.. got]; } }
        await UntilAsync(() => Got().LastOrDefault() == "release", "the line to go out");
        await context.InvokeAsync(connection.StopAsync);
        Assert.Equal(["acquire", "acquire", "check", "write", Got()[4], "release"], Got());
        Assert.Contains("1", Got()[4]);
        Assert.Contains("Waiting: the Mac's CW window is sending", activities);
    }
}

public partial class CwRemoteKeyingDriverTests
{
    [Fact]
    public async Task ThroughAHubItReachesTheSameServiceAndTheLockEndsIt()
    {
        using var pi = new FakePi();
        using var radio = new FakeRigctld();
        var data = Directory.CreateTempSubdirectory("ftx1-hub-key-").FullName;
        var port = FreePort();
        await using var hub = new HeadlessHub(100, 2, IPAddress.Loopback, radio.Port, port, data, cwKeyPort: pi.Port);
        await hub.Started.WaitAsync(TimeSpan.FromSeconds(12));
        var source = new FakeKeySource();
        CwKeySnapshot last = new();
        var driver = new CwRemoteKeyingDriver(source, "127.0.0.1", "test", new CwRemoteSettings(CwKeyingLine.Dtr, false, 0.3, 1.0, 5),
            s => Volatile.Write(ref last, s), port, throughHub: true);
        driver.Start();
        Thread.Sleep(50);
        source.Send(CwKeySourceEvent.Changed(CwKeyLinkState.Connected("FTX1CW", 1)));
        driver.SetArmed(true);
        Assert.True(CwKeyWaits.Until(() => pi.Types.LastOrDefault() == "cw_hello"));
        Assert.Contains("through the hub", pi.Messages[0].GetProperty("id").GetString());
        pi.SendStatus(keyed: false);
        Assert.True(CwKeyWaits.Until(() => Volatile.Read(ref last) is { Armed: true, Cutoff: null }));
        source.Send(CwKeySourceEvent.Received(CwKeyLine.KeyDown(1000), 0));
        source.Send(CwKeySourceEvent.Received(CwKeyLine.KeyUp(1060), 0));
        Assert.True(CwKeyWaits.Until(() => pi.Types.Count(t => t == "cw") == 2));
        Assert.Equal([1000u, 1060u], pi.Messages.Where(m => m.GetProperty("type").GetString() == "cw").Select(m => m.GetProperty("t").GetUInt32()));

        await hub.DoAsync(async (session, host) => await host.Options.SetTransmitEnabledAsync(false));
        Assert.True(CwKeyWaits.Until(() => pi.Types.Last() == "cw_bye"));
        Assert.True(CwKeyWaits.Until(() => Volatile.Read(ref last).Cutoff is not null));
        await hub.DoAsync(async (session, host) => await host.Options.SetTransmitEnabledAsync(true));
        Assert.True(CwKeyWaits.Until(() => pi.Types.Last() == "cw_hello"));
        driver.Shutdown();
        Assert.True(CwKeyWaits.Until(() => pi.Types.Last() == "cw_bye"));
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task ItSaysWhenTheHubTakesNoKey(bool isMac)
    {
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var request = await listener.GetContextAsync();
                if (!isMac)
                {
                    request.Response.StatusCode = 404;
                    request.Response.Close();
                    continue;
                }
                // Takes any path for an iPad's.
                var socket = (await request.AcceptWebSocketAsync(null)).WebSocket;
                await socket.SendAsync("""{"type":"state","state":{"frequencyHz":1}}"""u8.ToArray(), WebSocketMessageType.Text, true, default);
            }
        });
        var source = new FakeKeySource();
        CwKeySnapshot last = new();
        var driver = new CwRemoteKeyingDriver(source, "127.0.0.1", "test", new CwRemoteSettings(CwKeyingLine.Dtr, false, 0.3, 1.0, 5),
            s => Volatile.Write(ref last, s), port, throughHub: true);
        driver.Start();
        Thread.Sleep(50);
        source.Send(CwKeySourceEvent.Changed(CwKeyLinkState.Connected("FTX1CW", 1)));
        driver.SetArmed(true);
        Assert.True(await Task.Run(() => CwKeyWaits.Until(() => Volatile.Read(ref last).Cutoff?.Description.Contains("can't key CW from here") == true)));
        driver.Shutdown();
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}
