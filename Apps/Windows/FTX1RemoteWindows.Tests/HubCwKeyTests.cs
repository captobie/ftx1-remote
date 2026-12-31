using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using FTX1RemoteWindows.Services.Hub;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// A CW key on a client's computer through the Pi's hub (HubCwKeyRelay), with a
/// stand-in for the keying service.
public class HubCwKeyTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    /// Records the messages; answers cw_hello as ftx1-cwkey.py does.
    internal sealed class KeyingService : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<JsonObject> _messages = [];
        private volatile TcpClient? _current;
        private int _open;
        public volatile bool Refuses;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public int Open => Volatile.Read(ref _open);

        public KeyingService()
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var client = await _listener.AcceptTcpClientAsync();
                        _current = client;
                        _ = ServeAsync(client);
                    }
                }
                catch (Exception)
                {
                }
            });
        }

        public List<string> Lines
        {
            get
            {
                lock (_messages)
                {
                    return _messages.Select(m => $"{m["type"]} {m["seq"]}{(m["t"] is { } t ? $" {t}" : "")}{(m["state"] is { } s ? $" {s}" : "")}").ToList();
                }
            }
        }

        public JsonObject Hello
        {
            get
            {
                lock (_messages)
                {
                    return _messages.Last(m => (string?)m["type"] == "cw_hello");
                }
            }
        }

        public void Drop() => _current?.Dispose();

        private async Task ServeAsync(TcpClient client)
        {
            Interlocked.Increment(ref _open);
            try
            {
                using var reader = new StreamReader(client.GetStream());
                if (Refuses)
                {
                    await SayAsync(client, """{"type": "cw_status", "armed": false, "keyed": false, "holder": false, "cutoff": "Another client holds the key", "latched": null, "error": null, "playoutDelayMs": null}""");
                    client.Client.Shutdown(SocketShutdown.Send);
                }
                while (await reader.ReadLineAsync() is { } line)
                {
                    var message = (JsonObject)JsonNode.Parse(line)!;
                    lock (_messages)
                    {
                        _messages.Add(message);
                    }
                    if ((string?)message["type"] == "cw_hello" && !Refuses)
                    {
                        await SayAsync(client, """{"type": "cw_status", "armed": true, "keyed": false, "holder": true, "cutoff": null, "latched": null, "error": null, "playoutDelayMs": 300}""");
                    }
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                client.Dispose();
                Interlocked.Decrement(ref _open);
            }
        }

        private static async Task SayAsync(TcpClient client, string line) => await client.GetStream().WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));

        public void Dispose()
        {
            _listener.Stop();
            Drop();
        }
    }

    private sealed class Bench : IAsyncDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-cwkey-test-").FullName;
        private readonly int _port = HubRunnerTests.FreePort();
        public FakeRigctld Radio { get; } = new();
        public KeyingService Service { get; } = new();
        public HubRunner Hub { get; private set; } = null!;

        public static async Task<Bench> StartAsync(bool transmitEnabled = true)
        {
            var bench = new Bench();
            bench.Hub = new HubRunner(new HubSettings { RigHost = "127.0.0.1", License = "off", Port = bench._port, PollIntervalMs = 300, SlowPollEvery = 5 }, bench._folder,
                new HubRunnerOptions
                {
                    RigctldPort = bench.Radio.Port, AudioPort = HubRunnerTests.FreePort(), CwKeyPort = bench.Service.Port, LoopbackOnly = true,
                    TransmitEnabledAtStart = transmitEnabled,
                });
            await bench.Hub.StartAsync().WaitAsync(Limit);
            await bench.Hub.Connected.WaitAsync(Limit);
            return bench;
        }

        public Task LockAsync(bool locked) => Hub.DoAsync((_, hub) => hub.Options.SetTransmitEnabledAsync(!locked));

        public async Task<Key> ConnectKeyAsync()
        {
            var key = new Key();
            await key.Socket.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}/cw-key"), CancellationToken.None).WaitAsync(Limit);
            key.Listen();
            return key;
        }

        public async ValueTask DisposeAsync()
        {
            await Hub.DisposeAsync();
            Radio.Dispose();
            Service.Dispose();
            Directory.Delete(_folder, recursive: true);
        }
    }

    private sealed class Key
    {
        public ClientWebSocket Socket { get; } = new();
        private uint _seq;
        public volatile JsonObject? Status;
        public volatile bool Closed;

        public void Listen() => _ = Task.Run(async () =>
        {
            var buffer = new byte[4096];
            try
            {
                while (true)
                {
                    var result = await Socket.ReceiveAsync(buffer, CancellationToken.None);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }
                    Status = (JsonObject)JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, result.Count))!;
                }
            }
            catch (Exception)
            {
            }
            Closed = true;
        });

        public Task SendRawAsync(string text) => Socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Binary, true, CancellationToken.None);

        public Task HelloAsync()
        {
            _seq = 0;
            return SendRawAsync("""{"type":"cw_hello","seq":0,"id":"Mac","version":1,"line":"DTR","inverted":false,"playoutDelayMs":250,"heartbeatTimeoutMs":1000,"maxKeyDownMs":5000}""");
        }

        public Task SendAsync(string type, uint t, string? state = null) =>
            SendRawAsync($$"""{"type":"{{type}}","seq":{{++_seq}},"t":{{t}}{{(state is null ? "" : $",\"state\":\"{state}\"")}}}""");

        public string? Cutoff => (string?)Status?["cutoff"];
        /// The keying service has answered, and would key.
        public bool Ready => Status is { } s && (bool)s["armed"]! && s["cutoff"] is null && s["playoutDelayMs"] is not null;
    }

    private static async Task UntilAsync(Func<bool> done, string what)
    {
        var deadline = DateTime.UtcNow + Limit;
        while (!done())
        {
            Assert.True(DateTime.UtcNow < deadline, "Waited too long for " + what);
            await Task.Delay(10);
        }
    }

    private static async Task<Key> ReadyKeyAsync(Bench bench)
    {
        var key = await bench.ConnectKeyAsync();
        await key.HelloAsync();
        await UntilAsync(() => key.Ready || key.Closed, "the keying service's answer");
        // Refused: the hub hasn't let go of the client before it yet.
        for (var tries = 0; !key.Ready && tries < 20; tries++)
        {
            await Task.Delay(200);
            key = await bench.ConnectKeyAsync();
            await key.HelloAsync();
            await UntilAsync(() => key.Ready || key.Closed, "the keying service's answer");
        }
        Assert.True(key.Ready);
        return key;
    }

    [Fact]
    public async Task KeyEventsReachTheKeyingServiceUnchanged()
    {
        await using var bench = await Bench.StartAsync();
        var key = await ReadyKeyAsync(bench);
        Assert.Equal("DTR", (string?)bench.Service.Hello["line"]);
        Assert.Equal(250, (int)bench.Service.Hello["playoutDelayMs"]!);
        await key.SendAsync("cw", 4294967290, "down");
        await key.SendAsync("cw", 54, "up");
        await key.SendAsync("cw_hb", 200);
        await key.SendRawAsync("""{"type":"cw_bye","seq":4}""");
        await UntilAsync(() => key.Closed && bench.Service.Open == 0, "the end");
        Assert.Equal(["cw_hello 0", "cw 1 4294967290 down", "cw 2 54 up", "cw_hb 3 200", "cw_bye 4"], bench.Service.Lines);
    }

    [Fact]
    public async Task TheLockKeepsTheServiceUnreachedAndReleasesAHeldKey()
    {
        await using var bench = await Bench.StartAsync(transmitEnabled: false);
        var key = await bench.ConnectKeyAsync();
        await key.HelloAsync();
        await UntilAsync(() => key.Cutoff is not null, "the reason");
        await key.SendAsync("cw", 100, "down");
        await Task.Delay(200);
        Assert.Empty(bench.Service.Lines);

        // Unlocked with the key still held: only what comes after goes on.
        await bench.LockAsync(false);
        await UntilAsync(() => key.Ready, "unlocking");
        Assert.Equal(["cw_hello 1"], bench.Service.Lines);
        await key.SendAsync("cw", 200, "up");
        await key.SendAsync("cw", 300, "down");
        await UntilAsync(() => bench.Service.Lines.Count == 3, "the key");

        await bench.LockAsync(true);
        await UntilAsync(() => bench.Service.Open == 0, "the release");
        Assert.Equal("cw_bye 3", bench.Service.Lines[^1]);
        await UntilAsync(() => key.Cutoff is not null, "the reason");
    }

    [Fact]
    public async Task AClientThatVanishesOrAHubThatStopsReleasesTheKey()
    {
        await using var bench = await Bench.StartAsync();
        var key = await ReadyKeyAsync(bench);
        await key.SendAsync("cw", 100, "down");
        key.Socket.Abort();
        await UntilAsync(() => bench.Service.Open == 0, "the release");

        key = await ReadyKeyAsync(bench);
        await key.SendAsync("cw", 100, "down");
        await bench.Hub.StopAsync("test").WaitAsync(Limit);
        await UntilAsync(() => bench.Service.Open == 0, "the release");
    }

    [Fact]
    public async Task OneKeyAtATimeAndAServiceThatIsTakenSaysSo()
    {
        await using var bench = await Bench.StartAsync();
        var first = await ReadyKeyAsync(bench);
        var second = await bench.ConnectKeyAsync();
        await UntilAsync(() => second.Closed, "the refusal");
        Assert.False((bool)second.Status!["holder"]!);

        await first.SendRawAsync("""{"type":"cw_bye","seq":1}""");
        await UntilAsync(() => first.Closed, "the end");
        bench.Service.Refuses = true;
        var third = await bench.ConnectKeyAsync();
        await third.HelloAsync();
        await UntilAsync(() => third.Cutoff is not null, "the service's refusal");
        await Task.Delay(200);
        Assert.Equal("Another client holds the key", third.Cutoff);
    }

    [Fact]
    public async Task AServiceThatGoesAwayIsTriedAgain()
    {
        await using var bench = await Bench.StartAsync();
        var key = await ReadyKeyAsync(bench);
        bench.Service.Drop();
        await UntilAsync(() => key.Cutoff is not null, "the reason");
        for (var t = 100u; !key.Ready; t += 250)
        {
            Assert.True(t < 60_000, "never back");
            await key.SendAsync("cw_hb", t);
            await Task.Delay(250);
        }
        Assert.Equal(2, bench.Service.Lines.Count(l => l.StartsWith("cw_hello")));
    }

    [Fact]
    public async Task OnlyKeyMessagesGoOn()
    {
        await using var bench = await Bench.StartAsync();
        var key = await ReadyKeyAsync(bench);
        await key.SendRawAsync("{");
        await key.SendRawAsync("""{"cmd":"ptt","value":true}""");
        await key.SendRawAsync("""{"type":"cw","seq":"1","t":5,"state":"down"}""");
        await key.SendAsync("cw_hb", 5);
        await UntilAsync(() => bench.Service.Lines.Count == 2, "the heartbeat");
        Assert.Equal("cw_hb 1 5", bench.Service.Lines[^1]);
        Assert.DoesNotContain("T currVFO 1", bench.Radio.Since(0));
    }
}
