using System.Diagnostics;

namespace FTX1RemoteWindows.Services.Hub;

/// A hub's receive audio (8 kHz, MAIN and SUB in frames of their own) as the radio's
/// audio usually comes: both sides together, 2048 samples at 44.1 kHz. What 8 kHz left out,
/// above 4 kHz, stays missing. The Mac's HubAudioFeed.
public sealed class HubAudioSource(HubClient hub, Action<float[], float[]> onSamples) : IAudioSource
{
    private const int ChunkSamples = 2048;
    private const int SincSize = 64;
    /// The two may be this far apart before the one behind counts as missing.
    private const int MaxLead = 4 * ChunkSamples;
    private static readonly TimeSpan SubGoneAfter = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SilentAfter = TimeSpan.FromSeconds(3);

    private sealed class Side
    {
        public readonly MonoResampler Resampler = new(RemoteAudioStreamClient.StreamSampleRate, SincSize);
        public readonly List<float> Pending = [];

        public float[] Take(int count)
        {
            var chunk = new float[ChunkSamples];
            Pending.CopyTo(0, chunk, 0, count);
            Pending.RemoveRange(0, count);
            return chunk;
        }
    }

    private readonly Side _main = new();
    private readonly Side _sub = new();
    private float[] _input = [];
    private long _startedAt, _heardAt, _subHeardAt;
    private volatile bool _running;
    private float _mainRms, _subRms;

    public int SampleRate => RemoteAudioStreamClient.StreamSampleRate;
    /// Bursts: see <see cref="IAudioSource.HoldSeconds"/>.
    public double HoldSeconds => 0.6;
    public bool HasSubChannel => IsWithin(ref _subHeardAt, SubGoneAfter);

    private static bool IsWithin(ref long at, TimeSpan time) =>
        Interlocked.Read(ref at) is not 0 and var last && Stopwatch.GetElapsedTime(last) < time;

    public void Start()
    {
        _startedAt = Stopwatch.GetTimestamp();
        _running = true;
        hub.AudioReceived += Receive;
    }

    public Task StopAsync()
    {
        _running = false;
        hub.AudioReceived -= Receive;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    public AudioLinkStatus GetStatus()
    {
        var phase = !_running ? AudioLinkPhase.Stopped
            : IsWithin(ref _heardAt, SilentAfter) ? AudioLinkPhase.Streaming
            : Stopwatch.GetElapsedTime(_startedAt) < SilentAfter ? AudioLinkPhase.Connecting
            : AudioLinkPhase.WaitingForStream;
        return new(phase, null, _mainRms, _subRms);
    }

    private void Receive(bool sub, ReadOnlyMemory<byte> pcm)
    {
        if (!_running)
        {
            return;
        }
        var bytes = pcm.Span;
        if (_input.Length < bytes.Length / 2)
        {
            _input = new float[bytes.Length / 2];
        }
        var samples = _input.AsSpan(0, bytes.Length / 2);
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (short)(bytes[i * 2] | (bytes[i * 2 + 1] << 8)) / 32768f;
        }
        var side = sub ? _sub : _main;
        side.Pending.AddRange(side.Resampler.Resample(samples, HubAudioEncoder.OutputSampleRate));
        var now = Stopwatch.GetTimestamp();
        Interlocked.Exchange(ref _heardAt, now);
        if (sub)
        {
            Interlocked.Exchange(ref _subHeardAt, now);
        }

        while (_main.Pending.Count >= ChunkSamples
            && (_sub.Pending.Count >= ChunkSamples || !HasSubChannel || _main.Pending.Count >= MaxLead))
        {
            var main = _main.Take(ChunkSamples);
            var other = _sub.Take(Math.Min(ChunkSamples, _sub.Pending.Count));
            (_mainRms, _subRms) = (SquelchGate.Rms(main), SquelchGate.Rms(other));
            onSamples(main, other);
        }
        if (_sub.Pending.Count > MaxLead)
        {
            _sub.Pending.RemoveRange(0, _sub.Pending.Count - _main.Pending.Count);   // MAIN's is missing
        }
    }
}
