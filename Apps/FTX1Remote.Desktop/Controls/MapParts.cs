using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FTX1RemoteWindows;

namespace FTX1Remote.Desktop.Controls;

/// What lies on a map, in every window that has one.
internal static class MapParts
{
    public static Control ZoomButtons(MapView map) => new StackPanel
    {
        Spacing = 4, Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        Children = { ZoomButton(map, "+", 1, "desktopAprs.zoomIn"), ZoomButton(map, "−", -1, "desktopAprs.zoomOut") },
    };

    /// OpenStreetMap's licence asks for this in sight.
    public static Control Credit() => new Border
    {
        Background = new SolidColorBrush(Colors.White, 0.85), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
        Child = new HyperlinkButton { Content = "© OpenStreetMap contributors", NavigateUri = new Uri("https://www.openstreetmap.org/copyright"), FontSize = 11, Padding = new Thickness(4, 1) },
    };

    private static Button ZoomButton(MapView map, string sign, int step, string key)
    {
        var button = new Button
        {
            Content = sign, Width = 36, Height = 36, FontSize = 18, Padding = default, Foreground = Brushes.Black, Background = new SolidColorBrush(Colors.White, 0.9),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(button, Loc.S(key));
        AutomationProperties.SetName(button, Loc.S(key));
        button.Click += (_, _) => map.ZoomBy(step);
        return button;
    }

    /// Black on white in every theme: the map is light too.
    public static Border Plate(Control content, HorizontalAlignment across, VerticalAlignment down)
    {
        var plate = new Border
        {
            Background = new SolidColorBrush(Colors.White, 0.94), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 8), Margin = new Thickness(8), Child = content, HorizontalAlignment = across, VerticalAlignment = down,
        };
        Avalonia.Controls.Documents.TextElement.SetForeground(plate, Brushes.Black);
        return plate;
    }
}
