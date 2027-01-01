using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.DxCluster;

namespace FTX1Remote.Desktop.Controls;

/// The bands and their plans over the SDR's waterfall: Core's KiwiBandBarLayout, drawn.
public sealed class SdrBandBar : Control
{
    private static readonly Typeface Medium = new(FontFamily.Default, weight: FontWeight.Medium);

    private readonly Dictionary<(string Text, double Size), double> _widths = [];
    private (KiwiWaterfallGeometry Geometry, int Start, int Zoom, double Width, bool Technician)? _shown;

    internal IReadOnlyList<BandBarItem> Items { get; private set; } = [];

    public SdrBandBar()
    {
        Height = KiwiBandBarLayout.Height;
        ClipToBounds = true;
        IsHitTestVisible = false;
    }

    public void Show(KiwiWaterfallGeometry geometry, LocalSdrModel.WaterfallView? view, double width, bool technician)
    {
        (KiwiWaterfallGeometry, int, int, double, bool)? wanted = view is { } v && width > 0 ? (geometry, v.Start, v.Zoom, width, technician) : null;
        if (wanted == _shown)
        {
            return;
        }
        _shown = wanted;
        Items = wanted is null ? [] : KiwiBandBarLayout.Place(geometry, view!.Value.Start, view.Value.Zoom, width, technician, Measure);
        InvalidateVisual();
    }

    private static FormattedText Text(string text, double size, IBrush ink) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Medium, size, ink);

    private double Measure(string text, double size)
    {
        if (!_widths.TryGetValue((text, size), out var width))
        {
            width = _widths[(text, size)] = Text(text, size, Brushes.White).Width;
        }
        return width;
    }

    private static Color Of(SdrColor color) => Color.FromArgb(color.A, color.R, color.G, color.B);
    private static IBrush Brush(SdrColor color) => new SolidColorBrush(Of(color));

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        foreach (var item in Items)
        {
            switch (item)
            {
                case BandBarBox box:
                    var rect = new Rect(box.X, box.Y, box.Width, box.Height);
                    var inside = box.Stroke is null ? rect : rect.Deflate(Math.Min(0.5, box.Width / 2));
                    context.DrawRectangle(Brush(box.Fill), box.Stroke is { } stroke ? new Pen(Brush(stroke)) : null, inside, box.Radius, box.Radius);
                    if (box.Hatched)
                    {
                        Hatch(context, rect, new Pen(Brush(box.Stroke!.Value with { A = 204 })));
                    }
                    break;
                case BandBarText label:
                    var text = Text(label.Text, label.Size, Brush(label.Color));
                    context.DrawText(text, new Point(label.CentreX - text.Width / 2, label.CentreY - text.Height / 2));
                    break;
            }
        }
    }

    private static void Hatch(DrawingContext context, Rect rect, Pen pen)
    {
        using (context.PushClip(rect))
        {
            for (var x = Math.Floor(rect.X / 6) * 6 - rect.Height; x < rect.Right; x += 6)
            {
                context.DrawLine(pen, new Point(x, rect.Bottom), new Point(x + rect.Height, rect.Y));
            }
        }
    }
}

/// A callsign or a station's name at its frequency. Without a box there was no room for
/// it: only the line down to the picture.
internal sealed record SdrTag(double X, DxSpotLayout.Box? Box, string Text, Color Color, double Opacity, string Detail,
    Action Tune, IReadOnlyList<(string Text, Action Tune)> Choices);

/// A strip of tags over the SDR's waterfall. A click tunes there; a right click offers
/// every one the tag covers.
public sealed class SdrTagStrip : Control
{
    private static readonly Typeface Mono = new("DejaVu Sans Mono, Liberation Mono, monospace");
    /// Of one letter at the tags' size, for their layout.
    internal const double LetterWidth = 6.1;
    private static readonly Cursor Hand = new(StandardCursorType.Hand);

    private readonly double _stem;
    private SdrTag? _under;

    internal IReadOnlyList<SdrTag> Tags { get; private set; } = [];

    /// <paramref name="stem"/>: how far a line reaches up when its tag found no room.
    public SdrTagStrip(double height, double stem, string name)
    {
        (Height, _stem) = (height, stem);
        ClipToBounds = true;
        IsVisible = false;
        AutomationProperties.SetName(this, name);
    }

    private string _empty = "";

    /// <paramref name="empty"/>: what it says without any.
    internal void Show(IReadOnlyList<SdrTag> tags, string empty = "")
    {
        (Tags, _empty) = (tags, empty);
        _under = null;
        ToolTip.SetTip(this, null);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (Tags.Count == 0 && _empty.Length > 0)
        {
            var text = new FormattedText(_empty, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, 11, Brushes.Gray);
            context.DrawText(text, new Point((Bounds.Width - text.Width) / 2, (Height - text.Height) / 2));
        }
        foreach (var tag in Tags)
        {
            var top = tag.Box is { } box ? box.Y + box.Height : Height - _stem;
            context.FillRectangle(new SolidColorBrush(tag.Color, 180 / 255.0), new Rect(tag.X, top, 1, Math.Max(Height - top, 1)));
        }
        foreach (var tag in Tags)
        {
            if (tag.Box is not { } box)
            {
                continue;
            }
            using (context.PushOpacity(tag.Opacity))
            {
                context.DrawRectangle(new SolidColorBrush(tag.Color), null, new Rect(box.X, box.Y, box.Width, box.Height), 3, 3);
                var text = new FormattedText(tag.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Mono, 10, Brushes.Black);
                context.DrawText(text, new Point(box.X + (box.Width - text.Width) / 2, box.Y + (box.Height - text.Height) / 2));
            }
        }
    }

    private SdrTag? TagAt(Point at) => Tags.FirstOrDefault(tag => tag.Box is { } box
        && at.X >= box.X && at.X <= box.Right && at.Y >= box.Y && at.Y <= box.Y + box.Height);

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var under = TagAt(e.GetPosition(this));
        if (ReferenceEquals(under, _under))
        {
            return;
        }
        _under = under;
        Cursor = under is null ? null : Hand;
        ToolTip.SetTip(this, under?.Detail);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (TagAt(e.GetPosition(this)) is not { } tag)
        {
            return;
        }
        var buttons = e.GetCurrentPoint(this).Properties;
        if (buttons.IsLeftButtonPressed)
        {
            e.Handled = true;
            tag.Tune();
        }
        else if (buttons.IsRightButtonPressed)
        {
            e.Handled = true;
            var menu = new ContextMenu();
            foreach (var (text, tune) in tag.Choices)
            {
                // Callsigns and names may have an underscore.
                var item = new MenuItem { Header = new TextBlock { Text = text } };
                item.Click += (_, _) => tune();
                menu.Items.Add(item);
            }
            menu.Open(this);
        }
    }
}
