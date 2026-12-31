using System.Runtime.InteropServices;

namespace FTX1RemoteWindows.Services.CwKey;

/// MIDI inputs on Linux, through ALSA's sequencer, which other programs can use at the same
/// time (the raw device can be opened only once).
public sealed partial class AlsaMidiInput : ICwMidiInput
{
    private const string Library = "libasound.so.2";
    private const int OpenInput = 2;
    private const int NonBlocking = 1;
    private const uint CanRead = 1, CanWrite = 2, CanSubscribeRead = 32, CanSubscribeWrite = 64;
    private const uint MidiPort = 2, ApplicationPort = 1 << 20;
    private const byte NoteOn = 6, NoteOff = 7;
    /// The kernel's own: timer/announcements, and the loopback.
    private const int SystemClient = 0, ThroughClient = 14;

    [LibraryImport(Library, EntryPoint = "snd_seq_open", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SeqOpen(out nint seq, string name, int streams, int mode);
    [LibraryImport(Library, EntryPoint = "snd_seq_close")]
    private static partial int SeqClose(nint seq);
    [LibraryImport(Library, EntryPoint = "snd_seq_client_id")]
    private static partial int ClientId(nint seq);
    [LibraryImport(Library, EntryPoint = "snd_seq_set_client_name", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetClientName(nint seq, string name);
    [LibraryImport(Library, EntryPoint = "snd_seq_create_simple_port", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int CreatePort(nint seq, string name, uint capabilities, uint type);
    [LibraryImport(Library, EntryPoint = "snd_seq_connect_from")]
    private static partial int ConnectFrom(nint seq, int port, int fromClient, int fromPort);
    [LibraryImport(Library, EntryPoint = "snd_seq_event_input")]
    private static partial int EventInput(nint seq, out nint sequencerEvent);
    [LibraryImport(Library, EntryPoint = "snd_seq_poll_descriptors")]
    private static partial int PollDescriptors(nint seq, ref PollFd descriptors, uint space, short events);
    [LibraryImport(Library, EntryPoint = "snd_seq_client_info_malloc")]
    private static partial int NewClientInfo(out nint info);
    [LibraryImport(Library, EntryPoint = "snd_seq_client_info_free")]
    private static partial void FreeClientInfo(nint info);
    [LibraryImport(Library, EntryPoint = "snd_seq_client_info_set_client")]
    private static partial void SetClient(nint info, int client);
    [LibraryImport(Library, EntryPoint = "snd_seq_client_info_get_client")]
    private static partial int GetClient(nint info);
    [LibraryImport(Library, EntryPoint = "snd_seq_client_info_get_name")]
    private static partial nint GetClientName(nint info);
    [LibraryImport(Library, EntryPoint = "snd_seq_query_next_client")]
    private static partial int NextClient(nint seq, nint info);
    [LibraryImport(Library, EntryPoint = "snd_seq_port_info_malloc")]
    private static partial int NewPortInfo(out nint info);
    [LibraryImport(Library, EntryPoint = "snd_seq_port_info_free")]
    private static partial void FreePortInfo(nint info);
    [LibraryImport(Library, EntryPoint = "snd_seq_port_info_set_client")]
    private static partial void SetPortClient(nint info, int client);
    [LibraryImport(Library, EntryPoint = "snd_seq_port_info_set_port")]
    private static partial void SetPort(nint info, int port);
    [LibraryImport(Library, EntryPoint = "snd_seq_port_info_get_port")]
    private static partial int GetPort(nint info);
    [LibraryImport(Library, EntryPoint = "snd_seq_port_info_get_capability")]
    private static partial uint GetCapability(nint info);
    [LibraryImport(Library, EntryPoint = "snd_seq_query_next_port")]
    private static partial int NextPort(nint seq, nint info);

    [LibraryImport(Library, EntryPoint = "snd_strerror")]
    private static partial nint ErrorText(int error);

    private static string Error(int error) => Marshal.PtrToStringUTF8(ErrorText(error)) ?? $"error {error}";

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int File;
        public short Events, Returned;
    }

    [LibraryImport("libc", EntryPoint = "poll")]
    private static partial int Poll(ref PollFd descriptors, nuint count, int milliseconds);

    private readonly object _lock = new();
    /// Kept open for looking around: a device plugged in is noticed by asking again.
    private nint _list;
    private bool _noSequencer;
    private const string SequencerDevice = "/dev/snd/seq";
    private volatile Reader? _reader;

    public IReadOnlyList<string> Devices()
    {
        lock (_lock)
        {
            return [.. Ports().Select(port => port.Name)];
        }
    }

    /// The ports that can be listened to. A device with several names each.
    private List<(int Client, int Port, string Name)> Ports()
    {
        var found = new List<(int Client, int Port, string Name)>();
        if (!OpenList())
        {
            return found;
        }
        NewClientInfo(out var client);
        NewPortInfo(out var port);
        SetClient(client, -1);
        while (NextClient(_list, client) >= 0)
        {
            var id = GetClient(client);
            if (id is SystemClient or ThroughClient || id == ClientId(_list) || id == _reader?.Client)
            {
                continue;
            }
            var name = Marshal.PtrToStringUTF8(GetClientName(client)) ?? "?";
            SetPortClient(port, id);
            SetPort(port, -1);
            var ports = new List<int>();
            while (NextPort(_list, port) >= 0)
            {
                if ((GetCapability(port) & (CanRead | CanSubscribeRead)) == (CanRead | CanSubscribeRead))
                {
                    ports.Add(GetPort(port));
                }
            }
            found.AddRange(ports.Select((number, i) => (id, number, i == 0 ? name : $"{name} ({i + 1})")));
        }
        FreePortInfo(port);
        FreeClientInfo(client);
        return found;
    }

    private bool OpenList()
    {
        if (_list != 0)
        {
            return true;
        }
        string problem;
        // ALSA prints an error of its own on every try, so it isn't asked in vain (WSL has none).
        if (!File.Exists(SequencerDevice))
        {
            problem = $"no {SequencerDevice}";
        }
        else try
        {
            var error = SeqOpen(out _list, "default", OpenInput, NonBlocking);
            if (error >= 0)
            {
                SetClientName(_list, "FTX1 Remote");
                _noSequencer = false;
                return true;
            }
            problem = Error(error);
        }
        catch (DllNotFoundException)
        {
            problem = "libasound is missing";
        }
        _list = 0;
        if (!_noSequencer)
        {
            _noSequencer = true;
            AppLog.Write($"midi: no ALSA sequencer: {problem}");
        }
        return false;
    }

    public string? Open(string name, Action<byte, bool, double> onNote)
    {
        lock (_lock)
        {
            Close();
            var at = Ports().FirstOrDefault(port => port.Name == name);
            if (at.Name is null)
            {
                return "it is gone";
            }
            var error = SeqOpen(out var seq, "default", OpenInput, NonBlocking);
            if (error < 0)
            {
                return Error(error);
            }
            SetClientName(seq, "FTX1 Remote CW Key");
            error = CreatePort(seq, "key", CanWrite | CanSubscribeWrite, MidiPort | ApplicationPort);
            if (error >= 0)
            {
                error = ConnectFrom(seq, error, at.Client, at.Port);
            }
            if (error < 0)
            {
                SeqClose(seq);
                return Error(error);
            }
            _reader = new Reader(seq, ClientId(seq), onNote);
            return null;
        }
    }

    public void Close()
    {
        lock (_lock)
        {
            _reader?.End();
            _reader = null;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            Close();
            if (_list != 0)
            {
                SeqClose(_list);
            }
            _list = 0;
        }
    }

    /// Its thread alone uses the handle, and closes it.
    private sealed class Reader
    {
        private readonly nint _seq;
        private readonly Action<byte, bool, double> _onNote;
        private readonly Thread _thread;
        private volatile bool _end;

        public int Client { get; }

        public Reader(nint seq, int client, Action<byte, bool, double> onNote)
        {
            _seq = seq;
            Client = client;
            _onNote = onNote;
            _thread = new Thread(Run) { IsBackground = true, Name = "midi input", Priority = ThreadPriority.Highest };
            _thread.Start();
        }

        public void End()
        {
            _end = true;
            _thread.Join(TimeSpan.FromSeconds(1));
        }

        private void Run()
        {
            var descriptor = new PollFd();
            PollDescriptors(_seq, ref descriptor, 1, 1 /* POLLIN */);
            while (!_end)
            {
                if (Poll(ref descriptor, 1, 50) <= 0)
                {
                    continue;
                }
                var now = CwMonotonicClock.Shared.Now();
                // Negative: nothing more, or some were lost (the next read goes on).
                while (EventInput(_seq, out var at) >= 0 && at != 0)
                {
                    // snd_seq_event_t: the type first, the note's data from byte 16
                    // (channel, note, velocity).
                    var type = Marshal.ReadByte(at);
                    if (type is NoteOn or NoteOff)
                    {
                        _onNote(Marshal.ReadByte(at, 17), type == NoteOn, now);
                    }
                }
            }
            SeqClose(_seq);
        }
    }
}
