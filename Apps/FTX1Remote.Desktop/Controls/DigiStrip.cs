using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Digi;

namespace FTX1Remote.Desktop.Controls;

/// The RTTY/PSK window's tuning strip: the selected receiver's audio, 0-3 kHz, the newest
/// row on top, with yellow marks at the tones (RTTY) or around the carrier (PSK). A click
/// is <see cref="Clicked"/>.
public sealed class DigiStrip : Control
{
    private const double ScaleHeight = 16;
    public const double FullHeight = 72 + ScaleHeight, LowHeight = 40 + ScaleHeight;
    private const int Rows = 64;
    private static readonly int[] Colors = [.. Enumerable.Range(0, 256).Select(step => unchecked((int)WaterfallPalette.Packed(step)))];
    private static readonly IBrush Yellow = new SolidColorBrush(Color.FromArgb(217, 255, 235, 0));
    private static readonly Pen Mark = new(Yellow, 1.5);

    private int[] _pixels = [];
    private WriteableBitmap? _bitmap;
    private int _columns;
    private bool _drawn;
    private (double Center, double Width, bool IsRtty) _signal;

    public DigiStrip()
    {
        Height = FullHeight;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Cross);
        PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(this);
            if (point.Properties.IsLeftButtonPressed && Bounds.Width > 0 && point.Position.Y < Bounds.Height - ScaleHeight)
            {
                Clicked?.Invoke(point.Position.X / Bounds.Width * DigiReceiver.StripSpanHz);
            }
        };
    }

    /// The frequency clicked, in Hz.
    public event Action<double>? Clicked;

    /// For the tests: where a frequency is, and whether there is a picture.
    internal double XOf(double hz) => hz / DigiReceiver.StripSpanHz * Bounds.Width;
    internal bool HasRows => _columns > 0;

    public void Add(float[] row)
    {
        if (row.Length == 0)
        {
            return;
        }
        if (row.Length != _columns)
        {
            _columns = row.Length;
            _pixels = new int[_columns * Rows];
            Array.Fill(_pixels, Colors[0]);
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(new PixelSize(_columns, Rows), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }
        Array.Copy(_pixels, 0, _pixels, _columns, _pixels.Length - _columns);
        for (var x = 0; x < _columns; x++)
        {
            _pixels[x] = Colors[WaterfallPalette.Index(row[x])];
        }
        _drawn = false;
        InvalidateVisual();
    }

    /// <paramref name="widthHz"/>: between the tones, or of the PSK signal.
    public void ShowSignal(double centerHz, double widthHz, bool isRtty)
    {
        if (_signal != (centerHz, widthHz, isRtty))
        {
            _signal = (centerHz, widthHz, isRtty);
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        var picture = new Rect(0, 0, Bounds.Width, Bounds.Height - ScaleHeight);
        context.FillRectangle(Brushes.Black, picture);
        if (_bitmap is { } bitmap)
        {
            if (!_drawn)
            {
                using var target = bitmap.Lock();
                for (var y = 0; y < Rows; y++)
                {
                    Marshal.Copy(_pixels, y * _columns, target.Address + y * target.RowBytes, _columns);
                }
                _drawn = true;
            }
            context.DrawImage(bitmap, new Rect(0, 0, _columns, Rows), picture);
        }
        var (left, right) = (XOf(_signal.Center - _signal.Width / 2), XOf(_signal.Center + _signal.Width / 2));
        if (_signal.IsRtty)
        {
            context.DrawLine(Mark, new Point(left, 0), new Point(left, picture.Height));
            context.DrawLine(Mark, new Point(right, 0), new Point(right, picture.Height));
        }
        else if (_signal.Width > 0)
        {
            context.DrawRectangle(null, Mark, new Rect(left, 0.75, Math.Max(right - left, 3), picture.Height - 1.5));
        }
        var ink = GetValue(TextBlock.ForegroundProperty);
        for (var hz = 500; hz < (int)DigiReceiver.StripSpanHz; hz += 500)
        {
            var label = new FormattedText(hz.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, ink);
            context.DrawText(label, new Point(XOf(hz) - label.Width / 2, picture.Height + 2));
        }
    }
}
