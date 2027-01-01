using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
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
                foreach (var control in sdr.GetVisualDescendants().OfType<Control>().Where(c => c is Button or ComboBox or CheckBox or TextBlock && c.IsEffectivelyVisible && c.Bounds.Width > 0))
                {
                    var end = control.TranslatePoint(new(control.Bounds.Width, control.Bounds.Height), sdr)!.Value;
                    Assert.True(end.X <= sdr.Width + 0.5 && end.Y <= sdr.Height + 0.5, $"{language}: {control.GetType().Name} {(control as TextBlock)?.Text} reaches {end}");
                }
            });
        }
        finally
        {
            CultureInfo.DefaultThreadCurrentUICulture = before;
        }
    }
}
