using System.Runtime.InteropServices;

namespace FTX1RemoteWindows.Services;

/// Flat waterfall, 3D panadapter, or both (3D on top). Port of
/// LocalSDRDisplayMode.
public enum KiwiDisplayMode { Waterfall, Panadapter, Both, Scope, ScopeBoth }

/// How the 3D panadapter is laid out — the Mac's Panadapter3DProjection
/// (Sources/FTX1Core/UI/LocalSDRPanadapter3D.swift, the source of truth): the
/// newest Depth waterfall rows as a surface, oldest at the back. The front row
/// spans the full width at the bottom, so it lines up with the frequency scale,
/// the flat waterfall and the passband; each older row sits higher (Rise of the
/// view's height at the back) and narrower (BackScale of the width at the
/// back), and a full-scale level stands Height of the view's height at the
/// front. Shared by the renderer, the passband overlay and the mouse mapping.
public sealed record KiwiPanadapterProjection
{
    public const int DepthMin = 24, DepthMax = 200;
    public const double RiseMin = 0.15, RiseMax = 0.7;
    public const double HeightMin = 0.1, HeightMax = 0.8;
    public const double BackScaleMin = 0.35, BackScaleMax = 1.0;
    public const int StandardDepth = 80;
    public const double StandardRise = 0.45, StandardHeight = 0.35, StandardBackScale = 0.6;

    /// Between the front row's base and the bottom edge, in view units.
    public const double BottomMargin = 3;

    public int Depth { get; }
    public double Rise { get; }
    public double Height { get; }
    public double BackScale { get; }

    public KiwiPanadapterProjection(int depth = StandardDepth, double rise = StandardRise,
                                    double height = StandardHeight, double backScale = StandardBackScale)
    {
        Depth = Math.Clamp(depth, DepthMin, DepthMax);
        Rise = Math.Clamp(rise, RiseMin, RiseMax);
        Height = Math.Clamp(height, HeightMin, HeightMax);
        BackScale = Math.Clamp(backScale, BackScaleMin, BackScaleMax);
    }

    /// Width scale at depth d (0 front … 1 back).
    public double ScaleAt(double d) => 1 - d * (1 - BackScale);

    /// The base line's y (y down) of the row at depth d.
    public double BaseY(double d, double viewHeight) => viewHeight - BottomMargin - d * Rise * viewHeight;

    /// Where a frequency at "fraction" of the front row (0 left … 1 right)
    /// sits at depth d on the base plane.
    public (double X, double Y) Point(double fraction, double d, double width, double height) =>
        (width / 2 + (fraction - 0.5) * ScaleAt(d) * width, BaseY(d, height));

    /// The front-row fraction under a point, read on the base plane (a point
    /// above the back row counts as the back row, below the front as the
    /// front) — so a click on a trace near the back tunes to it.
    public double Fraction(double x, double y, double width, double height)
    {
        if (width <= 0 || height <= 0)
        {
            return 0.5;
        }
        var d = Math.Clamp((BaseY(0, height) - y) / height / Rise, 0, 1);
        return 0.5 + (x - width / 2) / width / ScaleAt(d);
    }

    /// Fraction as an x in the front row's frame, the one every waterfall
    /// pointer handler works in.
    public double FrontX(double x, double y, double width, double height) => Fraction(x, y, width, height) * width;
}

/// KiwiWaterfallBitmap's rows as one byte each (the Kiwi's raw values), newest
/// first, for the 3D panadapter: its heights follow the current colour range
/// rather than the one a row was drawn with. The same append/shift/remap. Port
/// of PannableLevelRows.
public sealed class KiwiWaterfallLevels
{
    public int Width { get; }
    public int Height { get; }
    private readonly byte[] _bytes;
    private readonly byte[] _scratch;

    public KiwiWaterfallLevels(int width, int height)
    {
        Width = width;
        Height = height;
        _bytes = new byte[width * height];
        _scratch = new byte[width];
    }

    public ReadOnlySpan<byte> Row(int row) => _bytes.AsSpan(row * Width, Width);

    public void Append(byte[] bins)
    {
        Buffer.BlockCopy(_bytes, 0, _bytes, Width, _bytes.Length - Width);
        Buffer.BlockCopy(bins, 0, _bytes, 0, Math.Min(Width, bins.Length));
    }

    /// As KiwiWaterfallBitmap.Shift; what comes into view is 0.
    public void Shift(int bins)
    {
        if (bins == 0)
        {
            return;
        }
        var distance = Math.Min(Math.Abs(bins), Width);
        var kept = Width - distance;
        for (var row = 0; row < Height; row++)
        {
            var line = row * Width;
            if (kept > 0)
            {
                Buffer.BlockCopy(_bytes, bins > 0 ? line + distance : line, _bytes, bins > 0 ? line : line + distance, kept);
            }
            Array.Clear(_bytes, bins > 0 ? line + kept : line, distance);
        }
    }

    /// As KiwiWaterfallBitmap.Remap (new column → old column, −1 = blank).
    public void Remap(int[] map)
    {
        if (map.Length != Width)
        {
            Array.Clear(_bytes);
            return;
        }
        for (var row = 0; row < Height; row++)
        {
            var line = row * Width;
            for (var column = 0; column < Width; column++)
            {
                var from = map[column];
                _scratch[column] = from >= 0 ? _bytes[line + from] : (byte)0;
            }
            Buffer.BlockCopy(_scratch, 0, _bytes, line, Width);
        }
    }
}

/// Draws the 3D panadapter's surface and traces into a BGRA pixel buffer — the
/// picture the Mac's Metal shader makes, drawn on the CPU so Windows needs no
/// 3D graphics library. Rows are taken front to back, keeping for every pixel
/// column the highest pixel already covered (a "floating horizon"): a farther
/// row only shows above what is in front of it, which hides what a depth buffer
/// would hide, and each pixel is filled at most once. Not thread safe.
public sealed class KiwiPanadapterRenderer
{
    private const uint Black = 0xFF000000;

    private int[] _horizon = [];
    private float[] _previousY = [];
    private uint[] _previousColor = [];
    private bool[] _previousValid = [];
    private readonly uint[] _surfaceColors = new uint[256];
    private readonly uint[] _lineColors = new uint[256];

    /// pixels: width × height × 4 bytes, row-major, top row first. steps: wire
    /// byte → 0…255 palette step for the current range. palette: step → packed
    /// 0xAARRGGBB. offset: the picture's offset from the frame being drawn, as a
    /// fraction of the width (a pan in flight). pixelsPerUnit: device pixels per
    /// view unit, for the bottom margin.
    public void Render(byte[] pixels, int width, int height, KiwiWaterfallLevels levels, byte[] steps,
                       uint[] palette, KiwiPanadapterProjection projection, double offset, double pixelsPerUnit = 1)
    {
        var output = MemoryMarshal.Cast<byte, uint>(pixels.AsSpan(0, width * height * 4));
        output.Fill(Black);
        var bins = levels.Width;
        if (width <= 0 || height <= 0 || bins < 2)
        {
            return;
        }
        Prepare(width, height);
        BuildColors(palette);
        var depth = Math.Min(projection.Depth, levels.Height);
        var frontBase = height - KiwiPanadapterProjection.BottomMargin * pixelsPerUnit;

        for (var row = 0; row < depth; row++)
        {
            var d = depth > 1 ? (double)row / (depth - 1) : 0;
            var scale = projection.ScaleAt(d);
            var baseY = frontBase - d * projection.Rise * height;
            var amplitude = projection.Height * height * scale;
            var fog = (uint)Math.Round((1 - 0.6 * d) * 256);
            var data = levels.Row(row);
            var binsPerPixel = (bins - 1) / (width * scale);
            var lastValid = false;
            var lastY = 0f;

            for (var x = 0; x < width; x++)
            {
                var fraction = 0.5 + ((x + 0.5) / width - 0.5) / scale;
                var bin = (fraction - offset) * (bins - 1);
                if (bin < 0 || bin > bins - 1)
                {
                    _previousValid[x] = false;
                    lastValid = false;
                    continue;
                }
                double step;
                if (binsPerPixel > 1)
                {
                    // Several bins to a pixel: the strongest, so a narrow
                    // signal can't fall between two pixels.
                    var first = Math.Max(0, (int)(bin - binsPerPixel / 2 + 0.5));
                    var last = Math.Min(bins - 1, (int)(bin + binsPerPixel / 2 + 0.5));
                    var strongest = 0;
                    for (var i = first; i <= last; i++)
                    {
                        strongest = Math.Max(strongest, steps[data[i]]);
                    }
                    step = strongest;
                }
                else
                {
                    var low = (int)bin;
                    var high = Math.Min(low + 1, bins - 1);
                    var t = bin - low;
                    step = steps[data[low]] * (1 - t) + steps[data[high]] * t;
                }
                var index = (int)(step + 0.5);
                var y = (float)(baseY - step / 255 * amplitude);
                var color = Dim(_surfaceColors[index], fog);
                var top = Math.Clamp((int)y, 0, height - 1);
                var horizonBefore = _horizon[x];

                // The surface between the row in front and this one.
                if (row > 0 && _previousValid[x] && top < horizonBefore)
                {
                    var from = _previousY[x];
                    var span = from - y;
                    for (var py = top; py < horizonBefore; py++)
                    {
                        var t = span > 0.001f ? Math.Clamp((from - (py + 0.5f)) / span, 0f, 1f) : 1f;
                        output[py * width + x] = Mix(_previousColor[x], color, (uint)(t * 256));
                    }
                }

                // This row's trace, joined to the column on the left.
                var other = lastValid ? Math.Clamp((int)lastY, 0, height - 1) : top;
                var lineBottom = Math.Min(Math.Max(top, other), horizonBefore - 1);
                var line = Dim(_lineColors[index], fog);
                for (var py = Math.Min(top, other); py <= lineBottom; py++)
                {
                    output[py * width + x] = line;
                }

                _horizon[x] = Math.Min(horizonBefore, top);
                _previousY[x] = y;
                _previousColor[x] = color;
                _previousValid[x] = true;
                lastValid = true;
                lastY = y;
            }
        }
    }

    private void Prepare(int width, int height)
    {
        if (_horizon.Length != width)
        {
            _horizon = new int[width];
            _previousY = new float[width];
            _previousColor = new uint[width];
            _previousValid = new bool[width];
        }
        Array.Fill(_horizon, height);
        Array.Clear(_previousValid);
    }

    /// The shader's two colour rules, before the fog: the surface is the
    /// level's colour at 80 %; a trace is lifted toward white and never darker
    /// than a dim blue, so the noise floor still reads.
    private void BuildColors(uint[] palette)
    {
        for (var i = 0; i < 256; i++)
        {
            var c = palette[i];
            double r = (c >> 16) & 0xFF, g = (c >> 8) & 0xFF, b = c & 0xFF;
            _surfaceColors[i] = Pack(r * 0.8, g * 0.8, b * 0.8);
            _lineColors[i] = Pack(Math.Max(r + (255 - r) * 0.3, 0.12 * 255),
                                  Math.Max(g + (255 - g) * 0.3, 0.2 * 255),
                                  Math.Max(b + (255 - b) * 0.3, 0.55 * 255));
        }
    }

    private static uint Pack(double r, double g, double b) =>
        Black | (uint)Math.Round(r) << 16 | (uint)Math.Round(g) << 8 | (uint)Math.Round(b);

    /// color × amount / 256.
    private static uint Dim(uint color, uint amount) =>
        Black | (((color & 0x00FF00FF) * amount >> 8) & 0x00FF00FF) | (((color & 0x0000FF00) * amount >> 8) & 0x0000FF00);

    /// a toward b by amount / 256.
    private static uint Mix(uint a, uint b, uint amount)
    {
        var keep = 256 - amount;
        return Black
            | ((((a & 0x00FF00FF) * keep + (b & 0x00FF00FF) * amount) >> 8) & 0x00FF00FF)
            | ((((a & 0x0000FF00) * keep + (b & 0x0000FF00) * amount) >> 8) & 0x0000FF00);
    }
}
