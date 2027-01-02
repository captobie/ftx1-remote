using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop.Controls;

/// One picture of what the SDR receives: the waterfall, the scope or the 3D view. All take
/// the mouse alike, as the Windows app's KiwiWaterfallView does: a click tunes, the wheel
/// tunes in the mode's steps, a drag pans; the passband's edges are dragged for its width,
/// its middle to tune.
///
/// Drawn in the frame of the view asked for: until the receiver's rows follow, a pan shows
/// the old picture moved.
public abstract class SdrPicture : Control
{
    protected static readonly IBrush Band = new SolidColorBrush(Color.FromArgb(46, 255, 214, 10));
    protected static readonly IBrush Tab = new SolidColorBrush(Color.FromArgb(230, 255, 214, 10));
    protected static readonly Pen Edge = new(new SolidColorBrush(Color.FromArgb(140, 255, 214, 10)));
    protected static readonly Pen Dial = new(new SolidColorBrush(Color.FromRgb(255, 214, 10)), 1.5);
    private static readonly Pen Mark = new(new SolidColorBrush(Color.FromArgb(75, 0, 200, 230)), dashStyle: new DashStyle([3, 4], 0));
    private static readonly IBrush Soft = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255));
    private static readonly Cursor Cross = new(StandardCursorType.Cross), Sides = new(StandardCursorType.SizeWestEast),
        Hand = new(StandardCursorType.Hand), Move = new(StandardCursorType.SizeAll);

    private enum Grip { Pan, Low, High, Middle }

    private readonly Func<string> _placeholder;
    private Grip _grip;
    private double? _pressedAt;
    private bool _dragging;
    /// Where the view or the dial was when it was taken hold of.
    private int _origin;
    private double _wheel;

    protected LocalSdrModel Model { get; }

    /// <paramref name="placeholder"/>: what to say while there is no picture.
    protected SdrPicture(LocalSdrModel model, Func<string> placeholder, string name, string help)
    {
        (Model, _placeholder) = (model, placeholder);
        ClipToBounds = true;
        Cursor = Cross;
        AutomationProperties.SetName(this, name);
        ToolTip.SetTip(this, help);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Model.PictureChanged += NewRow;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Model.PictureChanged -= NewRow;
    }

    protected virtual void NewRow() => Redraw();

    /// The view, the passband or the dial moved, or there is a new row.
    public virtual void Redraw()
    {
        if (IsVisible)
        {
            InvalidateVisual();
        }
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
    internal static LocalSdrModel.WaterfallView? FrameOf(LocalSdrModel model) => model.PicturePosition is { } picture
        ? model.View is { } view && view.Zoom == picture.Zoom ? view : picture
        : null;

    internal LocalSdrModel.WaterfallView? Frame => FrameOf(Model);

    /// 0 at the left edge, 1 at the right one.
    protected double Across(double hz, LocalSdrModel.WaterfallView frame) =>
        Model.Geometry.Column(hz, frame.Start, frame.Zoom) / Model.Geometry.FftSize;

    protected double XOf(double hz, LocalSdrModel.WaterfallView frame) => Across(hz, frame) * Bounds.Width;

    private double HzAt(double x, LocalSdrModel.WaterfallView frame) =>
        Model.Geometry.HzAtColumn(x / Bounds.Width * Model.Geometry.FftSize, frame.Start, frame.Zoom);

    /// Where the newest drawn rows are in the frame, as a part of the width.
    protected double Offset(LocalSdrModel.WaterfallView position, LocalSdrModel.WaterfallView frame) =>
        (double)(position.Start - frame.Start) / Model.Geometry.UnitsPerBin(frame.Zoom) / Model.Geometry.FftSize;

    /// For the tests: where a frequency is.
    internal double? XOf(double hz) => Frame is { } frame ? XOf(hz, frame) : null;
    internal bool HasPicture => Frame is not null;

    protected void DrawPlaceholder(DrawingContext context)
    {
        var text = new FormattedText(_placeholder(), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, 14, Soft)
        {
            MaxTextWidth = Math.Max(40, Bounds.Width - 32), TextAlignment = TextAlignment.Center,
        };
        context.DrawText(text, new Point(16, (Bounds.Height - text.Height) / 2));
    }

    /// The spots' marks, the passband and the dial, straight down.
    protected void DrawOverlay(DrawingContext context, LocalSdrModel.WaterfallView frame)
    {
        foreach (var hz in Marks)
        {
            var x = XOf(hz, frame);
            context.DrawLine(Mark, new Point(x, 0), new Point(x, Bounds.Height));
        }
        var (low, high) = (XOf(Model.PassbandHz.Low, frame), XOf(Model.PassbandHz.High, frame));
        context.FillRectangle(Band, new Rect(low, 0, Math.Max(high - low, 2), Bounds.Height));
        foreach (var x in new[] { low, high })
        {
            context.DrawLine(Edge, new Point(x, 0), new Point(x, Bounds.Height));
            // To take hold of.
            context.FillRectangle(Tab, new Rect(x - 1.5, 0, 3, 12));
        }
        var dial = XOf(Model.FrequencyHz, frame);
        context.DrawLine(Dial, new Point(dial, 0), new Point(dial, Bounds.Height));
    }

    /// A point's place across the picture; the 3D view's rows get narrower to the back.
    protected virtual double FrontX(Point at) => at.X;

    // The mouse

    private Grip GripAt(double x)
    {
        if (Frame is not { } frame)
        {
            return Grip.Pan;
        }
        var (low, high) = (XOf(Model.PassbandHz.Low, frame), XOf(Model.PassbandHz.High, frame));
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
            _pressedAt = FrontX(point.Position);
            _grip = GripAt(FrontX(point.Position));
            _origin = _grip == Grip.Pan ? Model.View?.Start ?? 0 : Model.FrequencyHz;
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var x = FrontX(e.GetPosition(this));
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
                Model.Pan(_origin - (int)Math.Round(across * Model.Geometry.SpanUnits(frame.Zoom), MidpointRounding.AwayFromZero));
                break;
            case Grip.Middle:
                Model.TuneToWaterfallHz(_origin + across * Model.Geometry.SpanHz(frame.Zoom));
                break;
            default:
                Model.DragPassbandEdge(_grip == Grip.Low ? KiwiPassband.Edge.Low : KiwiPassband.Edge.High, HzAt(x, frame));
                break;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var clicked = _pressedAt is not null && !_dragging;
        LetGo();
        var x = FrontX(e.GetPosition(this));
        if (clicked && Frame is { } frame)
        {
            Model.TuneToWaterfallHz(HzAt(x, frame));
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
            Model.ScrollStep(Math.Sign(_wheel));
        }
    }
}
