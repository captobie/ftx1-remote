using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services;

/// What the WebSDR window needs to know about the rig: Main's frequency
/// and mode (0 / null while not connected), PTT, and Memory mode (the rig
/// rejects a VFO frequency set there).
public readonly record struct RigSnapshot(long FrequencyHz, RigMode? Mode, bool Ptt, bool InMemoryMode,
                                          long SubFrequencyHz = 0, RigMode? SubMode = null, bool SubInMemoryMode = false,
                                          bool? SingleReceive = null, bool? SplitEnabled = null,
                                          bool TransmitsCw = false)
{
    /// The receiver's frequency (0 if unknown), mode and Memory mode.
    public long ReceiverFrequencyHz(FilterSide side) => side == FilterSide.Main ? FrequencyHz : SubFrequencyHz;
    public RigMode? ReceiverMode(FilterSide side) => side == FilterSide.Main ? Mode : SubMode;
    public bool ReceiverInMemoryMode(FilterSide side) => side == FilterSide.Main ? InMemoryMode : SubInMemoryMode;
}

/// Which of the rig's receivers an SDR follows, tunes and mutes (the Mac's
/// SDRFollowSide).
public enum SdrFollowSide
{
    /// The receiver tuned inside the SDR's range; MAIN if both are or neither
    /// is. (HF on MAIN and V/UHF on SUB: a KiwiSDR follows MAIN, an RTL-SDR SUB.)
    Auto,
    Main,
    Sub,
}

public static class SdrFollowSideExtensions
{
    public static string RawValue(this SdrFollowSide side) => side.ToString().ToLowerInvariant();

    public static SdrFollowSide FromRawValue(string? raw) =>
        Enum.GetValues<SdrFollowSide>().FirstOrDefault(s => s.RawValue() == raw, SdrFollowSide.Auto);

    /// The receiver followed for an SDR covering [minHz, maxHz]; null when SUB
    /// was picked and isn't receiving (single-receive display, or split, where
    /// the SUB box is the TX VFO).
    public static FilterSide? Resolved(this SdrFollowSide side, RigSnapshot rig, long minHz, long maxHz)
    {
        var subReceives = rig.SingleReceive != true && rig.SplitEnabled != true && rig.SubFrequencyHz > 0;
        switch (side)
        {
            case SdrFollowSide.Main:
                return FilterSide.Main;
            case SdrFollowSide.Sub:
                return subReceives ? FilterSide.Sub : null;
            default:
                if (rig.FrequencyHz > 0 && rig.FrequencyHz >= minHz && rig.FrequencyHz <= maxHz)
                {
                    return FilterSide.Main;
                }
                if (subReceives && rig.SubFrequencyHz >= minHz && rig.SubFrequencyHz <= maxHz)
                {
                    return FilterSide.Sub;
                }
                return FilterSide.Main;
        }
    }
}
