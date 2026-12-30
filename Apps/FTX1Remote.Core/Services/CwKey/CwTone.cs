using NAudio.Wave;

namespace FTX1RemoteWindows.Services.CwKey;

/// The live sidetone's oscillator, gated by the key. The audio thread reads the gate,
/// so a key change is heard within one buffer.
public sealed class CwTone
{
    private volatile bool _down;
    private volatile int _pitchHz = 700;
    private volatile float _level = 0.25f;

    public void SetKey(bool down) => _down = down;

    public int PitchHz { set => _pitchHz = value; }

    /// 0…1.
    public void SetLevel(double level) => _level = (float)Math.Clamp(level, 0, 1);

    /// Endless stereo at this rate.
    public ISampleProvider At(int rate) => new Tone(rate, this);

    private sealed class Tone(int rate, CwTone owner) : ISampleProvider
    {
        private const double RampSeconds = 0.005;
        private double _phase;
        private float _envelope;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(rate, 2);

        public int Read(float[] buffer, int offset, int count)
        {
            var down = owner._down;
            var level = owner._level;
            var increment = 2 * Math.PI * owner._pitchHz / rate;
            var step = (float)(1 / (RampSeconds * rate));
            for (var i = 0; i + 1 < count; i += 2)
            {
                _envelope = down ? Math.Min(_envelope + step, 1) : Math.Max(_envelope - step, 0);
                // Raised-cosine edges, so elements don't click.
                var sample = _envelope == 0
                    ? 0f
                    : level * (float)((0.5 - 0.5 * Math.Cos(Math.PI * _envelope)) * Math.Sin(_phase));
                _phase = (_phase + increment) % (2 * Math.PI);
                buffer[offset + i] = sample;
                buffer[offset + i + 1] = sample;
            }
            return count;
        }
    }
}
