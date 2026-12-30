using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;
using NAudio.Wave;

namespace FTX1Remote.Desktop.Audio;

/// Plays through ALSA from a thread of its own. Never waits longer than
/// <see cref="StallLimit"/> for a device, so a sound server that hangs can't hold
/// up the window.
public sealed class AlsaOutput : IAudioOutput
{
    private const int Channels = 2;
    private const uint LatencyMicroseconds = 80_000;
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(2);

    private readonly object _lock = new();
    private Player? _player;

    public int SampleRate => 48_000;

    public bool IsRunning
    {
        get { lock (_lock) return _player is not null; }
    }

    public event Action<string>? Stopped;

    public IReadOnlyList<AudioDevice> Devices()
    {
        try
        {
            var radio = RadioSoundCard.Find();
            // "plughw" is the hardware with ALSA's conversions; the other names
            // lead to the same outputs.
            return [.. Alsa.Devices()
                .Where(d => d.Plays && d.Name.StartsWith("plughw:", StringComparison.Ordinal) && !IsRadio(d.Name, radio))
                .Select(d => new AudioDevice(d.Name, d.Description.Split('\n')[0]))];
        }
        catch (DllNotFoundException)
        {
            return [];
        }
    }

    public bool RadioIsHere() => RadioSoundCard.Find().Count > 0;

    private static bool IsRadio(string device, IReadOnlyList<string> cards) =>
        cards.Any(card => device.Contains($"CARD={card},", StringComparison.Ordinal) || device.EndsWith($"CARD={card}", StringComparison.Ordinal));

    public string? Start(string deviceId, ISampleProvider audio)
    {
        Stop();
        try
        {
            if (IsRadio(deviceId, RadioSoundCard.Find()))
            {
                return Loc.S("desktopAudio.thatIsTheRadio");
            }
            var name = deviceId.Length == 0 ? "default" : deviceId;
            var error = Alsa.Open(out var pcm, name, Alsa.Playback, Alsa.NonBlocking);
            if (error < 0)
            {
                AppLog.Write($"audio-output: can't open {name}: {Alsa.Error(error)}");
                return Alsa.Error(error);
            }
            error = Alsa.SetParameters(pcm, Alsa.FormatS16LittleEndian, Alsa.AccessInterleaved, Channels, (uint)SampleRate, 1, LatencyMicroseconds);
            if (error < 0)
            {
                Alsa.Close(pcm);
                AppLog.Write($"audio-output: {name} refused the format: {Alsa.Error(error)}");
                return Alsa.Error(error);
            }
            var player = new Player(this, pcm, audio);
            lock (_lock)
            {
                _player = player;
            }
            player.Start();
            AppLog.Write($"audio-output: playing on {name}");
            return null;
        }
        catch (DllNotFoundException)
        {
            return Loc.S("desktopAudio.noAlsa");
        }
    }

    public void Stop()
    {
        Player? player;
        lock (_lock)
        {
            player = _player;
            _player = null;
        }
        player?.End();
    }

    public void Dispose() => Stop();

    /// One playback, from open to close. Its thread alone touches the device.
    private sealed class Player(AlsaOutput owner, nint pcm, ISampleProvider audio)
    {
        private const int Frames = 480;   // 10 ms
        private Thread? _thread;
        private volatile bool _end;

        public void Start()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "audio output", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        public void End()
        {
            _end = true;
            _thread?.Join(StallLimit + TimeSpan.FromSeconds(1));
        }

        private void Run()
        {
            string? why = null;
            try
            {
                why = Play();
            }
            catch (Exception ex)
            {
                why = ex.Message;
            }
            Alsa.Drop(pcm);
            Alsa.Close(pcm);
            if (_end)
            {
                return;
            }
            lock (owner._lock)
            {
                if (owner._player != this)
                {
                    return;
                }
                owner._player = null;
            }
            AppLog.Write($"audio-output: stopped by itself: {why}");
            owner.Stopped?.Invoke(why ?? "");
        }

        /// Until <see cref="End"/> (null), or why it can't go on.
        private string? Play()
        {
            var samples = new float[Frames * Channels];
            var output = new short[Frames * Channels];
            while (!_end)
            {
                audio.Read(samples, 0, samples.Length);
                for (var i = 0; i < samples.Length; i++)
                {
                    output[i] = (short)(Math.Clamp(samples[i], -1f, 1f) * short.MaxValue);
                }
                var waited = 0;
                for (var done = 0; done < Frames && !_end;)
                {
                    var written = (int)Alsa.Write(pcm, in output[done * Channels], (nuint)(Frames - done));
                    if (written >= 0)
                    {
                        done += written;
                        waited = 0;
                        continue;
                    }
                    if (written == Alsa.TryAgain)
                    {
                        // 0: the time is up; 1: room again; below: an underrun or
                        // worse, which the next write reports.
                        if (Alsa.Wait(pcm, 100) == 0 && (waited += 100) >= StallLimit.TotalMilliseconds)
                        {
                            return "the device takes no audio";
                        }
                        continue;
                    }
                    var error = Alsa.Recover(pcm, written, 1);
                    if (error < 0)
                    {
                        return Alsa.Error(error);
                    }
                }
            }
            return null;
        }
    }
}
