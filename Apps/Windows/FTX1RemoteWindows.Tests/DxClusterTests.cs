using System.Net;
using System.Net.Sockets;
using System.Text;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.DxCluster;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The Mac's DXClusterTests (Tests/FTX1CoreTests/DXClusterTests.swift), case
/// for case where the code is the same.
public class DxClusterTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 40, 0, DateTimeKind.Utc);

    [Fact]
    public void ParsesDxSpiderLine()
    {
        var spot = DxSpot.Parse("DX de W3LPL:     14025.0  JA1XYZ       CW 599 TNX                     1234Z", Now)!;
        Assert.Equal("W3LPL", spot.Spotter);
        Assert.Equal("JA1XYZ", spot.DxCall);
        Assert.Equal(14_025_000, spot.FrequencyHz);
        Assert.Equal("CW 599 TNX", spot.Comment);
        Assert.Equal(new DateTime(2026, 11, 29, 12, 34, 0, DateTimeKind.Utc), spot.TimeUtc);
        Assert.Null(spot.SpotterLocator);
    }

    [Fact]
    public void ParsesRbnLineWithLocatorAndNoSpace()
    {
        var spot = DxSpot.Parse("DX de K1TTT-#:7025.1  VK2ABC  CW    23 dB  25 WPM  CQ      1201Z FN32", Now)!;
        Assert.Equal("K1TTT-#", spot.Spotter);
        Assert.Equal(7_025_100, spot.FrequencyHz);
        Assert.Equal("FN32", spot.SpotterLocator);
        Assert.Equal(KiwiSdrMode.Cw, spot.KiwiMode);
    }

    [Fact]
    public void ParsesLowercaseAndEmptyComment()
    {
        var spot = DxSpot.Parse("dx de ea4xx:  3790.0  ok1abc   0002Z", Now)!;
        Assert.Equal("OK1ABC", spot.DxCall);
        Assert.Equal("", spot.Comment);
    }

    [Fact]
    public void TimeAheadBecomesYesterday()
    {
        var spot = DxSpot.Parse("DX de N0XX: 14200.0 W1AW SSB 2350Z", Now)!;
        Assert.Equal(new DateTime(2026, 11, 28, 23, 50, 0, DateTimeKind.Utc), spot.TimeUtc);
    }

    [Theory]
    [InlineData("Hello W1AW, this is VE7CC-1")]
    [InlineData("WWV de W0MU <18>:   SFI=140, A=5, K=1")]
    [InlineData("DX de W3LPL: 14025.0 14026 CW 1234Z")]
    [InlineData("DX de W3LPL: 14025.0 JA1XYZ CW 2534Z")]
    public void RejectsNonSpots(string line) => Assert.Null(DxSpot.Parse(line, Now));

    private static DxSpot Spot(double kHz, string comment) =>
        new("X1X", "Y1Y", (long)Math.Round(kHz * 1000), comment, Now, null, Now);

    [Theory]
    [InlineData(14_200, "CW", KiwiSdrMode.Cw)]
    [InlineData(14_075, "FT8 -12 dB", KiwiSdrMode.Usb)]
    [InlineData(7_190, "SSB 59", KiwiSdrMode.Lsb)]
    [InlineData(21_300, "ssb", KiwiSdrMode.Usb)]
    [InlineData(5_357, "SSB", KiwiSdrMode.Usb)]
    [InlineData(14_080, "RTTY", KiwiSdrMode.Usb)]
    [InlineData(14_074.5, "", KiwiSdrMode.Usb)]
    [InlineData(14_025, "UP 1", KiwiSdrMode.Cw)]
    [InlineData(3_790, "tnx", KiwiSdrMode.Lsb)]
    [InlineData(18_130, "", KiwiSdrMode.Usb)]
    [InlineData(9_580, "Radio Australia", KiwiSdrMode.Am)]
    public void Mode(double kHz, string comment, KiwiSdrMode expected) => Assert.Equal(expected, Spot(kHz, comment).KiwiMode);

    [Fact]
    public void NoModeOnTwoMetersAllModes() => Assert.Null(Spot(144_300, "").KiwiMode);

    [Theory]
    [InlineData(14_074.9, "FT8 -12", 14_074_000)]
    [InlineData(14_074.9, "", 14_074_000)]
    [InlineData(14_080.0, "RTTY", 14_080_000)]
    [InlineData(14_079.0, "JS8", 14_078_000)]
    [InlineData(14_025.0, "CW", 14_025_000)]
    public void TuneFrequencySnapsToTheNamedDigitalDial(double kHz, string comment, long expected) =>
        Assert.Equal(expected, Spot(kHz, comment).TuneFrequencyHz);

    [Fact]
    public void StripTelnetRefusesOptions()
    {
        var reply = new List<byte>();
        byte[] input = [255, 253, 24, 72, 105, 255, 251, 1, 255, 255, 255, 250, 24, 1, 255, 240, 33];
        Assert.Equal(new byte[] { 72, 105, 255, 33 }, DxClusterClient.StripTelnet(input, input.Length, reply));
        Assert.Equal(new byte[] { 255, 252, 24, 255, 254, 1 }, reply);
    }

    [Fact]
    public void LoginPrompts()
    {
        Assert.True(DxClusterClient.IsLoginPrompt("login: "));
        Assert.True(DxClusterClient.IsLoginPrompt("please enter your call: "));
        Assert.False(DxClusterClient.IsLoginPrompt("welcome to the cluster"));
    }

    [Fact]
    public void ParseHost()
    {
        Assert.Equal(23, DxSpotStore.ParseHost("dxc.ve7cc.net")?.Port);
        Assert.Equal("telnet.reversebeacon.net", DxSpotStore.ParseHost(" telnet.reversebeacon.net:7000 ")?.Host);
        Assert.Equal(8000, DxSpotStore.ParseHost("telnet://dx.example.org:8000")?.Port);
        Assert.Equal("::1", DxSpotStore.ParseHost("[::1]:7300")?.Host);
        Assert.Null(DxSpotStore.ParseHost("host:0"));
        Assert.Null(DxSpotStore.ParseHost("a b"));
        Assert.Null(DxSpotStore.ParseHost("::1"));
    }

    [Fact]
    public void StoreMergesRespotsAndExpires()
    {
        var clock = Now;
        var store = new DxSpotStore(() => "", () => "", a => a(), () => clock);
        DxSpot S(string call, long hz, string by) => new(call, by, hz, "", clock, null, clock);
        store.Add(S("JA1XYZ", 14_025_000, "A1A"));
        store.Add(S("W1AW", 7_030_000, "B1B"));
        clock = clock.AddMinutes(10);
        store.Add(S("JA1XYZ", 14_025_500, "C1C"));
        store.Add(S("JA1XYZ", 21_025_000, "D1D"));
        store.Tick();
        Assert.Equal(new long[] { 7_030_000, 14_025_500, 21_025_000 }, store.Spots.Select(s => s.FrequencyHz));
        Assert.Equal(2, store.Spots[1].Count);
        Assert.Equal("C1C", store.Spots[1].Spotter);
        Assert.Equal(["JA1XYZ"], store.SpotsIn(14_000_000, 14_350_000).Select(s => s.DxCall));
        clock = clock + DxSpotStore.MaxAge - TimeSpan.FromMinutes(5);
        store.Tick();
        Assert.Equal(["JA1XYZ", "JA1XYZ"], store.Spots.Select(s => s.DxCall));
    }

    [Fact]
    public void LayoutUsesTwoRowsAndKeepsTicks()
    {
        var spots = new List<DxSpot>
        {
            new("AAAAAA", "X", 1_000, "", Now, null, Now),
            new("BBBBBB", "X", 1_010, "", Now, null, Now.AddSeconds(1)),
            new("CCCCCC", "X", 1_020, "", Now, null, Now.AddSeconds(2)),
            new("OUT", "X", 9_000, "", Now, null, Now),
        };
        var tags = DxSpotLayout.Place(spots, hz => (hz - 1_000) / 2.0 + 50, 400);
        Assert.Equal(3, tags.Count);  // OUT is outside the view
        // The newest two get the rows; the oldest only its tick.
        Assert.Null(tags.Single(t => t.Spot.DxCall == "AAAAAA").Box);
        Assert.Equal(0, tags.Single(t => t.Spot.DxCall == "CCCCCC").Box!.Value.Y);
        Assert.Equal(DxSpotLayout.RowHeight + 1, tags.Single(t => t.Spot.DxCall == "BBBBBB").Box!.Value.Y);
    }

    [Fact]
    public async Task ClientLogsInAndReadsSpots()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = new List<byte>();
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            await stream.WriteAsync(new byte[] { 255, 253, 24 }.Concat(Encoding.ASCII.GetBytes("Welcome\r\nlogin: ")).ToArray());
            var buffer = new byte[256];
            while (!Encoding.ASCII.GetString(received.ToArray()).EndsWith("TE5T\r\n"))
            {
                var n = await stream.ReadAsync(buffer);
                if (n == 0) return;
                received.AddRange(buffer.Take(n));
            }
            var lines = "Hello TE5T\r\nDX de W3LPL:     14025.0  JA1XYZ       CW 599   1234Z\r\n"
                + "WWV de W0MU <18>: SFI=140\r\nDX de K1TTT-#: 7025.1 VK2ABC CW 23 dB 1201Z FN32\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(lines));
            await Task.Delay(2000);
        });
        var events = new List<string>();
        var spots = new List<DxSpot>();
        var done = new TaskCompletionSource();
        using var dx = new DxClusterClient("127.0.0.1", port, "TE5T", e =>
        {
            lock (events)
            {
                events.Add(e.GetType().Name);
                if (e is DxClusterClient.Spotted s)
                {
                    spots.Add(s.Spot);
                    if (spots.Count == 2) done.TrySetResult();
                }
            }
        });
        dx.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        dx.Stop();
        listener.Stop();
        Assert.Equal(["Connecting", "LoggingIn", "Connected"], events.Take(3));
        Assert.Equal(["JA1XYZ", "VK2ABC"], spots.Select(s => s.DxCall));
        Assert.Equal(new byte[] { 255, 252, 24 }.Concat(Encoding.ASCII.GetBytes("TE5T\r\n")), received);
    }

    [Fact]
    public async Task ClientReportsRefusedAndRetries()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var failed = new TaskCompletionSource<DxClusterClient.Disconnected>();
        using var dx = new DxClusterClient("127.0.0.1", port, "TE5T", e =>
        {
            if (e is DxClusterClient.Disconnected d) failed.TrySetResult(d);
        });
        dx.Start();
        var result = await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DxClusterProblem.Refused, result.Problem);
        Assert.Equal(TimeSpan.FromSeconds(5), result.RetryIn);
    }
}
