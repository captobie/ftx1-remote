using FTX1RemoteWindows.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FTX1RemoteWindows.Controls;

/// The rig's on-screen status indicators as one row of lamps — lit when
/// active, dim when not. Display only; the Mac's RigStatusStrip. The lamp
/// looks are App.xaml's RigLamp styles, so they follow the theme.
public sealed class RigStatusStrip : UserControl
{
    private readonly List<(Border Lamp, TextBlock Text)> _lamps = [];
    private readonly DispatcherTimer _blink = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private IReadOnlyList<RigStatusItem> _items = [];

    public RigStatusStrip()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        foreach (var _ in Enum.GetValues<RigStatusKind>())
        {
            var text = new TextBlock
            {
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            // Wide enough for the longest label in a cell, so a lamp
            // changing text ("+/−" to "ARS") doesn't move its neighbours.
            var lamp = new Border { Child = text, MinWidth = 38, Padding = new Thickness(4, 2, 4, 3), CornerRadius = new CornerRadius(4) };
            _lamps.Add((lamp, text));
            panel.Children.Add(lamp);
        }
        Content = panel;

        _blink.Tick += (_, _) =>
        {
            for (var i = 0; i < _items.Count; i++)
            {
                if (_items[i].IsBlinking)
                {
                    _lamps[i].Lamp.Opacity = _lamps[i].Lamp.Opacity < 1 ? 1 : 0.3;
                }
            }
        };
        Unloaded += (_, _) => _blink.Stop();
    }

    public void Show(IReadOnlyList<RigStatusItem> items)
    {
        // Called after every poll; usually nothing has changed.
        if (items.SequenceEqual(_items))
        {
            return;
        }
        _items = items;
        for (var i = 0; i < items.Count; i++)
        {
            var (lamp, text) = _lamps[i];
            var state = items[i].IsOn ? "On" : "Off";
            lamp.Style = (Style)Application.Current.Resources[$"RigLamp{state}Style"];
            text.Style = (Style)Application.Current.Resources[$"RigLampText{state}Style"];
            text.Text = items[i].Label;
            if (!items[i].IsBlinking)
            {
                lamp.Opacity = 1;
            }
            // Color alone doesn't say which are lit to a screen reader.
            AutomationProperties.SetName(text, items[i].IsOn ? $"{items[i].Label} ✓" : items[i].Label);
        }
        if (items.Any(item => item.IsBlinking))
        {
            _blink.Start();
        }
        else
        {
            _blink.Stop();
        }
    }
}
