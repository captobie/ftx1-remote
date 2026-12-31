using NAudio.Wave;

namespace FTX1RemoteWindows.Services.FreeDv;

/// Decoded speech waiting to be played: starts once a little has built up (it comes in
/// 120 ms pieces), and again after running dry. Mono, 16 kHz. Any thread.
public sealed class FreeDvSpeechQueue : ISampleProvider
{
    private const int PrimeSamples = RadeDecoder.SpeechSampleRate / 4;
    /// The output's clock isn't the input's: beyond this, drop back to the
    /// prime level rather than let the delay grow.
    private const int MaxSamples = RadeDecoder.SpeechSampleRate * 2;

    private readonly Lock _lock = new();
    private readonly Queue<float> _samples = new();
    private bool _primed;
    private float _volume = 1;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(RadeDecoder.SpeechSampleRate, 1);

    public float Volume
    {
        set
        {
            lock (_lock)
            {
                _volume = Math.Clamp(value, 0, 1);
            }
        }
    }

    public void Push(float[] speech)
    {
        lock (_lock)
        {
            foreach (var sample in speech)
            {
                _samples.Enqueue(sample);
            }
            if (_samples.Count > MaxSamples)
            {
                while (_samples.Count > PrimeSamples)
                {
                    _samples.Dequeue();
                }
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _samples.Clear();
            _primed = false;
        }
    }

    /// Always fills the whole request (silence where there's no speech),
    /// so the output keeps running between overs.
    public int Read(float[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            _primed |= _samples.Count >= PrimeSamples;
            for (var i = 0; i < count; i++)
            {
                _primed &= _samples.TryDequeue(out var sample);
                buffer[offset + i] = _primed ? sample * _volume : 0;
            }
        }
        return count;
    }
}
