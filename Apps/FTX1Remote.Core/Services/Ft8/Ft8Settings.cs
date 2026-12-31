namespace FTX1RemoteWindows.Services.Ft8;

/// The FT8 and FT4 windows' saved settings.
public sealed class Ft8Settings
{
    /// The decoded source per window (the Mac's ft8.channel/ft4.channel).
    public CwAudioChannel Ft8Channel { get; set; } = CwAudioChannel.Main;
    public CwAudioChannel Ft4Channel { get; set; } = CwAudioChannel.Main;
    /// "Upload to PSK Reporter" (ft8.pskReporterEnabled), off by default.
    public bool PskReporterEnabled { get; set; }
}
