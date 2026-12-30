namespace FTX1RemoteWindows.Services;

/// Intensity → color: black (no signal) through blue, cyan, green, yellow
/// to red — the Mac's WaterfallPalette stops, quantized to a 256-entry
/// table built once.
public static class WaterfallPalette
{
    private static readonly (float Threshold, byte R, byte G, byte B)[] Stops =
    [
        (0.00f, 0, 0, 0),
        (0.25f, 0, 0, 180),
        (0.50f, 0, 180, 180),
        (0.75f, 0, 220, 0),
        (0.90f, 255, 220, 0),
        (1.00f, 255, 40, 0),
    ];

    /// One of the 256 colors.
    public readonly record struct Color(byte R, byte G, byte B);

    public static readonly Color[] Lut = Enumerable.Range(0, 256).Select(i => ColorFor(i / 255f)).ToArray();

    /// Table step 0…255 as a packed 0xAARRGGBB, for the MyKiwiSDR waterfall's
    /// own pixel buffer (KiwiWaterfallBitmap).
    public static uint Packed(int step)
    {
        var c = Lut[Math.Clamp(step, 0, 255)];
        return 0xFF000000u | (uint)c.R << 16 | (uint)c.G << 8 | c.B;
    }

    /// Clamps (so NaN or out-of-range can't index out of bounds) and rounds
    /// to the nearest of the table's steps.
    public static int Index(float value)
    {
        var clamped = float.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);
        return (int)(clamped * 255 + 0.5f);
    }

    private static Color ColorFor(float value)
    {
        var lower = Stops[0];
        var upper = Stops[^1];
        for (var i = 0; i < Stops.Length - 1; i++)
        {
            if (value <= Stops[i + 1].Threshold)
            {
                lower = Stops[i];
                upper = Stops[i + 1];
                break;
            }
        }
        var span = upper.Threshold - lower.Threshold;
        var t = span > 0 ? (value - lower.Threshold) / span : 0;
        byte Lerp(byte a, byte b) => (byte)(a + (b - a) * t);
        return new Color(Lerp(lower.R, upper.R), Lerp(lower.G, upper.G), Lerp(lower.B, upper.B));
    }
}
