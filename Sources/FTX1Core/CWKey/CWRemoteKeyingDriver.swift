import Foundation
import os

/// Straight key in Remote mode: the rig's keying port is on the Pi, so
/// the key interface's events are forwarded — device timestamps untouched —
/// to the Pi's `ftx1-cwkey.py` (TCP 8534), which does the clock sync,
/// playout and line toggling there. Network jitter then lands before the
/// playout buffer, not after it.
///
/// This side keeps the hub's own gates: the session with the Pi exists
/// only while armed, the key interface is connected and nothing blocks
/// transmitting (`setBlockReason`). Losing any of them sends `cw_bye` and
/// closes the connection, and the Pi keys up at once. If this app dies or
/// the network goes, the Pi keys up on the closed socket or after its
/// heartbeat timeout. Events that arrive before the Pi has the session
/// (`cw_hello`) are dropped, so a key held while connecting never keys
/// — the Pi waits for a fresh key-down, like the local latch.
///
/// In Hub mode (`Route.hub`) the same messages go to the hub instead, which
/// applies its own transmit gate and passes them on to its Pi.
public final class CWRemoteKeyingDriver: CWKeyingDriving, @unchecked Sendable {
    public struct Settings: Sendable {
        public var line: CWKeyingLine
        public var invertedPolarity: Bool
        public var playoutDelay: Double
        public var heartbeatTimeout: Double
        public var maxKeyDown: Double

        public init(line: CWKeyingLine, invertedPolarity: Bool, playoutDelay: Double,
                    heartbeatTimeout: Double, maxKeyDown: Double) {
            self.line = line
            self.invertedPolarity = invertedPolarity
            self.playoutDelay = playoutDelay
            self.heartbeatTimeout = heartbeatTimeout
            self.maxKeyDown = maxKeyDown
        }
    }

    public enum Route: Sendable, Equatable {
        /// The computer the rig is on, running `ftx1-cwkey.py`.
        case pi(host: String, port: UInt16 = CWRemoteKeyingDriver.defaultPort)
        /// A hub's own port (8765).
        case hub(host: String, port: UInt16)
    }

    public static let defaultPort: UInt16 = 8534
    /// Connected but no `cw_status` in answer to `cw_hello`: another Mac as
    /// the hub takes the connection for an ordinary client's.
    static let answerLimit: Double = 4
    public var retryInterval: Double = 2.0

    private let queue = DispatchQueue(label: "com.ftx1remote.cw-remote-keying", qos: .userInteractive)
    private let source: CWKeySource
    private let clientID: String
    private let onSnapshot: @Sendable (CWKeyingDriver.Snapshot) -> Void
    private let logger: Logger

    // Queue-confined.
    private var route: Route
    private var settings: Settings
    private var link: CWKeyLinkState = .closed
    private var armed = false
    private var blockReason: String?
    private var operatorKeyDown = false
    private var deviceStatus: CWKeyDeviceStatus?
    private var connection: CWKeyTransport?
    private var connectionReady = false
    private var connectionError: String?
    private var piStatus: CWKeyWire.Status?
    private var seq: UInt32 = 0
    private var receiveBuffer = Data()
    private var retryPending = false
    private var consumer: Task<Void, Never>?
    private var shutDown = false
    private var lastSnapshot: CWKeyingDriver.Snapshot?
    /// RF feedback check on the operator's events (`CWFeedbackDetector`):
    /// a trip disarms, which ends the Pi session (key-up there).
    private var deviceClock = CWDeviceClockUnwrapper()
    private var feedback: CWFeedbackDetector
    private var feedbackMessage: String?

    public init(source: CWKeySource, route: Route, clientID: String,
                settings: Settings, logSubsystem: String,
                onSnapshot: @escaping @Sendable (CWKeyingDriver.Snapshot) -> Void) {
        self.source = source
        self.route = route
        self.clientID = clientID
        self.settings = settings
        self.onSnapshot = onSnapshot
        feedback = CWFeedbackDetector(loopDelay: settings.playoutDelay)
        logger = Logger(subsystem: logSubsystem, category: "cw-key")
    }

    public func start() {
        queue.async { [self] in
            guard consumer == nil, !shutDown else { return }
            let events = source.events
            consumer = Task.detached(priority: .high) { [weak self] in
                for await event in events {
                    self?.queue.async { self?.ingest(event) }
                }
            }
            source.start()
            publish()
        }
    }

    public func setArmed(_ armed: Bool) {
        queue.async { [self] in
            self.armed = armed
            if armed {
                feedback.reset()
                feedbackMessage = nil
            }
            logger.notice("\(armed ? "armed" : "disarmed", privacy: .public) (keying at \(self.routeName, privacy: .public))")
            reconcile()
        }
    }

    public func setBlockReason(_ reason: String?) {
        queue.async { [self] in
            blockReason = reason
            reconcile()
        }
    }

    /// Points the driver somewhere else (the iPad's two routes): ends the
    /// session, if any, and disarms.
    public func setRoute(_ route: Route) {
        queue.async { [self] in
            guard route != self.route else { return }
            closeSession(reason: "route changed")
            armed = false
            connectionError = nil
            self.route = route
            reconcile()
        }
    }

    /// Applies at the next session (the Pi takes them in `cw_hello`).
    public func setSettings(_ settings: Settings) {
        queue.async { [self] in
            self.settings = settings
            feedback.loopDelay = settings.playoutDelay
            if connectionReady { sendHello() }
        }
    }

    public func setPlayoutDelay(_ seconds: Double) {
        queue.async { [self] in
            settings.playoutDelay = seconds
            feedback.loopDelay = seconds
            if connectionReady { sendHello() }
        }
    }

    public func setMaxKeyDown(_ seconds: Double) {
        queue.async { [self] in
            settings.maxKeyDown = seconds
            if connectionReady { sendHello() }
        }
    }

    /// Sends `cw_bye` and waits (up to 0.5 s) for it to go out, so the Pi
    /// keys up at once rather than on its heartbeat timeout.
    public func shutdown() {
        let sent = queue.sync {
            shutDown = true
            armed = false
            let sent = closeSession(reason: "shutting down")
            consumer?.cancel()
            consumer = nil
            source.stop()
            return sent
        }
        _ = sent?.wait(timeout: .now() + 0.5)
    }

    // MARK: - Queue-confined

    private var wanted: Bool {
        !shutDown && armed && blockReason == nil && link.isConnected
    }

    private func reconcile() {
        if wanted, connection == nil, !retryPending {
            connect()
        } else if !wanted, connection != nil {
            closeSession(reason: blockReason ?? (armed ? "key interface not connected" : "disarmed"))
        }
        publish()
    }

    private var isHub: Bool {
        if case .hub = route { return true }
        return false
    }

    private var routeName: String {
        switch route {
        case .pi(let host, let port): "\(host):\(port)"
        case .hub(let host, let port): "hub \(host):\(port)"
        }
    }

    private func problem(_ why: String?) -> String {
        switch (isHub, why) {
        case (false, let why?): String(localized: "cwRemoteKeyingDriver.piKeyer \(why)", bundle: .module)
        case (false, nil): String(localized: "cwRemoteKeyingDriver.piKeyerClosedThe", bundle: .module)
        case (true, let why?): String(localized: "cwRemoteKeyingDriver.hub \(why)", bundle: .module)
        case (true, nil): String(localized: "cwRemoteKeyingDriver.hubClosedThe", bundle: .module)
        }
    }

    private func connect() {
        let transport: CWKeyTransport? = switch route {
        case .pi(let host, let port): CWKeyTCPTransport(host: host, port: port)
        case .hub(let host, let port): CWKeyWebSocketTransport(host: host, port: port)
        }
        guard let transport else { return }
        connection = transport
        connectionReady = false
        connectionError = nil
        piStatus = nil
        receiveBuffer.removeAll()
        logger.info("connecting to \(self.routeName, privacy: .public)")
        transport.start(on: queue) { [weak self, weak transport] event in
            guard let self, let transport, transport === self.connection else { return }
            self.transportEvent(event)
        }
    }

    private func transportEvent(_ event: CWKeyTransportEvent) {
        switch event {
        case .ready:
            connectionReady = true
            logger.notice("connected to \(self.routeName, privacy: .public)")
            sendHello()
            expectAnswer()
        case .received(let data):
            receiveBuffer.append(data)
            parseStatuses()
        case .closed(let why):
            dropped(problem(why))
        case .notSupported:
            dropped(String(localized: "cwRemoteKeyingDriver.hubTooOld", bundle: .module))
        }
        publish()
    }

    private func expectAnswer() {
        guard isHub, let waiting = connection else { return }
        queue.asyncAfter(deadline: .now() + Self.answerLimit) { [weak self, weak waiting] in
            guard let self, let waiting, waiting === self.connection, self.piStatus == nil else { return }
            self.transportEvent(.notSupported)
        }
    }

    private func dropped(_ message: String) {
        logger.notice("\(message, privacy: .public)")
        connection?.cancel()
        connection = nil
        connectionReady = false
        connectionError = message
        piStatus = nil
        guard wanted else { return }
        retryPending = true
        queue.asyncAfter(deadline: .now() + retryInterval) { [weak self] in
            guard let self else { return }
            self.retryPending = false
            self.reconcile()
        }
    }

    private func parseStatuses() {
        while let newline = receiveBuffer.firstIndex(of: 0x0A) {
            let line = receiveBuffer[receiveBuffer.startIndex..<newline]
            receiveBuffer.removeSubrange(receiveBuffer.startIndex...newline)
            guard let status = try? JSONDecoder().decode(CWKeyWire.Status.self, from: Data(line)),
                  status.type == "cw_status" else { continue }
            if status.error != piStatus?.error, let error = status.error {
                logger.error("Pi keyer: \(error, privacy: .public)")
            }
            piStatus = status
            publish()
        }
        if receiveBuffer.count > 4096 { receiveBuffer.removeAll() }
    }

    private func sendHello() {
        seq = 0
        send(CWKeyWire.Hello(
            seq: seq, id: clientID, line: settings.line.rawValue, inverted: settings.invertedPolarity,
            playoutDelayMs: Int((settings.playoutDelay * 1000).rounded()),
            heartbeatTimeoutMs: Int((settings.heartbeatTimeout * 1000).rounded()),
            maxKeyDownMs: Int((settings.maxKeyDown * 1000).rounded())))
    }

    private func nextSeq() -> UInt32 {
        seq &+= 1
        return seq
    }

    private func send<Message: Encodable>(_ message: Message) {
        guard let connection, connectionReady else { return }
        connection.send(CWKeyWire.line(message))
    }

    /// Ends the session: `cw_bye` as the stream's last data (a FIN follows
    /// it — the Pi keys up on either), then the connection is cancelled
    /// once that's out. Returns a semaphore signalled then, nil if there
    /// was nothing to send.
    @discardableResult
    private func closeSession(reason: String) -> DispatchSemaphore? {
        guard let connection else { return nil }
        logger.notice("session closed: \(reason, privacy: .public)")
        self.connection = nil
        piStatus = nil
        guard connectionReady else {
            connection.cancel()
            return nil
        }
        connectionReady = false
        let sent = DispatchSemaphore(value: 0)
        connection.finish(CWKeyWire.line(CWKeyWire.Bye(seq: nextSeq()))) { sent.signal() }
        return sent
    }

    private func ingest(_ event: CWKeySourceEvent) {
        guard !shutDown else { return }
        switch event {
        case .link(let state):
            link = state
            if !state.isConnected { operatorKeyDown = false }
            reconcile()
        case .line(let line, _):
            switch line {
            case .banner:
                operatorKeyDown = false
                deviceClock.reset()
                feedback.clearHistory()
                if connectionReady { sendHello() }   // device restarted: new session on the Pi
            case .keyDown(let ms):
                operatorKeyDown = true
                send(CWKeyWire.Key(seq: nextSeq(), t: ms, down: true))
                checkFeedback(down: true, ms: ms)
            case .keyUp(let ms):
                operatorKeyDown = false
                send(CWKeyWire.Key(seq: nextSeq(), t: ms, down: false))
                checkFeedback(down: false, ms: ms)
            case .heartbeat(let ms):
                _ = deviceClock.unwrap(ms)
                send(CWKeyWire.Heartbeat(seq: nextSeq(), t: ms))
            case .status(let status):
                deviceStatus = status
                feedback.keyerWPM = status.wpm
            }
            publish()
        }
    }

    private func checkFeedback(down: Bool, ms: UInt32) {
        let unwrapped = deviceClock.unwrap(ms)
        if unwrapped.restarted { feedback.clearHistory() }
        guard armed, feedback.operatorChanged(down: down, at: Double(unwrapped.ms) / 1000) else { return }
        logger.error("RF feedback detected: the key input is following the rig's own keying — disarmed")
        feedbackMessage = CWKeyingDriver.feedbackMessage
        armed = false
        reconcile()   // cw_bye: the Pi keys up
    }

    private func publish() {
        var snapshot = CWKeyingDriver.Snapshot()
        snapshot.link = link
        snapshot.armed = armed
        snapshot.operatorKeyDown = operatorKeyDown
        snapshot.deviceStatus = deviceStatus
        snapshot.keyed = connectionReady && (piStatus?.keyed ?? false)
        if !armed {
            snapshot.cutoff = .disarmed
        } else if !link.isConnected {
            snapshot.cutoff = .linkDown
        } else if let blockReason {
            snapshot.cutoff = .blocked(blockReason)
        } else if !connectionReady || piStatus == nil {
            snapshot.cutoff = .remote(connectionError ?? (isHub
                ? String(localized: "cwRemoteKeyingDriver.connectingToTheHub", bundle: .module)
                : String(localized: "cwRemoteKeyingDriver.connectingToThePi", bundle: .module)))
        } else if let cutoff = piStatus?.cutoff {
            snapshot.cutoff = .remote(cutoff)
        }
        snapshot.latch = piStatus?.latched.map { .remote($0) }
        snapshot.keyerError = feedbackMessage ?? piStatus?.error ?? (armed ? connectionError : nil)
        guard snapshot != lastSnapshot else { return }
        lastSnapshot = snapshot
        onSnapshot(snapshot)
    }
}
