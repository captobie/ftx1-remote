namespace FTX1RemoteWindows.Services;

/// The CW monitor's sound: what the rig's keyer sends, synthesized here at its speed
/// and pitch (<see cref="CwSender.Keying"/>).
public static class CwMonitorTone
{
    /// The rig's default pitch, used until "KP" has been read.
    private const int DefaultPitchHz = 700;
    private const float Level = 0.25f;
    /// Rise/fall time, so elements don't click.
    private const double RampSeconds = 0.005;

    /// The chunk as a tone keyed on and off, with raised-cosine edges.
    public static float[] Render(CwKeyingChunk chunk, int rate)
    {
        var samplesPerUnit = (int)(1.2 / Math.Max(chunk.Wpm, 4) * rate);
        var runs = CwText.Keying(chunk.Text);
        var samples = new float[runs.Sum(run => run.Units) * samplesPerUnit];
        var step = 2 * Math.PI * (chunk.PitchHz ?? DefaultPitchHz) / rate;
        var ramp = Math.Max((int)(RampSeconds * rate), 1);
        var position = 0;
        foreach (var (down, units) in runs)
        {
            var length = units * samplesPerUnit;
            if (down)
            {
                var rampLength = Math.Min(ramp, length / 2);
                for (var index = 0; index < length; index++)
                {
                    var gain = Level;
                    if (index < rampLength)
                    {
                        gain *= (float)(0.5 - 0.5 * Math.Cos(Math.PI * index / rampLength));
                    }
                    else if (index >= length - rampLength)
                    {
                        gain *= (float)(0.5 - 0.5 * Math.Cos(Math.PI * (length - index) / rampLength));
                    }
                    samples[position + index] = gain * (float)Math.Sin(step * (position + index));
                }
            }
            position += length;
        }
        return samples;
    }
}
