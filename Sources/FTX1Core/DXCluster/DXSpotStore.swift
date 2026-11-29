import Combine
import Foundation

/// The DX spots the MyKiwiSDR waterfall shows: a `DXClusterClient` while
/// `isEnabled` (the window's Spots switch — off whenever the window or
/// pane opens, as with every outside connection), its spots kept for
/// `maxAge` with one entry per call and signal (a re-spot within
/// `DXSpot.sameSignalHz` replaces the older one and counts up). Published
/// at most twice a second; only the waterfall's spot strip observes it.
///
/// Host from `hostKey` ("host" or "host:port", telnet's 23 by default),
/// login callsign from Settings → Station. A change to either while on
/// reconnects.
@MainActor
public final class DXSpotStore: ObservableObject {
    public enum State: Equatable, Sendable {
        case off
        case needsCallsign
        case badHost
        case connecting
        case loggingIn
        case connected
        case failed(DXClusterProblem, retrying: Bool)
    }

    @Published public private(set) var isEnabled = false
    @Published public private(set) var state: State = .off
    /// Sorted by frequency.
    @Published public private(set) var spots: [DXSpot] = []

    nonisolated public static let hostKey = "dxCluster.host"
    nonisolated public static let defaultHost = "dxc.ve7cc.net:23"
    nonisolated public static let maxAge: TimeInterval = 30 * 60
    static let maxSpots = 1_000

    private let logSubsystem: String
    private let now: @Sendable () -> Date
    private var client: DXClusterClient?
    private var clientKey: String?
    private var all: [DXSpot] = []
    private var dirty = false
    private var timer: AnyCancellable?
    private var defaultsObserver: AnyCancellable?

    public init(logSubsystem: String = "com.ftx1remote", now: @escaping @Sendable () -> Date = { Date() }) {
        self.logSubsystem = logSubsystem
        self.now = now
    }

    nonisolated public static var savedHost: String {
        let saved = (SettingsStore.defaults.string(forKey: hostKey) ?? "")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        return saved.isEmpty ? defaultHost : saved
    }

    /// "host", "host:port" or "[v6]:port" → host and port (23 if none).
    nonisolated public static func parseHost(_ text: String) -> (host: String, port: UInt16)? {
        var text = text.trimmingCharacters(in: .whitespacesAndNewlines)
        for prefix in ["telnet://", "Telnet://"] where text.hasPrefix(prefix) { text.removeFirst(prefix.count) }
        guard !text.isEmpty, !text.contains(" ") else { return nil }
        if text.hasPrefix("[") {
            guard let close = text.firstIndex(of: "]") else { return nil }
            let host = String(text[text.index(after: text.startIndex)..<close])
            let rest = text[text.index(after: close)...]
            if rest.isEmpty { return host.isEmpty ? nil : (host, 23) }
            guard rest.hasPrefix(":"), let port = UInt16(rest.dropFirst()), port > 0 else { return nil }
            return (host, port)
        }
        let parts = text.split(separator: ":", omittingEmptySubsequences: false)
        switch parts.count {
        case 1: return (text, 23)
        case 2:
            guard !parts[0].isEmpty, let port = UInt16(parts[1]), port > 0 else { return nil }
            return (String(parts[0]), port)
        default:
            return nil  // a bare IPv6 address needs brackets
        }
    }

    public func setEnabled(_ on: Bool) {
        guard on != isEnabled else { return }
        isEnabled = on
        if on {
            timer = Timer.publish(every: 0.5, on: .main, in: .common).autoconnect()
                .sink { [weak self] _ in self?.tick() }
            defaultsObserver = NotificationCenter.default
                .publisher(for: UserDefaults.didChangeNotification)
                .debounce(for: .seconds(1), scheduler: RunLoop.main)
                .sink { [weak self] _ in self?.reconnectIfSettingsChanged() }
            connect()
        } else {
            timer = nil
            defaultsObserver = nil
            disconnect()
            state = .off
            all = []
            spots = []
        }
    }

    /// The spots between `lowHz` and `highHz`.
    public func spots(lowHz: Double, highHz: Double) -> [DXSpot] {
        guard let first = spots.firstIndex(where: { Double($0.frequencyHz) >= lowHz }) else { return [] }
        return spots[first...].prefix(while: { Double($0.frequencyHz) <= highHz }).map { $0 }
    }

    // MARK: - Connection

    private var settingsKey: String {
        "\(Self.savedHost)|\(StationSettings.callsign.uppercased())"
    }

    private func connect() {
        disconnect()
        let callsign = StationSettings.callsign.trimmingCharacters(in: .whitespacesAndNewlines).uppercased()
        clientKey = settingsKey
        guard !callsign.isEmpty else {
            state = .needsCallsign
            return
        }
        guard let target = Self.parseHost(Self.savedHost) else {
            state = .badHost
            return
        }
        state = .connecting
        let client = DXClusterClient(host: target.host, port: target.port, callsign: callsign,
                                     logSubsystem: logSubsystem, now: now) { [weak self] event in
            Task { @MainActor [weak self] in self?.handle(event) }
        }
        self.client = client
        client.start()
    }

    private func disconnect() {
        client?.stop()
        client = nil
    }

    private func reconnectIfSettingsChanged() {
        guard isEnabled, settingsKey != clientKey else { return }
        connect()
    }

    private func handle(_ event: DXClusterClient.Event) {
        guard isEnabled, client != nil else { return }
        switch event {
        case .connecting:
            if case .failed = state { return }  // keep showing the last failure while retrying
            state = .connecting
        case .loggingIn: state = .loggingIn
        case .connected: state = .connected
        case .disconnected(let problem, let retryIn): state = .failed(problem, retrying: retryIn != nil)
        case .spot(let spot):
            if state != .connected { state = .connected }
            add(spot)
        }
    }

    // MARK: - Spots

    func add(_ spot: DXSpot) {
        if let index = all.firstIndex(where: {
            $0.dxCall == spot.dxCall && abs($0.frequencyHz - spot.frequencyHz) < DXSpot.sameSignalHz
        }) {
            var merged = spot
            merged.count = all[index].count + 1
            all[index] = merged
        } else {
            all.append(spot)
            if all.count > Self.maxSpots {
                all.sort { $0.receivedAt < $1.receivedAt }
                all.removeFirst(all.count - Self.maxSpots)
            }
        }
        dirty = true
    }

    func tick() {
        let cutoff = now().addingTimeInterval(-Self.maxAge)
        let before = all.count
        all.removeAll { $0.receivedAt < cutoff }
        if all.count != before { dirty = true }
        guard dirty else { return }
        dirty = false
        spots = all.sorted { $0.frequencyHz < $1.frequencyHz }
    }
}
