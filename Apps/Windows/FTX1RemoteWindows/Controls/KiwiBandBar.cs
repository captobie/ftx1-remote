using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Settings;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace FTX1RemoteWindows.Controls;

/// The band bar over the SDR's waterfall: Core's KiwiBandBarLayout, drawn. Redrawn only
/// when the view (start, zoom, width) or the license choice changes.
public sealed class KiwiBandBar : UserControl
{
    public const double BarHeight = KiwiBandBarLayout.Height;

    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Colors.Black), Height = BarHeight };
    private readonly Dictionary<(string Text, double Size), double> _widths = [];
    private (KiwiWaterfallGeometry Geometry, int Start, int Zoom, double Width, bool Technician)? _drawn;

    public KiwiBandBar()
    {
        Height = BarHeight;
        Content = _canvas;
        _canvas.SizeChanged += (_, e) => _canvas.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        ToolTipService.SetToolTip(this, Loc.S("localSdr.bandBar.help"));
    }

    public void Clear()
    {
        _canvas.Children.Clear();
        _drawn = null;
    }

    public static bool ShowsTechnician => KiwiBandBarLayout.ShowsTechnician(AppSettings.LicensePrivileges);

    public void Update(KiwiWaterfallGeometry geometry, int start, int zoom, double width, bool showsTechnician)
    {
        if (width <= 0)
        {
            Clear();
            return;
        }
        var key = (geometry, start, zoom, width, showsTechnician);
        if (_drawn == key)
        {
            return;
        }
        _drawn = key;
        _canvas.Children.Clear();
        _canvas.Width = width;

        foreach (var item in KiwiBandBarLayout.Place(geometry, start, zoom, width, showsTechnician, Measure))
        {
            switch (item)
            {
                case BandBarBox box:
                    Draw(box);
                    break;
                case BandBarText text:
                    Draw(text);
                    break;
            }
        }
    }

    private static SolidColorBrush Brush(SdrColor color) => new(Color.FromArgb(color.A, color.R, color.G, color.B));

    private void Draw(BandBarBox item)
    {
        var box = new Rectangle
        {
            Width = item.Width,
            Height = item.Height,
            RadiusX = item.Radius,
            RadiusY = item.Radius,
            Fill = Brush(item.Fill),
            IsHitTestVisible = false,
        };
        if (item.Stroke is { } stroke)
        {
            box.Stroke = Brush(stroke);
            box.StrokeThickness = 1;
        }
        Canvas.SetLeft(box, item.X);
        Canvas.SetTop(box, item.Y);
        _canvas.Children.Add(box);
        if (!item.Hatched)
        {
            return;
        }
        var hatch = new Canvas
        {
            Width = item.Width,
            Height = item.Height,
            Clip = new RectangleGeometry { Rect = new Rect(0, 0, item.Width, item.Height) },
            IsHitTestVisible = false,
        };
        var brush = Brush(item.Stroke!.Value with { A = 204 });
        for (var lineX = Math.Floor(item.X / 6) * 6 - item.Height; lineX < item.X + item.Width; lineX += 6)
        {
            hatch.Children.Add(new Line
            {
                X1 = lineX - item.X,
                Y1 = item.Height,
                X2 = lineX - item.X + item.Height,
                Y2 = 0,
                Stroke = brush,
                StrokeThickness = 1,
            });
        }
        Canvas.SetLeft(hatch, item.X);
        Canvas.SetTop(hatch, item.Y);
        _canvas.Children.Add(hatch);
    }

    private static TextBlock Block(string text, double size) => new() { Text = text, FontSize = size, FontWeight = FontWeights.Medium };

    private void Draw(BandBarText item)
    {
        var block = Block(item.Text, item.Size);
        block.Foreground = Brush(item.Color);
        block.IsHitTestVisible = false;
        block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(block, item.CentreX - block.DesiredSize.Width / 2);
        Canvas.SetTop(block, item.CentreY - block.DesiredSize.Height / 2);
        _canvas.Children.Add(block);
    }

    private double Measure(string text, double size)
    {
        if (_widths.TryGetValue((text, size), out var cached))
        {
            return cached;
        }
        var block = Block(text, size);
        block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return _widths[(text, size)] = block.DesiredSize.Width;
    }
}
