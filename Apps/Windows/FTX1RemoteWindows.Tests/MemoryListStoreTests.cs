using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

public sealed class MemoryListStoreTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-memory-test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static async Task ReadAsync(MemoryListStore store, RigctldClient client)
    {
        store.Refresh(() => client);
        for (var i = 0; store.IsScanning; i++)
        {
            Assert.True(i < 1000, "waited 20 s");
            await Task.Delay(20);
        }
        Assert.Null(store.ScanError);
    }

    [Fact]
    public async Task AChannelThatIsntAnsweredKeepsItsEntry()
    {
        using var server = new FakeRigctld();
        await using var client = new RigctldClient("127.0.0.1", server.Port);
        await client.ConnectAsync();
        var file = Path.Combine(_folder, "memory-channels.json");
        var store = new MemoryListStore(file);
        await ReadAsync(store, client);
        Assert.Equal([1, 2, 4, 7, 9, 12], store.Entries.Select(e => e.Channel));

        server.SlowCommand = "W MR00004; ;";
        await ReadAsync(store, client);
        Assert.Equal([1, 2, 4, 7, 9, 12], store.Entries.Select(e => e.Channel));
        Assert.Equal("APRS", new MemoryListStore(file).Entries[2].Tag);
    }
}
