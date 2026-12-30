using System.Net;
using System.Net.Sockets;
using System.Text;
using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// A dropped rigctld link (the Pi's service restarted) is opened again by
/// the next command; a Disconnect stays disconnected.
public class RigctldReconnectTests
{
    /// Answers every line with a frequency; Restart drops its clients.
    private sealed class FakeRigctld : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _clients = [];
        public int Port { get; }
        public int Connections { get { lock (_clients) return _clients.Count; } }

        public FakeRigctld()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = AcceptAsync();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    var client = await _listener.AcceptTcpClientAsync();
                    lock (_clients) _clients.Add(client);
                    _ = ServeAsync(client);
                }
            }
            catch (Exception)
            {
            }
        }

        private static async Task ServeAsync(TcpClient client)
        {
            try
            {
                using var reader = new StreamReader(client.GetStream());
                while (await reader.ReadLineAsync() is not null)
                {
                    await client.GetStream().WriteAsync("14074000\n"u8.ToArray());
                }
            }
            catch (Exception)
            {
            }
        }

        public void DropClients()
        {
            lock (_clients)
            {
                foreach (var client in _clients) client.Dispose();
            }
        }

        public void Dispose()
        {
            _listener.Stop();
            DropClients();
        }
    }

    [Fact]
    public async Task ReconnectsAfterTheServerDropsTheLink()
    {
        using var server = new FakeRigctld();
        await using var client = new RigctldClient("127.0.0.1", server.Port);
        await client.ConnectAsync();
        Assert.Equal(14_074_000, await client.GetFrequencyAsync());

        server.DropClients();
        await Assert.ThrowsAsync<RigctldError>(() => client.GetFrequencyAsync());
        Assert.False(client.HasLink);
        Assert.True(await client.EnsureLinkAsync());
        Assert.Equal(14_074_000, await client.GetFrequencyAsync());
        Assert.Equal(2, server.Connections);
    }

    [Fact]
    public async Task DisconnectStaysDisconnected()
    {
        using var server = new FakeRigctld();
        await using var client = new RigctldClient("127.0.0.1", server.Port);
        await client.ConnectAsync();
        // An answer means the server has counted this connection.
        _ = await client.GetFrequencyAsync();
        client.Disconnect();
        Assert.False(await client.EnsureLinkAsync());
        await Assert.ThrowsAsync<RigctldError>(() => client.GetFrequencyAsync());
        Assert.Equal(1, server.Connections);
    }
}
