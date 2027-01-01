using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace FTX1RemoteWindows.Services;

/// Plays the SDR's sound (Core's KiwiPlayQueue) on the output device chosen in
/// Settings → Audio, or Windows' default.
public sealed class KiwiAudioPlayer(double sampleRate) : ISdrPlayer
{
    private readonly KiwiPlayQueue _queue = new(sampleRate, 0);
    private WasapiOut? _output;

    public float Volume { set => _queue.Volume = value; }

    public double BufferedSeconds => _queue.BufferedSeconds;

    public void Push(short[] samples) => _queue.Push(samples);

    /// Returns an error message on failure (no output device, in exclusive
    /// use, …) instead of throwing — no audio isn't a reason to drop the
    /// Kiwi session.
    public string? Start(string? outputDeviceId)
    {
        if (_output is not null)
        {
            return null;
        }
        if (outputDeviceId is null)
        {
            return Loc.S("audioPlayback.noAudioOutputDevice");
        }
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var device = enumerator.GetDevice(outputDeviceId);
            var mixRate = device.AudioClient.MixFormat.SampleRate;
            ISampleProvider chain = _queue;
            if (mixRate != _queue.WaveFormat.SampleRate)
            {
                chain = new WdlResamplingSampleProvider(chain, mixRate);
            }
            chain = new MonoToStereoSampleProvider(chain);
            var output = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: true, latency: 60);
            output.Init(chain);
            output.Play();
            _output = output;
            return null;
        }
        catch (Exception ex)
        {
            AppLog.Write($"kiwisdr: playback failed to start: {ex.Message}");
            return ex.Message;
        }
    }

    public void Stop()
    {
        var output = _output;
        _output = null;
        if (output is not null)
        {
            try
            {
                output.Stop();
            }
            catch
            {
                // Device already gone.
            }
            output.Dispose();
        }
        _queue.Clear();
    }

    public void Dispose() => Stop();
}
