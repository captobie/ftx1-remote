using System.Runtime.InteropServices;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services.CwKey;

namespace FTX1Remote.Desktop.CwKeying;

/// The Arduino key interface's serial port. Never the radio's: opening a port sets
/// its RTS and DTR, and those key the radio.
public sealed partial class LinuxSerialPort(string path) : ICwSerialPort
{
    private const int ReadWrite = 2, NoControllingTerminal = 0x100, NonBlocking = 0x800, CloseOnExec = 0x80000;
    private const uint ExclusiveUse = 0x540C;   // TIOCEXCL
    private const int PollIn = 1, PollOut = 4;
    private const int Again = 11, Busy = 16;
    private const string ById = "/dev/serial/by-id";

    /// glibc's struct termios on x64 and arm64.
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Termios
    {
        public uint InputFlags, OutputFlags, ControlFlags, LocalFlags;
        public byte Line;
        public fixed byte Control[32];
        public uint InputSpeed, OutputSpeed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int File;
        public short Events, Returned;
    }

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenFile(string path, int flags);
    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int CloseFile(int file);
    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    private static partial nint ReadFile(int file, ref byte buffer, nuint count);
    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    private static partial nint WriteFile(int file, in byte buffer, nuint count);
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static partial int Poll(ref PollFd descriptors, nuint count, int milliseconds);
    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int Control(int file, nuint request);
    [LibraryImport("libc", EntryPoint = "tcgetattr", SetLastError = true)]
    private static partial int GetAttributes(int file, out Termios attributes);
    [LibraryImport("libc", EntryPoint = "tcsetattr", SetLastError = true)]
    private static partial int SetAttributes(int file, int when, in Termios attributes);
    [LibraryImport("libc", EntryPoint = "cfmakeraw")]
    private static partial void MakeRaw(ref Termios attributes);
    [LibraryImport("libc", EntryPoint = "cfsetspeed")]
    private static partial int SetSpeed(ref Termios attributes, uint speed);

    private readonly object _lock = new();
    private int _file = -1;

    /// USB serial ports by their lasting names, without the radio's.
    public static List<string> AvailablePorts()
    {
        try
        {
            return [.. Directory.GetFiles(ById).Where(port => !IsRadios(port)).Order(StringComparer.Ordinal)];
        }
        catch (IOException)
        {
            return [];   // none is plugged in
        }
    }

    /// The FTX-1's two ports are a CP2105's; the hub package also names them.
    internal static bool IsRadios(string path, string byId = ById)
    {
        var device = Resolve(path);
        var radios = Directory.Exists(byId) ? Directory.GetFiles(byId).Where(name => name.Contains("CP2105", StringComparison.Ordinal)) : [];
        return radios.Append("/dev/ftx1-cat").Append("/dev/ftx1-key").Any(name => name == path || (File.Exists(name) && Resolve(name) == device));
    }

    private static string Resolve(string path)
    {
        try
        {
            return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
        }
        catch (IOException)
        {
            return path;
        }
    }

    private static string Error(int code) => Marshal.GetPInvokeErrorMessage(code);

    public void Open(int? baudRate, bool assertLines)
    {
        Dispose();
        if (IsRadios(path))
        {
            throw new IOException(Loc.F("cwKeyWindow.xIsTheRadios", path));
        }
        // Linux sets DTR and RTS on opening, whatever assertLines says.
        var file = OpenFile(path, ReadWrite | NoControllingTerminal | NonBlocking | CloseOnExec);
        if (file < 0)
        {
            var code = Marshal.GetLastPInvokeError();
            throw new IOException(code == Busy ? Loc.F("posixSerialPort.isInUseBy", path) : Loc.F("posixSerialPort.cantOpen", path, Error(code)));
        }
        Control(file, ExclusiveUse);
        if (GetAttributes(file, out var attributes) != 0)
        {
            Fail();
        }
        MakeRaw(ref attributes);
        // No flow control, one stop bit; ignore the modem lines, and drop DTR and
        // RTS at the last close.
        attributes.ControlFlags &= ~(0x80000000 | 0x40);           // CRTSCTS, CSTOPB
        attributes.ControlFlags |= 0x800 | 0x80 | 0x400;           // CLOCAL, CREAD, HUPCL
        if (baudRate is { } baud && SetSpeed(ref attributes, baud == 115200 ? 0x1002u : throw new ArgumentOutOfRangeException(nameof(baudRate))) != 0)
        {
            Fail();
        }
        if (SetAttributes(file, 0, attributes) != 0)
        {
            Fail();
        }
        lock (_lock)
        {
            _file = file;
        }

        void Fail()
        {
            var why = Error(Marshal.GetLastPInvokeError());
            CloseFile(file);
            throw new IOException(Loc.F("posixSerialPort.cantConfigure", path, why));
        }
    }

    public int Read(byte[] buffer)
    {
        var file = _file;
        var ready = new PollFd { File = file, Events = PollIn };
        if (file < 0)
        {
            throw new IOException(Loc.S("posixSerialPort.portClosed"));
        }
        if (Poll(ref ready, 1, 20) <= 0)
        {
            return 0;
        }
        var count = ReadFile(file, ref buffer[0], (nuint)buffer.Length);
        if (count > 0)
        {
            return (int)count;
        }
        var code = Marshal.GetLastPInvokeError();
        if (count < 0 && code == Again)
        {
            return 0;
        }
        // 0 although poll said there was something: the device went away.
        throw new IOException(count == 0 ? "the device went away" : Error(code));
    }

    public void Write(byte[] bytes)
    {
        // The lock keeps the file from being closed, and its number reused, meanwhile.
        lock (_lock)
        {
            for (var done = 0; done < bytes.Length;)
            {
                var ready = new PollFd { File = _file, Events = PollOut };
                var count = _file < 0 || Poll(ref ready, 1, 500) <= 0 ? -1 : WriteFile(_file, in bytes[done], (nuint)(bytes.Length - done));
                if (count <= 0)
                {
                    throw new IOException(Loc.F("posixSerialPort.cantWriteTo", path, _file < 0 ? "" : Error(Marshal.GetLastPInvokeError())));
                }
                done += (int)count;
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_file >= 0)
            {
                CloseFile(_file);
            }
            _file = -1;
        }
    }
}
