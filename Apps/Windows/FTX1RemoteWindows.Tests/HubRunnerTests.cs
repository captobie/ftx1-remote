using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The Pi's hub (HubRunner): connecting by itself, what it leaves behind when it
/// stops, and what it finds when it starts.
public class HubRunnerTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private const string Key = "T currVFO 1", Unkey = "T currVFO 0", MoxOff = "W MX0; 0", KeyerStop = "W KY00; 0";
    private const string PttOn = """{"cmd":"ptt","value":true}""", Unlock = """{"cmd":"set_transmit_enabled","value":true}""";

    private sealed class NoSink : ITxAudioSink
    {
        public void Send(byte[] pcm) { }
        public void Finish() { }
    }

    private sealed class Bench : IAsyncDisposable
    {
        public string Folder { get; } = Directory.CreateTempSubdirectory("ftx1-runner-test-").FullName;
        public int RigPort { get; } = FreePort();
        public int AudioPort { get; } = FreePort();
        private readonly int _hubPort = FreePort();
        public FakeRigctld? Radio { get; private set; }
        public HubRunner? Hub { get; private set; }
        public string Marker => Path.Combine(Folder, "keyed");

        public FakeRigctld TurnOnRadio(int model = 1051)
        {
            Radio = new FakeRigctld(null, RigPort);
            Radio.Rig.Model = model;
            return Radio;
        }

        public async Task<HubRunner> StartHubAsync()
        {
            Hub = new HubRunner(new HubSettings { RigHost = "127.0.0.1", License = "off", Port = _hubPort, PollIntervalMs = 300, SlowPollEvery = 5 }, Folder,
                new HubRunnerOptions
                {
                    RigctldPort = RigPort, AudioPort = AudioPort, LoopbackOnly = true,
                    ConnectRetry = TimeSpan.FromMilliseconds(200), OpenTransmitSink = () => new NoSink(),
                });
            await Hub.StartAsync().WaitAsync(Limit);
            return Hub;
        }

        public async Task<ClientWebSocket> ConnectClientAsync()
        {
            var socket = new ClientWebSocket();
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{_hubPort}/"), CancellationToken.None).WaitAsync(Limit);
            _ = Task.Run(async () =>
            {
                var buffer = new byte[64 * 1024];
                try
                {
                    while (true)
                    {
                        await socket.ReceiveAsync(buffer, CancellationToken.None);
                    }
                }
                catch (Exception)
                {
                }
            });
            return socket;
        }

        public int Sent(string line) => Radio!.Since(0).Count(l => l == line);
        public Task UntilSentAsync(string line, int times = 1) => UntilAsync(() => Sent(line) >= times, line);

        public async ValueTask DisposeAsync()
        {
            if (Hub is not null)
            {
                await Hub.DisposeAsync();
            }
            Radio?.Dispose();
            Directory.Delete(Folder, recursive: true);
        }
    }

    internal static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private static Task SendAsync(ClientWebSocket client, string json) =>
        client.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Binary, true, CancellationToken.None);

    private static async Task UntilAsync(Func<bool> done, string what)
    {
        var deadline = DateTime.UtcNow + Limit;
        while (!done())
        {
            Assert.True(DateTime.UtcNow < deadline, "Waited too long for " + what);
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task WaitsForARadioThatIsntThereYetWithClientsAlreadyConnected()
    {
        await using var bench = new Bench();
        var hub = await bench.StartHubAsync();
        using var client = await bench.ConnectClientAsync();
        await Task.Delay(500);
        Assert.False(hub.Connected.IsCompleted);
        bench.TurnOnRadio();
        await hub.Connected.WaitAsync(Limit);
    }

    [Fact]
    public async Task ARadioThatComesBackIsPolledAgain()
    {
        await using var bench = new Bench();
        bench.TurnOnRadio();
        await (await bench.StartHubAsync()).Connected.WaitAsync(Limit);
        bench.Radio!.Dispose();
        await Task.Delay(1000);
        bench.TurnOnRadio();
        await bench.UntilSentAsync("W FA; ;", 2);
    }

    [Fact]
    public async Task LeavesAnotherRadioAlone()
    {
        await using var bench = new Bench();
        bench.TurnOnRadio(model: 3085);
        var hub = await bench.StartHubAsync();
        await bench.UntilSentAsync("\\dump_caps", 2);
        Assert.False(hub.Connected.IsCompleted);
        Assert.All(bench.Radio!.Since(0), l => Assert.True(l is "(connects)" or "\\dump_caps", l));
    }

    [Fact]
    public async Task StartsLockedAndTheClientsLockButtonOpensIt()
    {
        await using var bench = new Bench();
        bench.TurnOnRadio();
        await (await bench.StartHubAsync()).Connected.WaitAsync(Limit);
        using var client = await bench.ConnectClientAsync();
        await SendAsync(client, PttOn);
        await SendAsync(client, """{"cmd":"set_freq","value":14074000}""");
        await bench.UntilSentAsync("F Main 14074000");
        Assert.Equal(0, bench.Sent(Key));
        await SendAsync(client, Unlock);
        await SendAsync(client, PttOn);
        await bench.UntilSentAsync(Key);
    }

    [Theory]
    [InlineData(PttOn, Key, Unkey)]
    [InlineData("""{"cmd":"set_mox","value":true}""", "W MX1; 0", MoxOff)]
    [InlineData("""{"cmd":"play_cw_text_memory","value":1}""", "W KY01; 0", KeyerStop)]
    public async Task StoppingEndsWhatAClientKeyedAndClearsTheMarker(string command, string keys, string ends)
    {
        await using var bench = new Bench();
        bench.TurnOnRadio();
        var hub = await bench.StartHubAsync();
        await hub.Connected.WaitAsync(Limit);
        using var client = await bench.ConnectClientAsync();
        await SendAsync(client, Unlock);
        Assert.False(File.Exists(bench.Marker));
        await SendAsync(client, command);
        await bench.UntilSentAsync(keys);
        Assert.True(File.Exists(bench.Marker));
        await hub.StopAsync("test").WaitAsync(Limit);
        Assert.Equal(1, bench.Sent(ends));
        Assert.False(File.Exists(bench.Marker));
    }

    [Fact]
    public async Task AReleaseClearsTheMarker()
    {
        await using var bench = new Bench();
        bench.TurnOnRadio();
        await (await bench.StartHubAsync()).Connected.WaitAsync(Limit);
        using var client = await bench.ConnectClientAsync();
        await SendAsync(client, Unlock);
        await SendAsync(client, PttOn);
        await bench.UntilSentAsync(Key);
        await SendAsync(client, """{"cmd":"ptt","value":false}""");
        await UntilAsync(() => !File.Exists(bench.Marker), "the marker to go");
        Assert.Equal(1, bench.Sent(Unkey));
    }

    [Fact]
    public async Task MoxEndsWithTheLastClient()
    {
        await using var bench = new Bench();
        bench.TurnOnRadio();
        await (await bench.StartHubAsync()).Connected.WaitAsync(Limit);
        using var client = await bench.ConnectClientAsync();
        await SendAsync(client, Unlock);
        await SendAsync(client, """{"cmd":"set_mox","value":true}""");
        await bench.UntilSentAsync("W MX1; 0");
        client.Abort();
        await bench.UntilSentAsync(MoxOff);
    }

    /// The radio is out of reach when the client drops.
    [Theory]
    [InlineData(PttOn, Key, Unkey)]
    [InlineData("""{"cmd":"set_mox","value":true}""", "W MX1; 0", MoxOff)]
    public async Task UnkeysOnceTheRadioIsBack(string command, string keys, string ends)
    {
        await using var bench = new Bench();
        bench.TurnOnRadio();
        await (await bench.StartHubAsync()).Connected.WaitAsync(Limit);
        using var client = await bench.ConnectClientAsync();
        await SendAsync(client, Unlock);
        await SendAsync(client, command);
        await bench.UntilSentAsync(keys);
        bench.Radio!.Dispose();
        client.Abort();
        await Task.Delay(1500);
        Assert.True(File.Exists(bench.Marker));
        // Still keyed, as a real one would be.
        bench.TurnOnRadio().Rig.Handle(keys);
        await bench.UntilSentAsync(ends);
        await UntilAsync(() => !File.Exists(bench.Marker), "the marker to go");
    }

    [Fact]
    public async Task AStartAfterACrashUnkeysBeforeAnythingElse()
    {
        await using var bench = new Bench();
        File.WriteAllText(bench.Marker, "");
        bench.TurnOnRadio();
        await (await bench.StartHubAsync()).Connected.WaitAsync(Limit);
        Assert.Equal(["(connects)", "\\dump_caps", "(connects)", Unkey, KeyerStop, MoxOff], bench.Radio!.Since(0).Take(6));
        Assert.False(File.Exists(bench.Marker));
    }

    [Fact]
    public async Task HoldsTheAudioOnlyWhileAClientIsConnected()
    {
        await using var bench = new Bench();
        bench.TurnOnRadio();
        using var audio = new TcpListener(IPAddress.Loopback, bench.AudioPort);
        audio.Start();
        await (await bench.StartHubAsync()).Connected.WaitAsync(Limit);
        await Task.Delay(500);
        Assert.False(audio.Pending());
        for (var round = 0; round < 2; round++)
        {
            using var client = await bench.ConnectClientAsync();
            using var held = await audio.AcceptTcpClientAsync().WaitAsync(Limit);
            client.Abort();
            Assert.Equal(0, await held.GetStream().ReadAsync(new byte[1]).AsTask().WaitAsync(Limit));
        }
    }

    /// Both let the audio go at the same moment.
    [Fact]
    public async Task StopsWhileTheLastClientIsLeaving()
    {
        await using var bench = new Bench();
        bench.TurnOnRadio();
        await (await bench.StartHubAsync()).Connected.WaitAsync(Limit);
        using var audio = new TcpListener(IPAddress.Loopback, bench.AudioPort);
        audio.Start();
        for (var round = 0; round < 10; round++)
        {
            using var client = await bench.ConnectClientAsync();
            using var held = await audio.AcceptTcpClientAsync().WaitAsync(Limit);
            client.Abort();
            await Task.Delay(round);
            await bench.Hub!.StopAsync("test").WaitAsync(Limit);
            await bench.Hub.DisposeAsync();
            await (await bench.StartHubAsync()).Connected.WaitAsync(Limit);
        }
    }

    [Fact]
    public async Task RemembersTheAudioSwap()
    {
        await using var bench = new Bench();
        bench.TurnOnRadio();
        var hub = await bench.StartHubAsync();
        await hub.Connected.WaitAsync(Limit);
        using (var client = await bench.ConnectClientAsync())
        {
            await SendAsync(client, """{"cmd":"swap_active_vfo"}""");
            await UntilAsync(() => File.Exists(Path.Combine(bench.Folder, "audio-swapped")), "the swap to be saved");
        }
        await hub.DisposeAsync();
        var again = await bench.StartHubAsync();
        await again.Connected.WaitAsync(Limit);
        await again.DoAsync((session, _) =>
        {
            Assert.True(session.SwapTracker.Swapped);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task StopsWhileStillLookingForTheRadio()
    {
        await using var bench = new Bench();
        var hub = await bench.StartHubAsync();
        await hub.StopAsync("test").WaitAsync(Limit);
    }
}
