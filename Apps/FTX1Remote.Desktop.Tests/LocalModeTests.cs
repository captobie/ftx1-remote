using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using FTX1Remote.Desktop.Audio;
using FTX1Remote.Desktop.CwKeying;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.CwKey;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// Local mode with the real rigctld and the real guard process. Only the radio is a
/// stand-in, on a pseudo-terminal.
public sealed class LocalModeTests : IDisposable
{
    /// Skipped where Vendor/linux has no rigctld for this computer.
    private sealed class RigctldFactAttribute : FactAttribute
    {
        public RigctldFactAttribute()
        {
            if (!File.Exists(RigctldBinary.BuiltInPath))
            {
                Skip = "no rigctld beside the app";
            }
        }
    }

    private static readonly string Program = Path.Combine(AppContext.BaseDirectory, "ftx1-remote");
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-local-test").FullName;
    private readonly int _port = FreePort();
    private readonly FakeOutput _radioCard = new();
    private readonly List<Process> _started = [];

    public void Dispose()
    {
        foreach (var process in _started.Where(process => !process.HasExited))
        {
            process.Kill();
        }
        Directory.Delete(_folder, recursive: true);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private LocalRigctld Rigctld(int? hubPort = null) => new(new LocalRigctld.Options
    {
        Port = () => "", BaudRate = () => 115_200, Program = Program, RigctldPort = _port, HubAudioPort = hubPort ?? FreePort(), PortFolder = _folder,
    });

    private ProcessStartInfo PlainRigctld(StandInRadio radio)
    {
        var info = new ProcessStartInfo(RigctldBinary.BuiltInPath) { UseShellExecute = false, RedirectStandardError = true };
        foreach (var argument in new[] { "-m", "1051", "-r", radio.Port, "-s", "115200", "-t", _port.ToString(), "-T", "127.0.0.1", "-o", "-C", "timeout=300,retry=0,post_write_delay=10" })
        {
            info.ArgumentList.Add(argument);
        }
        return info;
    }

    private Process Run(ProcessStartInfo info)
    {
        var process = Process.Start(info)!;
        _started.Add(process);
        return process;
    }

    private async Task<string> AskAsync(string line)
    {
        using var client = new TcpClient();
        for (var i = 0; ; i++)
        {
            try
            {
                await client.ConnectAsync(IPAddress.Loopback, _port);
                break;
            }
            catch (SocketException) when (i < 100)
            {
                await Task.Delay(100);
            }
        }
        await client.GetStream().WriteAsync(System.Text.Encoding.ASCII.GetBytes(line + "\n"));
        var reply = new byte[100];
        return System.Text.Encoding.ASCII.GetString(reply, 0, await client.GetStream().ReadAsync(reply)).Trim();
    }

    private bool IsRigctldThere() => RigctldProcessController.LinuxListener(_port) is not null;

    private async Task WithWindowAsync(StandInRadio? radio, Func<MainWindow, Task> test, int? hubPort = null, CwKeyParts? key = null)
    {
        var settings = DesktopSettings.Load(Path.Combine(_folder, "settings.json"));
        settings.Connection = RadioConnection.Local;
        var rigctld = Rigctld(hubPort);
        var window = new MainWindow(settings, _port, TimeSpan.FromMilliseconds(300), new FakeOutput(), audioPort: 9, new Microphone(), key: key,
            local: new LocalParts(rigctld, samples => new RemoteAudioStreamClient("127.0.0.1", samples, 9), new LocalRadioOutput(_radioCard, () => "radio's card")));
        window.Session.Options.PollIntervalMs = () => 100;
        window.Show();
        Assert.False(window.Find<TextBox>("HostBox").IsVisible);
        window.Click(window.Find<Button>("ConnectButton"));
        await test(window);
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Close();
        await Ui.UntilAsync(() => closed, "the window to close");
    }

    private sealed class Microphone : IMicrophone, IMicrophoneList
    {
        private Timer? _timer;
        public bool IsRunning => _timer is not null;
        public IReadOnlyList<AudioDevice> Devices() => [];
        public void Start(Action<float[], int> onSamples, Action<string> onFailed)
        {
            var one = new object();
            _timer = new Timer(_ => { lock (one) onSamples(Enumerable.Range(0, 960).Select(i => i % 48 < 24 ? 0.5f : -0.5f).ToArray(), 48_000); }, null, 0, 20);
        }
        public void Stop()
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    private static string Status(MainWindow window) => window.Find<TextBlock>("ProblemText").Text + " " + window.Find<TextBlock>("AdviceText").Text;

    [RigctldFact]
    public Task ConnectsKeysAndLeavesNothingBehind() => Ui.RunAsync(async () =>
    {
        using var radio = new StandInRadio(_folder);
        await WithWindowAsync(radio, async window =>
        {
            await Ui.UntilAsync(() => window.Session.State.FrequencyHz == 14_250_000 && !window.Find<TextBox>("HostBox").IsVisible, "the frequency");
            window.Picture("local-connected");
            var ptt = window.Find<Border>("PttButton");
            window.Click(window.Find<Avalonia.Controls.Primitives.ToggleButton>("TransmitButton"));
            for (var i = 0; ptt.Opacity < 1; i++)
            {
                Assert.True(i < 100, $"PTT: {ToolTip.GetTip(ptt)}");
                await Task.Delay(50);
            }
            var at = ptt.TranslatePoint(new Point(ptt.Bounds.Width / 2, ptt.Bounds.Height / 2), window)!.Value;
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            await Task.Delay(1500);
            Assert.True(radio.IsKeyed, $"{window.Find<TextBlock>("MessageText").Text}; heard {string.Join(' ', radio.Heard.TakeLast(12))}");
            await Ui.UntilAsync(() => _radioCard.Level > 0.1f, "the voice at the radio's card");
            Assert.Equal(["radio's card"], _radioCard.Started);
            // Longer than the guard waits for a word from the window.
            await Task.Delay(3500);
            Assert.True(radio.IsKeyed);
            window.MouseUp(at, MouseButton.Left);
            await Ui.UntilAsync(() => !radio.IsKeyed && !_radioCard.IsRunning, "the unkey");
            window.Click(window.Find<Button>("ConnectButton"));
            await Ui.UntilAsync(() => !IsRigctldThere() && window.Find<TextBox>("HostBox").IsEnabled, "rigctld to end");
        });
    });

    private sealed class FakeKeyer(string port) : ICwKeyer
    {
        public string Port => port;
        public volatile bool IsOpen, IsDown;
        public int Downs;
        public void Open() => IsOpen = true;
        public void SetKeyed(bool keyed)
        {
            IsDown = keyed;
            Downs += keyed ? 1 : 0;
        }
        public void Release() => IsDown = false;
        public void Reopen() => IsDown = false;
        public void Close() => IsOpen = IsDown = false;
    }

    [RigctldFact]
    public Task ACwKeyKeysTheRadiosSecondPort() => Ui.RunAsync(async () =>
    {
        using var radio = new StandInRadio(_folder);
        using var midi = new CwKeyTests.FakeMidi { Present = ["HaliKey MIDI"] };
        FakeKeyer? keyer = null;
        var second = RadioPorts.KeyingFor(radio.Port);
        File.WriteAllText(second, "");
        var parts = new CwKeyParts(midi, path => new LinuxSerialPort(path), new FakeOutput(), 9) { MakeKeyer = (path, _, _) => keyer = new FakeKeyer(path) };
        await WithWindowAsync(radio, async window =>
        {
            window.Find<Avalonia.Controls.Primitives.ToggleButton>("TransmitButton").IsChecked = true;
            window.Click(window.Find<Button>("CwKeyButton"));
            var key = window.CwKeyWindow!;
            await Ui.UntilAsync(() => window.CwKey.Snapshot.Link.IsConnected && window.CwKey.BlockReason is null, "the key and the radio");
            key.Armed.IsChecked = true;
            await Ui.UntilAsync(() => keyer is { IsOpen: true } && window.CwKey.Snapshot is { Armed: true, Cutoff: null }, "being armed");
            Assert.Equal(second, keyer!.Port);
            key.Picture("local-cw-key");
            midi.Note(30, true);
            await Ui.UntilAsync(() => keyer.IsDown, "the key-down");
            midi.Note(30, false);
            await Ui.UntilAsync(() => !keyer.IsDown, "the key-up");
            window.Click(window.Find<Button>("ConnectButton"));
            await Ui.UntilAsync(() => window.CwKey.BlockReason is not null, "being disconnected");
            var before = keyer.Downs;
            midi.Note(30, true);
            await Task.Delay(500);
            Assert.Equal(before, keyer.Downs);
        }, key: parts);
        Assert.False(keyer!.IsOpen);
    });

    [Fact]
    public Task TheConnectionIsChosenInSettings() => Ui.RunAsync(async () =>
    {
        var path = Path.Combine(_folder, "chosen.json");
        var window = new MainWindow(DesktopSettings.Load(path), _port, output: new FakeOutput(), audioPort: 9);
        window.Show();
        var settings = window.OpenSettings();
        Assert.True(window.Find<TextBox>("HostBox").IsVisible);
        Assert.False(settings.RadioPortBox.IsEffectivelyVisible);
        var before = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture;
        foreach (var language in new[] { "de", "es", "it", "fr", "en" })
        {
            System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = new(language);
            var other = new SettingsWindow(new DesktopSettings { Connection = RadioConnection.Local }, () => [], () => [], _ => { }, window.Logbook, () => Task.CompletedTask, () => null) { Width = settings.MinWidth, Height = settings.MinHeight };
            other.Show();
            await Task.Delay(100);
            other.Picture("settings-local-" + language);
            other.Close();
        }
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = before;
        settings.ConnectionBox.SelectedIndex = (int)RadioConnection.Local;
        settings.BaudRateBox.SelectedItem = 38_400;
        Assert.True(settings.RadioPortBox.IsVisible);
        Assert.False(window.Find<TextBox>("HostBox").IsVisible);
        var saved = DesktopSettings.Load(path);
        Assert.Equal((RadioConnection.Local, 38_400, ""), (saved.Connection, saved.BaudRate, saved.RadioPort));
        window.Close();
        await Ui.UntilAsync(() => !window.IsVisible, "the window to close");
    });

    [RigctldFact]
    public Task FindsTheRadioAgainAfterItsCableWasOut() => Ui.RunAsync(async () =>
    {
        var radio = new StandInRadio(_folder);
        await WithWindowAsync(radio, async window =>
        {
            await Ui.UntilAsync(() => window.Session.State.FrequencyHz > 0, "the frequency");
            radio.Dispose();
            await Ui.UntilAsync(() => Status(window).Contains(Loc.S("desktopLocal.noRadio")), "being told");
            window.Picture("local-unplugged");
            using var again = new StandInRadio(_folder);
            await Ui.UntilAsync(() => window.Session.Client is not null && !window.Session.RigSilent && again.Heard.Contains("FA") && !Status(window).Contains(Loc.S("desktopLocal.noRadio")), "the radio again");
        });
        await Ui.UntilAsync(() => !IsRigctldThere(), "rigctld to end");
    });

    [Fact]
    public Task SaysWhyItCant() => Ui.RunAsync(async () =>
    {
        await WithWindowAsync(null, window => Ui.UntilAsync(() => Status(window).Contains(Loc.S("desktopLocal.noRadio")), "no radio"));
        var port = Path.Combine(_folder, "usb-CP2105_X-if00-port0");
        File.WriteAllText(port, "");
#pragma warning disable CA1416   // Linux only
        File.SetUnixFileMode(port, UnixFileMode.None);
#pragma warning restore CA1416
        await WithWindowAsync(null, async window =>
        {
            await Ui.UntilAsync(() => Status(window).Contains("dialout"), "no permission");
            window.Picture("local-dialout");
        });
        using var hub = new TcpListener(IPAddress.Loopback, 0);
        hub.Start();
        await WithWindowAsync(null, window => Ui.UntilAsync(() => Status(window).Contains("127.0.0.1"), "the hub"), hubPort: ((IPEndPoint)hub.LocalEndpoint).Port);
    });

    [RigctldFact]
    public Task SaysThatTheRadioIsOffAndFindsItOnceItIsOn() => Ui.RunAsync(async () =>
    {
        using var radio = new StandInRadio(_folder) { IsSilent = true };
        await WithWindowAsync(radio, async window =>
        {
            for (var i = 0; !Status(window).Contains("CAT-1 RATE"); i++)
            {
                Assert.True(i < 150, "instead: " + Status(window));
                await Task.Delay(100);
            }
            radio.IsSilent = false;
            await Ui.UntilAsync(() => window.Session.State.FrequencyHz == 14_250_000 && Status(window).Length == 1, "the radio");
        });
    });

    [RigctldFact]
    public Task NeverTakesOverAnotherRadiosRigctld() => Ui.RunAsync(async () =>
    {
        using var radio = new StandInRadio(_folder);
        using var other = new FakeRigctld(port: _port);
        other.Rig.Model = 3073;
        await WithWindowAsync(radio, async window =>
        {
            await Ui.UntilAsync(() => Status(window).Contains("3073"), "the refusal");
            Assert.Empty(radio.Heard);
        });
        Assert.Contains("3073", await AskAsync("\\dump_caps"));
    });

    [RigctldFact]
    public async Task TheGuardUnkeysWhenTheAppIsGone()
    {
        using var radio = new StandInRadio(_folder);
        var guard = Run(RigGuard.StartInfo(Program, _port, PlainRigctld(radio)));
        Assert.Equal("RPRT 0", await AskAsync("T currVFO 1"));
        RigGuard.Report(guard.StandardInput, keyed: true);
        Assert.True(radio.IsKeyed);
        guard.StandardInput.Close();   // what the kernel does for a killed app
        await Ui.UntilAsync(() => !radio.IsKeyed, "the unkey");
        await guard.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("MX0", radio.Heard);
        Assert.Contains("KY00", radio.Heard);   // the radio's keyer would send on by itself
        Assert.False(IsRigctldThere());
    }

    [RigctldFact]
    public async Task TheGuardUnkeysWhenTheAppHangsOnce()
    {
        using var radio = new StandInRadio(_folder);
        var guard = Run(RigGuard.StartInfo(Program, _port, PlainRigctld(radio)));
        await AskAsync("T currVFO 1");
        RigGuard.Report(guard.StandardInput, keyed: true);
        await Task.Delay(1500);
        Assert.True(radio.IsKeyed);
        await Ui.UntilAsync(() => !radio.IsKeyed, "the unkey");
        // Not keyed, silence is nothing special: someone else may be transmitting.
        RigGuard.Report(guard.StandardInput, keyed: false);
        await AskAsync("T currVFO 1");
        await Task.Delay(4000);
        Assert.True(radio.IsKeyed);
        Assert.False(guard.HasExited);
        RigGuard.SayGoodbye(guard.StandardInput);
        guard.StandardInput.Close();
        await guard.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    [RigctldFact]
    public async Task TheGuardUnkeysWhenRigctldDies()
    {
        using var radio = new StandInRadio(_folder);
        var guard = Run(RigGuard.StartInfo(Program, _port, PlainRigctld(radio)));
        await AskAsync("T currVFO 1");
        RigGuard.Report(guard.StandardInput, keyed: true);
        Process.GetProcessById(RigctldProcessController.LinuxListener(_port)!.Value).Kill();
        await Ui.UntilAsync(() => !radio.IsKeyed, "the unkey");
        await guard.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotEqual(0, guard.ExitCode);
        Assert.False(IsRigctldThere());
    }

    [RigctldFact]
    public async Task ARunningRigctldIsUsedAndLeftRunning()
    {
        using var radio = new StandInRadio(_folder);
        var running = Run(PlainRigctld(radio));
        await AskAsync("f currVFO");
        var rigctld = Rigctld();
        await rigctld.PrepareAsync(default);
        await rigctld.PrepareAsync(default);
        await rigctld.ReleaseAsync();
        Assert.False(running.HasExited);
        Assert.Equal("14250000", await AskAsync("f currVFO"));

        // With a guard beside it.
        var guard = Run(RigGuard.StartInfo(Program, _port));
        await AskAsync("T currVFO 1");
        RigGuard.Report(guard.StandardInput, keyed: true);
        guard.StandardInput.Close();
        await Ui.UntilAsync(() => !radio.IsKeyed, "the unkey");
        Assert.False(running.HasExited);
    }

    [Fact]
    public async Task ReceivesFromASoundCardAndMissesOne()
    {
        var frames = 0;
        await using (var input = new LocalRadioInput((main, sub) =>
        {
            Assert.Equal((2048, 2048), (main.Length, sub.Length));
            Interlocked.Increment(ref frames);
        }, () => "null"))
        {
            input.Start();
            await Ui.UntilAsync(() => Volatile.Read(ref frames) > 5, "sound");
            Assert.Equal(AudioLinkPhase.Streaming, input.GetStatus().Phase);
        }
        await using var none = new LocalRadioInput((_, _) => { }, () => null);
        none.Start();
        await Ui.UntilAsync(() => none.GetStatus().Phase == AudioLinkPhase.DeviceUnavailable, "being told");
        Assert.Equal(Loc.S("desktopLocal.noSoundCard"), none.GetStatus().Detail);
    }

    /// A pseudo-terminal has no RTS, so this shows only that a port that can't be
    /// keyed is refused and let go of.
    [Fact]
    public void AKeyingPortWithoutTheLinesIsRefused()
    {
        using var radio = new StandInRadio(_folder);
        var keyer = new LinuxKeyLine(radio.Port, CwKeyingLine.Rts, inverted: false);
        Assert.Throws<IOException>(keyer.Open);
        Assert.Throws<IOException>(() => keyer.SetKeyed(true));
        keyer.Close();
        Assert.EndsWith("-if01-port0", RadioPorts.KeyingFor(radio.Port));
        Assert.Equal("", RadioPorts.KeyingFor("/dev/ttyUSB0"));
    }
}
