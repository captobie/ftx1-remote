using System.Globalization;
using FTX1RemoteWindows.Services.DxCluster;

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

    /// How the DX cluster is doing; "" while it is off.
    public static string Spots(DxSpotStore spots)
    {
        var host = spots.HostShown;
        return spots.Status switch
        {
            DxSpotStore.State.Off => "",
            DxSpotStore.State.NeedsCallsign => Loc.S("localSdr.spots.needsCallsign"),
            DxSpotStore.State.BadHost => Loc.F("localSdr.spots.badHost", host),
            DxSpotStore.State.Connecting or DxSpotStore.State.LoggingIn => Loc.F("localSdr.spots.connecting", host),
            DxSpotStore.State.Connected => Loc.F("localSdr.spots.connected", host, spots.Spots.Count),
            _ => spots.Retrying ? Loc.F("localSdr.spots.retrying", Reason(spots, host)) : Reason(spots, host),
        };
    }

    private static string Reason(DxSpotStore spots, string host) => spots.Problem switch
    {
        DxClusterProblem.HostNotFound => Loc.F("localSdr.spots.problem.hostNotFound", host),
        DxClusterProblem.Refused => Loc.F("localSdr.spots.problem.refused", host),
        DxClusterProblem.TimedOut => Loc.F("localSdr.spots.problem.timedOut", host),
        DxClusterProblem.PasswordRequired => Loc.F("localSdr.spots.problem.password", host),
        DxClusterProblem.Other when spots.ProblemDetail.Length > 0 => spots.ProblemDetail,
        _ => Loc.F("localSdr.spots.problem.closed", host),
    };

    /// "JA1XYZ 14025.0 kHz · de W3LPL 12:34Z (6 min) · CW 599 · ×2".
    public static string Detail(DxSpot spot, DateTime nowUtc)
    {
        var minutes = Math.Max((int)(nowUtc - spot.ReceivedAtUtc).TotalMinutes, 0);
        var parts = new List<string>
        {
            $"{spot.DxCall} {(spot.FrequencyHz / 1000.0).ToString("F1", CultureInfo.InvariantCulture)} kHz",
            $"de {spot.Spotter} {spot.TimeUtc.ToString("HH:mm", CultureInfo.InvariantCulture)}Z ({Loc.F("localSdr.spots.age", minutes)})",
        };
        if (spot.Comment.Length > 0)
        {
            parts.Add(spot.Comment);
        }
        if (spot.Count > 1)
        {
            parts.Add($"×{spot.Count}");
        }
        return string.Join(" · ", parts);
    }

    /// Why the SDR gives a decoder nothing; null while it does.
    public static string? SourceProblem(LocalSdrAudioSource? source) => source?.Status switch
    {
        LocalSdrAudioSource.SourceStatus.Receiving => null,
        LocalSdrAudioSource.SourceStatus.Silent => Loc.S("cwWindow.myKiwiSDRSilent"),
        _ => Loc.S("cwWindow.myKiwiSDRNotConnected"),
    };
}
