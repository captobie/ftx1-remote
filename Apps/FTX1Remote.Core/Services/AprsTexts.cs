using System.Globalization;
using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services;

/// What the APRS windows and settings show and accept, the same in the Windows and Linux
/// apps.
public static class AprsTexts
{
    /// Common symbols of the primary table; anything else can be typed.
    public static readonly (string Code, string NameKey)[] Symbols =
    [
        ("/-", "aprsSymbol.house"), ("/y", "aprsSymbol.yagi"), ("/>", "aprsSymbol.car"), ("/k", "aprsSymbol.truck"),
        ("/R", "aprsSymbol.rv"), ("/[", "aprsSymbol.person"), ("/b", "aprsSymbol.bicycle"), ("/s", "aprsSymbol.boat"),
        ("/'", "aprsSymbol.aircraft"), ("/;", "aprsSymbol.portable"),
    ];

    /// By position ambiguity, 0 to 4.
    public static readonly string[] AmbiguityKeys =
    [
        "settings.aprsTransmit.ambiguityExact", "settings.aprsTransmit.ambiguity1", "settings.aprsTransmit.ambiguity2",
        "settings.aprsTransmit.ambiguity3", "settings.aprsTransmit.ambiguity4",
    ];

    public static string Source(AprsSource source) => source == AprsSource.Main ? "Main" : "Sub";

    public static string Position(AprsStation station) => station is { Latitude: { } latitude, Longitude: { } longitude }
        ? string.Create(CultureInfo.InvariantCulture, $"{latitude:0.0000}, {longitude:0.0000}") : "—";

    public static string Delivery(AprsDelivery delivery) => delivery.State switch
    {
        AprsDeliveryState.Pending when delivery.Note is { } note => Loc.F("aprsDelivery.waiting", note),
        AprsDeliveryState.Pending => delivery.Attempts == 0
            ? Loc.S("aprsDelivery.queued") : Loc.F("aprsDelivery.sent", delivery.Attempts, AprsMessaging.RetryDelays.Length),
        AprsDeliveryState.Acked => Loc.S("aprsDelivery.acked"),
        AprsDeliveryState.Rejected => Loc.S("aprsDelivery.rejected"),
        AprsDeliveryState.Failed when delivery.Note is { } note => Loc.F("aprsDelivery.failedReason", note),
        AprsDeliveryState.Failed => Loc.S("aprsDelivery.failed"),
        _ => Loc.S("aprsDelivery.cancelled"),
    };

    /// "3 min ago".
    public static string Ago(DateTimeOffset now, DateTimeOffset at) => (now - at) switch
    {
        { TotalMinutes: < 1 } => Loc.S("common.justNow"),
        { TotalHours: < 1 } and var e => Loc.F("common.xMinAgo", (int)e.TotalMinutes),
        { TotalDays: < 1 } and var e => Loc.F("common.xHAgo", (int)e.TotalHours),
        var e => Loc.F("common.xDAgo", (int)e.TotalDays),
    };

    public static bool IsSymbol(string text) => text.Length == 2 && text.All(c => c is >= ' ' and <= '~');

    /// Decimal degrees with "." or ","; empty is no position. False when it is neither.
    public static bool ParseCoordinate(string text, double limit, out double? value)
    {
        value = null;
        var cleaned = text.Trim().Replace(',', '.');
        if (cleaned.Length == 0)
        {
            return true;
        }
        if (!double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            || !double.IsFinite(parsed) || Math.Abs(parsed) > limit)
        {
            return false;
        }
        value = parsed;
        return true;
    }

    /// With a "." whatever the language, at most 6 places.
    public static string Coordinate(double? value) => value?.ToString("0.######", CultureInfo.InvariantCulture) ?? "";
}
