using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The SDR window's part of the settings, for Core's WebSdrFollowModel.
internal sealed class SdrPageSettings(DesktopSettings app) : IWebSdrSettings
{
    public string OwnHost => app.Sdr.HasOwnRtl && (!app.Sdr.HasOwnKiwi || app.SdrIsRtl) ? app.Sdr.SavedRtlHostPort : app.Sdr.SavedHostPort;

    /// A chosen station, else the operator's own: that one isn't kept as an address, so a
    /// change in the settings holds here too.
    public string HostPort
    {
        get => app.SdrStationHost.Length > 0 ? app.SdrStationHost : OwnHost;
        set
        {
            if (SdrFavorites.Own(app.Sdr).FirstOrDefault(own => LocalSdrModel.IsSameHost(own.HostPort, value)) is { } mine)
            {
                (app.SdrStationHost, app.SdrIsRtl) = ("", LocalSdrModel.IsRtlHost(mine.HostPort));
            }
            else
            {
                app.SdrStationHost = value;
            }
            app.Save();
        }
    }

    public bool FollowRig { get => app.SdrPageFollowsRig; set => Keep(app.SdrPageFollowsRig = value); }
    public bool TuneRig { get => app.SdrPageTunesRig; set => Keep(app.SdrPageTunesRig = value); }
    public bool Muted { get => app.SdrPageMuted; set => Keep(app.SdrPageMuted = value); }
    public bool MuteOnTransmit { get => app.SdrPageMutesOnTransmit; set => Keep(app.SdrPageMutesOnTransmit = value); }
    public bool NativeKiwi { get => app.SdrNativeKiwi; set => Keep(app.SdrNativeKiwi = value); }
    public double TransmitHoldSeconds => TransmitHold.DefaultCwSeconds;
    public LocalSdrData LocalSdr => app.Sdr;

    private void Keep(bool _) => app.Save();
}
