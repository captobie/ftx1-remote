import Foundation
import Network

/// How `CWRemoteKeyingDriver`'s messages travel. Everything runs on the
/// driver's queue; no event follows `cancel()` or `finish(_:sent:)`.
protocol CWKeyTransport: AnyObject {
    func start(on queue: DispatchQueue, onEvent: @escaping @Sendable (CWKeyTransportEvent) -> Void)
    /// One JSON line, its newline included.
    func send(_ line: Data)
    /// The last message, then the end of the connection. `sent` comes once
    /// it's out, on any thread.
    func finish(_ line: Data, sent: @escaping @Sendable () -> Void)
    func cancel()
}

enum CWKeyTransportEvent: Sendable {
    case ready
    /// Bytes of newline-delimited JSON.
    case received(Data)
    /// It failed (with why, if known) or the other end closed it.
    case closed(String?)
    /// A hub answered, but it doesn't take key events.
    case notSupported
}

/// To the Pi's `ftx1-cwkey.py`: TCP, one JSON object per line.
final class CWKeyTCPTransport: CWKeyTransport, @unchecked Sendable {
    private let connection: NWConnection
    private var onEvent: (@Sendable (CWKeyTransportEvent) -> Void)?

    init?(host: String, port: UInt16) {
        guard let nwPort = NWEndpoint.Port(rawValue: port) else { return nil }
        let tcp = NWProtocolTCP.Options()
        tcp.noDelay = true
        tcp.connectionTimeout = 5
        connection = NWConnection(host: NWEndpoint.Host(host), port: nwPort, using: NWParameters(tls: nil, tcp: tcp))
    }

    func start(on queue: DispatchQueue, onEvent: @escaping @Sendable (CWKeyTransportEvent) -> Void) {
        self.onEvent = onEvent
        connection.stateUpdateHandler = { [weak self] state in
            guard let self else { return }
            switch state {
            case .ready:
                self.onEvent?(.ready)
                self.receive()
            case .waiting(let error), .failed(let error):
                self.onEvent?(.closed(error.localizedDescription))
            default:
                break
            }
        }
        connection.start(queue: queue)
    }

    func send(_ line: Data) {
        connection.send(content: line, completion: .contentProcessed { [weak self] error in
            if let error { self?.onEvent?(.closed(error.localizedDescription)) }
        })
    }

    func finish(_ line: Data, sent: @escaping @Sendable () -> Void) {
        onEvent = nil
        let connection = connection
        connection.send(content: line, isComplete: true, completion: .contentProcessed { _ in
            connection.cancel()
            sent()
        })
    }

    func cancel() {
        onEvent = nil
        connection.cancel()
    }

    private func receive() {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 4096) { [weak self] data, _, isComplete, error in
            guard let self, self.onEvent != nil else { return }
            if let data, !data.isEmpty { self.onEvent?(.received(data)) }
            if isComplete || error != nil {
                self.onEvent?(.closed(error?.localizedDescription))
                return
            }
            self.receive()
        }
    }
}

/// To a hub (`ftx1-hub`, the Windows app): a WebSocket of its own at
/// `/cw-key` on the hub's port, one JSON object per message. `URLSession`,
/// as `RigWebSocketClient` uses: it sends no `Origin` header, which hubs
/// refuse.
final class CWKeyWebSocketTransport: NSObject, CWKeyTransport, URLSessionWebSocketDelegate, @unchecked Sendable {
    static let path = "/cw-key"

    private let url: URL
    private var session: URLSession?
    private var task: URLSessionWebSocketTask?
    private var queue: DispatchQueue?
    private var isOpen = false
    private var onEvent: (@Sendable (CWKeyTransportEvent) -> Void)?

    init?(host: String, port: UInt16) {
        guard !host.isEmpty, let url = URL(string: "ws://\(host):\(port)\(Self.path)") else { return nil }
        self.url = url
    }

    func start(on queue: DispatchQueue, onEvent: @escaping @Sendable (CWKeyTransportEvent) -> Void) {
        self.queue = queue
        self.onEvent = onEvent
        let configuration = URLSessionConfiguration.ephemeral
        // This one also ends a WebSocket that hears nothing for so long, and a
        // hub only speaks up when something changes. Hence the limit below.
        configuration.timeoutIntervalForRequest = 24 * 3600
        let session = URLSession(configuration: configuration, delegate: self, delegateQueue: nil)
        let task = session.webSocketTask(with: url)
        self.session = session
        self.task = task
        task.resume()
        queue.asyncAfter(deadline: .now() + 5) { [weak self] in
            guard let self, !self.isOpen else { return }
            self.onEvent?(.closed(URLError(.timedOut).localizedDescription))
        }
    }

    func send(_ line: Data) {
        task?.send(.data(line)) { [weak self] error in
            if let error { self?.report(.closed(error.localizedDescription)) }
        }
    }

    func finish(_ line: Data, sent: @escaping @Sendable () -> Void) {
        onEvent = nil
        guard let task, let session else {
            sent()
            return
        }
        task.send(.data(line)) { _ in
            task.cancel(with: .normalClosure, reason: nil)
            session.finishTasksAndInvalidate()
            sent()
        }
    }

    func cancel() {
        onEvent = nil
        session?.invalidateAndCancel()
    }

    /// The session's callbacks come on its own queue, in order.
    private func report(_ event: CWKeyTransportEvent) {
        queue?.async { [weak self] in
            guard let self else { return }
            if case .ready = event { self.isOpen = true }
            self.onEvent?(event)
        }
    }

    private func receive(from task: URLSessionWebSocketTask) {
        task.receive { [weak self] result in
            guard let self else { return }
            switch result {
            case .success(let message):
                var data: Data
                switch message {
                case .data(let bytes): data = bytes
                case .string(let text): data = Data(text.utf8)
                @unknown default: data = Data()
                }
                data.append(0x0A)
                self.report(.received(data))
                self.receive(from: task)
            case .failure(let error):
                self.report(.closed(error.localizedDescription))
            }
        }
    }

    func urlSession(_ session: URLSession, webSocketTask: URLSessionWebSocketTask, didOpenWithProtocol protocol: String?) {
        report(.ready)
        receive(from: webSocketTask)
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
        // An HTTP answer that isn't an upgrade: a hub from before `/cw-key`.
        let refused = (task.response as? HTTPURLResponse).map { $0.statusCode != 101 } ?? false
        if refused || (error as? URLError)?.code == .badServerResponse {
            report(.notSupported)
        } else {
            report(.closed(error?.localizedDescription))
        }
    }
}
