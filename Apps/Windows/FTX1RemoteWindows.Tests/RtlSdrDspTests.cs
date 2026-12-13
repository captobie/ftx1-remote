using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The RTL-SDR's demodulators, spectrum and rtl_tcp framing — the Mac's
/// RTLSDRDSPTests, same cases.
public class RtlSdrDspTests
{
    private const double Rate = RtlSdrSession.SampleRate;

    /// IQ for a carrier at offsetHz from the centre, optionally FM/AM
    /// modulated by a tone, plus a little noise.
    private static (float[] I, float[] Q) Iq(double seconds, double offsetHz, float amplitude = 0.3f,
                                             double fmDeviationHz = 0, double amDepth = 0, double toneHz = 1_000,
                                             float noise = 0.001f, int seed = 1)
    {
        var count = (int)(seconds * Rate);
        var i = new float[count];
        var q = new float[count];
        var phase = 0.0;
        var random = new Random(seed);
        for (var n = 0; n < count; n++)
        {
            var t = n / Rate;
            var instantaneous = offsetHz + fmDeviationHz * Math.Sin(2 * Math.PI * toneHz * t);
            phase += 2 * Math.PI * instantaneous / Rate;
            var a = amplitude * (1 + amDepth * Math.Sin(2 * Math.PI * toneHz * t));
            i[n] = (float)(a * Math.Cos(phase)) + (float)((random.NextDouble() * 2 - 1) * noise);
            q[n] = (float)(a * Math.Sin(phase)) + (float)((random.NextDouble() * 2 - 1) * noise);
        }
        return (i, q);
    }

    /// Feeds IQ in 8192-sample blocks, as the session does.
    private static float[] Run(RtlChannelReceiver receiver, (float[] I, float[] Q) signal)
    {
        var output = new List<float>();
        for (var start = 0; start < signal.I.Length; start += 8_192)
        {
            var end = Math.Min(start + 8_192, signal.I.Length);
            output.AddRange(receiver.Process(signal.I[start..end], signal.Q[start..end]));
        }
        return [.. output];
    }

    /// The strongest frequency in the audio's last 4096 samples.
    private static double DominantHz(float[] samples)
    {
        const int n = 4_096;
        var tail = samples[^n..];
        var best = 0;
        var bestPower = 0.0;
        for (var bin = 4; bin < n / 2; bin++)
        {
            double re = 0, im = 0;
            for (var k = 0; k < n; k++)
            {
                var angle = 2 * Math.PI * bin * k / n;
                re += tail[k] * Math.Cos(angle);
                im -= tail[k] * Math.Sin(angle);
            }
            var power = re * re + im * im;
            if (power > bestPower)
            {
                bestPower = power;
                best = bin;
            }
        }
        return best * RtlChannelReceiver.AudioRate / n;
    }

    private static double Rms(IEnumerable<float> samples)
    {
        var list = samples.ToList();
        return Math.Sqrt(list.Sum(s => (double)s * s) / list.Count);
    }

    private static KiwiTuning Tuning(int dial, KiwiSdrMode mode) => KiwiTuning.Of(dial, mode);

    [Fact]
    public void UsbGivesTheToneAboveTheCarrier()
    {
        var receiver = new RtlChannelReceiver(Rate) { CentreHz = 145_000_000 };
        receiver.SetTuning(Tuning(145_200_000, KiwiSdrMode.Usb));
        var audio = Run(receiver, Iq(0.6, 201_200));
        Assert.InRange(audio.Length, 0.6 * RtlChannelReceiver.AudioRate - 400, 0.6 * RtlChannelReceiver.AudioRate + 400);
        Assert.InRange(DominantHz(audio), 1_190, 1_210);
        Assert.True(Rms(audio[^4_000..]) > 0.1);
    }

    [Fact]
    public void UsbRejectsTheOtherSideband()
    {
        var receiver = new RtlChannelReceiver(Rate) { CentreHz = 145_000_000 };
        receiver.SetTuning(Tuning(145_200_000, KiwiSdrMode.Usb));
        Run(receiver, Iq(0.4, 198_800));
        var below = receiver.TakePowerDbfs()!.Value;
        Run(receiver, Iq(0.4, 201_200));
        var above = receiver.TakePowerDbfs()!.Value;
        Assert.True(above - below > 40, $"{above} vs {below}");
    }

    [Fact]
    public void LsbGivesTheToneBelowTheCarrier()
    {
        var receiver = new RtlChannelReceiver(Rate) { CentreHz = 7_400_000 };
        receiver.SetTuning(Tuning(7_100_000, KiwiSdrMode.Lsb));
        var audio = Run(receiver, Iq(0.6, -300_000 - 800));
        Assert.InRange(DominantHz(audio), 790, 810);
    }

    [Fact]
    public void FmRecoversTheModulatingTone()
    {
        var receiver = new RtlChannelReceiver(Rate) { CentreHz = 146_000_000 };
        receiver.SetTuning(Tuning(146_040_000, KiwiSdrMode.Fm));
        var fm = Run(receiver, Iq(0.6, 40_000, fmDeviationHz: 3_000, toneHz: 1_000));
        Assert.InRange(DominantHz(fm), 990, 1_010);
        // 3 kHz of 5 kHz full deviation, ×0.5 headroom → peak ~0.3.
        Assert.InRange(Rms(fm[^4_000..]), 0.3 / Math.Sqrt(2) - 0.05, 0.3 / Math.Sqrt(2) + 0.05);
    }

    [Fact]
    public void AmRecoversTheModulatingTone()
    {
        var receiver = new RtlChannelReceiver(Rate) { CentreHz = 120_000_000 };
        receiver.SetTuning(Tuning(120_100_000, KiwiSdrMode.Am));
        var audio = Run(receiver, Iq(1.0, 100_000, amDepth: 0.6, toneHz: 700));
        Assert.InRange(DominantHz(audio), 690, 710);
    }

    [Fact]
    public void WfmRecoversTheModulatingTone()
    {
        var receiver = new RtlChannelReceiver(Rate) { CentreHz = 100_000_000 };
        receiver.SetTuning(new KiwiTuning(100_200_000, KiwiSdrMode.Wfm, -100_000, 100_000));
        var audio = Run(receiver, Iq(0.6, 200_000, fmDeviationHz: 50_000, toneHz: 1_000));
        Assert.InRange(audio.Length, 0.6 * RtlChannelReceiver.AudioRate - 400, 0.6 * RtlChannelReceiver.AudioRate + 400);
        Assert.InRange(DominantHz(audio), 990, 1_010);
        // 50 of 75 kHz, ×0.5, less ~1 dB of de-emphasis at 1 kHz.
        var expected = 0.33 * 0.89 / Math.Sqrt(2);
        Assert.InRange(Rms(audio[^4_000..]), expected - 0.05, expected + 0.05);
    }

    [Theory]
    [InlineData(KiwiSdrMode.Fm)]
    [InlineData(KiwiSdrMode.Wfm)]
    public void FmSquelchShutsOnNoiseAndOpensOnACarrier(KiwiSdrMode mode)
    {
        var receiver = new RtlChannelReceiver(Rate) { CentreHz = 146_000_000 };
        receiver.SetTuning(Tuning(146_040_000, mode));
        receiver.Squelch = 0.5;
        var noise = Run(receiver, Iq(0.5, 40_000, amplitude: 0, noise: 0.05f, seed: 2));
        Assert.False(receiver.SquelchOpen);
        Assert.Equal(0, Rms(noise[^4_000..]));
        var signal = Run(receiver, Iq(0.5, 40_000, amplitude: 0.3f, fmDeviationHz: 3_000, noise: 0.05f, seed: 3));
        Assert.True(receiver.SquelchOpen);
        Assert.True(Rms(signal[^4_000..]) > 0.01);
        // Off passes noise.
        receiver.Squelch = 0;
        var open = Run(receiver, Iq(0.3, 40_000, amplitude: 0, noise: 0.05f, seed: 4));
        Assert.True(Rms(open[^4_000..]) > 0.01);
    }

    [Fact]
    public void FollowSideAutoPicksTheReceiverInRange()
    {
        var rig = new RigSnapshot(14_074_000, null, false, false, SubFrequencyHz: 146_520_000);
        (long, long) rtl = (24_000_000, 1_766_000_000), kiwi = (0, 30_000_000);
        Assert.Equal(Models.FilterSide.Sub, SdrFollowSide.Auto.Resolved(rig, rtl.Item1, rtl.Item2));
        Assert.Equal(Models.FilterSide.Main, SdrFollowSide.Auto.Resolved(rig, kiwi.Item1, kiwi.Item2));
        Assert.Equal(Models.FilterSide.Main, SdrFollowSide.Main.Resolved(rig, rtl.Item1, rtl.Item2));
        Assert.Equal(Models.FilterSide.Sub, SdrFollowSide.Sub.Resolved(rig, kiwi.Item1, kiwi.Item2));
        // Both in range: MAIN.
        Assert.Equal(Models.FilterSide.Main, SdrFollowSide.Auto.Resolved(rig with { FrequencyHz = 145_000_000 }, rtl.Item1, rtl.Item2));
        // SUB not receiving: Auto falls back to MAIN, SUB gives nothing.
        var single = rig with { SingleReceive = true };
        Assert.Equal(Models.FilterSide.Main, SdrFollowSide.Auto.Resolved(single, rtl.Item1, rtl.Item2));
        Assert.Null(SdrFollowSide.Sub.Resolved(single, rtl.Item1, rtl.Item2));
        Assert.Null(SdrFollowSide.Sub.Resolved(rig with { SplitEnabled = true }, rtl.Item1, rtl.Item2));
    }

    [Fact]
    public void SpectrumPeakLandsOnTheSignalsBin()
    {
        var spectrum = new RtlSpectrum();
        spectrum.Configure(1_024);
        var signal = Iq(0.1, 100_000);
        var row = spectrum.Process(signal.I, signal.Q, 65_536);
        Assert.NotNull(row);
        Assert.Equal(1_024, row!.Length);
        var peak = Array.IndexOf(row, row.Max());
        // Bin 1 kHz wide, index 0 = −512 kHz: +100 kHz is bin 612.
        Assert.InRange(peak, 611, 613);
        var bytes = RtlSpectrum.Bytes(row, 0, 1_024);
        // 0.3 amplitude ≈ −10.5 dBFS → byte ≈ 244.
        Assert.InRange(bytes[612], 241, 247);
    }

    [Fact]
    public void RtlTcpHeaderAndCommands()
    {
        var header = RtlTcpProtocol.Header.TryParse([0x52, 0x54, 0x4C, 0x30, 0, 0, 0, 5, 0, 0, 0, 29]);
        Assert.Equal("R820T", header?.TunerName);
        Assert.Equal(29u, header?.GainCount);
        Assert.Null(RtlTcpProtocol.Header.TryParse([0x48, 0x54, 0x54, 0x50, 0, 0, 0, 5, 0, 0, 0, 29]));
        Assert.Equal([0x01, 0x08, 0xBB, 0xB7, 0xC0], RtlTcpProtocol.Build(RtlTcpProtocol.Command.Frequency, 146_520_000u));
        Assert.Equal([0x05, 0xFF, 0xFF, 0xFF, 0xFD], RtlTcpProtocol.Build(RtlTcpProtocol.Command.FrequencyCorrection, -3));
        Assert.Equal(29, RtlTcpProtocol.R820tGains.Length);
        Assert.Equal(1234, RtlTcpProtocol.Endpoint("raspberrypi")?.Port);
        Assert.Equal("pi", RtlTcpProtocol.Endpoint("rtl_tcp://pi:5555/")?.Host);
        Assert.Equal(5555, RtlTcpProtocol.Endpoint("pi:5555")?.Port);
        Assert.Null(RtlTcpProtocol.Endpoint("  "));
        Assert.True(RtlTcpProtocol.IsRtlHost(" RTL_TCP://pi"));
        Assert.False(RtlTcpProtocol.IsRtlHost("kiwi.local:8073"));
    }

    [Fact]
    public void RtlGeometryShowsOneCaptureAtMost()
    {
        var geometry = RtlSdrSession.Geometry;
        Assert.Equal(RtlSdrSession.SampleRate, geometry.SpanHz(geometry.ZoomMin));
        Assert.Equal(geometry.ZoomMin, geometry.ClampZoom(0));
        var zoom = geometry.ZoomMin;
        Assert.True(geometry.Hz(geometry.ClampStart(0, zoom)) >= 24_000_000);
        Assert.True(geometry.HzAtColumn(1_024, geometry.ClampStart(int.MaxValue / 4, zoom), zoom) <= 1_766_000_000);
        // The Kiwi's defaults are unchanged.
        var kiwi = new KiwiWaterfallGeometry();
        Assert.Equal(0, kiwi.ClampStart(-5, 3));
        Assert.Equal(0, kiwi.ClampZoom(-1));
    }
}
