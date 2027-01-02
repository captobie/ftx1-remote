using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using FTX1Remote.Desktop.Appearance;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;

namespace FTX1Remote.Desktop.Controls;

/// The meter of the Windows app's Controls/SMeter.cs (from the Mac's
/// SMeterView.swift). Analog, lighted or not: the S scale over a second scale for the
/// chosen transmit meter, and one needle. Signal strength while receiving, the
/// chosen meter while this side transmits. A click opens the METER picker; the
/// choice is this app's own, nothing is sent to the radio. Or DigitalMeter.
public sealed class SMeter : UserControl
{
    private const double DesignWidth = 280, DesignHeight = 120;
    private const double MaxAngleDegrees = 17;
    private static readonly double MaxAngle = MaxAngleDegrees * Math.PI / 180;
    private static readonly double OuterRadius = 0.46 * DesignWidth / Math.Sin(MaxAngle);
    private static readonly Point Pivot = new(DesignWidth / 2, 30 + OuterRadius);

    private readonly Face _face;
    private readonly Canvas _needle;
    private readonly Panel _analog;
    private readonly DigitalMeter _digital;
    private readonly Viewbox _shown = new();
    private readonly Action<MeterSelection>? _selected;
    private MeterSelection? _selection;
    private double _fraction = -1;
    private double? _strengthDb;
    private MeterReadings _readings = new(null, null, null);
    private bool _transmits;

    public SMeter(bool sub, MeterSelection selection, Action<MeterSelection> selected)
        : this(Loc.S(sub ? "sMeter.subMeter" : "sMeter.mainMeter"), selection, selected)
    {
        ToolTip.SetTip(this, Loc.S("sMeter.clickToChooseWhat"));
        PointerReleased += (_, _) => ShowPicker();
    }

    /// Of a receiver that can't transmit: the S scale alone.
    public SMeter(string name) : this(name, null, null) { }

    private SMeter(string name, MeterSelection? selection, Action<MeterSelection>? selected)
    {
        (_selection, _selected) = (selection, selected);
        AutomationProperties.SetName(this, name);

        _face = new Face { Width = DesignWidth, Height = DesignHeight, Selection = selection };
        _needle = BuildNeedle();
        _analog = new Panel { Width = DesignWidth, Height = DesignHeight, ClipToBounds = true, Children = { _face, _needle } };
        _digital = new DigitalMeter(receiveOnly: selection is null);
        Content = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            BorderBrush = new SolidColorBrush(Color.FromArgb(153, 128, 128, 128)),
            ClipToBounds = true,
            Child = _shown,
        };
        ApplyStyle();
        ResourcesChanged += (_, _) => ApplyStyle();
        MoveNeedle();
    }

    internal double Fraction => _fraction;
    /// Null while the analog one is shown.
    internal DigitalMeter? Digital => _shown.Child as DigitalMeter;

    private void ApplyStyle()
    {
        var style = Looks.Current.Meter;
        _shown.Child = style == SMeterStyle.Digital ? _digital : _analog;
        _face.Unlighted = style == SMeterStyle.Unlighted;
        _face.InvalidateVisual();
    }

    /// One poll's readings. No reading rests the needle.
    public void Update(double? strengthDb, MeterReadings readings, bool transmits)
    {
        (_strengthDb, _readings, _transmits) = (strengthDb, readings, transmits);
        MoveNeedle();
    }

    private void MoveNeedle()
    {
        _digital.Show(_strengthDb, _readings, _transmits, _selection);
        var fraction = _transmits && _selection is { } selection ? selection.Fraction(_readings) : SMeterScale.FractionForStrengthDb(_strengthDb);
        // Less than a hair's width: not worth 20 redraws.
        if (Math.Abs(fraction - _fraction) < 0.004)
        {
            return;
        }
        _fraction = fraction;
        _needle.RenderTransform = Rotation(MaxAngleDegrees * (2 * fraction - 1));
    }

    private static TransformOperations Rotation(double degrees)
    {
        var builder = TransformOperations.CreateBuilder(1);
        builder.AppendRotate(degrees * Math.PI / 180);
        return builder.Build();
    }

    internal void Select(MeterSelection selection)
    {
        _selection = selection;
        _face.Selection = selection;
        _face.InvalidateVisual();
        _selected?.Invoke(selection);
        MoveNeedle();
    }

    private void ShowPicker()
    {
        var flyout = new Flyout { Placement = PlacementMode.Bottom };
        var grid = new ButtonGrid(3, 76);
        foreach (var selection in Enum.GetValues<MeterSelection>())
        {
            var button = grid.Add(selection.Title(), selection == _selection, () =>
            {
                flyout.Hide();
                Select(selection);
            });
            ToolTip.SetTip(button, selection.Detail());
        }
        flyout.Content = new StackPanel
        {
            Spacing = 10,
            Children = { new TextBlock { Text = "METER", FontWeight = FontWeight.SemiBold }, grid },
        };
        flyout.ShowAt(this);
    }

    /// A point at a fraction of the sweep, so far inward from the S numerals.
    private static Point PointAt(double fraction, double inward)
    {
        var angle = MaxAngle * (2 * fraction - 1);
        var radius = OuterRadius - inward;
        return new Point(Pivot.X + radius * Math.Sin(angle), Pivot.Y - radius * Math.Cos(angle));
    }

    /// Drawn straight up and turned about the pivot, which is far below.
    private static Canvas BuildNeedle()
    {
        var from = PointAt(0.5, OuterRadius - Pivot.Y + DesignHeight + 10);
        var tip = PointAt(0.5, 10);
        Line Stroke(IBrush brush, double shift) => new()
        {
            StartPoint = from + new Point(shift, shift),
            EndPoint = tip + new Point(shift, shift),
            Stroke = brush,
            StrokeThickness = 2.5,
            StrokeLineCap = PenLineCap.Round,
        };
        return new Canvas
        {
            Width = DesignWidth,
            Height = DesignHeight,
            RenderTransformOrigin = new RelativePoint(Pivot, RelativeUnit.Absolute),
            RenderTransform = Rotation(-MaxAngleDegrees),
            Transitions =
            [
                new TransformOperationsTransition
                {
                    Property = RenderTransformProperty,
                    Duration = TimeSpan.FromSeconds(0.4),
                    Easing = new QuadraticEaseOut(),
                },
            ],
            Children = { Stroke(new SolidColorBrush(Color.FromArgb(77, 0, 0, 0)), 1), Stroke(Brushes.Red, 0) },
        };
    }

    private sealed class Face : Control
    {
        private static readonly IBrush Ink = new SolidColorBrush(Color.FromRgb(26, 20, 15));
        private static readonly IBrush Blue = new SolidColorBrush(Color.FromRgb(26, 64, 191));
        private static readonly IBrush Rim = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0));

        /// A lamp's warm spot, low and centred, fading to cream.
        private static readonly IBrush Backlight = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.8, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.8, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(190 / DesignWidth, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(190 / DesignHeight, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromRgb(255, 224, 148), 0),
                new GradientStop(Color.FromRgb(255, 240, 199), 0.4),
                new GradientStop(Color.FromRgb(245, 235, 214), 0.75),
                new GradientStop(Color.FromRgb(224, 217, 201), 1),
            },
        };

        private static readonly IBrush Paper = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromRgb(219, 217, 209), 0), new GradientStop(Color.FromRgb(199, 196, 189), 1) },
        };

        public MeterSelection? Selection;
        public bool Unlighted;

        public override void Render(DrawingContext context)
        {
            context.DrawRectangle(Unlighted ? Paper : Backlight, new Pen(Rim, 3), new Rect(1.5, 1.5, DesignWidth - 3, DesignHeight - 3), 8, 8);

            Text(context, "S", 13, FontWeight.Bold, Ink, new Point(6, PointAt(0, 2).Y), leading: true, FontStyle.Italic);
            for (var i = 0; i < SMeterScale.STicks.Length; i++)
            {
                var (label, fraction, isBlue) = SMeterScale.STicks[i];
                var brush = isBlue ? Blue : Ink;
                Text(context, label, 11, FontWeight.SemiBold, brush, PointAt(fraction, 0));
                context.DrawLine(new Pen(brush, 2), PointAt(fraction, 14), PointAt(fraction, 26));
                if (i > 0)
                {
                    var middle = (SMeterScale.STicks[i - 1].Fraction + fraction) / 2;
                    context.DrawLine(new Pen(brush), PointAt(middle, 14), PointAt(middle, 22));
                }
            }
            Text(context, "dB", 10, FontWeight.SemiBold, Blue, PointAt(1.005, 0));

            if (Selection is not { } selection)
            {
                return;
            }
            Text(context, selection.Title(), 10, FontWeight.Bold, Ink, new Point(6, PointAt(0, 38).Y), leading: true);
            if (selection.Unit() is { } unit)
            {
                Text(context, unit, 10, FontWeight.SemiBold, Ink, PointAt(0.97, 40));
            }
            foreach (var (label, fraction) in selection.Ticks())
            {
                Text(context, label, 10, FontWeight.SemiBold, Ink, PointAt(fraction, 40));
                context.DrawLine(new Pen(Ink, 1.5), PointAt(fraction, 54), PointAt(fraction, 64));
            }
        }

        private void Text(DrawingContext context, string text, double size, FontWeight weight, IBrush brush,
            Point at, bool leading = false, FontStyle style = FontStyle.Normal)
        {
            var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(TextElement.GetFontFamily(this), style, weight), size, brush);
            context.DrawText(formatted, new Point(leading ? at.X : at.X - formatted.Width / 2, at.Y - formatted.Height / 2));
        }
    }
}
