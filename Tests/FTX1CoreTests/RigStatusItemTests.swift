import XCTest
@testable import FTX1Core

final class RigStatusItemTests: XCTestCase {
    private func item(_ kind: RigStatusItem.Kind, _ change: (inout RigState) -> Void) -> RigStatusItem {
        var state = RigState()
        change(&state)
        return RigStatusItem.items(for: state).first { $0.kind == kind }!
    }

    func testUnreadStateLightsNothing() {
        XCTAssertFalse(RigStatusItem.items(for: RigState()).contains { $0.isOn })
    }

    func testRepeaterShiftShowsOnlyInFM() {
        XCTAssertEqual(item(.shift) { $0.mode = .fm; $0.repeaterShiftMode = 2 }.label, "−")
        XCTAssertEqual(item(.shift) { $0.mode = .fm; $0.repeaterShiftMode = 3 }.label, "ARS")
        XCTAssertFalse(item(.shift) { $0.mode = .usb; $0.repeaterShiftMode = 1 }.isOn)
    }

    func testTuneBlinksWhileTuning() {
        let tuning = item(.tune) { $0.tunerEnabled = false; $0.tunerTuning = true }
        XCTAssertTrue(tuning.isOn)
        XCTAssertTrue(tuning.isBlinking)
        XCTAssertFalse(item(.tune) { $0.tunerEnabled = true; $0.tunerTuning = false }.isBlinking)
    }

    func testPreampFollowsMainsRange() {
        XCTAssertEqual(item(.preamp) { $0.frequencyHz = 14_074_000; $0.preampMode = 2 }.label, "AMP2")
        XCTAssertFalse(item(.preamp) { $0.frequencyHz = 14_074_000; $0.preampMode = 0 }.isOn)
        XCTAssertTrue(item(.preamp) { $0.frequencyHz = 146_520_000; $0.vhfPreampEnabled = true }.isOn)
        XCTAssertFalse(item(.preamp) { $0.frequencyHz = 446_000_000; $0.preampMode = 1; $0.vhfPreampEnabled = true }.isOn)
        XCTAssertFalse(item(.att) { $0.frequencyHz = 146_520_000; $0.attEnabled = true }.isOn)
    }

    func testNarrowIsMains() {
        XCTAssertTrue(item(.narrow) { $0.filterSide = .sub; $0.narrowEnabled = false; $0.mainNarrowEnabled = true }.isOn)
        XCTAssertTrue(item(.narrow) { $0.narrowEnabled = true; $0.mainNarrowEnabled = false }.isOn)
    }

    func testAGCLabels() {
        XCTAssertEqual(item(.agc) { $0.agcMode = 5 }.label, "AGC-A")
        XCTAssertFalse(item(.agc) { $0.agcMode = 0 }.isOn)
        XCTAssertFalse(item(.agc) { $0.mode = .c4fm; $0.agcMode = 1 }.isOn)
    }

    func testRadioInformationTuningDigit() {
        XCTAssertEqual(RadioInformation(reply: "RI00000100")?.isTuning, true)
        XCTAssertEqual(RadioInformation(reply: "RI00000000")?.isTuning, false)
    }
}
