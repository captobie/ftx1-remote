using System.Globalization;
using FTX1RemoteWindows.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace FTX1RemoteWindows.Controls;

/// The spectrum scope — the Mac's LocalSDRScope: the newest row as a line with
/// a fill under it, over a dB grid. The grid is rebuilt only when the scale or
/// size changes; a row moves just the two shapes' points.
public sealed class KiwiScopeView : UserControl
{
    private static readonly Color Cyan = Color.FromArgb(255, 26, 204, 242);

    private readonly LocalSdrModel _model;
    private readonly Canvas _grid = new();
    private readonly Polygon _fill = new();
    private readonly Polyline _line = new()
    {
        Stroke = new SolidColorBrush(Cyan),
        StrokeThickness = 1,
        StrokeLineJoin = PenLineJoin.Round,
    };
    private readonly LinearGradientBrush _gradient = new() { MappingMode = BrushMappingMode.Absolute };
    private (KiwiScopeRange Range, double Width, double Height)? _gridDrawn;

    public KiwiScopeView(LocalSdrModel model)
    {
        _model = model;
        IsHitTestVisible = false;
        _gradient.GradientStops.Add(new GradientStop { Color = Color.FromArgb(140, Cyan.R, Cyan.G, Cyan.B), Offset = 0 });
        _gradient.GradientStops.Add(new GradientStop { Color = Color.FromArgb(10, Cyan.R, Cyan.G, Cyan.B), Offset = 1 });
        _fill.Fill = _gradient;
        var root = new Grid();
        root.Children.Add(_grid);
        var trace = new Canvas();
        trace.Children.Add(_fill);
        trace.Children.Add(_line);
        root.Children.Add(trace);
        Content = root;
    }

    public void Draw(LocalSdrModel.WaterfallView? frame, double width, double height)
    {
        var trace = _model.Scope;
        if (frame is not { } view || _model.ScopeRange is not { } range || trace.LevelsDbm.Length < 2
            || width <= 0 || height <= 0)
        {
            _grid.Children.Clear();
            _gridDrawn = null;
            _line.Points = new PointCollection();
            _fill.Points = new PointCollection();
            return;
        }
        DrawGrid(range, width, height);
        // Each bin's x in the frame being drawn: linear, by frequency.
        var geometry = _model.Geometry;
        double X(int bin)
        {
            var hz = geometry.HzAtColumn(bin + 0.5, trace.Start, trace.Zoom);
            return geometry.Column(hz, view.Start, view.Zoom) / geometry.FftSize * width;
        }
        var first = X(0);
        var step = X(1) - first;
        var line = new PointCollection();
        var area = new PointCollection();
        for (var bin = 0; bin < trace.LevelsDbm.Length; bin++)
        {
            var point = new Point(first + bin * step, range.Depth(trace.LevelsDbm[bin]) * height);
            line.Add(point);
            area.Add(point);
        }
        area.Add(new Point(first + (trace.LevelsDbm.Length - 1) * step, height));
        area.Add(new Point(first, height));
        _gradient.StartPoint = new Point(0, 0);
        _gradient.EndPoint = new Point(0, height);
        _line.Points = line;
        _fill.Points = area;
    }

    /// Horizontal dB lines with their values at the right edge.
    private void DrawGrid(KiwiScopeRange range, double width, double height)
    {
        if (_gridDrawn == (range, width, height))
        {
            return;
        }
        _gridDrawn = (range, width, height);
        _grid.Children.Clear();
        // At least 18 px between lines.
        var span = range.TopDbm - range.BottomDbm;
        var step = new[] { 10.0, 20, 40 }.FirstOrDefault(s => s / span * height >= 18, 40);
        var lineBrush = new SolidColorBrush(Color.FromArgb(33, 255, 255, 255));
        var textBrush = new SolidColorBrush(Color.FromArgb(153, 255, 255, 255));
        for (var dbm = Math.Floor(range.TopDbm / step) * step; dbm > range.BottomDbm; dbm -= step)
        {
            var y = range.Depth(dbm) * height;
            if (y <= 6)
            {
                continue;
            }
            var line = new Rectangle { Width = width, Height = 1, Fill = lineBrush };
            Canvas.SetTop(line, y);
            _grid.Children.Add(line);
            var label = new TextBlock
            {
                Text = ((int)dbm).ToString(CultureInfo.InvariantCulture),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 10,
                Width = 40,
                TextAlignment = TextAlignment.Right,
                Foreground = textBrush,
            };
            Canvas.SetLeft(label, width - 44);
            Canvas.SetTop(label, y - 7);
            _grid.Children.Add(label);
        }
    }
}
