import AppKit
import Combine
import FTX1Core
import SwiftUI
import UniformTypeIdentifiers

/// What the Profiles window is doing with the rig. Owned by the window, and
/// holds `hub` without observing it, so nothing here re-renders on polls.
@MainActor
final class ProfilesModel: ObservableObject {
    struct Busy {
        var applying: Bool
        var done = 0
        var total = 1
    }

    /// The differences shown before an apply.
    struct Review: Identifiable {
        let id = UUID()
        let profile: RadioProfile
        let current: [String: String]
        let changes: [ProfileChange]
    }

    @Published private(set) var busy: Busy?
    @Published var review: Review?
    @Published var message: String?

    private let hub: HubService
    let store: ProfileStore
    private var task: Task<Void, Never>?

    init(hub: HubService, store: ProfileStore) {
        self.hub = hub
        self.store = store
    }

    func cancel() {
        task?.cancel()
    }

    /// A new profile, or `replacing`'s settings taken again.
    func snapshot(name: String, replacing: RadioProfile? = nil) {
        run(applying: false) { [self] in
            let values = try await capture()
            var profile = RadioProfile(name: name, values: values)
            if let replacing { profile.id = replacing.id }
            try store.save(profile)
            let skipped = ProfileCatalog.items.count - values.count
            message = String(localized: "profiles.saved \(name) \(values.count) \(skipped)")
        }
    }

    func prepareApply(_ profile: RadioProfile) {
        run(applying: false) { [self] in
            let current = try await capture()
            let changes = hub.profileEngine.differences(profile: profile.values, current: current)
            review = Review(profile: profile, current: current, changes: changes)
        }
    }

    func apply(_ review: Review, groups: Set<ProfileGroup>) {
        run(applying: true) { [self] in
            // Keeping what's there now, except while going back to it.
            if review.profile.id != store.backup?.id {
                try store.saveBackup(RadioProfile(
                    name: String(localized: "profiles.beforeLastApply"), values: review.current))
            }
            defer { hub.profileDidApply() }
            let report = try await hub.profileEngine.apply(
                profile: review.profile.values, current: review.current, groups: groups,
                shouldStop: { await self.shouldStop() },
                progress: { done, total in await self.progress(done, total) })
            var lines = [String(localized: "profiles.written \(report.written)")]
            if report.stopped { lines.append(String(localized: "profiles.stopped")) }
            if !report.failed.isEmpty {
                let names = report.failed.compactMap { ProfileCatalog.itemsByID[$0]?.label }.joined(separator: ", ")
                lines.append(String(localized: "profiles.notTaken \(names)"))
            }
            message = lines.joined(separator: "\n")
        }
    }

    private func shouldStop() -> Bool {
        hub.profileBlockReason != nil
    }

    private func progress(_ done: Int, _ total: Int) {
        busy?.done = done
        busy?.total = max(total, 1)
    }

    private func capture() async throws -> [String: String] {
        try await hub.profileEngine.capture(progress: { done, total in await self.progress(done, total) })
    }

    private func run(applying: Bool, _ work: @escaping @MainActor () async throws -> Void) {
        guard busy == nil else { return }
        if let reason = hub.profileBlockReason {
            message = reason
            return
        }
        busy = Busy(applying: applying)
        message = nil
        hub.isProfileBusy = true
        task = Task {
            defer { hub.isProfileBusy = false }
            do {
                try await work()
            } catch is CancellationError {
                message = String(localized: "profiles.cancelled")
            } catch {
                message = String(localized: "profiles.failed \(error.localizedDescription)")
            }
            busy = nil
        }
    }
}

/// Tools → Profiles: saved snapshots of the rig's settings.
struct ProfilesWindowView: View {
    @StateObject private var store: ProfileStore
    @StateObject private var model: ProfilesModel
    @State private var selection: UUID?
    @State private var naming: Naming?
    @State private var name = ""
    @State private var confirmingDelete = false
    @State private var confirmingUpdate = false

    private enum Naming {
        case new
        case rename(RadioProfile)
    }

    init(hub: HubService) {
        let store = ProfileStore()
        _store = StateObject(wrappedValue: store)
        _model = StateObject(wrappedValue: ProfilesModel(hub: hub, store: store))
    }

    private var selected: RadioProfile? {
        store.profiles.first { $0.id == selection }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            List(store.profiles, selection: $selection) { profile in
                HStack {
                    Text(verbatim: profile.name)
                    Spacer()
                    Text(profile.created, format: .dateTime.year().month().day().hour().minute())
                        .themedSecondaryForeground()
                }
                .tag(profile.id)
            }
            .contextMenu(forSelectionType: UUID.self) { _ in } primaryAction: { ids in
                if let profile = store.profiles.first(where: { ids.contains($0.id) }) {
                    model.prepareApply(profile)
                }
            }
            .overlay {
                if store.profiles.isEmpty {
                    Text("profiles.empty")
                        .multilineTextAlignment(.center)
                        .themedSecondaryForeground()
                        .padding()
                }
            }

            if let busy = model.busy {
                HStack {
                    ProgressView(value: Double(busy.done), total: Double(busy.total)) {
                        Text(busy.applying ? "profiles.writing" : "profiles.reading")
                    }
                    Button("common.cancel") { model.cancel() }
                        .buttonStyle(ThemedButtonStyle())
                }
            } else if let message = model.message {
                Text(verbatim: message)
                    .textSelection(.enabled)
                    .lineLimit(6)
            }

            buttons
                .disabled(model.busy != nil)
        }
        .padding()
        .frame(minWidth: 560, minHeight: 360)
        .alert(namingTitle, isPresented: Binding(get: { naming != nil }, set: { if !$0 { naming = nil } })) {
            TextField("profiles.name", text: $name)
            Button("common.ok") { commitName() }
                .disabled(name.trimmingCharacters(in: .whitespaces).isEmpty)
            Button("common.cancel", role: .cancel) {}
        }
        .confirmationDialog("profiles.deleteConfirm \(selected?.name ?? "")", isPresented: $confirmingDelete) {
            Button("profiles.delete", role: .destructive) {
                if let selected { store.delete(selected) }
            }
        }
        .confirmationDialog("profiles.updateConfirm \(selected?.name ?? "")", isPresented: $confirmingUpdate) {
            Button("profiles.update") {
                if let selected { model.snapshot(name: selected.name, replacing: selected) }
            }
        }
        .sheet(item: $model.review) { review in
            ProfileReviewSheet(review: review) { groups in
                model.review = nil
                model.apply(review, groups: groups)
            } cancel: {
                model.review = nil
            }
        }
    }

    private var buttons: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                Button("profiles.new") {
                    name = ""
                    naming = .new
                }
                Button("profiles.apply") {
                    if let selected { model.prepareApply(selected) }
                }
                .disabled(selected == nil)
                Button("profiles.update") { confirmingUpdate = true }
                    .disabled(selected == nil)
                Spacer()
                Button("profiles.undo") {
                    if let backup = store.backup { model.prepareApply(backup) }
                }
                .disabled(store.backup == nil)
            }
            HStack {
                Button("profiles.rename") {
                    if let selected {
                        name = selected.name
                        naming = .rename(selected)
                    }
                }
                .disabled(selected == nil)
                Button("profiles.delete") { confirmingDelete = true }
                    .disabled(selected == nil)
                Spacer()
                Button("profiles.import") { importProfile() }
                Button("profiles.export") { exportProfile() }
                    .disabled(selected == nil)
            }
        }
        .buttonStyle(ThemedButtonStyle())
    }

    private var namingTitle: LocalizedStringKey {
        if case .rename = naming { return "profiles.renameTitle" }
        return "profiles.newTitle"
    }

    private func commitName() {
        let trimmed = name.trimmingCharacters(in: .whitespaces)
        guard !trimmed.isEmpty else { return }
        switch naming {
        case .new:
            model.snapshot(name: trimmed)
        case .rename(var profile):
            profile.name = trimmed
            save { try store.save(profile) }
        case nil:
            break
        }
    }

    private func save(_ work: () throws -> Void) {
        do {
            try work()
        } catch {
            model.message = String(localized: "profiles.failed \(error.localizedDescription)")
        }
    }

    private func importProfile() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.json]
        guard panel.runModal() == .OK, let url = panel.url else { return }
        save { try store.importProfile(from: url) }
    }

    private func exportProfile() {
        guard let selected else { return }
        let panel = NSSavePanel()
        panel.allowedContentTypes = [.json]
        panel.nameFieldStringValue = selected.name.replacingOccurrences(of: "/", with: "-") + ".json"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        save { try selected.encoded().write(to: url, options: .atomic) }
    }
}

/// What applying would change, by group, each with a checkbox.
private struct ProfileReviewSheet: View {
    let review: ProfilesModel.Review
    let apply: (Set<ProfileGroup>) -> Void
    let cancel: () -> Void

    @State private var excluded: Set<ProfileGroup> = []

    private var sections: [(group: ProfileGroup, changes: [ProfileChange])] {
        ProfileGroup.allCases.compactMap { group in
            let changes = review.changes.filter { ProfileCatalog.itemsByID[$0.id]?.group == group }
            return changes.isEmpty ? nil : (group, changes)
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(verbatim: review.profile.name)
                .font(.headline)
            if review.changes.isEmpty {
                Text("profiles.noDifferences")
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                List {
                    ForEach(sections, id: \.group) { section in
                        Section {
                            ForEach(section.changes) { change in
                                row(change)
                            }
                        } header: {
                            Toggle(isOn: included(section.group)) {
                                Text(verbatim: "\(title(section.group)) (\(section.changes.count))")
                            }
                        }
                    }
                }
                Text("profiles.bandModeNote")
                    .font(.caption)
                    .themedSecondaryForeground()
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                Spacer()
                Button("common.cancel", role: .cancel) { cancel() }
                    .keyboardShortcut(.cancelAction)
                Button("profiles.applyNow") {
                    apply(Set(ProfileGroup.allCases).subtracting(excluded))
                }
                .keyboardShortcut(.defaultAction)
                .disabled(sections.allSatisfy { excluded.contains($0.group) })
            }
        }
        .padding()
        .frame(width: 560, height: 520)
    }

    @ViewBuilder
    private func row(_ change: ProfileChange) -> some View {
        if let item = ProfileCatalog.itemsByID[change.id] {
            HStack(alignment: .firstTextBaseline) {
                Text(verbatim: item.label)
                Spacer()
                Text(verbatim: "\(item.displayValue(change.current)) → \(item.displayValue(change.target))")
                    .monospacedDigit()
                    .multilineTextAlignment(.trailing)
            }
            .opacity(excluded.contains(item.group) ? 0.4 : 1)
        }
    }

    private func title(_ group: ProfileGroup) -> String {
        if let name = group.menuName { return name }
        return group == .operating
            ? String(localized: "profiles.group.operating")
            : String(localized: "profiles.group.functions")
    }

    private func included(_ group: ProfileGroup) -> Binding<Bool> {
        Binding {
            !excluded.contains(group)
        } set: { on in
            if on { excluded.remove(group) } else { excluded.insert(group) }
        }
    }
}
