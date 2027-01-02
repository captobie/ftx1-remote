using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using FTX1Remote.Desktop.Audio;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using NAudio.Wave;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// The receive audio, through the window's own controls. Nothing here makes a sound.
public sealed class AudioTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;
    private readonly FakeAudioStream _stream = new();
    private readonly FakeOutput _output = new();

    public void Dispose()
    {
        _stream.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private string SettingsPath => Path.Combine(_folder, "settings.json");

    private Task RunAsync(Func<MainWindow, Task> test, Action<DesktopSettings>? prepare = null) => Ui.RunAsync(async () =>
    {
        using var server = new FakeRigctld();
        server.Rig.FrontPanel("main fm");   // the squelch is for FM
        var settings = DesktopSettings.Load(SettingsPath);
        settings.Host = "127.0.0.1";
        // Off, so the tones are heard.
        settings.MainAudio.SquelchThreshold = settings.SubAudio.SquelchThreshold = RigAudio.SquelchRange;
        settings.MainAudio.Volume = settings.SubAudio.Volume = 1;
        prepare?.Invoke(settings);
        var window = new MainWindow(settings, server.Port, TimeSpan.FromMilliseconds(100), _output, _stream.Port);
        window.Session.Options.PollIntervalMs = () => 50;
        window.Show();
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => window.Audio.IsStreaming, "the audio");
        await test(window);
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Close();
        await Ui.UntilAsync(() => closed, "the window to close");
        Assert.False(_output.IsRunning);
    });

    private static ChannelAudioView View(Window window, bool sub) =>
        (ChannelAudioView)window.Find<Panel>(sub ? "SubAudioHost" : "MainAudioHost").Children[0];

    private Task HearAsync(double low, double high, string what) => Ui.UntilAsync(() => _output.Level > low && _output.Level < high, what);

    [Fact]
    public Task MuteVolumeAndSquelchActOnTheirOwnSideAndAreSaved() => RunAsync(async window =>
    {
        await HearAsync(0.47, 0.53, "both sides");
        await Ui.UntilAsync(() => window.Find<TextBlock>("AudioStateText").Text == Loc.S("mainWindow.streaming"), "the status");
        window.Picture("audio");
        window.Click(View(window, sub: false).Mute);
        await HearAsync(0.08, 0.12, "SUB alone");
        View(window, sub: true).Volume.Value = 0.5;
        await HearAsync(0.03, 0.07, "SUB at half volume");
        window.Click(View(window, sub: false).Mute);
        await HearAsync(0.42, 0.48, "MAIN again");

        // A steady tone never dips: any squelch closes on it.
        View(window, sub: false).Squelch.Value = 0.02;
        await HearAsync(0.03, 0.07, "MAIN squelched");
        await Ui.UntilAsync(() => File.Exists(SettingsPath) && DesktopSettings.Load(SettingsPath) is { SubAudio.Volume: 0.5 } saved
            && Math.Abs(saved.MainAudio.SquelchThreshold - 0.03) < 1e-9, "the settings to be saved");

        // Not in SSB or CW, whose noise would keep it shut.
        await window.Session.SetMainModeAsync(RigMode.Usb);
        await HearAsync(0.42, 0.48, "MAIN in USB");
        Assert.False(View(window, sub: false).Squelch.IsEnabled);
        await window.Session.SetMainModeAsync(RigMode.Fm);
        await HearAsync(0.03, 0.07, "MAIN squelched again");
        Assert.True(View(window, sub: false).Squelch.IsEnabled);
    });

    [Fact]
    public Task TheAudioSwapExchangesTheSides() => RunAsync(async window =>
    {
        window.Click(View(window, sub: true).Mute);
        await HearAsync(0.37, 0.43, "MAIN, the left channel");
        window.Click(window.Find<ToggleButton>("AudioSwapButton"));
        await HearAsync(0.08, 0.12, "MAIN, now the right channel");
        Assert.True(window.Find<ToggleButton>("AudioSwapButton").IsChecked);
        Assert.True(window.Session.SwapTracker.Swapped);
    });

    [Fact]
    public Task AnotherOutputIsUsedAtOnceAndTheDefaultWhileItIsGone() => RunAsync(async window =>
    {
        var box = window.OpenSettings().OutputBox;
        Assert.Equal([""], _output.Started);
        box.SelectedIndex = 1;
        Assert.Equal("plughw:CARD=Desk,DEV=0", _output.Started[^1]);
        await HearAsync(0.4, 0.6, "the desk speakers");

        var desk = _output.Present[0];
        _output.Present.Clear();
        _output.Unplug();
        await Ui.UntilAsync(() => _output.IsRunning, "the default instead");
        Assert.Equal("", _output.Started[^1]);
        await Ui.UntilAsync(() => window.Find<TextBlock>("AudioStateText").Text!.Contains("Desk speakers"), "the note");
        Assert.Equal(desk.Id, DesktopSettings.Load(SettingsPath).OutputDevice);
    });

    [Fact]
    public async Task OnTheRadiosOwnComputerTheSystemDefaultIsNotUsed()
    {
        _output.Radio = true;
        await RunAsync(async window =>
        {
            Assert.Empty(_output.Started);
            Assert.Contains(Loc.S("desktopAudio.chooseAnOutput"), window.Find<TextBlock>("AudioStateText").Text);
            window.Picture("audio-choose");
            window.OpenSettings().OutputBox.SelectedIndex = 1;
            await HearAsync(0.4, 0.6, "the chosen one");
        });
    }

    [Fact]
    public async Task AnOutputThatFailsIsTriedAgain()
    {
        _output.Refuses = "Device or resource busy";
        await RunAsync(async window =>
        {
            await Ui.UntilAsync(() => window.Find<TextBlock>("AudioStateText").Text!.Contains("Device or resource busy"), "the reason");
            _output.Refuses = null;
            await HearAsync(0.4, 0.6, "it to play after all");
            await Ui.UntilAsync(() => window.Find<TextBlock>("AudioStateText").Text == Loc.S("mainWindow.streaming"), "the reason to go");
        });
    }

    [Fact]
    public async Task AnOutputThatHangsIsSaidAndNotTriedAgainBehindItself()
    {
        _output.Hangs = true;
        await RunAsync(async window =>
        {
            await Ui.UntilAsync(() => window.Find<TextBlock>("AudioStateText").Text!.Contains(Loc.S("desktopAudio.notResponding")), "the reason");
            Assert.Single(_output.Started);
        });
    }

    /// PipeWire takes the sound and throws it away.
    [Fact]
    public Task ADefaultThatLeadsNowhereIsSaidUntilItDoesnt()
    {
        _output.Dummy = true;
        return RunAsync(async window =>
        {
            bool Said() => window.Find<TextBlock>("AudioStateText").Text!.Contains(Loc.S("desktopAudio.nowhere"));
            await Ui.UntilAsync(Said, "the warning");
            window.Picture("audio-nowhere");
            Assert.True(_output.IsRunning);
            // A chosen output isn't the default.
            var box = window.OpenSettings().OutputBox;
            box.SelectedIndex = 1;
            await Ui.UntilAsync(() => !Said(), "the desk speakers");
            box.SelectedIndex = 0;
            await Ui.UntilAsync(Said, "the warning again");
            _output.Dummy = false;
            await Ui.UntilAsync(() => !Said(), "a real output");
        });
    }

    [Fact]
    public void KnowsPipeWiresDummy()
    {
        Assert.True(SoundServer.SaysDummy("  * node.description = \"Dummy Output\"\n  * node.name = \"auto_null\"\n"));
        Assert.False(SoundServer.SaysDummy("  * node.name = \"alsa_output.pci-0000_00_1f.3.analog-stereo\"\n"));
        Assert.False(SoundServer.SaysDummy(null));
    }

    /// A pipe nobody reads stands in for a sound server that hangs: opening it waits
    /// for ever.
    [Fact]
    public async Task ADeviceThatHangsWhileOpeningHoldsNothingUp()
    {
        var pipe = Path.Combine(_folder, "pipe");
        System.Diagnostics.Process.Start("mkfifo", pipe)!.WaitForExit();
        using var output = new AlsaOutput();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(output.Start($"file:FILE={pipe},FORMAT=raw", new Counter()));
        Assert.True(clock.ElapsedMilliseconds < 500, $"starting took {clock.Elapsed}");
        await Task.Delay(500);
        Assert.False(output.IsRunning);
        clock.Restart();
        output.Stop();
        Assert.True(clock.ElapsedMilliseconds < 1000, $"stopping took {clock.Elapsed}");
        // Another output works meanwhile.
        Assert.Null(output.Start("null", new Counter()));
        await Ui.UntilAsync(() => output.IsRunning, "the other output");
        // Lets the stuck thread go.
        using var reader = new FileStream(pipe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    }

    [Fact]
    public Task DisconnectLetsGoOfTheStream() => RunAsync(async window =>
    {
        Assert.Equal(1, _stream.Clients);
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => _stream.Clients == 0 && !_output.IsRunning && !window.Audio.IsRunning, "the audio to stop");
        Assert.Equal("", window.Find<TextBlock>("AudioStateText").Text);
        await Ui.UntilAsync(() => window.Connection.State == RigConnectionState.Disconnected && window.Find<Button>("ConnectButton").IsEnabled, "the end");
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => window.Audio.IsStreaming, "the audio again");
    });

    private sealed class Counter : ISampleProvider
    {
        public long Samples;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48_000, 2);

        public int Read(float[] buffer, int offset, int count)
        {
            Interlocked.Add(ref Samples, count);
            Array.Clear(buffer, offset, count);
            Thread.Sleep(1);
            return count;
        }
    }

    /// ALSA's own "null" device, so this needs the library but no sound card.
    [Fact]
    public async Task AlsaTakesTheAudioAndStops()
    {
        using var output = new AlsaOutput();
        var audio = new Counter();
        Assert.Null(output.Start("null", audio));
        await Ui.UntilAsync(() => Interlocked.Read(ref audio.Samples) > 9_600, "ALSA to take audio");
        output.Stop();
        Assert.False(output.IsRunning);
        var after = Interlocked.Read(ref audio.Samples);
        await Task.Delay(50);
        Assert.Equal(after, Interlocked.Read(ref audio.Samples));
        string? why = null;
        output.Stopped += reason => why = reason;
        Assert.Null(output.Start("plughw:CARD=NoSuchCard,DEV=0", audio));
        await Ui.UntilAsync(() => why is not null, "the missing card to be reported");
        Assert.False(output.IsRunning);
        output.Devices();
    }

    [Fact]
    public void TheRadiosSoundCardIsTheOneBesideItsSerialPorts()
    {
        // As on a Raspberry Pi with the radio and another USB sound card.
        var sys = Path.Combine(_folder, "sys");
        void Card(int number, string id, string device)
        {
            var real = Directory.CreateDirectory(Path.Combine(sys, "devices", device, "sound", $"card{number}")).FullName;
            File.WriteAllText(Path.Combine(real, "id"), id + "\n");
            Directory.CreateSymbolicLink(Path.Combine(real, "device"), "../..");
            Directory.CreateDirectory(Path.Combine(sys, "class/sound"));
            Directory.CreateSymbolicLink(Path.Combine(sys, $"class/sound/card{number}"), real);
        }
        void Usb(string device, string vendor, string product)
        {
            var folder = Directory.CreateDirectory(Path.Combine(sys, "devices", device)).FullName;
            File.WriteAllText(Path.Combine(folder, "idVendor"), vendor + "\n");
            File.WriteAllText(Path.Combine(folder, "idProduct"), product + "\n");
        }
        Usb("usb1/1-1/1-1.3/1-1.3.1", "10c4", "ea70");
        Usb("usb1/1-1/1-1.3/1-1.3.2", "0d8c", "0016");
        Usb("usb1/1-1/1-1.4", "0d8c", "0014");
        Card(0, "Headphones", "platform/headphones");
        Card(1, "Device", "usb1/1-1/1-1.3/1-1.3.2/1-1.3.2:1.0");
        Card(2, "Device_1", "usb1/1-1/1-1.4/1-1.4:1.0");
        Assert.Equal(["Device"], RadioSoundCard.Find(sys));
        Assert.Empty(RadioSoundCard.Find(Path.Combine(_folder, "nothing")));

        // And whether the sound server's default output is that one. Not knowing counts as the radio.
        bool Elsewhere(string? sink) => SoundServer.IsNot(sink, ["Device"], sys);
        Assert.False(Elsewhere("id 48, type PipeWire:Interface:Node\n    alsa.card = \"1\"\n    alsa.card_name = \"USB Audio Device\"\n"));
        Assert.True(Elsewhere("    alsa.card = \"0\"\n    api.alsa.pcm.card = \"0\"\n"));
        Assert.True(Elsewhere("    alsa.card = \"2\"\n"));
        Assert.False(Elsewhere("    alsa.card = \"7\"\n"));
        Assert.False(Elsewhere("    api.alsa.pcm.card = \"0\"\n  * node.name = \"effect_output.something\"\n"));
        Assert.True(Elsewhere("    device.api = \"bluez5\"\n"));
        Assert.True(Elsewhere("  * node.name = \"auto_null\"\n"));
        Assert.False(Elsewhere(null));
        const string sinks = "Sink #1\n\tName: hdmi\n\tProperties:\n\t\talsa.card = \"0\"\n\nSink #2\n\tName: usb\n\tProperties:\n\t\talsa.card = \"1\"\n";
        Assert.True(Elsewhere(SoundServer.SinkNamed("hdmi", sinks)));
        Assert.False(Elsewhere(SoundServer.SinkNamed("usb", sinks)));
        Assert.False(Elsewhere(SoundServer.SinkNamed("us", sinks)));
    }
}
