import Combine
import FTX1Core
import SwiftUI

/// Tools → WPSD (2026-12-12): the hotspot's reflector link, last-heard list
/// and system actions, through `WPSDControlClient` (see `WPSDControl.swift`
/// for the endpoints). The address is Settings → Devices' hotspot address,
/// the admin login is Settings → Devices too (password in the keychain).
///
/// Its own model, owned by the window: nothing here touches `HubService`'s
/// published state. After a link change it asks the hub to re-read the
/// reflector (`onLinkChanged`), so the VFO box follows within seconds.
@MainActor
final class WPSDControlPanelModel: ObservableObject {
    enum Status: Equatable {
        case linkSent(String?)
        case actionDone(WPSDSystemAction)
        case actionSentNoReply(WPSDSystemAction)
        case actionFailed(WPSDSystemAction, Int)
        case failed(WPSDControlError)
    }

    @Published private(set) var lastHeard: [WPSDLastHeardEntry] = []
    @Published private(set) var lastHeardError: WPSDControlError?
    @Published private(set) var reflectors: [WPSDReflector] = []
    @Published private(set) var currentLink: String?
    @Published private(set) var currentReflectorID: String?
    @Published private(set) var reflectorError: WPSDControlError?
    @Published private(set) var isLoadingReflectors = false
    /// Set while a link or system action is under way; buttons wait for it.
    @Published private(set) var isBusy = false
    @Published private(set) var status: Status?

    var onLinkChanged: () -> Void = {}

    private var pollTask: Task<Void, Never>?
    private var followUpTask: Task<Void, Never>?

    var host: String { WPSDSettings.host.trimmingCharacters(in: .whitespacesAndNewlines) }

    func start() {
        guard pollTask == nil else { return }
        pollTask = Task { [weak self] in
            while !Task.isCancelled {
                await self?.refreshLastHeard()
                try? await Task.sleep(for: .seconds(3))
            }
        }
        Task { await loadReflectors() }
    }

    func stop() {
        pollTask?.cancel()
        pollTask = nil
        followUpTask?.cancel()
        followUpTask = nil
    }

    /// A client with the saved login; the keychain read runs off the main
    /// actor (macOS may prompt).
    private func client() async -> WPSDControlClient {
        let password = await Task.detached { WPSDAdminCredentials.readPassword() }.value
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

    func loadReflectors() async {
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
    func link(to reflectorID: String?) async {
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

    func run(_ action: WPSDSystemAction) async {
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

struct WPSDControlPanelView: View {
    let onLinkChanged: () -> Void

    @StateObject private var model = WPSDControlPanelModel()
    @AppStorage(WPSDSettings.hostKey) private var host = ""
    @Environment(\.openSettings) private var openSettings

    var body: some View {
        Group {
            if host.trimmingCharacters(in: .whitespaces).isEmpty {
                ContentUnavailableView {
                    Label("wpsd.noHost", systemImage: "antenna.radiowaves.left.and.right")
                } actions: {
                    Button("integrated.openSettings") { openSettings() }
                }
            } else {
                panel
            }
        }
        .fixedWindowMinimum(width: 940, height: 560)
        .onAppear {
            model.onLinkChanged = onLinkChanged
            model.start()
        }
        .onDisappear { model.stop() }
    }

    private var panel: some View {
        VStack(spacing: 0) {
            WPSDStatusBar(model: model, host: host)
            Divider()
            HSplitView {
                WPSDReflectorPane(model: model)
                    .frame(minWidth: 300, idealWidth: 340, maxWidth: 420)
                WPSDLastHeardPane(model: model)
                    .frame(minWidth: 540, maxWidth: .infinity)
            }
            Divider()
            WPSDSystemBar(model: model)
        }
    }
}

// MARK: - Status

private struct WPSDStatusBar: View {
    @ObservedObject var model: WPSDControlPanelModel
    let host: String

    var body: some View {
        HStack(spacing: 10) {
            Label {
                Text(verbatim: host).fontDesign(.monospaced)
            } icon: {
                Image(systemName: "antenna.radiowaves.left.and.right")
            }
            if model.isBusy {
                ProgressView().controlSize(.small)
                Text("wpsd.working").foregroundStyle(.secondary)
            } else if let status = model.status {
                statusText(status)
                    .lineLimit(2)
                    .foregroundStyle(isFailure(status) ? Color.red : Color.secondary)
            }
            Spacer()
        }
        .font(.callout)
        .padding(.horizontal, 12)
        .padding(.vertical, 8)
    }

    private func isFailure(_ status: WPSDControlPanelModel.Status) -> Bool {
        switch status {
        case .failed, .actionFailed: true
        default: false
        }
    }

    @ViewBuilder
    private func statusText(_ status: WPSDControlPanelModel.Status) -> some View {
        switch status {
        case .linkSent(let id?): Text("wpsd.status.linkSent \(id)")
        case .linkSent(nil): Text("wpsd.status.unlinkSent")
        case .actionDone(let action): Text("wpsd.status.actionDone \(WPSDActionText.title(action))")
        case .actionSentNoReply(let action): Text("wpsd.status.actionNoReply \(WPSDActionText.title(action))")
        case .actionFailed(let action, let code): Text("wpsd.status.actionFailed \(WPSDActionText.title(action)) \(code)")
        case .failed(let error): WPSDErrorText(error: error)
        }
    }
}

/// `WPSDControlError` in words.
struct WPSDErrorText: View {
    let error: WPSDControlError

    var body: some View {
        switch error {
        case .noHost: Text("wpsd.noHost")
        case .noPassword: Text("wpsd.error.noPassword")
        case .unauthorized: Text("wpsd.error.unauthorized")
        case .notFound: Text("wpsd.error.notFound")
        case .httpStatus(let code): Text("wpsd.error.httpStatus \(code)")
        case .network(let message): Text("wpsd.error.network \(message)")
        case .unexpectedReply: Text("wpsd.error.unexpectedReply")
        case .ysfManagerUnavailable: Text("wpsd.error.ysfManagerUnavailable")
        case .linkRefused(let message): Text("wpsd.error.linkRefused \(message)")
        }
    }
}

nonisolated enum WPSDActionText {
    static func title(_ action: WPSDSystemAction) -> String {
        switch action {
        case .restartServices: String(localized: "wpsd.action.restartServices")
        case .updateHostFiles: String(localized: "wpsd.action.updateHostFiles")
        case .reboot: String(localized: "wpsd.action.reboot")
        case .shutdown: String(localized: "wpsd.action.shutdown")
        }
    }

    static func confirmation(_ action: WPSDSystemAction) -> String {
        switch action {
        case .restartServices: String(localized: "wpsd.confirm.restartServices")
        case .updateHostFiles: String(localized: "wpsd.confirm.updateHostFiles")
        case .reboot: String(localized: "wpsd.confirm.reboot")
        case .shutdown: String(localized: "wpsd.confirm.shutdown")
        }
    }
}

// MARK: - Reflectors

private struct WPSDReflectorPane: View {
    @ObservedObject var model: WPSDControlPanelModel
    @State private var search = ""
    @State private var selection: WPSDReflector.ID?
    @Environment(\.openSettings) private var openSettings

    private static let parrot = "YSF00001"

    private var filtered: [WPSDReflector] {
        let query = search.trimmingCharacters(in: .whitespaces)
        guard !query.isEmpty else { return model.reflectors }
        return model.reflectors.filter {
            $0.id.localizedCaseInsensitiveContains(query) || $0.name.localizedCaseInsensitiveContains(query)
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text("wpsd.reflector").font(.headline)
                Spacer()
                if model.isLoadingReflectors { ProgressView().controlSize(.small) }
                Button {
                    Task { await model.loadReflectors() }
                } label: {
                    Label("common.refresh", systemImage: "arrow.clockwise")
                }
                .labelStyle(.iconOnly)
                .help(Text("common.refresh"))
                .disabled(model.isLoadingReflectors)
            }
            VStack(alignment: .leading, spacing: 2) {
                Text("wpsd.currentLink").font(.caption).foregroundStyle(.secondary)
                Text(verbatim: model.currentLink ?? "—")
                    .font(.body.weight(.medium))
                    .lineLimit(2)
                    .textSelection(.enabled)
            }
            if let error = model.reflectorError {
                VStack(alignment: .leading, spacing: 6) {
                    WPSDErrorText(error: error)
                        .foregroundStyle(.red)
                        .fixedSize(horizontal: false, vertical: true)
                    if error == .noPassword || error == .unauthorized {
                        Button("integrated.openSettings") { openSettings() }
                    }
                }
            }
            TextField("wpsd.searchReflectors", text: $search)
                .textFieldStyle(.roundedBorder)
            List(filtered, selection: $selection) { reflector in
                HStack(spacing: 8) {
                    Text(verbatim: reflector.id)
                        .fontDesign(.monospaced)
                        .foregroundStyle(.secondary)
                    Text(verbatim: reflector.name)
                        .lineLimit(1)
                    Spacer(minLength: 0)
                    if reflector.id == model.currentReflectorID {
                        Image(systemName: "link")
                            .foregroundStyle(.tint)
                            .help(Text("wpsd.currentLink"))
                    }
                }
                .tag(reflector.id)
            }
            .contextMenu(forSelectionType: WPSDReflector.ID.self) { ids in
                if let id = ids.first {
                    Button("wpsd.link") { Task { await model.link(to: id) } }
                        .disabled(model.isBusy)
                }
            } primaryAction: { ids in
                if let id = ids.first, !model.isBusy {
                    Task { await model.link(to: id) }
                }
            }
            HStack {
                Button("wpsd.link") {
                    if let id = selection { Task { await model.link(to: id) } }
                }
                .keyboardShortcut(.defaultAction)
                .disabled(selection == nil || model.isBusy)
                Button("wpsd.unlink") {
                    Task { await model.link(to: nil) }
                }
                .disabled(model.isBusy || model.reflectors.isEmpty)
                Spacer()
                Button("wpsd.parrot") {
                    Task { await model.link(to: Self.parrot) }
                }
                .help(Text("wpsd.parrotHelp"))
                .disabled(model.isBusy || !model.reflectors.contains { $0.id == Self.parrot })
            }
        }
        .padding(12)
        .onChange(of: model.currentReflectorID) { _, id in
            if selection == nil { selection = id }
        }
    }
}

// MARK: - Last heard

private struct WPSDLastHeardPane: View {
    @ObservedObject var model: WPSDControlPanelModel

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text("common.lastHeard").font(.headline)
                Spacer()
                if let error = model.lastHeardError {
                    WPSDErrorText(error: error)
                        .font(.caption)
                        .foregroundStyle(.red)
                        .lineLimit(1)
                }
            }
            Table(model.lastHeard) {
                TableColumn("wpsd.col.time") { row in
                    Text(verbatim: Self.time(row.timeUTC)).monospacedDigit()
                }
                .width(min: 60, ideal: 64)
                TableColumn("common.callsign") { row in
                    Text(verbatim: row.suffix.isEmpty ? row.callsign : "\(row.callsign)-\(row.suffix)")
                        .fontWeight(row.isLive ? .semibold : .regular)
                }
                .width(min: 76, ideal: 96)
                TableColumn("common.mode") { row in
                    Text(verbatim: row.mode)
                }
                .width(min: 40, ideal: 46)
                TableColumn("wpsd.col.target") { row in
                    Text(verbatim: row.target).lineLimit(1)
                }
                .width(min: 90, ideal: 150)
                TableColumn("common.source") { row in
                    Text(verbatim: row.source)
                }
                .width(min: 36, ideal: 40)
                TableColumn("wpsd.col.duration") { row in
                    if row.isLive {
                        Text(verbatim: "TX").foregroundStyle(.red).fontWeight(.semibold)
                    } else if let seconds = row.durationSeconds {
                        Text(verbatim: String(format: "%.1f s", seconds)).monospacedDigit()
                    } else {
                        Text(verbatim: "")
                    }
                }
                .width(min: 48, ideal: 56)
                TableColumn("wpsd.col.loss") { row in
                    Text(verbatim: row.loss).monospacedDigit()
                }
                .width(min: 34, ideal: 40)
            }
        }
        .padding(12)
    }

    /// "2026-12-12 23:23:53" → "23:23:53".
    private static func time(_ utc: String) -> String {
        utc.split(separator: " ").last.map(String.init) ?? utc
    }
}

// MARK: - System actions

private struct WPSDSystemBar: View {
    @ObservedObject var model: WPSDControlPanelModel
    @State private var pending: WPSDSystemAction?

    var body: some View {
        HStack(spacing: 10) {
            Text("wpsd.system").font(.headline)
            ForEach(WPSDSystemAction.allCases, id: \.self) { action in
                Button(WPSDActionText.title(action)) { pending = action }
                    .disabled(model.isBusy)
            }
            Spacer()
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 10)
        .confirmationDialog(
            pending.map(WPSDActionText.title) ?? "",
            isPresented: Binding(get: { pending != nil }, set: { if !$0 { pending = nil } }),
            presenting: pending
        ) { action in
            Button(WPSDActionText.title(action), role: action == .reboot || action == .shutdown ? .destructive : nil) {
                Task { await model.run(action) }
            }
            Button("common.cancel", role: .cancel) {}
        } message: { action in
            Text(verbatim: WPSDActionText.confirmation(action))
        }
    }
}
