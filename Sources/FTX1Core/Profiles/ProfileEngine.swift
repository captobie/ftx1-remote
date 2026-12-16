import Foundation

/// What `ProfileEngine` needs of the rig: `RigctldClient`, or a test's fake.
public protocol ProfileRig: Sendable {
    /// The raw answer to a raw CAT read, e.g. "SH0" → "SH0013;".
    func profileRead(_ command: String) async throws -> String
    /// A raw CAT set. A rejected one isn't reported; read back to check.
    func profileWrite(_ command: String) async throws
    /// A set whose value holds spaces (menu texts), which the usual set
    /// can't carry.
    func profileWriteText(_ command: String, value: String) async throws
    /// SUB's V/M, which the rig only takes with SUB selected.
    func setSubVFOMemoryMode(memory: Bool) async throws
}

/// One setting that differs between the radio and a profile.
public struct ProfileChange: Identifiable, Sendable, Equatable {
    public let id: String
    public let current: String
    public let target: String

    public init(id: String, current: String, target: String) {
        self.id = id
        self.current = current
        self.target = target
    }
}

public struct ProfileApplyReport: Sendable, Equatable {
    public var written = 0
    /// Settings the rig didn't take: read back different, or not at all.
    public var failed: [String] = []
    /// Stopped early (the operator cancelled, or the rig started
    /// transmitting).
    public var stopped = false
}

/// Reads the rig's settings into a profile and writes one back. Only what
/// differs is written, and every write is read back.
public struct ProfileEngine: Sendable {
    public typealias Progress = @Sendable (_ done: Int, _ total: Int) async -> Void

    private let rig: any ProfileRig
    private let items: [ProfileItem]

    public init(rig: any ProfileRig, items: [ProfileItem] = ProfileCatalog.items) {
        self.rig = rig
        self.items = items
    }

    /// Every setting the rig answers now. One it doesn't answer in this mode
    /// (e.g. AGC in C4FM) is left out; a lost link throws.
    public func capture(progress: Progress? = nil) async throws -> [String: String] {
        var values: [String: String] = [:]
        for (index, item) in items.enumerated() {
            try Task.checkCancellation()
            if let value = try await read(item) {
                values[item.id] = value
            }
            await progress?(index + 1, items.count)
        }
        return values
    }

    /// What applying `profile` over `current` would change, in write order.
    /// Settings missing from either side are left alone.
    public func differences(profile: [String: String], current: [String: String]) -> [ProfileChange] {
        items.compactMap { item in
            guard Self.isRelevant(item.id, in: profile),
                  let target = profile[item.id].map(item.normalized),
                  let now = current[item.id],
                  item.accepts(target),
                  item.normalized(now) != target
            else { return nil }
            return ProfileChange(id: item.id, current: now, target: target)
        }
    }

    /// Writes `profile`'s values for `groups`. Operating state goes first and
    /// is read just before each write, since one write moves others (a new
    /// band brings its own mode). The function settings are then read again,
    /// because they're now the new band's and mode's. The menu doesn't
    /// depend on either, so `current` — the capture the differences were
    /// shown from — is used for it.
    public func apply(
        profile: [String: String],
        current: [String: String],
        groups: Set<ProfileGroup>,
        shouldStop: @Sendable () async -> Bool = { false },
        progress: Progress? = nil
    ) async throws -> ProfileApplyReport {
        let selected = items.filter { item in
            groups.contains(item.group) && profile[item.id] != nil && Self.isRelevant(item.id, in: profile)
        }
        var report = ProfileApplyReport()
        for (index, item) in selected.enumerated() {
            await progress?(index, selected.count)
            guard let target = profile[item.id].map(item.normalized), item.accepts(target) else { continue }
            let isMenu = item.id.hasPrefix("EX")
            let now = isMenu ? current[item.id] : try await read(item)
            // Not answering now means not settable now (no such setting in
            // this mode); SET menu items the capture didn't have likewise.
            guard let now, item.normalized(now) != target else { continue }
            if Task.isCancelled {
                report.stopped = true
                break
            }
            if await shouldStop() {
                report.stopped = true
                break
            }
            try await write(item, target, profile: profile)
            if try await read(item).map(item.normalized) == target {
                report.written += 1
            } else {
                report.failed.append(item.id)
            }
        }
        await progress?(selected.count, selected.count)
        return report
    }

    /// Whether a profile's value for `id` means anything given the rest of
    /// it: a memory channel's frequency and mode are the channel's, not the
    /// VFO's, and a channel number only matters in memory mode.
    static func isRelevant(_ id: String, in profile: [String: String]) -> Bool {
        let split = profile["ST"] == "1"
        switch id {
        case "MC0": return profile["VM0"] == "11"
        case "FA", "MD0": return profile["VM0"] != "11"
        case "MC1": return profile["VM1"] == "11"
        case "MD1": return profile["VM1"] != "11"
        // In split "FB" is MAIN's TX VFO, whatever SUB is doing.
        case "FB": return split || profile["VM1"] != "11"
        // Split sets the single display itself.
        case "FR": return !split
        // PMS and the other memory kinds aren't set from here.
        case "VM0", "VM1": return profile[id] == "00" || profile[id] == "11"
        default: return true
        }
    }

    private func read(_ item: ProfileItem) async throws -> String? {
        guard var value = try await answer(to: item.id), item.accepts(value) else { return nil }
        // With RX CLAR on, "FA" answers the clarified frequency; keep the
        // VFO's, or writing it back would add the offset twice.
        if item.id == "FA", let hz = Int(value),
           try await answer(to: "CF000")?.first == "1",
           let offset = try await answer(to: "CF001").flatMap({ Int($0) }) {
            value = String(format: "%09d", hz - offset)
        }
        return value
    }

    /// The value part of a read's answer. nil when the rig says "?;", answers
    /// something else, or not at all; throws when the link itself is gone.
    private func answer(to command: String) async throws -> String? {
        let reply: String
        do {
            reply = try await rig.profileRead(command)
        } catch let error as RigctldError where error == .connectionLost || error == .notConnected {
            throw error
        } catch is CancellationError {
            throw CancellationError()
        } catch {
            return nil
        }
        guard reply.hasPrefix(command) else { return nil }
        var value = String(reply.dropFirst(command.count))
        if value.hasSuffix(";") { value.removeLast() }
        return value
    }

    private func write(_ item: ProfileItem, _ value: String, profile: [String: String]) async throws {
        switch item.id {
        case "VM0" where value == "11":
            // The rig ignores "VM011" unless "MC0" was written just before.
            if let channel = try await answer(to: "MC0") {
                try await rig.profileWrite("MC0" + channel)
            }
            try await rig.profileWrite("VM011")
        case "VM1":
            try await rig.setSubVFOMemoryMode(memory: value == "11")
        default:
            if value.contains(" ") {
                try await rig.profileWriteText(item.id, value: value)
            } else {
                try await rig.profileWrite(item.id + value)
            }
        }
    }
}

extension RigctldClient: ProfileRig {
    public func profileRead(_ command: String) async throws -> String {
        try await sendRawCommand(command)
    }

    public func profileWrite(_ command: String) async throws {
        try await sendRawFireAndForget(command)
    }
}
