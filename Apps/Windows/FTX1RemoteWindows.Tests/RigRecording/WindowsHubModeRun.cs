using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;
using Xunit;
using Xunit.Abstractions;

namespace FTX1RemoteWindows.Tests.RigRecording;

/// The real Windows app in Hub mode, its window worked through UI Automation, against
/// the real hub on the fake radio. Windows only, and only when asked for, as RigRecorder:
///   $env:FTX1_HUB_MODE_APP = "...\FTX1RemoteWindows.exe"
///   dotnet test --filter WindowsHubModeRun
/// FTX1_UI_PICTURES=<folder> saves pictures of the window.
public class WindowsHubModeRun(ITestOutputHelper output)
{
    private const string Key = "T currVFO 1", Unkey = "T currVFO 0";

    private sealed class Sink : ITxAudioSink
    {
        private int _bytes;
        public int Bytes => _bytes;
        public void Send(byte[] pcm) => Interlocked.Add(ref _bytes, pcm.Length);
        public void Finish() { }
    }

    /// Steady sound, as ftx1-audiostream.py sends it.
    private static async Task ServeAudioAsync(TcpListener listener, CancellationToken stop)
    {
        var block = new byte[4410 * 4];
        for (var i = 0; i < 4410; i++)
        {
            BitConverter.TryWriteBytes(block.AsSpan(i * 4), (short)(4000 * Math.Sin(i * Math.Tau / 44)));
            BitConverter.TryWriteBytes(block.AsSpan(i * 4 + 2), (short)(400 * Math.Sin(i * Math.Tau / 90)));
        }
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(stop);
                try
                {
                    for (var due = Stopwatch.StartNew(); ; await Task.Delay(50, stop))
                    {
                        while (due.ElapsedMilliseconds >= 100)
                        {
                            due.Restart();
                            await client.GetStream().WriteAsync(block, stop);
                        }
                    }
                }
                catch (IOException)
                {
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private sealed class Window(Process app, Process shell) : IDisposable
    {
        public Process App => app;

        public static Window Open(Process app, [CallerFilePath] string here = "")
        {
            var start = new ProcessStartInfo("powershell.exe",
                ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(Path.GetDirectoryName(here)!, "window.ps1"), app.Id.ToString(CultureInfo.InvariantCulture)])
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            };
            return new Window(app, Process.Start(start)!);
        }

        public async Task<string> AskAsync(string verb, string what = "", string title = "")
        {
            await shell.StandardInput.WriteLineAsync($"{verb}|{what}|{title}");
            return await shell.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)) ?? "the script ended";
        }

        public async Task DoAsync(string verb, string what, string title = "") => Assert.Equal("ok", await AskAsync(verb, what, title));

        public async Task UntilAsync(string verb, string what, Func<string, bool> done, double seconds = 15, string title = "")
        {
            var waited = Stopwatch.StartNew();
            string answer;
            while (!done(answer = await AskAsync(verb, what, title)))
            {
                Assert.True(waited.Elapsed.TotalSeconds < seconds, $"{verb} {what} was still '{answer}'");
                await Task.Delay(100);
            }
        }

        public void Dispose()
        {
            if (!app.HasExited)
            {
                app.Kill();
            }
            if (!shell.HasExited)
            {
                shell.Kill();
            }
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task UntilAsync(Func<bool> done, string what, double seconds = 10)
    {
        for (var waited = Stopwatch.StartNew(); !done(); await Task.Delay(20))
        {
            Assert.True(waited.Elapsed.TotalSeconds < seconds, "waited for " + what);
        }
    }

    /// The fake radio, the hub on it, the app and its window.
    private sealed class Bench : IAsyncDisposable
    {
        private readonly string _hubData = Directory.CreateTempSubdirectory("ftx1-hub-mode-hub-").FullName;
        private readonly CancellationTokenSource _stop = new();
        private readonly TcpListener _audio = new(IPAddress.Loopback, 0);
        private readonly string? _pictures = Environment.GetEnvironmentVariable("FTX1_UI_PICTURES");

        public string Data { get; } = Directory.CreateTempSubdirectory("ftx1-hub-mode-").FullName;
        public FakeRigctld Radio { get; } = new();
        public int Port { get; } = FreePort();
        public int OwnHubPort { get; } = FreePort();
        public HeadlessHub? Hub { get; private set; }
        public Window Window { get; }
        public Sink Transmitted { get; } = new();

        public Bench(string program, string language)
        {
            _audio.Start();
            _ = ServeAudioAsync(_audio, _stop.Token);
            // Muted: nobody wants to hear the test. This app's own lock is on, the hub's off.
            File.WriteAllText(Path.Combine(Data, "settings.json"),
                """{"ConnectionMode":2,"HubHost":"127.0.0.1","AudioEnabled":true,"HubEnabled":true,"CheckForUpdatesAtLaunch":false,"TransmitEnabled":false,"Callsign":"TE5T","GridSquare":"FN31","MainAudio":{"Muted":true},"SubAudio":{"Muted":true},"LocalSdr":{"IsEnabled":true,"Host":"127.0.0.1:1"}}""");
            var start = new ProcessStartInfo(program) { UseShellExecute = false };
            start.Environment["FTX1REMOTE_DATA_FOLDER"] = Data;
            start.Environment["FTX1REMOTE_CONNECT_ON_LAUNCH"] = "1";
            start.Environment["FTX1REMOTE_HUB_CLIENT_PORT"] = Port.ToString(CultureInfo.InvariantCulture);
            start.Environment["FTX1REMOTE_HUB_PORT"] = OwnHubPort.ToString(CultureInfo.InvariantCulture);
            start.Environment["FTX1REMOTE_UI_LANGUAGE"] = language;
            Window = Window.Open(Process.Start(start)!);
        }

        public async Task StartHubAsync()
        {
            Hub = new(200, 5, IPAddress.Loopback, Radio.Port, Port, _hubData, () => Transmitted, ((IPEndPoint)_audio.LocalEndpoint).Port);
            await Hub.Started.WaitAsync(TimeSpan.FromSeconds(12));
        }

        public Task UntilConnectedAsync() => Window.UntilAsync("text", "ConnectionStateText", text => text == $"Connected to 127.0.0.1:{Port}", 30);

        public List<string> Keying(int since) => Radio.Since(since).Where(line => line is Key or Unkey).ToList();

        public async Task PictureAsync(string name, string title = "")
        {
            if (_pictures is { Length: > 0 })
            {
                await Window.DoAsync("shot", Path.Combine(_pictures, $"win-hub-{name}.png"), title);
            }
        }

        /// Of the window something is in.
        public async Task PictureOfAsync(string name, string what)
        {
            if (_pictures is { Length: > 0 })
            {
                await Window.DoAsync("shotof", what, Path.Combine(_pictures, $"win-hub-{name}.png"));
            }
        }

        public async Task UntilLockAsync(bool on)
        {
            var now = !on;
            for (var i = 0; now != on; i++)
            {
                Assert.True(i < 200, "waited for the hub's Enable Transmit");
                await Hub!.DoAsync((session, _) =>
                {
                    now = session.TransmitEnabled;
                    return Task.CompletedTask;
                });
                await Task.Delay(20);
            }
        }

        public string Log => File.ReadAllText(Directory.GetFiles(Data, "*.log").First());

        public async ValueTask DisposeAsync()
        {
            Window.Dispose();
            _stop.Cancel();
            _audio.Stop();
            if (Hub is not null)
            {
                await Hub.DisposeAsync();
            }
            Radio.Dispose();
        }
    }

    private async Task RunAsync(Func<Bench, Task> test, string language = "en")
    {
        if (Environment.GetEnvironmentVariable("FTX1_HUB_MODE_APP") is not { Length: > 0 } program)
        {
            return;
        }
        await using var bench = new Bench(program, language);
        try
        {
            await test(bench);
        }
        catch (Exception)
        {
            output.WriteLine(string.Join("\n", bench.Log.Split('\n').TakeLast(40)));
            throw;
        }
    }

    [Fact]
    public Task TheWindowWorksThroughAHub() => RunAsync(async bench =>
    {
        var (window, radio) = (bench.Window, bench.Radio);
        // No hub yet: says so, and goes on trying.
        await window.UntilAsync("text", "ConnectionStateText", text => text.Contains("there is no hub"), 40);
        Assert.Equal("Disconnect", await window.AskAsync("text", "ConnectButton"));
        await bench.PictureAsync("no-hub");

        await bench.StartHubAsync();
        await bench.UntilConnectedAsync();
        await window.UntilAsync("text", "FrequencyAText", text => text == "14.047.500");
        await window.UntilAsync("text", "AudioStateText", text => text.StartsWith("Streaming", StringComparison.Ordinal));
        Assert.Equal("", await window.AskAsync("text", "StatusText"));
        // It isn't a hub itself meanwhile.
        await Assert.ThrowsAnyAsync<SocketException>(() => new TcpClient().ConnectAsync(IPAddress.Loopback, bench.OwnHubPort));

        // The lock is the hub's, both ways.
        await window.UntilAsync("state", "TransmitEnabledSwitch", state => state == "On");
        await window.DoAsync("toggle", "TransmitEnabledSwitch");
        await bench.UntilLockAsync(on: false);
        await window.UntilAsync("enabled", "TuneButton", on => on == "False");
        await window.DoAsync("toggle", "TransmitEnabledSwitch");
        await bench.UntilLockAsync(on: true);
        await window.UntilAsync("enabled", "TuneButton", on => on == "True");
        await bench.PictureAsync("connected");

        // TUNE outlasts the hub's 1.5 s without sound, and ends when told.
        var mark = radio.Count;
        await window.DoAsync("invoke", "TuneButton");
        await UntilAsync(() => bench.Keying(mark).Count == 1, "the key");
        await Task.Delay(3500);
        Assert.Equal([Key], bench.Keying(mark));
        await window.DoAsync("invoke", "TuneButton");
        await UntilAsync(() => bench.Keying(mark).Count >= 2, "the unkey");
        Assert.Equal([Key, Unkey], bench.Keying(mark));

        // The hub goes and comes back.
        await bench.Hub!.DisposeAsync();
        await window.UntilAsync("text", "ConnectionStateText", text => text.Contains("econnecting"));
        await bench.StartHubAsync();
        await bench.UntilConnectedAsync();

        // The radio goes silent, and answers again.
        radio.RigSilent = true;
        await window.UntilAsync("text", "ConnectionStateText", text => text.Contains("its radio isn't answering"), 30);
        await Task.Delay(600);   // drawn a little later than it is told
        await bench.PictureAsync("silent");
        radio.RigSilent = false;
        await bench.UntilConnectedAsync();

        // Closed in the middle of a transmission.
        await window.UntilAsync("enabled", "TuneButton", on => on == "True");
        mark = radio.Count;
        await window.DoAsync("invoke", "TuneButton");
        await UntilAsync(() => bench.Keying(mark).Contains(Key), "the second key");
        await Task.Delay(500);
        Assert.True(window.App.CloseMainWindow());
        await UntilAsync(() => bench.Keying(mark).LastOrDefault() == Unkey, "the unkey at closing", 5);
        await UntilAsync(() => window.App.HasExited, "the app to end");
        // Its own lock is as it was.
        Assert.Contains("\"TransmitEnabled\":false", File.ReadAllText(Path.Combine(bench.Data, "settings.json")).Replace(" ", ""));
    });

    [Fact]
    public Task TheOtherWindowsWorkThroughAHub() => RunAsync(async bench =>
    {
        const string main = "FTX-1 Remote";
        var (window, radio) = (bench.Window, bench.Radio);
        await bench.StartHubAsync();
        await bench.UntilConnectedAsync();
        await window.UntilAsync("enabled", "TuneButton", on => on == "True");

        // The MENU grid, and Deep Settings on its third page.
        var mark = radio.Count;
        await window.DoAsync("invoke", "D-MARKER", main);
        await UntilAsync(() => radio.Since(mark).Any(line => line.Contains("W SS02", StringComparison.Ordinal) && !line.EndsWith("; ;", StringComparison.Ordinal)), "D-MARKER");
        await window.DoAsync("select", "FM/C4FM", main);
        await window.UntilAsync("has", "EXTENSION", has => has == "True", title: main);
        await window.DoAsync("invoke", "EXTENSION", main);
        await window.UntilAsync("has", "EXTENSION SETTING", has => has == "True", title: main);
        await UntilAsync(() => radio.Since(mark).Count(line => line.Contains("W EX05", StringComparison.Ordinal)) >= 3, "Deep Settings' reads");
        await bench.PictureAsync("deep-settings", main);
        await window.DoAsync("invoke", "Done", main);

        foreach (var (button, title, shows) in new[]
                 {
                     ("MemoryListButton", "Memory Channels", ""), ("CwButton", "CW", ""), ("CwKeyButton", "CW Key", "Hub mode: the hub passes"), ("Ft8Button", "FT8", ""),
                     ("FreeDvButton", "FreeDV", ""), ("IntegratedButton", "Integrated View (Experimental)", ""), ("WebSdrButton", "SDR", ""),
                     ("ProfilesButton", "Profiles", ""),
                 })
        {
            await window.DoAsync("invoke", button, main);
            await window.UntilAsync("windows", "", titles => titles.Split(';').Contains(title));
            if (shows.Length > 0)
            {
                await window.UntilAsync("has", shows, has => has == "True", title: title);
            }
            if (title is "CW" or "FT8" or "FreeDV")
            {
                await window.UntilAsync("enabled", "SUB", on => on == "True", title: title);
            }
            await Task.Delay(700);
            await bench.PictureAsync(button, title);
            await window.DoAsync("close", "", title);
        }

        // RTTY, its sound and its end.
        await bench.Hub!.DoAsync((session, _) => session.SetMainModeAsync(Models.RigMode.DataUsb));
        await window.UntilAsync("text", "MainModeText", mode => mode.StartsWith("DATA", StringComparison.Ordinal), title: main);
        await window.DoAsync("invoke", "DigiButton", main);
        await window.UntilAsync("enabled", "TX", on => on == "True", title: "RTTY/PSK");
        mark = radio.Count;
        await window.DoAsync("invoke", "TX", "RTTY/PSK");
        await UntilAsync(() => bench.Keying(mark).Contains(Key), "RTTY's key");
        await Task.Delay(3000);
        Assert.Equal([Key], bench.Keying(mark));
        Assert.True(bench.Transmitted.Bytes > 30_000, $"{bench.Transmitted.Bytes} bytes of sound");
        await bench.PictureAsync("rtty", "RTTY/PSK");
        await window.DoAsync("invoke", "RX", "RTTY/PSK");
        await UntilAsync(() => bench.Keying(mark).Count == 2, "RTTY's unkey");

        // Disconnected, with this app's own lock back.
        await window.DoAsync("invoke", "ConnectButton", main);
        await window.UntilAsync("text", "ConnectionStateText", text => text == "Disconnected · Hub, 127.0.0.1", title: main);
        await window.UntilAsync("state", "TransmitEnabledSwitch", state => state == "Off", title: main);
    });

    /// With nothing to connect to: the texts for that, and Settings.
    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("es"), InlineData("fr"), InlineData("it")]
    public Task SettingsShowTheHub(string language) => RunAsync(async bench =>
    {
        await bench.Window.UntilAsync("text", "ConnectionStateText", text => text.Contains("127.0.0.1"), 40);
        await bench.Window.DoAsync("invoke", "SettingsButton");
        await bench.Window.UntilAsync("enabled", "HubHostBox", on => on == "False");   // locked while it tries
        await Task.Delay(600);
        await bench.PictureOfAsync($"settings-{language}", "HubHostBox");
    }, language);
}
