using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services;

public enum KiwiStationColumn { Star, Name, Location, Distance, Users, Snr, Range, Antenna }

/// One row of the Stations window: the station and how far it is from the
/// operator's grid square, when both are known.
public sealed record KiwiStationRow(KiwiSdrStation Station, double? DistanceKm)
{
    public string Distance => DistanceKm is { } km ? $"{Math.Round(km):0} km" : "—";
    public string Users => $"{Station.Users}/{Station.UsersMax}";
    public string Snr => Station.Snr is { } snr ? $"{snr} dB" : "—";
}

/// Which stations are shown. CoversHz: only those that receive it.
/// HighestHz: only those that receive nothing above it — a Kiwi behind a
/// converter can be tuned on its own page only.
public readonly record struct KiwiStationFilter(string Query, long? CoversHz = null, bool HideFull = false,
                                                Func<KiwiSdrStation, bool>? Favorites = null, long? HighestHz = null)
{
    public bool Shows(KiwiSdrStation station)
    {
        var query = Query.Trim();
        return (Favorites is null || Favorites(station))
            && !(HideFull && station.IsFull)
            && (CoversHz is not { } hz || station.Covers(hz))
            && (HighestHz is not { } highest || station.Bands.All(b => b.High <= highest))
            && (query.Length == 0
                || new[] { station.Name, station.Location, station.Grid, station.Antenna, station.HostPort }
                    .Any(s => s.Contains(query, StringComparison.OrdinalIgnoreCase)));
    }
}

/// The Stations window's rows and the words around them, for each app's
/// window.
public static class KiwiStationList
{
    public static List<KiwiStationRow> Rows(IEnumerable<KiwiSdrStation> stations, KiwiStationFilter filter,
                                            (double Latitude, double Longitude)? home, KiwiStationColumn sort, bool descending)
    {
        var rows = stations.Where(filter.Shows)
            .Select(station => new KiwiStationRow(station,
                home is { } from && station.Latitude is { } lat && station.Longitude is { } lon
                    ? Maidenhead.DistanceKm(from, (lat, lon))
                    : null))
            .ToList();
        rows.Sort((a, b) => Compare(a, b, sort));
        if (descending)
        {
            rows.Reverse();
        }
        return rows;
    }

    private static int Compare(KiwiStationRow a, KiwiStationRow b, KiwiStationColumn sort) => sort switch
    {
        KiwiStationColumn.Location => string.Compare(a.Station.Location, b.Station.Location, StringComparison.CurrentCultureIgnoreCase),
        KiwiStationColumn.Distance => (a.DistanceKm ?? double.PositiveInfinity).CompareTo(b.DistanceKm ?? double.PositiveInfinity),
        KiwiStationColumn.Users => a.Station.Users.CompareTo(b.Station.Users),
        KiwiStationColumn.Snr => (a.Station.Snr ?? -1).CompareTo(b.Station.Snr ?? -1),
        KiwiStationColumn.Range => a.Station.Bands.Max(r => r.High).CompareTo(b.Station.Bands.Max(r => r.High)),
        KiwiStationColumn.Antenna => string.Compare(a.Station.Antenna, b.Station.Antenna, StringComparison.CurrentCultureIgnoreCase),
        _ => string.Compare(a.Station.Name, b.Station.Name, StringComparison.CurrentCultureIgnoreCase),
    };

    /// "12 of 900 stations · updated 5 min ago · list from …"
    public static string Summary(int shown, int all, DateTime? fetchedAt, bool map)
    {
        var parts = new List<string> { Loc.P("webSdrStationsWindow.stationsShown", all, shown) };
        if (fetchedAt is { } at)
        {
            parts.Add(Loc.F("webSdrStationsWindow.updatedX", Relative(DateTime.Now - at)));
        }
        parts.Add(Loc.S("webSdrStationsWindow.listFromLinkfanel"));
        if (map)
        {
            parts.Add(Loc.S("webSdrStationsWindow.mapNoPositionNote"));
        }
        return string.Join(" · ", parts);
    }

    private static string Relative(TimeSpan elapsed) => elapsed.TotalSeconds switch
    {
        < 60 => Loc.S("common.justNow"),
        < 3600 => Loc.F("common.xMinAgo", (int)elapsed.TotalMinutes),
        < 86400 => Loc.F("common.xHAgo", (int)elapsed.TotalHours),
        _ => Loc.F("common.xDAgo", (int)elapsed.TotalDays),
    };
}
