using FTX1RemoteWindows.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FTX1RemoteWindows.Controls;

/// The rig's on-screen status indicators as two rows of lamps — lit when
/// active, dim when not: LOCK, FINE and the receive settings under the rest.
/// Display only; the Mac's RigStatusStrip. The lamp
/// looks are App.xaml's RigLamp styles, so they follow the theme.
public sealed class RigStatusStrip : UserControl
{
    private readonly List<(Border Lamp, TextBlock Text)> _lamps = [];
    private readonly DispatcherTimer _blink = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private IReadOnlyList<RigStatusItem> _items = [];

    public RigStatusStrip()
    {
        var first = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        var second = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        var panel = new StackPanel { Spacing = 3 };
        panel.Children.Add(first);
        panel.Children.Add(second);
        foreach (var kind in Enum.GetValues<RigStatusKind>())
        {
            var text = new TextBlock
            {
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            // One width, wide enough for the longest label ("AGC-A"), so the
            // two rows line up and a changing label moves nothing.
            var lamp = new Border { Child = text, Width = 48, Padding = new Thickness(4, 2, 4, 3), CornerRadius = new CornerRadius(4) };
            _lamps.Add((lamp, text));
            (RigStatusItem.IsSecondRow(kind) ? second : first).Children.Add(lamp);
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
