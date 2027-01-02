using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop.Controls;

/// Which pictures the SDR window shows, and the 3D view's shape.
public sealed class SdrDisplayPanel : StackPanel
{
    private static readonly KiwiDisplayMode[] Order =
        [KiwiDisplayMode.Waterfall, KiwiDisplayMode.Scope, KiwiDisplayMode.ScopeBoth, KiwiDisplayMode.Panadapter, KiwiDisplayMode.Both];

    private readonly LocalSdrData _settings;
    private readonly List<Action> _refreshers = [];
    private bool _updating;

    internal ComboBox Mode { get; } = new()
    {
        ItemsSource = new[] { Loc.S("localSdr.display.flat"), Loc.S("localSdr.display.scope"), Loc.S("localSdr.display.scopeBoth"), "3D", Loc.S("localSdr.display.both") },
    };
    internal Button Shape { get; } = new() { Content = "3D …" };
    internal Dictionary<string, Slider> Knobs { get; } = [];
    internal Button Reset { get; } = new() { Content = Loc.S("localSdr.panadapter.reset") };

    public event Action? Changed;

    public SdrDisplayPanel(LocalSdrData settings)
    {
        _settings = settings;
        (Orientation, Spacing) = (Orientation.Horizontal, 6);
        ToolTip.SetTip(Mode, Loc.S("localSdr.display.help"));
        AutomationProperties.SetName(Mode, Loc.S("localSdr.display.label"));
        ToolTip.SetTip(Shape, Loc.S("localSdr.panadapter.settings"));
        AutomationProperties.SetName(Shape, Loc.S("localSdr.panadapter.settings"));
        var knobs = new StackPanel { Spacing = 8, Width = 260 };
        knobs.Children.Add(Knob("depth", Loc.S("localSdr.panadapter.depth"), KiwiPanadapterProjection.DepthMin, KiwiPanadapterProjection.DepthMax, 4, s => s.PanadapterDepth, (s, v) => s.PanadapterDepth = (int)Math.Round(v), v => $"{v:0}"));
        knobs.Children.Add(Knob("tilt", Loc.S("localSdr.panadapter.tilt"), KiwiPanadapterProjection.RiseMin, KiwiPanadapterProjection.RiseMax, 0.05, s => s.PanadapterRise, (s, v) => s.PanadapterRise = v, Percent));
        knobs.Children.Add(Knob("height", Loc.S("localSdr.panadapter.height"), KiwiPanadapterProjection.HeightMin, KiwiPanadapterProjection.HeightMax, 0.05, s => s.PanadapterHeight, (s, v) => s.PanadapterHeight = v, Percent));
        // Shown as how much narrower the back is.
        knobs.Children.Add(Knob("perspective", Loc.S("localSdr.panadapter.perspective"), KiwiPanadapterProjection.BackScaleMin, KiwiPanadapterProjection.BackScaleMax, 0.05, s => s.PanadapterBackScale, (s, v) => s.PanadapterBackScale = v, v => Percent(1 - v)));
        knobs.Children.Add(Reset);
        Shape.Flyout = new Flyout { Content = knobs, Placement = PlacementMode.Top };
        Children.AddRange([Mode, Shape]);

        Mode.SelectionChanged += (_, _) => ByHand(() => _settings.Display = Order[Math.Max(0, Mode.SelectedIndex)]);
        Reset.Click += (_, _) => ByHand(() => (_settings.PanadapterDepth, _settings.PanadapterRise, _settings.PanadapterHeight, _settings.PanadapterBackScale) =
            (KiwiPanadapterProjection.StandardDepth, KiwiPanadapterProjection.StandardRise, KiwiPanadapterProjection.StandardHeight, KiwiPanadapterProjection.StandardBackScale));
        Refresh();
    }

    private static string Percent(double value) => $"{Math.Round(value * 100):0} %";

    private void ByHand(Action take)
    {
        if (!_updating)
        {
            take();
            Refresh();
            Changed?.Invoke();
        }
    }

    private Control Knob(string key, string name, double min, double max, double step, Func<LocalSdrData, double> get, Action<LocalSdrData, double> set, Func<double, string> format)
    {
        var reading = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right };
        var slider = Knobs[key] = new Slider { Minimum = min, Maximum = max, SmallChange = step, LargeChange = step, TickFrequency = step, IsSnapToTickEnabled = true, Margin = new Thickness(0, -6) };
        AutomationProperties.SetName(slider, name);
        slider.ValueChanged += (_, e) => ByHand(() => set(_settings, e.NewValue));
        _refreshers.Add(() =>
        {
            slider.Value = get(_settings);
            reading.Text = format(slider.Value);
        });
        return new StackPanel { Children = { new Panel { Children = { new TextBlock { Text = name }, reading } }, slider } };
    }

    private void Refresh()
    {
        _updating = true;
        Mode.SelectedIndex = Array.IndexOf(Order, _settings.Display);
        Shape.IsEnabled = _settings.Display is KiwiDisplayMode.Panadapter or KiwiDisplayMode.Both;
        foreach (var refresh in _refreshers)
        {
            refresh();
        }
        _updating = false;
    }
}
