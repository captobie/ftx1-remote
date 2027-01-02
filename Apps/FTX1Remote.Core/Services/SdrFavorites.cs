using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services;

/// The SDR window's saved stations and the one last picked, for each app's
/// window: the Favorites menu, the star, Manage Favorites and what is known
/// about a host. Where they are kept is the app's.
public sealed class SdrFavorites
{
    /// Product names, the same in every language.
    public const string OwnKiwiName = "MyKiwiSDR";
    public const string OwnRtlName = "RTL-SDR";

    private readonly Action<List<WebSdrFavorite>> _save;
    private readonly Action<WebSdrFavorite?> _savePicked;
    private List<WebSdrFavorite> _saved;
    private WebSdrFavorite? _picked;

    public SdrFavorites(IEnumerable<WebSdrFavorite> saved, WebSdrFavorite? picked,
                        Action<List<WebSdrFavorite>> save, Action<WebSdrFavorite?> savePicked)
    {
        (_saved, _picked, _save, _savePicked) = ([.. saved], picked, save, savePicked);
    }

    /// The saved ones changed.
    public event Action? Changed;

    /// In the user's order.
    public IReadOnlyList<WebSdrFavorite> Saved => _saved;

    /// The station last picked from the directory or Favorites. Its name,
    /// location and ranges are what a star press saves for that host.
    public WebSdrFavorite? Picked
    {
        get => _picked;
        set
        {
            _picked = value;
            _savePicked(value);
        }
    }

    private void Save(List<WebSdrFavorite> favorites)
    {
        _saved = favorites;
        _save([.. favorites]);
        Changed?.Invoke();
    }

    // The operator's own

    /// The operator's own Kiwi, then their RTL-SDR, as favorites. Not
    /// stored, so they can't be removed or renamed.
    public static IReadOnlyList<WebSdrFavorite> Own(LocalSdrData settings) =>
        [.. new[] { OwnKiwi(settings), OwnRtl(settings) }.OfType<WebSdrFavorite>()];

    public static WebSdrFavorite? OwnKiwi(LocalSdrData settings) =>
        settings.HasOwnKiwi ? WebSdrFavorite.Create(settings.SavedHostPort, OwnKiwiName, platform: SdrPlatform.KiwiSdr) : null;

    public static WebSdrFavorite? OwnRtl(LocalSdrData settings) =>
        settings.HasOwnRtl ? WebSdrFavorite.Create(settings.SavedRtlHostPort, OwnRtlName) : null;

    /// The Favorites menu: the own ones first, then the saved ones (a saved
    /// copy of an own one's address left out).
    public IReadOnlyList<WebSdrFavorite> Menu(IReadOnlyList<WebSdrFavorite> own) =>
        own.Count == 0 ? _saved : [.. own, .. _saved.Where(f => !own.Any(p => LocalSdrModel.IsSameHost(f.HostPort, p.HostPort)))];

    // What is known about a host

    /// The pick, while it is this host.
    public WebSdrFavorite? PickedFor(string hostPort) =>
        _picked is { } picked && picked.Id == WebSdrFavorite.Key(hostPort) ? picked : null;

    /// The pick, else a favorite.
    public WebSdrFavorite? Known(string hostPort) => PickedFor(hostPort) ?? Find(hostPort);

    private WebSdrFavorite? Find(string hostPort)
    {
        var key = WebSdrFavorite.Key(hostPort);
        return _saved.FirstOrDefault(f => f.Id == key);
    }

    public bool Contains(string hostPort) => Find(hostPort) is not null;

    /// Changes what is saved about a host, on the pick and on a matching
    /// favorite.
    public void Learn(string hostPort, Func<WebSdrFavorite, WebSdrFavorite> learned)
    {
        var updated = learned(PickedFor(hostPort) ?? WebSdrFavorite.Create(hostPort, hostPort));
        if (updated != _picked)
        {
            Picked = updated;
        }
        var index = _saved.FindIndex(f => f.Id == updated.Id);
        if (index >= 0 && learned(_saved[index]) is var favorite && favorite != _saved[index])
        {
            Save(new List<WebSdrFavorite>(_saved) { [index] = favorite });
        }
    }

    // The star

    /// The star next to the host field: saves the host — with the picked
    /// station's name/location/ranges if that's where it came from, else the
    /// directory's entry for a typed host that happens to be listed (the
    /// directory is empty until the Stations window has loaded once; FillIn
    /// catches up then) — or removes it if it's already a favorite.
    public void Toggle(string hostPort, IReadOnlyList<KiwiSdrStation> directory)
    {
        var host = hostPort.Trim();
        if (host.Length == 0)
        {
            return;
        }
        if (Contains(host))
        {
            Remove(host);
            return;
        }
        var key = WebSdrFavorite.Key(host);
        var listed = directory.FirstOrDefault(s => WebSdrFavorite.Key(s.HostPort) == key);
        Save([.. _saved, listed is not null ? WebSdrFavorite.FromStation(listed) : PickedFor(host) ?? WebSdrFavorite.Create(host, host)]);
    }

    /// The Stations window's star column.
    public void Toggle(KiwiSdrStation station)
    {
        if (Contains(station.HostPort))
        {
            Remove(station.HostPort);
        }
        else
        {
            Save([.. _saved, WebSdrFavorite.FromStation(station)]);
        }
    }

    /// Gives favorites saved from a typed host (named after the host, no
    /// location/ranges) the directory's details once it's loaded. A name the
    /// user has changed is kept.
    public void FillIn(IReadOnlyList<KiwiSdrStation> stations)
    {
        var byKey = new Dictionary<string, KiwiSdrStation>();
        foreach (var station in stations)
        {
            byKey.TryAdd(WebSdrFavorite.Key(station.HostPort), station);
        }
        var defaultBands = FrequencyRange.Encode(KiwiSdrUrlBuilder.DefaultBands);
        var updated = _saved.Select(f =>
        {
            if (!byKey.TryGetValue(f.Id, out var station))
            {
                return f;
            }
            return f with
            {
                Name = f.Name == f.HostPort ? station.Name : f.Name,
                Location = f.Location.Length == 0 ? station.Location : f.Location,
                Bands = f.Bands is null || f.Bands == defaultBands ? FrequencyRange.Encode(station.Bands) : f.Bands,
                Platform = f.Platform ?? SdrPlatform.KiwiSdr,
            };
        }).ToList();
        if (!updated.SequenceEqual(_saved))
        {
            Save(updated);
        }
    }

    // Manage Favorites

    public void Remove(string hostPort)
    {
        var key = WebSdrFavorite.Key(hostPort);
        Save(_saved.Where(f => f.Id != key).ToList());
    }

    /// One place up (−1) or down (1).
    public void Move(string id, int by)
    {
        var from = _saved.FindIndex(f => f.Id == id);
        var to = from + by;
        if (from >= 0 && to >= 0 && to < _saved.Count)
        {
            var moved = new List<WebSdrFavorite>(_saved);
            moved.RemoveAt(from);
            moved.Insert(to, _saved[from]);
            Save(moved);
        }
    }

    /// Blank names fall back to the host rather than leaving an empty menu item.
    public void Rename(string id, string name)
    {
        var index = _saved.FindIndex(f => f.Id == id);
        if (index < 0)
        {
            return;
        }
        var trimmed = name.Trim();
        var renamed = _saved[index] with { Name = trimmed.Length == 0 ? _saved[index].HostPort : trimmed };
        if (renamed == _saved[index])
        {
            return;
        }
        if (_picked?.Id == id)
        {
            Picked = _picked with { Name = renamed.Name };
        }
        Save(new List<WebSdrFavorite>(_saved) { [index] = renamed });
    }

    /// Under a favorite's name, for telling similar ones apart.
    public static string Details(WebSdrFavorite favorite) => string.Join(" · ", new[]
    {
        favorite.Platform?.DisplayName(),
        favorite.HostPort,
        favorite.Location,
        favorite.BandRanges is { } bands ? FrequencyRange.Describe(bands)
            : favorite.Platform is SdrPlatform.WebSdr or SdrPlatform.OpenWebRx ? Loc.S("webSdrFavoritesDialog.rangeReadOnNext")
            : Loc.S("webSdrFavoritesDialog.030MHzRange"),
    }.Where(part => !string.IsNullOrEmpty(part)));
}
