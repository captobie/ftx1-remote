using System.Diagnostics;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop.Audio;

/// Which microphones there are, for the window's list.
public interface IMicrophoneList
{
    /// Without the system default and the radio's own.
    IReadOnlyList<AudioDevice> Devices();
}

/// The computer's microphone through ALSA, open only while transmitting. As with
/// AlsaOutput, every call that can wait for the device is on a thread of its own.
/// <paramref name="deviceId"/> is read at each start; "" is the system default.
public sealed class AlsaMicrophone(Func<string> deviceId) : IMicrophone, IMicrophoneList
{
    private const int Rate = 48_000;
    private const uint LatencyMicroseconds = 80_000;
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CloseLimit = TimeSpan.FromMilliseconds(300);

    private Recorder? _recorder;

    public IReadOnlyList<AudioDevice> Devices()
    {
        try
        {
            var radio = RadioSoundCard.Find();
            return [.. Alsa.Devices()
                .Where(d => d.Records && d.Name.StartsWith("plughw:", StringComparison.Ordinal) && !RadioSoundCard.Is(d.Name, radio))
                .Select(d => new AudioDevice(d.Name, d.Description.Split('\n')[0]))];
        }
        catch (DllNotFoundException)
        {
            return [];
        }
    }

    public void Start(Action<float[], int> onSamples, Action<string> onFailed)
    {
        Stop();
        var device = deviceId();
        var radio = RadioSoundCard.Find();
        // Its received audio would go straight out again. The system default can be
        // that card where it is plugged in.
        if (device.Length == 0 ? radio.Count > 0 : RadioSoundCard.Is(device, radio))
        {
            throw new InvalidOperationException(Loc.S("voicePtt.micIsRigInput"));
        }
        _recorder = new Recorder(device.Length == 0 ? "default" : device, onSamples, onFailed);
        _recorder.Start();
    }

    public void Stop()
    {
        _recorder?.End();
        _recorder = null;
    }

    private sealed class Recorder(string name, Action<float[], int> onSamples, Action<string> onFailed)
    {
        private const int Frames = 960;   // 20 ms
        private Thread? _thread;
        private volatile bool _end;

        public void Start()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "microphone", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        public void End()
        {
            _end = true;
            _thread?.Join(CloseLimit);
        }

        private void Run()
        {
            string? why;
            try
            {
                why = OpenAndRecord();
            }
            catch (DllNotFoundException)
            {
                why = Loc.S("desktopAudio.noAlsa");
            }
            catch (Exception ex)
            {
                why = ex.Message;
            }
            if (!_end)
            {
                AppLog.Write($"microphone: {name}: {why}");
                onFailed(Loc.F("freeDvMic.couldntStart", why ?? ""));
            }
        }

        private string? OpenAndRecord()
        {
            var error = Alsa.Open(out var pcm, name, Alsa.Capture, Alsa.NonBlocking);
            if (error < 0)
            {
                return Alsa.Error(error);
            }
            try
            {
                error = Alsa.SetParameters(pcm, Alsa.FormatS16LittleEndian, Alsa.AccessInterleaved, 1, Rate, 1, LatencyMicroseconds);
                if (error >= 0)
                {
                    // Reading alone wouldn't start it.
                    error = Alsa.Start(pcm);
                }
                if (error < 0)
                {
                    return Alsa.Error(error);
                }
                AppLog.Write($"microphone: recording from {name}");
                return Record(pcm);
            }
            finally
            {
                Alsa.Drop(pcm);
                Alsa.Close(pcm);
            }
        }

        /// Until <see cref="End"/> (null), or why it can't go on.
        private string? Record(nint pcm)
        {
            var input = new short[Frames];
            var lastAudio = Stopwatch.GetTimestamp();
            while (!_end)
            {
                var read = (int)Alsa.Read(pcm, ref input[0], Frames);
                if (read > 0)
                {
                    lastAudio = Stopwatch.GetTimestamp();
                    var samples = new float[read];
                    for (var i = 0; i < read; i++)
                    {
                        samples[i] = input[i] / 32768f;
                    }
                    if (!_end)
                    {
                        onSamples(samples, Rate);
                    }
                    continue;
                }
                if (read is 0 or Alsa.TryAgain)
                {
                    if (Stopwatch.GetElapsedTime(lastAudio) > StallLimit)
                    {
                        return Loc.S("voicePtt.noSound");
                    }
                    // Its errors are reported by the next read.
                    Alsa.Wait(pcm, 20);
                    continue;
                }
                var error = Alsa.Recover(pcm, read, 1);
                if (error >= 0)
                {
                    error = Alsa.Start(pcm);
                }
                if (error < 0)
                {
                    return Alsa.Error(error);
                }
            }
            return null;
        }
    }
}
