using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

public class SquelchGateTests
{
    private static readonly DateTime Start = new(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc);

    /// 0.105 is what 40 m sent on 2026-12-30: neither app could be heard on it.
    [Fact]
    public void TheSlidersEndIsAlwaysOpen()
    {
        var gate = new SquelchGate((float)SquelchGate.Range);
        for (var second = 0; second < 10; second++)
        {
            Assert.True(gate.Update(0.105f, Start.AddSeconds(second)));
        }
    }

    [Fact]
    public void OnlyFmAndC4fmHaveASquelch()
    {
        var gate = new SquelchGate { Applies = false };
        Assert.True(gate.Update(0.105f, Start));
        gate.Applies = true;
        Assert.False(gate.Update(0.105f, Start));

        foreach (var mode in Enum.GetValues<RigMode>())
        {
            Assert.Equal(mode == RigMode.Fm, new RigState { Mode = mode, SubMode = RigMode.Usb }.SquelchApplies(sub: false));
            Assert.Equal(mode == RigMode.Fm, new RigState { SubMode = mode, Mode = RigMode.Usb }.SquelchApplies(sub: true));
        }
        Assert.True(new RigState { MainIsC4fm = true, SubMode = RigMode.Cw }.SquelchApplies(sub: false));
        Assert.True(new RigState { SubIsC4fm = true, Mode = RigMode.Cw }.SquelchApplies(sub: true));
    }

    [Fact]
    public void BelowItADipOpensForTheHangTime()
    {
        var gate = new SquelchGate(0.049f);
        Assert.False(gate.Update(0.105f, Start));
        Assert.True(gate.Update(0.001f, Start));
        Assert.True(gate.Update(0.105f, Start.AddSeconds(1.4)));
        Assert.False(gate.Update(0.105f, Start.AddSeconds(1.6)));
        gate.Threshold = 0.05f;   // moved there while listening
        Assert.True(gate.Update(0.105f, Start.AddSeconds(2)));
    }
}
