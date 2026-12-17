namespace FTX1RemoteWindows.Services;

/// One of the operator's own SDRs.
public enum SdrReceiver { KiwiSdr, RtlSdr }

/// Which of the operator's own SDRs receives for the Integrated View (the
/// Mac's SDRReceiverChoice; that file is the source of truth).
public enum SdrReceiverChoice
{
    /// By the rig's MAIN frequency: the KiwiSDR on HF, the RTL-SDR above.
    Auto,
    KiwiSdr,
    RtlSdr,
}

public static class SdrReceiverChoiceExtensions
{
    /// The KiwiSDR's top: above this only the RTL-SDR can receive. Where
    /// both cover (24–30 MHz) the KiwiSDR is used.
    public const long KiwiTopHz = 30_000_000;

    public static string RawValue(this SdrReceiverChoice choice) => choice switch
    {
        SdrReceiverChoice.KiwiSdr => "kiwiSDR",
        SdrReceiverChoice.RtlSdr => "rtlSDR",
        _ => "auto",
    };

    public static SdrReceiverChoice FromRawValue(string? raw) =>
        Enum.GetValues<SdrReceiverChoice>().FirstOrDefault(c => c.RawValue() == raw, SdrReceiverChoice.Auto);

    /// The receiver to use, or null if neither is set up. A single one set up
    /// is always used. In Auto with the rig's frequency unknown (0), the
    /// current one is kept.
    public static SdrReceiver? Receiver(this SdrReceiverChoice choice, long rigFrequencyHz, bool hasKiwi,
                                        bool hasRtl, SdrReceiver? current)
    {
        if (!hasKiwi)
        {
            return hasRtl ? SdrReceiver.RtlSdr : null;
        }
        if (!hasRtl)
        {
            return SdrReceiver.KiwiSdr;
        }
        return choice switch
        {
            SdrReceiverChoice.KiwiSdr => SdrReceiver.KiwiSdr,
            SdrReceiverChoice.RtlSdr => SdrReceiver.RtlSdr,
            _ when rigFrequencyHz <= 0 => current ?? SdrReceiver.KiwiSdr,
            _ => rigFrequencyHz > KiwiTopHz ? SdrReceiver.RtlSdr : SdrReceiver.KiwiSdr,
        };
    }
}
