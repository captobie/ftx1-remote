using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FTX1RemoteWindows.Tests.RigRecording;

/// Serves a FakeRig on a loopback address and keeps every line it was sent, in order.
internal sealed class FakeRigctld : IDisposable
{
    private readonly TcpListener _listener;
    private readonly List<string> _lines = [];
    private readonly List<TcpClient> _clients = [];
    private long _lastLineAt = Stopwatch.GetTimestamp();

    public FakeRig Rig { get; } = new();
    public int Port { get; }

    /// <paramref name="port"/> 0 picks a free one.
    public FakeRigctld(IPAddress? address = null, int port = 0)
    {
        _listener = new TcpListener(address ?? IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        // Never on the test's own thread: a window that blocks would wait for itself.
        _ = Task.Run(AcceptAsync);
    }

    public int Count
    {
        get
        {
            lock (_lines)
            {
                return _lines.Count;
            }
        }
    }

    public List<string> Since(int index)
    {
        lock (_lines)
        {
            return _lines.GetRange(index, _lines.Count - index);
        }
    }

    /// The radio is off or unplugged: rigctld goes on taking connections and
    /// naming its model, and answers nothing else.
    public volatile bool RigSilent;

    /// A command that takes 2.5 s, holding up its connection.
    public string? SlowCommand { get; set; }

    public TimeSpan Quiet => Stopwatch.GetElapsedTime(Volatile.Read(ref _lastLineAt));

    /// The link drops, as when the Pi's rigctld restarts.
    public void DropClients()
    {
        lock (_clients)
        {
            _clients.ForEach(c => c.Dispose());
            _clients.Clear();
        }
    }

    private void Record(string line)
    {
        lock (_lines)
        {
            _lines.Add(line);
        }
        Volatile.Write(ref _lastLineAt, Stopwatch.GetTimestamp());
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync();
                client.NoDelay = true;
                lock (_clients)
                {
                    _clients.Add(client);
                }
                Record("(connects)");
                _ = ServeAsync(client);
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        try
        {
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.Latin1);
            while (await reader.ReadLineAsync() is { } line)
            {
                Record(line);
                if (line == SlowCommand)
                {
                    await Task.Delay(2500);
                }
                if (RigSilent && line != "\\dump_caps")
                {
                    continue;
                }
                await stream.WriteAsync(Encoding.Latin1.GetBytes(Rig.Handle(line)));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    public void Dispose()
    {
        _listener.Stop();
        DropClients();
    }
}
