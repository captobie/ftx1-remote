using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FTX1RemoteWindows.Models;

namespace FTX1Remote.Desktop.Controls;

/// The Filter Function Display: what the filter lets through, on a fixed 0-4000 Hz
/// span, with the notch, contour, APF and the mode's markers. As in the Windows app;
/// the live spectrum behind it comes with the scope.
public sealed class FilterDisplay : Control
{
    private const double W = 240, H = 64;
    private const double Baseline = H - 14;   // room for the captions
    private const double Top = 12;            // room for the markers
    private static readonly Color Orange = Color.FromRgb(255, 149, 0);

    private FilterPassbandModel? _model;

    public FilterDisplay()
    {
        Width = W;
        Height = H;
        ClipToBounds = true;
    }

    internal FilterPassbandModel? Model => _model;

    public void Show(FilterPassbandModel model, bool isActive)
    {
        _model = model;
        Opacity = isActive ? 1 : 0.4;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var frame = new RoundedRect(new Rect(0.75, 0.75, W - 1.5, H - 1.5), 8);
        context.DrawRectangle(Brushes.Black, new Pen(Tint(Colors.Gray, 0.6), 1.5), frame);
        if (_model is not { } model)
        {
            return;
        }
        if (model.Passband is { } band)
        {
            double lo = FilterPassbandModel.X(band.Low, W), hi = FilterPassbandModel.X(band.High, W);
            const double skirt = W * 0.04;
            Draw(context, Tint(Colors.White, 0.18), Tint(Colors.White, 0.85), true,
                new(Math.Max(lo - skirt, 0), Baseline), new(lo, Top), new(hi, Top), new(Math.Min(hi + skirt, W), Baseline));
        }
        if (model.ContourHz is { } contour)
        {
            var x = FilterPassbandModel.X(contour, W);
            var bottom = Top + (Baseline - Top) * 0.9;
            Curve(context, Brushes.Black, null, new(x - 14, Top - 1), new(x, bottom), new(x + 14, Top - 1));
            Curve(context, null, new SolidColorBrush(Orange), new(x - 14, Top), new(x, bottom), new(x + 14, Top));
        }
        if (model.NotchHz is { } notch)
        {
            var x = FilterPassbandModel.X(notch, W);
            Draw(context, Brushes.Black, null, true, new(x - 4, Top - 1), new(x + 4, Top - 1), new(x, Baseline));
            context.DrawLine(new Pen(Tint(Colors.Red, 0.9)), new(x, Top), new(x, Baseline));
        }
        if (model.ApfHz is { } apf)
        {
            var x = FilterPassbandModel.X(apf, W);
            Curve(context, Tint(Orange, 0.7), new SolidColorBrush(Orange), new(x - 5, Top), new(x, Top - 12), new(x + 5, Top));
        }
        foreach (var marker in model.Markers)
        {
            var x = FilterPassbandModel.X(marker.Hz, W);
            if (marker.Label is not { } label)
            {
                context.DrawEllipse(Tint(Colors.White, 0.9), null, new Point(x, Top), 3, 3);
                continue;
            }
            context.DrawLine(new Pen(Tint(Colors.White, 0.5)), new(x, Top), new(x, Baseline));
            context.DrawRectangle(Tint(Colors.White, 0.85), null, new RoundedRect(new Rect(x - 5, 1, 10, 10), 2));
            var letter = Text(label, 8, FontWeight.Bold, Brushes.Black);
            context.DrawText(letter, new(x - letter.Width / 2, 6 - letter.Height / 2));
        }
        context.DrawText(Text(model.ModeName, 9, FontWeight.Medium, Brushes.LightGray), new(8, H - 13.5));
        var width = Text(model.WidthLabel, 9, FontWeight.Medium, Brushes.LightGray);
        context.DrawText(width, new(W - 8 - width.Width, H - 13.5));
    }

    private static void Draw(DrawingContext context, IBrush? fill, IBrush? stroke, bool closed, params Point[] points) =>
        context.DrawGeometry(fill, stroke is null ? null : new Pen(stroke), new PolylineGeometry(points, closed));

    private static void Curve(DrawingContext context, IBrush? fill, IBrush? stroke, Point start, Point control, Point end)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(start, fill is not null);
            path.QuadraticBezierTo(control, end);
            path.EndFigure(fill is not null);
        }
        context.DrawGeometry(fill, stroke is null ? null : new Pen(stroke), geometry);
    }

    private static FormattedText Text(string text, double size, FontWeight weight, IBrush brush) =>
        new(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, weight), size, brush);

    private static SolidColorBrush Tint(Color color, double opacity) => new(color, opacity);
}
