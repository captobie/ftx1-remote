using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FTX1Remote.Desktop.Appearance;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// Themes, digits, the meters' styles and the license table.
public sealed class LooksTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;
    private string SettingsPath => Path.Combine(_folder, "settings.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private Task RunAsync(Func<MainWindow, Task> test, string language = "en") => Ui.RunAsync(async () =>
    {
        var before = CultureInfo.DefaultThreadCurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo(language);
        using var radio = new FakeRigctld();
        var settings = DesktopSettings.Load(SettingsPath);
        settings.Host = "127.0.0.1";
        var window = new MainWindow(settings, radio.Port, output: new FakeOutput(), audioPort: 9) { Width = 1100, Height = 800 };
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
            Looks.Apply(new DesktopSettings());
            CultureInfo.DefaultThreadCurrentUICulture = before;
        }
    });

    private static Color Solid(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
    private static Color First(IBrush? brush) => Assert.IsAssignableFrom<IGradientBrush>(brush).GradientStops[0].Color;
    private static Border Frame(MainWindow window) => window.Find<Panel>("MainBoxHost").GetVisualDescendants().OfType<Border>().First(b => b.Name == "Frame");
    private static IBrush? Face(Button button) =>
        button.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().First(p => p.Name == "PART_ContentPresenter").Background;

    [Fact]
    public Task EveryThemeReachesTheOpenWindowsAndGoesAgain() => RunAsync(async window =>
    {
        var settings = window.OpenSettings();
        settings.ThemeBox.SelectedIndex = 2;   // Default Dark
        await Task.Delay(600);
        var button = window.Find<Button>("TxSideButton");
        var (background, face, frame) = (window.Background, Face(button), Solid(Frame(window).BorderBrush));
        Assert.Equal(255, Solid(background).A);
        Assert.True(Solid(background).R < 64);
        window.Find<ToggleButton>("MenuButton").IsChecked = true;
        window.Picture("looks-default-dark");
        foreach (var theme in new[] { ThemePresets.GlossyBlack, ThemePresets.DustyRose, ThemePresets.IcyMint })
        {
            settings.ThemeBox.SelectedIndex = ThemePresets.Names.ToList().IndexOf(theme.Name);
            await Task.Delay(600);
            Assert.Equal(theme.Base == ThemeBase.Light ? ThemeVariant.Light : ThemeVariant.Dark, window.ActualThemeVariant);
            Assert.Equal(Color.Parse(theme.WindowBackground!.Colors[0]), First(window.Background));
            Assert.Equal(Color.Parse(theme.WindowBackground!.Colors[0]), First(settings.Background));
            Assert.Equal(Color.Parse(theme.ButtonBackground!.Colors[0]), First(Face(button)));
            Assert.Equal(Color.Parse(theme.ButtonCheckedBackground!.Colors[0]), First(Face(window.Find<ToggleButton>("MenuButton"))));
            Assert.Equal(Color.Parse(theme.Vfo.Border.Colors[0]), First(Frame(window).BorderBrush));
            window.Picture($"looks-{theme.Name}");
            settings.Picture($"looks-{theme.Name}-settings");
        }
        // The transmit tag is never the theme's.
        var tag = window.Find<Panel>("MainBoxHost").GetVisualDescendants().OfType<Border>().First(b => b.Name == "TxRxTag");
        Assert.Equal(Colors.Red, Solid(tag.Background));
        settings.ThemeBox.SelectedIndex = 2;
        await Task.Delay(600);
        Assert.Equal(Solid(background), Solid(window.Background));
        Assert.Equal(Solid(face), Solid(Face(button)));
        Assert.Equal(frame, Solid(Frame(window).BorderBrush));
    });

    [Fact]
    public Task TheDigitsHaveTheirOwnFontAndColour() => RunAsync(async window =>
    {
        var settings = window.OpenSettings();
        Assert.Equal(DigitFont.Inter, Looks.Current.Font);
        settings.ThemeBox.SelectedIndex = ThemePresets.Names.ToList().IndexOf("Glossy Black");
        Assert.Equal(DigitFont.SevenSegment, Looks.Current.Font);   // the theme's
        var display = window.Find<Panel>("MainBoxHost").GetVisualDescendants().OfType<Controls.FrequencyDisplay>().Single();
        var width = display.Bounds.Width;
        foreach (var font in Enum.GetValues<DigitFont>())
        {
            settings.DigitFontBox.SelectedIndex = 1 + (int)font;
            settings.DigitColorBox.SelectedIndex = 1 + (int)ButtonValueColor.Yellow;
            await Task.Delay(600);
            Assert.Equal((font, "#FFFFD700"), (Looks.Current.Font, Looks.Current.Vfo.Digits));
            Assert.Equal("#1AFFD700", Looks.Current.Vfo.UnlitSegments);
            // Each digit still answers to the wheel where it is drawn.
            Assert.Equal(width, display.Bounds.Width, 1);
            Assert.Equal((1, 100_000_000), (display.StepAt(width - 2)!.Value, display.StepAt(display.Bounds.Width * 0.06)!.Value));
            window.Picture($"digits-{font}");
        }
        Assert.NotNull(FontManager.Current.TryGetGlyphTypeface(new Typeface(new FontFamily("avares://ftx1-remote/Assets/Fonts#DSEG7 Classic")), out var glyphs) ? glyphs : null);
        Assert.Contains("DSEG7", glyphs!.FamilyName);
        var saved = DesktopSettings.Load(SettingsPath);
        Assert.Equal((DigitFont.SevenSegment, ButtonValueColor.Yellow, "Glossy Black"), (saved.DigitFont, saved.DigitColor, saved.ThemeName));
        settings.DigitFontBox.SelectedIndex = settings.DigitColorBox.SelectedIndex = 0;
        Assert.Equal((null, null), (DesktopSettings.Load(SettingsPath).DigitFont, DesktopSettings.Load(SettingsPath).DigitColor));
    });

    [Fact]
    public Task TheMetersChangeStyleAtOnce() => RunAsync(async window =>
    {
        var settings = window.OpenSettings();
        var meter = window.Find<Panel>("MainMeterHost").GetVisualDescendants().OfType<Controls.SMeter>().Single();
        var size = meter.Bounds.Size;
        Assert.Null(meter.Digital);
        settings.MeterStyleBox.SelectedIndex = (int)SMeterStyle.Unlighted;
        await Task.Delay(300);
        window.Picture("meter-unlighted");
        Assert.Null(meter.Digital);
        settings.MeterStyleBox.SelectedIndex = (int)SMeterStyle.Digital;
        await Task.Delay(300);
        window.Picture("meter-digital");
        Assert.Equal(size.Height, meter.Bounds.Height, 1);   // nothing moves
        meter.Update(-12, new(null, null, null), false);
        Assert.Equal(("S", "S7", "PO", "—", 0), (meter.Digital!.Top.Title, meter.Digital.Top.Readout, meter.Digital.Bottom!.Value.Title, meter.Digital.Bottom.Value.Readout, meter.Digital.Bottom.Value.Lit));
        meter.Update(0, new(null, null, null), false);
        Assert.Equal(("S9", 22), (meter.Digital.Top.Readout, meter.Digital.Top.Lit));
        meter.Update(60, new(null, null, null), false);
        Assert.Equal(("S9+60", 36), (meter.Digital.Top.Readout, meter.Digital.Top.Lit));
        meter.Update(null, new(10, 1.5, null), true);
        Assert.Equal(("SWR", "1.5", "PO", "10 W", true), (meter.Digital.Top.Title, meter.Digital.Top.Readout, meter.Digital.Bottom.Value.Title, meter.Digital.Bottom.Value.Readout, meter.Digital.Bottom.Value.Active));
        meter.Select(MeterSelection.Swr);
        Assert.Equal(("PO", "SWR"), (meter.Digital.Top.Title, meter.Digital.Bottom.Value.Title));
        window.Picture("meter-digital-transmit");
        Assert.Equal(SMeterStyle.Digital, DesktopSettings.Load(SettingsPath).MeterStyle);
    });

    [Fact]
    public void AnOlderVersionsThemeIsKept()
    {
        foreach (var (old, name) in new[] { ("System", "Auto"), ("Light", "Default Light"), ("Dark", "Default Dark") })
        {
            File.WriteAllText(SettingsPath, $$"""{ "Host": "radio", "Theme": "{{old}}" }""");
            var settings = DesktopSettings.Load(SettingsPath);
            Assert.Equal(("radio", name), (settings.Host, settings.ThemeName));
            settings.Save();
            // What an older version would refuse isn't written.
            Assert.DoesNotContain("\"Theme\":", File.ReadAllText(SettingsPath));
            Assert.Equal(name, DesktopSettings.Load(SettingsPath).ThemeName);
        }
        File.WriteAllText(SettingsPath, """{ "ThemeName": "Gone", "License": "gone", "CustomLicense": { "name": null, "segments": [null] } }""");
        var odd = DesktopSettings.Load(SettingsPath);
        Assert.Equal((PrivilegeChoice.Off, "Custom", 0), (odd.License, odd.CustomLicense.Name, odd.CustomLicense.Segments.Count));
    }

    private static void Type(TextBox box, string text)
    {
        box.Focus();
        box.Text = text;
        box.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
    }

    [Fact]
    public Task TheCustomLicenseIsWhatTheGateGoesBy() => RunAsync(async window =>
    {
        var session = window.Session;
        var form = window.OpenSettings().License;
        bool Allows(long hz, RigMode mode) => session.Privileges!.Allows(new TransmitSignal(hz, mode));
        form.Choice.SelectedIndex = form.Choice.ItemCount - 1;
        Assert.True(form.Empty.IsVisible);
        Assert.False(Allows(14_050_000, RigMode.Cw));   // an empty table blocks everything
        form.AddSegment.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var boxes = form.Table.Children.OfType<TextBox>().ToList();
        Type(boxes[0], "14.000");
        Type(boxes[1], "14.07");
        Assert.True(Allows(14_050_000, RigMode.Cw));
        Assert.False(Allows(14_050_000, RigMode.Usb));
        Assert.False(Allows(14_080_000, RigMode.Cw));
        form.Table.Children.OfType<CheckBox>().ElementAt(1).IsChecked = true;
        Assert.True(Allows(14_050_000, RigMode.Usb));
        // Nonsense is said and opens nothing.
        Type(boxes[1], "15x");
        var note = form.Table.Children.OfType<TextBlock>().Last();
        Assert.Equal(Loc.S("settings.license.notAFrequencyIn"), note.Text);
        Assert.False(Allows(14_080_000, RigMode.Cw));
        Type(boxes[1], "13.9");
        Assert.Equal(Loc.S("settings.license.fromIsAboveTo"), note.Text);
        Assert.False(Allows(14_050_000, RigMode.Cw));
        Type(boxes[1], "14.07");
        Assert.False(note.IsVisible);

        // Out to a file, and back in over another table.
        var file = Path.Combine(_folder, "mine.json");
        form.PickExport = _ => Task.FromResult<string?>(file);
        form.PickImport = () => Task.FromResult<string?>(file);
        form.Export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Ui.UntilAsync(() => File.Exists(file) && new FileInfo(file).Length > 0, "the export");
        form.Table.Children.Single(c => c.GetType() == typeof(Button)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(Allows(14_050_000, RigMode.Cw));
        form.Import.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Ui.UntilAsync(() => session.Privileges!.Segments.Count == 1, "the import");
        Assert.True(Allows(14_050_000, RigMode.Usb));
        File.WriteAllText(file, """{ "name": "x", "segments": [null] }""");
        form.Import.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Ui.UntilAsync(() => form.FileError.IsVisible, "the refusal");
        Assert.Single(session.Privileges!.Segments);

        // A preset replaces the table only after asking.
        form.Choice.SelectedIndex = 1;
        var preset = PrivilegePresets.ByRawValue(DesktopSettings.Load(SettingsPath).License)!;
        Assert.Equal(1 + preset.Segments.Count, form.PresetTable.RowDefinitions.Count);
        form.Copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Ui.UntilAsync(() => form.Question is { IsVisible: true }, "the question");
        form.Question!.Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Ui.UntilAsync(() => form.Question is null, "the answer");
        Assert.Single(DesktopSettings.Load(SettingsPath).CustomLicense.Segments);
        form.Copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Ui.UntilAsync(() => form.Question is { IsVisible: true }, "the question");
        form.Question!.Action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Ui.UntilAsync(() => form.Question is null, "the answer");
        var saved = DesktopSettings.Load(SettingsPath);
        Assert.Equal((PrivilegeChoice.Custom, preset.Segments.Count), (saved.License, saved.CustomLicense.Segments.Count));
        Assert.Equal(preset.Segments.Count, session.Privileges!.Segments.Count);
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("it")]
    [InlineData("fr")]
    public Task TheLicenseTableFitsInEveryLanguage(string language) => RunAsync(async window =>
    {
        var settings = window.OpenSettings();
        settings.Width = settings.MinWidth;
        var form = settings.License;
        form.Choice.SelectedIndex = 3;
        await ShowAsync("preset");
        Fits();
        form.Copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Ui.UntilAsync(() => form.Table.IsVisible, "the table");
        await ShowAsync("license");
        Fits();
        settings.ThemeBox.BringIntoView();
        await Task.Delay(300);
        settings.Picture($"appearance-{language}");

        async Task ShowAsync(string name)
        {
            settings.PollInterval.BringIntoView();
            await Task.Delay(100);
            form.Choice.BringIntoView();
            await Task.Delay(600);
            settings.Picture($"{name}-{language}");
        }
        void Fits()
        {
            foreach (var control in form.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.TemplatedParent is null && c is Button or TextBlock or TextBox or CheckBox))
            {
                var right = control.TranslatePoint(new Point(control.Bounds.Width, 0), settings)!.Value.X;
                Assert.True(right <= settings.Width + 0.5, $"{control.GetType().Name} {(control as TextBlock)?.Text}{(control as Button)?.Content} reaches {right}");
            }
        }
    }, language);
}
