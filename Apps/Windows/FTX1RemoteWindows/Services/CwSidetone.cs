using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace FTX1RemoteWindows.Services;

/// The live sidetone for a key interface that has none of its own (HaliKey) —
/// Swift's CWSidetone: an output that stays running, with an oscillator gated
/// by the keyer. The gate is read by the audio thread, so a key change is
/// heard within one buffer (unlike CwMonitor, which plays prepared messages).
/// SetRunning/Level on the UI thread; SetKey from any thread.
public sealed class CwSidetone
{
    private sealed class Tone(int rate, CwSidetone owner) : ISampleProvider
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

    private volatile bool _down;
    private volatile int _pitchHz = 700;
    private volatile float _level = 0.25f;
    private WasapiOut? _output;
    private MMDevice? _device;
    private string? _outputId;

    public void SetKey(bool down) => _down = down;

    public void SetPitch(int hz) => _pitchHz = hz;

    /// 0…1.
    public void SetLevel(double level) => _level = (float)Math.Clamp(level, 0, 1);

    /// Runs the output while wanted, so a key-down needs no start-up. Safe to
    /// call repeatedly: it restarts on a changed output device.
    public void SetRunning(bool running, string? outputId = null)
    {
        if (!running || outputId is null)
        {
            Stop();
            return;
        }
        if (outputId == _outputId && _output?.PlaybackState == PlaybackState.Playing)
        {
            return;
        }
        Stop();
        try
        {
            using (var enumerator = new MMDeviceEnumerator())
            {
                _device = enumerator.GetDevice(outputId);
            }
            var rate = _device.AudioClient.MixFormat.SampleRate;
            _output = new WasapiOut(_device, AudioClientShareMode.Shared, useEventSync: true, latency: 20);
            _output.Init(new Tone(rate, this));
            _output.Play();
            _outputId = outputId;
        }
        catch (Exception ex)
        {
            AppLog.Write($"cw-sidetone: couldn't start: {ex.Message}");
            Stop();
        }
    }

    private void Stop()
    {
        try
        {
            _output?.Stop();
        }
        catch
        {
        }
        _output?.Dispose();
        _output = null;
        _device?.Dispose();
        _device = null;
        _outputId = null;
    }
}
