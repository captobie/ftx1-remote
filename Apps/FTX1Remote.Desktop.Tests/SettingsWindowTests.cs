using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

public sealed class SettingsWindowTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;
    private string SettingsPath => Path.Combine(_folder, "settings.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private Task RunAsync(Func<MainWindow, Task> test) => Ui.RunAsync(async () =>
    {
        using var radio = new FakeRigctld();
        var settings = DesktopSettings.Load(SettingsPath);
        settings.Host = "127.0.0.1";
        var window = new MainWindow(settings, radio.Port, output: new FakeOutput(), audioPort: 9);
        window.Show();
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => window.Session.State.SubMode is not null && window.Find<Slider>("PowerSlider").IsEnabled, "the first polls");
        try
        {
            await test(window);
        }
        finally
        {
            window.Close();
            await Ui.UntilAsync(() => !window.IsVisible, "the window to close");
            Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
        }
    });

    [Fact]
    public async Task AllAppliesAtOnceAndIsKept()
    {
        await RunAsync(window =>
        {
            var settings = window.OpenSettings();
            Assert.Same(settings, window.OpenSettings());
            settings.SquelchTail.Value = 0.7;
            Assert.Equal(0.7, window.Audio.Main.SquelchHangSeconds, 3);
            Assert.Equal(0.7, window.Audio.Sub.SquelchHangSeconds, 3);
            settings.PollInterval.Value = 900;
            settings.SlowPollEvery.Value = 4;
            Assert.Equal((900, 4), (window.Session.Options.PollIntervalMs(), window.Session.Options.SlowPollEvery()));
            settings.ThemeBox.SelectedIndex = 2;
            Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Dark, settings.ActualThemeVariant);
            settings.Picture("settings-dark");
            window.Picture("main-dark");
            var saved = DesktopSettings.Load(SettingsPath);
            Assert.Equal((0.7, 900, 4, "Default Dark"), (saved.SquelchTailSeconds, saved.PollIntervalMs, saved.SlowPollEvery, saved.ThemeName));
            return Task.CompletedTask;
        });
        await RunAsync(window =>
        {
            Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
            Assert.Equal(900, window.Session.Options.PollIntervalMs());
            return Task.CompletedTask;
        });
    }

    /// Every language at three sizes: no control past the window's edges or over
    /// another, and PTT in view.
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("it")]
    [InlineData("fr")]
    public async Task FitsSmallScreens(string language)
    {
        var before = CultureInfo.DefaultThreadCurrentUICulture;
        try
        {
            await RunAsync(async window =>
            {
                window.Click(window.Find<ToggleButton>("MenuButton"));
                window.Click(window.Find<ToggleButton>("FilterButton"));
                window.Click(window.Find<ToggleButton>("ScopeButton"));
                foreach (var (width, height) in new[] { (1500, 800), (1000, 700), (800, 450), (700, 400) })
                {
                    (window.Width, window.Height) = (width, height);
                    await Task.Delay(50);
                    window.Picture($"size-{language}-{width}");
                    var ptt = Bounds(window, window.Find<Border>("PttButton"));
                    Assert.True(ptt.Bottom <= height, $"{width}: PTT ends at {ptt.Bottom}");
                    var controls = window.GetVisualDescendants().OfType<Control>()
                        .Where(c => c.IsEffectivelyVisible && c.TemplatedParent is null && c is Button or TextBlock or ComboBox or Slider or TextBox).ToList();
                    foreach (var control in controls)
                    {
                        var at = Bounds(window, control);
                        Assert.True(at.Left >= 0 && at.Right <= width + 0.5, $"{width}: {control.GetType().Name} {control.Name} {(control as TextBlock)?.Text} reaches {at.Left}…{at.Right}");
                    }
                    var row = window.Find<StackPanel>("SideButtons");
                    var sides = Bounds(window, row);
                    foreach (var box in new[] { "SubBoxHost", "MainBoxHost" })
                    {
                        Assert.False(sides.Intersects(Bounds(window, window.Find<Panel>(box)).Deflate(1)), $"{width}: the buttons cover {box}");
                    }
                }
                window.OpenSettings().Picture($"settings-{language}");
            }, language);
        }
        finally
        {
            CultureInfo.DefaultThreadCurrentUICulture = before;
        }
    }

    private Task RunAsync(Func<MainWindow, Task> test, string language) => Ui.RunAsync(() =>
    {
        CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo(language);
        return Task.CompletedTask;
    }).ContinueWith(_ => RunAsync(async window =>
    {
        CultureInfo.CurrentUICulture = new CultureInfo(language);
        await test(window);
    })).Unwrap();

    private static Rect Bounds(Window window, Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
}
