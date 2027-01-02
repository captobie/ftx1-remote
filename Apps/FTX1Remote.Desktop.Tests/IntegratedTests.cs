using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// The Integrated View: the stand-in KiwiSDR receives, the stand-in radio transmits. Only
/// the latter is keyed.
public sealed class IntegratedTests : IDisposable
{
    private const string Key = "T currVFO 1", Unkey = "T currVFO 0";

    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;
    private readonly FakeAudioStream _stream = new() { Left = 0.9f, Right = 0.9f };
    private readonly FakeOutput _output = new();
    private readonly TransmitTests.FakeTxAudio _audio = new();
    private readonly TransmitTests.FakeMicrophone _microphone = new();

    public void Dispose()
    {
        _stream.Dispose();
        _audio.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private DesktopSettings Saved => DesktopSettings.Load(Path.Combine(_folder, "settings.json"));

    private Task RunAsync(Func<MainWindow, StandInKiwi, FakeRigctld, Task> test, Action<DesktopSettings>? prepare = null) => Ui.RunAsync(async () =>
    {
        await using var kiwi = await StandInKiwi.StartAsync();
        using var rig = new FakeRigctld();
        rig.Rig.FrontPanel("main usb");
        var settings = Saved;
        settings.Host = "127.0.0.1";
        settings.Sdr.Host = kiwi.Host;
        settings.Sdr.Volume = settings.MainAudio.Volume = settings.SubAudio.Volume = 1;
        prepare?.Invoke(settings);
        var window = new MainWindow(settings, rig.Port, TimeSpan.FromMilliseconds(100), _output, _stream.Port, _microphone, _audio.Port, dataFolder: _folder);
        window.Session.Options.PollIntervalMs = () => 50;
        window.Session.Options.SlowPollEvery = () => 2;
        window.Show();
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => window.Audio.IsStreaming && window.Session.State is { SubMode: not null, PowerLevel: not null }, "the radio");
        await window.Session.SetMainFrequencyAsync(14_250_000);
        await Ui.UntilAsync(() => window.Session.State.FrequencyHz == 14_250_000, "20 m");
        try
        {
            await test(window, kiwi, rig);
        }
        finally
        {
            window.Close();
            await Ui.UntilAsync(() => !window.IsVisible, "the window to close");
            Assert.Null(window.Integrated);
            Assert.False(_microphone.IsRunning);
            await Ui.UntilAsync(() => kiwi.Open == 0, "the Kiwi's channel to be given back");
        }
    });

    /// Drawn in software and with a debug build, every move of the mouse takes a Pi long.
    private static void Light(DesktopSettings settings) => (settings.Sdr.Display, settings.ShowsScope) = (KiwiDisplayMode.Waterfall, false);

    private static IntegratedWindow Open(MainWindow window)
    {
        window.Click(window.Find<Button>("IntegratedButton"));
        return window.Integrated!;
    }

    private static async Task<IntegratedWindow> OpenConnectedAsync(MainWindow window)
    {
        var view = Open(window);
        view.Click(view.Connect);
        await Ui.UntilAsync(() => view.Panel.Waterfall.HasPicture && view.Model.Sdr.RangeDbm is not null, "the waterfall; " + view.Status.Text);
        await Task.Delay(100);   // its first view
        return view;
    }

    private static string Tune(int hz) => $"SET mod=usb low_cut=300 high_cut=2700 freq={(hz / 1000.0).ToString("F3", CultureInfo.InvariantCulture)}";

    private static Point At(IntegratedWindow view, double hz) =>
        view.Panel.Waterfall.TranslatePoint(new Point(view.Panel.Waterfall.XOf(hz)!.Value, 60), view)!.Value;

    private static void ClickAt(IntegratedWindow view, double hz, RawInputModifiers keys = RawInputModifiers.None)
    {
        view.MouseMove(At(view, hz));
        view.MouseDown(At(view, hz), MouseButton.Left, keys);
        view.MouseUp(At(view, hz), MouseButton.Left, keys);
    }

    private static void Type(IntegratedWindow view, TextBox box, string text)
    {
        box.Focus();
        box.Text = text;
        view.KeyPress(Avalonia.Input.Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
    }

    private static Point Middle(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static void Space(Window window, bool down)
    {
        if (down)
        {
            window.KeyPress(Avalonia.Input.Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        }
        else
        {
            window.KeyRelease(Avalonia.Input.Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        }
    }

    /// The headless windows are all active at once.
    private static void LosesTheKeyboard(Window window)
    {
        var impl = typeof(TopLevel).GetProperty("PlatformImpl", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(window)!;
        ((Action)impl.GetType().GetProperty("Deactivated")!.GetValue(impl)!)();
    }

    private static string[] Keyed(FakeRigctld rig) => [.. rig.Since(0).Where(line => line is Key or Unkey)];

    [Fact]
    public Task OneDialForBoth() => RunAsync(async (window, kiwi, rig) =>
    {
        var view = Open(window);
        view.Picture("integrated-idle");
        await Task.Delay(200);
        Assert.Equal(0, kiwi.SoundStreams);   // not by itself
        Assert.False(view.Kiwi.IsOn || view.Receiver.IsVisible || view.Rtl.IsVisible);
        Assert.Equal("14.250.000", view.Transmits.Text);

        view.Click(view.Connect);
        await Ui.UntilAsync(() => view.Panel.Waterfall.HasPicture && kiwi.Tuned == Tune(14_250_000), "the Kiwi; " + view.Status.Text);
        await Ui.UntilAsync(() => view.Kiwi.IsOn && window.Audio.Main.IsSilenced && _output.Level is > 0.2f and < 0.4f, "the SDR alone");
        Assert.Equal(14_250_000, view.Panel.Waterfall.Transmit?.Hz);

        // Tuning the SDR moves the radio, and the radio's dial the SDR.
        ClickAt(view, 14_230_000);
        var hz = view.Model.Sdr.FrequencyHz;
        Assert.InRange(hz, 14_229_500, 14_230_500);
        await Ui.UntilAsync(() => window.Session.State.FrequencyHz == hz && view.Panel.Waterfall.Transmit?.Hz == hz, "the radio");
        await window.Session.SetMainFrequencyAsync(14_200_000);
        await Ui.UntilAsync(() => kiwi.Tuned == Tune(14_200_000), "the SDR");
        // Locked, the TX line can't be moved apart: this tunes.
        ClickAt(view, 14_215_000, RawInputModifiers.Shift);
        await Ui.UntilAsync(() => window.Session.State.FrequencyHz is > 14_214_000 and < 14_216_000, "the radio again");

        // Band and mode are the radio's, and the SDR follows.
        view.BandBox.SelectedItem = "40m";
        await Ui.UntilAsync(() => window.Session.State.FrequencyHz is > 7_000_000 and < 7_300_000 && view.Model.Sdr.FrequencyHz == window.Session.State.FrequencyHz, "40 m");
        view.ModeBox.SelectedItem = RigMode.Cw.DisplayName();
        await Ui.UntilAsync(() => window.Session.State.Mode == RigMode.Cw && view.Model.Sdr.Mode == KiwiSdrMode.Cw, "CW");
        await Task.Delay(700);
        view.Picture("integrated");

        // The SDR window's own choices are left alone.
        Assert.True(Saved.Sdr is { FollowRig: false, TuneRig: false });
        view.Close();
        await Ui.UntilAsync(() => kiwi.Open == 0 && !window.Audio.Main.IsSilenced, "the radio's sound");
        Assert.False(window.Session.Menu.ReadsTransmitSettings);
    }, prepare: settings => (settings.Sdr.FollowRig, settings.Sdr.TuneRig) = (false, false));

    [Fact]
    public Task TransmittingBesideReceive() => RunAsync(async (window, kiwi, rig) =>
    {
        var view = await OpenConnectedAsync(window);
        Assert.False(view.Offset.IsEffectivelyVisible || view.TransmitHere.IsVisible);

        // TX stays, and receive moves beside it.
        view.Click(view.Links[IntegratedLinkMode.Offset]);
        Assert.Equal("+1", view.Offset.Text);
        await Ui.UntilAsync(() => kiwi.Tuned == Tune(14_249_000), "receive 1 kHz down; " + kiwi.Tuned);
        Assert.Equal(14_250_000, window.Session.State.FrequencyHz);
        Type(view, view.Offset, "-2,5");
        await Ui.UntilAsync(() => window.Session.State.FrequencyHz == 14_246_500, "transmit beside receive");
        Assert.Equal(("-2.5", 14_249_000), (view.Offset.Text, view.Model.Sdr.FrequencyHz));
        await Task.Delay(200);
        view.Picture("integrated-offset");
        view.Click(view.OffsetUp);
        await Ui.UntilAsync(() => window.Session.State.FrequencyHz == 14_247_500, "1 kHz up");
        // Taken by its line.
        await Ui.UntilAsync(() => view.Panel.Waterfall.Transmit?.Hz == 14_247_500, "the line");
        for (var i = 0; view.Model.Sdr.Geometry.SpanHz(view.Model.Sdr.View!.Value.Zoom) > 60_000; i++)
        {
            Assert.True(i < 20, "zoomed in");
            await Task.Delay(100);   // the line above it changed: a click goes by what was drawn last
            view.Click(view.Panel.ZoomIn);
        }
        await Ui.UntilAsync(() => view.Model.Sdr.PicturePosition!.Value.Zoom == view.Model.Sdr.View!.Value.Zoom, "the zoom");
        await Task.Delay(50);
        var (from, to) = (At(view, 14_247_500), At(view, 14_259_000));
        view.MouseMove(from);
        view.MouseDown(from, MouseButton.Left);
        view.MouseMove((from + to) / 2, RawInputModifiers.LeftMouseButton);
        view.MouseMove(to, RawInputModifiers.LeftMouseButton);
        view.MouseUp(to, MouseButton.Left);
        Assert.InRange(view.Model.OffsetHz, 9_900, 10_100);
        await Ui.UntilAsync(() => window.Session.State.FrequencyHz == 14_249_000 + view.Model.OffsetHz, "where it was dragged");
        await Ui.UntilAsync(() => Saved.Integrated is { LinkMode: "offset", OffsetHz: > 9_000 }, "the settings");

    }, Light);

    [Fact]
    public Task TransmittingApart() => RunAsync(async (window, kiwi, rig) =>
    {
        var view = await OpenConnectedAsync(window);
        view.Click(view.Links[IntegratedLinkMode.Free]);
        await Task.Delay(200);
        ClickAt(view, 14_255_000);
        var receive = view.Model.Sdr.FrequencyHz;
        Assert.InRange(receive, 14_254_000, 14_256_000);
        ClickAt(view, 14_262_000, RawInputModifiers.Shift);
        await Ui.UntilAsync(() => window.Session.State.FrequencyHz is > 14_261_900 and < 14_262_100, "TX alone");
        Assert.Equal(receive, view.Model.Sdr.FrequencyHz);
        await window.Session.SetMainFrequencyAsync(14_240_000);
        await Task.Delay(600);
        Assert.Equal(receive, view.Model.Sdr.FrequencyHz);
        view.Picture("integrated-free");
        view.Click(view.TransmitHere);
        await Ui.UntilAsync(() => window.Session.State.FrequencyHz == receive, "TX on receive");

        // A memory channel isn't tuned away from.
        rig.Rig.FrontPanel("main memory");
        // Its frequency may be read a moment after the mode.
        await Ui.UntilAsync(() => window.Session.State.InMemoryMode && window.Session.State.FrequencyHz != receive, "the channel");
        var on = window.Session.State.FrequencyHz;
        ClickAt(view, 14_262_000, RawInputModifiers.Shift);
        Assert.Equal(Loc.S("integrated.txRefused.memory"), view.LinkNote.Text);
        await Task.Delay(200);
        Assert.Equal(on, window.Session.State.FrequencyHz);
    }, Light);

    [Fact]
    public Task PttByMouseAndSpaceBar() => RunAsync(async (window, kiwi, rig) =>
    {
        var view = await OpenConnectedAsync(window);
        // Locked at first, and it says why.
        Assert.Equal((0.4, true, Loc.S("transmitGate.transmitDisabled")), (view.Ptt.Opacity, view.Blocked.IsVisible, view.Blocked.Text));
        Space(view, true);
        Space(view, false);
        await Task.Delay(200);
        Assert.Empty(Keyed(rig));
        Assert.Equal(Loc.S("transmitGate.transmitDisabled"), view.Message.Text);

        view.Click(view.Enable);
        Assert.True(window.Find<ToggleButton>("TransmitButton").IsChecked == true && view.Enable.IsChecked == true && !view.Blocked.IsVisible);
        view.MouseMove(Middle(view, view.Ptt));
        view.MouseDown(Middle(view, view.Ptt), MouseButton.Left);
        await Ui.UntilAsync(() => _audio.HearsVoice && view.PttText.Text == "TRANSMITTING", "the voice");
        Assert.Equal(Brushes.Red, view.Ptt.Background);
        Assert.True(view.Panel.Waterfall.Transmit?.Keyed);
        await Ui.UntilAsync(() => _output.Level < 0.05, "silence");   // the microphone would hear it
        view.Picture("integrated-transmitting");
        view.MouseMove(new Point(300, 300));
        view.MouseUp(new Point(300, 300), MouseButton.Left);   // let go elsewhere
        await Ui.UntilAsync(() => Keyed(rig) is [Key, Unkey] && view.PttText.Text == "PTT", "the unkey");

        // The space bar, whatever has the focus; held it repeats.
        view.Connect.Focus();
        Space(view, true);
        await Ui.UntilAsync(() => Keyed(rig) is [Key, Unkey, Key], "the space bar");
        Space(view, true);
        Space(view, true);
        await Task.Delay(300);
        Assert.Equal(3, Keyed(rig).Length);
        Assert.True(view.Model.IsLive);   // the button wasn't pressed by it
        Space(view, false);
        await Ui.UntilAsync(() => Keyed(rig).Length == 4, "its release");
        // In a text box it is a space.
        view.Panel.KHz.Focus();
        Space(view, true);
        Space(view, false);
        await Task.Delay(200);
        Assert.Equal(4, Keyed(rig).Length);

        // Another window takes the keyboard: the release would go there.
        view.Connect.Focus();
        Space(view, true);
        await Ui.UntilAsync(() => Keyed(rig).Length == 5, "the key");
        LosesTheKeyboard(window);   // the main window's loss isn't this press's
        await Task.Delay(200);
        Assert.Equal(5, Keyed(rig).Length);
        LosesTheKeyboard(view);
        await Ui.UntilAsync(() => Keyed(rig) is [.., Unkey], "the unkey");
        Space(view, false);

        // The lock, here too.
        Space(view, true);
        await Ui.UntilAsync(() => Keyed(rig) is [.., Key], "the key");
        window.Find<ToggleButton>("TransmitButton").IsChecked = false;
        await Ui.UntilAsync(() => Keyed(rig) is [.., Unkey] && !_microphone.IsRunning && view.Enable.IsChecked == false, "the lock");
        Space(view, false);
        window.Find<ToggleButton>("TransmitButton").IsChecked = true;

        // Keyed at the radio: not pressed over, or the release would end that.
        await Ui.UntilAsync(() => !window.Session.State.Ptt, "the end");
        rig.Rig.FrontPanel("key");
        await Ui.UntilAsync(() => view.PttText.Text == "TRANSMITTING", "the radio");
        var before = Keyed(rig).Length;
        Space(view, true);
        Space(view, false);
        await Task.Delay(300);
        Assert.Equal(before, Keyed(rig).Length);
        Assert.Equal(Loc.S("digiLink.alreadyTransmitting"), view.Message.Text);
        rig.Rig.FrontPanel("unkey");
        await Ui.UntilAsync(() => view.PttText.Text == "PTT", "the radio's end");

        // Closed while it is held.
        Space(view, true);
        await Ui.UntilAsync(() => Keyed(rig) is [.., Key], "the key");
        view.Close();
        await Ui.UntilAsync(() => Keyed(rig) is [.., Unkey] && window.Integrated is null, "the unkey");
    });

    /// A menu opened while the space bar is down takes the keyboard within the same window.
    [Fact]
    public Task TheSpaceBarsReleaseCountsInAMenuToo() => RunAsync(async (window, _, rig) =>
    {
        var view = Open(window);
        view.Click(view.Enable);
        view.Connect.Focus();
        Space(view, true);
        await Ui.UntilAsync(() => Keyed(rig) is [Key], "the key");
        view.BandBox.Focus();
        view.BandBox.IsDropDownOpen = true;
        await Task.Delay(100);
        Space(view, false);
        await Ui.UntilAsync(() => Keyed(rig) is [Key, Unkey], "the unkey");
    });

    [Fact]
    public Task TheRadiosSettingsForWhatItTransmits() => RunAsync(async (window, _, rig) =>
    {
        // Never shown in the main window, so only read for this one.
        window.Session.Menu.Page = MenuPage.Fm;
        window.Session.State.MicGain = null;
        var view = Open(window);
        string[] Names() => [.. view.Settings.Buttons.Select(b => b.Cell.Top)];
        Assert.Contains("MIC GAIN", Names());
        await Ui.UntilAsync(() => window.Session.State.MicGain is not null, "MIC GAIN");
        await window.Session.SetMainModeAsync(RigMode.Cw);
        await Ui.UntilAsync(() => Names().Contains("BK-IN") && !Names().Contains("MIC GAIN"), "the CW settings");
        var breakIn = view.Settings.Buttons.Single(b => b.Cell.Top == "BK-IN").Button;
        breakIn.BringIntoView();
        view.UpdateLayout();
        var was = window.Session.State.BreakIn;
        view.Click(breakIn);
        await Ui.UntilAsync(() => window.Session.State.BreakIn == !(was ?? false), "BK-IN");
        Assert.Contains(rig.Since(0), line => line.StartsWith("W BI", StringComparison.Ordinal));
        // Keys the radio, so it goes by the same lock.
        Assert.False(view.Settings.Buttons.Single(b => b.Cell.Top == "MOX").Button.IsEnabled);
        Assert.Equal(MenuPage.Fm, window.Session.Menu.Page);

        view.Power.Value = 20;
        await Ui.UntilAsync(() => window.Session.State.PowerLevel is > 0.19 and < 0.21 && window.Find<TextBlock>("PowerText").Text == "20 W", "20 W");
        Assert.Equal("20 W", view.PowerText.Text);

        // The filter shown is MAIN's, whichever the main window picks.
        window.Session.Filter.SelectSide(FilterSide.Sub);
        await Ui.UntilAsync(() => window.Session.State.FilterSide == FilterSide.Main, "MAIN's filter");

        await window.Session.SetMainModeAsync(RigMode.Usb);
        view.Click(view.Enable);
        await Ui.UntilAsync(() => view.Tune.IsEnabled, "the lock");
        view.Tune.BringIntoView();
        view.UpdateLayout();
        view.Click(view.Tune);
        await Ui.UntilAsync(() => view.Tune.Content is "TUNE 19", "the countdown");
        view.Picture("integrated-tune");
        view.Click(view.Tune);
        await Ui.UntilAsync(() => !window.Session.State.Ptt && view.Tune.Content is "TUNE", "the end");
    });

    [Fact]
    public Task TakesTurnsWithTheSdrWindow() => RunAsync(async (window, kiwi, _) =>
    {
        var view = await OpenConnectedAsync(window);
        window.Click(window.Find<Button>("SdrButton"));
        var sdr = window.SdrWindow!;
        sdr.Click(sdr.Connect);
        await Ui.UntilAsync(() => sdr.Panel.Waterfall.HasPicture && !view.Model.IsLive, "the SDR window");
        Assert.Equal(Loc.S("integrated.takenOver"), view.Status.Text);
        await Ui.UntilAsync(() => kiwi.SoundStreams == 1 || kiwi.Open <= 2, "one session");
        Assert.True(window.Audio.Main.IsSilenced);
        view.Click(view.Connect);
        await Ui.UntilAsync(() => view.Model.Sdr.State == LocalSdrModel.ConnectionState.Connected && !window.Sdr.IsConnected, "back again");
        Assert.Equal(Loc.S("common.connect"), sdr.Connect.Content);
        await Ui.UntilAsync(() => window.Audio.Main.IsSilenced && view.Panel.Waterfall.HasPicture, "its picture");
        sdr.Close();
        await Task.Delay(100);
        Assert.True(window.Audio.Main.IsSilenced && view.Model.IsLive);
    });

    [Fact]
    public Task ABandChangeTakesTheOtherReceiver()
    {
        var rtl = new StandInRtl();
        return RunAsync(async (window, kiwi, radio) =>
        {
            using var _ = rtl;
            var view = await OpenConnectedAsync(window);
            Assert.True(view.Receiver.IsVisible && view.Kiwi.IsOn);
            await window.Session.SetMainFrequencyAsync(145_000_000);
            await window.Session.SetMainModeAsync(RigMode.Fm);
            await Ui.UntilAsync(() => view.Rtl.IsOn && !view.Kiwi.IsOn && kiwi.Open == 0 && view.Panel.Waterfall.HasPicture, "the RTL-SDR; " + view.Status.Text);
            Assert.Equal(145_000_000, view.Model.Sdr.FrequencyHz);
            await Task.Delay(700);
            view.Picture("integrated-rtl");
            await window.Session.SetMainFrequencyAsync(14_250_000);
            await Ui.UntilAsync(() => view.Kiwi.IsOn && rtl.Clients == 0, "the Kiwi");
            // Chosen by hand it stays.
            view.Receiver.SelectedIndex = (int)SdrReceiverChoice.RtlSdr;
            await Ui.UntilAsync(() => view.Rtl.IsOn, "the chosen one; " + view.Status.Text);
            await Ui.UntilAsync(() => Saved.Integrated.Receiver == "rtlSDR", "the settings");
            // After Disconnect nothing connects by itself.
            view.Click(view.Connect);
            view.Receiver.SelectedIndex = (int)SdrReceiverChoice.Auto;
            await Task.Delay(1300);
            Assert.True(!view.Model.IsLive && kiwi.Open == 0 && rtl.Clients == 0);
        }, prepare: settings => settings.Sdr.RtlHost = rtl.Host);
    }

    [Fact]
    public Task ThereIsNoneWithoutAReceiver() => RunAsync(async (window, kiwi, _) =>
    {
        var view = await OpenConnectedAsync(window);
        var settings = window.OpenSettings();
        settings.KiwiHost.Text = "";
        settings.KiwiHost.Focus();
        settings.Close();
        await Ui.UntilAsync(() => window.Integrated is null && !window.Find<Button>("IntegratedButton").IsVisible, "the window and its button");
        await Ui.UntilAsync(() => kiwi.Open == 0, "the Kiwi");
    });

    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("es"), InlineData("it"), InlineData("fr")]
    public async Task FitsAtItsSmallest(string language)
    {
        var before = CultureInfo.DefaultThreadCurrentUICulture;
        try
        {
            CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo(language);
            await RunAsync(async (window, _, _) =>
            {
                Assert.Equal(Loc.S("integrated.button"), window.Find<Button>("IntegratedButton").Content);
                Assert.Equal(language, CultureInfo.CurrentUICulture.Name);
                // One button more in the main window.
                window.Width = window.MinWidth;
                await Task.Delay(100);   // a click goes by what was drawn last
                window.Picture("integrated-main-" + language);
                foreach (var name in new[] { "SdrButton", "IntegratedButton", "ProfilesButton" })
                {
                    var button = window.Find<Button>(name);
                    Assert.True(button.TranslatePoint(new(button.Bounds.Width, 0), window)!.Value.X <= window.Width, $"{language}: {name}");
                }
                var view = await OpenConnectedAsync(window);
                await Task.Delay(600);
                view.Picture("integrated-" + language);
                Fits();
                (view.Width, view.Height) = (view.MinWidth, view.MinHeight);
                await Task.Delay(600);
                view.Picture("integrated-small-" + language);
                Assert.True(view.Panel.View.Pictures.Bounds.Height >= 100, $"the pictures are {view.Panel.View.Pictures.Bounds.Height} high");
                Fits();
                view.Click(view.Links[IntegratedLinkMode.Offset]);
                view.Panel.PauseWaterfall.BringIntoView();
                await Task.Delay(100);
                Fits();
                view.Filter.BringIntoView();
                await Task.Delay(600);
                view.Picture("integrated-small-filter-" + language);
                // PTT is never scrolled away.
                var ptt = view.Ptt.TranslatePoint(new(0, view.Ptt.Bounds.Height), view)!.Value;
                Assert.True(view.Ptt.FindAncestorOfType<ScrollViewer>() is null && ptt.Y <= view.Height);

                void Fits()
                {
                    foreach (var control in view.GetVisualDescendants().OfType<Control>().Where(c => c is Button or ComboBox or CheckBox or TextBlock && c.IsEffectivelyVisible && c.Bounds.Width > 0))
                    {
                        var end = control.TranslatePoint(new(control.Bounds.Width, control.Bounds.Height), view)!.Value;
                        var scrolls = control.FindAncestorOfType<ScrollViewer>() is not null;
                        Assert.True(end.X <= view.Width + 0.5 && (scrolls || end.Y <= view.Height + 0.5), $"{language}: {control.GetType().Name} {(control as TextBlock)?.Text} reaches {end}");
                    }
                }
            });
        }
        finally
        {
            CultureInfo.DefaultThreadCurrentUICulture = before;
        }
    }
}
