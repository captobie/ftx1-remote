using FTX1RemoteWindows.Services.CwKey;
using FTX1RemoteWindows.Services.Hub;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// A key plugged into the hub's own computer (HubLocalKey), with stand-ins for
/// the key, the radio and the keying service.
public class HubLocalKeyTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    private sealed class FakeKey : ICwMidiInput
    {
        private volatile Action<byte, bool, double>? _onNote;
        public volatile string[] Present = ["HaliKey MIDI"];
        public bool IsOpen => _onNote is not null;
        public IReadOnlyList<string> Devices() => Present;

        public string? Open(string name, Action<byte, bool, double> onNote)
        {
            _onNote = onNote;
            return null;
        }

        public void Close() => _onNote = null;
        public void Dispose() => Close();
        public void Press(bool down) => _onNote?.Invoke(CwMidiKeySource.StraightNote, down, CwMonotonicClock.Shared.Now());

        public async Task TapAsync(int ms = 60)
        {
            Press(true);
            await Task.Delay(ms);
            Press(false);
        }
    }

    private sealed class Bench : IAsyncDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-localkey-test-").FullName;
        public FakeRigctld Radio { get; } = new();
        public HubCwKeyTests.KeyingService Service { get; } = new();
        public FakeKey Key { get; } = new();
        public HubRunner Hub { get; private set; } = null!;
        /// "down" and "up" as the service got them.
        public string[] Keyed => [.. Service.Lines.Where(l => l.StartsWith("cw ", StringComparison.Ordinal)).Select(l => l.Split(' ')[^1])];
        public int Count(string type) => Service.Lines.Count(l => l.StartsWith(type, StringComparison.Ordinal));

        public static async Task<Bench> StartAsync(bool transmitEnabled = true)
        {
            var bench = new Bench();
            bench.Hub = new HubRunner(new HubSettings
            {
                RigHost = "127.0.0.1", License = "off", Port = HubRunnerTests.FreePort(), PollIntervalMs = 300, SlowPollEvery = 5, CwKey = "straight",
            }, bench._folder, new HubRunnerOptions
            {
                RigctldPort = bench.Radio.Port, AudioPort = HubRunnerTests.FreePort(), CwKeyPort = bench.Service.Port, LoopbackOnly = true,
                TransmitEnabledAtStart = transmitEnabled, Midi = () => bench.Key, LocalKeyIdle = TimeSpan.FromMilliseconds(600),
            });
            await bench.Hub.StartAsync().WaitAsync(Limit);
            await bench.Hub.Connected.WaitAsync(Limit);
            await bench.SetModeAsync(Models.RigMode.Cw);
            await UntilAsync(() => bench.Key.IsOpen, "the key");
            return bench;
        }

        public async Task SetModeAsync(Models.RigMode mode)
        {
            await Hub.DoAsync((session, _) => session.SetMainModeAsync(mode));
            // The hub knows once a poll has read it, and the gate follows within its 100 ms tick.
            for (var known = false; !known; await Task.Delay(20))
            {
                await Hub.DoAsync((session, _) =>
                {
                    known = session.State.Mode == mode;
                    return Task.CompletedTask;
                });
            }
            await Task.Delay(400);
        }

        public Task LockAsync(bool locked) => Hub.DoAsync((_, hub) => hub.Options.SetTransmitEnabledAsync(!locked));

        public async ValueTask DisposeAsync()
        {
            await Hub.DisposeAsync();
            Radio.Dispose();
            Service.Dispose();
            Directory.Delete(_folder, recursive: true);
        }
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

    [Fact]
    public async Task TakesTheServiceForAPressAndGivesItBack()
    {
        await using var bench = await Bench.StartAsync();
        Assert.Equal(0, bench.Count("cw_hello"));   // plugged in, but not in anyone's way
        await bench.Key.TapAsync();
        await UntilAsync(() => bench.Keyed.Length == 2, "the first press");
        Assert.Equal(["down", "up"], bench.Keyed);   // nothing lost while connecting
        Assert.Equal(40, (int)bench.Service.Hello["playoutDelayMs"]!);
        await UntilAsync(() => bench.Service.Open == 0, "giving it back");
        Assert.Equal(1, bench.Count("cw_bye"));

        await bench.Key.TapAsync();
        await UntilAsync(() => bench.Keyed.Length == 4, "the next press");
        Assert.Equal(2, bench.Count("cw_hello"));
        // Held longer than the idle time: still in use.
        bench.Key.Press(true);
        await Task.Delay(1200);
        Assert.Equal(1, bench.Service.Open);
        bench.Key.Press(false);
        await UntilAsync(() => bench.Service.Open == 0, "giving it back again");
    }

    [Fact]
    public async Task KeysNothingWhileLockedOrOutsideCw()
    {
        await using var bench = await Bench.StartAsync(transmitEnabled: false);
        await bench.Key.TapAsync();
        bench.Key.Press(true);
        await Task.Delay(100);   // past the contact filter
        await bench.LockAsync(false);
        await Task.Delay(500);
        Assert.Empty(bench.Service.Lines);   // held through the unlocking: a new press is needed
        bench.Key.Press(false);
        bench.Key.Press(true);
        await UntilAsync(() => bench.Keyed.Length == 1, "a press after unlocking");
        await bench.LockAsync(true);
        await UntilAsync(() => bench.Service.Open == 0, "the lock ending it");
        Assert.Equal(1, bench.Count("cw_bye"));

        await bench.LockAsync(false);
        await bench.SetModeAsync(Models.RigMode.Usb);
        bench.Key.Press(false);
        await bench.Key.TapAsync();
        await Task.Delay(300);
        Assert.Equal(1, bench.Count("cw_hello"));
    }

    [Fact]
    public async Task UnpluggingAndStoppingEndIt()
    {
        await using var bench = await Bench.StartAsync();
        bench.Key.Press(true);
        await UntilAsync(() => bench.Keyed.Length == 1, "a press");
        bench.Key.Present = [];
        await UntilAsync(() => bench.Service.Open == 0, "unplugging");
        bench.Key.Present = ["HaliKey MIDI"];
        await UntilAsync(() => bench.Key.IsOpen, "plugging it in");
        bench.Key.Press(true);
        await UntilAsync(() => bench.Count("cw_hello") == 2, "a press");
        await bench.Hub.StopAsync("test");
        await UntilAsync(() => bench.Service.Open == 0, "the hub's stop");
        Assert.Equal(2, bench.Count("cw_bye"));
    }

    [Fact]
    public async Task LeavesAnotherKeyAlone()
    {
        await using var bench = await Bench.StartAsync();
        bench.Service.Refuses = true;
        await bench.Key.TapAsync();
        await UntilAsync(() => bench.Service.Open == 0, "the refusal");
        bench.Service.Refuses = false;
        await Task.Delay(2300);
        var before = bench.Keyed.Length;
        Assert.Equal(1, bench.Count("cw_hello"));   // it doesn't try by itself
        await bench.Key.TapAsync();
        await UntilAsync(() => bench.Keyed.Length == before + 2, "a press once it is free");
    }
}
