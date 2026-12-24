import XCTest
@testable import FTX1Core

@MainActor
final class LocalSDRScopeTests: XCTestCase {
    private func row(_ value: UInt8, geometry: KiwiWaterfallGeometry) -> KiwiWaterfallFrame {
        KiwiWaterfallFrame(xBin: 0, zoom: 0, bins: Data(repeating: value, count: geometry.fftSize), sequence: 0)
    }

    /// Held (transmitting): the waterfall's rows stay, the scope moves.
    func testScopeStaysLiveWhileWaterfallHolds() throws {
        let store = LocalSDRWaterfallStore()
        let geometry = KiwiWaterfallGeometry()
        store.configure(geometry: geometry, cal: 0)
        store.add(row(100, geometry: geometry))
        var held = [UInt8](repeating: 0, count: geometry.fftSize)

        store.add(row(200, geometry: geometry), holdsHistory: true)

        XCTAssertEqual(store.copyLevels(rows: 1, into: &held), 1)
        XCTAssertEqual(held[0], 100)
        let level = try XCTUnwrap(store.scope.trace?.levelsDBm.first)
        XCTAssertGreaterThan(level, -155)
    }

    func testScaleLeavesRoomAroundTheColourRange() {
        let range = LocalSDRScopeRange(floorDBm: -117, ceilingDBm: -62)
        XCTAssertEqual(range, LocalSDRScopeRange(bottomDBm: -125, topDBm: -55))
        XCTAssertEqual(range.depth(dBm: -55), 0)
        XCTAssertEqual(range.depth(dBm: -90), 0.5)
        XCTAssertEqual(range.depth(dBm: -200), 1)
    }
}
