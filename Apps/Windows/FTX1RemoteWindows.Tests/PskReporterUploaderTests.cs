using System.Net;
using System.Net.Sockets;
using System.Text;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Ft8;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// What is reported, and when, to a receiver of the test's own: nothing goes to the real site.
public sealed class PskReporterUploaderTests : IDisposable
{
    private readonly SingleThreadContext _context = new("psk test");
    private readonly UdpClient _server = new(new IPEndPoint(IPAddress.Loopback, 0));
    private readonly Ft8Settings _settings = new() { PskReporterEnabled = true };
    private (string, string) _station = ("te5t", "FN31");
    private int _saves;
    private PskReporterUploader _uploader = null!;
    private static readonly DateTimeOffset Slot = DateTimeOffset.UtcNow.AddSeconds(-1);

    public PskReporterUploaderTests() => Do(() => _uploader = new PskReporterUploader(new PskReporterOptions
    {
        Settings = _settings,
        SaveSettings = () => _saves++,
        Station = () => _station,
        Software = "Test 1.0",
        Host = "127.0.0.1",
        Port = ((IPEndPoint)_server.Client.LocalEndPoint!).Port,
    }));

    public void Dispose()
    {
        Do(_uploader.Dispose);
        _context.Dispose();
        _server.Dispose();
    }

    private void Do(Action action) => _context.InvokeAsync(() =>
    {
        action();
        return Task.CompletedTask;
    }).WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();

    private static Ft8Spot Spot(string call, string? grid = null, long dial = 14_074_000, string mode = "FT8")
    {
        var fields = new List<Ft8MessageField> { new(Ft8FieldKind.Token, "CQ"), new(Ft8FieldKind.Call, call) };
        if (grid is not null)
        {
            fields.Add(new(Ft8FieldKind.Grid, grid));
        }
        var message = new Ft8RawMessage(string.Join(' ', fields.Select(f => f.Text)), fields, 1000, 0.1, 20, 0);
        return new Ft8Spot(new Ft8CoordinatorSpot(Slot, dial, CwAudioChannel.Main, message), mode);
    }

    private string Received()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        return Encoding.Latin1.GetString(_server.ReceiveAsync(limit.Token).AsTask().GetAwaiter().GetResult().Buffer);
    }

    [Fact]
    public void SendsWhatWasHeardWhenTheLastWindowCloses()
    {
        Do(() =>
        {
            _uploader.Start(Ft8Mode.Ft8);
            _uploader.Start(Ft8Mode.Ft4);
            Assert.NotNull(_uploader.NextUploadAt);
            _uploader.Enqueue([Spot("K1ABC", "FN42"), Spot("TE5T", "FN31"), Spot("<...>"), Spot("W9XYZ"), Spot("K2AAA", dial: 0)]);
            Assert.Equal(2, _uploader.PendingCount);
            // Again within the hour: only if it has a grid now, or on another band or mode.
            _uploader.Enqueue([Spot("K1ABC", "FN42"), Spot("W9XYZ")]);
            Assert.Equal(2, _uploader.PendingCount);
            _uploader.Enqueue([Spot("W9XYZ", "EN37"), Spot("K1ABC", "FN42", dial: 7_074_000), Spot("K1ABC", "FN42", mode: "FT4")]);
            Assert.Equal(5, _uploader.PendingCount);
            _uploader.Stop(Ft8Mode.Ft8);
            Assert.Equal(5, _uploader.PendingCount);
            _uploader.Stop(Ft8Mode.Ft4);
        });
        var data = Received();
        foreach (var part in new[] { "TE5T", "FN31", "Test 1.0", "K1ABC", "FN42", "W9XYZ", "EN37", "FT8", "FT4" })
        {
            Assert.Contains(part, data);
        }
        Do(() => Assert.Equal((0, 5, null), (_uploader.PendingCount, _uploader.SentThisSession, _uploader.LastError)));
    }

    [Fact]
    public void NothingWithoutAStationOrWhileOffOrFromASlotTransmittedIn()
    {
        Do(() =>
        {
            _uploader.Enqueue([Spot("K1ABC")]);   // no window open
            _uploader.Start(Ft8Mode.Ft8);
            _station = ("TE5T", " ");
            _uploader.Enqueue([Spot("K1ABC")]);
            Assert.False(_uploader.StationIsSet);
            _station = ("TE5T", "FN31");
            _uploader.IsEnabled = false;
            Assert.Equal((1, false, null), (_saves, _settings.PskReporterEnabled, _uploader.NextUploadAt));
            _uploader.Enqueue([Spot("K1ABC")]);
            _uploader.IsEnabled = true;
            _uploader.NotePtt(true);
            _uploader.Enqueue([Spot("K1ABC")]);
            _uploader.NotePtt(false);
            _uploader.Enqueue([Spot("K1ABC")]);
            Assert.Equal(0, _uploader.PendingCount);
            _uploader.Stop(Ft8Mode.Ft8);
        });
        Assert.Equal(0, _server.Available);
    }

    /// The first datagram looks for the server; closing the app doesn't lose what waits.
    [Fact]
    public void SendsTheRestOnQuitting()
    {
        Do(() =>
        {
            _uploader.Start(Ft8Mode.Ft8);
            _uploader.Enqueue([Spot("K1ABC", "FN42")]);
            _uploader.Dispose();
        });
        Assert.Contains("K1ABC", Received());
    }
}
