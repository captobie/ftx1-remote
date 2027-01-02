using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The SDR window's web pages (Core's WebSdrFollowModel and SdrPageBridge), which follow the
/// radio and tune it, over a stand-in page.
public sealed class WebSdrFollowTests
{
    private sealed class Settings : IWebSdrSettings
    {
        public string HostPort { get; set; } = "";
        public bool FollowRig { get; set; } = true;
        public bool TuneRig { get; set; } = true;
        public bool Muted { get; set; }
        public bool MuteOnTransmit { get; set; } = true;
        public bool NativeKiwi { get; set; } = true;
        public double TransmitHoldSeconds => 0.3;
        public LocalSdrData LocalSdr { get; } = new();
    }

    private readonly Settings _settings = new();
    private readonly List<(long?, RigMode?)> _tuned = [];
    private readonly List<WebSdrFollowModel.PageRequest?> _pages = [];
    private RigSnapshot _rig = new(14_074_000, RigMode.Usb, false, false);
    private bool _heard;
    private WebSdrFollowModel _model = null!;
    private SdrFavorites _favorites = null!;

    /// Connected to a page that has loaded.
    private async Task OpenAsync(string host, StandInPage page)
    {
        _settings.HostPort = host;
        _favorites = new SdrFavorites([WebSdrFavorite.Create(host, host)], null, _ => { }, _ => { });
        _model = new WebSdrFollowModel(new WebSdrRigLink
        {
            Current = () => _rig, SetAudioActive = heard => _heard = heard,
            Tune = (hz, mode) =>
            {
                _tuned.Add((hz, mode));
                Rig(_rig with { FrequencyHz = hz ?? _rig.FrequencyHz, Mode = mode ?? _rig.Mode });
            },
        }, _settings, _favorites, startsSound: true);
        _model.Bridge.Script = page.RunAsync;
        _model.Changed += () =>
        {
            if (_pages.LastOrDefault() != _model.Page)
            {
                _pages.Add(_model.Page);
            }
        };
        _model.OnRigState(_rig);
        Assert.Null(_model.Page);
        _model.Connect();
        await UntilAsync(() => _model.Page is not null, "the page");
        _model.PageDidLoad();
        await UntilAsync(() => page.Sounds, "its sound");
    }

    private void Rig(RigSnapshot rig) => _model.OnRigState(_rig = rig);

    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        for (var i = 0; i < 400 && !condition(); i++)
        {
            await Task.Delay(20);
        }
        Assert.True(condition(), "no " + what);
    }

    [Fact]
    public async Task AKiwisPageIsLoadedAgainForEachFrequency()
    {
        var page = new StandInPage(SdrPlatform.KiwiSdr) { FrequencyHz = 14_074_000, Mode = "usb" };
        await OpenAsync("kiwi.example:8073", page);
        Assert.Equal("http://kiwi.example:8073/?f=14074.00usb", _model.Page!.Url);
        Assert.True(_heard && _model.IsConnected);
        Assert.Equal(SdrPlatform.KiwiSdr, _favorites.Saved[0].Platform);

        // Tuned in the page: the radio goes there and the page isn't loaded again.
        await Task.Delay(600);
        (page.FrequencyHz, page.Mode) = (7_050_000, "cw");
        await UntilAsync(() => _tuned.Count > 0, "tune");
        Assert.Equal([(7_050_000, RigMode.Cw)], _tuned);
        await Task.Delay(600);
        Assert.Single(_pages);

        // Muted while the radio transmits, and a while after.
        Rig(_rig with { Ptt = true });
        await UntilAsync(() => page.Muted, "mute");
        Assert.True(_heard);   // the radio's own sound stays as it is
        Rig(_rig with { Ptt = false });
        await UntilAsync(() => !page.Muted, "sound again");

        _model.ToggleMuted();
        Assert.False(_heard);
        await UntilAsync(() => page.Muted, "the button's mute");
        Rig(_rig with { FrequencyHz = 10_100_000, Mode = RigMode.Cw });
        await UntilAsync(() => _pages.Count == 2, "the next page");
        Assert.Equal("http://kiwi.example:8073/?f=10100.00cw&mute=1", _model.Page!.Url);

        // Out of its range it stays where it is.
        Rig(_rig with { FrequencyHz = 145_500_000, Mode = RigMode.Fm });
        await UntilAsync(() => _model.Status.Contains("145"), "the note; " + _model.Status);
        Assert.Equal(2, _pages.Count);
        await _model.Disconnect();
        Assert.Null(_model.Page);
    }

    [Fact]
    public async Task AWebSdrIsRecognizedAndTunedInPlace()
    {
        var page = new StandInPage(SdrPlatform.WebSdr);
        await OpenAsync("websdr.example:8901", page);
        await UntilAsync(() => page.Tuned.Count > 0, "first tune");
        Assert.Equal(["14074.00usb"], page.Tuned);
        Assert.Equal(("Stand-in WebSDR", SdrPlatform.WebSdr), (_favorites.Saved[0].Name, _favorites.Saved[0].Platform!.Value));
        Assert.Equal([new(1_800_000, 2_000_000), new(7_000_000, 7_300_000), new(14_000_000, 14_350_000)], _favorites.Saved[0].BandRanges!);
        Rig(_rig with { FrequencyHz = 7_050_000, Mode = RigMode.Lsb });
        await UntilAsync(() => page.Tuned.Count == 2, "second tune");
        Assert.Equal("7050.00lsb", page.Tuned[1]);
        Rig(_rig with { FrequencyHz = 3_600_000 });
        await UntilAsync(() => _model.Status.Contains("3.6"), "the note; " + _model.Status);
        Assert.Equal(2, page.Tuned.Count);
        Assert.Single(_pages);
        Assert.Empty(_tuned);   // none of that was the user's doing

        // Without Follow the page is the user's alone.
        _model.FollowRig = false;
        Rig(_rig with { FrequencyHz = 14_200_000, Mode = RigMode.Usb });
        await Task.Delay(700);
        Assert.Equal(2, page.Tuned.Count);
        // Nor does the radio move while it transmits.
        Rig(_rig with { Ptt = true });
        page.FrequencyHz = 14_010_000;
        await UntilAsync(() => _model.Status.Contains("14010"), "the refusal; " + _model.Status);
        Assert.Empty(_tuned);
        await _model.Disconnect();
    }

    [Fact]
    public async Task AnOpenWebRxChangesItsProfile()
    {
        _rig = _rig with { FrequencyHz = 145_500_000, Mode = RigMode.Fm };
        var page = new StandInPage(SdrPlatform.OpenWebRx) { FrequencyHz = 145_000_000, Mode = "nfm" };
        await OpenAsync("http://owrx.example:8073", page);
        await UntilAsync(() => page.Tuned.Count > 0, "first tune");
        Assert.Equal(145_500_000, page.FrequencyHz);
        Assert.Equal("Stand-in OpenWebRX", _favorites.Saved[0].Name);
        Rig(_rig with { FrequencyHz = 431_500_000 });
        await UntilAsync(() => page.FrequencyHz == 431_500_000, "the other profile");
        Assert.Equal("rtl|70cm", page.Profile);
        _model.ToggleMuted();
        await UntilAsync(() => page.Muted, "mute");
        // From here on it is known as one, and is loaded without a frequency.
        await _model.Disconnect();
        _model.Connect();
        Assert.DoesNotContain("#", _model.Page!.Url);
        Assert.Equal(SdrPlatform.OpenWebRx, _model.Page.Platform);
        await _model.Disconnect();
    }

    [Fact]
    public async Task APageThatFailsSaysWhy()
    {
        await OpenAsync("kiwi.example:8073", new StandInPage(SdrPlatform.KiwiSdr));
        _model.ReportLoadFailure("nobody there");
        Assert.Contains("nobody there", _model.Status);
        Assert.Contains("kiwi.example:8073", _model.Status);
        await _model.Disconnect();
    }

    [Theory]
    [InlineData("http://websdr.org/", true)]
    [InlineData("http://websdr.ewi.utwente.nl/org/", true)]
    [InlineData("http://websdr.ewi.utwente.nl:8901/", false)]
    [InlineData("http://sdr.example:8901/?tune=7074usb", false)]
    public void StationsLeaveTheDirectory(string url, bool stays) => Assert.Equal(stays, WebSdrOrg.IsDirectoryPage(new Uri(url)));
}
