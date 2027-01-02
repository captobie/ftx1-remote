using System.Globalization;
using Avalonia;
using Avalonia.Media;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop.Controls;

/// The spectrum scope: the newest row as a line with a fill under it, over a dB grid. It
/// goes on while the radio transmits, when the waterfall holds still.
public sealed class SdrScope(LocalSdrModel model, Func<string> placeholder)
    : SdrPicture(model, placeholder, Loc.S("localSdr.display.scope"), Loc.S("localSdr.waterfall.help"))
{
    private static readonly Color Cyan = Color.FromRgb(26, 204, 242);
    private static readonly IBrush Ground = new SolidColorBrush(Color.FromRgb(5, 10, 23));
    private static readonly Pen Line = new(new SolidColorBrush(Cyan), lineJoin: PenLineJoin.Bevel);   // round corners cost a Pi 4 a tenth of a core
    private static readonly Pen Grid = new(new SolidColorBrush(Color.FromArgb(33, 255, 255, 255)));
    private static readonly IBrush Ink = new SolidColorBrush(Color.FromArgb(153, 255, 255, 255));
    private static readonly IBrush Fill = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(new Color(140, Cyan.R, Cyan.G, Cyan.B), 0), new GradientStop(new Color(10, Cyan.R, Cyan.G, Cyan.B), 1) },
    };

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Ground, new Rect(Bounds.Size));
        var trace = Model.Scope;
        if (Frame is not { } frame || Model.ScopeRange is not { } range || trace.LevelsDbm.Length < 2 || Bounds.Width <= 0)
        {
            DrawPlaceholder(context);
            return;
        }
        DrawGrid(context, range);
        // The bins lie evenly, in the trace's own view.
        double X(int bin) => XOf(Model.Geometry.HzAtColumn(bin + 0.5, trace.Start, trace.Zoom), frame);
        var (first, step) = (X(0), X(1) - X(0));
        var (line, area) = (new StreamGeometry(), new StreamGeometry());
        using (var along = line.Open())
        using (var under = area.Open())
        {
            under.BeginFigure(new Point(first, Bounds.Height), isFilled: true);
            for (var bin = 0; bin < trace.LevelsDbm.Length; bin++)
            {
                var point = new Point(first + bin * step, range.Depth(trace.LevelsDbm[bin]) * Bounds.Height);
                if (bin == 0)
                {
                    along.BeginFigure(point, isFilled: false);
                }
                else
                {
                    along.LineTo(point);
                }
                under.LineTo(point);
            }
            along.EndFigure(isClosed: false);
            under.LineTo(new Point(first + (trace.LevelsDbm.Length - 1) * step, Bounds.Height));
            under.EndFigure(isClosed: true);
        }
        context.DrawGeometry(Fill, null, area);
        context.DrawGeometry(null, Line, line);
        DrawOverlay(context, frame);
    }

    /// dB lines at least 18 points apart, with their values at the right edge.
    private void DrawGrid(DrawingContext context, KiwiScopeRange range)
    {
        var span = range.TopDbm - range.BottomDbm;
        var step = new[] { 10.0, 20, 40 }.FirstOrDefault(s => s / span * Bounds.Height >= 18, 40);
        for (var dbm = Math.Floor(range.TopDbm / step) * step; dbm > range.BottomDbm; dbm -= step)
        {
            var y = range.Depth(dbm) * Bounds.Height;
            if (y > 6)
            {
                context.DrawLine(Grid, new Point(0, y), new Point(Bounds.Width, y));
                var text = new FormattedText($"{dbm:0}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, Ink);
                context.DrawText(text, new Point(Bounds.Width - text.Width - 4, y - text.Height / 2));
            }
        }
    }
}
