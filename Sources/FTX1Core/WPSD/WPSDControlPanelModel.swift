import Combine
import Foundation

/// The WPSD Control Panel's state (the Mac's Tools → WPSD, the iPad's WPSD
/// window): the hotspot's reflector link, last-heard list and system actions,
/// through `WPSDControlClient` (see `WPSDControl.swift` for the endpoints).
/// The address is `WPSDSettings.host`, the admin login
/// `WPSDAdminCredentials` (password in the keychain).
///
/// Its own model, owned by the window: nothing here touches the rig's
/// published state. After a link change it asks the hub to re-read the
/// reflector (`onLinkChanged`), so the VFO box follows within seconds.
@MainActor
public final class WPSDControlPanelModel: ObservableObject {
    public enum Status: Equatable {
        case linkSent(String?)
        case actionDone(WPSDSystemAction)
        case actionSentNoReply(WPSDSystemAction)
        case actionFailed(WPSDSystemAction, Int)
        case failed(WPSDControlError)
    }

    @Published public private(set) var lastHeard: [WPSDLastHeardEntry] = []
    @Published public private(set) var lastHeardError: WPSDControlError?
    @Published public private(set) var reflectors: [WPSDReflector] = []
    @Published public private(set) var currentLink: String?
    @Published public private(set) var currentReflectorID: String?
    @Published public private(set) var reflectorError: WPSDControlError?
    @Published public private(set) var isLoadingReflectors = false
    /// Set while a link or system action is under way; buttons wait for it.
    @Published public private(set) var isBusy = false
    @Published public private(set) var status: Status?

    public var onLinkChanged: () -> Void = {}

    private let logSubsystem: String

    public init(logSubsystem: String = "com.ftx1remote.mac") {
        self.logSubsystem = logSubsystem
    }

    private var pollTask: Task<Void, Never>?
    private var followUpTask: Task<Void, Never>?

    public var host: String { WPSDSettings.host.trimmingCharacters(in: .whitespacesAndNewlines) }

    public func start() {
        guard pollTask == nil else { return }
        pollTask = Task { [weak self] in
            while !Task.isCancelled {
                await self?.refreshLastHeard()
                try? await Task.sleep(for: .seconds(3))
            }
        }
        Task { await loadReflectors() }
    }

    public func stop() {
        pollTask?.cancel()
        pollTask = nil
        followUpTask?.cancel()
        followUpTask = nil
    }

    /// A client with the saved login; the keychain read runs off the main
    /// actor (macOS may prompt).
    private func client() async -> WPSDControlClient {
        let subsystem = logSubsystem
        let password = await Task.detached { WPSDAdminCredentials.readPassword(logSubsystem: subsystem) }.value
        return WPSDControlClient(host: host, user: WPSDAdminCredentials.user, password: password)
    }

    private func refreshLastHeard() async {
        guard !host.isEmpty else { return }
        // No login needed: the API is public.
        let client = WPSDControlClient(host: host, user: "", password: "")
        do {
            let rows = try await client.lastHeard()
            if rows != lastHeard { lastHeard = rows }
            lastHeardError = nil
        } catch let error as WPSDControlError {
            lastHeardError = error
        } catch {}
    }

    public func loadReflectors() async {
        guard !host.isEmpty, !isLoadingReflectors else { return }
        isLoadingReflectors = true
        defer { isLoadingReflectors = false }
        do {
            let page = try await client().reflectorPage()
            reflectors = page.reflectors
            currentLink = page.currentLink
            currentReflectorID = page.currentReflectorID
            reflectorError = nil
        } catch let error as WPSDControlError {
            reflectorError = error
        } catch {}
    }

    /// Links to `reflectorID`, or unlinks with nil.
    public func link(to reflectorID: String?) async {
        guard !isBusy else { return }
        isBusy = true
        defer { isBusy = false }
        do {
            try await client().link(to: reflectorID)
            status = .linkSent(reflectorID)
            scheduleLinkFollowUp()
        } catch let error as WPSDControlError {
            status = .failed(error)
        } catch {}
    }

    public func run(_ action: WPSDSystemAction) async {
        guard !isBusy else { return }
        isBusy = true
        defer { isBusy = false }
        do {
            switch try await client().run(action) {
            case .succeeded:
                status = .actionDone(action)
                if action == .restartServices || action == .updateHostFiles {
                    await loadReflectors()
                }
            case .failed(let exitStatus, _):
                status = .actionFailed(action, exitStatus)
            case .sentNoReply:
                status = .actionSentNoReply(action)
            }
        } catch let error as WPSDControlError {
            status = .failed(error)
        } catch {}
    }

    /// YSFGateway takes a few seconds to (un)link; read the page and the
    /// hub's reflector again after 3 s and 8 s.
    private func scheduleLinkFollowUp() {
        followUpTask?.cancel()
        followUpTask = Task { [weak self] in
            for delay in [3, 5] {
                try? await Task.sleep(for: .seconds(delay))
                guard !Task.isCancelled, let self else { return }
                await self.loadReflectors()
                self.onLinkChanged()
            }
        }
    }
}
