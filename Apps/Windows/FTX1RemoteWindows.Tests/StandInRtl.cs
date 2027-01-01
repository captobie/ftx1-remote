using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace FTX1RemoteWindows.Tests;

/// An rtl_tcp server for the tests, which never take a real dongle: one FM station with a
/// 1 kHz tone. Like the real one it serves one client at a time and keeps a second waiting.
internal sealed class StandInRtl : IDisposable
{
    private const int SampleRate = 1_024_000;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<(byte Command, int Value)> _commands = [];

    public volatile int CarrierHz = 145_000_000;
    /// Of the station, 0…1. Noise stays.
    public volatile float Level = 0.5f;
    public int Clients;

    public StandInRtl()
    {
        _listener.Start();
        _ = ServeAsync();
    }

    public string Host => "127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// The last value of a command (RtlTcpProtocol.Command).
    public int? Last(byte command)
    {
        lock (_commands)
        {
            return _commands.Where(c => c.Command == command).Select(c => (int?)c.Value).LastOrDefault();
        }
    }

    private async Task ServeAsync()
    {
        try
        {
            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                Interlocked.Increment(ref Clients);
                using var ended = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                try
                {
                    var stream = client.GetStream();
                    var header = new byte[12];
                    "RTL0"u8.CopyTo(header);
                    (header[7], header[11]) = (5, 29);   // an R820T
                    await stream.WriteAsync(header, _stop.Token);
                    var sending = SendAsync(stream, ended.Token);
                    var command = new byte[5];
                    while (await stream.ReadAtLeastAsync(command, 5, throwOnEndOfStream: false, _stop.Token) == 5)
                    {
                        lock (_commands)
                        {
                            _commands.Add((command[0], BinaryPrimitives.ReadInt32BigEndian(command.AsSpan(1))));
                        }
                    }
                    ended.Cancel();
                    await sending;
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
                {
                    ended.Cancel();
                }
                Interlocked.Decrement(ref Clients);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
        {
        }
    }

    private async Task SendAsync(NetworkStream stream, CancellationToken stop)
    {
        var noise = new Random(1);
        var iq = new byte[2 * SampleRate / 50];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (phase, tone) = (0.0, 0.0);
        for (var block = 1; ; block++)
        {
            var offset = CarrierHz - (Last((byte)Services.RtlTcpProtocol.Command.Frequency) ?? 0);
            var level = Math.Abs(offset) < SampleRate / 2 ? Level * 100 : 0;
            for (var i = 0; i < iq.Length; i += 2)
            {
                tone += 2 * Math.PI * 1000 / SampleRate;
                phase = (phase + 2 * Math.PI * (offset + 2500 * Math.Sin(tone)) / SampleRate) % (2 * Math.PI);
                iq[i] = (byte)(128 + level * Math.Cos(phase) + noise.NextDouble() * 4 - 2);
                iq[i + 1] = (byte)(128 + level * Math.Sin(phase) + noise.NextDouble() * 4 - 2);
            }
            await stream.WriteAsync(iq, stop);
            var ahead = block * 20 - clock.ElapsedMilliseconds;
            if (ahead > 0)
            {
                await Task.Delay((int)ahead, stop);
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Dispose();
    }
}
