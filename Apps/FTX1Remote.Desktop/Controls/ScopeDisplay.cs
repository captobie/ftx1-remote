using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop.Controls;

/// MAIN's audio, 0-4 kHz: a waterfall with the newest row on top, or the oscilloscope's
/// trace. The Windows app's, drawn from Core's ScopeProcessor. On a Pi 4 at the audio's
/// 21 frames a second it takes about a tenth of one core (docs/linux-port.md, step 6).
public sealed class ScopeDisplay : Control
{
    private const int Columns = ScopeProcessor.BinCount;
    internal const int Rows = 150;
    private static readonly int[] Colors = [.. Enumerable.Range(0, 256).Select(step => unchecked((int)WaterfallPalette.Packed(step)))];
    private static readonly Pen Frame = new(new SolidColorBrush(Avalonia.Media.Colors.Gray, 0.6), 1.5);
    private static readonly Pen Trace = new(new SolidColorBrush(Color.FromRgb(51, 255, 102)), 1.5);

    private readonly int[] _pixels = new int[Columns * Rows];
    private readonly WriteableBitmap _bitmap = new(new PixelSize(Columns, Rows), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
    private float[]? _trace;
    private bool _drawn = true;   // the bitmap is up to date
    private ScopeDisplayMode _mode;

    public ScopeDisplay()
    {
        Height = 150;
        ClipToBounds = true;
        Clear();
    }

    public ScopeDisplayMode Mode
    {
        get => _mode;
        set
        {
            _mode = value;
            InvalidateVisual();
        }
    }

    /// For the tests: the colors, newest row first; and the trace.
    internal IReadOnlyList<int> Pixels => _pixels;
    internal float[]? LastTrace => _trace;

    /// Both are kept up, so that switching between them shows no gap.
    public void Add(ScopeFrame frame, bool pauseWaterfall)
    {
        if (!pauseWaterfall)
        {
            Array.Copy(_pixels, 0, _pixels, Columns, _pixels.Length - Columns);
            for (var x = 0; x < Columns; x++)
            {
                _pixels[x] = Colors[WaterfallPalette.Index(frame.WaterfallRow[x])];
            }
            _drawn = false;
        }
        _trace = frame.Oscilloscope;
        InvalidateVisual();
    }

    public void Clear()
    {
        Array.Fill(_pixels, Colors[0]);
        _drawn = false;
        _trace = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size).Deflate(0.75);
        var inside = bounds.Deflate(0.75);
        context.DrawRectangle(Brushes.Black, null, bounds, 8, 8);
        using (context.PushClip(new RoundedRect(inside, 7)))
        {
            if (_mode == ScopeDisplayMode.Waterfall)
            {
                if (!_drawn)
                {
                    using var target = _bitmap.Lock();
                    for (var y = 0; y < Rows; y++)
                    {
                        Marshal.Copy(_pixels, y * Columns, target.Address + y * target.RowBytes, Columns);
                    }
                    _drawn = true;
                }
                context.DrawImage(_bitmap, new Rect(0, 0, Columns, Rows), inside);
            }
            else if (_trace is { Length: > 1 } trace)
            {
                var line = new StreamGeometry();
                using (var path = line.Open())
                {
                    Point At(int i) => new(inside.X + i * inside.Width / (trace.Length - 1), inside.Center.Y - trace[i] * inside.Height / 2);
                    path.BeginFigure(At(0), false);
                    for (var i = 1; i < trace.Length; i++)
                    {
                        path.LineTo(At(i));
                    }
                    path.EndFigure(false);
                }
                context.DrawGeometry(null, Trace, line);
            }
        }
        context.DrawRectangle(null, Frame, bounds, 8, 8);
    }
}
