using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FTX1RemoteWindows.Tests;

/// A DX cluster node for the tests, which never log in to a real one.
internal sealed class StandInCluster : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<string> _logins = [];
    private volatile NetworkStream? _client;

    public StandInCluster()
    {
        _listener.Start();
        _ = ServeAsync();
    }

    public string Host => "127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port;
    public List<string> Logins { get { lock (_logins) return [.. _logins]; } }
    public int Clients;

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
                    await stream.WriteAsync(Encoding.ASCII.GetBytes("Welcome\r\nlogin: "), _stop.Token);
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    var login = await reader.ReadLineAsync(_stop.Token);
                    lock (_logins)
                    {
                        _logins.Add(login ?? "");
                    }
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"Hello {login}\r\n"), _stop.Token);
                    _client = stream;
                    while (await reader.ReadLineAsync(_stop.Token) is not null)
                    {
                    }
                }
                catch (IOException)
                {
                }
                _client = null;
                Interlocked.Decrement(ref Clients);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
        {
        }
    }

    /// "DX de W3LPL: 14025.0 JA1XYZ CW 599 1234Z", now.
    public void Spot(double kHz, string call, string comment) =>
        _client!.Write(Encoding.ASCII.GetBytes(FormattableString.Invariant($"DX de W3LPL: {kHz:F1} {call} {comment} {DateTime.UtcNow:HHmm}Z\r\n")));

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Dispose();
    }
}
