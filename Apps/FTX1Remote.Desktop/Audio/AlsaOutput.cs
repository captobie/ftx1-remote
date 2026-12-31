using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;
using NAudio.Wave;

namespace FTX1Remote.Desktop.Audio;

/// Plays through ALSA. Every call that can wait for the device, opening and closing
/// too, is on the playback's own thread, so a sound server that hangs can't hold up
/// the window.
/// <paramref name="forRadio"/>: plays into the radio, which is refused otherwise.
public sealed class AlsaOutput(uint latencyMicroseconds = 80_000, bool forRadio = false) : IAudioOutput
{
    private const int Channels = 2;
    private readonly uint _latency = latencyMicroseconds;
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(2);
    /// Long enough for a working device to close, so it can be opened again.
    private static readonly TimeSpan CloseLimit = TimeSpan.FromMilliseconds(300);

    private readonly object _lock = new();
    private Player? _player;

    public int SampleRate => 48_000;

    public bool IsRunning
    {
        get { lock (_lock) return _player is { Playing: true }; }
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
                .Where(d => d.Plays && d.Name.StartsWith("plughw:", StringComparison.Ordinal) && !RadioSoundCard.Is(d.Name, radio))
                .Select(d => new AudioDevice(d.Name, d.Description.Split('\n')[0]))];
        }
        catch (DllNotFoundException)
        {
            return [];
        }
    }

    public bool RadioIsHere() => RadioSoundCard.Find().Count > 0;

    public bool DefaultIsDummy() => SoundServer.DefaultIsDummy();

    public string? Start(string deviceId, ISampleProvider audio)
    {
        Stop();
        try
        {
            if (!forRadio && RadioSoundCard.Is(deviceId, RadioSoundCard.Find()))
            {
                return Loc.S("desktopAudio.thatIsTheRadio");
            }
        }
        catch (IOException)
        {
            // The card went away while it was looked at: opening it will say so.
        }
        var player = new Player(this, deviceId.Length == 0 ? "default" : deviceId, audio);
        lock (_lock)
        {
            _player = player;
        }
        player.Start();
        return null;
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
    private sealed class Player(AlsaOutput owner, string name, ISampleProvider audio)
    {
        private readonly int Frames = (int)Math.Min(480, owner._latency * 48 / 1000 / 4);   // at most 10 ms
        private Thread? _thread;
        private volatile bool _end;
        private volatile bool _playing;

        public bool Playing => _playing;

        public void Start()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "audio output", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        public void End()
        {
            _end = true;
            _thread?.Join(CloseLimit);
        }

        private void Run()
        {
            string? why = null;
            try
            {
                why = OpenAndPlay();
            }
            catch (DllNotFoundException)
            {
                why = Loc.S("desktopAudio.noAlsa");
            }
            catch (Exception ex)
            {
                why = ex.Message;
            }
            _playing = false;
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
            AppLog.Write($"audio-output: {name}: {why}");
            owner.Stopped?.Invoke(why ?? "");
        }

        private string? OpenAndPlay()
        {
            var error = Alsa.Open(out var pcm, name, Alsa.Playback, Alsa.NonBlocking);
            if (error < 0)
            {
                return Alsa.Error(error);
            }
            try
            {
                error = Alsa.SetParameters(pcm, Alsa.FormatS16LittleEndian, Alsa.AccessInterleaved, Channels, (uint)owner.SampleRate, 1, owner._latency);
                if (error < 0)
                {
                    return Alsa.Error(error);
                }
                if (!_end)
                {
                    _playing = true;
                    AppLog.Write($"audio-output: playing on {name}");
                }
                return Play(pcm);
            }
            finally
            {
                Alsa.Drop(pcm);
                Alsa.Close(pcm);
            }
        }

        /// Until <see cref="End"/> (null), or why it can't go on.
        private string? Play(nint pcm)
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
