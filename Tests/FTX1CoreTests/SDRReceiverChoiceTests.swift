import XCTest
@testable import FTX1Core

final class SDRReceiverChoiceTests: XCTestCase {
    private func pick(_ choice: SDRReceiverChoice, _ hz: Int, kiwi: Bool = true, rtl: Bool = true,
                      current: SDRReceiverChoice.Receiver? = nil) -> SDRReceiverChoice.Receiver? {
        choice.receiver(rigFrequencyHz: hz, hasKiwi: kiwi, hasRTL: rtl, current: current)
    }

    func testAutoFollowsTheBand() {
        XCTAssertEqual(pick(.auto, 14_074_000), .kiwiSDR)
        XCTAssertEqual(pick(.auto, 28_400_000), .kiwiSDR)
        XCTAssertEqual(pick(.auto, 52_525_000), .rtlSDR)
        XCTAssertEqual(pick(.auto, 146_520_000), .rtlSDR)
    }

    func testAutoKeepsTheCurrentOneWithNoRigFrequency() {
        XCTAssertEqual(pick(.auto, 0, current: .rtlSDR), .rtlSDR)
        XCTAssertEqual(pick(.auto, 0), .kiwiSDR)
    }

    func testFixedChoiceAndSingleReceiver() {
        XCTAssertEqual(pick(.kiwiSDR, 146_520_000), .kiwiSDR)
        XCTAssertEqual(pick(.rtlSDR, 7_100_000), .rtlSDR)
        XCTAssertEqual(pick(.kiwiSDR, 7_100_000, kiwi: false), .rtlSDR)
        XCTAssertEqual(pick(.auto, 146_520_000, rtl: false), .kiwiSDR)
        XCTAssertNil(pick(.auto, 7_100_000, kiwi: false, rtl: false))
    }
}
