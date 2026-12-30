using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// The boxes, meters and controls, used the way an operator does.
public sealed class RigPanelTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private DesktopSettings Settings() => DesktopSettings.Load(Path.Combine(_folder, "settings.json"));

    private Task RunAsync(Func<MainWindow, FakeRigctld, Task> test) => Ui.RunAsync(async () =>
    {
        using var server = new FakeRigctld();
        var settings = Settings();
        settings.Host = "127.0.0.1";
        var window = new MainWindow(settings, server.Port, TimeSpan.FromMilliseconds(100), new FakeOutput(), audioPort: 9);
        window.Session.Options.PollIntervalMs = () => 50;
        window.Session.Options.SlowPollEvery = () => 2;
        window.Show();
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => window.Session.State.SubMode is not null && window.Find<Slider>("PowerSlider").IsEnabled, "the first polls");
        await test(window, server);
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Close();
        await Ui.UntilAsync(() => closed, "the window to close");
        Assert.Empty(server.Rig.Unknown);
    });

    private static VfoBoxView Box(Window window, bool sub) =>
        (VfoBoxView)window.Find<Panel>(sub ? "SubBoxHost" : "MainBoxHost").Children[0];

    private static SMeter Meter(Window window, bool sub) =>
        (SMeter)window.Find<Panel>(sub ? "SubMeterHost" : "MainMeterHost").Children[0];

    private static T Part<T>(Control box, string name) where T : Control => box.FindControl<T>(name)!;

    /// The digit with this weight, in window coordinates.
    private static Point Digit(Window window, FrequencyDisplay display, int step)
    {
        for (var x = 0.0; x < display.Bounds.Width; x += 2)
        {
            if (display.StepAt(x) == step && display.StepAt(x + 8) == step)
            {
                return display.TranslatePoint(new Point(x + 8, display.Bounds.Height / 2), window)!.Value;
            }
        }
        throw new InvalidOperationException($"no digit for {step} Hz");
    }

    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static MenuItem Item(MenuFlyout menu, string header) =>
        menu.Items.OfType<MenuItem>().Single(item => (string)item.Header! == header);

    private static void Choose(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    [Fact]
    public Task TheWheelTunesTheDigitUnderIt() => RunAsync(async (window, server) =>
    {
        var display = Box(window, sub: false).Frequency;
        Assert.Equal("14.047.500", display.Text);
        var digit = Digit(window, display, 1_000);
        window.MouseMove(digit);
        window.MouseWheel(digit, new Vector(0, 1));
        window.MouseWheel(digit, new Vector(0, 1));
        Assert.Equal("14.049.500", display.Text);
        // Touchpads turn in fractions of a notch.
        var tens = Digit(window, display, 10);
        window.MouseMove(tens);
        foreach (var _ in Enumerable.Range(0, 4))
        {
            window.MouseWheel(tens, new Vector(0, -0.25));
        }
        Assert.Equal("14.049.490", display.Text);
        await Ui.UntilAsync(() => server.Since(0).Contains("F Main 14049490"), "the radio");
        await Task.Delay(300);
        Assert.Equal("14.049.490", display.Text);
        Assert.Equal("144.390.000", Box(window, sub: true).Frequency.Text);
        window.Picture("receiving");
    });

    [Fact]
    public Task AFrequencyAndAModeCanBeEntered() => RunAsync(async (window, server) =>
    {
        var box = Box(window, sub: true);
        var entry = (StackPanel)box.BuildEntry()!.Content!;
        var row = (StackPanel)entry.Children[0];
        ((TextBox)row.Children[0]).Text = "145.5";
        Press(entry.Children.OfType<ButtonGrid>().Single().Children.OfType<Button>().Single(b => (string)b.Content! == "AM"));
        Press((Button)row.Children[1]);
        await Ui.UntilAsync(() => box.Frequency.Text == "145.500.000" && Part<TextBlock>(box, "ModeText").Text == "AM", "the entry");
        Assert.Contains("W MD15; 0", server.Since(0));

        ((TextBox)row.Children[0]).Text = "abc";
        Press((Button)row.Children[1]);
        Assert.Equal("Enter a frequency in MHz.", window.Find<TextBlock>("MessageText").Text);
    });

    [Fact]
    public Task TheEntryOpensOnAClick() => RunAsync(async (window, _) =>
    {
        window.Click(Box(window, sub: false).Frequency);
        await Task.Delay(100);
        window.Picture("entry");
        window.Click(Part<Button>(Box(window, sub: false), "ModeButton"));
        await Task.Delay(100);
        window.Picture("modes");
    });

    [Fact]
    public Task MemoryModeTakesAChannel() => RunAsync(async (window, server) =>
    {
        var box = Box(window, sub: false);
        Choose(Item(window.VfoMemoryMenu(), "MAIN → MEM"));
        await Ui.UntilAsync(() => Part<TextBlock>(box, "MemoryText").Text == "CH 9 CW BEACON", "the channel");
        Assert.True(window.Find<ToggleButton>("VfoMemoryButton").IsChecked);
        Assert.False(window.Find<ComboBox>("BandBox").IsEnabled);
        // The radio refuses a frequency here, so the wheel does nothing.
        var before = server.Count;
        var digit = Digit(window, box.Frequency, 1_000);
        window.MouseWheel(digit, new Vector(0, 1));

        var row = (StackPanel)((StackPanel)box.BuildEntry()!.Content!).Children[0];
        ((TextBox)row.Children[0]).Text = "12";
        Press((Button)row.Children[1]);
        await Ui.UntilAsync(() => Part<TextBlock>(box, "MemoryText").Text == "CH 12 40M SSB" && box.Frequency.Text == "7.200.000", "channel 12");
        Assert.DoesNotContain(server.Since(before), line => line.StartsWith("F ", StringComparison.Ordinal));
        window.Picture("memory");

        Choose(Item(window.VfoMemoryMenu(), "MAIN → VFO"));
        await Ui.UntilAsync(() => box.Frequency.Text == "14.047.500" && !Part<TextBlock>(box, "MemoryText").IsVisible, "the VFO again");
        Choose(Item(window.VfoMemoryMenu(), "SUB → MEM"));
        await Ui.UntilAsync(() => Part<TextBlock>(Box(window, sub: true), "MemoryText").Text == "CH 4 APRS", "SUB's channel");
    });

    [Fact]
    public Task SplitSwapAndTheTransmitSide() => RunAsync(async (window, server) =>
    {
        VfoBoxView main = Box(window, sub: false), left = Box(window, sub: true);
        window.Click(window.Find<Button>("TxSideButton"));
        await Ui.UntilAsync(() => Part<TextBlock>(left, "TxRxText").Text == "TXRX", "TX on SUB");
        Assert.Equal("TX:SUB", window.Find<Button>("TxSideButton").Content);
        window.Click(window.Find<Button>("TxSideButton"));
        await Ui.UntilAsync(() => Part<TextBlock>(main, "TxRxText").Text == "TXRX", "TX on MAIN");

        window.Click(window.Find<Button>("SwapButton"));
        await Ui.UntilAsync(() => main.Frequency.Text == "144.390.000" && left.Frequency.Text == "14.047.500", "the swap");
        Assert.True(Settings().AudioChannelsSwapped);
        window.Click(window.Find<Button>("SwapButton"));
        await Ui.UntilAsync(() => main.Frequency.Text == "14.047.500", "the swap back");
        Assert.False(Settings().AudioChannelsSwapped);

        Choose(Item((MenuFlyout)window.Find<Button>("QuickSplitButton").Flyout!, "Quick split: up 5 kHz"));
        await Ui.UntilAsync(() => Part<TextBlock>(left, "SideText").Text == "SPLIT" && left.Frequency.Text == "14.052.500", "quick split");
        Assert.Equal(("TX", "RX"), (Part<TextBlock>(left, "TxRxText").Text, Part<TextBlock>(main, "TxRxText").Text));
        Assert.False(Part<Button>(left, "ModeButton").IsEnabled);
        window.Picture("split");
        window.Click(window.Find<ToggleButton>("SplitButton"));
        await Ui.UntilAsync(() => Part<TextBlock>(left, "SideText").Text == "SUB" && left.Frequency.Text == "144.390.000", "split off");
        Assert.False(window.Find<ToggleButton>("SplitButton").IsChecked);
    });

    [Fact]
    public Task BandAndPower() => RunAsync(async (window, server) =>
    {
        var bands = window.Find<ComboBox>("BandBox");
        Assert.Equal("20m", bands.SelectedItem);
        bands.SelectedItem = "40m";
        await Ui.UntilAsync(() => Box(window, sub: false).Frequency.Text.StartsWith("7.", StringComparison.Ordinal), "40 m");

        var before = server.Count;
        var text = window.Find<TextBlock>("PowerText");
        Assert.Equal("5 W", text.Text);
        for (var i = 0; i < 5; i++)
        {
            // Not Click: five simulated mouse clicks take a Raspberry Pi longer
            // than the slider's rest, and then it rightly sends more than once.
            Press(window.Find<Button>("PowerUpButton"));
        }
        Assert.Equal("10 W", text.Text);
        await Ui.UntilAsync(() => server.Since(before).Any(line => line.StartsWith("L ", StringComparison.Ordinal)), "the power");
        await Task.Delay(300);
        // Five quick clicks, one command.
        Assert.Contains("RFPOWER 0.1", Assert.Single(server.Since(before), line => line.StartsWith("L ", StringComparison.Ordinal)));
        Assert.Equal("10 W", text.Text);
        Assert.Equal(10, window.Find<Slider>("PowerSlider").Value);
    });

    [Fact]
    public Task TheTransmittingSidesMeterShowsTheChosenReading() => RunAsync(async (window, server) =>
    {
        SMeter main = Meter(window, sub: false), sub = Meter(window, sub: true);
        await Ui.UntilAsync(() => Math.Abs(main.Fraction - SMeterScale.FractionForStrengthDb(-20)) < 0.01, "the S-meter");
        main.Select(MeterSelection.Swr);
        server.Rig.FrontPanel("key");
        await Ui.UntilAsync(() => Math.Abs(main.Fraction - SMeterScale.FractionForSwr(1.25)) < 0.01, "the SWR");
        // The fake answers "RM2" with 60 while keyed: SUB goes on showing what it hears.
        Assert.Equal(SMeterScale.FractionForStrengthDb(SMeterScale.StrengthDb(60)), sub.Fraction, 2);
        await Task.Delay(450);
        window.Picture("transmitting");
        server.Rig.FrontPanel("unkey");
        await Ui.UntilAsync(() => Math.Abs(main.Fraction - SMeterScale.FractionForStrengthDb(-20)) < 0.01, "receiving again");
        Assert.Equal(MeterSelection.Swr, Settings().MainMeter);
    });

    [Fact]
    public Task ASilentRadioDimsTheBoxesAndStopsTheControls() => RunAsync(async (window, server) =>
    {
        window.RequestedThemeVariant = ThemeVariant.Dark;
        server.RigSilent = true;
        await Ui.UntilAsync(() => window.Session.RigSilent, "the silence");
        Assert.False(window.Find<Button>("SwapButton").IsEnabled);
        Assert.False(window.Find<ComboBox>("BandBox").IsEnabled);
        Assert.Equal("14.047.500", Box(window, sub: false).Frequency.Text);
        window.Picture("radio-off-dark");
        server.RigSilent = false;
        await Ui.UntilAsync(() => window.Find<Button>("SwapButton").IsEnabled, "the radio again");
        await Task.Delay(100);
        window.Picture("receiving-dark");

        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => Box(window, sub: false).Frequency.Text == "—", "disconnecting");
    });
}
