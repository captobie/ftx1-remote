using System.Net;
using System.Net.Sockets;
using System.Text;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// AprsReceiver and WpsdFollower on a RigSession with no window, against the
/// fake radio.
public class ReceiveFollowersTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(12);
    private const int Rate = 44100;

    private sealed class Bench : IAsyncDisposable
    {
        private readonly string _data = Directory.CreateTempSubdirectory("ftx1-follow-test-").FullName;
        public SingleThreadContext Context { get; } = new("test session");
        public FakeRigctld Radio { get; } = new();
        public RigSession Session { get; private set; } = null!;
        public AprsStore Store { get; private set; } = null!;

        public Task InitAsync(Action<Bench> more) => Context.InvokeAsync(async () =>
        {
            Session = new RigSession(new RigSessionOptions());
            Store = new AprsStore(Path.Combine(_data, "aprs-history.json"), () => 100, () => 100);
            more(this);
            var client = new RigctldClient("127.0.0.1", Radio.Port);
            await client.ConnectAsync();
            Session.Attach(client);
            await Session.PollOnceAsync();
        }).WaitAsync(Limit);

        public Task DoAsync(Func<Task> work) => Context.InvokeAsync(work).WaitAsync(Limit);

        public async Task UntilAsync(Func<bool> done, string what)
        {
            var deadline = DateTime.UtcNow + Limit;
            while (true)
            {
                var ok = false;
                await DoAsync(() =>
                {
                    ok = done();
                    return Task.CompletedTask;
                });
                if (ok)
                {
                    return;
                }
                Assert.True(DateTime.UtcNow < deadline, "Waited too long for " + what);
                await Task.Delay(20);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Context.InvokeAsync(async () =>
            {
                if (Session.Detach() is { } client)
                {
                    await client.DisposeAsync();
                }
                Session.Dispose();
            });
            Context.Dispose();
            Radio.Dispose();
            Directory.Delete(_data, recursive: true);
        }
    }

    /// One packet as 44.1 kHz float audio, with a little silence after it.
    private static float[] Packet(string info, int ssid = 9)
    {
        var frame = Ax25Encoder.Frame(AprsTransmitSettings.Destination, new("N0CALL", ssid), [], Encoding.ASCII.GetBytes(info));
        return [.. Ax25Encoder.Afsk(Ax25Encoder.LineBits(frame, Ax25Encoder.Flags(0.3), 3), Rate, 0.5f), .. new float[4096]];
    }

    [Fact]
    public async Task AprsDecodesOnlyTheReceiverOnTheFrequency()
    {
        await using var bench = new Bench();
        AprsReceiver aprs = null!;
        long mainHz = 0;
        await bench.InitAsync(b => aprs = new AprsReceiver(b.Session, b.Store, hz => hz is { } f && f == Volatile.Read(ref mainHz)));
        await bench.DoAsync(() =>
        {
            Volatile.Write(ref mainHz, bench.Session.State.FrequencyHz);
            Assert.NotEqual(bench.Session.State.FrequencyHz, bench.Session.State.SecondaryFrequencyHz);
            return bench.Session.PollOnceAsync();
        });
        var status = Packet(">On MAIN");
        // SUB hears another station, but isn't on the frequency.
        aprs.Feed(status, Packet(">On SUB", 1), Rate);
        await bench.UntilAsync(() => bench.Store.Stations.Count > 0, "the station");
        await bench.DoAsync(() =>
        {
            var station = Assert.Single(bench.Store.Stations);
            Assert.Equal("N0CALL-9", station.Callsign);
            Assert.Equal(AprsSource.Main, station.Source);
            var tags = aprs.Tags;
            Assert.True(tags.Main);
            Assert.Equal("N0CALL-9", tags.MainCallsign);
            Assert.False(tags.Sub);
            Assert.Null(tags.SubCallsign);
            return Task.CompletedTask;
        });

        // With nobody handling messages they are listed as they are.
        aprs.Feed(Packet(":TE5T     :hello{12"), new float[Rate], Rate);
        await bench.UntilAsync(() => bench.Store.Messages.Any(m => m.Text == "hello"), "the message");

        // Disconnected: no tag, and nothing is decoded.
        await bench.DoAsync(async () =>
        {
            await bench.Session.Detach()!.DisposeAsync();
            Assert.False(aprs.Tags.Main);
        });
        aprs.Dispose();
    }

    [Fact]
    public async Task AMessageHandlerDecidesWhatIsListed()
    {
        await using var bench = new Bench();
        AprsReceiver aprs = null!;
        string? got = null;
        await bench.InitAsync(b => aprs = new AprsReceiver(b.Session, b.Store, hz => hz > 0)
        {
            HandleMessage = (from, to, text, id, side) => got = $"{from} {to} {text} {id} {side}",
        });
        aprs.Feed(new float[Rate], Packet(":TE5T     :hello{12"), Rate);
        await bench.UntilAsync(() => got is not null, "the message");
        Assert.Equal("N0CALL-9 TE5T hello 12 Sub", got);
        Assert.Empty(bench.Store.Messages);
        aprs.Dispose();
    }

    [Fact]
    public async Task TheHotspotIsAskedOnlyWhileASideIsInC4fm()
    {
        using var hotspot = new FakeHotspot();
        await using var bench = new Bench();
        WpsdFollower wpsd = null!;
        await bench.InitAsync(b => wpsd = new WpsdFollower(b.Session, () => hotspot.Host,
            () => TimeSpan.FromMilliseconds(50), () => TimeSpan.FromMilliseconds(50)));
        var state = bench.Session.State;
        await Task.Delay(200);
        Assert.Equal(0, hotspot.Requests);

        await bench.DoAsync(() =>
        {
            state.MainIsC4fm = true;
            wpsd.Update();
            return Task.CompletedTask;
        });
        await bench.UntilAsync(() => state.C4fmCallsign == "DO2EN", "the caller");
        await bench.DoAsync(() =>
        {
            state.MainIsC4fm = state.SubIsC4fm = false;
            wpsd.Update();
            Assert.Null(state.C4fmCallsign);
            return Task.CompletedTask;
        });
        // A reply that was on its way doesn't bring it back.
        await Task.Delay(200);
        await bench.DoAsync(() =>
        {
            Assert.Null(state.C4fmCallsign);
            wpsd.Stop();
            state.MainIsC4fm = true;
            wpsd.Update();
            return Task.CompletedTask;
        });
        var asked = hotspot.Requests;
        await Task.Delay(200);
        Assert.Equal(asked, hotspot.Requests);
    }

    /// A WPSD with one live C4FM caller.
    private sealed class FakeHotspot : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private int _requests;
        public int Requests => Volatile.Read(ref _requests);
        public string Host { get; }

        public FakeHotspot()
        {
            _listener.Start();
            Host = $"127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
            _ = ServeAsync();
        }

        private async Task ServeAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    Interlocked.Increment(ref _requests);
                    await using var stream = client.GetStream();
                    var read = await stream.ReadAsync(new byte[4096]);
                    var body = """[{"mode":"YSF","callsign":"DO2EN","src":"Net","duration":""}]""";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"));
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException)
            {
            }
        }

        public void Dispose() => _listener.Stop();
    }
}
