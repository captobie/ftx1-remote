#if os(macOS) || os(iOS)
import CoreMIDI
import Foundation
import os

/// A contact-only MIDI key interface (HaliKey MIDI, or anything else
/// speaking MoMIDI, github.com/NetKeyer/MoMIDI-Spec) as a `CWKeySource`.
///
/// The interface has no keyer, so `CWSoftKeyer` runs here and its output
/// is reported as the same lines the Arduino interface sends — key down and
/// up with a millisecond time, a heartbeat every 250 ms while the device is
/// there, and a status line — and it takes the same host commands. So the
/// playout, safety, feedback check and the Pi's keyer don't change.
///
/// Note 20 is the jack's tip, 21 the ring, 30 a straight key; 31 (PTT) is
/// ignored. Any channel. Note On is down whatever its velocity (HaliKey
/// sends velocity 0 ones), Note Off is up. MoMIDI's optional timing is
/// ignored in favour of CoreMIDI's own timestamps.
public final class CWMIDIKeySource: CWKeySource, @unchecked Sendable {
    public let events: AsyncStream<CWKeySourceEvent>
    private let continuation: AsyncStream<CWKeySourceEvent>.Continuation

    public static let tipNote: UInt8 = 20
    public static let ringNote: UInt8 = 21
    public static let straightNote: UInt8 = 30
    /// What "" (automatic) looks for in a source's name.
    public static let automaticName = "HaliKey"
    public static let heartbeatInterval = 0.25

    /// The keyer's own output, at once (for the sidetone), on the source's
    /// queue.
    private let onKey: @Sendable (Bool) -> Void
    private let queue = DispatchQueue(label: "com.ftx1remote.cw-midi-key", qos: .userInteractive)
    private let clock = CWMonotonicClock()
    private let logger: Logger

    // Queue-confined.
    private var deviceName: String
    private var running = false
    private var keyer = CWSoftKeyer()
    private var sidetoneOn = true
    private var client = MIDIClientRef()
    private var port = MIDIPortRef()
    private var endpoint = MIDIEndpointRef()
    private var connectedName = ""
    private var link: CWKeyLinkState = .closed
    private var timer: DispatchSourceTimer?
    private var nextHeartbeat = 0.0

    /// `deviceName` is a source's name, or "" for the first one that looks
    /// like a HaliKey. Make this on the main thread: CoreMIDI delivers
    /// device changes to the run loop its first client was made on.
    public init(deviceName: String, logSubsystem: String, onKey: @escaping @Sendable (Bool) -> Void = { _ in }) {
        self.deviceName = deviceName
        self.onKey = onKey
        logger = Logger(subsystem: logSubsystem, category: "cw-key")
        (events, continuation) = AsyncStream.makeStream(of: CWKeySourceEvent.self)
        var newClient = MIDIClientRef()
        let status = MIDIClientCreateWithBlock("FTX1Remote CW key" as CFString, &newClient, nil)
        if status == noErr { client = newClient }
    }

    deinit {
        continuation.finish()
        if client != 0 { MIDIClientDispose(client) }
    }

    /// The names of the MIDI sources that are there now.
    public static func availableDevices() -> [String] {
        (0..<MIDIGetNumberOfSources()).compactMap { index in
            let source = MIDIGetSource(index)
            return isOnline(source) ? name(of: source) : nil
        }
    }

    public func start() {
        queue.async { [self] in
            guard !running else { return }
            running = true
            openPort()
            let timer = DispatchSource.makeTimerSource(flags: .strict, queue: queue)
            timer.setEventHandler { [weak self] in self?.timerFired() }
            self.timer = timer
            report(.opening)
            nextHeartbeat = clock.now()
            timer.schedule(deadline: .now(), leeway: .nanoseconds(0))
            timer.resume()
        }
    }

    public func stop() {
        queue.async { [self] in
            running = false
            timer?.cancel()
            timer = nil
            disconnect()
            if port != 0 { MIDIPortDispose(port) }
            port = 0
            report(.closed)
        }
    }

    public func setDevice(_ name: String) {
        queue.async { [self] in
            guard name != deviceName else { return }
            deviceName = name
            guard running else { return }
            disconnect()
            report(.opening)
            look(now: clock.now())
            reschedule()
        }
    }

    public func setKeyType(_ type: CWKeyType) {
        queue.async { [self] in
            emit(keyer.setKeyType(type, at: clock.now()))
            reschedule()
        }
    }

    /// The Arduino sketch's host commands: W<wpm>, MA/MB, R0/R1, T0/T1, ?.
    public func send(command: String) {
        queue.async { [self] in
            switch command.first {
            case "W":
                if let wpm = Int(command.dropFirst()), (5...50).contains(wpm) { keyer.wpm = wpm }
            case "M":
                if command == "MA" { keyer.iambicModeB = false }
                if command == "MB" { keyer.iambicModeB = true }
            case "R": keyer.paddleReversed = command == "R1"
            case "T": sidetoneOn = command != "T0"
            case "?": break
            default: return
            }
            if link.isConnected { sendStatus(now: clock.now()) }
        }
    }

    // MARK: - Queue-confined

    private func openPort() {
        guard client != 0, port == 0 else { return }
        var newPort = MIDIPortRef()
        let status = MIDIInputPortCreateWithProtocol(client, "key" as CFString, ._1_0, &newPort) { [weak self] list, _ in
            let notes = Self.notes(in: list)
            guard !notes.isEmpty, let self else { return }
            self.queue.async { self.received(notes) }
        }
        if status == noErr {
            port = newPort
        } else {
            logger.error("MIDI input port: \(status, privacy: .public)")
        }
    }

    private struct Note: Sendable {
        var note: UInt8
        var down: Bool
        var time: MIDITimeStamp
    }

    /// The note messages in a MIDI 1.0 event list (one 32-bit word each:
    /// type 2, group, status, channel, note, velocity).
    private static func notes(in list: UnsafePointer<MIDIEventList>) -> [Note] {
        var notes: [Note] = []
        for packet in list.unsafeSequence() {
            let time = packet.pointee.timeStamp
            for word in packet.words() {
                guard word >> 28 == 0x2 else { continue }
                let status = (word >> 20) & 0xF
                guard status == 0x9 || status == 0x8 else { continue }
                notes.append(Note(note: UInt8((word >> 8) & 0x7F), down: status == 0x9, time: time))
            }
        }
        return notes
    }

    private func received(_ notes: [Note]) {
        guard running, link.isConnected else { return }
        for note in notes {
            let contact: CWKeyContact
            switch note.note {
            case Self.tipNote: contact = .tip
            case Self.ringNote: contact = .ring
            case Self.straightNote: contact = .straight
            default: continue
            }
            let now = clock.now()
            // 0 means "now"; anything implausible is taken as now too.
            var time = note.time == 0 ? now : Self.seconds(note.time)
            if time > now || now - time > 1 { time = now }
            emit(keyer.contact(contact, pressed: note.down, at: time))
        }
        reschedule()
    }

    private func timerFired() {
        guard running else { return }
        let now = clock.now()
        emit(keyer.advance(to: now))
        if now >= nextHeartbeat {
            nextHeartbeat = now + Self.heartbeatInterval
            look(now: now)
            if link.isConnected {
                continuation.yield(.line(.heartbeat(deviceMs: Self.milliseconds(now)), hostReceived: now))
            }
        }
        reschedule()
    }

    private func reschedule() {
        guard let timer else { return }
        let deadline = min(nextHeartbeat, keyer.nextDeadline ?? .infinity)
        timer.schedule(deadline: DispatchTime(uptimeNanoseconds: UInt64(max(0, deadline) * 1_000_000_000)),
                       leeway: .nanoseconds(0))
    }

    /// Connects to the wanted source, or notices it has gone.
    private func look(now: Double) {
        let found = findSource()
        if endpoint != 0, found?.endpoint == endpoint { return }
        if endpoint != 0 {
            disconnect()
            report(.failed(String(localized: "cwMidiKeySource.disconnected", bundle: .module)))
            logger.notice("MIDI key disconnected")
        }
        guard let found, port != 0, MIDIPortConnectSource(port, found.endpoint, nil) == noErr else {
            if link == .opening {
                report(.failed(String(localized: "cwMidiKeySource.notFound", bundle: .module)))
            }
            return
        }
        endpoint = found.endpoint
        connectedName = found.name
        logger.notice("MIDI key connected: \(found.name, privacy: .public)")
        report(.connected(deviceID: found.name, version: 1))
        continuation.yield(.line(.banner(id: "MIDI", version: 1), hostReceived: now))
        sendStatus(now: now)
    }

    private func findSource() -> (endpoint: MIDIEndpointRef, name: String)? {
        for index in 0..<MIDIGetNumberOfSources() {
            let source = MIDIGetSource(index)
            guard Self.isOnline(source), let name = Self.name(of: source) else { continue }
            let matches = deviceName.isEmpty
                ? name.localizedCaseInsensitiveContains(Self.automaticName)
                : name == deviceName
            if matches { return (source, name) }
        }
        return nil
    }

    private func disconnect() {
        if endpoint != 0, port != 0 { MIDIPortDisconnectSource(port, endpoint) }
        endpoint = 0
        connectedName = ""
        emit(keyer.reset(at: clock.now()))
    }

    private func sendStatus(now: Double) {
        let status = CWKeyDeviceStatus(wpm: keyer.wpm, iambicModeB: keyer.iambicModeB,
                                       paddleReversed: keyer.paddleReversed, sidetoneOn: sidetoneOn,
                                       deviceMs: Self.milliseconds(now))
        continuation.yield(.line(.status(status), hostReceived: now))
    }

    private func emit(_ transitions: [CWSoftKeyer.Transition]) {
        for transition in transitions {
            onKey(transition.down)
            guard link.isConnected else { continue }
            let ms = Self.milliseconds(transition.time)
            continuation.yield(.line(transition.down ? .keyDown(deviceMs: ms) : .keyUp(deviceMs: ms),
                                     hostReceived: clock.now()))
        }
    }

    private func report(_ state: CWKeyLinkState) {
        guard state != link else { return }
        link = state
        continuation.yield(.link(state))
    }

    private static func milliseconds(_ seconds: Double) -> UInt32 {
        UInt32(truncatingIfNeeded: Int64(seconds * 1000))
    }

    /// A MIDI timestamp (mach ticks) on `CWMonotonicClock`'s scale.
    private static func seconds(_ timestamp: MIDITimeStamp) -> Double {
        var timebase = mach_timebase_info_data_t()
        mach_timebase_info(&timebase)
        return Double(timestamp) * Double(timebase.numer) / Double(timebase.denom) / 1_000_000_000
    }

    private static func isOnline(_ source: MIDIEndpointRef) -> Bool {
        var offline: Int32 = 0
        return MIDIObjectGetIntegerProperty(source, kMIDIPropertyOffline, &offline) != noErr || offline == 0
    }

    private static func name(of source: MIDIEndpointRef) -> String? {
        var value: Unmanaged<CFString>?
        guard MIDIObjectGetStringProperty(source, kMIDIPropertyDisplayName, &value) == noErr,
              let value else { return nil }
        return value.takeRetainedValue() as String
    }
}
#endif
