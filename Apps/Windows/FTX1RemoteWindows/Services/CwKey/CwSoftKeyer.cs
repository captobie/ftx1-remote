namespace FTX1RemoteWindows.Services.CwKey;

// Swift's CWSoftKeyer: the Arduino sketch's iambic keyer and contact filter,
// for interfaces (HaliKey MIDI) that only report their contacts.

/// What is plugged into a contact-only interface: it can't tell, so the
/// operator says.
public enum CwKeyType
{
    /// Tip = dit, ring = dah, sent through the iambic keyer.
    Paddle,
    /// Tip = the key itself.
    Straight,
}

/// One switch on such an interface.
public enum CwKeyContact
{
    /// The jack's tip (MoMIDI note 20): dit, or the straight key.
    Tip,
    /// The jack's ring (note 21): dah.
    Ring,
    /// A straight key the interface reports as one (note 30).
    Straight,
}

/// A change on a contact that has been still for Quiet is taken at once;
/// anything sooner is bounce, taken once it has been still that long.
public sealed class CwContactDebouncer(double quiet = CwContactDebouncer.DefaultQuiet)
{
    public const double DefaultQuiet = 0.010;

    public bool Pressed { get; private set; }
    private bool _raw;
    private double _lastChange = double.NegativeInfinity;

    /// The new state, if this reading changes it now.
    public bool? Input(bool reading, double time)
    {
        if (reading == _raw)
        {
            return null;
        }
        var wasQuiet = time - _lastChange >= quiet;
        _raw = reading;
        _lastChange = time;
        if (!wasQuiet || reading == Pressed)
        {
            return null;
        }
        Pressed = reading;
        return reading;
    }

    /// When a held-back change is due, null if none.
    public double? Deadline => _raw == Pressed ? null : _lastChange + quiet;

    public void Tick(double now)
    {
        if (Deadline is { } due && now >= due)
        {
            Pressed = _raw;
        }
    }
}

/// The iambic keyer and straight key. The caller passes times (seconds) and
/// calls Advance by NextDeadline; each output change carries the time it was
/// due, so a late timer doesn't stretch elements.
public sealed class CwSoftKeyer
{
    public readonly record struct Transition(bool Down, double Time);

    private enum Phase { Idle, Element, Gap }

    public int Wpm { get; set; } = 20;
    public bool IambicModeB { get; set; } = true;
    public bool PaddleReversed { get; set; }
    public CwKeyType KeyType { get; private set; } = CwKeyType.Paddle;
    /// The combined output.
    public bool Keyed { get; private set; }

    private CwContactDebouncer _tip = new();
    private CwContactDebouncer _ring = new();
    private CwContactDebouncer _straight = new();
    private Phase _phase = Phase.Idle;
    private bool _currentIsDit;
    private bool _lastWasDit;
    private bool _ditMemory;
    private bool _dahMemory;
    private double _phaseEnd;
    private double _latest = double.NegativeInfinity;

    private double Unit => 1.2 / Math.Max(Wpm, 1);
    private bool DitPaddle => KeyType == CwKeyType.Paddle && (PaddleReversed ? _ring.Pressed : _tip.Pressed);
    private bool DahPaddle => KeyType == CwKeyType.Paddle && (PaddleReversed ? _tip.Pressed : _ring.Pressed);
    private bool StraightDown => _straight.Pressed || (KeyType == CwKeyType.Straight && _tip.Pressed);

    public double? NextDeadline => CwDeadline.Earliest(
        CwDeadline.Earliest(_tip.Deadline, _ring.Deadline),
        CwDeadline.Earliest(_straight.Deadline, _phase == Phase.Idle ? null : _phaseEnd));

    public List<Transition> SetKeyType(CwKeyType type, double time)
    {
        if (type == KeyType)
        {
            return [];
        }
        var released = Reset(time);
        KeyType = type;
        return released;
    }

    /// A contact closed or opened at time.
    public List<Transition> Contact(CwKeyContact contact, bool pressed, double time)
    {
        var output = Advance(time);
        var now = Math.Max(time, _latest);
        _latest = now;
        var debouncer = contact switch { CwKeyContact.Tip => _tip, CwKeyContact.Ring => _ring, _ => _straight };
        if (debouncer.Input(pressed, now) is not null)
        {
            React(now, output);
        }
        return output;
    }

    /// Plays everything due by now, in order.
    public List<Transition> Advance(double now)
    {
        var output = new List<Transition>();
        while (NextDeadline is { } due && due <= now)
        {
            _latest = Math.Max(_latest, due);
            _tip.Tick(due);
            _ring.Tick(due);
            _straight.Tick(due);
            if (_phase != Phase.Idle && due >= _phaseEnd)
            {
                EndPhase();
            }
            React(due, output);
        }
        _latest = Math.Max(_latest, now);
        return output;
    }

    /// Releases everything (the interface went away, or a new key type).
    public List<Transition> Reset(double time)
    {
        _tip = new();
        _ring = new();
        _straight = new();
        _phase = Phase.Idle;
        _ditMemory = false;
        _dahMemory = false;
        _latest = Math.Max(_latest, time);
        var output = new List<Transition>();
        Output(_latest, output);
        return output;
    }

    private void React(double time, List<Transition> output)
    {
        switch (_phase)
        {
            case Phase.Idle:
                // A squeeze from idle starts with a dit.
                if (DitPaddle || DahPaddle)
                {
                    StartElement(DitPaddle, time);
                }
                break;
            case Phase.Element:
                // Mode B remembers the opposite paddle.
                if (IambicModeB)
                {
                    if (_currentIsDit && DahPaddle) _dahMemory = true;
                    if (!_currentIsDit && DitPaddle) _ditMemory = true;
                }
                break;
            case Phase.Gap:
                if (IambicModeB)
                {
                    if (_lastWasDit && DahPaddle) _dahMemory = true;
                    if (!_lastWasDit && DitPaddle) _ditMemory = true;
                }
                break;
        }
        Output(time, output);
    }

    private void StartElement(bool dit, double start)
    {
        _phase = Phase.Element;
        _currentIsDit = dit;
        _phaseEnd = start + (dit ? 1 : 3) * Unit;
        if (dit) _ditMemory = false; else _dahMemory = false;
    }

    private void EndPhase()
    {
        if (_phase == Phase.Element)
        {
            _lastWasDit = _currentIsDit;
            _phase = Phase.Gap;
            _phaseEnd += Unit;
        }
        else if (_phase == Phase.Gap)
        {
            // Prefer the opposite element, else repeat.
            bool? nextIsDit = _lastWasDit
                ? _dahMemory || DahPaddle ? false : DitPaddle ? true : null
                : _ditMemory || DitPaddle ? true : DahPaddle ? false : null;
            if (nextIsDit is { } dit)
            {
                StartElement(dit, _phaseEnd);
            }
            else
            {
                _phase = Phase.Idle;
                _ditMemory = false;
                _dahMemory = false;
            }
        }
    }

    private void Output(double time, List<Transition> output)
    {
        var down = _phase == Phase.Element || StraightDown;
        if (down == Keyed)
        {
            return;
        }
        Keyed = down;
        output.Add(new Transition(down, time));
    }
}
