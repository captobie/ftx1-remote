using System.Runtime.InteropServices;

namespace FTX1RemoteWindows.Services.CwKey;

/// MIDI inputs through winmm.
public sealed class WinMmMidiInput : ICwMidiInput
{
    private const int CallbackFunction = 0x30000;
    private const uint MimData = 0x3C3;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MidiInCaps
    {
        public ushort Manufacturer, Product;
        public uint DriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        public uint Support;
    }

    private delegate void MidiInProc(IntPtr handle, uint message, IntPtr instance, IntPtr param1, IntPtr param2);

    [DllImport("winmm.dll")] private static extern uint midiInGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "midiInGetDevCapsW")]
    private static extern int midiInGetDevCaps(IntPtr device, out MidiInCaps caps, int size);
    [DllImport("winmm.dll")]
    private static extern int midiInOpen(out IntPtr handle, uint device, MidiInProc callback, IntPtr instance, int flags);
    [DllImport("winmm.dll")] private static extern int midiInStart(IntPtr handle);
    [DllImport("winmm.dll")] private static extern int midiInReset(IntPtr handle);
    [DllImport("winmm.dll")] private static extern int midiInClose(IntPtr handle);

    private readonly object _lock = new();
    private IntPtr _handle;
    /// Kept alive for winmm.
    private MidiInProc? _callback;

    public IReadOnlyList<string> Devices()
    {
        var names = new List<string>();
        for (var index = 0u; index < midiInGetNumDevs(); index++)
        {
            // An unreadable one keeps its place: Open goes by it.
            names.Add(midiInGetDevCaps((IntPtr)index, out var caps, Marshal.SizeOf<MidiInCaps>()) == 0 ? caps.Name : "?");
        }
        return names;
    }

    public string? Open(string name, Action<byte, bool, double> onNote)
    {
        lock (_lock)
        {
            Close();
            var index = Devices().ToList().IndexOf(name);
            if (index < 0)
            {
                return "it is gone";
            }
            var startedAt = 0.0;
            // winmm's thread: no winmm calls here.
            MidiInProc callback = (_, message, _, param1, param2) =>
            {
                var data = (uint)param1.ToInt64();
                if (message == MimData && (data & 0xF0) is (0x90 or 0x80))
                {
                    // winmm counts from midiInStart.
                    onNote((byte)((data >> 8) & 0x7F), (data & 0xF0) == 0x90, Volatile.Read(ref startedAt) + (uint)param2.ToInt64() / 1000.0);
                }
            };
            var error = midiInOpen(out var handle, (uint)index, callback, IntPtr.Zero, CallbackFunction);
            if (error != 0)
            {
                return $"midiInOpen: error {error}";
            }
            _callback = callback;
            _handle = handle;
            Volatile.Write(ref startedAt, CwMonotonicClock.Shared.Now());
            midiInStart(handle);
            return null;
        }
    }

    public void Close()
    {
        lock (_lock)
        {
            if (_handle != IntPtr.Zero)
            {
                midiInReset(_handle);
                midiInClose(_handle);
            }
            _handle = IntPtr.Zero;
            _callback = null;
        }
    }

    public void Dispose() => Close();
}
