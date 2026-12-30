using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// Both receivers' way to the speakers, shared by the Windows and Linux apps.
public class AudioMixTests
{
    private const int Rate = 44_100;

    private static ChannelPlayer Player(float volume = 1, bool muted = false, float squelch = float.MaxValue)
    {
        var player = new ChannelPlayer(volume, squelch, muted, squelchHangSeconds: 0);
        player.Configure(Rate);
        return player;
    }

    private static float[] Tone(double hz, int samples, float level = 0.4f) =>
        [.. Enumerable.Range(0, samples).Select(i => level * (float)Math.Sin(2 * Math.PI * hz * i / Rate))];

    /// How strong a tone is in one side of the stereo output, after the fade-in.
    private static double Level(float[] stereo, int side, double hz, int rate)
    {
        double re = 0, im = 0;
        var n = 0;
        for (var i = rate / 20; i < stereo.Length / 2; i++, n++)
        {
            re += stereo[i * 2 + side] * Math.Cos(2 * Math.PI * hz * i / rate);
            im += stereo[i * 2 + side] * Math.Sin(2 * Math.PI * hz * i / rate);
        }
        return 2 * Math.Sqrt(re * re + im * im) / n;
    }

    [Theory]
    [InlineData(48_000)]
    [InlineData(44_100)]
    public void BothReceiversPlayInTheMiddleAtTheOutputsRate(int outputRate)
    {
        var (main, sub) = (Player(), Player(volume: 0.5f));
        var mix = AudioMix.Create(main, sub, outputRate);
        Assert.Equal((outputRate, 2), (mix.WaveFormat.SampleRate, mix.WaveFormat.Channels));
        main.Push(Tone(1000, Rate * 4 / 10));
        sub.Push(Tone(1500, Rate * 4 / 10));

        var heard = new float[outputRate * 3 / 10 * 2];
        Assert.Equal(heard.Length, mix.Read(heard, 0, heard.Length));

        for (var side = 0; side < 2; side++)
        {
            Assert.Equal(0.4, Level(heard, side, 1000, outputRate), 0.01);
            Assert.Equal(0.2, Level(heard, side, 1500, outputRate), 0.01);
        }
    }

    [Fact]
    public void AMutedOrSquelchedReceiverIsSilentAndTheOtherPlays()
    {
        var (main, sub) = (Player(muted: true), Player());
        var mix = AudioMix.Create(main, sub, Rate);
        main.Push(Tone(1000, Rate * 4 / 10));
        sub.Push(Tone(1500, Rate * 4 / 10));
        var heard = new float[Rate * 3 / 10 * 2];
        mix.Read(heard, 0, heard.Length);
        Assert.Equal(0, Level(heard, 0, 1000, Rate), 0.005);
        Assert.Equal(0.4, Level(heard, 0, 1500, Rate), 0.01);

        var closed = Player(squelch: 0.015f);
        closed.Push(Tone(1000, Rate * 4 / 10));
        Assert.False(closed.IsSquelchOpen);
        closed.Push(new float[2048]);
        Assert.True(closed.IsSquelchOpen);
    }

    [Fact]
    public void WithNothingReceivedItStillFillsTheOutput()
    {
        var mix = AudioMix.Create(Player(), Player(), 48_000);
        var heard = new float[960];
        Array.Fill(heard, 1f);
        Assert.Equal(960, mix.Read(heard, 0, 960));
        Assert.All(heard, sample => Assert.Equal(0, sample));
    }
}
