using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The Mac's SDRReceiverChoiceTests, case for case.
public class SdrReceiverChoiceTests
{
    private static SdrReceiver? Pick(SdrReceiverChoice choice, long hz, bool kiwi = true, bool rtl = true,
                                     SdrReceiver? current = null) =>
        choice.Receiver(hz, kiwi, rtl, current);

    [Fact]
    public void AutoFollowsTheBand()
    {
        Assert.Equal(SdrReceiver.KiwiSdr, Pick(SdrReceiverChoice.Auto, 14_074_000));
        Assert.Equal(SdrReceiver.KiwiSdr, Pick(SdrReceiverChoice.Auto, 28_400_000));
        Assert.Equal(SdrReceiver.RtlSdr, Pick(SdrReceiverChoice.Auto, 52_525_000));
        Assert.Equal(SdrReceiver.RtlSdr, Pick(SdrReceiverChoice.Auto, 146_520_000));
    }

    [Fact]
    public void AutoKeepsTheCurrentOneWithNoRigFrequency()
    {
        Assert.Equal(SdrReceiver.RtlSdr, Pick(SdrReceiverChoice.Auto, 0, current: SdrReceiver.RtlSdr));
        Assert.Equal(SdrReceiver.KiwiSdr, Pick(SdrReceiverChoice.Auto, 0));
    }

    [Fact]
    public void FixedChoiceAndSingleReceiver()
    {
        Assert.Equal(SdrReceiver.KiwiSdr, Pick(SdrReceiverChoice.KiwiSdr, 146_520_000));
        Assert.Equal(SdrReceiver.RtlSdr, Pick(SdrReceiverChoice.RtlSdr, 7_100_000));
        Assert.Equal(SdrReceiver.RtlSdr, Pick(SdrReceiverChoice.KiwiSdr, 7_100_000, kiwi: false));
        Assert.Equal(SdrReceiver.KiwiSdr, Pick(SdrReceiverChoice.Auto, 146_520_000, rtl: false));
        Assert.Null(Pick(SdrReceiverChoice.Auto, 7_100_000, kiwi: false, rtl: false));
    }

    [Fact]
    public void RawValuesRoundTrip()
    {
        foreach (var choice in Enum.GetValues<SdrReceiverChoice>())
        {
            Assert.Equal(choice, SdrReceiverChoiceExtensions.FromRawValue(choice.RawValue()));
        }
        Assert.Equal(SdrReceiverChoice.Auto, SdrReceiverChoiceExtensions.FromRawValue("nonsense"));
    }
}
