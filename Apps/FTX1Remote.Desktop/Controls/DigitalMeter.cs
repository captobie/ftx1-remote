using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using FTX1RemoteWindows.Models;

namespace FTX1Remote.Desktop.Controls;

/// The digital S-meter, from the Windows app's DigitalFace: the signal as a bar with its
/// value, and under it the chosen transmit meter, dim until this side transmits. Then PO is
/// on top, or SWR if PO is the chosen one.
internal sealed class DigitalMeter : Control
{
    private const double Outside = 280, FaceWidth = 190, Title = 24, Bar = 110, BarHeight = 10, Gap = 1.5, LineHeight = 26;
    private const int Segments = 36;
    private static readonly Color Green = Color.FromRgb(52, 199, 89), Orange = Color.FromRgb(255, 149, 0), Hot = Color.FromRgb(255, 59, 48);
    private static readonly IBrush Dim = Brush(Colors.White, 0.6), Tick = Brush(Colors.White, 0.65);
    private static readonly (IBrush Lit, IBrush Unlit) Greens = Pair(Green), Oranges = Pair(Orange), Reds = Pair(Hot);

    /// One line: what is drawn, so an unchanged reading isn't drawn again.
    internal readonly record struct Line(string Title, string Readout, int Lit, bool Transmits, bool Active, MeterSelection? Meter);

    private readonly bool _receiveOnly;

    /// <paramref name="receiveOnly"/>: the signal line alone.
    public DigitalMeter(bool receiveOnly)
    {
        _receiveOnly = receiveOnly;
        Width = Outside;
        Height = receiveOnly ? 50 : 120;
    }

    internal Line Top { get; private set; }
    internal Line? Bottom { get; private set; }

    public void Show(double? strengthDb, MeterReadings readings, bool transmits, MeterSelection? chosen)
    {
        var top = transmits && chosen is { } meter
            ? Transmit(meter == MeterSelection.Po ? MeterSelection.Swr : MeterSelection.Po, readings, true)
            : new Line("S", BarMeterScale.SUnitText(strengthDb), LitTo(BarMeterScale.ForStrengthDb(strengthDb)), false, true, null);
        Line? bottom = chosen is { } below ? Transmit(below, readings, transmits) : null;
        if (top != Top || bottom != Bottom)
        {
            (Top, Bottom) = (top, bottom);
            InvalidateVisual();
        }
    }

    private static Line Transmit(MeterSelection meter, MeterReadings readings, bool active) => new(meter.Title(),
        active ? BarMeterScale.TxReadout(meter, readings) : "—", active ? LitTo(BarMeterScale.FromFace(meter.Fraction(readings))) : 0, true, active, meter);

    /// How many segments have their middle within the reading.
    private static int LitTo(double fraction) => Math.Clamp((int)Math.Floor(fraction * Segments + 0.5), 0, Segments);

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        // The analog one's size outside, Windows' inside.
        const double scale = Outside / FaceWidth;
        using var scaled = context.PushTransform(Matrix.CreateScale(scale, scale));
        var height = _receiveOnly ? LineHeight : 2 * LineHeight + 4;
        var y = (Height / scale - height) / 2;
        Draw(context, Top, y);
        if (!_receiveOnly && Bottom is { } bottom)
        {
            using (context.PushOpacity(bottom.Active ? 1 : 0.45))
            {
                Draw(context, bottom, y + LineHeight + 4);
            }
        }
    }

    private void Draw(DrawingContext context, Line line, double y)
    {
        const double left = 6 + Title + 4, pitch = (Bar + Gap) / Segments;
        Text(context, line.Title ?? "", 9, FontWeight.SemiBold, line is { Transmits: true, Active: true } ? Oranges.Lit : Dim, 6, y + 7, 0);
        Text(context, line.Readout ?? "", 11, FontWeight.SemiBold, Brushes.White, FaceWidth - 6, y + 7, 1);
        for (var i = 0; i < Segments; i++)
        {
            var (lit, unlit) = line.Transmits ? Oranges : (i + 0.5) / Segments >= BarMeterScale.S9Fraction ? Reds : Greens;
            context.DrawRectangle(i < line.Lit ? lit : unlit, null, new Rect(left + i * pitch, y + 2, pitch - Gap, BarHeight), 1, 1);
        }
        var ticks = line.Meter is { } meter ? meter.Ticks().Select(t => (t.Label, Fraction: BarMeterScale.FromFace(t.Fraction))) : BarMeterScale.STicks;
        foreach (var (label, at) in ticks)
        {
            Text(context, label, 9, FontWeight.Medium, Tick, left + at * Bar, y + BarHeight + 9, at < 0.03 ? 0 : at > 0.97 ? 1 : 0.5);
        }
    }

    /// <paramref name="anchor"/>: 0 starts at x, 1 ends there.
    private void Text(DrawingContext context, string text, double size, FontWeight weight, IBrush brush, double x, double middle, double anchor)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(TextElement.GetFontFamily(this), weight: weight), size, brush);
        context.DrawText(formatted, new Point(x - anchor * formatted.Width, middle - formatted.Height / 2));
    }

    private static IBrush Brush(Color color, double opacity) => new SolidColorBrush(color, opacity).ToImmutable();
    private static (IBrush, IBrush) Pair(Color color) => (Brush(color, 1), Brush(color, 0.15));
}
