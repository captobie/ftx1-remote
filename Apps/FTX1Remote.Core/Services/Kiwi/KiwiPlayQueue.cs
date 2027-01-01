using NAudio.Wave;

namespace FTX1RemoteWindows.Services;

/// The SDR's sound between the network and an output (mono, ~11998.9 Hz from a Kiwi, no
/// squelch) — the Mac's AudioPlaybackEngine as MyKiwiSDR uses it. A small jitter buffer
/// primed to <see cref="TargetSeconds"/> (a Kiwi frame is ~43 ms and the link may cross
/// Tailscale); the model keeps the queue near that target with the Mac's
/// KiwiPlayoutAdjuster (drift splices, backlog discard, dry-queue pad). Any thread.
public sealed class KiwiPlayQueue : ISampleProvider
{
    public const double TargetSeconds = 0.25;
    /// A safety cap only: KiwiPlayoutAdjuster keeps the queue near the target
    /// (a backlog 0.3 s over is discarded before it gets here).
    public const double MaxBufferedSeconds = 2.0;
    /// Volume changes ramp over ~10 ms instead of stepping.
    private const float GainStepPerSample = 1f / 120f;

    private readonly object _lock = new();
    private readonly float[] _ring;
    private readonly int _targetSamples;
    private readonly int _maxSamples;
    private int _readIndex;
    private int _count;
    private bool _primed;
    private float _volume;
    private float _currentGain;

    public WaveFormat WaveFormat { get; }

    /// Underruns since the start (the buffer ran dry after being primed).
    public int Underruns { get; private set; }

    public KiwiPlayQueue(double sampleRate, float volume)
    {
        var rate = (int)Math.Round(sampleRate);
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, 1);
        _targetSamples = (int)(rate * TargetSeconds);
        _maxSamples = (int)(rate * MaxBufferedSeconds);
        _ring = new float[_maxSamples * 2];
        _volume = volume;
        _currentGain = volume;
    }

    public void Clear()
    {
        lock (_lock)
        {
            _count = 0;
            _readIndex = 0;
            _primed = false;
        }
    }

    /// 0…1; 0 is silent (mute).
    public float Volume
    {
        get { lock (_lock) { return _volume; } }
        set { lock (_lock) { _volume = value; } }
    }

    /// Seconds of audio queued ahead of the output.
    public double BufferedSeconds
    {
        get { lock (_lock) { return (double)_count / WaveFormat.SampleRate; } }
    }

    /// Queues one chunk (the Kiwi's Int16 samples).
    public void Push(short[] samples)
    {
        lock (_lock)
        {
            foreach (var sample in samples)
            {
                var write = (_readIndex + _count) % _ring.Length;
                _ring[write] = sample / 32768f;
                if (_count < _ring.Length)
                {
                    _count++;
                }
                else
                {
                    _readIndex = (_readIndex + 1) % _ring.Length;
                }
            }
            if (_count > _maxSamples)
            {
                // A stall released a burst: back to the target in one step.
                var drop = _count - _targetSamples;
                _readIndex = (_readIndex + drop) % _ring.Length;
                _count -= drop;
            }
            if (!_primed && _count >= _targetSamples)
            {
                _primed = true;
            }
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            for (var i = 0; i < count; i++)
            {
                if (_currentGain < _volume)
                {
                    _currentGain = Math.Min(_volume, _currentGain + GainStepPerSample);
                }
                else if (_currentGain > _volume)
                {
                    _currentGain = Math.Max(_volume, _currentGain - GainStepPerSample);
                }
                if (_primed && _count > 0)
                {
                    buffer[offset + i] = _ring[_readIndex] * _currentGain;
                    _readIndex = (_readIndex + 1) % _ring.Length;
                    _count--;
                }
                else
                {
                    buffer[offset + i] = 0;
                    if (_primed)
                    {
                        // Ran dry: refill to the target before resuming.
                        _primed = false;
                        Underruns++;
                    }
                }
            }
        }
        return count;
    }
}
