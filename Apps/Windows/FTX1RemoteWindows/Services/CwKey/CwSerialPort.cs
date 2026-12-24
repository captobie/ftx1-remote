using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FTX1RemoteWindows.Services.CwKey;

/// A COM port opened with Win32 calls (the Mac's POSIXSerialPort): raw 8N1,
/// no flow control, exclusive (Windows opens COM ports that way). System.IO.
/// Ports isn't used: the keyer needs each RTS/DTR change to report failure and
/// a read-back of the lines.
public sealed class CwSerialPort : IDisposable
{
    private const uint GenericReadWrite = 0xC0000000;
    private const uint OpenExisting = 3;
    private const uint SetRtsFunction = 3, ClearRtsFunction = 4, SetDtrFunction = 5, ClearDtrFunction = 6;
    private const uint IoctlGetDtrRts = 0x001B0078;
    private const int ErrorAccessDenied = 5;
    // DCB flags: fBinary, fDtrControl (bits 4-5), fRtsControl (bits 12-13).
    private const uint Binary = 0x1, DtrEnable = 0x10, RtsEnable = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct Dcb
    {
        public uint Length, BaudRate, Flags;
        public ushort Reserved, XonLim, XoffLim;
        public byte ByteSize, Parity, StopBits;
        public byte XonChar, XoffChar, ErrorChar, EofChar, EvtChar;
        public ushort Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CommTimeouts
    {
        public uint ReadInterval, ReadMultiplier, ReadConstant, WriteMultiplier, WriteConstant;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetCommState(SafeFileHandle file, ref Dcb dcb);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommState(SafeFileHandle file, ref Dcb dcb);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommTimeouts(SafeFileHandle file, ref CommTimeouts timeouts);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool EscapeCommFunction(SafeFileHandle file, uint function);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr input, uint inputSize,
        out uint output, uint outputSize, out uint returned, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(SafeFileHandle file, byte[] buffer, uint count, out uint read, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(SafeFileHandle file, byte[] buffer, uint count, out uint written, IntPtr overlapped);

    private SafeFileHandle? _handle;

    public string Name { get; }

    public CwSerialPort(string name) => Name = name;

    /// The COM ports that exist, from the registry (what SerialPort.GetPortNames reads).
    public static List<string> AvailablePorts()
    {
#pragma warning disable CA1416 // Windows only, like the rest of this file.
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
        return key is null ? []
            : key.GetValueNames().Select(name => key.GetValue(name) as string).OfType<string>()
                .OrderBy(port => port.Length).ThenBy(port => port, StringComparer.OrdinalIgnoreCase).ToList();
#pragma warning restore CA1416
    }

    public bool IsOpen => _handle is { IsInvalid: false, IsClosed: false };

    /// baudRate null leaves the speed as is (the keying port: only its control
    /// lines matter). assertLines sets DTR and RTS at open: an UNO resets on
    /// DTR, which the key interface wants; the keying port must not.
    public void Open(int? baudRate, bool assertLines)
    {
        Dispose();
        var handle = CreateFileW(@"\\.\" + Name, GenericReadWrite, 0, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var code = Marshal.GetLastWin32Error();
            throw new IOException(code == ErrorAccessDenied
                ? Loc.F("posixSerialPort.isInUseBy", Name)
                : Loc.F("posixSerialPort.cantOpen", Name, new Win32Exception(code).Message));
        }
        var dcb = new Dcb { Length = (uint)Marshal.SizeOf<Dcb>() };
        var ok = GetCommState(handle, ref dcb);
        if (ok)
        {
            if (baudRate is { } baud)
            {
                dcb.BaudRate = (uint)baud;
            }
            dcb.Flags = Binary | (assertLines ? DtrEnable | RtsEnable : 0);
            dcb.ByteSize = 8;
            dcb.Parity = 0;
            dcb.StopBits = 0;
            ok = SetCommState(handle, ref dcb);
        }
        // A read returns at once with what's there, else waits up to 20 ms for
        // the first byte.
        var timeouts = new CommTimeouts
        {
            ReadInterval = uint.MaxValue, ReadMultiplier = uint.MaxValue, ReadConstant = 20, WriteConstant = 500,
        };
        if (!ok || !SetCommTimeouts(handle, ref timeouts))
        {
            var message = new Win32Exception(Marshal.GetLastWin32Error()).Message;
            handle.Dispose();
            throw new IOException(Loc.F("posixSerialPort.cantConfigure", Name, message));
        }
        _handle = handle;
    }

    private SafeFileHandle Handle => IsOpen ? _handle! : throw new IOException(Loc.S("posixSerialPort.portClosed"));

    public void SetLine(CwKeyingLine line, bool asserted)
    {
        var function = line == CwKeyingLine.Rts
            ? asserted ? SetRtsFunction : ClearRtsFunction
            : asserted ? SetDtrFunction : ClearDtrFunction;
        if (!EscapeCommFunction(Handle, function))
        {
            throw new IOException(Loc.F("posixSerialPort.cantSetRtsDtr", Name,
                new Win32Exception(Marshal.GetLastWin32Error()).Message));
        }
    }

    /// Whether the driver reports the line asserted; null if it can't say
    /// (IOCTL_SERIAL_GET_DTRRTS unsupported). Throws if the port is gone.
    public bool? LineAsserted(CwKeyingLine line)
    {
        if (!DeviceIoControl(Handle, IoctlGetDtrRts, IntPtr.Zero, 0, out var state, 4, out _, IntPtr.Zero))
        {
            var code = Marshal.GetLastWin32Error();
            if (code is 1 or 50 or 87)   // invalid function / not supported / invalid parameter
            {
                return null;
            }
            throw new IOException(Loc.F("posixSerialPort.cantSetRtsDtr", Name, new Win32Exception(code).Message));
        }
        return (state & (line == CwKeyingLine.Rts ? 2u : 1u)) != 0;
    }

    /// Reads what's there (0 after a 20 ms wait with nothing); throws when the
    /// device went away.
    public int Read(byte[] buffer)
    {
        if (!ReadFile(Handle, buffer, (uint)buffer.Length, out var read, IntPtr.Zero))
        {
            throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }
        return (int)read;
    }

    public void Write(byte[] bytes)
    {
        if (!WriteFile(Handle, bytes, (uint)bytes.Length, out var written, IntPtr.Zero) || written != bytes.Length)
        {
            throw new IOException(Loc.F("posixSerialPort.cantWriteTo", Name,
                new Win32Exception(Marshal.GetLastWin32Error()).Message));
        }
    }

    public void Dispose()
    {
        _handle?.Dispose();
        _handle = null;
    }
}

/// Keys the rig by toggling RTS or DTR on its second USB serial port (the
/// CP210x "Standard COM Port"), never the CAT port.
///
/// Normal polarity (line asserted = key down) is the safe one: closing the
/// port — Windows closing it when the app dies — drops the lines, i.e. key-up.
/// With inverted polarity a dropped line is key-down.
public sealed class ModemLineCwKeyer : ICwKeyer
{
    private readonly CwSerialPort _port;
    private readonly CwKeyingLine _line;
    private readonly bool _inverted;

    /// False once the driver has refused the read-back: key-ups unconfirmed.
    public bool ReadBackSupported { get; private set; } = true;

    public ModemLineCwKeyer(string portName, CwKeyingLine line, bool invertedPolarity)
    {
        _port = new CwSerialPort(portName);
        _line = line;
        _inverted = invertedPolarity;
    }

    public void Open()
    {
        _port.Open(baudRate: null, assertLines: false);
        try
        {
            // The other line is held cleared, so it can't trigger RPTT SELECT.
            _port.SetLine(_line == CwKeyingLine.Rts ? CwKeyingLine.Dtr : CwKeyingLine.Rts, false);
            Release();
        }
        catch
        {
            _port.Dispose();
            throw;
        }
    }

    public void SetKeyed(bool keyed) => _port.SetLine(_line, keyed != _inverted);

    public void Release()
    {
        SetKeyed(false);
        if (_port.LineAsserted(_line) is not { } asserted)
        {
            if (ReadBackSupported)
            {
                AppLog.Write("cw-key: the serial driver can't report RTS/DTR: key-ups are not confirmed");
            }
            ReadBackSupported = false;
            return;
        }
        if (asserted != _inverted)
        {
            throw new IOException(Loc.F("modemLineCWKeyer.theLineStillReads", _port.Name));
        }
    }

    public void Reopen()
    {
        _port.Dispose();
        Open();
    }

    public void Close()
    {
        if (!_port.IsOpen)
        {
            return;
        }
        try
        {
            SetKeyed(false);
        }
        catch (IOException)
        {
        }
        _port.Dispose();
    }
}

/// The Arduino key interface (cw_keyer/cw_keyer.ino) on a COM port, at 115200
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
    private CwSerialPort? _port;

    public SerialCwKeySource(string path) => _path = path;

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
        CwSerialPort? port;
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
            using var port = new CwSerialPort(path);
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
