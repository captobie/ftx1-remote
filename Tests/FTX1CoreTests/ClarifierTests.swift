import Foundation
import XCTest
@testable import FTX1Core

/// The clarifier's CAT strings, parsing, limits and the transmit gate's
/// clarifier check. Answer shapes are the rig's own (read-only probes over
/// the Pi, 2026-11-28).
final class ClarifierTests: XCTestCase {
    // MARK: Commands

    func testEnablesCommand() {
        XCTAssertEqual(Clarifier.enablesCommand(side: .main, rx: false, tx: false), "CF00000000")
        XCTAssertEqual(Clarifier.enablesCommand(side: .main, rx: true, tx: false), "CF00010000")
        XCTAssertEqual(Clarifier.enablesCommand(side: .main, rx: false, tx: true), "CF00001000")
        XCTAssertEqual(Clarifier.enablesCommand(side: .sub, rx: true, tx: true), "CF10011000")
    }

    func testOffsetCommandSignsAndPads() {
        XCTAssertEqual(Clarifier.offsetCommand(side: .main, hz: 150), "CF001+0150")
        XCTAssertEqual(Clarifier.offsetCommand(side: .sub, hz: -20), "CF101-0020")
        XCTAssertEqual(Clarifier.offsetCommand(side: .main, hz: 0), "CF001+0000")
    }

    func testOffsetCommandClampsAtTheLimits() {
        XCTAssertEqual(Clarifier.offsetCommand(side: .main, hz: 9995), "CF001+9995")
        XCTAssertEqual(Clarifier.offsetCommand(side: .main, hz: 9999), "CF001+9999")
        XCTAssertEqual(Clarifier.offsetCommand(side: .main, hz: -9999), "CF001-9999")
        XCTAssertEqual(Clarifier.offsetCommand(side: .main, hz: 10_000), "CF001+9999")
        XCTAssertEqual(Clarifier.offsetCommand(side: .main, hz: -12_000), "CF001-9999")
        XCTAssertEqual(Clarifier.clamped(10_000), 9999)
        XCTAssertEqual(Clarifier.clamped(-10_000), -9999)
        XCTAssertEqual(Clarifier.clamped(1234), 1234)
    }

    func testReads() {
        XCTAssertEqual(Clarifier.enablesRead(side: .main), "CF000")
        XCTAssertEqual(Clarifier.offsetRead(side: .sub), "CF101")
        XCTAssertEqual(Clarifier.informationRead(side: .main), "IF")
        XCTAssertEqual(Clarifier.informationRead(side: .sub), "OI")
    }

    // MARK: Parsing

    func testParseEnablesFromTheRigsAnswers() {
        XCTAssertEqual(Clarifier.parseEnables("CF00000000;", side: .main).map { [$0.rx, $0.tx] }, [false, false])
        XCTAssertEqual(Clarifier.parseEnables("CF00010000;", side: .main).map { [$0.rx, $0.tx] }, [true, false])
        XCTAssertEqual(Clarifier.parseEnables("CF10001000;\0", side: .sub).map { [$0.rx, $0.tx] }, [false, true])
    }

    func testParseEnablesRejectsMalformed() {
        XCTAssertNil(Clarifier.parseEnables("CF00000000;", side: .sub))   // other side
        XCTAssertNil(Clarifier.parseEnables("CF001+0150;", side: .main))  // the offset answer
        XCTAssertNil(Clarifier.parseEnables("CF0002000;", side: .main))   // short
        XCTAssertNil(Clarifier.parseEnables("CF00020000;", side: .main))  // not 0/1
        XCTAssertNil(Clarifier.parseEnables("?;", side: .main))
        XCTAssertNil(Clarifier.parseEnables("", side: .main))
    }

    func testParseOffset() {
        XCTAssertEqual(Clarifier.parseOffset("CF001+0000;", side: .main), 0)
        XCTAssertEqual(Clarifier.parseOffset("CF001+0150;", side: .main), 150)
        XCTAssertEqual(Clarifier.parseOffset("CF101-0020;", side: .sub), -20)
        XCTAssertEqual(Clarifier.parseOffset("CF001+9990;", side: .main), 9990)
        XCTAssertEqual(Clarifier.parseOffset("CF001-9990;", side: .main), -9990)
        XCTAssertEqual(Clarifier.parseOffset("CF001+9999;", side: .main), 9999)
    }

    func testParseOffsetRejectsMalformed() {
        XCTAssertNil(Clarifier.parseOffset("CF001 0150;", side: .main))   // no sign
        XCTAssertNil(Clarifier.parseOffset("CF0010150;", side: .main))
        XCTAssertNil(Clarifier.parseOffset("CF001+015;", side: .main))    // 3 digits
        XCTAssertNil(Clarifier.parseOffset("CF001+01500;", side: .main))  // 5 digits
        XCTAssertNil(Clarifier.parseOffset("CF001+01a0;", side: .main))
        XCTAssertNil(Clarifier.parseOffset("CF101+0150;", side: .main))   // other side
        XCTAssertNil(Clarifier.parseOffset("?;", side: .main))
    }

    func testParseInformationFromTheRigsAnswers() {
        XCTAssertEqual(Clarifier.parseInformation("IF00000007050690+000000300000;", prefix: "IF"),
                       ClarifierState(offsetHz: 0, rxOn: false, txOn: false))
        XCTAssertEqual(Clarifier.parseInformation("OI00001431075000+000000H10000;\0", prefix: "OI"),
                       ClarifierState(offsetHz: 0, rxOn: false, txOn: false))
    }

    func testParseInformationFields() {
        XCTAssertEqual(Clarifier.parseInformation("IF00000014074000+015010200000;", prefix: "IF"),
                       ClarifierState(offsetHz: 150, rxOn: true, txOn: false))
        XCTAssertEqual(Clarifier.parseInformation("IF00000014074000-999011200000;", prefix: "IF"),
                       ClarifierState(offsetHz: -9990, rxOn: true, txOn: true))
        // A PMS channel field, not digits, doesn't matter.
        XCTAssertEqual(Clarifier.parseInformation("IFP-01L014074000-002001200000;", prefix: "IF"),
                       ClarifierState(offsetHz: -20, rxOn: false, txOn: true))
    }

    func testParseInformationRejectsMalformed() {
        XCTAssertNil(Clarifier.parseInformation("OI00000007050690+000000300000;", prefix: "IF"))
        XCTAssertNil(Clarifier.parseInformation("IF00000007050690+0000;", prefix: "IF"))      // short
        XCTAssertNil(Clarifier.parseInformation("IF00000007050690*000000300000;", prefix: "IF"))
        XCTAssertNil(Clarifier.parseInformation("IF00000007050690+000020300000;", prefix: "IF"))  // RX "2"
        XCTAssertNil(Clarifier.parseInformation("?;", prefix: "IF"))
    }

    func testLabelIsAlwaysSigned() {
        XCTAssertEqual(Clarifier.label(150), "+150 Hz")
        XCTAssertEqual(Clarifier.label(-20), "−20 Hz")
        XCTAssertEqual(Clarifier.label(0), "±0 Hz")
        XCTAssertEqual(Clarifier.label(nil), "— Hz")
    }

    // MARK: State

    func testTransmitOffsetNeedsTXCLAR() {
        XCTAssertEqual(ClarifierState(offsetHz: 150, rxOn: true, txOn: false).transmitOffsetHz, 0)
        XCTAssertEqual(ClarifierState(offsetHz: 150, rxOn: false, txOn: true).transmitOffsetHz, 150)
        XCTAssertFalse(ClarifierState(offsetHz: 0, rxOn: false, txOn: true).shiftsTransmit)
    }

    func testApplyClarifierCommand() {
        var state = RigState(frequencyHz: 14_074_000, mode: .usb, ptt: false, lastUpdated: Date())
        // An enable before the side was read: left for the read.
        XCTAssertTrue(state.applyClarifierCommand(.setClarifierRX(side: .main, on: true)))
        XCTAssertNil(state.mainClarifier)
        state.applyClarifierCommand(.setClarifierOffset(side: .main, hz: 12_000))
        XCTAssertEqual(state.mainClarifier, ClarifierState(offsetHz: 9999))
        state.applyClarifierCommand(.setClarifierTX(side: .main, on: true))
        XCTAssertEqual(state.mainClarifier, ClarifierState(offsetHz: 9999, rxOn: false, txOn: true))
        XCTAssertNil(state.subClarifier)
        XCTAssertFalse(state.applyClarifierCommand(.setSplit(true)))
    }

    func testCandidatesFollowTheTransmittingSide() {
        var state = RigState(frequencyHz: 14_074_000, mode: .usb, ptt: false, lastUpdated: Date())
        state.secondaryFrequencyHz = 7_074_000
        XCTAssertEqual(state.transmitFrequencyCandidatesHz, [14_074_000])
        // RX CLAR on: "FA" reads the clarified RX frequency, so the VFO
        // (where the rig transmits) is 500 Hz below it.
        state.mainClarifier = ClarifierState(offsetHz: 500, rxOn: true, txOn: false)
        XCTAssertEqual(state.transmitFrequencyCandidatesHz, [14_074_000, 14_073_500])
        // RX + TX: VFO + offset = the frequency read.
        state.mainClarifier?.txOn = true
        XCTAssertEqual(state.transmitFrequencyCandidatesHz, [14_074_000])
        // TX only: "FA" is the VFO; the rig transmits 500 Hz up.
        state.mainClarifier?.rxOn = false
        XCTAssertEqual(state.transmitFrequencyCandidatesHz, [14_074_000, 14_074_500])
        XCTAssertEqual(state.transmitClarifierWarningHz, 500)
        // TX:SUB: the rig's CLAR is MAIN's only. MAIN's TX offset is
        // still counted (strict side); its RX offset doesn't touch "f Sub".
        state.txSide = .sub
        XCTAssertEqual(state.transmitFrequencyCandidatesHz, [7_074_000, 7_074_500])
        XCTAssertEqual(state.transmitClarifierWarningHz, 0)
        XCTAssertNil(state.transmitClarifier)
        state.mainClarifier?.txOn = false
        state.mainClarifier?.rxOn = true
        XCTAssertEqual(state.transmitFrequencyCandidatesHz, [7_074_000])
        // A SUB clarifier is ignored (the rig has none in practice).
        state.subClarifier = ClarifierState(offsetHz: -300, rxOn: true, txOn: true)
        XCTAssertEqual(state.transmitFrequencyCandidatesHz, [7_074_000])
    }

    func testSplitUsesMainsClarifier() {
        var state = RigState(frequencyHz: 14_074_000, mode: .usb, ptt: false, lastUpdated: Date())
        state.splitEnabled = true
        state.secondaryFrequencyHz = 14_076_000  // the split TX VFO ("FB")
        state.mainClarifier = ClarifierState(offsetHz: 200, rxOn: true, txOn: true)
        state.subClarifier = ClarifierState(offsetHz: -100, rxOn: true, txOn: true)
        XCTAssertEqual(state.transmitClarifier, state.mainClarifier)
        XCTAssertEqual(state.transmitFrequencyCandidatesHz, [14_076_000, 14_076_200])
        XCTAssertEqual(state.transmitClarifierWarningHz, 200)
        XCTAssertEqual(state.splitTransmitClarifier, ClarifierState(offsetHz: 200, rxOn: false, txOn: true))
    }

    func testNotWhileKeyed() {
        var state = RigState(frequencyHz: 14_074_000, mode: .usb, ptt: false, lastUpdated: Date())
        XCTAssertTrue(state.canChangeClarifierTransmit)
        state.ptt = true
        XCTAssertFalse(state.canChangeClarifierTransmit)
        state.ptt = false
        state.moxEnabled = true
        XCTAssertFalse(state.canChangeClarifierTransmit)
        XCTAssertTrue(RigCommand.setClarifierRX(side: .main, on: true).isClarifierRXOnly)
        XCTAssertFalse(RigCommand.setClarifierTX(side: .main, on: true).isClarifierRXOnly)
    }

    // MARK: Transmit gate

    func testGateBlocksAClarifierOverTheBandEdge() {
        var state = RigState(frequencyHz: 14_345_000, mode: .usb, ptt: false, lastUpdated: Date())
        XCTAssertNil(TransmitGate.blockReason(transmitEnabled: true, state: state))
        state.mainClarifier = ClarifierState(offsetHz: 9990, rxOn: false, txOn: false)
        XCTAssertNil(TransmitGate.blockReason(transmitEnabled: true, state: state), "TX CLAR off")
        state.mainClarifier?.txOn = true
        XCTAssertNotNil(TransmitGate.blockReason(transmitEnabled: true, state: state), "14.354990 is outside 20 m")
        state.mainClarifier?.offsetHz = 5001
        XCTAssertNotNil(TransmitGate.blockReason(transmitEnabled: true, state: state), "14.350001 is just outside")
        state.mainClarifier?.offsetHz = 5000
        XCTAssertNil(TransmitGate.blockReason(transmitEnabled: true, state: state), "14.350000 is the edge")
        state.mainClarifier?.offsetHz = 4000
        XCTAssertNil(TransmitGate.blockReason(transmitEnabled: true, state: state), "14.349 is inside")
    }

    /// RX CLAR alone: "FA" reads inside the band, but the VFO — where the
    /// rig transmits — is outside it.
    func testGateUsesTheVFONotTheClarifiedReceiveFrequency() {
        var state = RigState(frequencyHz: 14_349_000, mode: .cw, ptt: false, lastUpdated: Date())
        XCTAssertNil(TransmitGate.blockReason(transmitEnabled: true, state: state))
        state.mainClarifier = ClarifierState(offsetHz: -2000, rxOn: true, txOn: false)  // VFO 14.351
        XCTAssertNotNil(TransmitGate.blockReason(transmitEnabled: true, state: state))
        state.mainClarifier?.txOn = true  // RX+TX: transmits on 14.349, as read
        XCTAssertNil(TransmitGate.blockReason(transmitEnabled: true, state: state))
    }

    func testGateBlocksAClarifierBelowTheLowerEdge() {
        var state = RigState(frequencyHz: 14_001_000, mode: .cw, ptt: false, lastUpdated: Date())
        state.mainClarifier = ClarifierState(offsetHz: -2000, rxOn: false, txOn: true)
        XCTAssertNotNil(TransmitGate.blockReason(transmitEnabled: true, state: state))
    }

    func testGateBlocksAClarifierOutsideThePrivileges() {
        var state = RigState(frequencyHz: 14_226_000, mode: .usb, ptt: false, lastUpdated: Date())
        let general = PrivilegePreset.usGeneral.profile
        XCTAssertNil(TransmitGate.blockReason(transmitEnabled: true, state: state, privileges: general))
        state.mainClarifier = ClarifierState(offsetHz: -2000, rxOn: false, txOn: true)
        XCTAssertNotNil(TransmitGate.blockReason(transmitEnabled: true, state: state, privileges: general),
                        "14.224 USB is below General's phone edge")
        state.mainClarifier?.offsetHz = 1000
        XCTAssertNil(TransmitGate.blockReason(transmitEnabled: true, state: state, privileges: general))
    }

    func testGateInSplitChecksMainsOffset() {
        var state = RigState(frequencyHz: 14_200_000, mode: .usb, ptt: false, lastUpdated: Date())
        state.splitEnabled = true
        state.secondaryFrequencyHz = 14_345_000
        state.mainClarifier = ClarifierState(offsetHz: 9000, rxOn: false, txOn: true)
        XCTAssertNotNil(TransmitGate.blockReason(transmitEnabled: true, state: state))
    }

    // MARK: Wire

    func testCommandsRoundTrip() throws {
        let commands: [RigCommand] = [
            .setClarifierOffset(side: .main, hz: -9990),
            .setClarifierOffset(side: .sub, hz: 150),
            .setClarifierRX(side: .sub, on: true),
            .setClarifierTX(side: .main, on: false),
        ]
        for command in commands {
            let data = try JSONEncoder().encode(command)
            XCTAssertEqual(try JSONDecoder().decode(RigCommand.self, from: data), command)
        }
        let json = String(decoding: try JSONEncoder().encode(RigCommand.setClarifierOffset(side: .sub, hz: -20)), as: UTF8.self)
        XCTAssertTrue(json.contains("\"set_clarifier_offset\""), json)
    }

    func testStateDecodesWithoutClarifiers() throws {
        // An older hub's push has no clarifier keys.
        let json = #"{"frequencyHz":14074000,"mode":"USB","ptt":false,"lastUpdated":0,"aprsActive":false,"aprsSubActive":false,"transmitEnabled":false}"#
        let state = try JSONDecoder().decode(RigState.self, from: Data(json.utf8))
        XCTAssertNil(state.mainClarifier)
        XCTAssertNil(state.subClarifier)
    }
}

/// The clarifier end to end against the Demo Mode rig: the real client and
/// command queue, the rig's answer shapes.
final class SimulatedClarifierTests: XCTestCase {
    private var rig: SimulatedRig!
    private var server: SimulatedRigctldServer!
    private var client: RigctldClient!
    private var queue: CommandQueue!

    override func setUp() async throws {
        rig = SimulatedRig()
        server = SimulatedRigctldServer(rig: rig)
        let port = try await server.start()
        client = RigctldClient(host: "127.0.0.1", port: port)
        try await client.connect()
        queue = CommandQueue(rigctld: client)
    }

    override func tearDown() async throws {
        await client.disconnect()
        server.stop()
    }

    private func apply(_ command: RigCommand) async {
        let done = expectation(description: "applied")
        await queue.setOnCommandApplied { _, _ in done.fulfill() }
        await queue.enqueue(command)
        await fulfillment(of: [done], timeout: 5)
        await queue.setOnCommandApplied { _, _ in }
    }

    func testMainWorksAndSubIsRefused() async throws {
        let initial = try await client.getClarifier(side: .main)
        XCTAssertEqual(initial, ClarifierState())
        await apply(.setClarifierOffset(side: .main, hz: 150))
        await apply(.setClarifierRX(side: .main, on: true))
        await apply(.setClarifierTX(side: .sub, on: true))
        await apply(.setClarifierOffset(side: .sub, hz: -12_000))
        let main = try await client.getClarifier(side: .main)
        let sub = try await client.getClarifier(side: .sub)
        XCTAssertEqual(main, ClarifierState(offsetHz: 150, rxOn: true, txOn: false))
        // SUB's sets are refused ("?;"), as on the rig.
        XCTAssertEqual(sub, ClarifierState())
        // As on the rig: "FA" includes MAIN's RX offset, "IF" doesn't.
        let fa = try await client.getFrequency()
        XCTAssertEqual(fa, 14_047_650)
        // Turning RX off keeps TX (the read-then-write).
        await apply(.setClarifierTX(side: .main, on: true))
        await apply(.setClarifierRX(side: .main, on: false))
        let enables = try await client.getClarifierEnables(side: .main)
        XCTAssertEqual(enables.map { [$0.rx, $0.tx] }, [false, true])
        let offset = try await client.getClarifierOffset(side: .main)
        XCTAssertEqual(offset, 150)
        // CLEAR.
        await apply(.setClarifierOffset(side: .main, hz: 0))
        let cleared = try await client.getClarifier(side: .main)
        XCTAssertEqual(cleared?.offsetHz, 0)
        XCTAssertEqual(cleared?.txOn, true)
    }
}
