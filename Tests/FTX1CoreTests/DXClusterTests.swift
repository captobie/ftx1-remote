import Foundation
import Network
import XCTest
@testable import FTX1Core

final class DXClusterTests: XCTestCase {
    private let now = ISO8601DateFormatter().date(from: "2026-11-29T12:40:00Z")!

    // MARK: - Parsing

    func testParsesDXSpiderLine() throws {
        let spot = try XCTUnwrap(DXSpot.parse(
            line: "DX de W3LPL:     14025.0  JA1XYZ       CW 599 TNX                     1234Z", now: now))
        XCTAssertEqual(spot.spotter, "W3LPL")
        XCTAssertEqual(spot.dxCall, "JA1XYZ")
        XCTAssertEqual(spot.frequencyHz, 14_025_000)
        XCTAssertEqual(spot.comment, "CW 599 TNX")
        XCTAssertEqual(spot.time, ISO8601DateFormatter().date(from: "2026-11-29T12:34:00Z"))
        XCTAssertNil(spot.spotterLocator)
    }

    func testParsesRBNLineWithLocatorAndNoSpace() throws {
        let spot = try XCTUnwrap(DXSpot.parse(
            line: "DX de K1TTT-#:7025.1  VK2ABC  CW    23 dB  25 WPM  CQ      1201Z FN32", now: now))
        XCTAssertEqual(spot.spotter, "K1TTT-#")
        XCTAssertEqual(spot.frequencyHz, 7_025_100)
        XCTAssertEqual(spot.spotterLocator, "FN32")
        XCTAssertEqual(spot.kiwiMode, .cw)
    }

    func testParsesLowercaseAndEmptyComment() throws {
        let spot = try XCTUnwrap(DXSpot.parse(line: "dx de ea4xx:  3790.0  ok1abc   0002Z", now: now))
        XCTAssertEqual(spot.dxCall, "OK1ABC")
        XCTAssertEqual(spot.comment, "")
    }

    func testTimeAheadBecomesYesterday() throws {
        let spot = try XCTUnwrap(DXSpot.parse(line: "DX de N0XX: 14200.0 W1AW SSB 2350Z", now: now))
        XCTAssertEqual(spot.time, ISO8601DateFormatter().date(from: "2026-11-28T23:50:00Z"))
    }

    func testRejectsNonSpots() {
        XCTAssertNil(DXSpot.parse(line: "Hello W1AW, this is VE7CC-1", now: now))
        XCTAssertNil(DXSpot.parse(line: "WWV de W0MU <18>:   SFI=140, A=5, K=1", now: now))
        XCTAssertNil(DXSpot.parse(line: "DX de W3LPL: 14025.0 14026 CW 1234Z", now: now))
        XCTAssertNil(DXSpot.parse(line: "DX de W3LPL: 14025.0 JA1XYZ CW 2534Z", now: now))
    }

    // MARK: - Mode

    private func mode(_ kHz: Double, _ comment: String) -> KiwiSDRMode? {
        DXSpot(dxCall: "X1X", spotter: "Y1Y", frequencyHz: Int(kHz * 1000), comment: comment, time: now,
               receivedAt: now).kiwiMode
    }

    func testModeFromComment() {
        XCTAssertEqual(mode(14_200, "CW"), .cw)
        XCTAssertEqual(mode(14_075, "FT8 -12 dB"), .usb)
        XCTAssertEqual(mode(7_190, "SSB 59"), .lsb)
        XCTAssertEqual(mode(21_300, "ssb"), .usb)
        XCTAssertEqual(mode(5_357, "SSB"), .usb)
        XCTAssertEqual(mode(14_080, "RTTY"), .usb)
    }

    func testModeFromBandPlan() {
        XCTAssertEqual(mode(14_074.5, ""), .usb)  // FT8 dial
        XCTAssertEqual(mode(14_025, "UP 1"), .cw)
        XCTAssertEqual(mode(3_790, "tnx"), .lsb)
        XCTAssertEqual(mode(18_130, ""), .usb)
        XCTAssertEqual(mode(9_580, "Radio Australia"), .am)
        XCTAssertNil(mode(144_300, ""))
    }

    func testTuneFrequencySnapsToTheNamedDigitalDial() {
        func tune(_ kHz: Double, _ comment: String) -> Int {
            DXSpot(dxCall: "X1X", spotter: "Y1Y", frequencyHz: Int(kHz * 1000), comment: comment, time: now,
                   receivedAt: now).tuneFrequencyHz
        }
        XCTAssertEqual(tune(14_074.9, "FT8 -12"), 14_074_000)
        XCTAssertEqual(tune(14_074.9, ""), 14_074_000)
        XCTAssertEqual(tune(14_080.0, "RTTY"), 14_080_000)  // not the JS8 dial
        XCTAssertEqual(tune(14_079.0, "JS8"), 14_078_000)
        XCTAssertEqual(tune(14_025.0, "CW"), 14_025_000)
    }

    // MARK: - Telnet

    func testStripTelnetRefusesOptions() {
        var reply = Data()
        let input = Data([255, 253, 24, 72, 105, 255, 251, 1, 255, 255, 255, 250, 24, 1, 255, 240, 33])
        let text = DXClusterClient.stripTelnet(input, reply: &reply)
        XCTAssertEqual([UInt8](text), [72, 105, 255, 33])
        XCTAssertEqual([UInt8](reply), [255, 252, 24, 255, 254, 1])
    }

    func testLoginPrompts() {
        XCTAssertTrue(DXClusterClient.isLoginPrompt("login: "))
        XCTAssertTrue(DXClusterClient.isLoginPrompt("please enter your call: "))
        XCTAssertFalse(DXClusterClient.isLoginPrompt("welcome to the cluster"))
    }

    // MARK: - Host

    func testParseHost() {
        XCTAssertEqual(DXSpotStore.parseHost("dxc.ve7cc.net")?.port, 23)
        XCTAssertEqual(DXSpotStore.parseHost(" telnet.reversebeacon.net:7000 ")?.host, "telnet.reversebeacon.net")
        XCTAssertEqual(DXSpotStore.parseHost("telnet://dx.example.org:8000")?.port, 8000)
        XCTAssertEqual(DXSpotStore.parseHost("[::1]:7300")?.host, "::1")
        XCTAssertNil(DXSpotStore.parseHost("host:0"))
        XCTAssertNil(DXSpotStore.parseHost("a b"))
        XCTAssertNil(DXSpotStore.parseHost("::1"))
    }

    // MARK: - Store

    @MainActor
    func testStoreMergesRespotsAndExpires() {
        final class Clock: @unchecked Sendable { var date: Date; init(_ d: Date) { date = d } }
        let clock = Clock(now)
        let store = DXSpotStore(now: { clock.date })
        func spot(_ call: String, _ hz: Int, by spotter: String) -> DXSpot {
            DXSpot(dxCall: call, spotter: spotter, frequencyHz: hz, comment: "", time: clock.date,
                   receivedAt: clock.date)
        }
        store.add(spot("JA1XYZ", 14_025_000, by: "A1A"))
        store.add(spot("W1AW", 7_030_000, by: "B1B"))
        clock.date += 600
        store.add(spot("JA1XYZ", 14_025_500, by: "C1C"))
        store.add(spot("JA1XYZ", 21_025_000, by: "D1D"))
        store.tick()
        XCTAssertEqual(store.spots.map(\.frequencyHz), [7_030_000, 14_025_500, 21_025_000])
        XCTAssertEqual(store.spots[1].count, 2)
        XCTAssertEqual(store.spots[1].spotter, "C1C")
        XCTAssertEqual(store.spots(lowHz: 14_000_000, highHz: 14_350_000).map(\.dxCall), ["JA1XYZ"])
        clock.date += DXSpotStore.maxAge - 300
        store.tick()
        XCTAssertEqual(store.spots.map(\.dxCall), ["JA1XYZ", "JA1XYZ"])
    }

    // MARK: - Tag layout

    func testLayoutUsesTwoRowsAndKeepsTicks() {
        func spot(_ call: String, _ hz: Int, _ seconds: TimeInterval) -> DXSpot {
            DXSpot(dxCall: call, spotter: "X", frequencyHz: hz, comment: "", time: now,
                   receivedAt: now + seconds)
        }
        let spots = [spot("AAAAAA", 1_000, 0), spot("BBBBBB", 1_010, 1), spot("CCCCCC", 1_020, 2),
                     spot("OUT", 9_000, 0)]
        let tags = DXSpotLayout.place(spots, x: { CGFloat($0 - 1_000) / 2 + 50 }, width: 400)
        XCTAssertEqual(tags.count, 3)  // OUT is outside the view
        // The newest two get the rows; the oldest only its tick.
        XCTAssertNil(tags.first { $0.spot.dxCall == "AAAAAA" }?.rect)
        XCTAssertEqual(tags.first { $0.spot.dxCall == "CCCCCC" }?.rect?.minY, 0)
        XCTAssertEqual(tags.first { $0.spot.dxCall == "BBBBBB" }?.rect?.minY, DXSpotLayout.rowHeight + 1)
    }

    // MARK: - Client against a fake node

    func testClientLogsInAndReadsSpots() async throws {
        final class Box: @unchecked Sendable {
            let lock = NSLock()
            var received = Data()
            var events: [String] = []
            var spots: [DXSpot] = []
        }
        let box = Box()
        let listener = try LoopbackListener(label: "dxcluster-test") { connection in
            connection.start(queue: .global())
            // Telnet option, then a login prompt without a line end.
            connection.send(content: Data([255, 253, 24]) + Data("Welcome\r\nlogin: ".utf8),
                            completion: .contentProcessed { _ in })
            @Sendable func read() {
                connection.receive(minimumIncompleteLength: 1, maximumLength: 1024) { data, _, _, _ in
                    let loggedIn = box.lock.withLock {
                        box.received += data ?? Data()
                        return box.received.suffix(6) == Data("TE5T\r\n".utf8)
                    }
                    guard loggedIn else { return read() }
                    let lines = "Hello TE5T\r\nDX de W3LPL:     14025.0  JA1XYZ       CW 599   1234Z\r\n"
                        + "WWV de W0MU <18>: SFI=140\r\nDX de K1TTT-#: 7025.1 VK2ABC CW 23 dB 1201Z FN32\r\n"
                    connection.send(content: Data(lines.utf8), completion: .contentProcessed { _ in })
                }
            }
            read()
        }
        let port = try await listener.start()
        defer { listener.stop() }
        let done = expectation(description: "two spots")
        let client = DXClusterClient(host: "127.0.0.1", port: port, callsign: "TE5T") { event in
            box.lock.withLock {
                switch event {
                case .connecting: box.events.append("connecting")
                case .loggingIn: box.events.append("loggingIn")
                case .connected: box.events.append("connected")
                case .disconnected: box.events.append("disconnected")
                case .spot(let spot):
                    box.spots.append(spot)
                    if box.spots.count == 2 { done.fulfill() }
                }
            }
        }
        client.start()
        await fulfillment(of: [done], timeout: 5)
        client.stop()
        box.lock.withLock {
            XCTAssertEqual(box.events.prefix(3), ["connecting", "loggingIn", "connected"])
            XCTAssertEqual(box.spots.map(\.dxCall), ["JA1XYZ", "VK2ABC"])
            // The refusal of option 24, then the callsign.
            XCTAssertEqual([UInt8](box.received), [255, 252, 24] + Array("TE5T\r\n".utf8))
        }
    }

    func testClientReportsRefusedAndRetries() async throws {
        // A listener started and stopped: its port refuses.
        let listener = try LoopbackListener(label: "dxcluster-refused") { $0.cancel() }
        let port = try await listener.start()
        listener.stop()
        try await Task.sleep(nanoseconds: 200_000_000)
        let failed = expectation(description: "refused")
        let client = DXClusterClient(host: "127.0.0.1", port: port, callsign: "TE5T") { event in
            if case .disconnected(let problem, let retry) = event, problem == .refused, retry == 5 {
                failed.fulfill()
            }
        }
        client.start()
        await fulfillment(of: [failed], timeout: 5)
        client.stop()
    }
}
