import XCTest
@testable import FTX1Core

@MainActor
final class TuneCarrierTests: XCTestCase {
    private final class FakeLink: TuneLink {
        var rigState = RigState()
        var isTuneLinkUp = true
        var isTransmitting = false
        var isCarrierKeyed = false
        var gate: String?
        var gatedMode: RigMode?
        var log: [String] = []
        var fed = 0

        init() {
            rigState.frequencyHz = 14_200_000
            rigState.mode = .usb
            rigState.powerLevel = 0.5
            rigState.transmitEnabled = true
        }

        func tuneGateReason(for state: RigState) -> String? {
            gatedMode = state.mode
            return gate
        }
        func tuneSend(_ command: RigCommand) {
            switch command {
            case .setMode(let mode): log.append("mode \(mode.displayName)")
            case .setPowerLevel(let level): log.append("power \(level)")
            default: log.append("other")
            }
        }
        func tuneKey() { log.append("key"); rigState.ptt = true }
        func tuneFeed(_ silence: Data) { fed += silence.count }
        func tuneUnkey() { log.append("unkey"); rigState.ptt = false }
    }

    private func timing(timeout: TimeInterval = 5) -> TuneCarrier.Timing {
        var timing = TuneCarrier.Timing()
        timing.timeout = timeout
        timing.tick = 0.01
        timing.keyLossGrace = 0.05
        timing.keyLossLimit = 0.05
        return timing
    }

    func testKeysInCWAt15WAndRestoresEvenBeforeTheRigReportedIt() {
        let link = FakeLink()
        let tune = TuneCarrier(timing: timing())
        tune.start(link)
        XCTAssertEqual(link.gatedMode, .cw)
        tune.stop()
        XCTAssertEqual(link.log, ["mode CW", "power 0.15", "key", "unkey", "mode USB", "power 0.5"])
    }

    func testAModeChangedByTheOperatorIsKept() async throws {
        let link = FakeLink()
        let tune = TuneCarrier(timing: timing())
        tune.start(link)
        link.rigState.mode = .cw
        link.rigState.powerLevel = 0.15
        try await Task.sleep(for: .seconds(0.1))
        link.rigState.mode = .fm
        link.rigState.powerLevel = 0.3
        tune.stop()
        XCTAssertEqual(link.log, ["mode CW", "power 0.15", "key", "unkey"])
        XCTAssertGreaterThan(link.fed, 0)
    }

    func testRefusedWhileTheGateOrTheSideSaysNo() {
        let link = FakeLink()
        let tune = TuneCarrier(timing: timing())
        link.gate = "locked"
        tune.start(link)
        XCTAssertEqual(tune.message, "locked")
        link.gate = nil
        link.rigState.txSide = .sub
        tune.start(link)
        XCTAssertFalse(tune.isTuning)
        XCTAssertEqual(link.log, [])
    }

    func testStopsOnTimeoutAndWhenKeyingEnds() async throws {
        let link = FakeLink()
        let timed = TuneCarrier(timing: timing(timeout: 0.1))
        timed.start(link)
        try await Task.sleep(for: .seconds(0.4))
        XCTAssertFalse(timed.isTuning)

        let other = FakeLink()
        let dropped = TuneCarrier(timing: timing())
        dropped.start(other)
        other.rigState.ptt = false
        try await Task.sleep(for: .seconds(0.4))
        XCTAssertFalse(dropped.isTuning)
        XCTAssertTrue(other.log.contains("unkey"))
    }
}
