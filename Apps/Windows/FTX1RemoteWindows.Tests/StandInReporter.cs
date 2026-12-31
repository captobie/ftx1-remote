using System.Net;
using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FTX1RemoteWindows.Tests;

/// FreeDV Reporter's site for the tests, which never reach the real one.
///
/// A loopback WebSocket server speaking just enough of the protocol,
/// recording what the client sends.
internal sealed class StandInReporter : IAsyncDisposable
{
    private readonly WebApplication _app;
    public List<string> Received { get; } = [];
    public int Connections;
    public bool Closed;
    public Uri Url { get; private set; } = null!;
    private WebSocket? _socket;

    private StandInReporter(WebApplication app) => _app = app;

    public static async Task<StandInReporter> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        var server = new StandInReporter(app);
        app.UseWebSockets();
        app.Run(async context =>
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            server._socket = socket;
            Interlocked.Increment(ref server.Connections);
            await server.SendAsync("""0{"sid":"x","pingInterval":25000,"pingTimeout":20000}""");
            var buffer = new byte[8192];
            try
            {
                while (true)
                {
                    var result = await socket.ReceiveAsync(buffer, context.RequestAborted);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }
                    var frame = Encoding.UTF8.GetString(buffer, 0, result.Count);
                    lock (server.Received)
                    {
                        server.Received.Add(frame);
                    }
                    if (frame.StartsWith("40", StringComparison.Ordinal))
                    {
                        await server.SendAsync("""40{"sid":"y"}""");
                        await server.SendAsync("""42["connection_successful",{}]""");
                        await server.SendAsync("""42["bulk_update",[["new_connection",{"sid":"a","callsign":"W1AW","grid_square":"FN31"}]]]""");
                        await server.SendAsync("2");
                    }
                }
            }
            catch (Exception)
            {
                // The client went away.
            }
            server.Closed = true;
        });
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        server.Url = new Uri(address.Replace("http://", "ws://") + "/socket.io/?EIO=4&transport=websocket");
        return server;
    }

    public Task SendAsync(string frame) =>
        _socket!.SendAsync(Encoding.UTF8.GetBytes(frame), WebSocketMessageType.Text, true, CancellationToken.None);

    public async Task DropAsync() =>
        await _socket!.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);

    public List<string> Frames()
    {
        lock (Received)
        {
            return [.. Received];
        }
    }

    public async ValueTask DisposeAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await _app.StopAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
        }
        await _app.DisposeAsync();
    }
}
