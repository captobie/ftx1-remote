using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FTX1RemoteWindows.Controls;

/// The display drop-down and the 3D view's shape (a flyout) — the Mac's
/// LocalSDRDisplayControls.
public sealed class KiwiDisplayControls : UserControl
{
    private readonly KiwiWaterfallView _view;
    private readonly ComboBox _modes = new();
    private readonly Button _settingsButton = new();
    private readonly List<Action> _refreshers = [];
    private bool _suppress;

    public KiwiDisplayControls(KiwiWaterfallView view)
    {
        _view = view;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var (mode, label) in new[]
        {
            (KiwiDisplayMode.Waterfall, Loc.S("localSdr.display.flat")),
            (KiwiDisplayMode.Scope, Loc.S("localSdr.display.scope")),
            (KiwiDisplayMode.ScopeBoth, Loc.S("localSdr.display.scopeBoth")),
            (KiwiDisplayMode.Panadapter, "3D"),
            (KiwiDisplayMode.Both, Loc.S("localSdr.display.both")),
        })
        {
            _modes.Items.Add(new ComboBoxItem { Content = label, Tag = mode });
        }
        ToolTipService.SetToolTip(_modes, Loc.S("localSdr.display.help"));
        AutomationProperties.SetName(_modes, Loc.S("localSdr.display.label"));
        _modes.SelectionChanged += (_, _) =>
        {
            if (!_suppress && _modes.SelectedItem is ComboBoxItem { Tag: KiwiDisplayMode mode })
            {
                AppSettings.LocalSdr.Display = mode;
                Save();
                Refresh();
            }
        };
        row.Children.Add(_modes);
        _settingsButton.Content = new FontIcon { Glyph = "", FontSize = 14 };
        _settingsButton.Margin = new Thickness(4, 0, 0, 0);
        ToolTipService.SetToolTip(_settingsButton, Loc.S("localSdr.panadapter.settings"));
        AutomationProperties.SetName(_settingsButton, Loc.S("localSdr.panadapter.settings"));
        _settingsButton.Flyout = new Flyout { Content = BuildSettings() };
        row.Children.Add(_settingsButton);
        Content = row;
        Refresh();
    }

    private FrameworkElement BuildSettings()
    {
        var panel = new StackPanel { Spacing = 8, Width = 280 };
        panel.Children.Add(Knob("localSdr.panadapter.depth", KiwiPanadapterProjection.DepthMin, KiwiPanadapterProjection.DepthMax, 4,
                                s => s.PanadapterDepth, (s, v) => s.PanadapterDepth = (int)Math.Round(v), v => $"{v:0}"));
        panel.Children.Add(Knob("localSdr.panadapter.tilt", KiwiPanadapterProjection.RiseMin, KiwiPanadapterProjection.RiseMax, 0.05,
                                s => s.PanadapterRise, (s, v) => s.PanadapterRise = v, Percent));
        panel.Children.Add(Knob("localSdr.panadapter.height", KiwiPanadapterProjection.HeightMin, KiwiPanadapterProjection.HeightMax, 0.05,
                                s => s.PanadapterHeight, (s, v) => s.PanadapterHeight = v, Percent));
        // Shown as how much narrower the back is.
        panel.Children.Add(Knob("localSdr.panadapter.perspective", KiwiPanadapterProjection.BackScaleMin, KiwiPanadapterProjection.BackScaleMax, 0.05,
                                s => s.PanadapterBackScale, (s, v) => s.PanadapterBackScale = v, v => Percent(1 - v)));
        var reset = new Button { Content = Loc.S("localSdr.panadapter.reset") };
        reset.Click += (_, _) =>
        {
            var settings = AppSettings.LocalSdr;
            settings.PanadapterDepth = KiwiPanadapterProjection.StandardDepth;
            settings.PanadapterRise = KiwiPanadapterProjection.StandardRise;
            settings.PanadapterHeight = KiwiPanadapterProjection.StandardHeight;
            settings.PanadapterBackScale = KiwiPanadapterProjection.StandardBackScale;
            Save();
            Refresh();
        };
        panel.Children.Add(reset);
        return panel;
    }

    private static string Percent(double value) => $"{Math.Round(value * 100):0} %";

    private FrameworkElement Knob(string labelKey, double min, double max, double step,
                                  Func<AppSettings.LocalSdrData, double> get,
                                  Action<AppSettings.LocalSdrData, double> set, Func<double, string> format)
    {
        var box = new StackPanel();
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = Loc.S(labelKey) });
        var readout = new TextBlock { FontFamily = new FontFamily("Consolas") };
        Grid.SetColumn(readout, 1);
        header.Children.Add(readout);
        box.Children.Add(header);
        // The step has to be set before the range, or the minimum isn't on it.
        var slider = new Slider { StepFrequency = step, SmallChange = step, Maximum = max, Minimum = min, IsThumbToolTipEnabled = false };
        AutomationProperties.SetName(slider, Loc.S(labelKey));
        slider.ValueChanged += (_, e) =>
        {
            readout.Text = format(e.NewValue);
            if (!_suppress)
            {
                set(AppSettings.LocalSdr, e.NewValue);
                Save();
            }
        };
        box.Children.Add(slider);
        _refreshers.Add(() =>
        {
            slider.Value = get(AppSettings.LocalSdr);
            readout.Text = format(slider.Value);
        });
        return box;
    }

    private void Save()
    {
        AppSettings.SaveLocalSdr();
        _view.ApplyDisplaySettings();
    }

    private void Refresh()
    {
        _suppress = true;
        try
        {
            var display = AppSettings.LocalSdr.Display;
            _modes.SelectedItem = _modes.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is KiwiDisplayMode m && m == display);
            // The settings are the 3D view's.
            _settingsButton.IsEnabled = display is KiwiDisplayMode.Panadapter or KiwiDisplayMode.Both;
            foreach (var refresh in _refreshers)
            {
                refresh();
            }
        }
        finally
        {
            _suppress = false;
        }
    }
}
