using FTX1RemoteWindows.Services;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace FTX1Remote.Desktop.Audio;

/// The radio's audio with a recording over it, both on the one output: a sound card
/// opened directly takes only one program's audio. Read on the output's thread.
internal sealed class PlaybackMix(ISampleProvider radio, RecordingInput recording) : ISampleProvider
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
        return read;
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
