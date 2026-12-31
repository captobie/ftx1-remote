using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FTX1Remote.Desktop.Tests;

/// The three parts of Wavelog's API v2 the app uses.
internal sealed class FakeWavelog : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly List<string> _requests = [];
    public string Url { get; }
    public volatile string Token = "wl2_right";
    public volatile bool Fails;

    public FakeWavelog()
    {
        Url = $"http://127.0.0.1:{FreePort()}/log";
        _listener.Prefixes.Add(Url + "/");
        _listener.Start();
        _ = ServeAsync();
    }

    public static int FreePort()
    {
        using var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        return ((IPEndPoint)free.LocalEndpoint).Port;
    }

    /// "qso {…}", "station", "radio {…}".
    public List<string> Requests(string of) { lock (_requests) { return _requests.Where(r => r.StartsWith(of)).ToList(); } }

    private async Task ServeAsync()
    {
        try
        {
            while (true)
            {
                var context = await _listener.GetContextAsync();
                var what = context.Request.Url!.AbsolutePath.Split('/')[^1];
                var body = await new StreamReader(context.Request.InputStream).ReadToEndAsync();
                lock (_requests)
                {
                    _requests.Add($"{what} {body}".Trim());
                }
                var (status, reply) = context.Request.Headers["Authorization"] != "Bearer " + Token
                    ? (401, """{"error":{"code":"unauthorized","message":"Bad token"}}""")
                    : Fails ? (500, """{"error":{"code":"server","message":"Out of order"}}""")
                    : what switch
                    {
                        "station" => (200, """{"data":[{"id":"1","name":"Home","callsign":"TE5T","gridsquare":"FN31","active":false},{"id":"2","name":"Cabin","callsign":"TE5T/P","gridsquare":"FN32","active":true}]}"""),
                        "qso" => (201, """{"data":{"parsed":1,"imported":1,"skipped":0,"messages":[]}}"""),
                        _ => (200, """{"data":{"id":1}}"""),
                    };
                context.Response.StatusCode = status;
                await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(reply));
                context.Response.Close();
            }
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    public void Dispose() => _listener.Close();
}
