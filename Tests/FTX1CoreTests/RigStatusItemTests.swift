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

    func testRadioInformationTuningDigit() {
        XCTAssertEqual(RadioInformation(reply: "RI00000100")?.isTuning, true)
        XCTAssertEqual(RadioInformation(reply: "RI00000000")?.isTuning, false)
    }
}
