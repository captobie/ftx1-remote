using System.Net;
using System.Net.Sockets;
using FTX1Remote.Desktop.Audio;
using FTX1RemoteWindows.Tests;
using NAudio.Wave;

namespace FTX1Remote.Desktop.Tests;

/// Stands in for ftx1-audiostream.py: a tone on the left, another level on the
/// right, at the real pace.
internal sealed class FakeAudioStream : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();

    public FakeAudioStream()
    {
        _listener.Start();
        _ = ServeAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public int Clients;
    public volatile float Left = 0.4f;
    public volatile float Right = 0.1f;
    /// Sent once on the left in place of the tone, then silence.
    public volatile float[]? Signal;

    private async Task ServeAsync()
    {
        try
        {
            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                Interlocked.Increment(ref Clients);
                try
                {
                    var stream = client.GetStream();
                    var period = new byte[1024 * 4];
                    long sent = 0;
                    var at = 0;
                    float[]? playing = null;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    while (true)
                    {
                        if (Signal is { } signal && signal != playing)
                        {
                            (playing, at) = (signal, 0);
                        }
                        for (var i = 0; i < 1024; i++, sent++)
                        {
                            var wave = Math.Sin(2 * Math.PI * 1000 * sent / 44_100);
                            BitConverter.TryWriteBytes(period.AsSpan(i * 4), (short)((playing is null ? wave * Left : at < playing.Length ? playing[at++] : 0) * 32767));
                            BitConverter.TryWriteBytes(period.AsSpan(i * 4 + 2), (short)(wave * Right * 32767));
                        }
                        await stream.WriteAsync(period, _stop.Token);
                        var ahead = sent / 44.1 - clock.Elapsed.TotalMilliseconds;
                        if (ahead > 5)
                        {
                            await Task.Delay((int)ahead, _stop.Token);
                        }
                    }
                }
                catch (IOException)
                {
                }
                Interlocked.Decrement(ref Clients);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
        {
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Dispose();
    }
}

/// Port 8533's stand-in: keeps each transmission.
internal sealed class TxRecorder : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly List<MemoryStream> _transmissions = [];
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public int Ended;

    public TxRecorder()
    {
        _listener.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    var pcm = new MemoryStream();
                    lock (_transmissions)
                    {
                        _transmissions.Add(pcm);
                    }
                    var buffer = new byte[4096];
                    while (await client.GetStream().ReadAsync(buffer) is > 0 and var read)
                    {
                        lock (_transmissions)
                        {
                            pcm.Write(buffer, 0, read);
                        }
                    }
                    Interlocked.Increment(ref Ended);
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException or IOException)
            {
            }
        });
    }

    public int Count
    {
        get
        {
            lock (_transmissions)
            {
                return _transmissions.Count;
            }
        }
    }

    public float[] Audio(int transmission)
    {
        lock (_transmissions)
        {
            return DigiSignal.Samples(_transmissions[transmission].ToArray());
        }
    }

    public void Dispose() => _listener.Dispose();
}

/// Speakers nobody hears.
internal sealed class FakeOutput : IAudioOutput
{
    private Timer? _timer;
    private volatile float _level;

    public int SampleRate => 48_000;
    public bool IsRunning { get; private set; }
    public event Action<string>? Stopped;
    public List<AudioDevice> Present { get; } = [new("plughw:CARD=Desk,DEV=0", "Desk speakers")];
    public bool Radio;
    public string? Refuses;
    /// Never gets as far as playing.
    public bool Hangs;
    /// The devices it was started on.
    public List<string> Started { get; } = [];
    /// The loudness of the last 20 ms.
    public float Level => _level;

    public IReadOnlyList<AudioDevice> Devices() => [.. Present];
    public bool RadioIsHere() => Radio;
    public volatile bool Dummy;
    public bool DefaultIsDummy() => Dummy;

    public string? Start(string deviceId, ISampleProvider audio)
    {
        Started.Add(deviceId);
        if (Refuses is not null)
        {
            // As ALSA does: found out on another thread.
            var why = Refuses;
            Task.Run(() => Stopped?.Invoke(why));
            return null;
        }
        if (Hangs)
        {
            return null;
        }
        IsRunning = true;
        var buffer = new float[SampleRate / 50 * 2];
        _timer = new Timer(_ =>
        {
            lock (buffer)
            {
                audio.Read(buffer, 0, buffer.Length);
                _level = buffer.Max(Math.Abs);
            }
        }, null, 0, 20);
        return null;
    }

    public void Stop()
    {
        IsRunning = false;
        _timer?.Dispose();
        _timer = null;
        _level = 0;
    }

    public void Unplug()
    {
        Stop();
        Stopped?.Invoke("No such device");
    }

    public void Dispose() => Stop();
}
