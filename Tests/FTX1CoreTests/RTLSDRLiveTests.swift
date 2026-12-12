import XCTest
@testable import FTX1Core

/// Against a real rtl_tcp (skipped unless RTL_LIVE_HOST is set, e.g.
/// `RTL_LIVE_HOST=raspberrypi swift test --filter RTLSDRLiveTests`).
final class RTLSDRLiveTests: XCTestCase {
    func testAudioAndRowsArriveAtTheirRates() async throws {
        guard let host = ProcessInfo.processInfo.environment["RTL_LIVE_HOST"] else {
            throw XCTSkip("RTL_LIVE_HOST not set")
        }
        let counter = Counter()
        let session = RTLSDRSession(hostPort: host, tuning: KiwiTuning(dialHz: 162_550_000, mode: .fm),
                                    gainTenthsDB: nil, ppm: 0, logSubsystem: "com.ftx1remote.tests",
                                    onAudio: { counter.add($0.samples.count, dBm: $0.smeterDBm) })
        await session.sound.start()
        var ready = false
        for await event in session.sound.events {
            if case .ready(let rate) = event { XCTAssertEqual(rate, 16_000); ready = true; break }
            if case .closed(let error) = event { return XCTFail("closed: \(String(describing: error))") }
        }
        XCTAssertTrue(ready)
        let waterfall = session.makeWaterfall()
        await waterfall.start()
        let geometry = RTLSDRSession.geometry
        let zoom = 13
        await waterfall.setView(zoom: zoom, start: geometry.start(centredOn: 162_550_000, zoom: zoom))
        var rows = 0
        let started = Date()
        for await event in waterfall.events {
            if case .row(let row) = event {
                XCTAssertEqual(row.bins.count, 1_024)
                XCTAssertEqual(row.zoom, zoom)
                rows += 1
            }
            if Date().timeIntervalSince(started) > 3 { break }
        }
        let elapsed = Date().timeIntervalSince(started)
        let samples = counter.samples
        print("live: \(rows) rows, \(samples) audio samples in \(elapsed) s, last dBm \(counter.lastDBm)")
        session.stop()
        XCTAssertGreaterThan(Double(rows) / elapsed, 8)
        XCTAssertEqual(Double(samples) / elapsed, 16_000, accuracy: 4_000)
    }
}

private final class Counter: @unchecked Sendable {
    private let lock = NSLock()
    private var total = 0
    private var dBm = 0.0
    func add(_ n: Int, dBm: Double) { lock.lock(); total += n; self.dBm = dBm; lock.unlock() }
    var samples: Int { lock.lock(); defer { lock.unlock() }; return total }
    var lastDBm: Double { lock.lock(); defer { lock.unlock() }; return dBm }
}
