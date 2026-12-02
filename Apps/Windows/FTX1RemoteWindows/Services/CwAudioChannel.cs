namespace FTX1RemoteWindows.Services;

/// Which audio a decoder listens to (CW, RTTY/PSK, FT8/FT4, FreeDV). MAIN/SUB
/// are roles, not L/R channels: MainWindow's audio routing already swaps the
/// channels to follow a Main/Sub swap, so Main is always the Main VFO's audio.
///
/// WebSdr is the SDR source (shown as "SDR"): whatever the SDR window is
/// playing — a KiwiSDR in its native view (LocalSdrAudioSource) or a web page
/// (WebSdrAudioTap). The Mac's ReceiveAudioChannel.sdr.
public enum CwAudioChannel
{
    Main,
    Sub,
    WebSdr,
    /// Before the SDR windows merged (2026-12): the MyKiwiSDR window's audio.
    /// Kept so saved settings still read; <see cref="CwAudioChannelExtensions.Normalized"/>
    /// turns it into WebSdr wherever a choice is loaded.
    MyKiwiSdr,
}

public static class CwAudioChannelExtensions
{
    /// The old MyKiwiSDR source is the SDR source now.
    public static CwAudioChannel Normalized(this CwAudioChannel channel) =>
        channel == CwAudioChannel.MyKiwiSdr ? CwAudioChannel.WebSdr : channel;

    /// The picker's name: radio terms, not translated.
    public static string Title(this CwAudioChannel channel) => channel switch
    {
        CwAudioChannel.Main => "MAIN",
        CwAudioChannel.Sub => "SUB",
        _ => "SDR",
    };
}
