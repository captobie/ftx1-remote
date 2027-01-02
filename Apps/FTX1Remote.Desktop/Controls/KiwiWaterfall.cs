using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop.Controls;

/// The SDR's waterfall, newest row on top.
public sealed class KiwiWaterfall(LocalSdrModel model, Func<string> placeholder)
    : SdrPicture(model, placeholder, Loc.S("mainWindow.waterfall"), Loc.S("localSdr.waterfall.help"))
{
    private WriteableBitmap? _bitmap;
    private bool _drawn;

    protected override void NewRow()
    {
        _drawn = false;
        base.NewRow();
    }

    public override void Render(DrawingContext context)
    {
        var picture = new Rect(Bounds.Size);
        context.FillRectangle(Brushes.Black, picture);
        if (Frame is not { } frame || Model.Bitmap is not { } rows || Model.PicturePosition is not { } position || Bounds.Width <= 0)
        {
            DrawPlaceholder(context);
            return;
        }
        Copy(rows);
        context.DrawImage(_bitmap!, new Rect(0, 0, rows.Width, rows.Height), picture.Translate(new Vector(Offset(position, frame) * picture.Width, 0)));
        DrawOverlay(context, frame);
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
}

/// The frequencies under the pictures.
public sealed class SdrScale : Control
{
    private readonly LocalSdrModel _model;

    public SdrScale(LocalSdrModel model)
    {
        _model = model;
        Height = 18;
        ClipToBounds = true;
        IsHitTestVisible = false;
    }

    public override void Render(DrawingContext context)
    {
        if (SdrPicture.FrameOf(_model) is not { } frame || Bounds.Width <= 0)
        {
            return;
        }
        var ink = GetValue(TextBlock.ForegroundProperty);
        var pen = new Pen(ink);
        var geometry = _model.Geometry;
        var span = geometry.SpanHz(frame.Zoom);
        var left = geometry.HzAtColumn(0, frame.Start, frame.Zoom);
        var spacing = SdrTexts.TickSpacing(span, Bounds.Width);
        var digits = Math.Max(0, (int)Math.Ceiling(-Math.Log10(spacing / 1_000_000)));
        for (var hz = Math.Ceiling(left / spacing) * spacing; hz <= left + span; hz += spacing)
        {
            var x = geometry.Column(hz, frame.Start, frame.Zoom) / geometry.FftSize * Bounds.Width;
            context.DrawLine(pen, new Point(x, 0), new Point(x, 4));
            var label = new FormattedText((hz / 1_000_000).ToString("F" + digits, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, Typeface.Default, 10, ink);
            context.DrawText(label, new Point(x - label.Width / 2, 4));
        }
    }
}
