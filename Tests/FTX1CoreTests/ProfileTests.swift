import XCTest
@testable import FTX1Core

/// A rig as a table of read commands to values.
private actor FakeRig: ProfileRig {
    var values: [String: String]
    private(set) var writes: [String] = []
    var rejected: Set<String> = []
    var lost = false

    init(_ values: [String: String]) { self.values = values }

    func reject(_ id: String) { rejected.insert(id) }
    func drop() { lost = true }

    func profileRead(_ command: String) async throws -> String {
        if lost { throw RigctldError.connectionLost }
        guard let value = values[command] else { return "?;" }
        return command + value + ";"
    }

    func profileWrite(_ command: String) async throws {
        writes.append(command)
        // The longest setting id the command starts with.
        guard let id = values.keys.filter({ command.hasPrefix($0) }).max(by: { $0.count < $1.count }),
              !rejected.contains(id) else { return }
        values[id] = String(command.dropFirst(id.count))
    }

    func profileWriteText(_ command: String, value: String) async throws {
        writes.append("w " + command + value)
        values[command] = value
    }

    func setSubVFOMemoryMode(memory: Bool) async throws {
        writes.append("subVM \(memory)")
        values["VM1"] = memory ? "11" : "00"
    }
}

final class ProfileTests: XCTestCase {
    private let base: [String: String] = [
        "ST": "0", "FR": "00", "MC0": "00001", "VM0": "00", "MC1": "00034", "VM1": "00", "FT": "0",
        "FA": "007050000", "MD0": "1", "FB": "440400000", "MD1": "4", "CF000": "00000", "CF001": "+0000",
        "PC": "2025", "NA0": "0", "SH0": "013", "GT0": "6", "EX010101": "+00",
    ]

    func testCatalogLeavesOutLinkAndActionItems() {
        let labels = ProfileCatalog.items.map(\.label)
        XCTAssertFalse(labels.contains { $0.contains("CAT-") })
        XCTAssertFalse(labels.contains { $0.contains("ALL RESET") || $0.contains("FORMAT") })
        XCTAssertNil(ProfileCatalog.itemsByID["MX"])
        XCTAssertNil(ProfileCatalog.itemsByID["TX"])
        XCTAssertEqual(ProfileCatalog.itemsByID.count, ProfileCatalog.items.count)
        XCTAssertGreaterThan(ProfileCatalog.items.count, 350)
    }

    func testTuningCycleAndNonNumericValuesAreNotSettings() {
        XCTAssertFalse(ProfileCatalog.itemsByID["AC"]!.accepts("103"))
        XCTAssertTrue(ProfileCatalog.itemsByID["AC"]!.accepts("101"))
        XCTAssertFalse(ProfileCatalog.itemsByID["BP11"]!.accepts("F35"))
    }

    func testCaptureSkipsWhatTheRigDoesNotAnswer() async throws {
        let rig = FakeRig(base)
        let values = try await ProfileEngine(rig: rig).capture()
        XCTAssertEqual(values, base)
        let writes = await rig.writes
        XCTAssertTrue(writes.isEmpty)
    }

    func testCaptureKeepsTheVFOFrequencyUnderRXClarifier() async throws {
        var rig = base
        rig["FA"] = "007050200"
        rig["CF000"] = "10000"
        rig["CF001"] = "+0200"
        let values = try await ProfileEngine(rig: FakeRig(rig)).capture()
        XCTAssertEqual(values["FA"], "007050000")
    }

    func testDifferencesTreatAGCAutoAsOneValue() {
        let engine = ProfileEngine(rig: FakeRig([:]))
        var profile = base
        profile["GT0"] = "4"
        XCTAssertTrue(engine.differences(profile: profile, current: base).isEmpty)
        profile["MD0"] = "3"
        profile["EX010101"] = "-05"
        XCTAssertEqual(engine.differences(profile: profile, current: base).map(\.id), ["MD0", "EX010101"])
    }

    func testApplyWritesOnlyDifferencesInOrderAndOnlyTickedGroups() async throws {
        let rig = FakeRig(base)
        var profile = base
        profile["FA"] = "014074000"
        profile["MD0"] = "C"
        profile["SH0"] = "010"
        profile["EX010101"] = "-05"
        let report = try await ProfileEngine(rig: rig).apply(
            profile: profile, current: base, groups: [.operating, .functions])
        let writes = await rig.writes
        XCTAssertEqual(writes, ["FA014074000", "MD0C", "SH0010"])
        XCTAssertEqual(report, ProfileApplyReport(written: 3))
    }

    func testMemoryModeSelectsTheChannelFirstAndLeavesTheVFOAlone() async throws {
        let rig = FakeRig(base)
        var profile = base
        profile["VM0"] = "11"
        profile["MC0"] = "00012"
        profile["FA"] = "146940000"
        profile["VM1"] = "11"
        _ = try await ProfileEngine(rig: rig).apply(profile: profile, current: base, groups: [.operating])
        let writes = await rig.writes
        XCTAssertEqual(writes, ["MC000012", "MC000012", "VM011", "subVM true"])
    }

    func testRejectedWritesAreReported() async throws {
        let rig = FakeRig(base)
        await rig.reject("PC")
        var profile = base
        profile["PC"] = "2050"
        let report = try await ProfileEngine(rig: rig).apply(profile: profile, current: base, groups: [.functions])
        XCTAssertEqual(report.failed, ["PC"])
        XCTAssertEqual(report.written, 0)
    }

    func testApplyStopsBeforeWritingWhenTold() async throws {
        let rig = FakeRig(base)
        var profile = base
        profile["PC"] = "2050"
        let report = try await ProfileEngine(rig: rig).apply(
            profile: profile, current: base, groups: [.functions], shouldStop: { true })
        XCTAssertTrue(report.stopped)
        let writes = await rig.writes
        XCTAssertTrue(writes.isEmpty)
    }

    func testTextWithSpacesUsesTheTextWrite() async throws {
        let id = try XCTUnwrap(ProfileCatalog.items.first { item in
            if case .menu(let setting) = item.format, case .text = setting.valueType { return true }
            return false
        }?.id)
        let rig = FakeRig([id: "OLD"])
        _ = try await ProfileEngine(rig: rig).apply(
            profile: [id: "HELLO THERE"], current: [id: "OLD"], groups: Set(ProfileGroup.allCases))
        let writes = await rig.writes
        XCTAssertEqual(writes, ["w " + id + "HELLO THERE"])
    }

    func testLostLinkThrows() async {
        let rig = FakeRig(base)
        await rig.drop()
        do {
            _ = try await ProfileEngine(rig: rig).capture()
            XCTFail("expected a throw")
        } catch {
            XCTAssertEqual(error as? RigctldError, .connectionLost)
        }
    }

    @MainActor
    func testStoreRoundTripAndImportNeverOverwrites() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: folder) }
        let store = ProfileStore(directory: folder)
        let profile = RadioProfile(name: "Contest", values: base, created: Date(timeIntervalSince1970: 1_800_000_000))
        try store.save(profile)
        try store.saveBackup(RadioProfile(name: "Backup", values: [:]))
        let exported = folder.appendingPathComponent("\(profile.id.uuidString).json")
        try store.importProfile(from: exported)
        let reread = ProfileStore(directory: folder)
        XCTAssertEqual(reread.profiles.count, 2)
        XCTAssertEqual(Set(reread.profiles.map(\.id)).count, 2)
        XCTAssertEqual(reread.profiles.first { $0.id == profile.id }, profile)
        XCTAssertEqual(reread.backup?.name, "Backup")
    }
}
