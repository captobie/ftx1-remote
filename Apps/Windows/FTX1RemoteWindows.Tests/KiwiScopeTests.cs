using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The spectrum scope: the Mac's LocalSDRScopeTests.
public class KiwiScopeTests
{
    [Fact]
    public void ScaleLeavesRoomAroundTheColourRange()
    {
        var range = KiwiScopeRange.Around(-117, -62);
        Assert.Equal(new KiwiScopeRange(-125, -55), range);
        Assert.Equal(0, range.Depth(-55));
        Assert.Equal(0.5, range.Depth(-90));
        Assert.Equal(1, range.Depth(-200));
    }

    [Fact]
    public void TraceSmoothsInPlaceAndRestartsWhenTheViewMoves()
    {
        var trace = new KiwiScopeTrace();
        trace.Add([100, 100], 0, 0, 0);
        Assert.Equal(-155f, trace.LevelsDbm[0]);
        trace.Add([200, 200], 0, 0, 0);
        Assert.InRange(trace.LevelsDbm[0], -154f, -56f);
        trace.Add([200, 200], 4, 0, 0);
        Assert.Equal(-55f, trace.LevelsDbm[0]);
    }
}
