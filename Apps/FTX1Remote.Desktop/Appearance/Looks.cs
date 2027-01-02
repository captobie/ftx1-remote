using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop.Appearance;

/// The frequency's font. Windows' two aren't on Linux, so here they are the app's own and
/// the system's fixed-width one.
public enum DigitFont { Inter, Monospace, SevenSegment }

/// What the drawn parts need; the rest finds its colours in the application's resources.
public sealed record Look(VfoTheme Vfo, DigitFont Font, SMeterStyle Meter);

/// Settings → Appearance: puts Core's themes into the application's resources, where every
/// window finds them, the open ones at once. The transmit tags, PTT, the meters and the
/// warnings keep their colours in every theme.
public static class Looks
{
    public const string Background = "VfoBackground", Border = "VfoBorder", BorderInactive = "VfoBorderInactive", Label = "VfoLabel",
        Mode = "VfoMode", ModeBorder = "VfoModeBorder", Callsign = "VfoCallsign", Memory = "VfoMemory", Secondary = "VfoSecondary";

    /// The boxes without a colour theme.
    private static readonly VfoTheme Plain = new()
    {
        BorderInactive = ThemeFill.Solid("#FF808080"), Callsign = "#FFFFFFFF", Secondary = "#FFD3D3D3", UnlitSegments = "#1AFFFFFF",
    };
    private static ResourceDictionary? _theme;

    public static Look Current { get; private set; } = new(Plain, DigitFont.Inter, SMeterStyle.Lighted);

    public static string DisplayName(this DigitFont font) => font switch
    {
        DigitFont.Monospace => "Monospace",
        DigitFont.SevenSegment => Loc.S("vfoDigitFont.sevenSegment"),
        _ => "Inter",
    };

    public static void Apply(DesktopSettings settings)
    {
        var app = Application.Current!;
        var isAuto = ThemePresets.All.All(theme => theme.Name != settings.ThemeName);
        var theme = ThemePresets.Resolve(settings.ThemeName, systemIsDark: true);
        var plain = theme == ThemePresets.DefaultDark || theme == ThemePresets.DefaultLight;
        var vfo = (plain ? Plain : theme.Vfo).WithDigits(settings.DigitColor);
        Current = new(vfo, settings.DigitFont ?? (vfo.DigitFont == VfoDigitFont.SevenSegment ? DigitFont.SevenSegment : DigitFont.Inter), settings.MeterStyle);

        app.RequestedThemeVariant = isAuto ? ThemeVariant.Default : theme.Base == ThemeBase.Light ? ThemeVariant.Light : ThemeVariant.Dark;
        var resources = Resources(theme, vfo);
        var merged = app.Resources.MergedDictionaries;
        if (_theme is not null && merged.IndexOf(_theme) is var at and >= 0)
        {
            merged[at] = resources;
        }
        else
        {
            merged.Add(resources);
        }
        _theme = resources;
        AppLog.Write($"theme: {(isAuto ? ThemePresets.Auto : theme.Name)}");
    }

    /// The black of the VFO boxes around a frequency elsewhere.
    public static Border Display(Control content) => new()
    {
        CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 0), Child = content,
        [!Avalonia.Controls.Border.BackgroundProperty] = new DynamicResourceExtension(Background),
    };

    public static IBrush Brush(string color) => new SolidColorBrush(ToColor(ThemeColor.Parse(color))).ToImmutable();

    private static Color ToColor(ThemeColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);

    private static IBrush Brush(ThemeFill fill)
    {
        var stops = fill.Stops();
        if (stops.Count == 1)
        {
            return new SolidColorBrush(ToColor(stops[0].Color)).ToImmutable();
        }
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
        };
        brush.GradientStops.AddRange(stops.Select(stop => new GradientStop(ToColor(stop.Color), stop.Offset)));
        return brush.ToImmutable();
    }

    private static ResourceDictionary Resources(ThemeDefinition theme, VfoTheme vfo)
    {
        var resources = new ResourceDictionary();
        void Fill(ThemeFill? fill, params IEnumerable<string> keys)
        {
            if (fill is not null)
            {
                var brush = Brush(fill);
                foreach (var key in keys)
                {
                    resources[key] = brush;
                }
            }
        }
        void Solid(string? color, params IEnumerable<string> keys) => Fill(color is null ? null : ThemeFill.Solid(color), keys);

        Fill(vfo.Background, Background);
        Fill(vfo.Border, Border);
        Fill(vfo.BorderInactive, BorderInactive);
        Solid(vfo.Label, Label);
        Solid(vfo.Mode, Mode);
        Solid(vfo.ModeBorder, ModeBorder);
        Solid(vfo.Callsign, Callsign);
        Solid(vfo.MemoryChannel, Memory);
        Solid(vfo.Secondary, Secondary);

        string[] states = ["", "PointerOver", "Pressed"];
        IEnumerable<string> Buttons(string part, string state) => new[] { "Button", "ToggleButton", "RepeatButton" }.Select(kind => kind + part + state);
        // A toggle that is on, and the app's filled buttons.
        IEnumerable<string> On(string part, string state) => [$"ToggleButton{part}Checked{state}", $"AccentButton{part}{state}"];

        Fill(theme.WindowBackground, "SystemRegionBrush");   // what FluentTheme paints a window with
        Fill(theme.PanelBackground, "FlyoutPresenterBackground", "MenuFlyoutPresenterBackground", "ComboBoxDropDownBackground");
        Fill(theme.ButtonBackground, Buttons("Background", ""));
        Fill(theme.ButtonBackgroundHover, Buttons("Background", "PointerOver"));
        Fill(theme.ButtonBackgroundPressed, Buttons("Background", "Pressed"));
        Fill(theme.ButtonBackgroundDisabled, Buttons("Background", "Disabled").Concat(On("Background", "Disabled")));
        Fill(theme.ButtonBorder, states.SelectMany(state => Buttons("BorderBrush", state).Concat(On("BorderBrush", state))));
        Solid(theme.ButtonForeground, states.SelectMany(state => Buttons("Foreground", state)));
        Solid(theme.ButtonForegroundDisabled, Buttons("Foreground", "Disabled").Concat(On("Foreground", "Disabled")));
        Fill(theme.ButtonCheckedBackground, On("Background", ""));
        Fill(theme.ButtonCheckedBackgroundHover, On("Background", "PointerOver"));
        Fill(theme.ButtonCheckedBackgroundPressed, On("Background", "Pressed"));
        Solid(theme.ButtonCheckedForeground, states.SelectMany(state => On("Foreground", state)));
        if (theme.Accent is { } accent)
        {
            Solid(accent, states.SelectMany(state => new[]
            {
                "SliderTrackValueFill" + state, "SliderThumbBackground" + state, "ToggleSwitchFillOn" + state,
                "CheckBoxCheckBackgroundFillChecked" + state, "CheckBoxCheckBackgroundStrokeChecked" + state,
            }));
            Solid(accent, "TabItemHeaderSelectedPipeFill", "SystemControlHighlightAccentBrush", "TextControlBorderBrushFocused");
            // What is left takes these: a selected row, a menu's check mark.
            foreach (var key in new[] { "", "Dark1", "Dark2", "Dark3", "Light1", "Light2", "Light3" })
            {
                resources["SystemAccentColor" + key] = ToColor(ThemeColor.Parse(accent));
            }
        }
        return resources;
    }
}
