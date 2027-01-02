using System.Globalization;

namespace FTX1RemoteWindows.Models;

/// Transmit privileges as the license tables show them, and what is typed
/// there.
public static class PrivilegeText
{
    public static string Mhz(long hz) => (hz / 1_000_000.0).ToString("0.000######", CultureInfo.InvariantCulture);

    /// With a point, or the decimal sign of the computer's language. Null if
    /// it isn't a frequency.
    public static long? ParseMhz(string? text)
    {
        text = text?.Trim();
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var mhz)
            && !double.TryParse(text, NumberStyles.Float, Loc.OsCulture, out mhz))
        {
            return null;
        }
        return mhz is >= 0 and < 1_000_000 ? (long)Math.Round(mhz * 1_000_000) : null;
    }

    public static string Modes(PrivilegeSegment segment) => segment.OnlyModes is { } only
        ? ModeList(only)
        : string.Join(", ", TransmitEmissionExtensions.All.Where(segment.Emissions.Contains).Select(e => e.DisplayName()));

    /// Swift raw values in the Mac's RigMode order, shown by display name.
    public static string ModeList(IEnumerable<string> modes)
    {
        string[] order = ["USB", "LSB", "CW", "FM", "AM", "RTTY", "PKTUSB", "FM-D", "C4FM"];
        return string.Join(", ", modes.OrderBy(m => Array.IndexOf(order, m) is var i and >= 0 ? i : order.Length)
            .Select(m => m == "C4FM" ? "C4FM" : RigModeExtensions.FromRawValue(m)?.DisplayName() ?? m));
    }

    /// What a custom row says beside its boxes: what is wrong with them
    /// (the segment then allows nothing new, or nothing), or the modes it is
    /// limited to. Null: nothing to say.
    public static (string Text, bool IsProblem)? Note(PrivilegeSegment segment, string? from, string? to)
    {
        if (ParseMhz(from) is null || ParseMhz(to) is null)
        {
            return (Loc.S("settings.license.notAFrequencyIn"), true);
        }
        if (segment.LowerHz > segment.UpperHz)
        {
            return (Loc.S("settings.license.fromIsAboveTo"), true);
        }
        return segment.OnlyModes is { } only ? (Loc.F("settings.license.onlyX", ModeList(only)), false) : null;
    }
}
