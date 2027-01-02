using System.Net;
using System.Net.Http.Headers;
using FTX1RemoteWindows.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FTX1RemoteWindows.Tests;

/// The public station list for the tests, which never fetch the real one.
internal sealed class StandInDirectory : IAsyncDisposable
{
    private readonly WebApplication _app;
    public volatile string Body = "";
    public volatile int Status = 200;
    public volatile string ETag = "\"one\"";
    /// Whole lists sent, and "not modified".
    public int Sent, Unchanged;
    public volatile string Agent = "";
    public Uri Address { get; private set; } = null!;

    private StandInDirectory(WebApplication app) => _app = app;

    public static async Task<StandInDirectory> StartAsync(params string[] entries)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        var list = new StandInDirectory(app);
        list.Show(entries);
        app.Run(async context =>
        {
            list.Agent = context.Request.Headers.UserAgent.ToString();
            if (list.Status != 200)
            {
                context.Response.StatusCode = list.Status;
                return;
            }
            context.Response.Headers.ETag = list.ETag;
            if (context.Request.Headers.IfNoneMatch == list.ETag)
            {
                Interlocked.Increment(ref list.Unchanged);
                context.Response.StatusCode = 304;
                return;
            }
            Interlocked.Increment(ref list.Sent);
            await context.Response.WriteAsync(list.Body);
        });
        await app.StartAsync();
        list.Address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First() + "/kiwisdr_com.js");
        return list;
    }

    /// As the mirror writes it, trailing comma and all.
    public void Show(params string[] entries) => Body = "// KiwiSDR.com receiver list\nvar kiwisdr_com =\n[\n" + string.Concat(entries.Select(e => e + ",\n")) + "]\n;\n";

    public static string Entry(string id, string name, string url, string location = "", string gps = "", int users = 0, int max = 4,
                               string bands = "0-30000000", string antenna = "", string snr = "", string offline = "no") =>
        System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["id"] = id, ["name"] = name, ["url"] = url, ["loc"] = location, ["gps"] = gps, ["users"] = $"{users}", ["users_max"] = $"{max}",
            ["bands"] = bands, ["antenna"] = antenna, ["snr"] = snr, ["offline"] = offline, ["grid"] = "",
        });

    /// A directory that reads this one.
    public KiwiSdrDirectory Reader(string folder, Func<string?>? etag = null, Action<string?>? save = null) =>
        new(folder, new ProductInfoHeaderValue("FTX1Remote-Test", "1"), etag ?? (() => null), save ?? (_ => { }), Address);

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync(new CancellationTokenSource(500).Token);
        await _app.DisposeAsync();
    }
}
