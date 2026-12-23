#if os(macOS)
import CoreMIDI
import XCTest
@testable import FTX1Core

/// The MIDI key source against a real (virtual) CoreMIDI source that sends
/// what a HaliKey MIDI is documented to send.
final class CWMIDIKeySourceTests: XCTestCase {
    private final class Recorder: @unchecked Sendable {
        private let lock = NSLock()
        private var stored: [CWKeySourceEvent] = []
        var events: [CWKeySourceEvent] { lock.withLock { stored } }
        func add(_ event: CWKeySourceEvent) { lock.withLock { stored.append(event) } }
    }

    private var client = MIDIClientRef()
    private var device = MIDIEndpointRef()
    private let deviceName = "FTX1 test key \(UUID().uuidString.prefix(8))"

    override func setUpWithError() throws {
        XCTAssertEqual(MIDIClientCreateWithBlock("test" as CFString, &client, nil), noErr)
        try XCTSkipUnless(MIDISourceCreateWithProtocol(client, deviceName as CFString, ._1_0, &device) == noErr,
                          "no virtual MIDI sources here")
    }

    override func tearDown() {
        if device != 0 { MIDIEndpointDispose(device) }
        MIDIClientDispose(client)
    }

    /// Channel 1: status 0x9 = on, 0x8 = off.
    private func send(note: UInt8, on: Bool, velocity: UInt8? = nil) {
        var list = MIDIEventList()
        let packet = MIDIEventListInit(&list, ._1_0)
        let status: UInt32 = on ? 0x90 : 0x80
        let word = 0x2000_0000 | status << 16 | UInt32(note) << 8 | UInt32(velocity ?? (on ? 127 : 0))
        _ = MIDIEventListAdd(&list, MemoryLayout<MIDIEventList>.size, packet, 0, 1, [word])
        MIDIReceivedEventList(device, &list)
    }

    private func wait(_ seconds: Double = 3, until condition: () -> Bool) async throws {
        let end = Date().addingTimeInterval(seconds)
        while !condition() {
            guard Date() < end else { return XCTFail("timed out") }
            try await Task.sleep(for: .milliseconds(10))
        }
    }

    private func keyTimes(_ events: [CWKeySourceEvent]) -> [(down: Bool, ms: UInt32)] {
        events.compactMap {
            switch $0 {
            case .line(.keyDown(let ms), _): (true, ms)
            case .line(.keyUp(let ms), _): (false, ms)
            default: nil
            }
        }
    }

    func testNotesBecomeKeyerLines() async throws {
        let recorder = Recorder()
        let source = CWMIDIKeySource(deviceName: deviceName, logSubsystem: "tests")
        let events = source.events
        let consumer = Task { for await event in events { recorder.add(event) } }
        defer { consumer.cancel() }
        source.send(command: "W20")
        source.start()
        try await wait {
            recorder.events.contains { if case .link(.connected) = $0 { true } else { false } }
        }

        // A paddle tap: one 60 ms dit. Note On velocity 0 counts as down.
        send(note: 20, on: true, velocity: 0)
        try await Task.sleep(for: .milliseconds(20))
        send(note: 20, on: false)
        try await wait { self.keyTimes(recorder.events).count == 2 }
        let dit = keyTimes(recorder.events)
        XCTAssertEqual(dit.map(\.down), [true, false])
        XCTAssertEqual(Int(dit[1].ms) - Int(dit[0].ms), 60, accuracy: 1)

        // PTT is ignored.
        send(note: 31, on: true)
        send(note: 31, on: false)
        try await Task.sleep(for: .milliseconds(100))
        XCTAssertEqual(keyTimes(recorder.events).count, 2)

        try await wait {
            recorder.events.contains { if case .line(.heartbeat, _) = $0 { true } else { false } }
        }

        // Unplugged mid-press: released, and the link says so.
        send(note: 30, on: true)
        try await wait { self.keyTimes(recorder.events).count == 3 }
        MIDIEndpointDispose(device)
        device = 0
        try await wait {
            recorder.events.contains { if case .link(.failed) = $0 { true } else { false } }
        }
        source.stop()
    }
}
#endif
