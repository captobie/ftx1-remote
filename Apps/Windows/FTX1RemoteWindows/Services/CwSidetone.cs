using NAudio.CoreAudioApi;
using NAudio.Wave;
using FTX1RemoteWindows.Services.CwKey;

namespace FTX1RemoteWindows.Services;

/// The live sidetone for a key interface that has none of its own (HaliKey) —
/// Swift's CWSidetone: an output that stays running, with an oscillator gated
/// by the keyer. The gate is read by the audio thread, so a key change is
/// heard within one buffer (unlike CwMonitor, which plays prepared messages).
/// SetRunning/Level on the UI thread; SetKey from any thread.
public sealed class CwSidetone(Func<string?> outputDevice) : ICwSidetone
{
    private readonly CwTone _tone = new();
    private WasapiOut? _output;
    private MMDevice? _device;
    private string? _outputId;

    public void SetKey(bool down) => _tone.SetKey(down);

    public void SetPitch(int hz) => _tone.PitchHz = hz;

    /// 0…1.
    public void SetLevel(double level) => _tone.SetLevel(level);

    /// Runs the output while wanted, so a key-down needs no start-up. Safe to
    /// call repeatedly: it restarts on a changed output device.
    /// No output device (outputDevice null) = no sidetone.
    public void SetRunning(bool running)
    {
        var outputId = running ? outputDevice() : null;
        if (outputId is null)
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
            _output.Init(_tone.At(rate));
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
