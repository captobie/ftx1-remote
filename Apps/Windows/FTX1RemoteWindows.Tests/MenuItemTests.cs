using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

public sealed class MenuItemTests
{
    [Theory]
    [InlineData("ABC", "W EX070404ABC; 0", "ABC")]
    [InlineData("QRV on 2 m", "w EX070404QRV on 2 m;", "QRV on 2 m")]
    [InlineData("", "w EX070404 ;", " ")]   // with nothing it would be a read
    public async Task ATextArrivesWhole(string text, string line, string stored)
    {
        using var server = new FakeRigctld();
        await using var client = new RigctldClient("127.0.0.1", server.Port);
        await client.ConnectAsync();
        await client.SetMenuItemAsync(7, 4, 4, text);
        Assert.Equal(stored, await client.GetMenuItemAsync(7, 4, 4));
        Assert.Contains(line, server.Since(0));
    }

    [Theory]
    [InlineData("A;TX1"), InlineData("A\nT 1")]
    public async Task ATextCantCarryAnotherCommand(string text)
    {
        using var server = new FakeRigctld();
        await using var client = new RigctldClient("127.0.0.1", server.Port);
        await client.ConnectAsync();
        await Assert.ThrowsAsync<RigctldError>(() => client.SetMenuItemAsync(7, 4, 4, text));
        Assert.DoesNotContain(server.Since(0), l => l.Contains("TX1") || l.Contains("T 1"));
    }
}
