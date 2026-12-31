using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// Hub mode: a RigSession whose link is a hub, against the real hub on the fake radio.
public class HubClientTests
{
    private static async Task UntilAsync(Func<bool> done, string what)
    {
        for (var i = 0; !done(); i++)
        {
            Assert.True(i < 600, "waited 12 s for " + what);
            await Task.Delay(20);
        }
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private sealed class Bench : IAsyncDisposable
    {
        private readonly string _data = Directory.CreateTempSubdirectory("ftx1-hub-client-").FullName;
        private readonly SingleThreadContext _context = new("client");
        public int Port { get; } = FreePort();
        public FakeRigctld Radio { get; } = new();
        public HeadlessHub? Hub { get; private set; }
        public RigSession Session { get; private set; } = null!;
        public RigConnection Connection { get; private set; } = null!;
        public List<string> Messages { get; } = [];
        public List<RigChange> Changes { get; } = [];

        public async Task StartHubAsync()
        {
            Hub = new HeadlessHub(100, 2, IPAddress.Loopback, Radio.Port, Port, _data);
            await Hub.Started.WaitAsync(TimeSpan.FromSeconds(12));
        }

        public async Task StopHubAsync()
        {
            await Hub!.DisposeAsync();
            Hub = null;
        }

        public Task ConnectAsync(string host = "127.0.0.1") => DoAsync(() =>
        {
            Session = new RigSession(new RigSessionOptions { TransmitEnabled = () => true }, audioChannelsSwapped: false);
            Session.Message += Messages.Add;
            Session.Changed += Changes.Add;
            Connection = new RigConnection(Session, TimeSpan.FromMilliseconds(200));
            Connection.StartHub(host, Port);
            return Task.CompletedTask;
        });

        public async Task StartAsync()
        {
            await StartHubAsync();
            await ConnectAsync();
            await UntilStateAsync(state => state.SubMode is not null && state.BreakIn is not null, "the hub's state");
        }

        public Task DoAsync(Func<Task> work) => _context.InvokeAsync(work);

        public async Task<T> GetAsync<T>(Func<T> read)
        {
            T value = default!;
            await DoAsync(() =>
            {
                value = read();
                return Task.CompletedTask;
            });
            return value;
        }

        public async Task UntilStateAsync(Func<RigState, bool> done, string what)
        {
            for (var i = 0; !await GetAsync(() => Session.IsConnected && done(Session.State)); i++)
            {
                Assert.True(i < 600, "waited 12 s for " + what);
                await Task.Delay(20);
            }
        }

        /// What this side holds, in the hub's own form.
        public Task<Dictionary<string, string>> HereAsync() => GetAsync(() => Values(Session, Session.AudioSwapped));

        public async Task<Dictionary<string, string>> ThereAsync()
        {
            Dictionary<string, string> values = [];
            await Hub!.DoAsync((session, _) =>
            {
                values = Values(session, session.SwapTracker.Swapped);
                return Task.CompletedTask;
            });
            return values;
        }

        private static Dictionary<string, string> Values(RigSession session, bool? swapped)
        {
            var push = RigStateWireMapper.Push(session.State, new HubStateExtras(true, swapped, session.SingleReceive, session.SplitOn,
                session.TxSideSub, false, null, false, null));
            using var json = JsonDocument.Parse(HubWire.Serialize(push));
            return json.RootElement.GetProperty("state").EnumerateObject().Where(value => value.Name != "lastUpdated")
                .ToDictionary(value => value.Name, value => value.Value.GetRawText());
        }

        public async Task UntilSameAsync(string after)
        {
            var difference = "";
            for (var i = 0; i < 300; i++)
            {
                var (here, there) = (await HereAsync(), await ThereAsync());
                difference = string.Join(", ", there.Keys.Union(here.Keys).Where(key => here.GetValueOrDefault(key) != there.GetValueOrDefault(key))
                    .Select(key => $"{key}: {here.GetValueOrDefault(key)} here, {there.GetValueOrDefault(key)} there"));
                if (difference.Length == 0)
                {
                    return;
                }
                await Task.Delay(20);
            }
            Assert.Fail($"after {after}: {difference}");
        }

        public async ValueTask DisposeAsync()
        {
            if (Connection is not null)
            {
                await DoAsync(() => Connection.StopAsync());
            }
            if (Hub is not null)
            {
                await Hub.DisposeAsync();
            }
            _context.Dispose();
            Radio.Dispose();
            Directory.Delete(_data, recursive: true);
        }
    }

    [Theory]
    [InlineData("rig-state-push.full.json")]
    [InlineData("rig-state-push.minimal.json")]
    [InlineData("rig-state-push.vfo.json")]
    [InlineData("windows/windows-state-push.json")]
    public void AStateComesOutAsItWentIn(string file)
    {
        var wire = HubWire.Deserialize(File.ReadAllText(Path.Combine(HubWireTests.FixturesDir, file)))!.State;
        var state = new RigState();
        RigStateWireMapper.Apply(wire, state);
        var again = RigStateWireMapper.From(state, new HubStateExtras(wire.TransmitEnabled, wire.AudioChannelsSwapped, wire.SingleReceive,
            wire.SplitEnabled, wire.TxSide is { } side ? side == 1 : null, wire.AprsActive, wire.AprsLastCallsign, wire.AprsSubActive, wire.AprsSubLastCallsign));
        // Worked out here when the hub doesn't say.
        string[] left = [nameof(RigStateWire.LastUpdated), .. wire.Band is null ? [nameof(RigStateWire.Band)] : Array.Empty<string>(),
            .. wire.FilterSide is null ? [nameof(RigStateWire.FilterSide)] : Array.Empty<string>()];
        var different = typeof(RigStateWire).GetProperties().Where(value => !left.Contains(value.Name)
            && !Equals(value.GetValue(wire), value.GetValue(again))).Select(value => $"{value.Name}: {value.GetValue(wire)} → {value.GetValue(again)}");
        Assert.Equal([], different);
    }

    [Fact]
    public async Task EveryReceiveCommandReachesTheRadioAndComesBack()
    {
        await using var bench = new Bench();
        await bench.StartAsync();
        await bench.UntilSameAsync("connecting");
        Assert.Empty(await bench.GetAsync(() => bench.Messages.Where(message => message.Length > 0).ToList()));

        async Task DoAsync(string what, Func<RigSession, Task> command, string? sent = null)
        {
            var before = bench.Radio.Count;
            await bench.DoAsync(() => command(bench.Session));
            await UntilAsync(() => bench.Radio.Since(before).Any(line => sent is null ? line.StartsWith('W') : line == sent), $"{what}: {sent}");
            await Task.Delay(150);
            await bench.UntilSameAsync(what);
        }

        await DoAsync("MAIN's frequency", s => s.SetMainFrequencyAsync(7_030_000), "F Main 7030000");
        await DoAsync("SUB's frequency", s => s.SetSubFrequencyAsync(145_500_000), "F Sub 145500000");
        await DoAsync("a step", s => s.StepFrequencyAsync(sub: false, 10), "F Main 7030010");
        await DoAsync("MAIN's mode", s => s.SetMainModeAsync(RigMode.Usb), "W MD02; 0");
        await DoAsync("SUB's mode", s => s.SetSubModeAsync(RigMode.Am, c4fm: false), "W MD15; 0");
        await DoAsync("SUB in C4FM", s => s.SetSubModeAsync(null, c4fm: true), "W MD1H; 0");
        await DoAsync("power", s => s.SetPowerLevelAsync(0.3));
        Assert.Equal(0.3, await bench.GetAsync(() => bench.Session.State.PowerLevel));
        await DoAsync("a band", s => s.SetBandAsync(BandPlan.BandNamed("20m")!));
        Assert.Equal("20m", await bench.GetAsync(() => bench.Session.State.Band));
        await DoAsync("a swap", s => s.SwapVfoAsync(), "W SV; 0");
        Assert.True(await bench.GetAsync(() => bench.Session.AudioSwapped));
        await DoAsync("a swap back", s => s.SwapVfoAsync(), "W SV; 0");
        await DoAsync("TX on SUB", s => s.SetTxSideAsync(true), "W FT1; 0");
        await DoAsync("TX on MAIN", s => s.SetTxSideAsync(false), "W FT0; 0");
        await DoAsync("MAIN to MEM", s => s.SetVfoMemoryModeAsync(true));
        Assert.Equal((9, "CW BEACON"), await bench.GetAsync(() => (bench.Session.State.MemoryChannel ?? 0, bench.Session.State.MemoryChannelTag ?? "")));
        await DoAsync("a channel", s => s.SetMemoryChannelAsync(false, 12));
        await DoAsync("the next channel down", s => s.StepMemoryChannelAsync(false, up: false));
        await DoAsync("a recall", s => s.RecallMemoryChannelAsync(12, sub: false));
        Assert.Equal("40M SSB", await bench.GetAsync(() => bench.Session.State.MemoryChannelTag));
        await DoAsync("a scan", s => s.StartMemoryScanAsync(sub: false, up: true), "W SC01; 0");
        Assert.True(await bench.GetAsync(() => bench.Session.State.MemoryScanActive));
        await DoAsync("its stop", s => s.StopMemoryScanFromButtonAsync(), "W SC00; 0");
        await DoAsync("MAIN to VFO", s => s.SetVfoMemoryModeAsync(false));
        await DoAsync("SUB to MEM", s => s.SetSubVfoMemoryModeAsync(true));
        await DoAsync("SUB's channel", s => s.SetMemoryChannelAsync(true, 2));
        await DoAsync("SUB to VFO", s => s.SetSubVfoMemoryModeAsync(false));
        await DoAsync("SPLIT", s => s.SetSplitAsync(true), "W ST1; 0");
        Assert.True(await bench.GetAsync(() => bench.Session.SplitOn));
        await DoAsync("SPLIT off", s => s.SetSplitAsync(false), "W ST0; 0");
        var main = await bench.GetAsync(() => bench.Session.State.FrequencyHz);
        await DoAsync("quick split", s => s.QuickSplitAsync(2_000), $"F Sub {main + 2000}");
        Assert.Equal(main + 2000, await bench.GetAsync(() => bench.Session.State.SecondaryFrequencyHz));
        await bench.DoAsync(() =>
        {
            bench.Session.ToggleAudioSwap();
            return Task.CompletedTask;
        });
        await bench.UntilSameAsync("the audio override");
        Assert.True(await bench.GetAsync(() => bench.Session.AudioSwapped));
        Assert.False(await bench.GetAsync(() => bench.Session.SwapTracker.Swapped));   // this app's own
        Assert.Empty(bench.Radio.Rig.Unknown);
    }

    [Fact]
    public async Task NothingTransmits()
    {
        await using var bench = new Bench();
        await bench.StartAsync();
        await bench.DoAsync(async () =>
        {
            var session = bench.Session;
            Assert.NotNull(session.TransmitBlockReason(TransmitAction.PttOn));
            Assert.NotNull(session.TuneBlockReason());
            Assert.NotNull(session.CwSendBlockReason());
            await session.PressPttAsync();
            await session.ToggleTuneAsync();
            Assert.False(session.IsTuning);
            await session.TransmitEnabledChangedAsync(false);
        });
        Assert.Contains("This app can't transmit through a hub yet.", bench.Messages);
        await Task.Delay(300);
        Assert.DoesNotContain(bench.Radio.Since(0), line => line.StartsWith("T currVFO", StringComparison.Ordinal) || line.StartsWith("W MX1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AValueSetHereStaysUntilTheHubSaysOtherwise()
    {
        await using var bench = new Bench();
        await bench.StartAsync();
        await bench.UntilSameAsync("connecting");
        await bench.DoAsync(async () =>
        {
            await bench.Session.SetPowerLevelAsync(0.42);
            Assert.Equal(0.42, bench.Session.State.PowerLevel);
            // The hub's state from just before.
            var old = new RigStateWire { FrequencyHz = 14_047_500, Mode = "CW", PowerLevel = 0.5 };
            bench.Session.ShowHubState(old);
            Assert.Equal(0.42, bench.Session.State.PowerLevel);
        });
        await bench.UntilSameAsync("the hub's answer");
        Assert.Equal(0.42, await bench.GetAsync(() => bench.Session.State.PowerLevel));

        // A band brings its own frequency, whatever was set just before.
        await bench.DoAsync(async () =>
        {
            await bench.Session.SetMainFrequencyAsync(14_111_000);
            await bench.Session.SetBandAsync(BandPlan.BandNamed("40m")!);
            var there = new RigStateWire { FrequencyHz = 7_050_000, Mode = "CW" };
            bench.Session.ShowHubState(there);
            Assert.Equal(7_050_000, bench.Session.State.FrequencyHz);
        });
        await bench.UntilSameAsync("the band");

        // One it refuses: the radio is on a memory channel.
        await bench.DoAsync(() => bench.Session.SetVfoMemoryModeAsync(true));
        await bench.UntilStateAsync(state => state.MemoryChannel == 9, "the channel");
        await Task.Delay(300);
        await bench.DoAsync(() => bench.Session.SetMemoryChannelAsync(false, 55));
        await Task.Delay(1500);
        await bench.UntilSameAsync("a channel there isn't");
    }

    [Fact]
    public async Task TuningQuicklyKeepsShowingTheNewestAndArrivesThere()
    {
        await using var bench = new Bench();
        await bench.StartAsync();
        long? shown = null;
        await bench.DoAsync(() =>
        {
            bench.Session.Changed += change =>
            {
                if (change == RigChange.MainFrequency)
                {
                    var now = bench.Session.ShownFrequencyHz(sub: false);
                    Assert.True(shown is null || now >= shown, $"went back from {shown} to {now}");
                    shown = now;
                }
            };
            return Task.CompletedTask;
        });
        for (var i = 0; i < 40; i++)
        {
            await bench.DoAsync(() =>
            {
                _ = bench.Session.StepFrequencyAsync(sub: false, 100);
                return Task.CompletedTask;
            });
            await Task.Delay(15);
        }
        await UntilAsync(() => bench.Radio.Since(0).Contains("F Main 14051500"), "the last step");
        await Task.Delay(1200);
        Assert.Equal(14_051_500, await bench.GetAsync(() => bench.Session.ShownFrequencyHz(sub: false)));
        Assert.True(bench.Radio.Since(0).Count(line => line.StartsWith("F Main", StringComparison.Ordinal)) < 15);
    }

    [Fact]
    public async Task ItFindsTheHubAgainAfterADrop()
    {
        await using var bench = new Bench();
        await bench.ConnectAsync();
        for (var i = 0; await bench.GetAsync(() => bench.Connection.Problem) is null; i++)
        {
            Assert.True(i < 300, "no problem shown");
            await Task.Delay(20);
        }
        Assert.Equal(RigLinkProblem.HubNotRunning, await bench.GetAsync(() => bench.Connection.Problem));

        await bench.StartHubAsync();
        await bench.UntilStateAsync(state => state.SubMode is not null, "the hub");
        await bench.StopHubAsync();
        for (var i = 0; !await bench.GetAsync(() => bench.Session.LinkLost); i++)
        {
            Assert.True(i < 300, "the drop wasn't noticed");
            await Task.Delay(20);
        }
        Assert.Equal((RigConnectionState.Connected, (RigLinkProblem?)RigLinkProblem.ConnectionLost),
            await bench.GetAsync(() => (bench.Connection.State, bench.Connection.Problem)));
        // Not kept for later.
        await bench.DoAsync(() => bench.Session.SetMainFrequencyAsync(7_100_000));
        Assert.Contains(bench.Messages, message => message.Length > 0);

        await bench.StartHubAsync();
        for (var i = 0; await bench.GetAsync(() => bench.Session.LinkLost); i++)
        {
            Assert.True(i < 600, "not back");
            await Task.Delay(20);
        }
        await bench.UntilSameAsync("the return");
        Assert.DoesNotContain("F Main 7100000", bench.Radio.Since(0));
        await bench.DoAsync(() => bench.Connection.StopAsync());
        Assert.False(await bench.GetAsync(() => bench.Session.IsConnected));
    }

    [Fact]
    public async Task ACommandJustBeforeDisconnectStillArrives()
    {
        await using var bench = new Bench();
        await bench.StartAsync();
        await bench.DoAsync(async () =>
        {
            await bench.Session.SetMainFrequencyAsync(7_123_000);
            await bench.Connection.StopAsync();
        });
        await UntilAsync(() => bench.Radio.Since(0).Contains("F Main 7123000"), "the frequency");
    }

    [Fact]
    public async Task AnotherProgramOnThePortIsNoHub()
    {
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await other.AcceptTcpClientAsync();
                    _ = await client.GetStream().ReadAsync(new byte[4096]);
                    await client.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException)
            {
            }
        });
        using var context = new SingleThreadContext("client");
        var failed = new TaskCompletionSource<Exception>();
        HubClient hub = null!;
        await context.InvokeAsync(() =>
        {
            hub = new HubClient("127.0.0.1", ((IPEndPoint)other.LocalEndpoint).Port, TimeSpan.FromMilliseconds(100));
            hub.Failed += ex => failed.TrySetResult(ex);
            hub.Start();
            return Task.CompletedTask;
        });
        Assert.IsType<NoHubException>(await failed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        await hub.StopAsync();
    }

    /// The hub's encoder, a real connection and back: which side is which, how loud,
    /// and what a burst does.
    [Fact]
    public async Task TheSoundComesBackAtItsOwnPitchAndSide()
    {
        using var context = new SingleThreadContext("client");
        HubClient hub = null!;
        await context.InvokeAsync(() =>
        {
            hub = new HubClient("127.0.0.1", 1, TimeSpan.FromSeconds(1));
            return Task.CompletedTask;
        });
        List<float> main = [], sub = [];
        var source = new HubAudioSource(hub, (left, right) =>
        {
            Assert.Equal((2048, 2048), (left.Length, right.Length));
            main.AddRange(left);
            sub.AddRange(right);
        });
        source.Start();
        var receive = typeof(HubAudioSource).GetMethod("Receive", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        HubAudioEncoder mainEncoder = new(), subEncoder = new();
        var chunk = new float[2048];
        for (var i = 0; i < 60; i++)
        {
            foreach (var (encoder, hz, level, isSub) in new[] { (mainEncoder, 1000.0, 0.5, false), (subEncoder, 700.0, 0.2, true) })
            {
                for (var n = 0; n < chunk.Length; n++)
                {
                    chunk[n] = (float)(level * Math.Sin(2 * Math.PI * hz * (i * 2048 + n) / 44_100));
                }
                receive.Invoke(source, [isSub, (ReadOnlyMemory<byte>)encoder.Encode(chunk, 44_100)]);
            }
        }
        Assert.InRange(main.Count, 55 * 2048, 60 * 2048);
        Assert.True(source.HasSubChannel);
        Assert.Equal(AudioLinkPhase.Streaming, source.GetStatus().Phase);
        AssertTone(main, 1000, 0.5);
        AssertTone(sub, 700, 0.2);
        await source.StopAsync();

        static void AssertTone(List<float> samples, double hz, double level)
        {
            var middle = samples.Skip(20_000).Take(44_100).ToArray();
            double re = 0, im = 0, power = 0;
            for (var n = 0; n < middle.Length; n++)
            {
                re += middle[n] * Math.Cos(2 * Math.PI * hz * n / 44_100);
                im += middle[n] * Math.Sin(2 * Math.PI * hz * n / 44_100);
                power += middle[n] * middle[n];
            }
            var tone = 2 * Math.Sqrt(re * re + im * im) / middle.Length;
            Assert.InRange(tone, level * 0.98, level * 1.02);
            var rest = Math.Sqrt(Math.Max(0, power / middle.Length - tone * tone / 2));
            Assert.True(rest < level * 0.01, $"{rest} besides the {hz} Hz tone");
        }
    }

    [Fact]
    public void AHeldBackPlayerRidesOutABurst()
    {
        var player = new ChannelPlayer(1, 1, false, 1.5) { SquelchApplies = false };
        player.Configure(44_100, 0.6);
        var chunk = Enumerable.Repeat(0.5f, 2048).ToArray();
        var buffer = new float[441];   // 10 ms
        var arrived = 0.0;
        var silent = 0;
        // Everything half a second late, twice.
        for (var ms = 0; ms < 6000; ms += 10)
        {
            var late = ms is > 2000 and < 2500 or > 4000 and < 4500;
            while (!late && arrived <= ms)
            {
                player.Push(chunk);
                arrived += 2048 / 44.1;
            }
            player.Read(buffer, 0, buffer.Length);
            if (ms > 1000 && buffer.Max() < 0.1f)
            {
                silent++;
            }
        }
        Assert.Equal(0, silent);
    }
}
