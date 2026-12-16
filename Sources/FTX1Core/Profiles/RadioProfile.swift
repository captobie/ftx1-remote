import Foundation

/// A saved snapshot of the rig's settings. The file (and Export/Import) is
/// this as JSON — the same on the Mac and Windows (`Services/ProfileStore.cs`).
public struct RadioProfile: Codable, Identifiable, Sendable, Equatable {
    public static let currentFormat = 1

    public var format: Int
    public var id: UUID
    public var name: String
    public var created: Date
    /// The rig's own characters by read command — see `ProfileItem`.
    public var values: [String: String]

    public init(name: String, values: [String: String], created: Date = Date(), id: UUID = UUID()) {
        format = Self.currentFormat
        self.id = id
        self.name = name
        self.created = created
        self.values = values
    }

    public static func decode(_ data: Data) throws -> RadioProfile {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        let profile = try decoder.decode(RadioProfile.self, from: data)
        guard profile.format <= currentFormat else {
            throw DecodingError.dataCorrupted(.init(codingPath: [], debugDescription: "newer profile format"))
        }
        return profile
    }

    public func encoded() throws -> Data {
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        return try encoder.encode(self)
    }
}

/// The saved profiles, one file each, and the settings as they were before
/// the last apply.
@MainActor
public final class ProfileStore: ObservableObject {
    @Published public private(set) var profiles: [RadioProfile] = []
    @Published public private(set) var backup: RadioProfile?

    private let directory: URL?
    private static let backupName = "before-last-apply.json"

    public init(directory: URL? = SettingsStore.dataDirectory?.appendingPathComponent("profiles", isDirectory: true)) {
        self.directory = directory
        if let directory {
            try? FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        }
        reload()
    }

    private func reload() {
        guard let directory,
              let files = try? FileManager.default.contentsOfDirectory(at: directory, includingPropertiesForKeys: nil)
        else { return }
        var found: [RadioProfile] = []
        for file in files where file.pathExtension == "json" {
            guard let data = try? Data(contentsOf: file), let profile = try? RadioProfile.decode(data) else { continue }
            if file.lastPathComponent == Self.backupName {
                backup = profile
            } else {
                found.append(profile)
            }
        }
        profiles = Self.sorted(found)
    }

    private static func sorted(_ profiles: [RadioProfile]) -> [RadioProfile] {
        profiles.sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
    }

    private func file(for id: UUID) -> URL? {
        directory?.appendingPathComponent("\(id.uuidString).json")
    }

    /// Adds the profile, or replaces the one with its id.
    public func save(_ profile: RadioProfile) throws {
        guard let file = file(for: profile.id) else { throw CocoaError(.fileNoSuchFile) }
        try profile.encoded().write(to: file, options: .atomic)
        profiles = Self.sorted(profiles.filter { $0.id != profile.id } + [profile])
    }

    public func delete(_ profile: RadioProfile) {
        if let file = file(for: profile.id) {
            try? FileManager.default.removeItem(at: file)
        }
        profiles.removeAll { $0.id == profile.id }
    }

    public func saveBackup(_ profile: RadioProfile) throws {
        guard let directory else { throw CocoaError(.fileNoSuchFile) }
        try profile.encoded().write(to: directory.appendingPathComponent(Self.backupName), options: .atomic)
        backup = profile
    }

    /// Adds a profile from an exported file, under a new id so it never
    /// replaces one already here.
    public func importProfile(from url: URL) throws {
        var profile = try RadioProfile.decode(Data(contentsOf: url))
        profile.id = UUID()
        try save(profile)
    }
}
