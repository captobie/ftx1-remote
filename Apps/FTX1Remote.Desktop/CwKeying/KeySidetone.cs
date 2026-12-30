using FTX1Remote.Desktop.Audio;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.CwKey;

namespace FTX1Remote.Desktop.CwKeying;

/// The sidetone of a key without its own, on an output of its own: the receive
/// audio's has a longer buffer. SetRunning on the UI thread.
public sealed class KeySidetone : ICwSidetone, IDisposable
{
    private readonly IAudioOutput _output;
    private readonly Func<string> _device;
    private readonly CwTone _tone = new();
    /// The device it was started on, null once stopped.
    private volatile string? _running;

    /// device is the receive audio's choice.
    public KeySidetone(IAudioOutput output, Func<string> device)
    {
        _output = output;
        _device = device;
        _output.Stopped += why =>
        {
            AppLog.Write($"cw-sidetone: stopped: {why}");
            _running = null;
        };
    }

    public void SetKey(bool down) => _tone.SetKey(down);
    public void SetPitch(int hz) => _tone.PitchHz = hz;
    public void SetLevel(double level) => _tone.SetLevel(level);

    public void SetRunning(bool running)
    {
        var device = running ? Device() : null;
        if (device == _running)
        {
            return;
        }
        if (_running is not null)
        {
            _output.Stop();
            _running = null;
        }
        if (device is not null)
        {
            _running = device;
            if (_output.Start(device, _tone.At(_output.SampleRate)) is not null)
            {
                _running = null;
            }
        }
    }

    /// As the receive audio: the system default while the chosen output is unplugged,
    /// and nothing if that could be the radio's own sound card.
    private string? Device()
    {
        var device = _device();
        if (device.Length > 0 && _output.Devices().Any(d => d.Id == device))
        {
            return device;
        }
        return _output.RadioIsHere() ? null : IAudioOutput.SystemDefault;
    }

    public void Dispose() => _output.Dispose();
}
