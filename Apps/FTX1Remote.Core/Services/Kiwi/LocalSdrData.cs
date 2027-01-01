namespace FTX1RemoteWindows.Services;

/// The SDR window's settings (the Mac's localSDR.* keys), which each app keeps in its
/// own file. The Kiwi's password isn't in here.
public sealed class LocalSdrData
{
    /// "host" or "host:port" (8073 when absent), from Settings → Devices.
    public string Host { get; set; } = "";
    /// Pins this Kiwi first in the SDR window's Favorites (until 2026-12
    /// it showed the MyKiwiSDR window's button). Unset (a setup from
    /// before this switch) counts as on when an address is saved.
    public bool? Enabled { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEnabled => Enabled ?? !string.IsNullOrWhiteSpace(Host);
    public int FrequencyHz { get; set; } = 14_074_000;
    public string Mode { get; set; } = "usb";
    public double Volume { get; set; } = 0.8;
    public bool Muted { get; set; }
    public int WaterfallZoom { get; set; } = 8;
    public bool FollowRig { get; set; } = true;
    public bool TuneRig { get; set; } = true;
    public bool FollowRigWidth { get; set; }
    public bool MuteOnTransmit { get; set; } = true;
    /// Each mode's last passband, keyed by KiwiSdrMode.RawValue: [low, high].
    public Dictionary<string, int[]> Passbands { get; set; } = [];
    public KiwiReceiverSettings Receiver { get; set; } = new();
    /// The Kiwi's own DX labels over the waterfall (localSDR.dxLabels).
    public bool DxLabels { get; set; } = true;
    /// The DX cluster node for the window's Spots switch ("host" or
    /// "host:port", 23 when absent; empty = DxSpotStore.DefaultHost).
    public string DxClusterHost { get; set; } = "";
    /// What the SDR view shows (the Mac's localSDR.display), the 3D part's
    /// share of the height when both show, and the 3D view's shape
    /// (localSDR.panadapter.*; KiwiPanadapterProjection clamps).
    public KiwiDisplayMode Display { get; set; } = KiwiDisplayMode.Both;
    public double PanadapterFraction { get; set; } = 0.45;
    public int PanadapterDepth { get; set; } = KiwiPanadapterProjection.StandardDepth;
    public double PanadapterRise { get; set; } = KiwiPanadapterProjection.StandardRise;
    public double PanadapterHeight { get; set; } = KiwiPanadapterProjection.StandardHeight;
    public double PanadapterBackScale { get; set; } = KiwiPanadapterProjection.StandardBackScale;
    /// Which receiver the SDR follows, tunes and mutes (SdrFollowSide raw
    /// value: auto, main, sub; the Mac's localSDR.followSide).
    public string FollowSide { get; set; } = "auto";
    /// The RTL-SDR's rtl_tcp server, Settings → Devices ("host" or
    /// "host:port", 1234 when absent; the Mac's rtlSDR.host). Empty = none.
    public string RtlHost { get; set; } = "";
    /// The dongle's frequency correction, ppm (rtlSDR.ppm).
    public int RtlPpm { get; set; }
    /// Tuner gain in tenths of a dB, −1 = automatic (rtlSDR.gainTenthsDB).
    public int RtlGainTenthsDb { get; set; } = 297;
    /// The FM/WFM noise squelch, 0 (open) … 1 (rtlSDR.fmSquelch).
    public double RtlFmSquelch { get; set; }
    /// The RTL-SDR's last frequency (its range barely overlaps a Kiwi's).
    public int RtlFrequencyHz { get; set; } = 145_000_000;

    /// After reading a file that may have been edited by hand.
    public void Mend()
    {
        Host ??= "";
        RtlHost ??= "";
        DxClusterHost ??= "";
        Passbands ??= [];
        foreach (var mode in Passbands.Where(band => band.Value is null).Select(band => band.Key).ToList())
        {
            Passbands.Remove(mode);
        }
        Receiver ??= new();
    }

    // Settings → Devices

    /// The operator's own Kiwi, as typed.
    [System.Text.Json.Serialization.JsonIgnore]
    public string SavedHostPort => Host.Trim();

    /// The RTL-SDR as an "rtl_tcp://" address, or "".
    [System.Text.Json.Serialization.JsonIgnore]
    public string SavedRtlHostPort
    {
        get
        {
            var host = RtlHost.Trim();
            return host.Length == 0 || LocalSdrModel.IsRtlHost(host) ? host : RtlTcpProtocol.Scheme + host;
        }
    }

    /// The operator has a KiwiSDR of their own, switched on.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasOwnKiwi => IsEnabled && LocalSdrModel.IsValidHost(SavedHostPort);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasOwnRtl => SavedRtlHostPort is { Length: > 0 } host && LocalSdrModel.IsValidHost(host);
}
