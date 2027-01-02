using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop.Controls;

/// The newest rows as a landscape, the newest in front: Core's KiwiPanadapterRenderer.
///
/// It is drawn by the processor, which on a Raspberry Pi takes 10 ms a time. So it rests
/// after each picture for as long as keeps it to a sixteenth of one core, and shows fewer
/// rows a second there; a desktop computer draws every one.
public sealed class SdrPanadapter : SdrPicture
{
    /// The rows have no more bins than this.
    private const int MostAcross = 1024, MostDown = 1080;
    internal const double Share = 0.0625;
    private static readonly uint[] Palette = [.. Enumerable.Range(0, 256).Select(WaterfallPalette.Packed)];

    private readonly KiwiPanadapterRenderer _renderer = new();
    private readonly DispatcherTimer _rest = new();
    private WriteableBitmap? _bitmap;
    private byte[] _pixels = [];
    private bool _due = true;
    private double _costMs;
    private KiwiPanadapterProjection _shape = new();

    public SdrPanadapter(LocalSdrModel model, Func<string> placeholder) : base(model, placeholder, "3D", Loc.S("localSdr.panadapter.help"))
    {
        _rest.Tick += (_, _) =>
        {
            _rest.Stop();
            if (_due)
            {
                InvalidateVisual();
            }
        };
    }

    public KiwiPanadapterProjection Shape
    {
        get => _shape;
        set
        {
            _shape = value;
            Redraw();
        }
    }

    /// For the tests: how many pictures were drawn.
    internal int Drawn { get; private set; }

    /// How long to rest after a picture that took this long.
    internal static double RestMs(double costMs) => costMs * (1 / Share - 1);

    public override void Redraw()
    {
        _due = true;
        if (!_rest.IsEnabled)
        {
            base.Redraw();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _rest.Stop();
    }

    protected override double FrontX(Point at) => _shape.FrontX(at.X, at.Y, Bounds.Width, Bounds.Height);

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (Frame is not { } frame || Model.Levels is not { } levels || Model.PicturePosition is not { } position || Bounds.Width < 2 || Bounds.Height < 2)
        {
            DrawPlaceholder(context);
            return;
        }
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var size = new PixelSize((int)Math.Clamp(Bounds.Width * scale, 2, MostAcross), (int)Math.Clamp(Bounds.Height * scale, 2, MostDown));
        if (_bitmap is null || _bitmap.PixelSize != size)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            _pixels = new byte[size.Width * size.Height * 4];
            _due = true;
        }
        if (_due)
        {
            _due = false;
            Draw(size, levels, Offset(position, frame));
        }
        context.DrawImage(_bitmap, new Rect(0, 0, size.Width, size.Height), new Rect(Bounds.Size));
        DrawPassband(context, frame);
    }

    private void Draw(PixelSize size, KiwiWaterfallLevels levels, double offset)
    {
        var started = Stopwatch.GetTimestamp();
        _renderer.Render(_pixels, size.Width, size.Height, levels, Model.PaletteSteps, Palette, _shape, offset, size.Height / Bounds.Height);
        using (var target = _bitmap!.Lock())
        {
            for (var y = 0; y < size.Height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(_pixels, y * size.Width * 4, target.Address + y * target.RowBytes, size.Width * 4);
            }
        }
        Drawn++;
        var took = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _costMs = Drawn == 1 ? took : _costMs + (took - _costMs) * 0.2;
        _rest.Interval = TimeSpan.FromMilliseconds(RestMs(_costMs));
        _rest.Start();
    }

    /// On the ground the landscape stands on, from the front to the back.
    private void DrawPassband(DrawingContext context, LocalSdrModel.WaterfallView frame)
    {
        Point At(double across, double depth)
        {
            var (x, y) = _shape.Point(across, depth, Bounds.Width, Bounds.Height);
            return new Point(x, y);
        }
        var (low, high, dial) = (Across(Model.PassbandHz.Low, frame), Across(Model.PassbandHz.High, frame), Across(Model.FrequencyHz, frame));
        context.DrawGeometry(Band, null, new PolylineGeometry([At(low, 0), At(high, 0), At(high, 1), At(low, 1)], isFilled: true));
        context.DrawLine(Edge, At(low, 0), At(low, 1));
        context.DrawLine(Edge, At(high, 0), At(high, 1));
        context.DrawLine(Dial, At(dial, 0), At(dial, 1));
        if (Transmit is { } transmit)
        {
            var across = Across(transmit.Hz, frame);
            DrawTransmit(context, transmit.Keyed, At(across, 0), At(across, 1));
        }
    }
}
