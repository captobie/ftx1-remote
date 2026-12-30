using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

public sealed class ScopeProcessorTests
{
    private const int Rate = 44_100;
    private readonly List<ScopeFrame> _frames = [];
    private readonly List<float[]> _sub = [];
    private readonly ScopeProcessor _scope;

    public ScopeProcessorTests() => _scope = new ScopeProcessor(_frames.Add, _sub.Add);

    private static float[] Tone(double hz) =>
        [.. Enumerable.Range(0, ScopeProcessor.FftSize).Select(i => (float)(0.3 * Math.Sin(2 * Math.PI * hz * i / Rate)))];

    private static double PeakHz(float[] bins) => Array.IndexOf(bins, bins.Max()) * 4000.0 / bins.Length;

    [Fact]
    public void AToneShowsAtItsFrequencyInTheWaterfallAndTheSpectrum()
    {
        _scope.DisplayEnabled = true;
        _scope.Process(Tone(1000), Tone(2500), Rate);
        var frame = Assert.Single(_frames);
        Assert.Equal(ScopeProcessor.BinCount, frame.WaterfallRow.Length);
        Assert.InRange(PeakHz(frame.WaterfallRow), 950, 1050);
        Assert.InRange(PeakHz(frame.Spectrum), 950, 1050);
        Assert.All(frame.Oscilloscope, v => Assert.InRange(v, -1f, 1f));
        Assert.True(frame.Oscilloscope.Max() > 0.3);
        Assert.Empty(_sub);

        _scope.SubSpectrumEnabled = true;
        _scope.Process(Tone(1000), Tone(2500), Rate);
        Assert.InRange(PeakHz(Assert.Single(_sub)), 2450, 2550);
    }

    [Fact]
    public void OffDoesNothing()
    {
        _scope.DisplayEnabled = false;
        _scope.Process(Tone(1000), Tone(2500), Rate);
        Assert.Empty(_frames);
        Assert.Empty(_sub);
    }

    [Fact]
    public void ThePaletteRunsFromBlackToRed()
    {
        Assert.Equal(0xFF000000, WaterfallPalette.Packed(0));
        Assert.Equal(0xFFFF2800, WaterfallPalette.Packed(255));
        Assert.Equal((0, 255), (WaterfallPalette.Index(-1), WaterfallPalette.Index(2)));
    }
}
