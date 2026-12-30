using System.Runtime.InteropServices;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.CwKey;

namespace FTX1Remote.Desktop.CwKeying;

/// Keys a radio on this computer by RTS or DTR of its second serial port, as
/// Pi/ftx1-cwkey.py does on the hub's.
///
/// Linux raises both lines when a port is opened, and there is no way round it: they
/// are cleared by the very next call, so arming can key the radio for about a
/// millisecond. The port stays open while armed. When it is closed, also by a crash,
/// the kernel drops the lines, which with normal polarity is key-up.
public sealed partial class LinuxKeyLine(string path, CwKeyingLine line, bool inverted) : ICwKeyer
{
    private const int ReadWrite = 2, NoControllingTerminal = 0x100, NonBlocking = 0x800, CloseOnExec = 0x80000;
    private const uint ExclusiveUse = 0x540C, GetLines = 0x5415, SetLines = 0x5416, ClearLines = 0x5417;   // TIOCEXCL, TIOCMGET, TIOCMBIS, TIOCMBIC
    private const int Dtr = 2, Rts = 4;
    private const uint HangUpOnClose = 0x400, Local = 0x800;   // HUPCL, CLOCAL
    private const int NotATerminal = 25, InvalidArgument = 22;

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenFile(string path, int flags);
    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int CloseFile(int file);
    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int Control(int file, nuint request, ref int bits);
    [LibraryImport("libc", EntryPoint = "tcgetattr", SetLastError = true)]
    private static partial int GetAttributes(int file, [Out] uint[] attributes);
    [LibraryImport("libc", EntryPoint = "tcsetattr", SetLastError = true)]
    private static partial int SetAttributes(int file, int when, uint[] attributes);

    private int _file = -1;
    private bool _confirms = true;

    private int Bit => line == CwKeyingLine.Rts ? Rts : Dtr;

    public void Open()
    {
        Shut();
        _file = OpenFile(path, ReadWrite | NoControllingTerminal | NonBlocking | CloseOnExec);
        if (_file < 0)
        {
            throw new IOException(Loc.F("posixSerialPort.cantOpen", path, Error()));
        }
        try
        {
            // First of all. The other line stays cleared: it could be RPTT SELECT's.
            Set(ClearLines, inverted ? (Dtr | Rts) & ~Bit : Dtr | Rts);
            Set(ExclusiveUse, 0);
            var attributes = new uint[16];   // struct termios; [2] = its control flags
            if (GetAttributes(_file, attributes) != 0)
            {
                throw new IOException(Loc.F("posixSerialPort.cantConfigure", path, Error()));
            }
            attributes[2] |= HangUpOnClose | Local;
            if (SetAttributes(_file, 0, attributes) != 0)
            {
                throw new IOException(Loc.F("posixSerialPort.cantConfigure", path, Error()));
            }
            Release();
        }
        catch
        {
            Shut();
            throw;
        }
    }

    public void SetKeyed(bool keyed) => Set(keyed != inverted ? SetLines : ClearLines, Bit);

    public void Release()
    {
        SetKeyed(false);
        var lines = 0;
        if (Control(_file, GetLines, ref lines) != 0)
        {
            if (Marshal.GetLastPInvokeError() is not (NotATerminal or InvalidArgument))
            {
                throw new IOException(Loc.F("posixSerialPort.cantSetRtsDtr", path, Error()));
            }
            if (_confirms)
            {
                _confirms = false;
                AppLog.Write("cw-key: the serial driver can't report RTS/DTR: key-ups are not confirmed");
            }
            return;
        }
        if ((lines & Bit) != 0 != inverted)
        {
            throw new IOException(Loc.F("modemLineCWKeyer.theLineStillReads", path));
        }
    }

    public void Reopen() => Open();

    public void Close()
    {
        if (_file < 0)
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
        Shut();
    }

    private void Set(uint request, int bits)
    {
        if (_file < 0)
        {
            throw new IOException(Loc.S("posixSerialPort.portClosed"));
        }
        if (Control(_file, request, ref bits) != 0)
        {
            throw new IOException(Loc.F("posixSerialPort.cantSetRtsDtr", path, Error()));
        }
    }

    private void Shut()
    {
        if (_file >= 0)
        {
            CloseFile(_file);
            _file = -1;
        }
    }

    private static string Error() => Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError());
}
