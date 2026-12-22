using FTX1RemoteWindows.Models;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The Mac's RigStatusItemTests, case for case.
public class RigStatusItemTests
{
    private static RigStatusItem Item(RigStatusKind kind, RigState state) =>
        RigStatusItem.Items(state).Single(item => item.Kind == kind);

    [Fact]
    public void UnreadStateLightsNothing() =>
        Assert.DoesNotContain(RigStatusItem.Items(new RigState()), item => item.IsOn);

    [Fact]
    public void RepeaterShiftShowsOnlyInFm()
    {
        Assert.Equal("−", Item(RigStatusKind.Shift, new RigState { Mode = RigMode.Fm, RepeaterShiftMode = 2 }).Label);
        Assert.Equal("ARS", Item(RigStatusKind.Shift, new RigState { Mode = RigMode.Fm, RepeaterShiftMode = 3 }).Label);
        Assert.False(Item(RigStatusKind.Shift, new RigState { Mode = RigMode.Usb, RepeaterShiftMode = 1 }).IsOn);
    }

    [Fact]
    public void TuneBlinksWhileTuning()
    {
        var tuning = Item(RigStatusKind.Tune, new RigState { TunerEnabled = false, TunerTuning = true });
        Assert.True(tuning.IsOn);
        Assert.True(tuning.IsBlinking);
        Assert.False(Item(RigStatusKind.Tune, new RigState { TunerEnabled = true, TunerTuning = false }).IsBlinking);
    }

    [Fact]
    public void SquelchTagsAreTheRigsAndFmOnly()
    {
        Assert.Equal(new[] { null, "ENC", "TSQ", "DCS", "PR", "RTN" },
            Enumerable.Range(0, 6).Select(type => RigState.SquelchTag(type, RigMode.Fm, false)));
        Assert.Equal("TSQ", RigState.SquelchTag(2, RigMode.DataFm, null));
        Assert.Null(RigState.SquelchTag(2, RigMode.Usb, false));
        Assert.Null(RigState.SquelchTag(2, RigMode.Fm, true));
        Assert.Null(RigState.SquelchTag(null, RigMode.Fm, false));
    }

    [Fact]
    public void PreampFollowsMainsRange()
    {
        Assert.Equal("AMP2", Item(RigStatusKind.Preamp, new RigState { FrequencyHz = 14_074_000, PreampMode = 2 }).Label);
        Assert.False(Item(RigStatusKind.Preamp, new RigState { FrequencyHz = 14_074_000, PreampMode = 0 }).IsOn);
        Assert.True(Item(RigStatusKind.Preamp, new RigState { FrequencyHz = 146_520_000, VhfPreampEnabled = true }).IsOn);
        Assert.False(Item(RigStatusKind.Preamp,
            new RigState { FrequencyHz = 446_000_000, PreampMode = 1, VhfPreampEnabled = true }).IsOn);
        Assert.False(Item(RigStatusKind.Att, new RigState { FrequencyHz = 146_520_000, AttEnabled = true }).IsOn);
    }

    [Fact]
    public void NarrowIsMains()
    {
        Assert.True(Item(RigStatusKind.Narrow,
            new RigState { FilterSide = FilterSide.Sub, NarrowEnabled = false, MainNarrowEnabled = true }).IsOn);
        Assert.True(Item(RigStatusKind.Narrow, new RigState { NarrowEnabled = true, MainNarrowEnabled = false }).IsOn);
    }

    [Fact]
    public void AgcLabels()
    {
        Assert.Equal("AGC-A", Item(RigStatusKind.Agc, new RigState { AgcMode = 5 }).Label);
        Assert.False(Item(RigStatusKind.Agc, new RigState { AgcMode = 0 }).IsOn);
        Assert.False(Item(RigStatusKind.Agc, new RigState { MainIsC4fm = true, AgcMode = 1 }).IsOn);
    }

    [Fact]
    public void RadioInformationTuningDigit()
    {
        Assert.True(RadioInformation.Parse("RI00000100")?.IsTuning);
        Assert.False(RadioInformation.Parse("RI00000000")?.IsTuning);
    }
}
