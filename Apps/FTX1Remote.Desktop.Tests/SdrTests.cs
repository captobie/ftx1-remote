using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Digi;
using FTX1RemoteWindows.Services.DxCluster;
using FTX1RemoteWindows.Services.Ft8;
using FTX1RemoteWindows.Tests;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// The SDR window against a stand-in KiwiSDR, with the stand-in radio.
public sealed class SdrTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;
    private readonly FakeAudioStream _stream = new() { Left = 0.9f, Right = 0.9f };
    private readonly FakeOutput _output = new();

    public void Dispose()
    {
        _stream.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private string SettingsPath => Path.Combine(_folder, "settings.json");

    private Task RunAsync(Func<MainWindow, StandInKiwi, FakeRigctld, Task> test, bool radio = true, Action<DesktopSettings, StandInKiwi>? prepare = null) => Ui.RunAsync(async () =>
    {
        await using var kiwi = await StandInKiwi.StartAsync();
        using var rig = new FakeRigctld();
        rig.Rig.FrontPanel("main usb");
        var settings = DesktopSettings.Load(SettingsPath);
        settings.Host = "127.0.0.1";
        settings.MainAudio.Volume = settings.SubAudio.Volume = 1;
        settings.Sdr.Host = kiwi.Host;
        settings.Sdr.Volume = 1;
        prepare?.Invoke(settings, kiwi);
        var window = new MainWindow(settings, rig.Port, output: _output, audioPort: _stream.Port, dataFolder: _folder);
        window.Session.Options.PollIntervalMs = () => 50;
        window.Show();
        if (radio)
        {
            window.Click(window.Find<Button>("ConnectButton"));
            await Ui.UntilAsync(() => window.Audio.IsStreaming && window.Session.State.Mode is not null, "the radio");
        }
        try
        {
            await test(window, kiwi, rig);
        }
        finally
        {
            window.Close();
            await Ui.UntilAsync(() => !window.IsVisible, "the window to close");
            Assert.Null(window.SdrWindow);
            await Ui.UntilAsync(() => kiwi.Open == 0, "the Kiwi's channel to be given back");
        }
    });

    private static SdrWindow Open(MainWindow window)
    {
        window.Click(window.Find<Button>("SdrButton"));
        return window.SdrWindow!;
    }

    private static async Task<SdrWindow> OpenConnectedAsync(MainWindow window)
    {
        var sdr = Open(window);
        sdr.Click(sdr.Connect);
        await Ui.UntilAsync(() => sdr.Waterfall.HasPicture && window.Sdr.RangeDbm is not null, "the waterfall; " + sdr.Status.Text);
        await Task.Delay(100);   // its first view
        return sdr;
    }

    private static string Tune(int hz, string mode = "usb", int low = 300, int high = 2700) =>
        $"SET mod={mode} low_cut={low} high_cut={high} freq={(hz / 1000.0).ToString("F3", CultureInfo.InvariantCulture)}";

    /// Of a mouse on the waterfall, at a frequency.
    private static Point At(SdrWindow sdr, double hz) => sdr.Waterfall.TranslatePoint(new Point(sdr.Waterfall.XOf(hz)!.Value, 60), sdr)!.Value;

    private static void Drag(SdrWindow sdr, Point from, double across)
    {
        sdr.MouseMove(from);
        sdr.MouseDown(from, MouseButton.Left);
        sdr.MouseMove(from + new Point(across / 2, 0), RawInputModifiers.LeftMouseButton);
        sdr.MouseMove(from + new Point(across, 0), RawInputModifiers.LeftMouseButton);
        sdr.MouseUp(from + new Point(across, 0), MouseButton.Left);
    }

    [Fact]
    public Task IsHeardInsteadOfTheReceiverItFollows() => RunAsync(async (window, kiwi, rig) =>
    {
        await Ui.UntilAsync(() => _output.Level > 0.7, "the radio's sound");
        var sdr = Open(window);
        Assert.Equal(Loc.S("localSdr.status.disconnected"), sdr.Status.Text);
        sdr.Picture("sdr-idle");
        await Task.Delay(200);
        Assert.Equal(0, kiwi.SoundStreams);   // not by itself

        sdr.Click(sdr.Connect);
        await Ui.UntilAsync(() => window.Sdr.State == LocalSdrModel.ConnectionState.Connected, "the Kiwi; " + sdr.Status.Text);
        var hz = (int)window.Session.State.FrequencyHz;
        await Ui.UntilAsync(() => kiwi.Tuned is not null, "its tuning");
        Assert.Equal(Tune(hz), kiwi.Tuned);   // where the radio is, from the start
        Assert.Contains("SET ident_user=TE5T", kiwi.Sound);
        await Ui.UntilAsync(() => _output.Level is > 0.2f and < 0.4f, "the SDR alone");
        Assert.Equal(Loc.F("desktopSdr.radioQuiet", "MAIN"), sdr.Note.Text);
        Assert.False(window.Audio.Sub.IsSilenced);
        await Ui.UntilAsync(() => sdr.SUnits.Text == "S9+6" && sdr.Dbm.Text == "-67 dBm", "the meter");
        await Ui.UntilAsync(() => sdr.Waterfall.HasPicture && window.Sdr.RangeDbm is not null, "the waterfall");
        kiwi.CarrierHz = hz + 1_000;
        await Task.Delay(900);
        sdr.Picture("sdr");

        // Its Mute brings the radio back; the radio's own Mute button never moved.
        sdr.Click(sdr.Mute);
        await Ui.UntilAsync(() => _output.Level > 0.7, "the radio again");
        Assert.Equal("", sdr.Note.Text);
        Assert.False(DesktopSettings.Load(SettingsPath).MainAudio.Muted);
        sdr.Click(sdr.Mute);
        await Ui.UntilAsync(() => _output.Level is > 0.2f and < 0.4f, "the SDR again");

        // It follows SUB once told to.
        sdr.FollowSide.SelectedIndex = (int)SdrFollowSide.Sub;
        await Ui.UntilAsync(() => window.Audio.Sub.IsSilenced && !window.Audio.Main.IsSilenced, "SUB");
        sdr.FollowSide.SelectedIndex = (int)SdrFollowSide.Main;
        await Ui.UntilAsync(() => window.Audio.Main.IsSilenced && !window.Audio.Sub.IsSilenced, "MAIN");

        // While the radio transmits neither is heard, and the picture stands still.
        rig.Rig.FrontPanel("key");
        await Ui.UntilAsync(() => _output.Level < 0.05, "silence");
        await Task.Delay(100);
        var still = window.Sdr.Bitmap!.Pixels.ToArray();
        await Task.Delay(200);
        Assert.Equal(still, window.Sdr.Bitmap.Pixels);
        rig.Rig.FrontPanel("unkey");
        await Ui.UntilAsync(() => _output.Level > 0.2f && !window.Sdr.Bitmap.Pixels.SequenceEqual(still), "the sound and the picture");

        sdr.Close();
        await Ui.UntilAsync(() => _output.Level > 0.7 && kiwi.Open == 0, "the radio's sound");
        Assert.True(_output.IsRunning);
    }, prepare: (settings, _) => settings.Callsign = "te5t");

    [Fact]
    public Task FollowsTheRadioAndTunesIt() => RunAsync(async (window, kiwi, rig) =>
    {
        var sdr = await OpenConnectedAsync(window);
        rig.Rig.FrontPanel("main cw");
        await Ui.UntilAsync(() => kiwi.Tuned!.StartsWith("SET mod=cw") && sdr.Modes[KiwiSdrMode.Cw].IsChecked == true, "CW");
        await window.Session.SetMainFrequencyAsync(7_030_000);
        await Ui.UntilAsync(() => sdr.Frequency.Text == "7.030.000" && sdr.KHz.Text == "7030", "the frequency");

        // And the other way round.
        sdr.Click(sdr.Modes[KiwiSdrMode.Lsb]);
        sdr.KHz.Focus();
        sdr.KHz.Text = "7100,5";
        sdr.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Ui.UntilAsync(() => window.Session.State is { FrequencyHz: 7_100_500, Mode: RigMode.Lsb }, "the radio");
        await Ui.UntilAsync(() => kiwi.Tuned == Tune(7_100_500, "lsb", -2700, -300), "the Kiwi; " + kiwi.Tuned);
        Assert.True(sdr.Modes[KiwiSdrMode.Lsb].IsChecked == true && sdr.Modes[KiwiSdrMode.Cw].IsChecked == false);

        // A radio on a memory channel takes no frequency: said, and the SDR goes alone.
        rig.Rig.FrontPanel("main memory");
        await Ui.UntilAsync(() => window.Session.State.InMemoryMode, "the channel");
        await Task.Delay(600);
        var on = window.Session.State.FrequencyHz;
        sdr.KHz.Focus();
        sdr.KHz.Text = "9500";
        sdr.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Ui.UntilAsync(() => sdr.Note.Text!.Contains(Loc.S("localSdr.rigLink.refused.memory")), "why not");
        await Ui.UntilAsync(() => kiwi.Tuned!.Contains("freq=9500.000"), "the Kiwi");
        Assert.Equal(on, window.Session.State.FrequencyHz);

        // Neither, with both switched off.
        (sdr.FollowRig.IsChecked, sdr.TuneRig.IsChecked) = (false, false);
        Assert.False(sdr.FollowWidth.IsEnabled);
        sdr.Click(sdr.Modes[KiwiSdrMode.Am]);
        await Task.Delay(600);
        Assert.Equal((9_500_000, KiwiSdrMode.Am), (window.Sdr.FrequencyHz, window.Sdr.Mode));
        await Ui.UntilAsync(() => DesktopSettings.Load(SettingsPath).Sdr is { FollowRig: false, TuneRig: false, Mode: "am", FrequencyHz: 9_500_000 }, "the settings");
    });

    [Fact]
    public Task TheWaterfallIsWorkedWithTheMouse() => RunAsync(async (window, kiwi, _) =>
    {
        var sdr = await OpenConnectedAsync(window);
        var model = window.Sdr;
        Assert.Equal(14_074_000, model.FrequencyHz);
        // A click tunes, to the mode's step.
        sdr.MouseMove(At(sdr, 14_090_030));
        sdr.MouseDown(At(sdr, 14_090_030), MouseButton.Left);
        sdr.MouseUp(At(sdr, 14_090_030), MouseButton.Left);
        Assert.InRange(model.FrequencyHz, 14_089_900, 14_090_200);
        Assert.Equal(0, model.FrequencyHz % KiwiSdrMode.Usb.WaterfallStepHz());
        // The wheel goes on from there.
        var before = model.FrequencyHz;
        sdr.MouseWheel(At(sdr, 14_060_000), new Vector(0, 2));
        Assert.Equal(before + 2 * KiwiSdrMode.Usb.WaterfallStepHz(), model.FrequencyHz);
        sdr.MouseWheel(At(sdr, 14_060_000), new Vector(0, -2));
        Assert.Equal(before, model.FrequencyHz);

        // A drag moves the view and nothing else, and the rows follow.
        var start = model.View!.Value.Start;
        var spot = sdr.Waterfall.XOf(14_060_000)!.Value;
        Drag(sdr, At(sdr, 14_060_000), 120);
        Assert.InRange(sdr.Waterfall.XOf(14_060_000)!.Value, spot + 118, spot + 122);
        Assert.True(model.View!.Value.Start < start && model.FrequencyHz == before);
        sdr.Picture("sdr-panned");
        await Ui.UntilAsync(() => model.PicturePosition!.Value.Start == model.View!.Value.Start, "the rows");

        // Zoomed in, the passband can be taken hold of.
        while (model.Geometry.SpanHz(model.View!.Value.Zoom) > 30_000)
        {
            sdr.Click(sdr.ZoomIn);
        }
        await Ui.UntilAsync(() => model.PicturePosition!.Value.Zoom == model.View!.Value.Zoom, "the zoom");
        await Task.Delay(50);
        var (low, high) = model.PassbandHz;
        Drag(sdr, At(sdr, high), sdr.Waterfall.XOf(high + 1_000)!.Value - sdr.Waterfall.XOf(high)!.Value);
        Assert.InRange(model.Passband.High, 3_650, 3_750);
        Assert.Equal(300, model.Passband.Low);
        Assert.True(sdr.ResetPassband.IsEnabled);
        await Ui.UntilAsync(() => kiwi.Tuned!.Contains($"high_cut={model.Passband.High} "), "the Kiwi's passband");
        Drag(sdr, At(sdr, (low + high) / 2), sdr.Waterfall.XOf(14_002_000)!.Value - sdr.Waterfall.XOf(14_000_000)!.Value);
        Assert.InRange(model.FrequencyHz, before + 1_900, before + 2_100);
        sdr.Picture("sdr-passband");
        sdr.Click(sdr.ResetPassband);
        Assert.Equal(2_700, model.Passband.High);
        Assert.False(sdr.ResetPassband.IsEnabled);
    }, prepare: (settings, _) => settings.Sdr.FrequencyHz = 14_074_000, radio: false);

    [Fact]
    public Task WorksWithoutTheRadio() => RunAsync(async (window, kiwi, rig) =>
    {
        Assert.False(_output.IsRunning);
        var sdr = await OpenConnectedAsync(window);
        await Ui.UntilAsync(() => _output.Level is > 0.2f and < 0.4f, "the SDR's sound");
        Assert.Equal("", sdr.Note.Text);

        // The radio's sound comes and goes under it.
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => window.Audio.IsStreaming, "the radio");
        await Ui.UntilAsync(() => window.Audio.Main.IsSilenced && _output.Level < 0.4, "the SDR in its place");
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => !window.Audio.IsRunning, "the radio's end");
        await Task.Delay(300);
        Assert.True(_output.IsRunning && _output.Level > 0.2);

        // A loudspeaker unplugged is said and looked for.
        _output.Refuses = "No such device";
        _output.Unplug();
        await Ui.UntilAsync(() => sdr.Note.Text!.Contains("No such device"), "why it is quiet");
        sdr.Picture("sdr-no-output");
        _output.Refuses = null;
        await Ui.UntilAsync(() => _output.Level > 0.2 && sdr.Note.Text == "", "the sound again");

        // The Kiwi goes: said, and no new try by itself.
        kiwi.Drop();
        await Ui.UntilAsync(() => window.Sdr.State == LocalSdrModel.ConnectionState.Failed, "the loss");
        Assert.NotEqual("", sdr.Status.Text);
        Assert.Equal(Loc.S("common.connect"), sdr.Connect.Content);
        Assert.False(_output.IsRunning);
        Assert.Equal("S–", sdr.SUnits.Text);
        await Task.Delay(300);
        Assert.Equal(1, kiwi.SoundStreams);
        sdr.Click(sdr.Connect);
        await Ui.UntilAsync(() => _output.Level > 0.2, "the next try");
        sdr.Click(sdr.Connect);
        Assert.False(_output.IsRunning);
    }, radio: false);

    [Fact]
    public Task TheAddressAndPasswordAreInSettings() => RunAsync(async (window, kiwi, _) =>
    {
        kiwi.Password = "secret";
        var sdr = Open(window);
        Assert.Equal(Loc.S("desktopSdr.noHost"), sdr.Status.Text);
        Assert.False(sdr.Connect.IsEnabled);
        sdr.Click(sdr.OpenSettings);
        var settings = window.SettingsWindow!;
        await Ui.UntilAsync(() => settings.KiwiHost.IsFocused, "the field");
        await Task.Delay(50);
        settings.Picture("sdr-settings");

        settings.KiwiHost.Text = "not a host";
        settings.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.True(settings.KiwiError.IsVisible);
        Assert.Equal("", settings.KiwiHost.Text);
        settings.KiwiHost.Text = $"http://{kiwi.Host}/";
        settings.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.False(settings.KiwiError.IsVisible);
        Assert.Equal(kiwi.Host, settings.KiwiHost.Text);
        Assert.True(sdr.Connect.IsEnabled);

        Assert.False(sdr.Receiver.IsVisible);

        settings.RtlHost.Text = "not a host";
        settings.DxCluster.Text = "node:port";
        settings.PollInterval.Focus();
        settings.RtlHost.Focus();
        settings.DxCluster.Focus();
        settings.KiwiHost.Focus();
        Assert.True(settings.RtlError.IsVisible && settings.DxClusterError.IsVisible);
        settings.RtlHost.Text = "raspberrypi";
        settings.RtlHost.Focus();
        settings.DxCluster.Text = "node:7300";
        settings.DxCluster.Focus();
        settings.RtlPpm.Value = -12;
        settings.KiwiHost.Focus();
        Assert.False(settings.RtlError.IsVisible || settings.DxClusterError.IsVisible);
        Assert.True(sdr.Receiver.IsVisible);
        Assert.Equal(-12, window.Sdr.RtlPpm);
        Assert.True(DesktopSettings.Load(SettingsPath).Sdr is { RtlHost: "raspberrypi", RtlPpm: -12, DxClusterHost: "node:7300" });
        settings.Picture("sdr-settings-set");
        // One switch in two places.
        sdr.PauseWaterfall.IsChecked = false;
        Assert.False(settings.PauseWaterfall.IsChecked);
        settings.PauseWaterfall.IsChecked = true;
        Assert.True(sdr.PauseWaterfall.IsChecked);

        sdr.Click(sdr.Connect);
        await Ui.UntilAsync(() => sdr.Status.Text == Loc.S("desktopSdr.badPassword"), "the refusal; " + sdr.Status.Text);
        settings.KiwiPassword.Text = "secret";
        settings.Close();
        var file = Path.Combine(_folder, "kiwi-password");
        Assert.Equal("secret", File.ReadAllText(file));
        Assert.DoesNotContain("secret", File.ReadAllText(SettingsPath));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        }
        kiwi.Full = true;
        sdr.Click(sdr.Connect);
        await Ui.UntilAsync(() => sdr.Status.Text == Loc.S("localSdr.error.busy"), "no room");
        kiwi.Full = false;
        sdr.Click(sdr.Connect);
        await Ui.UntilAsync(() => window.Sdr.State == LocalSdrModel.ConnectionState.Connected, "the Kiwi; " + sdr.Status.Text);
    }, radio: false, prepare: (settings, _) => settings.Sdr.Host = "");

    private static string TextOf(SdrBandBar bar) => string.Join("|", bar.Items.OfType<BandBarText>().Select(t => t.Text));

    private static void ClickTag(SdrWindow sdr, SdrTagStrip strip, string text)
    {
        var box = strip.Tags.Single(t => t.Text == text).Box!.Value;
        var at = strip.TranslatePoint(new Point(box.X + box.Width / 2, box.Y + box.Height / 2), sdr)!.Value;
        sdr.MouseMove(at);
        sdr.MouseDown(at, MouseButton.Left);
        sdr.MouseUp(at, MouseButton.Left);
    }

    [Fact]
    public Task TheBandsAndTheKiwisStationsAreOverThePicture() => RunAsync(async (window, kiwi, _) =>
    {
        // Their mode and type are in "fl": USB and AM.
        kiwi.Labels = """,{"g":1,"f":14100.000,"lo":0,"hi":0,"o":0,"fl":65202,"i":"FAX%20NZL","n":"ZKLF"},{"g":2,"f":14040.000,"lo":0,"hi":0,"o":0,"fl":65104,"i":"TIME","n":""}""";
        var sdr = await OpenConnectedAsync(window);
        var view = sdr.View;
        Assert.Contains("20m", TextOf(view.BandBar));
        while (window.Sdr.Geometry.SpanHz(window.Sdr.View!.Value.Zoom) > 300_000)
        {
            sdr.Click(sdr.ZoomIn);
        }
        await Ui.UntilAsync(() => TextOf(view.BandBar).Contains("FT8"), "the plan; " + TextOf(view.BandBar));
        await Ui.UntilAsync(() => view.Labels.Tags.Count == 2, "the labels");
        await Task.Delay(300);
        sdr.Picture("sdr-labels");
        Assert.StartsWith("SET MARKER db=0 min=", kiwi.View.Last(c => c.StartsWith("SET MARKER")));
        ClickTag(sdr, view.Labels, "FAX NZL");
        Assert.Equal((14_100_000, KiwiSdrMode.Usb), (window.Sdr.FrequencyHz, window.Sdr.Mode));
        ClickTag(sdr, view.Labels, "TIME");
        Assert.Equal((14_040_000, KiwiSdrMode.Am), (window.Sdr.FrequencyHz, window.Sdr.Mode));

        var height = sdr.Waterfall.Bounds.Height;
        sdr.Click(sdr.DxLabels);
        sdr.UpdateLayout();
        Assert.True(!view.Labels.IsVisible && sdr.Waterfall.Bounds.Height > height);
        await Ui.UntilAsync(() => !DesktopSettings.Load(SettingsPath).Sdr.DxLabels, "the settings");
        var asked = kiwi.View.Count(c => c.StartsWith("SET MARKER"));
        sdr.Click(sdr.ZoomOut);
        await Task.Delay(600);
        Assert.Equal(asked, kiwi.View.Count(c => c.StartsWith("SET MARKER")));
        sdr.Click(sdr.DxLabels);
        await Ui.UntilAsync(() => view.Labels.IsVisible && view.Labels.Tags.Count == 2, "the labels again");
    }, prepare: (settings, _) => settings.Sdr.FrequencyHz = 14_074_000, radio: false);

    [Fact]
    public Task SpotsComeFromTheCluster()
    {
        var cluster = new StandInCluster();
        return RunAsync(async (window, kiwi, _) =>
        {
            using var node = cluster;
            var sdr = await OpenConnectedAsync(window);
            Assert.False(sdr.ShowsSpots.IsChecked);
            sdr.Click(sdr.ShowsSpots);
            Assert.Equal(Loc.S("localSdr.spots.needsCallsign"), sdr.SpotsText.Text);
            Assert.Equal(0, cluster.Clients);
            var settings = window.OpenSettings();
            settings.Callsign.Text = "te5t";
            settings.Close();
            await Ui.UntilAsync(() => cluster.Logins.Count == 1, "the login");
            Assert.Equal("TE5T", cluster.Logins[0]);
            await Ui.UntilAsync(() => sdr.SpotsText.Text!.Contains(Loc.S("localSdr.spots.waiting")) || sdr.Spots.Status == DxSpotStore.State.Connected, "the node");
            cluster.Spot(14_025, "JA1XYZ", "CW 599");
            cluster.Spot(14_077, "VK2ABC", "FT8");
            cluster.Spot(7_025, "ZL2AB", "CW");
            await Ui.UntilAsync(() => sdr.View.Spots.Tags.Count == 2, "the spots; " + sdr.SpotsText.Text);
            await Task.Delay(100);
            sdr.Picture("sdr-spots");
            Assert.Equal(2, sdr.Waterfall.Marks.Count);
            ClickTag(sdr, sdr.View.Spots, "JA1XYZ");
            Assert.Equal((14_025_000, KiwiSdrMode.Cw), (window.Sdr.FrequencyHz, window.Sdr.Mode));
            // The dial of the digital mode.
            ClickTag(sdr, sdr.View.Spots, "VK2ABC");
            Assert.Equal((14_074_000, KiwiSdrMode.Usb), (window.Sdr.FrequencyHz, window.Sdr.Mode));

            sdr.Click(sdr.ShowsSpots);
            await Ui.UntilAsync(() => cluster.Clients == 0 && !sdr.View.Spots.IsVisible && sdr.SpotsText.Text == "", "its end");
            Assert.Empty(sdr.Waterfall.Marks);
            sdr.Click(sdr.ShowsSpots);
            await Ui.UntilAsync(() => cluster.Logins.Count == 2, "the next login");
            sdr.Close();
            await Ui.UntilAsync(() => cluster.Clients == 0, "its end with the window");
        }, prepare: (settings, _) => (settings.Sdr.FrequencyHz, settings.Sdr.DxClusterHost) = (14_050_000, cluster.Host), radio: false);
    }

    [Fact]
    public Task TheReceiverIsSetAndRecorded() => RunAsync(async (window, kiwi, _) =>
    {
        var sdr = Open(window);
        Assert.False(sdr.Record.IsEnabled || sdr.Receiver.IsVisible);
        sdr.Click(sdr.Connect);
        await Ui.UntilAsync(() => sdr.Record.IsEnabled, "the Kiwi");
        sdr.Click(sdr.ReceiverButton);
        var panel = sdr.ReceiverPanel;
        await Ui.UntilAsync(() => panel.IsEffectivelyVisible && panel.Bounds.Height > 100, "the panel");
        sdr.Picture("sdr-receiver");
        Assert.True(panel.Kiwi.IsVisible && !panel.Rtl.IsVisible && !panel.Gain.IsEffectivelyVisible);
        panel.Agc.IsChecked = false;
        Assert.True(panel.Gain.IsEffectivelyVisible && !panel.Threshold.IsEffectivelyVisible);
        panel.Gain.Value = 70;
        panel.Blanker.SelectedIndex = (int)KiwiNoiseBlanker.Wild;
        panel.WildThreshold.Value = 1.5;
        panel.Filter.SelectedIndex = (int)KiwiNoiseFilter.Lms;
        Assert.True(panel.Denoise.IsChecked == true && panel.Denoise.IsEffectivelyVisible);
        await Ui.UntilAsync(() => kiwi.Sound.Any(c => c.StartsWith("SET agc=0") && c.EndsWith("manGain=70")), "the gain");
        await Ui.UntilAsync(() => kiwi.Sound.Contains("SET nb type=0 param=0 pval=1.5") && kiwi.Sound.Contains("SET nr algo=2"), "the filters");
        await Task.Delay(300);
        sdr.Picture("sdr-receiver-set");
        sdr.ReceiverButton.Flyout!.Hide();
        await Ui.UntilAsync(() => DesktopSettings.Load(SettingsPath).Sdr.Receiver is { Agc: false, ManualGain: 70, WildThreshold: 1.5, NoiseFilter: KiwiNoiseFilter.Lms }, "the settings");

        sdr.Click(sdr.Mute);   // it records all the same
        sdr.Click(sdr.Record);
        await Ui.UntilAsync(() => ((string)sdr.Record.Content!).EndsWith("0:01"), "the clock");
        sdr.Picture("sdr-recording");
        sdr.Click(sdr.ShowRecordings);
        var recordings = window.RecordingsWindow!;
        await Ui.UntilAsync(() => recordings.Shown.Count == 1, "the recording");
        Assert.False(recordings.DeleteAll.IsEnabled);
        sdr.Click(sdr.Record);
        Assert.Equal(Loc.S("localSdr.record"), sdr.Record.Content);
        var path = Directory.GetFiles(Path.Combine(_folder, "recordings")).Single();
        Assert.Contains("KiwiSDR", path);
        Assert.Contains(Path.GetFileNameWithoutExtension(path), sdr.Note.Text);
        using (var reader = new NAudio.Wave.WaveFileReader(path))
        {
            Assert.InRange(reader.TotalTime.TotalSeconds, 0.7, 3);
            var peak = 0f;
            while (reader.ReadNextSampleFrame() is { } frame)
            {
                peak = Math.Max(peak, frame[0]);
            }
            Assert.InRange(peak, 0.28f, 0.32f);
        }
        await Ui.UntilAsync(() => recordings.DeleteAll.IsEnabled, "it to be finished");
    }, radio: false);

    [Fact]
    public Task AnRtlSdrTakesTurnsWithTheKiwi()
    {
        var rtl = new StandInRtl();
        return RunAsync(async (window, kiwi, rig) =>
        {
            using var _ = rtl;
            var sdr = Open(window);
            Assert.True(sdr.Receiver.IsVisible && sdr.Receiver.SelectedIndex == 0);
            Assert.False(sdr.Modes[KiwiSdrMode.Wfm].IsVisible);
            await window.Session.SetMainFrequencyAsync(145_000_000);
            await window.Session.SetMainModeAsync(RigMode.Fm);
            await Ui.UntilAsync(() => window.Session.State is { FrequencyHz: 145_000_000, Mode: RigMode.Fm }, "2 m");
            sdr.Receiver.SelectedIndex = 1;
            await Task.Delay(100);
            Assert.Equal(0, rtl.Clients);   // not by itself
            sdr.Click(sdr.Connect);
            await Ui.UntilAsync(() => sdr.Waterfall.HasPicture && window.Sdr.RangeDbm is not null, "its picture; " + sdr.Status.Text);
            Assert.Equal((145_000_000, KiwiSdrMode.Fm), (window.Sdr.FrequencyHz, window.Sdr.Mode));
            await Ui.UntilAsync(() => _output.Level is > 0.1f and < 0.85f && window.Audio.Main.IsSilenced, "its sound");
            await Task.Delay(700);
            sdr.Picture("sdr-rtl");
            Assert.True(sdr.Modes[KiwiSdrMode.Wfm].IsVisible && !sdr.DxLabels.IsEnabled && !sdr.View.Labels.IsVisible);

            sdr.Click(sdr.ReceiverButton);
            var panel = sdr.ReceiverPanel;
            await Ui.UntilAsync(() => panel.Rtl.IsEffectivelyVisible && !panel.Kiwi.IsVisible, "the panel");
            Assert.Equal(297, rtl.Last((byte)RtlTcpProtocol.Command.Gain));
            panel.RtlGain.Value = panel.RtlGain.Maximum;
            panel.Ppm.Value = 68;
            await Ui.UntilAsync(() => rtl.Last((byte)RtlTcpProtocol.Command.Gain) == RtlTcpProtocol.R820tGains[^1]
                && rtl.Last((byte)RtlTcpProtocol.Command.FrequencyCorrection) == 68, "the gain and the correction");
            sdr.Picture("sdr-rtl-receiver");
            panel.AutoGain.IsChecked = true;
            await Ui.UntilAsync(() => rtl.Last((byte)RtlTcpProtocol.Command.GainMode) == 0 && !panel.RtlGain.IsEffectivelyVisible, "automatic");
            // The squelch holds the noise back, not the station.
            panel.Squelch.Value = 0.5;
            await Task.Delay(400);
            Assert.True(_output.Level > 0.1);
            rtl.Level = 0;
            await Ui.UntilAsync(() => _output.Level < 0.02, "silence");
            sdr.ReceiverButton.Flyout!.Hide();
            await Ui.UntilAsync(() => DesktopSettings.Load(SettingsPath) is { SdrIsRtl: true, Sdr: { RtlPpm: 68, RtlGainTenthsDb: -1, RtlFmSquelch: 0.5 } }, "the settings");

            // To the Kiwi without another press.
            await window.Session.SetMainFrequencyAsync(14_074_000);
            await Ui.UntilAsync(() => window.Session.State.FrequencyHz == 14_074_000, "20 m");
            sdr.Receiver.SelectedIndex = 0;
            await Ui.UntilAsync(() => rtl.Clients == 0 && kiwi.Tuned is not null && window.Sdr.State == LocalSdrModel.ConnectionState.Connected, "the Kiwi; " + sdr.Status.Text);
            Assert.True(!sdr.Modes[KiwiSdrMode.Wfm].IsVisible && sdr.DxLabels.IsEnabled && window.Sdr.FrequencyHz == 14_074_000);
        }, prepare: (settings, _) => (settings.Sdr.RtlHost, settings.SubAudio.Muted) = (rtl.Host, true));
    }

    private static MenuItem Mode(MainWindow window, string name) => window.ModesMenu().Items.OfType<MenuItem>().Single(i => (string?)i.Header == name);
    private static void Press(MenuItem item) => item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

    /// Each of them, with no radio and the SDR muted.
    [Fact]
    public Task TheModesDecodeWhatItReceives() => RunAsync(async (window, kiwi, _) =>
    {
        kiwi.Level = 0;   // a steady tone is a very long dash
        Press(Mode(window, "CW"));
        var cw = window.CwWindow!;
        cw.Click(cw.Sdr);
        cw.Click(cw.Classic);
        Assert.Equal(Loc.S("cwWindow.myKiwiSDRNotConnected"), cw.Note.Text);
        var sdr = await OpenConnectedAsync(window);
        sdr.Click(sdr.Mute);
        Assert.Equal(Loc.F("cwWindow.xIsInX", "SDR", "USB"), cw.Note.Text);
        sdr.Click(sdr.Modes[KiwiSdrMode.Cw]);
        await Ui.UntilAsync(() => cw.Note.Text == "", "CW; " + cw.Note.Text);
        window.Cw.ClearText();
        kiwi.Signal = CwSignal.Make("CQ TEST", 11_999);
        await Ui.UntilAsync(() => window.Cw.DecodedText.Contains("CQ TEST"), () => "the text; " + window.Cw.DecodedText);
        cw.Picture("sdr-cw");
        cw.Close();

        Press(Mode(window, "RTTY/PSK"));
        var digi = window.DigiWindow!;
        digi.Click(digi.Sdr);
        sdr.Click(sdr.Modes[KiwiSdrMode.Usb]);
        kiwi.Signal = DigiSignal.Make(DigiMode.Rtty, "CQ DE W1AW W1AW K", 2210).At(11_999);
        await Ui.UntilAsync(() => string.Concat(window.Digi.Runs.Select(r => r.Text)).Contains("DE W1AW W1AW K"), "RTTY");
        digi.Close();

        sdr.Close();
        kiwi.Signal = null;
        Press(Mode(window, "FreeDV"));
        var free = window.FreeDvWindow!;
        free.Click(free.Sdr);
        await Ui.UntilAsync(() => free.Notes.Text!.Contains(Loc.S("cwWindow.myKiwiSDRNotConnected")), "why not");
        free.Close();
        // The choice is kept.
        Assert.True(DesktopSettings.Load(SettingsPath) is { Cw.Channel: CwAudioChannel.WebSdr, FreeDv.Channel: CwAudioChannel.WebSdr });
    }, prepare: (settings, _) => settings.Sdr.FrequencyHz = 14_074_000, radio: false);

    /// A slot of FT4 and one over of FreeDV; only the own Kiwi's are this station's to report.
    [Theory]
    [InlineData(true), InlineData(false)]
    public Task DigitalModesKnowItsFrequencyAndWhoseItIs(bool own) => RunAsync(async (window, kiwi, _) =>
    {
        window.PskReporterOptions.Host = "127.0.0.1";
        window.PskReporterOptions.Port = 9;   // discard
        Press(Mode(window, "FT4"));
        var ft4 = window.Ft8Window(Ft8Mode.Ft4)!;
        ft4.Upload.IsChecked = true;
        ft4.Click(ft4.Sdr);
        await Ui.UntilAsync(() => ft4.Note.Text == Loc.S("cwWindow.myKiwiSDRNotConnected"), "why not");
        window.Sdr.Connect(own ? kiwi.Host : kiwi.Host.Replace("127.0.0.1", "localhost"));
        await Ui.UntilAsync(() => window.Sdr.State == LocalSdrModel.ConnectionState.Connected, "the Kiwi");
        await Ui.UntilAsync(() => ft4.Note.Text == "" && ft4.Status.Text == Loc.S("ft8List.receiving"), "its sound");
        var signal = Ft8WindowTests.Recording(11_999);
        await Ui.UntilAsync(() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % 7500 < 100, "a slot to begin");
        kiwi.Signal = signal;
        await Ui.UntilAsync(() => ft4.Rows.Count == 4, "the messages");
        Assert.All(ft4.Rows, spot => Assert.Equal((14_074_000L, CwAudioChannel.WebSdr), (spot.DialFrequencyHz, spot.Channel)));
        ft4.Picture("sdr-ft4");
        Assert.Equal(own, window.PskReporter.PendingCount > 0);
        window.Sdr.SelectMode(KiwiSdrMode.Lsb);
        await Ui.UntilAsync(() => ft4.Note.Text == Loc.F("ft8List.kiwiNeedsUSB", "LSB", "FT4"), "the mode");
        window.Sdr.SelectMode(KiwiSdrMode.Usb);
        ft4.Close();

        Press(Mode(window, "FreeDV"));
        var free = window.FreeDvWindow!;
        free.Click(free.Sdr);
        await Ui.UntilAsync(() => free.Notes.Text!.Contains(Loc.S("freeDvWindow.kiwiStillPlays")), "the note");
        kiwi.Signal = new DigiResampler(11_999).Convert(FreeDvWindowTests.OffAir(5, 11.2), 8000);
        await Ui.UntilAsync(() => free.Heard.Count == 1, "the callsign");
        Assert.Equal(("VK5KVA", 14_074_000L), (free.Heard[0].Callsign, free.Heard[0].FrequencyHz!.Value));
        window.Sdr.Disconnect();
        await Ui.UntilAsync(() => !window.FreeDv.IsReceivingVoice && !window.FreeDv.Status.Sync, "its end");
    }, prepare: (settings, _) => (settings.Sdr.FrequencyHz, settings.Callsign, settings.GridSquare) = (14_074_000, "TE5T", "FN31"), radio: false);

    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("es"), InlineData("it"), InlineData("fr")]
    public async Task FitsAtItsSmallest(string language)
    {
        var before = CultureInfo.DefaultThreadCurrentUICulture;
        try
        {
            await RunAsync(async (window, kiwi, _) =>
            {
                CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo(language);
                var sdr = await OpenConnectedAsync(window);
                (sdr.Width, sdr.Height) = (sdr.MinWidth, sdr.MinHeight);
                await Task.Delay(600);
                sdr.Picture("sdr-small-" + language);
                Assert.True(sdr.Waterfall.Bounds.Height >= 100, $"the waterfall is {sdr.Waterfall.Bounds.Height} high");
                // What doesn't fit below it can be scrolled to.
                sdr.PauseWaterfall.BringIntoView();
                sdr.UpdateLayout();
                Assert.True(sdr.PauseWaterfall.TranslatePoint(new(0, sdr.PauseWaterfall.Bounds.Height), sdr)!.Value.Y <= sdr.Height);
                foreach (var control in sdr.GetVisualDescendants().OfType<Control>().Where(c => c is Button or ComboBox or CheckBox or TextBlock && c.IsEffectivelyVisible && c.Bounds.Width > 0))
                {
                    var end = control.TranslatePoint(new(control.Bounds.Width, control.Bounds.Height), sdr)!.Value;
                    var scrolls = control.FindAncestorOfType<ScrollViewer>() is not null;
                    Assert.True(end.X <= sdr.Width + 0.5 && (scrolls || end.Y <= sdr.Height + 0.5), $"{language}: {control.GetType().Name} {(control as TextBlock)?.Text} reaches {end}");
                }
            });
        }
        finally
        {
            CultureInfo.DefaultThreadCurrentUICulture = before;
        }
    }
}
