using System.Globalization;
using System.Text.RegularExpressions;
using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services.DxCluster;

/// One DX cluster spot — the Mac's DXSpot (Sources/FTX1Core/DXCluster/
/// DXSpot.swift stays the source of truth): "DX de <spotter>: <kHz> <call>
/// <comment> <hhmm>Z", the line every DX Spider / AR-Cluster / CC Cluster
/// node sends (and the Reverse Beacon Network, whose spotters end in "-#").
public sealed record DxSpot(
    string DxCall,
    string Spotter,
    long FrequencyHz,
    string Comment,
    DateTime TimeUtc,
    string? SpotterLocator,
    DateTime ReceivedAtUtc,
    int Count = 1)
{
    public string Id => $"{DxCall}@{FrequencyHz}";

    /// Two spots of one call closer than this are the same signal.
    public const long SameSignalHz = 3_000;

    private static readonly Regex Pattern = new(
        @"^DX de ([A-Z0-9/#@\-]+):?\s*(\d+(?:\.\d+)?)\s+(\S+)\s+(.*?)\s*(\d{4})Z(?:\s+([A-R]{2}\d{2}[A-X]{0,2}))?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// The spot on line, or null if it isn't one. now (UTC) places the hh:mm:
    /// today, or yesterday when that would be over an hour ahead.
    public static DxSpot? Parse(string line, DateTime nowUtc)
    {
        var match = Pattern.Match(line.Trim());
        if (!match.Success
            || !double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var kHz))
        {
            return null;
        }
        var hz = (long)Math.Round(kHz * 1000, MidpointRounding.AwayFromZero);
        var call = match.Groups[3].Value;
        if (hz < 10_000 || !call.Any(char.IsLetter))
        {
            return null;
        }
        var hhmm = match.Groups[5].Value;
        var hour = int.Parse(hhmm[..2], CultureInfo.InvariantCulture);
        var minute = int.Parse(hhmm[2..], CultureInfo.InvariantCulture);
        if (hour >= 24 || minute >= 60)
        {
            return null;
        }
        var locator = match.Groups[6].Success && match.Groups[6].Length > 0 ? match.Groups[6].Value.ToUpperInvariant() : null;
        return new DxSpot(call.ToUpperInvariant(), match.Groups[1].Value.ToUpperInvariant(), hz, match.Groups[4].Value,
            SpotTime(hour, minute, nowUtc), locator, nowUtc);
    }

    internal static DateTime SpotTime(int hour, int minute, DateTime nowUtc)
    {
        var today = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, hour, minute, 0, DateTimeKind.Utc);
        return (today - nowUtc).TotalSeconds > 3600 ? today.AddDays(-1) : today;
    }

    private static readonly HashSet<string> DigitalWords =
    [
        "FT8", "FT4", "RTTY", "PSK", "PSK31", "PSK63", "BPSK", "JS8", "FSK", "DIGI", "OLIVIA", "SSTV", "MSK144",
        "Q65", "JT65", "JT9", "WSPR", "FREEDV", "RADE", "MFSK", "VARA", "PACKET",
    ];

    private static readonly HashSet<string> ModeWords =
        [.. DigitalWords, "CW", "SSB", "USB", "LSB", "AM", "FM"];

    private HashSet<string> CommentWords =>
        [.. Regex.Split(Comment.ToUpperInvariant(), "[^A-Z0-9]+").Where(w => w.Length > 0)];

    /// The Kiwi mode to hear the spot in: from the comment ("CW", "FT8", "SSB"
    /// …), else from where it is (CW/data sub-band → CW, phone → the band's
    /// sideband, broadcast → AM, near an FT8/FT4/… dial → USB). null = keep.
    public KiwiSdrMode? KiwiMode
    {
        get
        {
            var words = CommentWords;
            if (words.Contains("CW"))
            {
                return KiwiSdrMode.Cw;
            }
            if (words.Overlaps(DigitalWords) || words.Any(w => w.StartsWith("FT8") || w.StartsWith("FT4")))
            {
                return KiwiSdrMode.Usb;
            }
            if (words.Contains("USB")) return KiwiSdrMode.Usb;
            if (words.Contains("LSB")) return KiwiSdrMode.Lsb;
            if (words.Contains("SSB")) return Sideband(FrequencyHz);
            if (words.Contains("AM")) return KiwiSdrMode.Am;
            if (words.Contains("FM")) return KiwiSdrMode.Fm;
            if (BandPlan.BandContaining(FrequencyHz) is { } band)
            {
                if (ArrlBandPlan.MarkersFor(band).Any(m =>
                        IsDigital(m.Kind) && FrequencyHz >= m.LowerHz && FrequencyHz <= m.LowerHz + 3_000))
                {
                    return KiwiSdrMode.Usb;
                }
                var segment = AmateurBandPlan.Segments(band)
                    .FirstOrDefault(s => FrequencyHz >= s.LowerHz && FrequencyHz < s.UpperHz);
                return segment?.Usage switch
                {
                    AmateurBandUsage.CwData or AmateurBandUsage.CwOnly => KiwiSdrMode.Cw,
                    AmateurBandUsage.Phone => Sideband(FrequencyHz),
                    AmateurBandUsage.Channel => KiwiSdrMode.Usb,
                    _ => null,
                };
            }
            return BandHints.Hints(FrequencyHz, FrequencyHz + 1).Any(h => h.Kind == BandHintKind.Broadcast)
                ? KiwiSdrMode.Am
                : null;
        }
    }

    /// Where to put the dial: a spot within 3 kHz above an FT8/FT4/JS8/WSPR/
    /// PSK31 dial, heard in USB, goes to that dial — only when the comment
    /// names that mode, or no mode at all; anything else to the spot itself.
    public long TuneFrequencyHz
    {
        get
        {
            if (KiwiMode != KiwiSdrMode.Usb || BandPlan.BandContaining(FrequencyHz) is not { } band)
            {
                return FrequencyHz;
            }
            var named = CommentWords;
            named.IntersectWith(ModeWords);
            var dial = ArrlBandPlan.MarkersFor(band).FirstOrDefault(m =>
                IsDigital(m.Kind) && FrequencyHz >= m.LowerHz && FrequencyHz <= m.LowerHz + 3_000
                && (named.Count == 0 || named.Overlaps(WordsFor(m.Kind))));
            return dial?.LowerHz ?? FrequencyHz;
        }
    }

    private static bool IsDigital(BandPlanMarkerKind kind) => kind is BandPlanMarkerKind.Ft8 or BandPlanMarkerKind.Ft4
        or BandPlanMarkerKind.Js8 or BandPlanMarkerKind.Wspr or BandPlanMarkerKind.Psk31;

    private static string[] WordsFor(BandPlanMarkerKind kind) => kind switch
    {
        BandPlanMarkerKind.Ft8 => ["FT8"],
        BandPlanMarkerKind.Ft4 => ["FT4"],
        BandPlanMarkerKind.Js8 => ["JS8"],
        BandPlanMarkerKind.Wspr => ["WSPR"],
        BandPlanMarkerKind.Psk31 => ["PSK", "PSK31", "BPSK"],
        _ => [],
    };

    /// LSB below 10 MHz (60 m is USB), USB from there up.
    internal static KiwiSdrMode Sideband(long hz) =>
        BandPlan.BandContaining(hz)?.Name == "60m" || hz >= 10_000_000 ? KiwiSdrMode.Usb : KiwiSdrMode.Lsb;
}
