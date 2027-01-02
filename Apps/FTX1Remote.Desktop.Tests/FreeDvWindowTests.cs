using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FTX1Remote.Desktop.Audio;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Digi;
using FTX1RemoteWindows.Services.FreeDv;
using FTX1RemoteWindows.Tests;
using FTX1RemoteWindows.Tests.RigRecording;
using NAudio.Wave;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// The FreeDV window: rade_c's off-air sample through it, and what it sends decoded again
/// from what the stand-in radio's computer was given. Only the fake radio is keyed, and
/// FreeDV Reporter is a stand-in.
public sealed class FreeDvWindowTests : IDisposable
{
    private const string KeyOn = "T currVFO 1", KeyOff = "T currVFO 0";
    private static readonly string Clip = Path.Combine(AppContext.BaseDirectory, "rade_offair_50s.wav");
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;
    private readonly FakeAudioStream _stream = new() { Left = 0.001f };
    private readonly TxRecorder _sent = new();
    private readonly SpeakingMicrophone _microphone = new();
    private readonly FakeOutput _output = new();

    public void Dispose()
    {
        _stream.Dispose();
        _sent.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    /// The clip's audio at 8 kHz, from one second to another.
    internal static float[] OffAir(double from, double to)
    {
        using var file = new WaveFileReader(Clip);
        var samples = new float[(int)(to * 8000)];
        var provider = file.ToSampleProvider();
        var read = 0;
        while (read < samples.Length && provider.Read(samples, read, samples.Length - read) is > 0 and var got)
        {
            read += got;
        }
        return samples[(int)(from * 8000)..read];
    }

    private static readonly Lazy<float[]> Speech = new(() =>
    {
        using var decoder = new RadeDecoder();
        return new DigiResampler(48_000).Convert(decoder.Process(OffAir(0, 8)).Speech, RadeDecoder.SpeechSampleRate);
    });

    /// Someone talking, at the real pace.
    private sealed class SpeakingMicrophone : IMicrophone
    {
        private Timer? _timer;
        public volatile bool IsRunning;
        public string? Failure;

        public void Start(Action<float[], int> onSamples, Action<string> onFailed)
        {
            if (Failure is not null)
            {
                throw new InvalidOperationException(Failure);
            }
            var (speech, at, clock) = (Speech.Value, 0, System.Diagnostics.Stopwatch.StartNew());
            IsRunning = true;
            _timer = new Timer(_ =>
            {
                lock (clock)
                {
                    for (; at < clock.ElapsedMilliseconds * 48 && at + 960 <= speech.Length && IsRunning; at += 960)
                    {
                        onSamples(speech[at..(at + 960)], 48_000);
                    }
                }
            }, null, 0, 20);
        }

        public void Stop()
        {
            IsRunning = false;
            _timer?.Dispose();
        }
    }

    private DesktopSettings Saved() => DesktopSettings.Load(Path.Combine(_folder, "settings.json"));

    private Task RunAsync(Func<MainWindow, FakeRigctld, Task> test, bool connect = true, Action<DesktopSettings>? prepare = null, int? txPort = null, bool closes = true) => Ui.RunAsync(async () =>
    {
        _ = Speech.Value;
        using var radio = new FakeRigctld();
        radio.Rig.FrontPanel("main usb");
        var settings = Saved();
        (settings.Host, settings.Callsign, settings.GridSquare) = ("127.0.0.1", "TE5T", "FN31pr");
        prepare?.Invoke(settings);
        var window = new MainWindow(settings, radio.Port, TimeSpan.FromMilliseconds(100), _output, _stream.Port, _microphone, txPort ?? _sent.Port, dataFolder: _folder);
        // Nobody's: a test that wants FreeDV Reporter brings its own.
        window.FreeDvReporter.Url = new Uri("ws://127.0.0.1:9/");
        window.Session.Options.PollIntervalMs = () => 50;
        window.Show();
        if (connect)
        {
            window.Click(window.Find<Button>("ConnectButton"));
            await Ui.UntilAsync(() => window.Audio.IsStreaming && window.Session.State.Mode == RigMode.Usb, "the audio");
            await window.Session.SetMainFrequencyAsync(14_236_000);
            window.Find<ToggleButton>("TransmitButton").IsChecked = true;
            await Ui.UntilAsync(() => window.Session.TransmitBlockReason(TransmitAction.PttOn) is null && !window.Session.State.Ptt, "the radio");
        }
        try
        {
            await test(window, radio);
        }
        finally
        {
            if (closes)
            {
                window.Close();
            }
            await Ui.UntilAsync(() => !window.IsVisible, "the window to close");
        }
        Assert.False(_microphone.IsRunning);
        Assert.False(radio.Since(0).Contains(KeyOn) && !radio.Since(0).Contains(KeyOff), "left keyed");
    });

    private static FreeDvWindow Open(MainWindow window)
    {
        window.ModesMenu().Items.OfType<MenuItem>().Single(i => (string?)i.Header == "FreeDV").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return window.FreeDvWindow!;
    }

    private static void Press(FreeDvWindow window, Key key, RawInputModifiers modifiers = RawInputModifiers.Control) =>
        window.KeyPress(key, modifiers, PhysicalKey.None, null);

    private static void SpaceDown(FreeDvWindow window) => window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    private static void SpaceUp(FreeDvWindow window) => window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");

    /// What was sent, received again.
    private static (IEnumerable<string?> Calls, double SpeechSeconds) Decode(float[] sent)
    {
        using var decoder = new RadeDecoder();
        var result = decoder.Process([.. new float[4000], .. sent, .. new float[8000]]);
        return ([.. result.EndsOfOver.Select(e => e.Callsign)], result.Speech.Length / 16_000.0);
    }

    [Fact]
    public Task PlaysAStationAndNamesIt() => RunAsync(async (window, _) =>
    {
        var free = Open(window);
        await Ui.UntilAsync(() => free.Sub.IsEnabled, "SUB");
        Assert.True(free.Main.IsChecked);
        Assert.Equal(Loc.S("freeDvWindow.noSignal"), free.Sync.Text);
        Assert.False(free.StatusMessage.IsVisible);
        free.Picture("freedv-empty");

        _stream.Signal = new DigiResampler(44_100).Convert(OffAir(5, 11.2), 8000);
        await Ui.UntilAsync(() => window.FreeDv.IsReceivingVoice, "the voice");
        // MAIN's own sound gives way to it; its Mute stays the operator's.
        Assert.True(window.Audio.Main.IsSilenced);
        Assert.False(window.Audio.Sub.IsSilenced || window.Audio.Main.IsMuted);
        window.Audio.Sub.IsMuted = true;
        await Ui.UntilAsync(() => _output.Level > 0.02f, "the voice's sound");
        Assert.Equal(Loc.S("freeDvWindow.receiving"), free.Sync.Text);
        Assert.Contains(Loc.F("freeDvWindow.rigAudioMuted", "MAIN"), free.Notes.Text);
        free.Picture("freedv-receiving");

        await Ui.UntilAsync(() => free.Heard.Count == 1, "the callsign");
        Assert.Equal(("VK5KVA", 14_236_000L, false), (free.Heard[0].Callsign, free.Heard[0].FrequencyHz!.Value, free.Heard[0].FromFile));
        free.Picture("freedv-heard");
        await Ui.UntilAsync(() => !window.Audio.Main.IsSilenced, "MAIN's own sound again");
        free.Close();
        Assert.False(window.FreeDv.IsRunning);
        Assert.Single(Open(window).Heard);
    });

    [Fact]
    public Task WhatItSendsDecodesWithTheCallsign() => RunAsync(async (window, radio) =>
    {
        var free = Open(window);
        Press(free, Key.T);
        await Ui.UntilAsync(() => radio.Since(0).Contains(KeyOn), "the key");
        await Ui.UntilAsync(() => free.MicMeter.Value > 0.3, "the microphone");
        Assert.True(window.Audio.Main.IsSilenced && window.Audio.Sub.IsSilenced);
        Assert.StartsWith("TX 0:0", free.Elapsed.Text);
        Assert.Equal(Loc.S("freeDvWindow.receive"), free.Transmit.Content);
        Assert.Contains(Loc.S("cwWindow.pausedWhileTransmitting"), free.Notes.Text);
        free.Picture("freedv-sending");

        // Nothing else transmits meanwhile, nor is the radio tuned away.
        window.Click(window.Find<Border>("PttButton"));
        Assert.False(window.Session.PttHeld);
        Assert.False(window.Find<Button>("TuneButton").IsEnabled);
        Assert.Equal(CwSendBlockKind.Transmitting, window.CwSender.BlockReason?.Kind);
        Assert.Equal(Loc.S("digiLink.alreadyTransmitting"), window.DigiSender.BlockReason);
        Assert.Equal(Loc.S("mainWindow.theRigIsTransmitting"), window.Session.TuneToFreeDv(7_177_000));

        await Task.Delay(3000);
        Press(free, Key.T);
        Assert.False(_microphone.IsRunning);
        await Ui.UntilAsync(() => !window.FreeDvSender.IsActive && radio.Since(0).Contains(KeyOff) && _sent.Ended == 1, "the end");
        var (calls, seconds) = Decode(_sent.Audio(0));
        Assert.Equal(["TE5T"], calls);
        Assert.True(seconds > 1.5, $"{seconds} s of speech");
        Assert.Null(window.FreeDvSender.Message);
        Assert.False(window.Audio.Main.IsSilenced);
        Assert.Equal(1, radio.Since(0).Count(l => l == KeyOn));
    });

    [Fact]
    public Task SpaceTalksWhileItIsHeld() => RunAsync(async (window, radio) =>
    {
        var free = Open(window);
        await Task.Delay(50);
        SpaceDown(free);
        SpaceDown(free);   // the keyboard's repeat
        await Ui.UntilAsync(() => radio.Since(0).Contains(KeyOn), "the key");
        await Task.Delay(500);
        SpaceUp(free);
        Assert.Equal(FreeDvSender.SenderState.Finishing, window.FreeDvSender.State);
        await Ui.UntilAsync(() => !window.FreeDvSender.IsActive && _sent.Ended == 1, "the end");
        Assert.Equal(["TE5T"], Decode(_sent.Audio(0)).Calls);

        // Stopped while it is held: the repeats don't start again.
        SpaceDown(free);
        await Ui.UntilAsync(() => radio.Since(0).Count(l => l == KeyOn) == 2, "the second key");
        window.Find<ToggleButton>("TransmitButton").IsChecked = false;
        await Ui.UntilAsync(() => !window.FreeDvSender.IsActive, "the stop");
        window.Find<ToggleButton>("TransmitButton").IsChecked = true;
        SpaceDown(free);
        Assert.False(window.FreeDvSender.IsActive);
        SpaceUp(free);

        // In the message it is a space.
        free.StatusMessage.IsVisible = true;
        free.UpdateLayout();
        free.StatusMessage.Focus();
        SpaceDown(free);
        Assert.False(window.FreeDvSender.IsActive);
        SpaceUp(free);
        // Enter leaves the box.
        free.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\n");
        Assert.False(free.StatusMessage.IsFocused);
    });

    [Theory]
    [InlineData("lock"), InlineData("disconnect"), InlineData("close"), InlineData("link"), InlineData("escape"), InlineData("sideband")]
    public Task EverythingEndsIt(string how) => RunAsync(async (window, radio) =>
    {
        var free = Open(window);
        Press(free, Key.T);
        await Ui.UntilAsync(() => radio.Since(0).Contains(KeyOn) && free.MicMeter.Value > 0.3, "the key");
        switch (how)
        {
            case "lock": window.Find<ToggleButton>("TransmitButton").IsChecked = false; break;
            case "disconnect": window.Click(window.Find<Button>("ConnectButton")); break;
            case "close": window.Close(); break;
            case "escape": Press(free, Key.Escape, RawInputModifiers.None); break;
            case "sideband": radio.Rig.FrontPanel("main lsb"); break;
            case "link":
                radio.RigSilent = true;
                await Ui.UntilAsync(() => window.Session.RigSilent, "the silence");
                break;
        }
        await Ui.UntilAsync(() => !window.FreeDvSender.IsActive && _sent.Ended == 1, "the end");
        Assert.False(_microphone.IsRunning);
        // After a lost link the unkey goes out once it is back.
        radio.RigSilent = false;
        await Ui.UntilAsync(() => radio.Since(0).Contains(KeyOff), "the unkey");
        if (how == "sideband")
        {
            Assert.Equal(Loc.F("freeDvLink.wrongMode", "LSB", "USB / DATA-U"), window.FreeDvSender.Message);
        }
        if (how == "link")
        {
            await Ui.UntilAsync(() => window.Session.IsConnected && !window.Session.RigSilent && !window.Session.State.Ptt, "the link, unkeyed");
            await Task.Delay(300);
            Assert.False(window.FreeDvSender.IsActive);
        }
        Assert.Equal(1, radio.Since(0).Count(l => l == KeyOn));
    }, closes: how != "close");

    [Fact]
    public Task ClosingItsWindowIsTheEndOfTheOver() => RunAsync(async (window, radio) =>
    {
        var free = Open(window);
        Press(free, Key.T);
        await Ui.UntilAsync(() => radio.Since(0).Contains(KeyOn), "the key");
        await Task.Delay(500);
        free.Close();
        await Ui.UntilAsync(() => !window.FreeDvSender.IsActive && radio.Since(0).Contains(KeyOff) && _sent.Ended == 1, "the end");
        Assert.Equal(["TE5T"], Decode(_sent.Audio(0)).Calls);
    });

    [Fact]
    public async Task RefusesWithoutSoundMicrophoneOrSideband()
    {
        int nobody;
        using (var port = new TcpListener(IPAddress.Loopback, 0))
        {
            port.Start();
            nobody = ((IPEndPoint)port.LocalEndpoint).Port;
        }
        await RunAsync(async (window, radio) =>
        {
            var free = Open(window);
            await Ui.UntilAsync(() => free.TransmitStatus.Text == Loc.F("digiLink.modSourceWarning", "SSB", "MIC"), "the MOD SOURCE warning");
            await window.Session.Client!.SetMenuItemAsync(1, 1, 13, "1");
            await free.CheckModSourceAsync();
            await Ui.UntilAsync(() => free.TransmitStatus.Text == Loc.F("freeDvWindow.sendsCallsign", "TE5T"), "its end");

            Press(free, Key.T);
            await Ui.UntilAsync(() => !window.FreeDvSender.IsActive, "the refusal");
            Assert.StartsWith(Loc.F("digiLink.audioLinkFailed", ""), window.FreeDvSender.Message);
            _microphone.Failure = "no microphone";
            Press(free, Key.T);
            Assert.Equal((false, "no microphone"), (window.FreeDvSender.IsActive, window.FreeDvSender.Message));

            await window.Session.SetMainFrequencyAsync(7_177_000);
            await Ui.UntilAsync(() => free.Notes.Text!.Contains(Loc.F("freeDvWindow.useLSB", "MAIN", "USB")), "the note about the sideband");
            Press(free, Key.T);
            Assert.Equal(Loc.F("freeDvLink.wrongMode", "USB", "LSB"), window.FreeDvSender.Message);
            await Ui.UntilAsync(() => free.TransmitStatus.Text == window.FreeDvSender.Message, "why not");
            free.Picture("freedv-refused");
            Assert.DoesNotContain(KeyOn, radio.Since(0));
        }, txPort: nobody);
    }

    [Fact]
    public Task FreeDvReporterListsAndTunes() => RunAsync(async (window, radio) =>
    {
        await using var site = await StandInReporter.StartAsync();
        window.FreeDvReporter.Url = site.Url;
        var free = Open(window);
        Assert.Equal(FreeDvReporter.ConnectionStatus.Off, window.FreeDvReporter.Status);
        free.Report.IsChecked = true;
        await Ui.UntilAsync(() => free.Stations.Children.Count == 1, "the station");
        Assert.Contains("\"callsign\":\"TE5T\"", site.Frames()[0]);
        Assert.Contains(OperatingSystem.IsWindows() ? "\"Windows\"" : "\"Linux\"", site.Frames()[0]);
        await Ui.UntilAsync(() => site.Frames().Contains(FreeDvReporterProtocol.FrequencyChange(14_236_000)), "our frequency");

        await site.SendAsync("""42["freq_change",{"sid":"a","callsign":"W1AW","freq":7177000}]""");
        await site.SendAsync("""42["tx_report",{"sid":"a","callsign":"W1AW","mode":"RADEV1","transmitting":true}]""");
        await site.SendAsync("""42["message_update",{"sid":"a","callsign":"W1AW","message":"calling CQ"}]""");
        await Ui.UntilAsync(() => window.FreeDvReporter.Stations is [{ FrequencyHz: 7_177_000, Transmitting: true, Message: "calling CQ" }], "its news");
        free.Click(free.StationsTab);
        await Task.Delay(50);
        Assert.True(Saved().FreeDv is { ShowReporterList: true, ReporterEnabled: true });
        free.Picture("freedv-reporter");

        var row = free.Stations.Children[0];
        free.Click(row);
        free.Click(row);
        await Ui.UntilAsync(() => window.Session.State is { FrequencyHz: 7_177_000, Mode: RigMode.Lsb }, "MAIN there");
        await Ui.UntilAsync(() => site.Frames().Contains(FreeDvReporterProtocol.FrequencyChange(7_177_000)), "our new frequency");

        free.StatusMessage.Focus();
        free.KeyTextInput("hello all");
        free.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\n");
        await Ui.UntilAsync(() => site.Frames().Contains(FreeDvReporterProtocol.Message("hello all")), "the message");

        Press(free, Key.T);
        await Ui.UntilAsync(() => site.Frames().Contains(FreeDvReporterProtocol.TransmitReport(true)), "TX there");
        // Not while transmitting. The note about the pause moves the list, which must not
        // happen between the two clicks.
        await Ui.UntilAsync(() => free.Notes.IsEffectivelyVisible && free.Notes.Text?.Length > 0, "a note");
        free.UpdateLayout();
        free.Click(row);
        free.Click(row);
        await Ui.UntilAsync(() => free.Notes.Text!.Contains(Loc.S("mainWindow.theRigIsTransmitting")), "why not");
        Press(free, Key.T);
        await Ui.UntilAsync(() => !window.FreeDvSender.IsActive, "the end");
        free.Close();
        Assert.Equal(FreeDvReporter.ConnectionStatus.Off, window.FreeDvReporter.Status);
        await Ui.UntilAsync(() => site.Closed, "the goodbye");
    });

    [Fact]
    public Task DecodesARecording() => RunAsync(async (window, _) =>
    {
        var free = Open(window);
        // To the first station's end.
        var path = Path.Combine(_folder, "net.wav");
        using (var file = new WaveFileWriter(path, new WaveFormat(8000, 16, 1)))
        {
            var samples = OffAir(0, 11.2);
            file.WriteSamples(samples, 0, samples.Length);
        }
        free.PickFile = () => Task.FromResult<string?>(path);
        free.Click(free.Open);
        await Ui.UntilAsync(() => free.ShowRecordings.IsVisible && free.Heard.Count == 1, "the callsign");
        Assert.Equal(("VK5KVA", true), (free.Heard[0].Callsign, free.Heard[0].FromFile));
        var saved = window.FreeDv.LastDecodedFile!;
        Assert.Equal(Path.Combine(_folder, "recordings"), Path.GetDirectoryName(saved));
        using (var reader = new WaveFileReader(saved))
        {
            Assert.InRange(reader.TotalTime.TotalSeconds, 6, 11.2);
        }
        free.UpdateLayout();
        free.Picture("freedv-file");
        free.Click(free.ShowRecordings);
        Assert.NotNull(window.RecordingsWindow);

        free.PickFile = () => Task.FromResult<string?>(Path.Combine(_folder, "none.wav"));
        free.Click(free.Open);
        await Ui.UntilAsync(() => free.Notes.Text!.Contains("none.wav"), "the error");
        free.Click(free.Clear);
        Assert.Empty(free.Heard);

        free.Mute.IsChecked = true;
        free.Volume.Value = 0.5;
        free.Level.Value = -6;
        free.Click(free.Sub);
        Assert.True(Saved().FreeDv is { Muted: true, Volume: 0.5, TxLevelDb: -6, Channel: CwAudioChannel.Main });   // SUB has no sound
        Assert.Equal(-6, window.FreeDvSender.LevelDb);
    }, connect: false);

    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("es"), InlineData("it"), InlineData("fr")]
    public Task FitsAtItsSmallest(string language) => RunAsync(async (window, _) =>
    {
        var before = (CultureInfo.CurrentUICulture, CultureInfo.DefaultThreadCurrentUICulture);
        CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo(language);
        try
        {
            var free = Open(window);
            await Task.Delay(150);
            free.Picture("freedv-" + language);
            (free.Width, free.Height) = (free.MinWidth, free.MinHeight);
            await Task.Delay(150);
            free.UpdateLayout();
            foreach (var control in free.GetVisualDescendants().OfType<Control>()
                .Where(c => c is Button or ToggleButton or Slider or CheckBox or TextBox && c.TemplatedParent is null && c.IsEffectivelyVisible))
            {
                var right = control.TranslatePoint(new(control.Bounds.Width, control.Bounds.Height), free)!.Value;
                Assert.True(right.X <= free.Width && right.Y <= free.Height, $"{language}: {control} ends at {right}");
            }
            free.Picture("freedv-small-" + language);
            var list = free.Stations.GetVisualAncestors().OfType<ScrollViewer>().First();
            Assert.True(list.Bounds.Height > 50, $"room for the list: {list.Bounds.Height}");
        }
        finally
        {
            (CultureInfo.CurrentUICulture, CultureInfo.DefaultThreadCurrentUICulture) = before;
        }
        // Without a callsign FreeDV Reporter isn't asked for, but all of its controls are there.
    }, connect: false, prepare: settings =>
    {
        settings.Callsign = "";
        (settings.FreeDv.ReporterEnabled, settings.FreeDv.ShowReporterList) = (true, true);
    });

    [Fact]
    public void TheVoiceIsMixedOverTheRadio()
    {
        using var speech = new SpeechInput(48_000, () => null);
        var stereo = new float[9600];
        speech.Push(Enumerable.Repeat(0.5f, 3200).ToArray());
        speech.AddTo(stereo);
        Assert.All(stereo, s => Assert.Equal(0, s));   // waits for a little more
        speech.Volume = 0.5f;
        speech.Push(Enumerable.Repeat(0.5f, 8000).ToArray());
        speech.AddTo(stereo);
        Assert.InRange(stereo[^1], 0.24f, 0.26f);
        Assert.Equal(stereo[^1], stereo[^2]);
        speech.IsSilenced = true;
        Array.Clear(stereo);
        speech.AddTo(stereo);
        Assert.All(stereo, s => Assert.Equal(0, s));
    }
}
