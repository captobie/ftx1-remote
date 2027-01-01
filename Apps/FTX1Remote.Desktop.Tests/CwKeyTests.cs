using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using FTX1Remote.Desktop.CwKeying;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.CwKey;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// A key at this computer, through the window. The keying service and the radio are
/// stand-ins.
public sealed partial class CwKeyTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;
    private readonly FakeMidi _midi = new();
    private readonly FakeOutput _sidetone = new();
    private readonly FakeKeyingService _service = new();

    public void Dispose()
    {
        _service.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    internal sealed class FakeMidi : ICwMidiInput
    {
        private volatile Action<byte, bool, double>? _onNote;
        public volatile string[] Present = [];
        public string? Opened;
        public IReadOnlyList<string> Devices() => Present;

        public string? Open(string name, Action<byte, bool, double> onNote)
        {
            Opened = name;
            _onNote = onNote;
            return null;
        }

        public void Close() => _onNote = null;
        public void Dispose() => Close();
        public void Note(byte note, bool down) => _onNote?.Invoke(note, down, CwMonotonicClock.Shared.Now());
    }

    /// Says it is armed, and records what comes.
    internal sealed class FakeKeyingService : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<string> _keys = [];
        public volatile int Hellos, Byes;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public string[] Keys { get { lock (_keys) return [.. _keys]; } }

        public FakeKeyingService()
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        using var client = await _listener.AcceptTcpClientAsync();
                        using var reader = new StreamReader(client.GetStream());
                        while (await reader.ReadLineAsync() is { } line)
                        {
                            var message = JsonNode.Parse(line)!;
                            switch ((string?)message["type"])
                            {
                                case "cw_hello":
                                    Hellos++;
                                    await client.GetStream().WriteAsync("""{"type":"cw_status","armed":true,"keyed":false,"holder":true,"cutoff":null,"latched":null,"error":null,"playoutDelayMs":300}"""u8.ToArray());
                                    await client.GetStream().WriteAsync("\n"u8.ToArray());
                                    break;
                                case "cw_bye":
                                    Byes++;
                                    break;
                                case "cw":
                                    lock (_keys) _keys.Add((string)message["state"]!);
                                    break;
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
                {
                }
            });
        }

        public void Dispose() => _listener.Dispose();
    }

    private Task RunAsync(Func<MainWindow, CwKeyWindow, Task> test) => Ui.RunAsync(async () =>
    {
        using var radio = new FakeRigctld();
        var settings = DesktopSettings.Load(Path.Combine(_folder, "settings.json"));
        settings.Host = "127.0.0.1";
        var window = new MainWindow(settings, radio.Port, output: new FakeOutput(), audioPort: 1,
            key: new CwKeyParts(_midi, path => new LinuxSerialPort(path), _sidetone, _service.Port));
        window.Show();
        window.Click(window.Find<Button>("CwKeyButton"));
        try
        {
            await test(window, window.CwKeyWindow!);
        }
        finally
        {
            window.Close();
            await Ui.UntilAsync(() => !window.IsVisible, "the window to close");
        }
    });

    private async Task ReadyAsync(MainWindow window, CwKeyWindow key)
    {
        _midi.Present = ["Some piano", "HaliKey MIDI"];
        await Ui.UntilAsync(() => window.CwKey.Snapshot.Link.IsConnected, "the MIDI key");
        Assert.Equal("HaliKey MIDI", _midi.Opened);
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => window.Session.IsConnected, "the radio");
        window.Find<ToggleButton>("TransmitButton").IsChecked = true;
        await Ui.UntilAsync(() => window.CwKey.BlockReason is null, "the transmit gate");
        key.Armed.IsChecked = true;
        await Ui.UntilAsync(() => window.CwKey.Snapshot is { Armed: true, Cutoff: null }, "the keying service");
    }

    [Fact]
    public Task APaddleKeysAndTheLockStopsIt() => RunAsync(async (window, key) =>
    {
        await ReadyAsync(window, key);
        key.Picture("cw-key");
        window.Picture("main-cw-key");
        _midi.Note(CwMidiKeySource.TipNote, true);
        await Ui.UntilAsync(() => _sidetone.Level > 0.1, "the sidetone");
        await Task.Delay(20);
        _midi.Note(CwMidiKeySource.TipNote, false);
        // One dit, or a few when a busy computer releases the paddle late.
        await Task.Delay(300);
        await Ui.UntilAsync(() => _service.Keys.Length >= 2 && _service.Keys[^1] == "up", "the dit");
        var dits = _service.Keys;
        Assert.Equal(dits.Select((_, i) => i % 2 == 0 ? "down" : "up"), dits);
        await Task.Delay(300);
        Assert.Equal(dits.Length, _service.Keys.Length);

        _midi.Note(CwMidiKeySource.RingNote, true);
        await Ui.UntilAsync(() => _service.Keys.Length > dits.Length, "a dah");
        window.Find<ToggleButton>("TransmitButton").IsChecked = false;
        await Ui.UntilAsync(() => _service.Byes == 1, "the session's end");
        Assert.True(key.Cutoff.IsVisible);
    });

    [Fact]
    public Task UnpluggingDisconnectingAndClosingEndTheSession() => RunAsync(async (window, key) =>
    {
        await ReadyAsync(window, key);
        _midi.Present = [];
        await Ui.UntilAsync(() => _service.Byes == 1 && !window.CwKey.Snapshot.Link.IsConnected, "the unplugging");
        await Ui.UntilAsync(() => !_sidetone.IsRunning, "the sidetone's end");
        _midi.Present = ["HaliKey MIDI"];
        await Ui.UntilAsync(() => _service.Hellos == 2 && _sidetone.IsRunning, "plugging it in again");

        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => _service.Byes == 2, "the radio's link going");
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => _service.Hellos == 3, "a new session");
        window.Close();
        await Ui.UntilAsync(() => _service.Byes == 3, "closing");
        Assert.Null(window.CwKeyWindow);
    });

    [Fact]
    public Task SettingsAreSavedAndDisarm() => RunAsync(async (window, key) =>
    {
        await ReadyAsync(window, key);
        key.KeyType.SelectedIndex = 1;
        await Ui.UntilAsync(() => !window.CwKey.Snapshot.Armed, "disarming");
        key.Speed.Value = 28;
        key.InputKind.SelectedIndex = 0;
        var saved = DesktopSettings.Load(Path.Combine(_folder, "settings.json")).CwKey;
        Assert.Equal((CwKeyType.Straight, 28, false), (saved.KeyType, saved.KeyerWpm, saved.UseMidi));
        // Without a port there is nothing to arm.
        key.Armed.IsChecked = true;
        Assert.False(key.Armed.IsChecked);
    });

    [LibraryImport("libc", EntryPoint = "posix_openpt")] private static partial int OpenPty(int flags);
    [LibraryImport("libc", EntryPoint = "grantpt")] private static partial int GrantPty(int file);
    [LibraryImport("libc", EntryPoint = "unlockpt")] private static partial int UnlockPty(int file);
    [LibraryImport("libc", EntryPoint = "ptsname")] private static partial nint PtyName(int file);

    [Fact]
    public async Task ReadsAnArduinoAndNoticesItGoing()
    {
        var file = OpenPty(2 | 0x100);
        Assert.True(file >= 0 && GrantPty(file) == 0 && UnlockPty(file) == 0);
        var path = Marshal.PtrToStringUTF8(PtyName(file))!;
        var device = new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(file, true), FileAccess.ReadWrite, 0);
        var events = new List<CwKeySourceEvent>();
        var source = new SerialCwKeySource(path, p => new LinuxSerialPort(p));
        source.Event += e => { lock (events) events.Add(e); };
        source.Start();
        await SeenAsync(e => e.Link?.Phase == CwKeyLinkPhase.Opening);
        device.Write("I,CWKEY,1\r\nD,1000\r\nU,"u8);
        device.Write("1060\r\n"u8);
        await SeenAsync(e => e.Link is { IsConnected: true, DeviceId: "CWKEY" });
        await SeenAsync(e => e.Line is { Kind: CwKeyLineKind.KeyUp, DeviceMs: 1060u });
        source.Send("W20");
        var buffer = new byte[16];
        Assert.Equal("W20\n", Encoding.ASCII.GetString(buffer, 0, device.Read(buffer)));
        device.Dispose();
        await SeenAsync(e => e.Link?.Phase == CwKeyLinkPhase.Failed);
        source.Stop();

        Task SeenAsync(Func<CwKeySourceEvent, bool> wanted) => Ui.UntilAsync(() => { lock (events) return events.Any(wanted); }, "an event");
    }

    /// Only where there is an ALSA sequencer: not in WSL.
    private sealed class SequencerFact : FactAttribute
    {
        public SequencerFact()
        {
            try
            {
                using var _ = File.OpenHandle("/dev/snd/seq");
            }
            catch (Exception)
            {
                Skip = "no ALSA sequencer here";
            }
        }
    }

    [SequencerFact]
    public async Task HearsAMidiKeyThroughAlsa()
    {
        using var input = new AlsaMidiInput();
        Assert.DoesNotContain("HaliKey stand-in", input.Devices());
        var notes = new List<(byte, bool, double)>();
        using (var key = new VirtualMidiKey("HaliKey stand-in"))
        {
            Assert.Contains("HaliKey stand-in", input.Devices());
            Assert.Null(input.Open("HaliKey stand-in", (note, down, at) => { lock (notes) notes.Add((note, down, at)); }));
            Assert.Single(input.Devices(), name => name.Contains("stand-in"));
            var delays = new List<double>();
            for (var i = 0; i < 40; i++)
            {
                var sent = CwMonotonicClock.Shared.Now();
                // A HaliKey's Note On may have velocity 0.
                key.Send((byte)(20 + i / 2 % 2), down: i % 2 == 0, velocity: 0);
                await Ui.UntilAsync(() => { lock (notes) return notes.Count == i + 1; }, "a note");
                delays.Add(notes[i].Item3 - sent);
            }
            Assert.Equal([(20, true), (20, false), (21, true), (21, false)], notes.Take(4).Select(n => (n.Item1, n.Item2)));
            delays.Sort();
            Assert.True(delays[20] < 0.005, $"median {delays[20] * 1000:0.00} ms");
        }
        Assert.DoesNotContain("HaliKey stand-in", input.Devices());
        input.Close();
    }

    private sealed class VirtualMidiKey : IDisposable
    {
        private readonly nint _seq;
        private readonly int _port;

        public VirtualMidiKey(string name)
        {
            Assert.True(SeqOpen(out _seq, "default", 1, 0) >= 0);
            SetClientName(_seq, name);
            _port = CreatePort(_seq, name, 1 | 32, 2 | 1 << 20);
        }

        public unsafe void Send(byte note, bool down, byte velocity)
        {
            var at = stackalloc byte[28];
            new Span<byte>(at, 28).Clear();
            at[0] = down ? (byte)6 : (byte)7;
            at[3] = 253;             // straight through, no queue
            at[13] = (byte)_port;
            at[14] = 254;            // to the subscribers
            at[15] = 253;
            at[17] = note;
            at[18] = velocity;
            Assert.True(OutputDirect(_seq, (nint)at) >= 0);
        }

        public void Dispose() => SeqClose(_seq);
    }

    [LibraryImport("libasound.so.2", EntryPoint = "snd_seq_open", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SeqOpen(out nint seq, string name, int streams, int mode);
    [LibraryImport("libasound.so.2", EntryPoint = "snd_seq_close")]
    private static partial int SeqClose(nint seq);
    [LibraryImport("libasound.so.2", EntryPoint = "snd_seq_set_client_name", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetClientName(nint seq, string name);
    [LibraryImport("libasound.so.2", EntryPoint = "snd_seq_create_simple_port", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int CreatePort(nint seq, string name, uint capabilities, uint type);
    [LibraryImport("libasound.so.2", EntryPoint = "snd_seq_event_output_direct")]
    private static partial int OutputDirect(nint seq, nint sequencerEvent);
}
