import Foundation

/// What is plugged into a contact-only interface (HaliKey): it can't tell,
/// so the operator says.
public enum CWKeyType: String, CaseIterable, Sendable {
    /// Tip = dit, ring = dah, sent through the iambic keyer.
    case paddle
    /// Tip = the key itself.
    case straight
}

/// One switch on such an interface.
public enum CWKeyContact: Sendable, Equatable {
    /// The jack's tip (MoMIDI note 20): dit, or the straight key.
    case tip
    /// The jack's ring (note 21): dah.
    case ring
    /// A straight key the interface reports as one (note 30).
    case straight
}

/// The key interface sketch's contact filter (`cw_keyer.ino`): a change on
/// a contact that has been still for `quiet` is taken at once (no added
/// delay); anything sooner is bounce, and the contact's state is taken once
/// it has been still that long.
public struct CWContactDebouncer: Sendable {
    public static let defaultQuiet = 0.010

    public var quiet: Double
    public private(set) var pressed = false
    private var raw = false
    private var lastChange = -Double.infinity

    public init(quiet: Double = defaultQuiet) {
        self.quiet = quiet
    }

    /// The new state, if this reading changes it now.
    public mutating func input(_ reading: Bool, at time: Double) -> Bool? {
        guard reading != raw else { return nil }
        let wasQuiet = time - lastChange >= quiet
        raw = reading
        lastChange = time
        guard wasQuiet, reading != pressed else { return nil }
        pressed = reading
        return reading
    }

    /// When a held-back change is due, nil if none.
    public var deadline: Double? {
        raw == pressed ? nil : lastChange + quiet
    }

    public mutating func tick(now: Double) {
        if let deadline, now >= deadline { pressed = raw }
    }
}

/// The iambic keyer and straight key of the Arduino sketch, for interfaces
/// that only report their contacts. Pure value type: the caller passes
/// times in (seconds, any monotonic base) and calls `advance` by
/// `nextDeadline`. Every output change carries the time it was *due*, so a
/// late timer doesn't stretch elements.
public struct CWSoftKeyer: Sendable {
    public struct Transition: Sendable, Equatable {
        public var down: Bool
        public var time: Double

        public init(down: Bool, time: Double) {
            self.down = down
            self.time = time
        }
    }

    private enum Phase: Sendable { case idle, element, gap }

    public var wpm = 20
    public var iambicModeB = true
    public var paddleReversed = false
    public private(set) var keyType: CWKeyType = .paddle

    private var tip = CWContactDebouncer()
    private var ring = CWContactDebouncer()
    private var straight = CWContactDebouncer()

    private var phase = Phase.idle
    private var currentIsDit = false
    private var lastWasDit = false
    private var ditMemory = false
    private var dahMemory = false
    private var phaseEnd = 0.0
    /// The combined output.
    public private(set) var keyed = false
    private var latest = -Double.infinity

    public init() {}

    private var unit: Double { 1.2 / Double(max(wpm, 1)) }

    private var ditPaddle: Bool { keyType == .paddle && (paddleReversed ? ring.pressed : tip.pressed) }
    private var dahPaddle: Bool { keyType == .paddle && (paddleReversed ? tip.pressed : ring.pressed) }
    private var straightDown: Bool { straight.pressed || (keyType == .straight && tip.pressed) }

    public var nextDeadline: Double? {
        [tip.deadline, ring.deadline, straight.deadline, phase == .idle ? nil : phaseEnd].compactMap { $0 }.min()
    }

    public mutating func setKeyType(_ type: CWKeyType, at time: Double) -> [Transition] {
        guard type != keyType else { return [] }
        let released = reset(at: time)
        keyType = type
        return released
    }

    /// A contact closed or opened at `time`.
    public mutating func contact(_ contact: CWKeyContact, pressed: Bool, at time: Double) -> [Transition] {
        var out = advance(to: time)
        let now = max(time, latest)
        latest = now
        let changed: Bool
        switch contact {
        case .tip: changed = tip.input(pressed, at: now) != nil
        case .ring: changed = ring.input(pressed, at: now) != nil
        case .straight: changed = straight.input(pressed, at: now) != nil
        }
        if changed { react(at: now, into: &out) }
        return out
    }

    /// Plays everything due by `now`, in order.
    public mutating func advance(to now: Double) -> [Transition] {
        var out: [Transition] = []
        while let due = nextDeadline, due <= now {
            latest = max(latest, due)
            tip.tick(now: due)
            ring.tick(now: due)
            straight.tick(now: due)
            if phase != .idle, due >= phaseEnd { endPhase() }
            react(at: due, into: &out)
        }
        latest = max(latest, now)
        return out
    }

    /// Releases everything (the interface went away, or a new key type).
    public mutating func reset(at time: Double) -> [Transition] {
        tip = CWContactDebouncer()
        ring = CWContactDebouncer()
        straight = CWContactDebouncer()
        phase = .idle
        ditMemory = false
        dahMemory = false
        latest = max(latest, time)
        var out: [Transition] = []
        output(at: latest, into: &out)
        return out
    }

    // MARK: - Keyer

    private mutating func react(at time: Double, into out: inout [Transition]) {
        switch phase {
        case .idle:
            // A squeeze from idle starts with a dit.
            if ditPaddle || dahPaddle { startElement(dit: ditPaddle, at: time) }
        case .element:
            // Mode B remembers the opposite paddle.
            if iambicModeB {
                if currentIsDit, dahPaddle { dahMemory = true }
                if !currentIsDit, ditPaddle { ditMemory = true }
            }
        case .gap:
            if iambicModeB {
                if lastWasDit, dahPaddle { dahMemory = true }
                if !lastWasDit, ditPaddle { ditMemory = true }
            }
        }
        output(at: time, into: &out)
    }

    private mutating func startElement(dit: Bool, at start: Double) {
        phase = .element
        currentIsDit = dit
        phaseEnd = start + (dit ? 1 : 3) * unit
        if dit { ditMemory = false } else { dahMemory = false }
    }

    private mutating func endPhase() {
        switch phase {
        case .idle:
            break
        case .element:
            lastWasDit = currentIsDit
            phase = .gap
            phaseEnd += unit
        case .gap:
            // Prefer the opposite element, else repeat.
            let next: Bool?
            if lastWasDit {
                next = dahMemory || dahPaddle ? false : (ditPaddle ? true : nil)
            } else {
                next = ditMemory || ditPaddle ? true : (dahPaddle ? false : nil)
            }
            if let next {
                startElement(dit: next, at: phaseEnd)
            } else {
                phase = .idle
                ditMemory = false
                dahMemory = false
            }
        }
    }

    private mutating func output(at time: Double, into out: inout [Transition]) {
        let down = phase == .element || straightDown
        guard down != keyed else { return }
        keyed = down
        out.append(Transition(down: down, time: time))
    }
}
