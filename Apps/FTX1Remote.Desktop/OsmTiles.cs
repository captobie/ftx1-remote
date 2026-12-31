using System.Net.Http.Headers;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// Where the map gets its 256 x 256 pictures.
public interface IMapTiles : IDisposable
{
    /// The PNG, or null when there is none to be had now.
    Task<byte[]?> GetAsync(int zoom, int x, int y, CancellationToken cancellation);
}

/// OpenStreetMap's standard tiles, kept on disk. Their usage policy asks for a client that
/// says what it is, keeps what it has for at least a week, and fetches only what is looked
/// at (operations.osmfoundation.org/policies/tiles).
public sealed class OsmTiles : IMapTiles
{
    private static readonly TimeSpan Fresh = TimeSpan.FromDays(7);
    private readonly string _folder;
    private readonly long _maxBytes;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _connections = new(2);
    private int _pruned;

    /// The tests give a stand-in server.
    internal Uri Server { get; init; } = new("https://tile.openstreetmap.org/");

    public OsmTiles(string folder, long maxBytes = 100_000_000)
    {
        (_folder, _maxBytes) = (folder, maxBytes);
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FTX1Remote-Linux", typeof(OsmTiles).Assembly.GetName().Version?.ToString(3)));
    }

    public Task<byte[]?> GetAsync(int zoom, int x, int y, CancellationToken cancellation) => Task.Run(async () =>
    {
        if (Interlocked.Exchange(ref _pruned, 1) == 0)
        {
            Prune();
        }
        var path = Path.Combine(_folder, $"{zoom}", $"{x}", $"{y}.png");
        try
        {
            if (File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < Fresh)
            {
                return await File.ReadAllBytesAsync(path, cancellation);
            }
            if (await FetchAsync($"{zoom}/{x}/{y}.png", cancellation) is { } png)
            {
                Keep(path, png);
                return png;
            }
            // Without the internet an old one is better than none.
            return File.Exists(path) ? await File.ReadAllBytesAsync(path, cancellation) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write($"map: {ex.Message}");
            return null;
        }
    }, cancellation);

    private async Task<byte[]?> FetchAsync(string name, CancellationToken cancellation)
    {
        await _connections.WaitAsync(cancellation);
        try
        {
            using var answer = await _http.GetAsync(new Uri(Server, name), cancellation);
            if (!answer.IsSuccessStatusCode)
            {
                AppLog.Write($"map: tile {name}: HTTP {(int)answer.StatusCode}");
                return null;
            }
            var body = await answer.Content.ReadAsByteArrayAsync(cancellation);
            // A hotel's login page isn't a tile.
            return body.Length > 8 && body[0] == 0x89 && body.AsSpan(1, 3).SequenceEqual("PNG"u8) ? body : null;
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellation.IsCancellationRequested))
        {
            AppLog.Write($"map: tile {name}: {ex.Message}");
            return null;
        }
        finally
        {
            _connections.Release();
        }
    }

    private static void Keep(string path, byte[] png)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = $"{path}.{Guid.NewGuid():N}";
            File.WriteAllBytes(temporary, png);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write($"map: can't keep a tile: {ex.Message}");
        }
    }

    /// Once a run: the oldest go when there are too many.
    private void Prune()
    {
        try
        {
            if (!Directory.Exists(_folder))
            {
                return;
            }
            var files = new DirectoryInfo(_folder).GetFiles("*", SearchOption.AllDirectories).OrderByDescending(f => f.LastWriteTimeUtc);
            long total = 0;
            foreach (var file in files)
            {
                total += file.Length;
                if (total > _maxBytes)
                {
                    file.Delete();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write($"map: can't tidy up: {ex.Message}");
        }
    }

    public void Dispose() => _http.Dispose();
}
