using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace FTX1RemoteWindows.Services;

/// MAIN and SUB in one stereo stream at the output's rate, both in the middle.
/// Resampled here (WDL), so it doesn't depend on what the system would do.
public static class AudioMix
{
    /// Configure both players first: the mix takes their rate from them.
    public static ISampleProvider Create(ChannelPlayer main, ChannelPlayer sub, int outputRate)
    {
        var mixer = new MixingSampleProvider(main.WaveFormat) { ReadFully = true };
        mixer.AddMixerInput(main);
        mixer.AddMixerInput(sub);
        ISampleProvider chain = mixer;
        if (outputRate != main.WaveFormat.SampleRate)
        {
            chain = new WdlResamplingSampleProvider(chain, outputRate);
        }
        return new MonoToStereoSampleProvider(chain);
    }
}
