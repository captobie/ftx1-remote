using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Xunit;

namespace FTX1RemoteWindows.Tests.RigRecording;

/// Records what the Windows app sends to the radio (docs/linux-port.md,
/// "RigSession"): runs the real app, a Debug build, against a FakeRigctld
/// with its own data folder, drives it through its hub and writes
/// Tests/RigRecordings/<scenario>.txt. Windows only, about a minute
/// (ten copies of the app at a time), and only when asked for:
///   $env:FTX1_RECORD_APP = "...\FTX1RemoteWindows.exe"
///   dotnet test --filter RigRecorder
/// With FTX1_RECORD_CHECK=1 it compares with the saved recordings instead of
/// writing them. Never talks to a real radio: each copy is given a
/// loopback address of its own. FTX1_RECORD_ONLY=<text> picks scenarios.
/// FTX1_RECORD_APP=headless instead checks that the Pi's hub (HubRunner, in
/// this process, any system) sends the same, and a path ending in "ftx1-hub"
/// that its real program does (Linux). Neither writes a recording.
public class RigRecorder
{
    private const int RigctldPort = 4532;
    private const int AtOnce = 10;
    /// Longer than the app's own delayed reads (300-400 ms after a command,
    /// or a swap a poll noticed), which belong to the poll before them.
    private static readonly TimeSpan PollQuiet = TimeSpan.FromMilliseconds(550);
    /// The first poll stalls while ten copies of the app are starting up. (With
    /// no window it doesn't, and waiting longer would run into the second: 950 ms
    /// did now and then for the app too, polling every second.)
    private static readonly TimeSpan FirstPollQuiet = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan CommandQuiet = TimeSpan.FromMilliseconds(700);
    /// And than the 1 s between a keyer stop and its check.
    private static readonly TimeSpan KeyerQuiet = TimeSpan.FromMilliseconds(1300);

    internal static string Folder => Path.Combine(HubWireTests.FixturesDir, "..", "RigRecordings");

    [Fact]
    public async Task Record()
    {
        if (Environment.GetEnvironmentVariable("FTX1_RECORD_APP") is not { Length: > 0 } app)
        {
            return;
        }
        var headless = IsHub(app);
        Assert.True(headless || Process.GetProcessesByName("FTX1RemoteWindows").Length == 0, "Close FTX1 Remote first.");
        var only = Environment.GetEnvironmentVariable("FTX1_RECORD_ONLY") ?? "";
        var check = headless || Environment.GetEnvironmentVariable("FTX1_RECORD_CHECK") == "1";
        using var slots = new SemaphoreSlim(AtOnce);
        var runs = RigScenarios.All.Where(s => s.Name.Contains(only, StringComparison.Ordinal))
            // Longest first, so none is left running alone at the end.
            .OrderByDescending(s => s.Steps.Length * s.PollIntervalMs).Select(async (scenario, index) =>
        {
            await slots.WaitAsync();
            try
            {
                var text = await RecordAsync(app, scenario, index);
                var file = Path.Combine(Folder, scenario.Name + ".txt");
                if (!check)
                {
                    Directory.CreateDirectory(Folder);
                    File.WriteAllText(file, text);
                    return null;
                }
                var saved = File.ReadAllText(file).Replace("\r\n", "\n");
                return saved == text ? null : $"{scenario.Name}: {FirstDifference(saved, text)}";
            }
            catch (Exception ex)
            {
                return $"{scenario.Name}: {ex.Message}";
            }
            finally
            {
                slots.Release();
            }
        }).ToList();
        var failures = (await Task.WhenAll(runs)).OfType<string>().ToList();
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    private static bool IsHub(string app) => app == "headless" || IsHubProgram(app);
    private static bool IsHubProgram(string app) => app.EndsWith("ftx1-hub", StringComparison.Ordinal);

    private static string FirstDifference(string saved, string now)
    {
        var (a, b) = (saved.Split('\n'), now.Split('\n'));
        var line = Enumerable.Range(0, Math.Max(a.Length, b.Length))
            .First(i => a.ElementAtOrDefault(i) != b.ElementAtOrDefault(i));
        return $"line {line + 1} was '{a.ElementAtOrDefault(line)}', now '{b.ElementAtOrDefault(line)}'";
    }

    private static async Task<string> RecordAsync(string app, RigScenario scenario, int index)
    {
        var address = new IPAddress(new byte[] { 127, 0, 1, (byte)(index + 1) });
        var hubPort = 18765 + index;
        var data = Path.Combine(Path.GetTempPath(), "ftx1-recording-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        using var rigctld = new FakeRigctld(address, RigctldPort);
        foreach (var action in scenario.AtStart)
        {
            rigctld.Rig.FrontPanel(action);
        }
        IRecordedApp process = app == "headless"
            ? new HeadlessHub(scenario.PollIntervalMs, scenario.SlowPollEvery, address, RigctldPort, hubPort, data)
            : IsHubProgram(app) ? new HubProgramProcess(app, scenario, address, hubPort, data)
            : new WindowsAppProcess(app, scenario, address, hubPort, data);
        using var stop = new CancellationTokenSource();
        try
        {
            var output = new RecordingText(scenario.Name);
            if (scenario.AtStart.Length > 0)
            {
                output.Line($"at start: {string.Join(", ", scenario.AtStart)}");
            }
            await UntilAsync(() => rigctld.Count > 0 || process.HasExited, TimeSpan.FromSeconds(40), "the app to connect");
            Assert.False(process.HasExited && rigctld.Count == 0, "the app closed while starting");
            await UntilAsync(() => rigctld.Quiet > (IsHub(app) ? PollQuiet : FirstPollQuiet), TimeSpan.FromSeconds(20), "the first poll to end");
            var connect = rigctld.Since(0);
            // The hub asks a connection of its own which radio it is, first.
            output.Block("connect", IsHub(app) ? connect.GetRange(2, connect.Count - 2) : connect);

            var mark = rigctld.Count;
            using var hub = new ClientWebSocket();
            await hub.ConnectAsync(new Uri($"ws://127.0.0.1:{hubPort}/"), CancellationToken.None);
            var hubLock = new SemaphoreSlim(1, 1);
            var state = new PushedState();
            _ = ReceiveAsync(hub, state, stop.Token);
            if (IsHubProgram(app))
            {
                // Starts locked, unlike the app. Sends the radio nothing.
                await SendAsync(hub, hubLock, """{"cmd":"set_transmit_enabled","value":true}"""u8.ToArray(), WebSocketMessageType.Text);
            }
            await UntilAsync(() => rigctld.Quiet > PollQuiet && rigctld.Count > mark, TimeSpan.FromSeconds(6), "the hub client's reads");
            // The next poll may follow close behind; every poll starts with "RI0".
            var reads = rigctld.Since(mark);
            var poll = reads.IndexOf(RecordingText.PollStart);
            output.Block("hub client connects", poll < 0 ? reads : reads.GetRange(0, poll));
            if (poll >= 0)
            {
                output.Poll(reads.GetRange(poll, reads.Count - poll));
            }
            for (var i = poll < 0 ? 0 : 1; i < 3; i++)
            {
                await NextPollAsync(rigctld, output);
            }
            output.State(state.TakeChanges());

            var pttHeld = false;
            _ = KeepTransmitAudioAsync(hub, hubLock, () => pttHeld, stop.Token);
            foreach (var step in scenario.Steps)
            {
                if (rigctld.Rig.IsScanning)
                {
                    // Right after one of the short polls (every 250 ms), so
                    // the next can't land before the command.
                    mark = rigctld.Count;
                    await UntilAsync(() => rigctld.Count > mark && rigctld.Quiet > TimeSpan.FromMilliseconds(40), TimeSpan.FromSeconds(10), "a scan poll");
                }
                mark = rigctld.Count;
                var sent = Stopwatch.StartNew();
                if (step == "@close window")
                {
                    process.Close();
                    await UntilAsync(() => process.HasExited, TimeSpan.FromSeconds(20), "the app to exit");
                    await Task.Delay(300);
                    output.Block("> " + step, rigctld.Since(mark));
                    break;
                }
                if (step == "@drop link")
                {
                    rigctld.DropClients();
                }
                else if (step.StartsWith("@panel ", StringComparison.Ordinal))
                {
                    rigctld.Rig.FrontPanel(step["@panel ".Length..]);
                }
                else
                {
                    var space = step.IndexOf(' ');
                    var json = space < 0 ? $$"""{"cmd":"{{step}}"}""" : $$"""{"cmd":"{{step[..space]}}","value":{{step[(space + 1)..]}}}""";
                    await SendAsync(hub, hubLock, Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text);
                    pttHeld = step switch { "ptt true" => true, "ptt false" => false, _ => pttHeld };
                }
                // A radio-side action has no answer of its own: the next poll
                // shows what the app makes of it.
                var scanning = false;
                if (step[0] != '@')
                {
                    var quiet = step.StartsWith("play_cw", StringComparison.Ordinal) || step.StartsWith("set_transmit", StringComparison.Ordinal)
                        ? KeyerQuiet : CommandQuiet;
                    await UntilAsync(() => (scanning = rigctld.Rig.IsScanning) && sent.Elapsed > TimeSpan.FromSeconds(2)
                        || rigctld.Quiet > quiet && sent.Elapsed > quiet, TimeSpan.FromSeconds(30), step);
                    var lines = rigctld.Since(mark);
                    output.Block("> " + step, scanning ? lines.Except(output.ScanTick).ToList() : lines);
                }
                else
                {
                    output.Line("> " + step);
                    if (rigctld.Rig.IsScanning)
                    {
                        // The app finds a scan started at the radio at its next poll.
                        await UntilAsync(() => rigctld.Count > mark, TimeSpan.FromSeconds(10), "a poll");
                    }
                }
                if (scanning || rigctld.Rig.IsScanning)
                {
                    // The app polls every 250 ms now: no quiet to wait for.
                    mark = rigctld.Count;
                    await Task.Delay(1500);
                    output.Scanning(rigctld.Since(mark));
                }
                else
                {
                    await NextPollAsync(rigctld, output);
                    if (step == "@drop link")
                    {
                        await NextPollAsync(rigctld, output);
                    }
                }
                output.State(state.TakeChanges());
            }
            Assert.True(rigctld.Rig.Unknown.Count == 0, "FakeRig doesn't know: " + string.Join(" | ", rigctld.Rig.Unknown));
            return output.ToString();
        }
        finally
        {
            stop.Cancel();
            await process.DisposeAsync();
            Directory.Delete(data, recursive: true);
        }
    }

    private static async Task NextPollAsync(FakeRigctld rigctld, RecordingText output)
    {
        var mark = rigctld.Count;
        await UntilAsync(() => rigctld.Count > mark, TimeSpan.FromSeconds(10), "a poll");
        await UntilAsync(() => rigctld.Quiet > PollQuiet, TimeSpan.FromSeconds(10), "a poll to end");
        output.Poll(rigctld.Since(mark));
    }

    private static async Task UntilAsync(Func<bool> done, TimeSpan limit, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            if (watch.Elapsed > limit)
            {
                throw new TimeoutException($"Waited {limit.TotalSeconds:F0} s for {what}.");
            }
            await Task.Delay(20);
        }
    }

    private static async Task SendAsync(ClientWebSocket hub, SemaphoreSlim hubLock, byte[] data, WebSocketMessageType type)
    {
        await hubLock.WaitAsync();
        try
        {
            await hub.SendAsync(data, type, endOfMessage: true, CancellationToken.None);
        }
        finally
        {
            hubLock.Release();
        }
    }

    /// Silence while PTT is held, as an iPad sends its microphone: without it
    /// the app's watchdog unkeys after 5 s.
    private static async Task KeepTransmitAudioAsync(ClientWebSocket hub, SemaphoreSlim hubLock, Func<bool> held, CancellationToken stop)
    {
        var frame = new byte[1 + 320];
        frame[0] = 0x02;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (held())
                {
                    await SendAsync(hub, hubLock, frame, WebSocketMessageType.Binary);
                }
                await Task.Delay(200, stop);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
        }
    }

    private static async Task ReceiveAsync(ClientWebSocket hub, PushedState state, CancellationToken stop)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        try
        {
            while (hub.State == WebSocketState.Open)
            {
                var part = await hub.ReceiveAsync(buffer, stop);
                message.Write(buffer, 0, part.Count);
                if (part.EndOfMessage)
                {
                    if (part.MessageType == WebSocketMessageType.Text)
                    {
                        state.Received(message.ToArray());
                    }
                    message.SetLength(0);
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
        }
    }
}

/// The rig state the app pushes to its hub clients: what it made of the
/// radio's answers.
internal sealed class PushedState
{
    private readonly object _lock = new();
    private SortedDictionary<string, string> _now = new(StringComparer.Ordinal);
    private SortedDictionary<string, string> _taken = new(StringComparer.Ordinal);

    public void Received(byte[] json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.GetProperty("type").GetString() != "state")
        {
            return;
        }
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in document.RootElement.GetProperty("state").EnumerateObject())
        {
            if (field.Name != "lastUpdated")
            {
                fields[field.Name] = field.Value.GetRawText();
            }
        }
        lock (_lock)
        {
            _now = fields;
        }
    }

    /// "name value" for each field that changed since the last call; a field
    /// that is gone shows as "name (none)".
    public List<string> TakeChanges()
    {
        lock (_lock)
        {
            var changes = _now.Keys.Union(_taken.Keys).Order(StringComparer.Ordinal)
                .Where(k => _now.GetValueOrDefault(k) != _taken.GetValueOrDefault(k))
                .Select(k => $"{k} {_now.GetValueOrDefault(k) ?? "(none)"}").ToList();
            _taken = _now;
            return changes;
        }
    }
}

/// A recording's text. A poll is written out the first time and named after
/// that ("poll A"), so a changed poll stands out.
internal sealed class RecordingText(string name)
{
    public const string PollStart = "W RI0; ;";

    private readonly StringBuilder _text = new($"# {name} — written by RigRecorder, don't edit\n");
    private readonly List<string> _polls = [];

    /// The short poll the app repeats during the last recorded scan.
    public IReadOnlyList<string> ScanTick { get; private set; } = [];

    /// The short polls during a scan, cut out of the stream at any point: a
    /// part of one at either end is left out.
    public void Scanning(List<string> lines)
    {
        var whole = lines.SkipWhile(l => l != PollStart).ToList();
        var last = whole.LastIndexOf(PollStart);
        whole = last > 0 ? whole.GetRange(0, last) : whole;
        ScanTick = whole.Count > 0 ? whole.GetRange(Math.Max(whole.LastIndexOf(PollStart), 0), whole.Count - Math.Max(whole.LastIndexOf(PollStart), 0)) : [];
        Block("while scanning", whole);
    }

    public void Line(string line) => _text.Append(line).Append('\n');

    public void Block(string title, List<string> lines)
    {
        Line(title);
        var shown = Collapsed(lines);
        if (shown.Count == 0)
        {
            Line("  (nothing sent)");
        }
        shown.ForEach(l => Line("  " + l));
    }

    public void State(List<string> changes) => changes.ForEach(c => Line("  = " + c));

    public void Poll(List<string> lines)
    {
        var shown = Collapsed(lines);
        var key = string.Join('\n', shown);
        var index = _polls.IndexOf(key);
        if (index >= 0)
        {
            Line($"poll {(char)('A' + index)}");
            return;
        }
        _polls.Add(key);
        Line($"poll {(char)('A' + _polls.Count - 1)}:");
        shown.ForEach(l => Line("  " + l));
    }

    /// The short polls during a scan come as often as the timing allows:
    /// the same one again ("RI0" up to the next "RI0") is left out.
    private static List<string> Collapsed(List<string> lines)
    {
        var result = new List<string>();
        List<string>? last = null;
        for (var i = 0; i < lines.Count;)
        {
            var end = lines.FindIndex(i + 1 < lines.Count ? i + 1 : i, l => l == PollStart);
            end = end <= i ? lines.Count : end;
            var group = lines.GetRange(i, end - i);
            if (last is null || !(group[0] == PollStart && group.SequenceEqual(last)))
            {
                result.AddRange(group);
            }
            last = group;
            i = end;
        }
        return result;
    }

    public override string ToString() => _text.ToString();
}
