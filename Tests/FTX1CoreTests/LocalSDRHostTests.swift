import XCTest
@testable import FTX1Core

/// Which address counts as the operator's own Kiwi (the only one that gets
/// the keychain password when the WebSDR window opens it natively).
final class LocalSDRHostTests: XCTestCase {
    func testSameHostIgnoresCaseSchemeSlashAndDefaultPort() {
        XCTAssertTrue(LocalSDRModel.isSameHost("kiwi.local", "Kiwi.Local:8073"))
        XCTAssertTrue(LocalSDRModel.isSameHost("http://kiwi.local:8073/", "kiwi.local"))
        XCTAssertTrue(LocalSDRModel.isSameHost(" 192.168.1.20:8074 ", "192.168.1.20:8074"))
    }

    func testDifferentPortOrHostIsNotTheSame() {
        XCTAssertFalse(LocalSDRModel.isSameHost("kiwi.local:8074", "kiwi.local"))
        XCTAssertFalse(LocalSDRModel.isSameHost("kiwi.local", "kiwi2.local"))
    }

    func testEmptyIsNeverTheSame() {
        XCTAssertFalse(LocalSDRModel.isSameHost("", ""))
        XCTAssertFalse(LocalSDRModel.isSameHost("", "kiwi.local"))
    }
}

/// The name sent as the Kiwi's ident_user.
final class KiwiIdentUserTests: XCTestCase {
    func testCallsignUppercasedAndTrimmed() {
        XCTAssertEqual(KiwiProtocol.identUser(callsign: " k7cma "), "K7CMA")
    }

    func testNoCallsignIsNOCALL() {
        XCTAssertEqual(KiwiProtocol.identUser(callsign: ""), "NOCALL")
        XCTAssertEqual(KiwiProtocol.identUser(callsign: "   "), "NOCALL")
    }
}
