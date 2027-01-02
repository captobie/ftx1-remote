using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.FreeDv;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1Remote.Desktop.Audio;

/// The radio's MAIN and SUB audio while connected: from the audio stream on the
/// radio's computer, or its sound card on this one, through each side's squelch, volume and mute, to the output.
/// Belongs to the UI thread; only <see cref="Route"/> runs on the network's.
public sealed class RigAudio : IDisposable
{
    /// The SQL sliders' range: they show this less the threshold, as in the other
    /// apps, so that further right is tighter.
    public const double SquelchRange = SquelchGate.Range;

    private static readonly TimeSpan RetryOutput = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan AskDefault = TimeSpan.FromSeconds(5);

    private readonly DesktopSettings _settings;
    private readonly AudioChannelSwapTracker _swap;
    private readonly IAudioOutput _output;
    private readonly int _port;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private IAudioSource? _source;
    private DateTime? _retryAt;
    /// By when the output should have started playing.
    private DateTime _playingBy;
    private string? _outputError;
    private string? _outputNote;
    /// The sound goes to the system default, which may turn out to lead nowhere.
    private bool _onDefault;
    private volatile bool _nowhere;
    private DateTime _askAt;
    private Task _asking = Task.CompletedTask;
    private volatile bool _swapped;
    private volatile bool _swaps = true;
    private readonly RecordingInput _recording = new();
    private readonly MonitorInput _monitor = new();
    private readonly SpeechInput _speech;
    private readonly SdrInput _sdr;
    private bool _silenced;
    private CwAudioChannel? _replaced;
    /// The SDRs that are heard instead of a side, by what plays them.
    private readonly HashSet<(string By, bool Sub)> _sdrHeard = [];

    public RigAudio(DesktopSettings settings, AudioChannelSwapTracker swap, IAudioOutput output, int port)
    {
        _settings = settings;
        _swap = swap;
        _output = output;
        _port = port;
        Main = NewPlayer(settings.MainAudio);
        Sub = NewPlayer(settings.SubAudio);
        _speech = new SpeechInput(output.SampleRate, () => _output.IsRunning ? null : _outputError);
        _sdr = new SdrInput(output.SampleRate);
        _swapped = swap.Swapped;
        swap.Changed += _ => _swapped = swap.Swapped;
        output.Stopped += why => Dispatcher.UIThread.Post(() => OutputStopped(why));
        _timer.Tick += (_, _) => Tick();
        _recording.Ended += () => Dispatcher.UIThread.Post(async () =>
        {
            await Task.Delay(200);   // what the device still holds
            if (!_recording.IsOpen)  // else the next one has begun
            {
                StopPlaying();
            }
        });
    }

    public ChannelPlayer Main { get; }
    public ChannelPlayer Sub { get; }

    /// The status or a level changed: about four times a second while it runs.
    public event Action? Changed;

    public bool IsRunning => _source is not null;

    /// Each chunk by side, before squelch and volume; for the scope and the recorder.
    /// On the network's thread.
    public Action<float[], float[], int>? Received { get; set; }

    private ChannelPlayer NewPlayer(ChannelAudio audio) =>
        new((float)audio.Volume, (float)audio.SquelchThreshold, audio.Muted, _settings.SquelchTailSeconds);

    /// Quiet while the computer's microphone is on.
    public bool IsSilenced
    {
        set
        {
            _silenced = _recording.IsSilenced = _speech.IsSilenced = _sdr.IsSilenced = value;
            ApplySilence();
        }
    }

    /// The side that is quiet because its decoded voice is played instead; its Mute
    /// button stays the operator's.
    public CwAudioChannel? Replaced
    {
        set
        {
            _replaced = value;
            ApplySilence();
        }
    }

    private void ApplySilence()
    {
        Main.IsSilenced = _silenced || _sdrHeard.Any(h => !h.Sub) || _replaced == CwAudioChannel.Main;
        Sub.IsSilenced = _silenced || _sdrHeard.Any(h => h.Sub) || _replaced == CwAudioChannel.Sub;
    }

    // The SDR, over the radio's audio or alone

    /// The side that is quiet because the SDR, which follows it, is heard instead.
    public void SetSdrHeard(string by, bool heard, bool sub)
    {
        if (!(heard ? _sdrHeard.Add((by, sub)) : _sdrHeard.Remove((by, sub))))
        {
            return;
        }
        ApplySilence();
        Changed?.Invoke();
    }

    public ISdrPlayer StartSdr(double sampleRate)
    {
        var queue = new KiwiPlayQueue(sampleRate, 0);
        _sdr.Open(queue);
        if (!_timer.IsEnabled)
        {
            StartOutput();
            _timer.Start();
        }
        return new SdrPlayer(this, queue);
    }

    private void StopSdr(KiwiPlayQueue queue)
    {
        if (_sdr.Close(queue) && !IsNeeded)
        {
            StopOutput();
        }
    }

    private sealed class SdrPlayer(RigAudio audio, KiwiPlayQueue queue) : ISdrPlayer
    {
        public float Volume { set => queue.Volume = value; }
        public double BufferedSeconds => queue.BufferedSeconds;
        public void Push(short[] samples) => queue.Push(samples);
        public void Dispose() => audio.StopSdr(queue);
    }

    /// Something is to be heard, so the output has to run.
    private bool IsNeeded => _source is not null || PlayingPath is not null || _sdr.IsOpen;

    /// Why nothing can be heard, if so.
    public string? OutputProblem => _outputError ?? (_nowhere && _onDefault ? Loc.S("desktopAudio.nowhere") : null);

    /// FreeDV's decoded voice, over the radio's audio.
    public IFreeDvSpeechOutput Speech => _speech;

    /// Takes over what the settings say now.
    public void ApplySettings()
    {
        foreach (var (player, audio) in new[] { (Main, _settings.MainAudio), (Sub, _settings.SubAudio) })
        {
            player.Volume = (float)audio.Volume;
            player.SquelchThreshold = (float)audio.SquelchThreshold;
            player.IsMuted = audio.Muted;
            player.SquelchHangSeconds = _settings.SquelchTailSeconds;
        }
    }

    /// From another computer.
    public void Start(string host) => Start(samples => new RemoteAudioStreamClient(host, samples, _port));

    /// The source has to have the stream's rate. <paramref name="swaps"/>: left and right
    /// are the receivers', MAIN and SUB otherwise.
    public void Start(Func<Action<float[], float[]>, IAudioSource> open, bool swaps = true)
    {
        if (_source is not null)
        {
            return;
        }
        _swaps = swaps;
        _source = open(Route);
        StartOutput();
        _source.Start();
        _timer.Start();
        Changed?.Invoke();
    }

    public async Task StopAsync()
    {
        if (_source is not { } source)
        {
            return;
        }
        _source = null;
        if (!IsNeeded)
        {
            StopOutput();
        }
        Changed?.Invoke();
        await source.StopAsync();
    }

    private void StopOutput()
    {
        _timer.Stop();
        _retryAt = null;
        _outputError = _outputNote = null;
        _output.Stop();
    }

    /// The CW monitor, over the radio's audio: what the radio's keyer sends from now
    /// on; null: it was stopped.
    public void PlayKeying(CwKeyingChunk? chunk) =>
        _monitor.Play(chunk is null || !_output.IsRunning ? [] : CwMonitorTone.Render(chunk, _output.SampleRate));

    // A recording, over the radio's audio or alone

    public string? PlayingPath { get; private set; }

    /// It started or ended; with why, if it couldn't go on.
    public event Action<string?>? PlayingChanged;

    /// Null, or why not. That the output refuses may only come out later
    /// (<see cref="PlayingChanged"/>).
    public string? Play(string path)
    {
        try
        {
            _recording.Open(path, _output.SampleRate);
        }
        catch (Exception ex)
        {
            AppLog.Write($"recordings: can't play {path}: {ex.Message}");
            return ex.Message;
        }
        PlayingPath = path;
        PlayingChanged?.Invoke(null);
        if (!_timer.IsEnabled)
        {
            StartOutput();
            if (PlayingPath is not null)
            {
                _timer.Start();
            }
        }
        else if (!_output.IsRunning && _outputError is { } why)
        {
            StopPlaying(why);
        }
        return null;
    }

    public void StopPlaying(string? why = null)
    {
        if (PlayingPath is null)
        {
            return;
        }
        PlayingPath = null;
        _recording.Close();
        if (!IsNeeded)
        {
            StopOutput();
        }
        PlayingChanged?.Invoke(why);
    }

    /// The output device chosen in the window changed.
    public void RestartOutput()
    {
        if (IsNeeded)
        {
            _outputError = null;
            StartOutput();
            Changed?.Invoke();
        }
    }

    public IReadOnlyList<AudioDevice> OutputDevices() => _output.Devices();

    private void StartOutput()
    {
        _output.Stop();
        _retryAt = null;
        _outputNote = null;
        var hold = _source?.HoldSeconds ?? ChannelPlayer.DefaultHoldSeconds;
        Main.Configure(RemoteAudioStreamClient.StreamSampleRate, hold);
        Sub.Configure(RemoteAudioStreamClient.StreamSampleRate, hold);
        var device = _settings.OutputDevice;
        if (device.Length > 0 && _output.Devices().All(d => d.Id != device))
        {
            device = IAudioOutput.SystemDefault;
            _outputNote = Loc.F("desktopAudio.xIsntConnected", _settings.OutputDeviceName);
        }
        if (device.Length == 0 && _output.RadioIsHere())
        {
            _outputNote = null;
            _outputError = Loc.S("desktopAudio.chooseAnOutput");
        }
        else
        {
            _onDefault = device.Length == 0;
            // A failure before this try stays on screen until it plays.
            _playingBy = DateTime.UtcNow + RetryOutput;
            if (_output.Start(device, new PlaybackMix(AudioMix.Create(Main, Sub, _output.SampleRate), _recording, _monitor, _speech, _sdr)) is not { } refused)
            {
                return;
            }
            _outputError = refused;
        }
        _retryAt = DateTime.UtcNow + RetryOutput;
        StopPlaying(_outputError);
    }

    private void OutputStopped(string why)
    {
        if (!IsNeeded || _output.IsRunning)
        {
            return;
        }
        _outputError = why.Length > 0 ? why : Loc.S("audioPlayback.outputDeviceStoppedRetrying");
        _retryAt = DateTime.UtcNow + RetryOutput;
        StopPlaying(_outputError);
        Changed?.Invoke();
    }

    private void Tick()
    {
        if (_retryAt is { } at && DateTime.UtcNow >= at)
        {
            StartOutput();
        }
        else if (_output.IsRunning)
        {
            _outputError = null;
            AskAboutDefault();
        }
        else if (_retryAt is null && DateTime.UtcNow >= _playingBy)
        {
            // Still opening. Not tried again until it gives up: a second try
            // would only get stuck behind it.
            _outputError ??= Loc.S("desktopAudio.notResponding");
            StopPlaying(_outputError);
        }
        Changed?.Invoke();
    }

    /// Only said: the sound server moves the sound itself once there is an output.
    private void AskAboutDefault()
    {
        if (!_onDefault)
        {
            _nowhere = false;
        }
        else if (_asking.IsCompleted && DateTime.UtcNow >= _askAt)
        {
            _askAt = DateTime.UtcNow + AskDefault;
            _asking = Task.Run(() =>
            {
                var nowhere = _output.DefaultIsDummy();
                if (nowhere != _nowhere)
                {
                    AppLog.Write(nowhere ? "audio-output: the default leads nowhere (dummy output)" : "audio-output: the default is a real output again");
                }
                _nowhere = nowhere;
            });
        }
    }

    private void Route(float[] left, float[] right)
    {
        // The channels stay with the receivers when MAIN and SUB are swapped.
        var (main, sub) = _swapped && _swaps ? (right, left) : (left, right);
        Main.Push(main);
        Sub.Push(sub);
        Received?.Invoke(main, sub, RemoteAudioStreamClient.StreamSampleRate);
    }

    public bool IsStreaming => _source?.GetStatus().Phase == AudioLinkPhase.Streaming;

    /// What to say about it, and whether all is well.
    public (string Text, bool Good) Describe()
    {
        if (_source?.GetStatus() is not { } status)
        {
            return ("", true);
        }
        var (text, good) = status.Phase switch
        {
            AudioLinkPhase.Streaming => (Loc.S("mainWindow.streaming"), true),
            AudioLinkPhase.Unreachable => (Loc.F("mainWindow.cantReachThePis", status.Detail), false),
            AudioLinkPhase.DeviceUnavailable => (status.Detail ?? "", false),
            AudioLinkPhase.WaitingForStream when _source is HubAudioSource => (Loc.S("hubClient.noAudio"), false),
            _ when _source is not RemoteAudioStreamClient => ("", true),   // about to open
            AudioLinkPhase.WaitingForStream => (Loc.S("mainWindow.connectedNoAudioAnother"), false),
            _ => (Loc.S("mainWindow.connectingTo8532"), false),
        };
        if (OutputProblem is { } problem)
        {
            return (text + Loc.F("mainWindow.noAudioOutputX", problem), false);
        }
        return (_outputNote is null ? text : $"{text} · {_outputNote}", good);
    }

    public void Dispose()
    {
        _timer.Stop();
        _output.Dispose();
        _recording.Close();
    }
}
