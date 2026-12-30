namespace FTX1RemoteWindows.Services.CwKey;

/// The key interface's serial port, as each system opens it.
public interface ICwSerialPort : IDisposable
{
    /// Raw 8N1, exclusive. assertLines leaves DTR and RTS set, which resets an UNO.
    void Open(int? baudRate, bool assertLines);
    /// What's there, else 0 after about 20 ms; throws when the device went away.
    int Read(byte[] buffer);
    void Write(byte[] bytes);
}

/// The Arduino key interface (cw_keyer/cw_keyer.ino) on a serial port, at 115200
/// 8N1 (Swift's SerialCWKeySource). Opening the port resets an UNO, so the
/// link sits in Opening until the device talks. If the port fails, the source
/// reports Failed and tries again every second until Stop. Every line is
/// stamped with the host clock right after the read that returned it.
public sealed class SerialCwKeySource : ICwKeySource
{
    private const double RetrySeconds = 1;
    private const double SilentPortSeconds = 4;

    public event Action<CwKeySourceEvent>? Event;

    private readonly ICwHostClock _clock = CwMonotonicClock.Shared;
    private readonly object _lock = new();
    // Lock-protected: the path, and the current reader's token and port.
    private string _path;
    private CancellationTokenSource? _running;
    private ICwSerialPort? _port;
    private readonly Func<string, ICwSerialPort> _makePort;

    public SerialCwKeySource(string path, Func<string, ICwSerialPort> makePort)
    {
        _path = path;
        _makePort = makePort;
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_running is null)
            {
                Begin();
            }
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            End();
            Event?.Invoke(CwKeySourceEvent.Changed(CwKeyLinkState.Closed));
        }
    }

    /// Switches to another port (restarting if running). Empty = idle.
    public void SetPath(string path)
    {
        lock (_lock)
        {
            if (path == _path)
            {
                return;
            }
            _path = path;
            if (_running is null)
            {
                return;
            }
            End();
            Event?.Invoke(CwKeySourceEvent.Changed(CwKeyLinkState.Closed));
            Begin();
        }
    }

    /// Sends a host command ("?", "W20", "T0"…) with its newline.
    public void Send(string command)
    {
        ICwSerialPort? port;
        lock (_lock)
        {
            port = _port;
        }
        if (port is null)
        {
            return;
        }
        try
        {
            port.Write(System.Text.Encoding.ASCII.GetBytes(command + "\n"));
        }
        catch (Exception ex)
        {
            AppLog.Write($"cw-key: command {command} not sent: {ex.Message}");
        }
    }

    private void Begin()
    {
        var running = new CancellationTokenSource();
        _running = running;
        var path = _path;
        var thread = new Thread(() => Run(path, running.Token))
        {
            Name = "cw-key-source", IsBackground = true, Priority = ThreadPriority.AboveNormal,
        };
        thread.Start();
    }

    private void End()
    {
        _running?.Cancel();
        _running = null;
        _port = null;
    }

    /// Reports from the reader thread, unless it has been stopped since.
    private void Report(CwKeySourceEvent sourceEvent, CancellationToken token)
    {
        lock (_lock)
        {
            if (!token.IsCancellationRequested)
            {
                Event?.Invoke(sourceEvent);
            }
        }
    }

    private void Run(string path, CancellationToken token)
    {
        if (path.Length == 0)
        {
            Report(CwKeySourceEvent.Changed(CwKeyLinkState.Closed), token);
            return;
        }
        var assembler = new CwKeyLineAssembler();
        var buffer = new byte[256];
        while (!token.IsCancellationRequested)
        {
            using var port = _makePort(path);
            try
            {
                port.Open(baudRate: 115200, assertLines: true);
            }
            catch (Exception ex)
            {
                Report(CwKeySourceEvent.Changed(CwKeyLinkState.Failed(ex.Message)), token);
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(RetrySeconds));
                continue;
            }
            lock (_lock)
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }
                _port = port;
            }
            assembler.Reset();
            var connected = false;
            var silentReported = false;
            var openedAt = _clock.Now();
            Report(CwKeySourceEvent.Changed(CwKeyLinkState.Opening), token);
            AppLog.Write($"cw-key: opened {path}");
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var count = port.Read(buffer);
                    var received = _clock.Now();
                    foreach (var line in assembler.Feed(buffer.AsSpan(0, count)))
                    {
                        if (line.Kind == CwKeyLineKind.Banner)
                        {
                            AppLog.Write($"cw-key: banner {line.Id} v{line.Version}");
                            connected = true;
                            Report(CwKeySourceEvent.Changed(CwKeyLinkState.Connected(line.Id, line.Version)), token);
                        }
                        else if (line.Kind == CwKeyLineKind.Heartbeat && !connected)
                        {
                            connected = true;
                            Report(CwKeySourceEvent.Changed(CwKeyLinkState.Connected("?", 0)), token);
                        }
                        Report(CwKeySourceEvent.Received(line, received), token);
                    }
                    // Stays open: an UNO that is just slow to boot still connects.
                    if (!connected && !silentReported && received - openedAt > SilentPortSeconds)
                    {
                        silentReported = true;
                        Report(CwKeySourceEvent.Changed(CwKeyLinkState.Failed(
                            Loc.F("serialCWKeySource.noKeyInterfaceAnswering", path))), token);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Write($"cw-key: key interface: {ex.Message}");
                Report(CwKeySourceEvent.Changed(CwKeyLinkState.Failed(
                    Loc.S("serialCWKeySource.keyInterfaceDisconnected"))), token);
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(RetrySeconds));
            }
            finally
            {
                lock (_lock)
                {
                    if (ReferenceEquals(_port, port))
                    {
                        _port = null;
                    }
                }
            }
        }
    }
}
