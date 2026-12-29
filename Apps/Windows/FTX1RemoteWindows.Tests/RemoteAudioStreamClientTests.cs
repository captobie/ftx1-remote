using System.Net;
using System.Net.Sockets;
using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

public class RemoteAudioStreamClientTests
{
    /// The stream has no framing, so a TCP piece can end inside a 4-byte
    /// stereo frame: MAIN and SUB must not trade places after it.
    [Fact]
    public async Task KeepsTheChannelsApartWhereverThePiecesEnd()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var got = new TaskCompletionSource<(float[] Main, float[] Sub)>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var client = new RemoteAudioStreamClient("127.0.0.1", (main, sub) => got.TrySetResult((main, sub)),
            ((IPEndPoint)listener.LocalEndpoint).Port, samplesPerChunk: 8);
        client.Start();
        using var served = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10));
        served.NoDelay = true;
        var bytes = new byte[8 * 4];
        for (var i = 0; i < 8; i++)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 4), (short)(i * 1000));
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 4 + 2), (short)(-i * 1000));
        }
        foreach (var piece in bytes.Chunk(5))
        {
            await served.GetStream().WriteAsync(piece);
            await Task.Delay(5);
        }
        var (left, right) = await got.Task.WaitAsync(TimeSpan.FromSeconds(10));
        for (var i = 0; i < 8; i++)
        {
            Assert.Equal(i * 1000 / 32768f, left[i], 5);
            Assert.Equal(-i * 1000 / 32768f, right[i], 5);
        }
        Assert.Equal(AudioLinkPhase.Streaming, client.GetStatus().Phase);
    }
}
