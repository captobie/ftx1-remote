using System.Runtime.InteropServices;
using System.Text;

namespace FTX1Remote.Desktop.Tests;

/// An FTX-1 at the far end of a serial cable, as far as the real rigctld needs one: a
/// pseudo-terminal, under the name the radio's first port has.
internal sealed partial class StandInRadio : IDisposable
{
    [LibraryImport("libc", EntryPoint = "posix_openpt")] private static partial int OpenMaster(int flags);
    [LibraryImport("libc", EntryPoint = "grantpt")] private static partial int Grant(int master);
    [LibraryImport("libc", EntryPoint = "unlockpt")] private static partial int Unlock(int master);
    [LibraryImport("libc", EntryPoint = "ptsname_r")] private static partial int Name(int master, [Out] byte[] name, nuint size);
    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8)] private static partial int OpenFile(string path, int flags);
    [LibraryImport("libc", EntryPoint = "read")] private static partial nint Read(int file, byte[] buffer, nuint size);
    [LibraryImport("libc", EntryPoint = "write")] private static partial nint Write(int file, byte[] buffer, nuint size);
    [LibraryImport("libc", EntryPoint = "close")] private static partial int CloseFile(int file);
    [LibraryImport("libc", EntryPoint = "tcgetattr")] private static partial int GetAttributes(int file, [Out] byte[] attributes);
    [LibraryImport("libc", EntryPoint = "tcsetattr")] private static partial int SetAttributes(int file, int when, byte[] attributes);
    [LibraryImport("libc", EntryPoint = "cfmakeraw")] private static partial void MakeRaw(byte[] attributes);

    private const int ReadWrite = 2, NoControllingTerminal = 0x100, CloseOnExec = 0x80000;

    private readonly int _master, _slave;
    private readonly List<string> _heard = [];
    private readonly Dictionary<string, string> _values = new()
    {
        ["PS"] = "1", ["AI"] = "0", ["ID"] = "0840", ["FA"] = "014250000", ["FB"] = "007100000", ["MD0"] = "2", ["MD1"] = "1",
        ["VS"] = "0", ["ST"] = "0", ["FT"] = "0", ["FR"] = "00", ["TX"] = "0", ["MX"] = "0", ["VM0"] = "00", ["VM1"] = "00",
        ["PC"] = "2010", ["KS"] = "020", ["RI0"] = "00000000", ["LK"] = "0",
    };

    /// The folder to look for it in.
    public string Folder { get; }
    public string Port { get; }
    /// Switched off, though still plugged in.
    public volatile bool IsSilent;

    public StandInRadio(string folder)
    {
        _master = OpenMaster(ReadWrite | NoControllingTerminal | CloseOnExec);
        var name = new byte[128];
        if (_master < 0 || Grant(_master) != 0 || Unlock(_master) != 0 || Name(_master, name, 128) != 0)
        {
            throw new InvalidOperationException("no pseudo-terminal");
        }
        var path = Encoding.ASCII.GetString(name).TrimEnd('\0');
        // Held open here too: without anyone at the other end the master reads errors.
        _slave = OpenFile(path, ReadWrite | NoControllingTerminal | CloseOnExec);
        var attributes = new byte[64];
        GetAttributes(_slave, attributes);
        MakeRaw(attributes);
        SetAttributes(_slave, 0, attributes);
        Folder = folder;
        Port = Path.Combine(folder, "usb-Silicon_Labs_CP2105_Dual_USB_to_UART_Bridge_Controller_TEST-if00-port0");
        File.Delete(Port);
        File.CreateSymbolicLink(Port, path);
        new Thread(Answer) { IsBackground = true }.Start();
    }

    /// Everything it was sent.
    public string[] Heard { get { lock (_heard) return [.. _heard]; } }
    public bool IsKeyed { get { lock (_heard) return _values["TX"] != "0"; } }

    private void Answer()
    {
        var buffer = new byte[256];
        var text = "";
        while (Read(_master, buffer, 256) is > 0 and var read)
        {
            text += Encoding.ASCII.GetString(buffer, 0, (int)read);
            for (int end; (end = text.IndexOf(';')) >= 0; text = text[(end + 1)..])
            {
                if (!IsSilent && Reply(text[..end]) is { } reply)
                {
                    var bytes = Encoding.ASCII.GetBytes(reply + ";");
                    Write(_master, bytes, (nuint)bytes.Length);
                }
            }
        }
    }

    private string? Reply(string command)
    {
        lock (_heard)
        {
            _heard.Add(command);
            if (_values.TryGetValue(command, out var value))
            {
                return command + value;
            }
            foreach (var name in _values.Keys)
            {
                if (command.StartsWith(name, StringComparison.Ordinal) && command.Length == name.Length + _values[name].Length)
                {
                    _values[name] = command[name.Length..];
                    return null;
                }
            }
            return "?";
        }
    }

    public void Unplug()
    {
        IsSilent = true;
        File.Delete(Port);
    }

    public void Dispose()
    {
        Unplug();
        CloseFile(_slave);
        CloseFile(_master);
    }
}
