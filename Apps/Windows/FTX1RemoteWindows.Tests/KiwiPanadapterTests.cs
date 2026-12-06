using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The 3D panadapter: the Mac's Panadapter3DProjectionTests case for case, plus
/// the CPU renderer that stands in for its Metal shader.
public class KiwiPanadapterTests
{
    private const double Width = 1000, Height = 400;
    private static readonly KiwiPanadapterProjection Projection = new(80, 0.5, 0.3, 0.5);

    [Fact]
    public void FrontRowSpansTheWidth()
    {
        Assert.Equal(0, Projection.Point(0, 0, Width, Height).X);
        Assert.Equal(1000, Projection.Point(1, 0, Width, Height).X);
        Assert.Equal(400 - KiwiPanadapterProjection.BottomMargin, Projection.BaseY(0, Height));
    }

    [Fact]
    public void BackRowIsNarrowerAndHigher()
    {
        var left = Projection.Point(0, 1, Width, Height);
        Assert.Equal(250, left.X);
        Assert.Equal(750, Projection.Point(1, 1, Width, Height).X);
        Assert.Equal(400 - KiwiPanadapterProjection.BottomMargin - 200, left.Y);
    }

    [Fact]
    public void PointerReadsTheBasePlane()
    {
        foreach (var d in new[] { 0.0, 0.3, 0.75, 1.0 })
        {
            foreach (var f in new[] { 0.1, 0.5, 0.82 })
            {
                var (x, y) = Projection.Point(f, d, Width, Height);
                Assert.Equal(f, Projection.Fraction(x, y, Width, Height), 9);
            }
        }
        // Above the back row counts as the back row; below the front as the front.
        Assert.Equal(0, Projection.Fraction(250, 0, Width, Height), 9);
        Assert.Equal(0, Projection.Fraction(0, 400, Width, Height), 9);
    }

    [Fact]
    public void SettingsAreClamped()
    {
        var wild = new KiwiPanadapterProjection(5000, 5, -1, 0);
        Assert.Equal(KiwiPanadapterProjection.DepthMax, wild.Depth);
        Assert.Equal(KiwiPanadapterProjection.RiseMax, wild.Rise);
        Assert.Equal(KiwiPanadapterProjection.HeightMin, wild.Height);
        Assert.Equal(KiwiPanadapterProjection.BackScaleMin, wild.BackScale);
    }

    [Fact]
    public void LevelRowsShiftRemapAndKeepNewestFirst()
    {
        var rows = new KiwiWaterfallLevels(4, 3);
        rows.Append([1, 2, 3, 4]);
        rows.Append([5, 6, 7, 8]);
        rows.Shift(1);
        Assert.Equal(new byte[] { 6, 7, 8, 0 }, rows.Row(0).ToArray());
        Assert.Equal(new byte[] { 2, 3, 4, 0 }, rows.Row(1).ToArray());
        rows.Shift(-1);
        Assert.Equal(new byte[] { 0, 6, 7, 8 }, rows.Row(0).ToArray());
        rows.Remap([1, 1, -1, 3]);
        Assert.Equal(new byte[] { 6, 6, 0, 8 }, rows.Row(0).ToArray());
    }

    private const int PictureWidth = 200, PictureHeight = 100;
    private static readonly byte[] Identity = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
    private static readonly uint[] Grey = Enumerable.Range(0, 256).Select(i => 0xFF000000u | (uint)(i * 0x010101)).ToArray();

    private static byte[] Render(KiwiWaterfallLevels levels, KiwiPanadapterProjection projection, double offset = 0)
    {
        var pixels = new byte[PictureWidth * PictureHeight * 4];
        new KiwiPanadapterRenderer().Render(pixels, PictureWidth, PictureHeight, levels, Identity, Grey, projection, offset);
        return pixels;
    }

    private static int Red(byte[] pixels, int x, int y) => pixels[(y * PictureWidth + x) * 4 + 2];

    /// The topmost drawn pixel of a column, or the height if it is black.
    private static int Top(byte[] pixels, int x)
    {
        for (var y = 0; y < PictureHeight; y++)
        {
            var o = (y * PictureWidth + x) * 4;
            if (pixels[o] != 0 || pixels[o + 1] != 0 || pixels[o + 2] != 0)
            {
                return y;
            }
        }
        return PictureHeight;
    }

    private static KiwiWaterfallLevels Flat(byte level, int bins = 64)
    {
        var levels = new KiwiWaterfallLevels(bins, 200);
        for (var row = 0; row < 200; row++)
        {
            levels.Append(Enumerable.Repeat(level, bins).ToArray());
        }
        return levels;
    }

    [Fact]
    public void AFlatBandIsATrapezoid()
    {
        var projection = new KiwiPanadapterProjection(80, 0.5, 0.3, 0.5);
        var pixels = Render(Flat(0), projection);
        // Front row at the bottom margin, back row half way up and half as wide.
        Assert.InRange(Top(pixels, 100), 46, 48);
        Assert.Equal(0, Red(pixels, 100, PictureHeight - 1));
        Assert.InRange(Top(pixels, 0), 94, 97);
        Assert.InRange(Top(pixels, 199), 94, 97);
        // Beside the back row: black. No holes between the rows.
        Assert.Equal(0, Red(pixels, 10, 50));
        for (var y = 48; y <= 96; y++)
        {
            var o = (y * PictureWidth + 100) * 4;
            Assert.True(pixels[o] > 0, $"hole at {y}");
        }
    }

    [Fact]
    public void ATallFrontRowHidesWhatIsBehindIt()
    {
        var projection = new KiwiPanadapterProjection(24, 0.15, 0.8, 1);
        var levels = Flat(0);
        var loud = Flat(255);
        // Everything quiet except the newest row, then the reverse.
        levels.Append(Enumerable.Repeat((byte)255, 64).ToArray());
        loud.Append(new byte[64]);
        var front = Render(levels, projection);
        // 100 − 3 − 0.8 × 100 = 17: the front trace; nothing shows above it.
        Assert.InRange(Top(front, 100), 16, 18);
        var back = Render(loud, projection);
        Assert.InRange(Top(back, 100), 1, 6);
    }

    [Fact]
    public void ANarrowSignalSurvivesManyBinsPerPixel()
    {
        var bins = new byte[1024];
        bins[513] = 255;
        var levels = new KiwiWaterfallLevels(1024, 200);
        levels.Append(bins);
        var pixels = Render(levels, new KiwiPanadapterProjection(24, 0.15, 0.8, 1));
        var peak = Enumerable.Range(0, PictureWidth).Min(x => Top(pixels, x));
        Assert.InRange(peak, 16, 18);
    }

    [Fact]
    public void AnOffsetMovesThePictureSideways()
    {
        var pixels = Render(Flat(128), new KiwiPanadapterProjection(24, 0.3, 0.3, 1), offset: 0.5);
        Assert.Equal(PictureHeight, Top(pixels, 50));
        Assert.True(Top(pixels, 150) < PictureHeight);
    }
}
