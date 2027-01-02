using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The saved and the public stations of both apps' SDR windows.
public class SdrStationsTests
{
    private static KiwiSdrStation Station(string id, string name = "", string url = "", string gps = "", int users = 0, int max = 4, string bands = "0-30000000",
                                          string location = "", string antenna = "", string snr = "") =>
        KiwiSdrStation.FromEntry(System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(StandInDirectory.Entry(
            id, name.Length > 0 ? name : id, url.Length > 0 ? url : $"http://{id}.example:8073", location, gps, users, max, bands, antenna, snr))!)!;

    private sealed class Book
    {
        public List<WebSdrFavorite> Kept = [];
        public WebSdrFavorite? Picked;
        public int Changes;
        public SdrFavorites Favorites { get; }

        public Book()
        {
            Favorites = new SdrFavorites([], null, saved => Kept = saved, picked => Picked = picked);
            Favorites.Changed += () => Changes++;
        }
    }

    [Fact]
    public void TheStarSavesWhatIsKnown()
    {
        var book = new Book();
        var favorites = book.Favorites;
        // Typed, unknown: named after itself until the list has it.
        favorites.Toggle(" Typed.example:8073 ", []);
        Assert.Equal(("Typed.example:8073", "Typed.example:8073", null), (book.Kept[0].HostPort, book.Kept[0].Name, book.Kept[0].Bands));
        Assert.True(favorites.Contains("http://typed.example:8073/"));
        // Typed, and in the list; and one that was picked from it.
        var listed = Station("listed", "Listed", location: "Here");
        favorites.Toggle("listed.example:8073", [listed]);
        favorites.Picked = WebSdrFavorite.FromStation(Station("picked", "Picked", location: "There"));
        favorites.Toggle("picked.example:8073", []);
        Assert.Equal(["Typed.example:8073", "Listed", "Picked"], book.Kept.Select(f => f.Name));
        Assert.Equal(["", "Here", "There"], book.Kept.Select(f => f.Location));
        Assert.Equal("Picked", book.Picked!.Name);
        // And the same again takes it away.
        favorites.Toggle(listed);
        Assert.Equal(2, book.Kept.Count);
        favorites.Toggle("", []);
        Assert.Equal((2, 4), (book.Kept.Count, book.Changes));

        favorites.FillIn([Station("typed", "From the list", "http://typed.example:8073", location: "Now known")]);
        Assert.Equal(("From the list", "Now known", SdrPlatform.KiwiSdr), (book.Kept[0].Name, book.Kept[0].Location, book.Kept[0].Platform!.Value));
        favorites.FillIn([Station("typed", "From the list", "http://typed.example:8073", location: "Now known")]);
        Assert.Equal(5, book.Changes);
    }

    [Fact]
    public void FavoritesAreRenamedAndPutInOrder()
    {
        var book = new Book();
        var favorites = book.Favorites;
        foreach (var id in new[] { "a", "b", "c" })
        {
            favorites.Toggle(Station(id));
        }
        favorites.Move("c.example:8073", -1);
        favorites.Move("a.example:8073", -1);   // it is the first already
        favorites.Move("gone", 1);
        Assert.Equal(["a", "c", "b"], book.Kept.Select(f => f.Name));
        favorites.Move("a.example:8073", 1);
        Assert.Equal(["c", "a", "b"], favorites.Saved.Select(f => f.Name));

        favorites.Picked = favorites.Saved[0];
        favorites.Rename("c.example:8073", "  My favorite ");
        Assert.Equal(("My favorite", "My favorite"), (book.Kept[0].Name, book.Picked!.Name));
        favorites.Rename("c.example:8073", " ");
        Assert.Equal("c.example:8073", book.Kept[0].Name);
        // A name of the user's own isn't replaced by the list's.
        favorites.Rename("c.example:8073", "Mine");
        favorites.FillIn([Station("c", "Listed")]);
        Assert.Equal("Mine", book.Kept[0].Name);
        favorites.Remove("C.example:8073");
        Assert.Equal(["a", "b"], book.Kept.Select(f => f.Name));
    }

    [Fact]
    public void TheOwnReceiversComeFirst()
    {
        var book = new Book();
        var settings = new LocalSdrData();
        Assert.Empty(SdrFavorites.Own(settings));
        (settings.Host, settings.RtlHost) = ("kiwi.local:8073", "raspberrypi");
        book.Favorites.Toggle("kiwi.local", []);   // the same, at the usual port
        book.Favorites.Toggle(Station("other"));
        var menu = book.Favorites.Menu(SdrFavorites.Own(settings));
        Assert.Equal(["MyKiwiSDR", "RTL-SDR", "other"], menu.Select(f => f.Name));
        Assert.True(LocalSdrModel.IsRtlHost(menu[1].HostPort));
        settings.Enabled = false;
        Assert.Equal(["RTL-SDR", "kiwi.local", "other"], book.Favorites.Menu(SdrFavorites.Own(settings)).Select(f => f.Name));
    }

    [Fact]
    public void TheListIsFilteredAndSorted()
    {
        KiwiSdrStation[] all =
        [
            Station("far", "Far", gps: "(-33.9, 151.2)", users: 1, location: "Sydney", snr: "30,20"),
            Station("near", "Near", gps: "(41.7, -72.7)", users: 4, location: "Hartford", antenna: "Loop"),
            Station("nowhere", "nowhere", users: 2, bands: "0-15000000"),
            Station("air", "Air", gps: "(50.0, 8.0)", bands: "110000000-142000000"),
        ];
        var home = Maidenhead.Coordinates("FN31");
        string[] Names(KiwiStationFilter filter, KiwiStationColumn sort = KiwiStationColumn.Name, bool down = false) =>
            [.. KiwiStationList.Rows(all, filter, home, sort, down).Select(r => r.Station.Name)];

        Assert.Equal(["Air", "Far", "Near", "nowhere"], Names(new("")));
        Assert.Equal(["Near", "Air", "Far", "nowhere"], Names(new(""), KiwiStationColumn.Distance));
        Assert.Equal(["Near", "nowhere", "Far", "Air"], Names(new(""), KiwiStationColumn.Users, down: true));
        Assert.Equal("Far", Names(new(""), KiwiStationColumn.Snr, down: true)[0]);
        Assert.Equal(["Near"], Names(new(" LOOP ")));
        Assert.Equal(["Far"], Names(new("sydney")));
        Assert.Equal(["Far", "Near"], Names(new("", CoversHz: 28_000_000)));
        Assert.Equal(["Air", "Far", "nowhere"], Names(new("", HideFull: true)));
        Assert.Equal(["Far"], Names(new("", Favorites: s => s.Id == "far")));
        // Behind a converter: only its own page can tune it.
        Assert.Equal(["Far", "Near", "nowhere"], Names(new("", HighestHz: LocalSdrModel.FrequencyRange.Max)));
        var near = KiwiStationList.Rows(all, new("near"), home, KiwiStationColumn.Name, false)[0];
        Assert.InRange(near.DistanceKm!.Value, 1, 100);
        Assert.Equal(("4/4", "—"), (near.Users, near.Snr));
        Assert.Equal("—", KiwiStationList.Rows(all, new("near"), null, KiwiStationColumn.Name, false)[0].Distance);
    }

    [Fact]
    public async Task TheListIsFetchedOnlyWhenItIsOld()
    {
        var folder = Path.Combine(Directory.CreateTempSubdirectory("ftx1-stations").FullName, "cache");
        try
        {
            await using var server = await StandInDirectory.StartAsync(
                StandInDirectory.Entry("one", "One", "http://one.example:8073"), StandInDirectory.Entry("off", "Off", "http://off.example", offline: "yes"));
            string? etag = null;
            async Task Until(Func<bool> done)
            {
                for (var i = 0; !done(); i++)
                {
                    Assert.True(i < 500, "waited 10 s");
                    await Task.Delay(20);
                }
            }
            var first = server.Reader(folder, () => etag, e => etag = e);
            Assert.Equal(0, server.Sent);   // not by itself
            first.LoadIfNeeded();
            await Until(() => first is { Stations.Count: 1, State: KiwiSdrDirectory.LoadState.Idle });
            Assert.Equal((1, "\"one\""), (server.Sent, etag));
            Assert.StartsWith("FTX1Remote-Test/1", server.Agent);
            first.LoadIfNeeded();

            // The next run: the kept one is new enough.
            var second = server.Reader(folder, () => etag, e => etag = e);
            second.LoadIfNeeded();
            await Until(() => second.Stations.Count == 1);
            Assert.Equal((1, 0), (server.Sent, server.Unchanged));
            // Refresh asks, and it hasn't changed.
            second.Refresh();
            await Until(() => server.Unchanged == 1 && second.State == KiwiSdrDirectory.LoadState.Idle);
            Assert.Equal(1, server.Sent);

            // An hour later, with the server gone wrong: the old list and why.
            File.SetLastWriteTime(Path.Combine(folder, "kiwisdr_com.js"), DateTime.Now.AddHours(-1));
            server.Status = 503;
            var third = server.Reader(folder, () => etag, e => etag = e);
            third.LoadIfNeeded();
            await Until(() => third is { Stations.Count: 1, State: KiwiSdrDirectory.LoadState.Failed });
            Assert.Contains("503", third.FailureMessage);
            (server.Status, server.ETag) = (200, "\"two\"");
            server.Show(StandInDirectory.Entry("one", "One", "http://one.example:8073"), StandInDirectory.Entry("two", "Two", "http://two.example:8073"));
            third.Refresh();
            await Until(() => third.Stations.Count == 2);
            // What isn't a list leaves the old one.
            (server.Body, server.ETag) = ("<html>sorry</html>", "\"three\"");
            third.Refresh();
            await Until(() => third.State == KiwiSdrDirectory.LoadState.Failed);
            Assert.Equal((2, "\"two\""), (third.Stations.Count, etag));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(folder)!, recursive: true);
        }
    }
}
