using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.FreeDv;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace FTX1Remote.Desktop.Audio;

/// The radio's audio with a recording, the CW monitor, decoded speech and the SDR over it, all on the one output: a sound card
/// opened directly takes only one program's audio. Read on the output's thread.
internal sealed class PlaybackMix(ISampleProvider radio, RecordingInput recording, MonitorInput monitor, SpeechInput speech, SdrInput sdr) : ISampleProvider
{
    private float[] _extra = [];

    public WaveFormat WaveFormat => radio.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        var read = radio.Read(buffer, offset, count);
        if (_extra.Length < read)
        {
            _extra = new float[read];
        }
        var got = recording.Read(_extra, read);
        for (var i = 0; i < got; i++)
        {
            buffer[offset + i] += _extra[i];
        }
        monitor.AddTo(buffer.AsSpan(offset, read));
        speech.AddTo(buffer.AsSpan(offset, read));
        sdr.AddTo(buffer.AsSpan(offset, read));
        return read;
    }
}

/// FreeDV's decoded voice, if any. Pushed on the UI thread, read on the output's.
internal sealed class SpeechInput : IFreeDvSpeechOutput
{
    private readonly FreeDvSpeechQueue _queue = new();
    private readonly WdlResamplingSampleProvider _resampled;
    private readonly Func<string?> _problem;
    private float[] _mono = [];
    private volatile bool _silenced;

    /// <paramref name="problem"/>: why the output isn't playing.
    public SpeechInput(int outputRate, Func<string?> problem) =>
        (_resampled, _problem) = (new WdlResamplingSampleProvider(_queue, outputRate), problem);

    public string? Problem => _problem();

    public float Volume
    {
        set => _queue.Volume = value;
    }

    /// Goes on, but quietly.
    public bool IsSilenced
    {
        set => _silenced = value;
    }

    public void Push(float[] speech) => _queue.Push(speech);

    public void AddTo(Span<float> stereo)
    {
        var count = stereo.Length / 2;
        if (_mono.Length < count)
        {
            _mono = new float[count];
        }
        var got = _resampled.Read(_mono, 0, count);
        for (var i = 0; i < got && !_silenced; i++)
        {
            stereo[i * 2] += _mono[i];
            stereo[i * 2 + 1] += _mono[i];
        }
    }

    /// The window that filled it closed; the next one goes on with it.
    public void Dispose() => _queue.Clear();
}

/// The SDR's sound, if one is connected. Filled on the UI thread, read on the output's.
internal sealed class SdrInput(int outputRate)
{
    private readonly Lock _lock = new();
    private KiwiPlayQueue? _queue;
    private ISampleProvider? _resampled;
    private float[] _mono = [];
    private volatile bool _silenced;

    public bool IsOpen
    {
        get { lock (_lock) return _queue is not null; }
    }

    /// Goes on, but quietly.
    public bool IsSilenced
    {
        set => _silenced = value;
    }

    public void Open(KiwiPlayQueue queue)
    {
        lock (_lock)
        {
            (_queue, _resampled) = (queue, new WdlResamplingSampleProvider(queue, outputRate));
        }
    }

    /// False: another one has taken its place.
    public bool Close(KiwiPlayQueue queue)
    {
        lock (_lock)
        {
            if (_queue != queue)
            {
                return false;
            }
            (_queue, _resampled) = (null, null);
            return true;
        }
    }

    public void AddTo(Span<float> stereo)
    {
        lock (_lock)
        {
            if (_resampled is null)
            {
                return;
            }
            var count = stereo.Length / 2;
            if (_mono.Length < count)
            {
                _mono = new float[count];
            }
            var got = _resampled.Read(_mono, 0, count);
            for (var i = 0; i < got && !_silenced; i++)
            {
                stereo[i * 2] += _mono[i];
                stereo[i * 2 + 1] += _mono[i];
            }
        }
    }
}

/// The CW monitor's tone, if any. Any thread.
internal sealed class MonitorInput
{
    private readonly Lock _lock = new();
    private float[] _tone = [];
    private int _at;

    /// Mono, at the output's rate, instead of the one before; empty for silence.
    public void Play(float[] tone)
    {
        lock (_lock)
        {
            (_tone, _at) = (tone, 0);
        }
    }

    public void AddTo(Span<float> stereo)
    {
        lock (_lock)
        {
            for (var i = 0; i + 1 < stereo.Length && _at < _tone.Length; i += 2, _at++)
            {
                stereo[i] += _tone[_at];
                stereo[i + 1] += _tone[_at];
            }
        }
    }
}

/// The recording being played, if any. Any thread.
internal sealed class RecordingInput
{
    private readonly object _lock = new();
    private WaveFileReader? _file;
    private ISampleProvider? _samples;
    private bool _silenced;

    /// The file played to its end or couldn't be read any further. On the output's thread.
    public event Action? Ended;

    /// Goes on, but quietly.
    public bool IsSilenced
    {
        set { lock (_lock) _silenced = value; }
    }

    public bool IsOpen
    {
        get { lock (_lock) return _file is not null; }
    }

    /// Throws what opening and reading a file may.
    public void Open(string path, int outputRate)
    {
        var file = new WaveFileReader(path);
        try
        {
            var samples = file.ToSampleProvider();
            samples = samples.WaveFormat.Channels switch
            {
                1 => new MonoToStereoSampleProvider(samples),
                2 => samples,
                var other => throw new NotSupportedException(FTX1RemoteWindows.Loc.F("recordingPlayer.xChannelFilesArent", other)),
            };
            if (samples.WaveFormat.SampleRate != outputRate)
            {
                samples = new WdlResamplingSampleProvider(samples, outputRate);
            }
            lock (_lock)
            {
                CloseFile();
                (_file, _samples) = (file, samples);
            }
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public void Close()
    {
        lock (_lock)
        {
            CloseFile();
        }
    }

    private void CloseFile()
    {
        _file?.Dispose();
        (_file, _samples) = (null, null);
    }

    public int Read(float[] buffer, int count)
    {
        int got;
        lock (_lock)
        {
            if (_samples is null)
            {
                return 0;
            }
            try
            {
                got = _samples.Read(buffer, 0, count);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                AppLog.Write($"recordings: stopped playing: {ex.Message}");
                got = 0;
            }
            if (got > 0)
            {
                if (_silenced)
                {
                    Array.Clear(buffer, 0, got);
                }
                return got;
            }
            CloseFile();
        }
        Ended?.Invoke();
        return 0;
    }
}
