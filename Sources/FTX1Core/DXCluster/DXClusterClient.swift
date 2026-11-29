import Foundation
import Network
import os

/// Why the DX cluster link is down.
public enum DXClusterProblem: Equatable, Sendable {
    case hostNotFound
    case refused
    case timedOut
    /// The node closed the connection.
    case closed
    /// The node asked for a password (a registered callsign): not supported.
    case passwordRequired
    case other(String)
}

/// A telnet link to a DX cluster node (DX Spider, AR-Cluster, CC Cluster,
/// the Reverse Beacon Network): logs in with the callsign when the node
/// asks for it ("login:", "Please enter your call:" — or after 5 s with no
/// prompt), then reads lines and hands out every "DX de" spot. Sends
/// nothing else, so the node's own filters (set up once from a terminal)
/// apply. Telnet options are all refused. Reconnects after 5/10/30/60 s
/// until stopped; a password prompt stops it for good.
///
/// Callbacks run on the client's own queue.
public final class DXClusterClient: @unchecked Sendable {
    public enum Event: Sendable {
        case connecting
        /// TCP is up; waiting for the login prompt.
        case loggingIn
        /// The callsign was sent.
        case connected
        case spot(DXSpot)
        /// The link dropped; `retryIn` is nil when it won't retry.
        case disconnected(DXClusterProblem, retryIn: TimeInterval?)
    }

    public let host: String
    public let port: UInt16
    public let callsign: String

    private let onEvent: @Sendable (Event) -> Void
    private let queue = DispatchQueue(label: "com.ftx1remote.dxcluster")
    private let logger: Logger
    private let now: @Sendable () -> Date

    private var connection: NWConnection?
    private var generation = 0
    private var buffer = Data()
    private var sentCall = false
    private var running = false
    private var attempt = 0
    private var pending: DispatchWorkItem?

    static let retryDelays: [TimeInterval] = [5, 10, 30, 60]
    static let connectTimeout: TimeInterval = 10
    static let loginFallback: TimeInterval = 5

    public init(host: String, port: UInt16, callsign: String, logSubsystem: String = "com.ftx1remote",
                now: @escaping @Sendable () -> Date = { Date() },
                onEvent: @escaping @Sendable (Event) -> Void) {
        self.host = host
        self.port = port
        self.callsign = callsign
        self.onEvent = onEvent
        self.now = now
        logger = Logger(subsystem: logSubsystem, category: "dxcluster")
    }

    public func start() {
        queue.async { [self] in
            guard !running else { return }
            running = true
            attempt = 0
            open()
        }
    }

    public func stop() {
        queue.async { [self] in
            running = false
            pending?.cancel()
            pending = nil
            close()
        }
    }

    // MARK: - Connection (on `queue`)

    private func open() {
        guard running, let nwPort = NWEndpoint.Port(rawValue: port) else { return }
        generation += 1
        let id = generation
        buffer.removeAll()
        sentCall = false
        onEvent(.connecting)
        logger.info("Connecting to \(self.host, privacy: .public):\(self.port)")
        let connection = NWConnection(host: NWEndpoint.Host(host), port: nwPort, using: .tcp)
        self.connection = connection
        connection.stateUpdateHandler = { [weak self] state in
            self?.queue.async { self?.handle(state, id: id) }
        }
        connection.start(queue: queue)
        schedule(after: Self.connectTimeout, id: id) { [self] in
            if self.connection?.state != .ready { fail(.timedOut, id: id) }
        }
    }

    private func handle(_ state: NWConnection.State, id: Int) {
        guard id == generation, running else { return }
        switch state {
        case .ready:
            pending?.cancel()
            onEvent(.loggingIn)
            receive(id: id)
            schedule(after: Self.loginFallback, id: id) { [self] in sendCallsign() }
        case .waiting(let error), .failed(let error):
            fail(Self.problem(for: error), id: id)
        default:
            break
        }
    }

    private static func problem(for error: NWError) -> DXClusterProblem {
        switch error {
        case .posix(.ECONNREFUSED): .refused
        case .posix(.ETIMEDOUT): .timedOut
        case .dns: .hostNotFound
        default: .other(error.localizedDescription)
        }
    }

    private func receive(id: Int) {
        connection?.receive(minimumIncompleteLength: 1, maximumLength: 16_384) { [weak self] data, _, isComplete, error in
            guard let self else { return }
            queue.async {
                guard id == self.generation, self.running else { return }
                if let data, !data.isEmpty { self.ingest(data) }
                if let error {
                    self.fail(Self.problem(for: error), id: id)
                } else if isComplete {
                    self.fail(.closed, id: id)
                } else {
                    self.receive(id: id)
                }
            }
        }
    }

    private func fail(_ problem: DXClusterProblem, id: Int) {
        guard id == generation, running else { return }
        close()
        let retry: TimeInterval? = problem == .passwordRequired
            ? nil : Self.retryDelays[min(attempt, Self.retryDelays.count - 1)]
        attempt += 1
        logger.notice("Disconnected (\(String(describing: problem), privacy: .public)); retry in \(retry ?? -1)")
        onEvent(.disconnected(problem, retryIn: retry))
        if let retry {
            schedule(after: retry, id: generation) { [self] in open() }
        } else {
            running = false
        }
    }

    private func close() {
        generation += 1
        connection?.stateUpdateHandler = nil
        connection?.cancel()
        connection = nil
    }

    private func schedule(after delay: TimeInterval, id: Int, _ work: @escaping () -> Void) {
        pending?.cancel()
        let item = DispatchWorkItem { [weak self] in
            guard let self, id == self.generation, self.running else { return }
            work()
        }
        pending = item
        queue.asyncAfter(deadline: .now() + delay, execute: item)
    }

    private func send(_ bytes: Data) {
        connection?.send(content: bytes, completion: .contentProcessed { _ in })
    }

    private func sendCallsign() {
        guard !sentCall else { return }
        sentCall = true
        pending?.cancel()
        attempt = 0
        send(Data((callsign + "\r\n").utf8))
        logger.info("Logged in as \(self.callsign, privacy: .public)")
        onEvent(.connected)
    }

    // MARK: - Telnet and lines

    private func ingest(_ data: Data) {
        var reply = Data()
        buffer.append(Self.stripTelnet(data, reply: &reply))
        if !reply.isEmpty { send(reply) }
        while let newline = buffer.firstIndex(where: { $0 == 0x0A || $0 == 0x0D }) {
            let lineData = buffer[buffer.startIndex..<newline]
            buffer.removeSubrange(buffer.startIndex...newline)
            let line = String(decoding: lineData, as: UTF8.self)
            if !line.isEmpty { handle(line: line) }
        }
        // A prompt has no line end.
        if !buffer.isEmpty { checkPrompt(String(decoding: buffer, as: UTF8.self)) }
        if buffer.count > 4_096 { buffer.removeAll() }
    }

    private func handle(line: String) {
        checkPrompt(line)
        if let spot = DXSpot.parse(line: line, now: now()) {
            if !sentCall { sendCallsign() }
            onEvent(.spot(spot))
        }
    }

    private func checkPrompt(_ text: String) {
        let lower = text.lowercased()
        if sentCall {
            if lower.contains("password:") { fail(.passwordRequired, id: generation) }
            return
        }
        if Self.isLoginPrompt(lower) { sendCallsign() }
    }

    static func isLoginPrompt(_ lower: String) -> Bool {
        lower.contains("login:") || lower.contains("your call") || lower.contains("callsign:")
            || lower.contains("call:")
    }

    /// The text without telnet commands; refusals for every option the
    /// node asks about (IAC DO x → WONT x, IAC WILL x → DONT x) in `reply`.
    static func stripTelnet(_ data: Data, reply: inout Data) -> Data {
        let iac: UInt8 = 255, will: UInt8 = 251, wont: UInt8 = 252, doCmd: UInt8 = 253, dont: UInt8 = 254
        let sb: UInt8 = 250, se: UInt8 = 240
        var out = Data()
        let bytes = [UInt8](data)
        var i = 0
        while i < bytes.count {
            let byte = bytes[i]
            guard byte == iac, i + 1 < bytes.count else {
                if byte != iac { out.append(byte) }
                i += 1
                continue
            }
            let command = bytes[i + 1]
            switch command {
            case iac:
                out.append(iac)
                i += 2
            case will, wont, doCmd, dont:
                if i + 2 < bytes.count {
                    let option = bytes[i + 2]
                    if command == doCmd { reply.append(contentsOf: [iac, wont, option]) }
                    if command == will { reply.append(contentsOf: [iac, dont, option]) }
                }
                i += 3
            case sb:
                // Skip the subnegotiation up to IAC SE.
                var j = i + 2
                while j + 1 < bytes.count, !(bytes[j] == iac && bytes[j + 1] == se) { j += 1 }
                i = j + 2
            default:
                i += 2
            }
        }
        return out
    }
}
