import Combine
import XCTest
@testable import FTX1Core

final class TransmitHoldTests: XCTestCase {
    /// Key, a CW word gap, key again, then stop: held right through the gap.
    func testHoldsThroughAGapAndReleasesAfter() {
        let rig = CurrentValueSubject<RigState, Never>(state(ptt: false))
        var seen: [Bool] = []
        let released = expectation(description: "released")
        var keyed = false
        let cancellable = rig.transmitHeld(cwHang: 0.3, hang: 0.3).sink { held in
            seen.append(held)
            if held { keyed = true } else if keyed { released.fulfill() }
        }
        rig.send(state(ptt: true))
        rig.send(state(ptt: false))
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.1) {
            rig.send(self.state(ptt: true))
            rig.send(self.state(ptt: false))
        }
        wait(for: [released], timeout: 3)
        XCTAssertEqual(seen, [true, false])
        cancellable.cancel()
    }

    private func state(ptt: Bool) -> RigState {
        var state = RigState()
        state.ptt = ptt
        state.mode = .cw
        return state
    }
}
