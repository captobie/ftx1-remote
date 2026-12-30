namespace FTX1RemoteWindows.Services.CwKey;

/// The system's MIDI inputs, and at most one open one.
public interface ICwMidiInput : IDisposable
{
    /// The names of the inputs that are there now. From any thread.
    IReadOnlyList<string> Devices();
    /// Null, or why it can't be opened. onNote gets the note, down (Note On, whatever
    /// its velocity) and when it came (ICwHostClock seconds), on a thread of the
    /// input's; it may only hand the note over.
    string? Open(string name, Action<byte, bool, double> onNote);
    void Close();
}

/// A contact-only MIDI key interface (HaliKey MIDI, or anything speaking
/// MoMIDI) as a key source — Swift's CWMIDIKeySource. The iambic
/// keyer (CwSoftKeyer) runs here and its output is reported as the same lines
/// the Arduino interface sends, and it takes the same host commands, so the
/// playout, safety, feedback check and the Pi's keyer don't change.
///
/// Note 20 is the jack's tip, 21 the ring, 30 a straight key; 31 (PTT) is
/// ignored. Any channel. Note On is down whatever its velocity, Note Off up.
public sealed class CwMidiKeySource : ICwKeySource, IDisposable
{
    public const byte TipNote = 20;
    public const byte RingNote = 21;
    public const byte StraightNote = 30;
    /// What "" (automatic) looks for in a device's name.
    public const string AutomaticName = "HaliKey";
    public const double HeartbeatInterval = 0.25;

    public event Action<CwKeySourceEvent>? Event;

    private readonly Action<bool> _onKey;
    private readonly ICwHostClock _clock = CwMonotonicClock.Shared;
    private readonly CwKeyThread _thread;
    private readonly ICwMidiInput _input;

    // Thread-confined.
    private readonly CwSoftKeyer _keyer = new();
    private string _deviceName;
    private bool _running;
    private bool _sidetoneOn = true;
    /// The open device, null for none; and which opening it is, so a note from an
    /// earlier one is dropped.
    private string? _connectedName;
    private int _opening;
    private string? _loggedError;
    private CwKeyLinkState _link = CwKeyLinkState.Closed;
    private double _nextHeartbeat;

    /// deviceName is a device's name, or "" for the first that looks like a
    /// HaliKey. onKey gets the keyer's own output at once (for the sidetone),
    /// on the source's thread.
    public CwMidiKeySource(ICwMidiInput input, string deviceName, Action<bool>? onKey = null)
    {
        _input = input;
        _deviceName = deviceName;
        _onKey = onKey ?? (_ => { });
        _thread = new CwKeyThread("cw-midi-key", TimerFired);
    }

    public void Start() => _thread.Post(() =>
    {
        if (_running)
        {
            return;
        }
        _running = true;
        Report(CwKeyLinkState.Opening);
        _nextHeartbeat = _clock.Now();
        Reschedule();
    });

    public void Stop() => _thread.Post(() =>
    {
        _running = false;
        Disconnect();
        Report(CwKeyLinkState.Closed);
        _thread.Schedule(null);
    });

    public void SetDevice(string name) => _thread.Post(() =>
    {
        if (name == _deviceName)
        {
            return;
        }
        _deviceName = name;
        if (!_running)
        {
            return;
        }
        Disconnect();
        Report(CwKeyLinkState.Opening);
        Look(_clock.Now());
        Reschedule();
    });

    public void SetKeyType(CwKeyType type) => _thread.Post(() =>
    {
        Emit(_keyer.SetKeyType(type, _clock.Now()));
        Reschedule();
    });

    /// The Arduino sketch's host commands: W&lt;wpm&gt;, MA/MB, R0/R1, T0/T1, ?.
    public void Send(string command) => _thread.Post(() =>
    {
        switch (command.Length > 0 ? command[0] : ' ')
        {
            case 'W':
                if (int.TryParse(command.AsSpan(1), out var wpm) && wpm is >= 5 and <= 50) _keyer.Wpm = wpm;
                break;
            case 'M':
                if (command == "MA") _keyer.IambicModeB = false;
                if (command == "MB") _keyer.IambicModeB = true;
                break;
            case 'R': _keyer.PaddleReversed = command == "R1"; break;
            case 'T': _sidetoneOn = command != "T0"; break;
            case '?': break;
            default: return;
        }
        if (_link.IsConnected)
        {
            SendStatus(_clock.Now());
        }
    });

    public void Dispose()
    {
        _thread.Invoke(() =>
        {
            _running = false;
            Disconnect();
        });
        _thread.Dispose();
        _input.Dispose();
    }

    private void Received(int opening, byte note, bool down, double time)
    {
        if (!_running || !_link.IsConnected || opening != _opening)
        {
            return;
        }
        CwKeyContact contact;
        switch (note)
        {
            case TipNote: contact = CwKeyContact.Tip; break;
            case RingNote: contact = CwKeyContact.Ring; break;
            case StraightNote: contact = CwKeyContact.Straight; break;
            default: return;
        }
        var now = _clock.Now();
        // Anything implausible is taken as now.
        if (time > now || now - time > 1)
        {
            time = now;
        }
        Emit(_keyer.Contact(contact, down, time));
        Reschedule();
    }

    private void TimerFired()
    {
        if (!_running)
        {
            return;
        }
        var now = _clock.Now();
        Emit(_keyer.Advance(now));
        if (now >= _nextHeartbeat)
        {
            _nextHeartbeat = now + HeartbeatInterval;
            Look(now);
            if (_link.IsConnected)
            {
                Event?.Invoke(CwKeySourceEvent.Received(CwKeyLine.Heartbeat(Milliseconds(now)), now));
            }
        }
        Reschedule();
    }

    private void Reschedule()
    {
        if (_running)
        {
            _thread.Schedule(CwDeadline.Earliest(_nextHeartbeat, _keyer.NextDeadline));
        }
    }

    /// Connects to the wanted device, or notices it has gone.
    private void Look(double now)
    {
        var name = _input.Devices().FirstOrDefault(name => _deviceName.Length == 0
            ? name.Contains(AutomaticName, StringComparison.OrdinalIgnoreCase)
            : name == _deviceName);
        if (_connectedName is not null)
        {
            if (name == _connectedName)
            {
                return;
            }
            Disconnect();
            Report(CwKeyLinkState.Failed(Loc.S("cwMidiKeySource.disconnected")));
            AppLog.Write("cw-key: MIDI key disconnected");
        }
        string? error = null;
        if (name is not null)
        {
            var opening = ++_opening;
            error = _input.Open(name, (note, down, time) => _thread.Post(() => Received(opening, note, down, time)));
        }
        if (name is null || error is not null)
        {
            if (error is not null && error != _loggedError)
            {
                AppLog.Write($"cw-key: can't open the MIDI key {name}: {error}");
            }
            _loggedError = error;
            if (_link.Phase == CwKeyLinkPhase.Opening)
            {
                Report(CwKeyLinkState.Failed(Loc.S("cwMidiKeySource.notFound")));
            }
            return;
        }
        _connectedName = name;
        _loggedError = null;
        AppLog.Write($"cw-key: MIDI key connected: {_connectedName}");
        Report(CwKeyLinkState.Connected(_connectedName, 1));
        Event?.Invoke(CwKeySourceEvent.Received(CwKeyLine.Banner("MIDI", 1), now));
        SendStatus(now);
    }

    private void Disconnect()
    {
        if (_connectedName is not null)
        {
            _input.Close();
        }
        _connectedName = null;
        _opening++;
        Emit(_keyer.Reset(_clock.Now()));
    }

    private void SendStatus(double now)
    {
        var status = new CwKeyDeviceStatus(_keyer.Wpm, _keyer.IambicModeB, _keyer.PaddleReversed, _sidetoneOn, Milliseconds(now));
        Event?.Invoke(CwKeySourceEvent.Received(CwKeyLine.DeviceStatus(status), now));
    }

    private void Emit(List<CwSoftKeyer.Transition> transitions)
    {
        foreach (var transition in transitions)
        {
            _onKey(transition.Down);
            if (!_link.IsConnected)
            {
                continue;
            }
            var ms = Milliseconds(transition.Time);
            Event?.Invoke(CwKeySourceEvent.Received(
                transition.Down ? CwKeyLine.KeyDown(ms) : CwKeyLine.KeyUp(ms), _clock.Now()));
        }
    }

    private void Report(CwKeyLinkState state)
    {
        if (state == _link)
        {
            return;
        }
        _link = state;
        Event?.Invoke(CwKeySourceEvent.Changed(state));
    }

    private static uint Milliseconds(double seconds) => unchecked((uint)(long)(seconds * 1000));
}

/// Several key sources behind one: only the selected one runs and is heard.
/// Switching reports Closed first, so the driver releases what the old one
/// held. Start/Stop may be repeated (a new driver after a mode change).
public sealed class CwSelectableKeySource : ICwKeySource
{
    public event Action<CwKeySourceEvent>? Event;

    private readonly ICwKeySource[] _sources;
    private readonly object _lock = new();
    private int _selected;
    private bool _running;

    public CwSelectableKeySource(ICwKeySource[] sources, int selected = 0)
    {
        _sources = sources;
        _selected = selected;
        for (var i = 0; i < sources.Length; i++)
        {
            var index = i;
            sources[i].Event += sourceEvent => Forward(sourceEvent, index);
        }
    }

    public void Start()
    {
        lock (_lock)
        {
            _running = true;
        }
        _sources[_selected].Start();
    }

    public void Stop()
    {
        lock (_lock)
        {
            _running = false;
        }
        _sources[_selected].Stop();
        Event?.Invoke(CwKeySourceEvent.Changed(CwKeyLinkState.Closed));
    }

    public void Select(int index)
    {
        int old;
        bool running;
        lock (_lock)
        {
            if (index == _selected || index < 0 || index >= _sources.Length)
            {
                return;
            }
            old = _selected;
            _selected = index;
            running = _running;
        }
        _sources[old].Stop();
        Event?.Invoke(CwKeySourceEvent.Changed(CwKeyLinkState.Closed));
        if (running)
        {
            _sources[index].Start();
        }
    }

    /// Outside the lock, so a source holding its own can't deadlock with us.
    private void Forward(CwKeySourceEvent sourceEvent, int index)
    {
        lock (_lock)
        {
            if (index != _selected || !_running)
            {
                return;
            }
        }
        Event?.Invoke(sourceEvent);
    }
}
