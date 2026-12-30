using System.Diagnostics;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace FTX1Remote.Desktop.Audio;

/// The sound card inside a radio on this computer's USB.
internal static class LocalRadioAudio
{
    /// Null when none is plugged in.
    public static string? Device() => RadioSoundCard.Find() is [var card, ..] ? $"plughw:CARD={card},DEV=0" : null;
}

/// Local mode's receive audio: MAIN on the left and SUB on the right, from the radio's
/// own sound card, in the chunks the network's stream would bring. Looks for the card
/// again for as long as it isn't there.
public sealed class LocalRadioInput(Action<float[], float[]> onSamples, Func<string?>? device = null) : IAudioSource
{
    private const int Frames = 2048;
    private const uint LatencyMicroseconds = 100_000;
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(3);

    private readonly Func<string?> _device = device ?? LocalRadioAudio.Device;
    private readonly ManualResetEventSlim _end = new();
    private readonly object _lock = new();
    private Thread? _thread;
    private AudioLinkStatus _status = new(AudioLinkPhase.Stopped, null, 0, 0);

    public int SampleRate => RemoteAudioStreamClient.StreamSampleRate;
    public bool HasSubChannel => true;

    public AudioLinkStatus GetStatus()
    {
        lock (_lock) return _status;
    }

    private void Report(AudioLinkPhase phase, string? detail = null)
    {
        lock (_lock) _status = new(phase, detail, 0, 0);
    }

    public void Start()
    {
        if (_thread is null)
        {
            Report(AudioLinkPhase.Connecting);
            _thread = new Thread(Run) { IsBackground = true, Name = "radio audio input", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }
    }

    public Task StopAsync()
    {
        _end.Set();
        return Task.Run(() => _thread?.Join(1000));
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private void Run()
    {
        string? logged = null;
        while (!_end.IsSet)
        {
            string? why;
            try
            {
                why = _device() is { } found ? Record(found) : Loc.S("desktopLocal.noSoundCard");
            }
            catch (DllNotFoundException)
            {
                why = Loc.S("desktopAudio.noAlsa");
            }
            catch (Exception ex)
            {
                why = ex.Message;
            }
            if (why is not null && !_end.IsSet)
            {
                Report(AudioLinkPhase.DeviceUnavailable, why);
                if (why != logged)
                {
                    logged = why;
                    AppLog.Write($"radio-audio: {why}");
                }
                _end.Wait(Retry);
            }
        }
        Report(AudioLinkPhase.Stopped);
    }

    /// Until the end (null), or why it can't go on.
    private string? Record(string device)
    {
        var error = Alsa.Open(out var pcm, device, Alsa.Capture, Alsa.NonBlocking);
        if (error < 0)
        {
            return Alsa.Error(error);
        }
        try
        {
            error = Alsa.SetParameters(pcm, Alsa.FormatS16LittleEndian, Alsa.AccessInterleaved, 2, (uint)SampleRate, 1, LatencyMicroseconds);
            if (error >= 0)
            {
                error = Alsa.Start(pcm);
            }
            if (error < 0)
            {
                return Alsa.Error(error);
            }
            AppLog.Write($"radio-audio: receiving from {device}");
            var input = new short[Frames * 2];
            var have = 0;
            var lastAudio = Stopwatch.GetTimestamp();
            while (!_end.IsSet)
            {
                var read = (int)Alsa.Read(pcm, ref input[have * 2], (nuint)(Frames - have));
                if (read > 0)
                {
                    lastAudio = Stopwatch.GetTimestamp();
                    if ((have += read) == Frames)
                    {
                        have = 0;
                        Report(AudioLinkPhase.Streaming);
                        Deliver(input);
                    }
                    continue;
                }
                if (read is 0 or Alsa.TryAgain)
                {
                    if (Stopwatch.GetElapsedTime(lastAudio) > StallLimit)
                    {
                        return Loc.S("desktopLocal.soundCardSilent");
                    }
                    Alsa.Wait(pcm, 20);   // its errors are reported by the next read
                    continue;
                }
                error = Alsa.Recover(pcm, read, 1);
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
        finally
        {
            Alsa.Drop(pcm);
            Alsa.Close(pcm);
        }
    }

    private void Deliver(short[] input)
    {
        var (left, right) = (new float[Frames], new float[Frames]);
        for (var i = 0; i < Frames; i++)
        {
            left[i] = input[i * 2] / 32768f;
            right[i] = input[i * 2 + 1] / 32768f;
        }
        onSamples(left, right);
    }
}

/// Local mode's transmit audio: the microphone into the radio's own sound card. One
/// output, used by one transmission after another.
public sealed class LocalRadioOutput(IAudioOutput output, Func<string?> device) : IDisposable
{
    private static readonly TimeSpan OpenLimit = TimeSpan.FromSeconds(3);
    private Transmission? _current;

    /// On the UI thread. A last one still playing out gives way.
    public ITxAudioLink Open()
    {
        _current?.Close();
        return _current = new Transmission(output, device());
    }

    public void Dispose()
    {
        _current?.Close();
        output.Dispose();
    }

    private sealed class Transmission : ITxAudioLink
    {
        /// Against the microphone's uneven delivery.
        private static readonly TimeSpan Ahead = TimeSpan.FromMilliseconds(60);
        private static readonly TimeSpan TailLimit = TimeSpan.FromSeconds(1);

        private readonly IAudioOutput _output;
        private readonly BufferedWaveProvider _buffer = new(new WaveFormat(HubAudioEncoder.OutputSampleRate, 16, 1))
        {
            BufferDuration = TimeSpan.FromSeconds(1), DiscardOnBufferOverflow = true, ReadFully = true,
        };
        private volatile string? _failure;
        private volatile bool _opened;
        private bool _finished;
        private bool _closed;

        public Transmission(IAudioOutput output, string? device)
        {
            _output = output;
            _output.Stopped += Stopped;
            Connected = OpenAsync(device);
        }

        public Task<string?> Connected { get; }
        public string? Failure => _opened ? _failure : null;

        private void Stopped(string why) => _failure = why;

        private async Task<string?> OpenAsync(string? device)
        {
            if (device is null)
            {
                return Loc.S("desktopLocal.noSoundCard");
            }
            _buffer.AddSamples(new byte[_buffer.WaveFormat.ConvertLatencyToByteSize((int)Ahead.TotalMilliseconds)], 0,
                _buffer.WaveFormat.ConvertLatencyToByteSize((int)Ahead.TotalMilliseconds));
            var audio = new MonoToStereoSampleProvider(new WdlResamplingSampleProvider(_buffer.ToSampleProvider(), _output.SampleRate));
            if (_output.Start(device, audio) is { } refused)
            {
                return refused;
            }
            for (var begun = Stopwatch.GetTimestamp(); !_output.IsRunning; await Task.Delay(10))
            {
                if (_closed || _failure is not null || Stopwatch.GetElapsedTime(begun) > OpenLimit)
                {
                    return _failure ?? Loc.S("desktopAudio.notResponding");
                }
            }
            _opened = true;
            return null;
        }

        public void Send(byte[] pcm)
        {
            if (!_finished)
            {
                _buffer.AddSamples(pcm, 0, pcm.Length);
            }
        }

        /// What is queued plays out first.
        public async void Finish()
        {
            if (_finished)
            {
                return;
            }
            _finished = true;
            for (var begun = Stopwatch.GetTimestamp(); !_closed && _opened && _buffer.BufferedBytes > 0 && Stopwatch.GetElapsedTime(begun) < TailLimit;)
            {
                await Task.Delay(20);
            }
            await Task.Delay(100);   // what the device still holds
            Close();
        }

        public void Close()
        {
            _finished = true;
            if (!_closed)
            {
                _closed = true;
                _output.Stopped -= Stopped;
                _output.Stop();
            }
        }
    }
}
