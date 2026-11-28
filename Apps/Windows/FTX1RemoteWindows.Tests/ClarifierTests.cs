using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The clarifier: the Mac's Tests/FTX1CoreTests/ClarifierTests.swift, case
/// for case where the two share code, plus the hub's commands.
public class ClarifierTests
{
    [Fact]
    public void Commands()
    {
        Assert.Equal("CF00000000", Clarifier.EnablesCommand(FilterSide.Main, false, false));
        Assert.Equal("CF00010000", Clarifier.EnablesCommand(FilterSide.Main, true, false));
        Assert.Equal("CF00001000", Clarifier.EnablesCommand(FilterSide.Main, false, true));
        Assert.Equal("CF10011000", Clarifier.EnablesCommand(FilterSide.Sub, true, true));
        Assert.Equal("CF001+0150", Clarifier.OffsetCommand(FilterSide.Main, 150));
        Assert.Equal("CF101-0020", Clarifier.OffsetCommand(FilterSide.Sub, -20));
        Assert.Equal("CF001+0000", Clarifier.OffsetCommand(FilterSide.Main, 0));
    }

    [Fact]
    public void ClampsAtTheLimits()
    {
        Assert.Equal("CF001+9995", Clarifier.OffsetCommand(FilterSide.Main, 9995));
        Assert.Equal("CF001+9999", Clarifier.OffsetCommand(FilterSide.Main, 9999));
        Assert.Equal("CF001-9999", Clarifier.OffsetCommand(FilterSide.Main, -9999));
        Assert.Equal("CF001+9999", Clarifier.OffsetCommand(FilterSide.Main, 10_000));
        Assert.Equal("CF001-9999", Clarifier.OffsetCommand(FilterSide.Main, -12_000));
        Assert.Equal(1234, Clarifier.Clamped(1234));
    }

    [Fact]
    public void ParsesTheRigsAnswers()
    {
        Assert.Equal((false, false), Clarifier.ParseEnables("CF00000000;", FilterSide.Main));
        Assert.Equal((true, false), Clarifier.ParseEnables("CF00010000;", FilterSide.Main));
        Assert.Equal((false, true), Clarifier.ParseEnables("CF10001000;\0", FilterSide.Sub));
        Assert.Equal(0, Clarifier.ParseOffset("CF001+0000;", FilterSide.Main));
        Assert.Equal(150, Clarifier.ParseOffset("CF001+0150;", FilterSide.Main));
        Assert.Equal(-20, Clarifier.ParseOffset("CF101-0020;", FilterSide.Sub));
        Assert.Equal(9990, Clarifier.ParseOffset("CF001+9990;", FilterSide.Main));
        Assert.Equal(-9990, Clarifier.ParseOffset("CF001-9990;", FilterSide.Main));
        Assert.Equal(new ClarifierState(0, false, false),
            Clarifier.ParseInformation("IF00000007050690+000000300000;", "IF"));
        Assert.Equal(new ClarifierState(0, false, false),
            Clarifier.ParseInformation("OI00001431075000+000000H10000;\0", "OI"));
        Assert.Equal(new ClarifierState(-9990, true, true),
            Clarifier.ParseInformation("IF00000014074000-999011200000;", "IF"));
    }

    [Theory]
    [InlineData("CF00000000;", 1)]
    [InlineData("CF001+0150;", 0)]
    [InlineData("CF0002000;", 0)]
    [InlineData("CF00020000;", 0)]
    [InlineData("?;", 0)]
    [InlineData("", 0)]
    public void RejectsMalformedEnables(string answer, int side) =>
        Assert.Null(Clarifier.ParseEnables(answer, (FilterSide)side));

    [Theory]
    [InlineData("CF001 0150;")]
    [InlineData("CF001+015;")]
    [InlineData("CF001+01500;")]
    [InlineData("CF001+01a0;")]
    [InlineData("CF101+0150;")]
    [InlineData("?;")]
    public void RejectsMalformedOffsets(string answer) => Assert.Null(Clarifier.ParseOffset(answer, FilterSide.Main));

    [Theory]
    [InlineData("OI00000007050690+000000300000;")]
    [InlineData("IF00000007050690+0000;")]
    [InlineData("IF00000007050690*000000300000;")]
    [InlineData("IF00000007050690+000020300000;")]
    public void RejectsMalformedInformation(string answer) => Assert.Null(Clarifier.ParseInformation(answer, "IF"));

    [Fact]
    public void TransmitOffsetsFollowTheTransmitter()
    {
        var main = new ClarifierState(500, false, true);
        var sub = new ClarifierState(-300, false, true);
        Assert.Equal(new[] { 500 }, Clarifier.TransmitOffsets(false, false, main, sub));
        // CLAR is MAIN's only: SUB's never counts; with TX:SUB, MAIN's TX
        // offset still does (strict side), and in split it moves "FB".
        Assert.Equal(new[] { 500 }, Clarifier.TransmitOffsets(false, true, main, sub));
        Assert.Equal(new[] { 500 }, Clarifier.TransmitOffsets(true, false, main, sub));
        Assert.Empty(Clarifier.TransmitOffsets(false, true, null, sub));
        Assert.Empty(Clarifier.TransmitOffsets(false, false, main with { TxOn = false }, sub));
        // RX CLAR on: "FA" reads the clarified RX frequency; the VFO is
        // below it (RX only), or the rig transmits on it (RX + TX).
        Assert.Equal(new[] { -500 }, Clarifier.TransmitOffsets(false, false, main with { RxOn = true, TxOn = false }, sub));
        Assert.Empty(Clarifier.TransmitOffsets(false, false, main with { RxOn = true }, sub));
        Assert.Equal(500, Clarifier.TransmitWarningHz(true, false, main, sub));
        Assert.Equal(0, Clarifier.TransmitWarningHz(true, false, main with { TxOn = false }, sub));
        Assert.Equal(0, Clarifier.TransmitWarningHz(false, true, main, sub));
    }

    [Fact]
    public void GateBlocksAClarifierOverTheBandEdge()
    {
        var signal = new TransmitSignal(14_345_000, RigMode.Usb);
        Assert.Null(TransmitGate.BlockReason(TransmitAction.PttOn, true, signal));
        Assert.NotNull(TransmitGate.BlockReason(TransmitAction.PttOn, true, signal with { ClarifierOffsetsHz = [9990] }));
        Assert.Null(TransmitGate.BlockReason(TransmitAction.PttOn, true, signal with { ClarifierOffsetsHz = [4000] }));
        Assert.NotNull(TransmitGate.BlockReason(TransmitAction.PttOn, true,
            new TransmitSignal(14_001_000, RigMode.Cw, ClarifierOffsetsHz: [-2000])));
        // RX CLAR −2000 alone on a read of 14.349: the VFO is 14.351.
        var rxOnly = Clarifier.TransmitOffsets(false, false, new ClarifierState(-2000, true, false), null);
        Assert.NotNull(TransmitGate.BlockReason(TransmitAction.PttOn, true,
            new TransmitSignal(14_349_000, RigMode.Cw, ClarifierOffsetsHz: rxOnly)));
    }

    [Fact]
    public void GateBlocksAClarifierOutsideThePrivileges()
    {
        var general = PrivilegePresets.ByRawValue("us.general")!.Profile;
        var signal = new TransmitSignal(14_226_000, RigMode.Usb);
        Assert.Null(TransmitGate.BlockReason(TransmitAction.PttOn, true, signal, general));
        Assert.NotNull(TransmitGate.BlockReason(TransmitAction.PttOn, true, signal with { ClarifierOffsetsHz = [-2000] }, general));
        Assert.Null(TransmitGate.BlockReason(TransmitAction.PttOn, true, signal with { ClarifierOffsetsHz = [1000] }, general));
    }

    [Fact]
    public void HubCommandsParse()
    {
        var offset = RigCommandWire.ParseInbound("""{"cmd":"set_clarifier_offset","value":{"side":1,"hz":-150}}""");
        Assert.Equal(new SetClarifierOffset(FilterSide.Sub, -150), offset.Command);
        var rx = RigCommandWire.ParseInbound("""{"cmd":"set_clarifier_rx","value":{"side":0,"on":true}}""");
        Assert.Equal(new SetClarifierRx(FilterSide.Main, true), rx.Command);
        var tx = RigCommandWire.ParseInbound("""{"cmd":"set_clarifier_tx","value":{"side":1,"on":false}}""");
        Assert.Equal(new SetClarifierTx(FilterSide.Sub, false), tx.Command);
    }
}
