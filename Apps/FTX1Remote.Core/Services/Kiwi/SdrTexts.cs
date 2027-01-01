using System.Globalization;

namespace FTX1RemoteWindows.Services;

/// What the SDR windows of both apps say about a session, and how they write its numbers.
public static class SdrTexts
{
    public static string Message(KiwiSdrError? error) => error?.Kind switch
    {
        KiwiErrorKind.InvalidHost => Loc.S("localSdr.error.invalidHost"),
        KiwiErrorKind.BadPassword => Loc.S("localSdr.error.badPassword"),
        KiwiErrorKind.Busy => Loc.S("localSdr.error.busy"),
        KiwiErrorKind.Down => Loc.S("localSdr.error.down"),
        KiwiErrorKind.Redirect => Loc.F("localSdr.error.redirect", error.Detail),
        KiwiErrorKind.Refused => Loc.F("localSdr.error.refused", error.Code),
        KiwiErrorKind.Unreachable => Loc.F("localSdr.error.unreachable", error.Detail),
        KiwiErrorKind.NoResponse => Loc.S("localSdr.error.noResponse"),
        _ => "",
    };

    /// S-units with S9 = −73 dBm and 6 dB a unit, then dB over S9.
    public static string SUnits(double dbm)
    {
        if (dbm >= -73)
        {
            var over = (int)Math.Round(dbm + 73);
            return over <= 0 ? "S9" : $"S9+{over}";
        }
        return $"S{Math.Max(0, (int)Math.Round((dbm + 127) / 6))}";
    }

    public static string KHz(int hz)
    {
        var text = (hz / 1000.0).ToString("F3", CultureInfo.InvariantCulture).TrimEnd('0');
        return text.EndsWith('.') ? text[..^1] : text;
    }

    /// Hz from a field in kHz; null if it isn't one.
    public static int? ParseKHz(string? text) =>
        double.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var kHz)
            && kHz > 0 && kHz < int.MaxValue / 1000
            ? (int)Math.Round(kHz * 1000, MidpointRounding.AwayFromZero)
            : null;

    public static string Span(double hz) => hz >= 1_000_000
        ? $"{(hz / 1e6).ToString(hz >= 10_000_000 ? "F0" : "F1", CultureInfo.InvariantCulture)} MHz"
        : $"{(hz / 1000).ToString("F1", CultureInfo.InvariantCulture)} kHz";

    /// Between the frequency scale's labels, about 80 points apart.
    public static double TickSpacing(double spanHz, double width)
    {
        var labels = Math.Max(2, width / 80);
        var raw = spanHz / labels;
        var power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        foreach (var factor in new[] { 1.0, 2, 5, 10 })
        {
            if (factor * power >= raw)
            {
                return factor * power;
            }
        }
        return 10 * power;
    }
}
