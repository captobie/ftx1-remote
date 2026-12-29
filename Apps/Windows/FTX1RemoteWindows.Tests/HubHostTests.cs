using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The hub with no window (HubHost on a RigSession) against the fake radio,
/// driven over a real WebSocket: mostly the ways a client's transmission has to
/// end when nobody releases it.
public class HubHostTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(12);

    private sealed class Sink : ITxAudioSink
    {
        public int Bytes;
        public bool Finished;
        public void Send(byte[] pcm) => Interlocked.Add(ref Bytes, pcm.Length);
        public void Finish() => Volatile.Write(ref Finished, true);
    }

    private sealed class Bench : IAsyncDisposable
    {
        private readonly string _data = Directory.CreateTempSubdirectory("ftx1-hub-test-").FullName;
        public FakeRigctld Radio { get; } = new();
        public HeadlessHub Hub { get; }
        public List<Sink> Sinks { get; } = [];
        private readonly int _port;

        public Bench()
        {
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                _port = ((IPEndPoint)probe.LocalEndpoint).Port;
            }
            Hub = new HeadlessHub(300, 5, IPAddress.Loopback, Radio.Port, _port, _data, () =>
            {
                var sink = new Sink();
                Sinks.Add(sink);
                return sink;
            });
        }

        public async Task<Client> ConnectAsync()
        {
            await Hub.Started.WaitAsync(Limit);
            var socket = new ClientWebSocket();
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}/"), CancellationToken.None).WaitAsync(Limit);
            return new Client(socket);
        }

        /// How often this line went to the radio.
        public int Sent(string line) => Radio.Since(0).Count(l => l == line);

        public Task UntilSentAsync(string line, int times = 1) => UntilAsync(() => Sent(line) >= times, line);

        public async ValueTask DisposeAsync()
        {
            await Hub.DisposeAsync();
            Radio.Dispose();
            Directory.Delete(_data, recursive: true);
        }
    }

    private sealed class Client : IDisposable
    {
        private readonly ClientWebSocket _socket;
        private readonly PushedState _state = new();
        public Dictionary<string, string> State { get; } = [];
        public List<JsonElement> Others { get; } = [];

        public Client(ClientWebSocket socket)
        {
            _socket = socket;
            _ = ReceiveAsync();
        }

        public Task SendAsync(string json) =>
            _socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Binary, true, CancellationToken.None);

        public Task SendAudioAsync() =>
            _socket.SendAsync(new byte[] { 0x02, 1, 2, 3, 4 }, WebSocketMessageType.Binary, true, CancellationToken.None);

        public Task UntilStateAsync(string name, string value) => UntilAsync(() =>
        {
            foreach (var change in _state.TakeChanges())
            {
                var space = change.IndexOf(' ');
                State[change[..space]] = change[(space + 1)..];
            }
            return State.GetValueOrDefault(name) == value;
        }, $"{name} {value}");

        private async Task ReceiveAsync()
        {
            var buffer = new byte[256 * 1024];
            try
            {
                while (true)
                {
                    using var message = new MemoryStream();
                    WebSocketReceiveResult part;
                    do
                    {
                        part = await _socket.ReceiveAsync(buffer, CancellationToken.None);
                        message.Write(buffer, 0, part.Count);
                    }
                    while (!part.EndOfMessage);
                    if (part.MessageType != WebSocketMessageType.Text)
                    {
                        continue;
                    }
                    _state.Received(message.ToArray());
                    var json = JsonDocument.Parse(message.ToArray()).RootElement;
                    if (json.GetProperty("type").GetString() != "state")
                    {
                        lock (Others)
                        {
                            Others.Add(json);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException or JsonException)
            {
            }
        }

        public async Task<JsonElement> UntilMessageAsync(string type)
        {
            JsonElement? Find()
            {
                lock (Others)
                {
                    return Others.Where(m => m.GetProperty("type").GetString() == type).Cast<JsonElement?>().LastOrDefault();
                }
            }
            await UntilAsync(() => Find() is not null, type);
            return Find()!.Value;
        }

        /// Gone without a goodbye.
        public void Dispose() => _socket.Abort();
    }

    private static async Task UntilAsync(Func<bool> done, string what)
    {
        var deadline = DateTime.UtcNow + Limit;
        while (!done())
        {
            Assert.True(DateTime.UtcNow < deadline, "Waited too long for " + what);
            await Task.Delay(20);
        }
    }

    private const string Key = "T currVFO 1", Unkey = "T currVFO 0";
    private const string PttOn = """{"cmd":"ptt","value":true}""", PttOff = """{"cmd":"ptt","value":false}""";

    [Fact]
    public async Task AClientsPttKeysAndItsAudioIsSentUntilTheRelease()
    {
        await using var bench = new Bench();
        using var client = await bench.ConnectAsync();
        await client.SendAsync(PttOn);
        await client.SendAudioAsync();
        await bench.UntilSentAsync(Key);
        await client.UntilStateAsync("ptt", "true");
        await UntilAsync(() => bench.Sinks.Count == 1 && bench.Sinks[0].Bytes == 4, "the audio");
        await client.SendAsync(PttOff);
        await bench.UntilSentAsync(Unkey);
        await client.UntilStateAsync("ptt", "false");
        Assert.True(bench.Sinks[0].Finished);
    }

    [Fact]
    public async Task AClientThatDropsWhileKeyedIsUnkeyed()
    {
        await using var bench = new Bench();
        var client = await bench.ConnectAsync();
        await client.SendAsync(PttOn);
        await bench.UntilSentAsync(Key);
        client.Dispose();
        await bench.UntilSentAsync(Unkey);
    }

    [Fact]
    public async Task AClientWhoseAudioStopsIsUnkeyed()
    {
        await using var bench = new Bench();
        using var client = await bench.ConnectAsync();
        await client.SendAsync(PttOn);
        await client.SendAudioAsync();
        await bench.UntilSentAsync(Key);
        await bench.UntilSentAsync(Unkey);
    }

    [Fact]
    public async Task TheLockEndsAClientsTransmissionAndRefusesTheNext()
    {
        await using var bench = new Bench();
        using var client = await bench.ConnectAsync();
        await client.SendAsync(PttOn);
        await client.SendAudioAsync();
        await bench.UntilSentAsync(Key);
        await client.SendAsync("""{"cmd":"set_transmit_enabled","value":false}""");
        await bench.UntilSentAsync(Unkey);
        await client.UntilStateAsync("transmitEnabled", "false");
        await UntilAsync(() => bench.Sinks[0].Finished, "the audio to end");
        await client.SendAsync(PttOn);
        // Behind the refused key in the same queue.
        await client.SendAsync("""{"cmd":"set_freq","value":14074000}""");
        await client.UntilStateAsync("frequencyHz", "14074000");
        Assert.Equal(1, bench.Sent(Key));
    }

    [Fact]
    public async Task TheLockStopsTheKeyerBeforeAnythingSlower()
    {
        await using var bench = new Bench();
        using var client = await bench.ConnectAsync();
        await client.SendAsync("""{"cmd":"play_cw_text_memory","value":1}""");
        await bench.UntilSentAsync("W KY01; 0");
        await client.SendAsync("""{"cmd":"set_transmit_enabled","value":false}""");
        await bench.UntilSentAsync("W MX0; 0");
        Assert.Equal(["W KY01; 0", "W KY00; 0", Unkey, "W MX0; 0"],
            bench.Radio.Since(0).Where(l => l == Unkey || l.StartsWith("W KY0") || l.StartsWith("W MX0")).Take(4));
    }

    [Fact]
    public async Task TurningTheHubOffUnkeysFirst()
    {
        await using var bench = new Bench();
        using var client = await bench.ConnectAsync();
        await client.SendAsync(PttOn);
        await bench.UntilSentAsync(Key);
        await bench.Hub.DoAsync(async (_, hub) =>
        {
            Assert.True(hub.IsKeyed);
            await hub.StopAsync("hub turned off");
            Assert.False(hub.IsKeyed);
            Assert.False(hub.Server.IsListening);
        }).WaitAsync(Limit);
        Assert.True(bench.Sent(Unkey) >= 1);
    }

    [Fact]
    public async Task ClosingUnkeysWithNoSettingsSayingSo()
    {
        await using var bench = new Bench();
        using var client = await bench.ConnectAsync();
        await client.SendAsync(PttOn);
        await bench.UntilSentAsync(Key);
        bench.Hub.Close();
        await bench.UntilSentAsync(Unkey);
    }

    [Fact]
    public async Task AnotherTransmissionHereWaitsForTheClients()
    {
        await using var bench = new Bench();
        using var client = await bench.ConnectAsync();
        await client.SendAsync(PttOn);
        await bench.UntilSentAsync(Key);
        await bench.Hub.DoAsync(async (session, _) =>
        {
            await session.ToggleTuneAsync();
            Assert.False(session.IsTuning);
        }).WaitAsync(Limit);
    }

    [Fact]
    public async Task AKeyerPlayerThatDropsIsStopped()
    {
        await using var bench = new Bench();
        var client = await bench.ConnectAsync();
        await client.SendAsync("""{"cmd":"play_cw_text_memory","value":1}""");
        await bench.UntilSentAsync("W KY01; 0");
        client.Dispose();
        await bench.UntilSentAsync("W KY00; 0");
    }

    [Fact]
    public async Task AClientGetsTheListsAndItsMenuReadAnswered()
    {
        await using var bench = new Bench();
        using var client = await bench.ConnectAsync();
        await client.UntilMessageAsync("memory_list");
        await client.UntilMessageAsync("aprs_list");
        await client.SendAsync("""{"type":"read_menu_item","p1":3,"p2":7,"p3":4}""");
        var answer = await client.UntilMessageAsync("menu_item");
        Assert.Equal(7, answer.GetProperty("p2").GetInt32());
        Assert.False(string.IsNullOrEmpty(answer.GetProperty("value").GetString()));
    }
}
