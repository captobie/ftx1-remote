import FTX1Core
import SwiftUI

/// The WPSD floating window: the Mac's WPSD Control Panel on the shared
/// `WPSDControlPanelModel` — the hotspot's reflector link, last-heard list
/// and system actions, reached straight from the iPad on both routes. The
/// gear has the hotspot's address (`wpsd.host`, also Pi direct's field) and
/// admin login; the last-heard list needs no login.
struct WPSDPane: View {
    let onLinkChanged: () -> Void

    @StateObject private var model = WPSDControlPanelModel(logSubsystem: "com.ftx1remote.ipad")
    @AppStorage(WPSDSettings.hostKey) private var host = ""
    @State private var showingSettings = false

    var body: some View {
        VStack(spacing: 8) {
            header
            Divider()
            if host.trimmingCharacters(in: .whitespaces).isEmpty {
                ContentUnavailableView {
                    Label("wpsd.noHost", systemImage: "antenna.radiowaves.left.and.right")
                } actions: {
                    Button("wpsdPane.settings") { showingSettings = true }
                }
                .frame(maxHeight: .infinity)
            } else {
                HStack(alignment: .top, spacing: 12) {
                    WPSDReflectorList(model: model)
                        .frame(width: 300)
                    Divider()
                    WPSDLastHeardList(model: model)
                }
                Divider()
                WPSDSystemRow(model: model)
            }
        }
        .onAppear {
            model.onLinkChanged = onLinkChanged
            model.start()
        }
        .onDisappear { model.stop() }
        .sheet(isPresented: $showingSettings) {
            WPSDSettingsSheet {
                // A new address or login: read the list again with it.
                model.stop()
                model.start()
            }
        }
    }

    private var header: some View {
        HStack(spacing: 10) {
            Text(verbatim: host)
                .font(.callout.monospaced())
                .foregroundStyle(.secondary)
                .lineLimit(1)
            if model.isBusy {
                ProgressView()
                Text("wpsd.working").foregroundStyle(.secondary)
            } else if let status = model.status {
                statusText(status)
                    .font(.callout)
                    .lineLimit(2)
                    .foregroundStyle(isFailure(status) ? Color.red : Color.secondary)
            }
            Spacer(minLength: 0)
            Button {
                showingSettings = true
            } label: {
                Image(systemName: "gearshape")
            }
            .buttonStyle(.bordered)
            .accessibilityLabel("wpsdPane.settings")
        }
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
private struct WPSDErrorText: View {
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

private enum WPSDActionText {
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

private struct WPSDReflectorList: View {
    @ObservedObject var model: WPSDControlPanelModel
    @State private var search = ""
    @State private var selection: WPSDReflector.ID?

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
                if model.isLoadingReflectors { ProgressView() }
                Button {
                    Task { await model.loadReflectors() }
                } label: {
                    Image(systemName: "arrow.clockwise")
                }
                .accessibilityLabel("common.refresh")
                .disabled(model.isLoadingReflectors)
            }
            VStack(alignment: .leading, spacing: 2) {
                Text("wpsd.currentLink").font(.caption).foregroundStyle(.secondary)
                Text(verbatim: model.currentLink ?? "—")
                    .font(.body.weight(.medium))
                    .lineLimit(2)
            }
            if let error = model.reflectorError {
                WPSDErrorText(error: error)
                    .font(.footnote)
                    .foregroundStyle(.red)
                    .fixedSize(horizontal: false, vertical: true)
            }
            TextField("wpsd.searchReflectors", text: $search)
                .textFieldStyle(.roundedBorder)
                .autocorrectionDisabled()
            // Tap to pick, then Link: a stray tap mustn't move the hotspot.
            ScrollView {
                LazyVStack(spacing: 0) {
                    ForEach(filtered) { reflector in
                        row(reflector)
                    }
                }
            }
            .background(Color(.systemBackground), in: RoundedRectangle(cornerRadius: 8))
            HStack(spacing: 8) {
                Button("wpsd.link") {
                    if let id = selection { Task { await model.link(to: id) } }
                }
                .buttonStyle(.borderedProminent)
                .disabled(selection == nil || model.isBusy)
                Button("wpsd.unlink") {
                    Task { await model.link(to: nil) }
                }
                .disabled(model.isBusy || model.reflectors.isEmpty)
                Spacer(minLength: 0)
                Button("wpsd.parrot") {
                    Task { await model.link(to: Self.parrot) }
                }
                .disabled(model.isBusy || !model.reflectors.contains { $0.id == Self.parrot })
            }
            .buttonStyle(.bordered)
            .lineLimit(1)
            .minimumScaleFactor(0.7)
        }
        .onChange(of: model.currentReflectorID, initial: true) { _, id in
            if selection == nil { selection = id }
        }
    }

    private func row(_ reflector: WPSDReflector) -> some View {
        Button {
            selection = reflector.id
        } label: {
            HStack(spacing: 8) {
                Text(verbatim: reflector.id)
                    .font(.footnote.monospaced())
                    .foregroundStyle(.secondary)
                Text(verbatim: reflector.name)
                    .font(.callout)
                    .lineLimit(1)
                Spacer(minLength: 0)
                if reflector.id == model.currentReflectorID {
                    Image(systemName: "link")
                        .foregroundStyle(.tint)
                        .accessibilityLabel("wpsd.currentLink")
                }
            }
            .padding(.horizontal, 8)
            .frame(minHeight: 36)
            .contentShape(Rectangle())
            .background(selection == reflector.id ? Color.accentColor.opacity(0.3) : Color.clear)
        }
        .buttonStyle(.plain)
    }
}

private struct WPSDLastHeardList: View {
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
                        .lineLimit(2)
                }
            }
            List(model.lastHeard) { row in
                VStack(alignment: .leading, spacing: 2) {
                    HStack {
                        Text(verbatim: row.suffix.isEmpty ? row.callsign : "\(row.callsign)-\(row.suffix)")
                            .fontWeight(row.isLive ? .bold : .semibold)
                        Spacer()
                        if row.isLive {
                            Text(verbatim: "TX").foregroundStyle(.red).fontWeight(.semibold)
                        } else if let seconds = row.durationSeconds {
                            Text(verbatim: String(format: "%.1f s", seconds)).monospacedDigit()
                        }
                    }
                    HStack(spacing: 8) {
                        // "2026-12-12 23:23:53" (UTC) → "23:23:53".
                        Text(verbatim: row.timeUTC.split(separator: " ").last.map(String.init) ?? row.timeUTC)
                            .monospacedDigit()
                        Text(verbatim: row.mode)
                        Text(verbatim: row.target).lineLimit(1)
                        Spacer(minLength: 0)
                        Text(verbatim: row.loss.isEmpty ? row.source : "\(row.source) \(row.loss)")
                    }
                    .font(.caption)
                    .foregroundStyle(.secondary)
                }
                .listRowInsets(EdgeInsets(top: 4, leading: 8, bottom: 4, trailing: 8))
            }
            .listStyle(.plain)
            .clipShape(RoundedRectangle(cornerRadius: 8))
        }
    }
}

private struct WPSDSystemRow: View {
    @ObservedObject var model: WPSDControlPanelModel
    @State private var pending: WPSDSystemAction?

    var body: some View {
        HStack(spacing: 8) {
            ForEach(WPSDSystemAction.allCases, id: \.self) { action in
                Button(WPSDActionText.title(action)) { pending = action }
                    .disabled(model.isBusy)
            }
            Spacer(minLength: 0)
        }
        .buttonStyle(.bordered)
        .lineLimit(1)
        .minimumScaleFactor(0.7)
        .alert(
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

/// The hotspot's address and admin login (the Mac's Settings → Devices).
private struct WPSDSettingsSheet: View {
    let onSave: () -> Void

    @AppStorage(WPSDSettings.hostKey) private var host = ""
    @AppStorage(WPSDAdminCredentials.userKey) private var adminUser = ""
    @State private var draftHost = ""
    @State private var draftUser = ""
    @State private var password = ""
    @State private var passwordLoaded = false
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    TextField("sdrPane.address", text: $draftHost)
                        .keyboardType(.URL)
                    TextField(WPSDAdminCredentials.defaultUser, text: $draftUser)
                    SecureField("sdrPane.password", text: $password)
                        .disabled(!passwordLoaded)
                } footer: {
                    Text("wpsdPane.footer")
                }
                .textInputAutocapitalization(.never)
                .autocorrectionDisabled()
            }
            .navigationTitle(Text(verbatim: "WPSD"))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("common.cancel") { dismiss() }
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button("common.done", action: save)
                }
            }
        }
        .presentationDetents([.medium])
        .task {
            draftHost = host
            draftUser = adminUser
            password = await Task.detached { WPSDAdminCredentials.readPassword(logSubsystem: "com.ftx1remote.ipad") }.value
            passwordLoaded = true
        }
    }

    private func save() {
        host = draftHost.trimmingCharacters(in: .whitespacesAndNewlines)
        adminUser = draftUser.trimmingCharacters(in: .whitespacesAndNewlines)
        let password = password
        let write = passwordLoaded
        Task {
            if write {
                await Task.detached { WPSDAdminCredentials.writePassword(password, logSubsystem: "com.ftx1remote.ipad") }.value
            }
            onSave()
        }
        dismiss()
    }
}
