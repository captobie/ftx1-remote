using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// The MENU section, the lamps and HOME through the window. What each button sends is
/// in the shared tests (MenuCellsTests).
public sealed class MenuGridTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;
    private string SettingsPath => Path.Combine(_folder, "settings.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private Task RunAsync(Func<MainWindow, FakeRigctld, Task> test) => Ui.RunAsync(async () =>
    {
        using var radio = new FakeRigctld();
        radio.Rig.FrontPanel("main usb");   // in CW the radio doesn't answer MIC GAIN
        var settings = DesktopSettings.Load(SettingsPath);
        settings.Host = "127.0.0.1";
        var window = new MainWindow(settings, radio.Port, output: new FakeOutput(), audioPort: 9);
        window.Session.Options.PollIntervalMs = () => 50;
        window.Session.Options.SlowPollEvery = () => 2;
        window.Height = 1000;
        window.Show();
        window.Find<ToggleButton>("MenuButton").IsChecked = true;
        try
        {
            await test(window, radio);
        }
        finally
        {
            window.Close();
            await Ui.UntilAsync(() => !window.IsVisible, "the window to close");
        }
    });

    private static async Task ConnectAsync(MainWindow window)
    {
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => window.Session.State.SubMode is not null && window.Session.State.MicGain is not null, "the first reads");
    }

    private static Button Cell(MainWindow window, string top) => window.Menu.Buttons.Single(b => b.Cell.Top == top).Button;

    private static string Text(Button button) => string.Join('|', button.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    [Fact]
    public Task ButtonsAndStepperReachTheRadio() => RunAsync(async (window, radio) =>
    {
        Assert.False(Cell(window, "ATT").IsEffectivelyEnabled);
        await ConnectAsync(window);
        window.Picture("menu-ssb");
        window.Click(Cell(window, "ATT"));
        Assert.Equal("ATT|ON", Text(Cell(window, "ATT")));
        Assert.Contains("ATT", window.Status.LitLabels);
        await Ui.UntilAsync(() => radio.Since(0).Contains("W RA01; 0"), "ATT");

        var gain = window.Session.State.MicGain!.Value;
        window.Click(Cell(window, "MIC GAIN"));
        var up = ((StackPanel)((Flyout)Cell(window, "MIC GAIN").Flyout!).Content!).Children.OfType<RepeatButton>().Last();
        window.Picture("menu-stepper");
        up.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Ui.UntilAsync(() => radio.Since(0).Contains($"W MG{gain + 1:000}; 0"), "MIC GAIN");
        Assert.Equal($"MIC GAIN|{gain + 1}", Text(Cell(window, "MIC GAIN")));
    });

    [Fact]
    public Task PagesAndHome() => RunAsync(async (window, radio) =>
    {
        await ConnectAsync(window);
        window.Click(Cell(window, "▶"));
        Assert.Equal(MenuPage.Cw, window.Session.Menu.Page);
        await Ui.UntilAsync(() => window.Session.State.CwSpeedWpm is not null, "the CW page's reads");
        window.Picture("menu-cw");
        window.Click(Cell(window, "▶"));
        await Ui.UntilAsync(() => window.Session.State.SquelchType is not null && window.Session.State.CtcssToneIndex is not null, "the FM page's reads");
        window.Picture("menu-fm");

        var settings = window.OpenSettings();
        settings.HomeBoxes[0].Text = "50";
        settings.HomeBoxes[0].RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
        Assert.True(settings.HomeError.IsVisible);
        Assert.Equal("29.600000", settings.HomeBoxes[0].Text);
        settings.HomeBoxes[0].Text = "14.300";
        settings.HomeBoxes[0].RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
        Assert.False(settings.HomeError.IsVisible);
        Assert.Equal(14_300_000, DesktopSettings.Load(SettingsPath).HomeFrequencies["HF"]);
        settings.Close();
        window.Click(window.Menu.Buttons.Single(b => b.Cell.Bottom() == "HOME").Button);
        await Ui.UntilAsync(() => window.Session.State.FrequencyHz == 14_300_000, "HOME");
    });

    [Fact]
    public Task MoxGoesByTheLockAndClosingEndsIt() => RunAsync(async (window, radio) =>
    {
        await ConnectAsync(window);
        await window.Session.SetMainFrequencyAsync(14_250_000);
        await Ui.UntilAsync(() => window.Session.State.FrequencyHz == 14_250_000, "the frequency");
        Assert.False(Cell(window, "MOX").IsEnabled);
        Assert.False(Cell(window, "ANT TUNE").IsEnabled);
        window.Click(window.Find<ToggleButton>("TransmitButton"));
        Assert.True(Cell(window, "ANT TUNE").IsEnabled);
        window.Click(Cell(window, "MOX"));
        await Ui.UntilAsync(() => radio.Since(0).Contains("W MX1; 0"), "MOX");
        window.Close();
        await Ui.UntilAsync(() => !window.IsVisible, "the window to close");
        Assert.Contains("W MX0; 0", radio.Since(0));
    });

    [Fact]
    public async Task TheSectionStaysAsItWasAndGoesBesideInAWideWindow()
    {
        await RunAsync(async (window, _) =>
        {
            await ConnectAsync(window);
            var section = window.Find<Panel>("MenuSection");
            Assert.Equal((3, 0), (Grid.GetRow(section), Grid.GetColumn(section)));
            window.Width = 1500;
            await Task.Delay(50);
            Assert.Equal((0, 1), (Grid.GetRow(section), Grid.GetColumn(section)));
            window.Picture("menu-wide");
        });
        Assert.True(DesktopSettings.Load(SettingsPath).ShowsMenu);
        await RunAsync((window, _) =>
        {
            window.Click(window.Find<ToggleButton>("MenuButton"));
            Assert.False(window.Find<Panel>("MenuSection").IsVisible);
            return Task.CompletedTask;
        });
        Assert.False(DesktopSettings.Load(SettingsPath).ShowsMenu);
    }
}
