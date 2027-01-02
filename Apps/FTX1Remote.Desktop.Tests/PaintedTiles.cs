namespace FTX1Remote.Desktop.Tests;

/// A gray tile with an edge.
internal sealed class PaintedTiles : IMapTiles
{
    public bool Gone;
    public readonly HashSet<(int, int, int)> Asked = [];
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAQAAAAEACAAAAAB5Gfe6AAABPElEQVR42u3QAQ0AAAgDoPdPYyxjuFnjEIHMdosAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECPiAcgfCYp3Ces/mTAAAAABJRU5ErkJggg==");

    public Task<byte[]?> GetAsync(int zoom, int x, int y, CancellationToken cancellation)
    {
        Asked.Add((zoom, x, y));
        return Task.FromResult(Gone ? null : Png);
    }

    public void Dispose() { }
}
