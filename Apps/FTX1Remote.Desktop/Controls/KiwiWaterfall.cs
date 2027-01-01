using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop.Controls;

/// The SDR's waterfall, newest row on top, with the passband, the dial and a frequency
/// scale: the Windows app's KiwiWaterfallView. A click tunes, the wheel tunes in the mode's
/// steps, a drag pans; the passband's edges are dragged for its width, its middle to tune.
///
/// Drawn in the frame of the view asked for: until the receiver's rows follow, a pan shows
/// the old picture moved, with the new part black.
public sealed class KiwiWaterfall : Control
{
    private const double ScaleHeight = 18;
    private static readonly IBrush Ground = Brushes.Black;
    private static readonly IBrush Band = new SolidColorBrush(Color.FromArgb(46, 255, 214, 10));
    private static readonly IBrush Tab = new SolidColorBrush(Color.FromArgb(230, 255, 214, 10));
    private static readonly Pen Edge = new(new SolidColorBrush(Color.FromArgb(140, 255, 214, 10)));
    private static readonly Pen Dial = new(new SolidColorBrush(Color.FromRgb(255, 214, 10)), 1.5);
    private static readonly Pen Mark = new(new SolidColorBrush(Color.FromArgb(75, 0, 200, 230)), dashStyle: new DashStyle([3, 4], 0));
    private static readonly IBrush Soft = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255));
    private static readonly Cursor Cross = new(StandardCursorType.Cross), Sides = new(StandardCursorType.SizeWestEast),
        Hand = new(StandardCursorType.Hand), Move = new(StandardCursorType.SizeAll);

    private enum Grip { Pan, Low, High, Middle }

    private readonly LocalSdrModel _model;
    private readonly Func<string> _placeholder;
    private WriteableBitmap? _bitmap;
    private bool _drawn;
    private Grip _grip;
    private double? _pressedAt;
    private bool _dragging;
    /// Where the view or the dial was when it was taken hold of.
    private int _origin;
    private double _wheel;

    /// <paramref name="placeholder"/>: what to say while there is no picture.
    public KiwiWaterfall(LocalSdrModel model, Func<string> placeholder)
    {
        (_model, _placeholder) = (model, placeholder);
        ClipToBounds = true;
        Cursor = Cross;
        AutomationProperties.SetName(this, Loc.S("mainWindow.waterfall"));
        ToolTip.SetTip(this, Loc.S("localSdr.waterfall.help"));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _model.PictureChanged += NewRow;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _model.PictureChanged -= NewRow;
    }

    private void NewRow()
    {
        _drawn = false;
        InvalidateVisual();
    }

    private IReadOnlyList<double> _marks = [];
    /// Frequencies to draw a dashed line down the picture at: the DX spots'.
    internal IReadOnlyList<double> Marks
    {
        get => _marks;
        set
        {
            if (value.Count > 0 || _marks.Count > 0)
            {
                InvalidateVisual();
            }
            _marks = value;
        }
    }

    /// The view that is drawn: the one asked for, once there are rows at its zoom.
    internal LocalSdrModel.WaterfallView? Frame => _model.PicturePosition is { } picture
        ? _model.View is { } view && view.Zoom == picture.Zoom ? view : picture
        : null;

    private double XOf(double hz, LocalSdrModel.WaterfallView frame) =>
        _model.Geometry.Column(hz, frame.Start, frame.Zoom) / _model.Geometry.FftSize * Bounds.Width;

    private double HzAt(double x, LocalSdrModel.WaterfallView frame) =>
        _model.Geometry.HzAtColumn(x / Bounds.Width * _model.Geometry.FftSize, frame.Start, frame.Zoom);

    /// For the tests: where a frequency is.
    internal double? XOf(double hz) => Frame is { } frame ? XOf(hz, frame) : null;
    internal bool HasPicture => Frame is not null;

    public override void Render(DrawingContext context)
    {
        var picture = new Rect(0, 0, Bounds.Width, Math.Max(0, Bounds.Height - ScaleHeight));
        context.FillRectangle(Ground, picture);
        if (Frame is not { } frame || _model.Bitmap is not { } rows || _model.PicturePosition is not { } position || Bounds.Width <= 0)
        {
            var text = new FormattedText(_placeholder(), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, 14, Soft)
            {
                MaxTextWidth = Math.Max(40, Bounds.Width - 32), TextAlignment = TextAlignment.Center,
            };
            context.DrawText(text, new Point(16, (picture.Height - text.Height) / 2));
            return;
        }
        Copy(rows);
        using (context.PushClip(picture))
        {
            var geometry = _model.Geometry;
            var moved = (double)(position.Start - frame.Start) / geometry.UnitsPerBin(frame.Zoom) / geometry.FftSize;
            context.DrawImage(_bitmap!, new Rect(0, 0, rows.Width, rows.Height), picture.Translate(new Vector(moved * picture.Width, 0)));
            foreach (var hz in Marks)
            {
                var x = XOf(hz, frame);
                context.DrawLine(Mark, new Point(x, 0), new Point(x, picture.Height));
            }
            var (low, high) = (XOf(_model.PassbandHz.Low, frame), XOf(_model.PassbandHz.High, frame));
            context.FillRectangle(Band, new Rect(low, 0, Math.Max(high - low, 2), picture.Height));
            foreach (var x in new[] { low, high })
            {
                context.DrawLine(Edge, new Point(x, 0), new Point(x, picture.Height));
                // To take hold of.
                context.FillRectangle(Tab, new Rect(x - 1.5, 0, 3, 12));
            }
            var dial = XOf(_model.FrequencyHz, frame);
            context.DrawLine(Dial, new Point(dial, 0), new Point(dial, picture.Height));
        }
        DrawScale(context, frame, picture.Height);
    }

    private void Copy(KiwiWaterfallBitmap rows)
    {
        if (_bitmap is null || _bitmap.PixelSize != new PixelSize(rows.Width, rows.Height))
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(new PixelSize(rows.Width, rows.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            _drawn = false;
        }
        if (_drawn)
        {
            return;
        }
        using var target = _bitmap.Lock();
        var stride = rows.Width * 4;
        for (var y = 0; y < rows.Height; y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(rows.Pixels, y * stride, target.Address + y * target.RowBytes, stride);
        }
        _drawn = true;
    }

    private void DrawScale(DrawingContext context, LocalSdrModel.WaterfallView frame, double top)
    {
        var ink = GetValue(TextBlock.ForegroundProperty);
        var pen = new Pen(ink);
        var span = _model.Geometry.SpanHz(frame.Zoom);
        var left = HzAt(0, frame);
        var spacing = SdrTexts.TickSpacing(span, Bounds.Width);
        var digits = Math.Max(0, (int)Math.Ceiling(-Math.Log10(spacing / 1_000_000)));
        for (var hz = Math.Ceiling(left / spacing) * spacing; hz <= left + span; hz += spacing)
        {
            var x = XOf(hz, frame);
            context.DrawLine(pen, new Point(x, top), new Point(x, top + 4));
            var label = new FormattedText((hz / 1_000_000).ToString("F" + digits, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, Typeface.Default, 10, ink);
            context.DrawText(label, new Point(x - label.Width / 2, top + 4));
        }
    }

    // The mouse

    private Grip GripAt(double x)
    {
        if (Frame is not { } frame)
        {
            return Grip.Pan;
        }
        var (low, high) = (XOf(_model.PassbandHz.Low, frame), XOf(_model.PassbandHz.High, frame));
        const double outward = 5;
        var inward = Math.Min(5, (high - low) / 3);
        return x < low - outward || x > high + outward ? Grip.Pan
            : x < low + inward ? Grip.Low
            : x > high - inward ? Grip.High
            : Grip.Middle;
    }

    private void ShowCursor(Grip grip) => Cursor = grip switch
    {
        Grip.Low or Grip.High => Sides,
        Grip.Middle => _dragging ? Move : Hand,
        _ => _dragging ? Move : Cross,
    };

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsLeftButtonPressed && HasPicture)
        {
            _pressedAt = point.Position.X;
            _grip = GripAt(point.Position.X);
            _origin = _grip == Grip.Pan ? _model.View?.Start ?? 0 : _model.FrequencyHz;
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var x = e.GetPosition(this).X;
        if (_pressedAt is not { } from)
        {
            ShowCursor(GripAt(x));
            return;
        }
        if (!_dragging && Math.Abs(x - from) < 3)
        {
            return;
        }
        _dragging = true;
        ShowCursor(_grip);
        if (Frame is not { } frame)
        {
            return;
        }
        var across = (x - from) / Bounds.Width;
        switch (_grip)
        {
            case Grip.Pan:
                _model.Pan(_origin - (int)Math.Round(across * _model.Geometry.SpanUnits(frame.Zoom), MidpointRounding.AwayFromZero));
                break;
            case Grip.Middle:
                _model.TuneToWaterfallHz(_origin + across * _model.Geometry.SpanHz(frame.Zoom));
                break;
            default:
                _model.DragPassbandEdge(_grip == Grip.Low ? KiwiPassband.Edge.Low : KiwiPassband.Edge.High, HzAt(x, frame));
                break;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var clicked = _pressedAt is not null && !_dragging;
        LetGo();
        var x = e.GetPosition(this).X;
        if (clicked && Frame is { } frame)
        {
            _model.TuneToWaterfallHz(HzAt(x, frame));
        }
        ShowCursor(GripAt(x));
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        LetGo();
    }

    private void LetGo() => (_pressedAt, _dragging) = (null, false);

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        e.Handled = true;
        // Touchpads send fractions of a notch.
        _wheel += e.Delta.Y;
        for (; Math.Abs(_wheel) >= 1; _wheel -= Math.Sign(_wheel))
        {
            _model.ScrollStep(Math.Sign(_wheel));
        }
    }
}
