using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FTX1Remote.Desktop.Tests;

/// The pages of a WPSD dashboard the app uses, behind its login where WPSD's are.
internal sealed class FakeHotspot : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly List<string> _requests = [];
    public string Host { get; }
    public string Password { get; init; } = "secret";
    public volatile string Linked = "YSF00001";
    /// The live caller; null while nobody transmits.
    public volatile string? Caller = "DO2EN";
    /// The next system action's connection is dropped, as by a reboot.
    public volatile bool Drops;

    public FakeHotspot()
    {
        using (var free = new TcpListener(IPAddress.Loopback, 0))
        {
            free.Start();
            Host = $"127.0.0.1:{((IPEndPoint)free.LocalEndpoint).Port}";
        }
        _listener.Prefixes.Add($"http://{Host}/");
        _listener.Start();
        _ = ServeAsync();
    }

    /// The commands: links and system actions, not the reading.
    public List<string> Commands { get { lock (_requests) { return _requests.Where(r => r.StartsWith("POST") || r.Contains("system_api")).ToList(); } } }
    public int Count(string part) { lock (_requests) { return _requests.Count(r => r.Contains(part)); } }

    private async Task ServeAsync()
    {
        try
        {
            while (true)
            {
                var context = await _listener.GetContextAsync();
                var request = context.Request;
                var body = await new StreamReader(request.InputStream).ReadToEndAsync();
                lock (_requests)
                {
                    _requests.Add($"{request.HttpMethod} {request.RawUrl} {body}".Trim());
                }
                var path = request.Url!.AbsolutePath;
                if (request.HttpMethod == "POST")
                {
                    await Task.Delay(300);   // a real one takes longer
                }
                var login = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("pi-star:" + Password));
                if (path.StartsWith("/admin/") && request.Headers["Authorization"] != login)
                {
                    context.Response.StatusCode = 401;
                    context.Response.Close();
                    continue;
                }
                if (path == "/admin/system_api.php" && Drops)
                {
                    context.Response.Abort();
                    continue;
                }
                var reply = path switch
                {
                    "/api/" => Heard(),
                    "/mmdvmhost/repeaterinfo.php" => Repeater(),
                    "/admin/system_api.php" => """{"output":["done"],"exit_status":0}""",
                    "/admin/" when request.HttpMethod == "POST" => Link(body),
                    "/admin/" => Manager(),
                    _ => null,
                };
                context.Response.StatusCode = reply is null ? 404 : 200;
                await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(reply ?? ""));
                context.Response.Close();
            }
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private string Heard() => "[" + string.Join(",", new[]
    {
        Caller is { } caller ? $$"""{"time_utc":"2026-12-30 19:36:02","mode":"YSF","callsign":"{{caller}}","callsign_suffix":"","target":"DG-ID 0 at {{caller}}","src":"Net","duration":"","loss":""}""" : null,
        """{"time_utc":"2026-12-30 19:35:27","mode":"YSF","callsign":"AI5Q","callsign_suffix":"ROB","target":"DG-ID 0","src":"RF","duration":"41.6","loss":"0%"}""",
    }.OfType<string>()) + "]";

    private string Link(string form)
    {
        var fields = form.Split('&').Select(f => f.Split('=')).ToDictionary(f => f[0], f => f[1]);
        Linked = fields["ysfLinkHost"];
        return """<div class="ysf-alert ysf-alert-success"><strong>Command Sent</strong><br>OK<br><br>Page reloading...</div>""";
    }

    private string Manager() => $"""
        <select name="ysfLinkHost"><option value="none">None</option><option value="YSF00001">YSF00001 - Parrot</option>
        <option value="YSF12345">YSF12345 - America-Link - USA &amp; Canada, the one with a long name</option><option value="FCS00290">FCS00290 - Deutschland</option>
        {string.Concat(Enumerable.Range(20000, 1500).Select(i => $"<option value=\"YSF{i}\">YSF{i} - Room {i}</option>"))}</select>
        <span class="CheckLink">{(Linked == "none" ? "Not Linked" : $"[In Room] Some Room ({Linked})")}</span>
        """;

    public volatile string Reflector = "US-KCWide";
    private string Repeater() => $"<div class='sidebar-section-title'>YSF Status</div><span class='pill-value'>{Reflector}</span>";

    public void Dispose() => _listener.Close();
}
