import XCTest
@testable import FTX1Core

final class CWSoftKeyerTests: XCTestCase {
    /// 20 WPM: a 60 ms dit.
    private func keyer(modeB: Bool = true) -> CWSoftKeyer {
        var keyer = CWSoftKeyer()
        keyer.wpm = 20
        keyer.iambicModeB = modeB
        return keyer
    }

    /// Mark lengths in ms.
    private func marks(_ transitions: [CWSoftKeyer.Transition]) -> [Int] {
        var result: [Int] = []
        var down: Double?
        for transition in transitions {
            if transition.down {
                down = transition.time
            } else if let start = down {
                result.append(Int(((transition.time - start) * 1000).rounded()))
                down = nil
            }
        }
        return result
    }

    func testTapSendsOneFullDit() {
        var keyer = keyer()
        var out = keyer.contact(.tip, pressed: true, at: 1)
        out += keyer.contact(.tip, pressed: false, at: 1.02)
        out += keyer.advance(to: 3)
        XCTAssertEqual(marks(out), [60])
        XCTAssertNil(keyer.nextDeadline)
    }

    func testHeldDahRepeatsOnTheBeatHoweverLateTheTimer() {
        var keyer = keyer()
        var out = keyer.contact(.ring, pressed: true, at: 1)
        out += keyer.advance(to: 1.70)   // one very late call
        XCTAssertEqual(out.filter(\.down).map { Int(($0.time * 1000).rounded()) }, [1000, 1240, 1480])
    }

    func testSqueezeAlternatesAndModeBAddsOneElement() {
        for (modeB, expected) in [(true, [60, 180, 60]), (false, [60, 180])] {
            var keyer = keyer(modeB: modeB)
            var out = keyer.contact(.tip, pressed: true, at: 1)
            out += keyer.contact(.ring, pressed: true, at: 1.015)
            // Both let go during the dah (1.12–1.30 s).
            out += keyer.contact(.tip, pressed: false, at: 1.20)
            out += keyer.contact(.ring, pressed: false, at: 1.215)
            out += keyer.advance(to: 3)
            XCTAssertEqual(marks(out), expected, "mode B \(modeB)")
        }
    }

    func testReversedPaddle() {
        var keyer = keyer()
        keyer.paddleReversed = true
        var out = keyer.contact(.tip, pressed: true, at: 1)
        out += keyer.contact(.tip, pressed: false, at: 1.02)
        out += keyer.advance(to: 3)
        XCTAssertEqual(marks(out), [180])
    }

    func testStraightKeyKeepsTheHandsTimingAndIgnoresTheRing() {
        var keyer = keyer()
        XCTAssertEqual(keyer.setKeyType(.straight, at: 0), [])
        var out = keyer.contact(.ring, pressed: true, at: 0.5)
        XCTAssertEqual(out, [])
        out += keyer.contact(.tip, pressed: true, at: 1)
        out += keyer.contact(.tip, pressed: false, at: 1.137)
        XCTAssertEqual(marks(out), [137])
    }

    func testChatterIsFiltered() {
        var keyer = keyer()
        _ = keyer.setKeyType(.straight, at: 0)
        var out = keyer.contact(.tip, pressed: true, at: 1)
        for (index, time) in [1.003, 1.007, 1.010, 1.014].enumerated() {
            out += keyer.contact(.tip, pressed: index % 2 == 1, at: time)
        }
        out += keyer.advance(to: 1.2)
        XCTAssertEqual(out.map(\.down), [true])
        out += keyer.contact(.tip, pressed: false, at: 1.3)
        XCTAssertEqual(marks(out), [300])
    }

    func testResetReleases() {
        var keyer = keyer()
        _ = keyer.contact(.ring, pressed: true, at: 1)
        XCTAssertEqual(keyer.reset(at: 1.05).map(\.down), [false])
        XCTAssertNil(keyer.nextDeadline)
    }
}
