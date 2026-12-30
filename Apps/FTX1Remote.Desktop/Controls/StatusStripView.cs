using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1RemoteWindows.Models;

namespace FTX1Remote.Desktop.Controls;

/// The radio's on-screen indicators as two rows of lamps, as in the Windows app.
public sealed class StatusStripView : UserControl
{
    private static readonly IBrush Lit = new SolidColorBrush(Color.FromRgb(0, 103, 192)), Dark = new SolidColorBrush(Color.FromArgb(0x28, 0x80, 0x80, 0x80));

    private readonly List<(Border Lamp, TextBlock Text)> _lamps = [];
    private readonly DispatcherTimer _blink = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private IReadOnlyList<RigStatusItem> _items = [];

    public StatusStripView()
    {
        var kinds = Enum.GetValues<RigStatusKind>();
        var grid = new UniformGrid { Rows = 2, Columns = (kinds.Length + 1) / 2, RowSpacing = 3, ColumnSpacing = 3 };
        foreach (var _ in kinds)
        {
            var text = new TextBlock { FontSize = 12, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            // One width, for the longest label, so a changing one moves nothing.
            var lamp = new Border { Child = text, Width = 50, Padding = new Thickness(2, 2, 2, 3), CornerRadius = new CornerRadius(4) };
            _lamps.Add((lamp, text));
            grid.Children.Add(lamp);
        }
        Content = grid;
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
        DetachedFromVisualTree += (_, _) => _blink.Stop();
        Show(RigStatusItem.Items(new RigState()));
    }

    internal IEnumerable<string> LitLabels => _items.Where(item => item.IsOn).Select(item => item.Label);

    public void Show(IReadOnlyList<RigStatusItem> items)
    {
        if (items.SequenceEqual(_items))
        {
            return;
        }
        _items = items;
        for (var i = 0; i < items.Count; i++)
        {
            var (lamp, text) = _lamps[i];
            lamp.Background = items[i].IsOn ? Lit : Dark;
            if (items[i].IsOn)
            {
                text.Foreground = Brushes.White;
            }
            else
            {
                text.ClearValue(TextBlock.ForegroundProperty);
            }
            text.Opacity = items[i].IsOn ? 1 : 0.45;
            text.Text = items[i].Label;
            if (!items[i].IsBlinking)
            {
                lamp.Opacity = 1;
            }
            AutomationProperties.SetName(text, items[i].IsOn ? $"{items[i].Label} ✓" : items[i].Label);
        }
        _blink.IsEnabled = items.Any(item => item.IsBlinking);
    }
}
