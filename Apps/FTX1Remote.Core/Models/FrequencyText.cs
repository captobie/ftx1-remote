using System.Globalization;

namespace FTX1RemoteWindows.Models;

/// Frequencies as text. Always with "." whatever the language: the radio's own
/// grouping, and what operators type.
public static class FrequencyText
{
    /// 14.074.000 (MHz.kHz.Hz).
    public static string Grouped(long hz) =>
        $"{hz / 1_000_000}.{hz / 1_000 % 1_000:000}.{hz % 1_000:000}";

    public static string MHz(long hz) =>
        (hz / 1_000_000.0).ToString("0.000000", CultureInfo.InvariantCulture);

    /// MHz as typed ("14.074"), or in the display's own grouping
    /// ("14.074.000" = MHz.kHz.Hz).
    public static long? Parse(string text)
    {
        text = text.Trim();
        var parts = text.Split('.');
        if (parts.Length == 3
            && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var mhz)
            && parts[1].Length == 3 && parts[2].Length == 3
            && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var khz)
            && long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var hz))
        {
            return mhz * 1_000_000 + khz * 1_000 + hz;
        }
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) && value > 0)
        {
            return (long)Math.Round(value * 1_000_000);
        }
        return null;
    }
}
