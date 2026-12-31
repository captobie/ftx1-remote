using System.Text;
using FTX1RemoteWindows.Services.Digi;

namespace FTX1RemoteWindows.Tests;

/// Synthesized RTTY and PSK at 8 kHz, and what a decoder makes of such sound.
internal static class DigiSignal
{
    public static float[] Make(DigiMode mode, string text, double centerHz, bool upperSideband = true, RttySettings? rtty = null, float level = 0.3f)
    {
        var settings = rtty ?? new RttySettings();
        var tones = settings.Tones(centerHz, upperSideband);
        IDigiModulator modulator = mode == DigiMode.Rtty
            ? new RttyModulator(tones.MarkHz, tones.SpaceHz, settings.Baud, level)
            : new PskModulator(centerHz, mode.PskBaud(), level);
        var queue = new Queue<char>(text);
        var audio = new List<float>(new float[4000]);
        while (!modulator.IsFinished)
        {
            if (queue.Count == 0)
            {
                modulator.BeginTail();
            }
            audio.AddRange(modulator.Render(160, () => queue.Count > 0 ? queue.Dequeue() : '\0'));
        }
        audio.AddRange(new float[4000]);
        return [.. audio];
    }

    /// The same for a stream at another rate, a multiple of nothing in particular.
    public static float[] At(this float[] audio, int rate)
    {
        var samples = new float[(int)((long)audio.Length * rate / 8000)];
        for (var i = 0; i < samples.Length; i++)
        {
            var at = i * 8000.0 / rate;
            var before = (int)at;
            samples[i] = before + 1 < audio.Length ? (float)(audio[before] + (audio[before + 1] - audio[before]) * (at - before)) : 0;
        }
        return samples;
    }

    public static string Decode(DigiMode mode, float[] audio, double centerHz, bool upperSideband = true, RttySettings? rtty = null)
    {
        var settings = rtty ?? new RttySettings();
        var decoder = new DigiDecoder(mode, settings with { Reverse = settings.EffectiveReverse(upperSideband) }, centerHz, afc: true, squelch: 0.3f);
        var text = new StringBuilder();
        foreach (var chunk in audio.Chunk(2048))
        {
            text.Append(decoder.Process(chunk, 8000).Text);
        }
        return text.ToString();
    }

    public static float[] Samples(byte[] pcm) =>
        [.. Enumerable.Range(0, pcm.Length / 2).Select(i => BitConverter.ToInt16(pcm, i * 2) / 32768f)];
}
