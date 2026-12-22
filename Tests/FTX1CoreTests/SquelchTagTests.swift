import XCTest
@testable import FTX1Core

final class SquelchTagTests: XCTestCase {
    func testRigWording() {
        let tags = (0...5).map { RigState.squelchTag($0, mode: .fm) }
        XCTAssertEqual(tags, [nil, "ENC", "TSQ", "DCS", "PR", "RTN"])
    }

    func testOnlyInFM() {
        XCTAssertEqual(RigState.squelchTag(2, mode: .dataFM), "TSQ")
        XCTAssertNil(RigState.squelchTag(2, mode: .usb))
        XCTAssertNil(RigState.squelchTag(2, mode: .c4fm))
        XCTAssertNil(RigState.squelchTag(2, mode: nil))
        XCTAssertNil(RigState.squelchTag(nil, mode: .fm))
    }
}
