using FTX1RemoteWindows.Services;

namespace FTX1RemoteWindows.Settings;

/// The SDR window's part of AppSettings, for Core's WebSdrFollowModel.
internal sealed class WebSdrSettings : IWebSdrSettings
{
    public string HostPort { get => AppSettings.WebSdrHostPort; set => AppSettings.WebSdrHostPort = value; }
    public bool FollowRig { get => AppSettings.WebSdrFollowRig; set => AppSettings.WebSdrFollowRig = value; }
    public bool TuneRig { get => AppSettings.WebSdrTuneRig; set => AppSettings.WebSdrTuneRig = value; }
    public bool Muted { get => AppSettings.WebSdrMuted; set => AppSettings.WebSdrMuted = value; }
    public bool MuteOnTransmit { get => AppSettings.WebSdrMuteOnTransmit; set => AppSettings.WebSdrMuteOnTransmit = value; }
    public bool NativeKiwi { get => AppSettings.WebSdrNativeKiwi; set => AppSettings.WebSdrNativeKiwi = value; }
    public double TransmitHoldSeconds => AppSettings.TransmitHoldSeconds;
    public LocalSdrData LocalSdr => AppSettings.LocalSdr;
}
