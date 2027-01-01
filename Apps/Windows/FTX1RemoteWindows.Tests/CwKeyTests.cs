using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using FTX1RemoteWindows.Services.CwKey;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The CW Key port: the Swift tests' cases (CWKeyLineParserTests,
/// CWKeyingSafetyTests, CWJitterBufferTests, CWFeedbackDetectorTests,
/// CWSoftKeyerTests, CWKeyingDriverTests, CWRemoteKeyingDriverTests).
public class CwKeyLineTests
{
    [Fact]
    public void ParsesTheDocumentedLinesOnly()
    {
        Assert.Equal(CwKeyLine.Banner("FTX1CW", 1), CwKeyLine.Parse("I,FTX1CW,1"));
        Assert.Equal(CwKeyLine.KeyDown(10), CwKeyLine.Parse("D,10"));
        Assert.Equal(CwKeyLine.KeyUp(uint.MaxValue), CwKeyLine.Parse("U,4294967295"));
        Assert.Equal(new CwKeyDeviceStatus(18, true, false, true, 5), CwKeyLine.Parse("S,18,B,0,1,5")!.Status);
        foreach (var bad in new[] { "", "Z,1", "D", "D,-1", "D, 1", "D,4294967296", "I,,1", "S,0,B,0,1,5", "S,18,C,0,1,5", "S,18,B,2,1,5" })
        {
            Assert.Null(CwKeyLine.Parse(bad));
        }
    }

    [Fact]
    public void AssemblerKeepsPartialLinesAndDropsOverlongOnes()
    {
        var assembler = new CwKeyLineAssembler();
        Assert.Empty(assembler.Feed("D,1"u8));
        Assert.Equal([CwKeyLine.KeyDown(10)], assembler.Feed("0\r\n"u8));
        Assert.Empty(assembler.Feed(Encoding.ASCII.GetBytes(new string('x', 100))));
        Assert.Equal([CwKeyLine.KeyUp(7)], assembler.Feed("\nU,7\n"u8));
        Assert.Equal(1, assembler.RejectedLineCount);
    }
}

public class CwKeyingSafetyTests
{
    private static CwKeyingSafety Ready()
    {
        var safety = new CwKeyingSafety();
        safety.SetArmed(true, 0);
        safety.SetKeyerReady(true, 0);
        safety.SetLinkUp(true, 0);
        safety.Heard(0, 0);
        return safety;
    }

    private static void AssertCutsOff(CwCutoff expected, Action<CwKeyingSafety> cut, Action<CwKeyingSafety> restore)
    {
        var safety = Ready();
        safety.Request(true, 0.1);
        Assert.True(safety.Keyed);
        cut(safety);
        Assert.False(safety.Keyed);
        Assert.Equal(expected, safety.Latch);
        // The condition comes back while the key is still held: stays up.
        restore(safety);
        Assert.False(safety.Keyed);
        safety.Request(false, 0.35);
        safety.Request(true, 0.36);
        Assert.True(safety.Keyed);
    }

    [Fact]
    public void EveryCutoffForcesKeyUpAndLatches()
    {
        AssertCutsOff(CwCutoff.Disarmed, s => s.SetArmed(false, 0.2), s => { s.SetArmed(true, 0.3); s.Heard(0.3, 0.3); });
        AssertCutsOff(CwCutoff.LinkDown, s => s.SetLinkUp(false, 0.2), s => { s.SetLinkUp(true, 0.3); s.Heard(0.3, 0.3); });
        AssertCutsOff(CwCutoff.KeyerUnavailable, s => s.SetKeyerReady(false, 0.2), s => { s.SetKeyerReady(true, 0.3); s.Heard(0.3, 0.3); });
        AssertCutsOff(CwCutoff.Blocked("no"), s => s.SetBlockReason("no", 0.2), s => { s.SetBlockReason(null, 0.3); s.Heard(0.3, 0.3); });
    }

    [Fact]
    public void StartsDisarmedAndArmingMidHoldDoesNotKey()
    {
        var safety = new CwKeyingSafety();
        safety.SetKeyerReady(true, 0);
        safety.SetLinkUp(true, 0);
        safety.Heard(0, 0);
        safety.Request(true, 0);
        safety.SetArmed(true, 0.1);
        Assert.False(safety.Keyed);
        Assert.Equal(CwCutoff.Disarmed, safety.Latch);
    }

    [Fact]
    public void MissedHeartbeatsAndMaxKeyDownCutOff()
    {
        var safety = Ready();
        safety.Request(true, 0.1);
        Assert.Equal(0.5, safety.NextDeadline!.Value, 9);
        safety.Tick(0.49);
        Assert.True(safety.Keyed);
        safety.Tick(0.5);
        Assert.False(safety.Keyed);
        Assert.Equal(CwCutoff.HeartbeatTimeout, safety.Latch);
        Assert.Null(safety.NextDeadline);

        safety = Ready();
        safety.Request(true, 0);
        for (var tick = 1; tick <= 23; tick++)
        {
            safety.Heard(tick * 0.25, tick * 0.25);
        }
        Assert.False(safety.Keyed);
        Assert.Equal(CwCutoff.MaxKeyDown, safety.Latch);
    }

    private static CwStraightKeyEngine ConnectedEngine()
    {
        var engine = new CwStraightKeyEngine(playoutDelay: 0.150);
        engine.SetArmed(true, 0);
        engine.SetKeyerReady(true, 0);
        engine.Ingest(CwKeySourceEvent.Changed(CwKeyLinkState.Connected("FTX1CW", 1)), 1000);
        engine.Ingest(CwKeySourceEvent.Received(CwKeyLine.Banner("FTX1CW", 1), 1000), 1000);
        engine.Ingest(CwKeySourceEvent.Received(CwKeyLine.Heartbeat(0), 1000.002), 1000.002);
        return engine;
    }

    private static void Line(CwStraightKeyEngine engine, CwKeyLine line, double at) =>
        engine.Ingest(CwKeySourceEvent.Received(line, at), at);

    [Fact]
    public void EnginePlaysADitAtItsSpacingAndReleasesOnLinkLoss()
    {
        var engine = ConnectedEngine();
        Line(engine, CwKeyLine.KeyDown(100), 1000.110);
        Line(engine, CwKeyLine.KeyUp(160), 1000.163);
        Assert.False(engine.Keyed);
        Assert.Equal(1000.002 + 0.100 + 0.150, engine.NextDeadline!.Value, 9);
        engine.Tick(engine.NextDeadline!.Value);
        Assert.True(engine.Keyed);
        Assert.Equal(1000.002 + 0.160 + 0.150, engine.NextDeadline!.Value, 9);
        engine.Tick(engine.NextDeadline!.Value);
        Assert.False(engine.Keyed);

        engine = ConnectedEngine();
        Line(engine, CwKeyLine.KeyDown(100), 1000.101);
        engine.Tick(1000.260);
        Assert.True(engine.Keyed);
        engine.Ingest(CwKeySourceEvent.Changed(CwKeyLinkState.Failed("unplugged")), 1000.3);
        Assert.False(engine.Keyed);
        Assert.Null(engine.NextDeadline);
    }

    [Fact]
    public void EngineDeviceRestartReleases()
    {
        var engine = ConnectedEngine();
        Line(engine, CwKeyLine.KeyDown(100), 1000.101);
        engine.Tick(1000.260);
        Line(engine, CwKeyLine.KeyUp(900), 1000.901);
        Line(engine, CwKeyLine.Banner("FTX1CW", 1), 1000.950);
        Assert.False(engine.Keyed);
        Assert.Equal(1, engine.RestartCount);
        Assert.True(engine.Buffer.IsEmpty);
    }
}

public class CwTimingTests
{
    [Fact]
    public void ClockSyncTakesTheSmallestRecentSample()
    {
        var sync = new CwClockSync(2.0);
        Assert.Null(sync.Offset);
        sync.Add(0, 100.000);
        sync.Add(1000, 101.010);
        Assert.Equal(100.000, sync.Offset!.Value, 9);
        sync.Add(2500, 102.512);
        Assert.Equal(100.010, sync.Offset!.Value, 9);
    }

    [Fact]
    public void UnwrapsTheDeviceClockAndSpotsARestart()
    {
        var clock = new CwDeviceClockUnwrapper();
        var first = clock.Unwrap(uint.MaxValue - 29).Ms;
        var (after, restarted) = clock.Unwrap(30);
        Assert.False(restarted);
        Assert.Equal(60, after - first);
        clock.Unwrap(100_000);
        Assert.True(clock.Unwrap(5).Restarted);
    }

    [Fact]
    public void BufferRestoresTheKeyedSpacingUnderJitter()
    {
        var buffer = new CwJitterBuffer(0.150);
        (bool Down, long Ms)[] keyed = [(true, 10_000), (false, 10_060), (true, 10_120), (false, 10_300)];
        double[] delays = [0.031, 0.002, 0.040, 0.011];
        var output = new List<CwJitterBuffer.Transition>();
        for (var i = 0; i < keyed.Length; i++)
        {
            var arrival = keyed[i].Ms / 1000.0 + 50 + delays[i];
            output.AddRange(buffer.PopDue(arrival));
            buffer.Enqueue(keyed[i].Down, keyed[i].Ms, 50, arrival);
        }
        output.AddRange(buffer.PopDue(1000));
        Assert.Equal(4, output.Count);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(keyed[i].Ms / 1000.0 + 50.150, output[i].PlayAt, 9);
        }
    }

    [Fact]
    public void BufferKeepsSpacingWhenLateCapsTheHoldAndCatchesUpOnSpaces()
    {
        var buffer = new CwJitterBuffer(0.150);
        buffer.Enqueue(true, 1000, 0, 1.300);
        buffer.Enqueue(false, 1060, 0, 1.300);
        Assert.Single(buffer.PopDue(1.300));
        Assert.Equal(1.360, buffer.NextDeadline!.Value, 9);
        buffer.PopDue(2);
        buffer.Enqueue(true, 2000, 0, 2.005);
        Assert.Equal(2.150, buffer.NextDeadline!.Value, 9);

        buffer = new CwJitterBuffer(0.150, maxExtraHold: 0.25);
        buffer.Enqueue(true, 1000, 0, 3.0);
        buffer.PopDue(3.0);
        buffer.Enqueue(false, 2000, 0, 3.0);
        Assert.Equal(3.4, buffer.NextDeadline!.Value, 9);
    }
}

public class CwFeedbackTests
{
    private static bool Run(CwFeedbackDetector detector, double period, double mark, int count = 7)
    {
        for (var i = 0; i < count; i++)
        {
            detector.OperatorChanged(true, 10 + i * period);
            detector.OperatorChanged(false, 10 + i * period + mark);
        }
        return detector.Tripped;
    }

    [Fact]
    public void TripsOnTheLoopSignatureOnly()
    {
        Assert.True(Run(new CwFeedbackDetector(0.3), 0.310, 0.190));
        // Too few, outside the band, and a hand's jitter.
        Assert.False(Run(new CwFeedbackDetector(0.3), 0.310, 0.190, count: 4));
        Assert.False(Run(new CwFeedbackDetector(0.3), 0.700, 0.190));
        var detector = new CwFeedbackDetector(0.15);
        double[] starts = [0, 0.240, 0.465, 0.730, 0.950, 1.210];
        foreach (var start in starts)
        {
            detector.OperatorChanged(true, start);
            detector.OperatorChanged(false, start + 0.1);
        }
        Assert.False(detector.Tripped);
    }

    [Fact]
    public void KeyerElementsAreExempt()
    {
        // A dah run at 20 WPM repeats every 240 ms, inside the Local band.
        Assert.False(Run(new CwFeedbackDetector(0.15) { KeyerWpm = 20 }, 0.240, 0.180));
        Assert.True(Run(new CwFeedbackDetector(0.15), 0.240, 0.180));
    }
}

public class CwSoftKeyerTests
{
    private static CwSoftKeyer Keyer(bool modeB = true) => new() { Wpm = 20, IambicModeB = modeB };

    private static List<int> Marks(List<CwSoftKeyer.Transition> transitions)
    {
        var result = new List<int>();
        double? down = null;
        foreach (var t in transitions)
        {
            if (t.Down) down = t.Time;
            else if (down is { } start) { result.Add((int)Math.Round((t.Time - start) * 1000)); down = null; }
        }
        return result;
    }

    [Fact]
    public void TapSendsOneFullDitAndReverseMakesItADah()
    {
        foreach (var (reversed, expected) in new[] { (false, 60), (true, 180) })
        {
            var keyer = Keyer();
            keyer.PaddleReversed = reversed;
            var output = keyer.Contact(CwKeyContact.Tip, true, 1);
            output.AddRange(keyer.Contact(CwKeyContact.Tip, false, 1.02));
            output.AddRange(keyer.Advance(3));
            Assert.Equal([expected], Marks(output));
            Assert.Null(keyer.NextDeadline);
        }
    }

    [Fact]
    public void HeldDahStaysOnTheBeatHoweverLateTheTimer()
    {
        var keyer = Keyer();
        var output = keyer.Contact(CwKeyContact.Ring, true, 1);
        output.AddRange(keyer.Advance(1.70));
        Assert.Equal([1000, 1240, 1480], output.Where(t => t.Down).Select(t => (int)Math.Round(t.Time * 1000)));
    }

    [Theory]
    [InlineData(true, new[] { 60, 180, 60 })]
    [InlineData(false, new[] { 60, 180 })]
    public void SqueezeAlternatesAndModeBAddsOneElement(bool modeB, int[] expected)
    {
        var keyer = Keyer(modeB);
        var output = keyer.Contact(CwKeyContact.Tip, true, 1);
        output.AddRange(keyer.Contact(CwKeyContact.Ring, true, 1.015));
        output.AddRange(keyer.Contact(CwKeyContact.Tip, false, 1.20));
        output.AddRange(keyer.Contact(CwKeyContact.Ring, false, 1.215));
        output.AddRange(keyer.Advance(3));
        Assert.Equal(expected, Marks(output));
    }

    [Fact]
    public void StraightKeyFiltersChatterAndResetReleases()
    {
        var keyer = Keyer();
        keyer.SetKeyType(CwKeyType.Straight, 0);
        Assert.Empty(keyer.Contact(CwKeyContact.Ring, true, 0.5));
        var output = keyer.Contact(CwKeyContact.Tip, true, 1);
        double[] bounces = [1.003, 1.007, 1.010, 1.014];
        for (var i = 0; i < bounces.Length; i++)
        {
            output.AddRange(keyer.Contact(CwKeyContact.Tip, i % 2 == 1, bounces[i]));
        }
        output.AddRange(keyer.Advance(1.2));
        Assert.Equal([true], output.Select(t => t.Down));
        output.AddRange(keyer.Contact(CwKeyContact.Tip, false, 1.3));
        Assert.Equal([300], Marks(output));
        keyer.Contact(CwKeyContact.Tip, true, 2);
        Assert.Equal([false], keyer.Reset(2.05).Select(t => t.Down));
    }
}

internal sealed class FakeKeySource : ICwKeySource
{
    public event Action<CwKeySourceEvent>? Event;
    public void Start() { }
    public void Stop() { }
    public void Send(CwKeySourceEvent sourceEvent) => Event?.Invoke(sourceEvent);
}

internal static class CwKeyWaits
{
    public static bool Until(Func<bool> condition, double seconds = 3)
    {
        var end = Environment.TickCount64 + (long)(seconds * 1000);
        while (!condition())
        {
            if (Environment.TickCount64 > end) return false;
            Thread.Sleep(5);
        }
        return true;
    }
}

/// The driver in real time with a fake source and keyer.
public class CwKeyingDriverTests
{
    private sealed class FakeKeyer : ICwKeyer
    {
        private readonly object _lock = new();
        private readonly List<(bool Keyed, double At)> _calls = [];
        public int FailSets;
        public volatile bool IsKeyed, Opened, Closed;
        public volatile int Reopens;

        public List<(bool Keyed, double At)> Calls
        {
            get { lock (_lock) return [.. _calls]; }
        }

        public void Open() { Opened = true; Closed = false; IsKeyed = false; }

        public void SetKeyed(bool keyed)
        {
            lock (_lock)
            {
                if (FailSets > 0) { FailSets--; throw new IOException("EPROTO"); }
                IsKeyed = keyed;
                _calls.Add((keyed, CwMonotonicClock.Shared.Now()));
            }
        }

        public void Release() => SetKeyed(false);
        public void Reopen() => Reopens++;
        public void Close() { Closed = true; }
    }

    private sealed class Rig : IDisposable
    {
        public readonly FakeKeySource Source = new();
        public readonly FakeKeyer Keyer = new();
        public readonly CwKeyingDriver Driver;
        public volatile CwKeySnapshot Last = new();
        private readonly double _start = CwMonotonicClock.Shared.Now();
        private readonly CancellationTokenSource _heartbeats = new();
        private readonly Thread _thread;

        public Rig(double playoutDelay = 0.1)
        {
            Driver = new CwKeyingDriver(Source, () => Keyer, s => Last = s, new CwStraightKeyEngine(playoutDelay));
            Driver.Start();
            Driver.SetArmed(true);
            Assert.True(CwKeyWaits.Until(() => Keyer.Opened));
            Send(CwKeyLine.Banner("FTX1CW", 1), connect: true);
            _thread = new Thread(() =>
            {
                while (!_heartbeats.IsCancellationRequested)
                {
                    Send(CwKeyLine.Heartbeat(DeviceMs));
                    _heartbeats.Token.WaitHandle.WaitOne(100);
                }
            }) { IsBackground = true };
            _thread.Start();
            Thread.Sleep(50);
        }

        /// How long after its device time each line was handed over, ms: more
        /// than 1 means this test's own threads were held up.
        public readonly ConcurrentQueue<double> Lateness = new();

        public uint DeviceMs => (uint)((CwMonotonicClock.Shared.Now() - _start) * 1000);

        public void Send(CwKeyLine line, bool connect = false)
        {
            if (connect) Source.Send(CwKeySourceEvent.Changed(CwKeyLinkState.Connected("FTX1CW", 1)));
            var arrival = CwMonotonicClock.Shared.Now();
            if (line.DeviceMs is { } device)
            {
                Lateness.Enqueue((arrival - _start) * 1000 - device);
            }
            Source.Send(CwKeySourceEvent.Received(line, arrival));
        }

        public uint Key(bool down)
        {
            var ms = DeviceMs;
            Send(down ? CwKeyLine.KeyDown(ms) : CwKeyLine.KeyUp(ms));
            return ms;
        }

        public void StopHeartbeats()
        {
            _heartbeats.Cancel();
            _thread.Join();
        }

        public void Dispose()
        {
            StopHeartbeats();
            Driver.Shutdown();
        }
    }

    [Fact]
    public void KeysWithTheKeyedTimingAfterThePlayoutDelay()
    {
        using var rig = new Rig(0.1);
        var pressed = CwMonotonicClock.Shared.Now();
        var down = rig.Key(true);
        Thread.Sleep(60);
        var up = rig.Key(false);
        Assert.True(CwKeyWaits.Until(() => rig.Keyer.Calls.Count >= 2));
        var calls = rig.Keyer.Calls;
        Assert.Equal([true, false], calls.Select(c => c.Keyed));
        var delay = calls[0].At - pressed;
        var stretch = calls[1].At - calls[0].At - (up - down) / 1000.0;
        // Failed twice on Windows (2026-12-28), cause not found: say who was late.
        Assert.True(delay is >= 0.08 and <= 0.13 && stretch is >= -0.008 and <= 0.008,
            $"keyed after {delay * 1000:F1} ms (80-130), element off by {stretch * 1000:F1} ms (8); "
            + $"lines handed over late by {string.Join(", ", rig.Lateness.Select(l => l.ToString("F1")))} ms");
    }

    [Fact]
    public void LinkLossBlockAndMaxKeyDownRelease()
    {
        using var rig = new Rig();
        rig.Key(true);
        Assert.True(CwKeyWaits.Until(() => rig.Keyer.IsKeyed));
        rig.Driver.SetBlockReason("Transmit disabled");
        Assert.True(CwKeyWaits.Until(() => !rig.Keyer.IsKeyed));
        rig.Key(false);
        rig.Driver.SetBlockReason(null);
        rig.Driver.SetMaxKeyDown(0.3);
        rig.Key(true);
        Assert.True(CwKeyWaits.Until(() => rig.Keyer.IsKeyed));
        Assert.True(CwKeyWaits.Until(() => !rig.Keyer.IsKeyed));
        Assert.True(CwKeyWaits.Until(() => rig.Last.Latch == CwCutoff.MaxKeyDown));
        rig.Key(false);
        rig.Driver.SetMaxKeyDown(5);
        rig.Key(true);
        Assert.True(CwKeyWaits.Until(() => rig.Keyer.IsKeyed));
        rig.Source.Send(CwKeySourceEvent.Changed(CwKeyLinkState.Failed("unplugged")));
        Assert.True(CwKeyWaits.Until(() => !rig.Keyer.IsKeyed));
    }

    [Fact]
    public void MissedHeartbeatsRelease()
    {
        using var rig = new Rig();
        rig.Key(true);
        Assert.True(CwKeyWaits.Until(() => rig.Keyer.IsKeyed));
        rig.StopHeartbeats();
        Assert.True(CwKeyWaits.Until(() => !rig.Keyer.IsKeyed));
        Assert.True(CwKeyWaits.Until(() => rig.Last.Latch == CwCutoff.HeartbeatTimeout));
    }

    [Fact]
    public void AFailedKeyUpIsRetriedUntilReleasedAndOutlivesDisarm()
    {
        using var rig = new Rig();
        rig.Key(true);
        Assert.True(CwKeyWaits.Until(() => rig.Keyer.IsKeyed));
        rig.Keyer.FailSets = 25;   // ~0.5 s of failures
        rig.Key(false);
        Assert.True(CwKeyWaits.Until(() => rig.Last.KeyerError?.Contains("releasing") == true));
        rig.Driver.SetArmed(false);
        rig.Driver.SetArmed(true);
        Assert.True(CwKeyWaits.Until(() => rig.Last.KeyerError?.Contains("Still releasing") == true));
        Assert.True(CwKeyWaits.Until(() => !rig.Keyer.IsKeyed && rig.Keyer.Closed));
        Assert.True(rig.Keyer.Reopens >= 1);
        rig.Driver.SetArmed(true);
        Assert.True(CwKeyWaits.Until(() => rig.Last.Armed));
    }

    [Fact]
    public void RfFeedbackDisarmsAndShutdownReleases()
    {
        using (var rig = new Rig(0.1))
        {
            var start = rig.DeviceMs;
            for (var i = 0u; i < 7; i++)
            {
                rig.Send(CwKeyLine.KeyDown(start + i * 112));
                rig.Send(CwKeyLine.KeyUp(start + i * 112 + 50));
            }
            Assert.True(CwKeyWaits.Until(() => rig.Last.KeyerError == CwKeyingDriver.FeedbackMessage));
            Assert.False(rig.Last.Armed);
            Assert.True(rig.Keyer.Closed);
            Assert.False(rig.Keyer.IsKeyed);
        }
        var held = new Rig();
        held.Key(true);
        Assert.True(CwKeyWaits.Until(() => held.Keyer.IsKeyed));
        held.Dispose();
        Assert.False(held.Keyer.IsKeyed);
        Assert.True(held.Keyer.Closed);
    }
}

/// The Remote driver against a stand-in for ftx1-cwkey.py on loopback.
public partial class CwRemoteKeyingDriverTests
{
    private sealed class FakePi : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly ConcurrentQueue<JsonElement> _messages = new();
        private NetworkStream? _stream;
        private int _connections, _closed;

        public int Port { get; }
        public int Connections => _connections;
        public int Closed => _closed;
        public List<JsonElement> Messages => [.. _messages];
        public List<string> Types => Messages.Select(m => m.GetProperty("type").GetString()!).ToList();

        public FakePi()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = AcceptAsync();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    var client = await _listener.AcceptTcpClientAsync();
                    Interlocked.Increment(ref _connections);
                    _stream = client.GetStream();
                    _ = ReadAsync(client);
                }
            }
            catch (Exception)
            {
            }
        }

        private async Task ReadAsync(TcpClient client)
        {
            try
            {
                using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
                while (await reader.ReadLineAsync() is { } line)
                {
                    _messages.Enqueue(JsonDocument.Parse(line).RootElement.Clone());
                }
            }
            catch (IOException)
            {
            }
            client.Dispose();
            Interlocked.Increment(ref _closed);
        }

        public void SendStatus(bool keyed, string? latched = null) => _stream!.Write(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new { type = "cw_status", armed = true, keyed, holder = true, latched }) + "\n"));

        public void Dispose() => _listener.Stop();
    }

    private sealed class Run : IDisposable
    {
        public readonly FakePi Pi = new();
        public readonly FakeKeySource Source = new();
        public readonly CwRemoteKeyingDriver Driver;
        public volatile CwKeySnapshot Last = new();

        public Run()
        {
            Driver = new CwRemoteKeyingDriver(Source, "127.0.0.1", "test",
                new CwRemoteSettings(CwKeyingLine.Dtr, false, 0.3, 1.0, 5), s => Last = s, Pi.Port);
            Driver.Start();
            Thread.Sleep(50);   // subscribes to the source on its own thread
            Source.Send(CwKeySourceEvent.Changed(CwKeyLinkState.Connected("FTX1CW", 1)));
        }

        public void Line(CwKeyLine line) => Source.Send(CwKeySourceEvent.Received(line, 0));

        public void Arm()
        {
            Driver.SetArmed(true);
            Assert.True(CwKeyWaits.Until(() => Pi.Types.LastOrDefault() == "cw_hello"));
        }

        public void Dispose()
        {
            Driver.Shutdown();
            Pi.Dispose();
        }
    }

    [Fact]
    public void ArmSendsHelloThenForwardsDeviceTimes()
    {
        using var run = new Run();
        Thread.Sleep(100);
        Assert.Equal(0, run.Pi.Connections);
        run.Arm();
        var hello = run.Pi.Messages[0];
        Assert.Equal("DTR", hello.GetProperty("line").GetString());
        Assert.Equal(300, hello.GetProperty("playoutDelayMs").GetInt32());
        Assert.Equal(1000, hello.GetProperty("heartbeatTimeoutMs").GetInt32());
        Assert.Equal(5000, hello.GetProperty("maxKeyDownMs").GetInt32());
        Assert.Equal(1, hello.GetProperty("version").GetInt32());
        run.Line(CwKeyLine.Heartbeat(uint.MaxValue - 5));
        run.Line(CwKeyLine.KeyDown(4));
        run.Line(CwKeyLine.KeyUp(64));
        Assert.True(CwKeyWaits.Until(() => run.Pi.Messages.Count == 4));
        var rest = run.Pi.Messages.Skip(1).ToList();
        Assert.Equal(["cw_hb", "cw", "cw"], run.Pi.Types.Skip(1));
        Assert.Equal([1u, 2u, 3u], rest.Select(m => m.GetProperty("seq").GetUInt32()));
        Assert.Equal([uint.MaxValue - 5, 4u, 64u], rest.Select(m => m.GetProperty("t").GetUInt32()));
        Assert.Equal("down", rest[1].GetProperty("state").GetString());
    }

    [Fact]
    public void ShowsThePiLineAndABlockSendsBye()
    {
        using var run = new Run();
        run.Arm();
        run.Pi.SendStatus(keyed: true);
        Assert.True(CwKeyWaits.Until(() => run.Last.Keyed));
        run.Pi.SendStatus(keyed: false, latched: "Key held too long");
        Assert.True(CwKeyWaits.Until(() => run.Last.Latch == CwCutoff.Remote("Key held too long")));
        run.Driver.SetBlockReason("Transmit disabled");
        Assert.True(CwKeyWaits.Until(() => run.Pi.Types.Last() == "cw_bye" && run.Pi.Closed == 1));
        Assert.True(CwKeyWaits.Until(() => run.Last.Cutoff == CwCutoff.Blocked("Transmit disabled")));
        run.Driver.SetBlockReason(null);
        Assert.True(CwKeyWaits.Until(() => run.Pi.Connections == 2 && run.Pi.Types.Last() == "cw_hello"));
    }

    [Fact]
    public void RestartStartsANewSessionAndFeedbackDisarms()
    {
        using var run = new Run();
        run.Arm();
        run.Line(CwKeyLine.Banner("FTX1CW", 1));
        Assert.True(CwKeyWaits.Until(() => run.Pi.Types.Count == 2));
        Assert.Equal(0u, run.Pi.Messages[1].GetProperty("seq").GetUInt32());
        for (var i = 0u; i < 7; i++)
        {
            run.Line(CwKeyLine.KeyDown(10_000 + i * 310));
            run.Line(CwKeyLine.KeyUp(10_190 + i * 310));
        }
        Assert.True(CwKeyWaits.Until(() => run.Pi.Types.Last() == "cw_bye" && run.Pi.Closed == 1));
        Assert.True(CwKeyWaits.Until(() => !run.Last.Armed && run.Last.KeyerError == CwKeyingDriver.FeedbackMessage));
    }

    [Fact]
    public void ShutdownSendsBye()
    {
        using var run = new Run();
        run.Arm();
        run.Driver.Shutdown();
        Assert.True(CwKeyWaits.Until(() => run.Pi.Closed == 1));
        Assert.Equal("cw_bye", run.Pi.Types.Last());
    }
}
