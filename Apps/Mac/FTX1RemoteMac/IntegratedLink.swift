import Foundation
import FTX1Core

/// How the Integrated View's receive (Kiwi) and transmit (rig) frequencies
/// move. Saved as `integrated.linkMode`.
enum IntegratedLinkMode: String, CaseIterable, Identifiable {
    /// TX = RX: tuning either moves both.
    case locked
    /// TX = RX + `integrated.offsetHz`: tuning either moves both, the
    /// offset kept — split on the waterfall. ⌥-click or dragging the TX
    /// marker changes the offset.
    case offset
    /// Each on its own: tuning moves RX only; ⌥-click or dragging the TX
    /// marker moves TX, as does the rig's own dial.
    case free

    var id: String { rawValue }

    static let storageKey = "integrated.linkMode"
    static let offsetKey = "integrated.offsetHz"
    /// "Up 1", the usual split.
    static let defaultOffsetHz = 1_000
    /// The offset field's limit either way.
    static let maxOffsetHz = 100_000
}

/// Which receiver's audio the Integrated View plays out loud.
/// Saved as `integrated.audioOutput`.
enum IntegratedAudioOutput: String, CaseIterable, Identifiable {
    case kiwiSDR
    case radio

    var id: String { rawValue }

    static let storageKey = "integrated.audioOutput"
}

/// What the Integrated View does to the rig itself (not through the Kiwi
/// model's link): moving TX in Free mode, and push-to-talk from the button
/// and the space bar. Throttles TX moves from a drag to one every 100 ms
/// (the last always goes out), like `LocalSDRModel`'s rig sends.
@MainActor
final class IntegratedRigControl {
    private let hub: HubService
    private var queuedTX: Int?
    private var lastTXSend = ContinuousClock.now - .seconds(1)
    private var trailingTX: Task<Void, Never>?
    private static let txInterval = Duration.milliseconds(100)

    /// Whether this window keyed the rig (button or space bar), so only its
    /// own key is released.
    private(set) var isKeying = false

    init(hub: HubService) {
        self.hub = hub
    }

    // MARK: TX frequency (Free mode)

    /// Why TX can't be moved now, nil if it can.
    func txRefusal() -> String? {
        let rig = hub.rigState
        if hub.connectionState != .connected { return String(localized: "integrated.txRefused.disconnected") }
        if rig.ptt { return String(localized: "integrated.txRefused.transmitting") }
        if rig.subTransmits {
            if rig.splitEnabled != true, rig.subVfoMemoryMode == .memory {
                return String(localized: "integrated.txRefused.memory")
            }
        } else if rig.vfoMemoryMode == .memory {
            return String(localized: "integrated.txRefused.memory")
        }
        return nil
    }

    /// The transmitting VFO to `hz`: MAIN, or with TX:SUB/split the SUB
    /// receiver/split TX VFO ("FB").
    func setTransmitFrequency(_ hz: Int) {
        guard hz > 0 else { return }
        queuedTX = hz
        let elapsed = ContinuousClock.now - lastTXSend
        if elapsed >= Self.txInterval {
            trailingTX?.cancel()
            trailingTX = nil
            sendQueuedTX()
        } else if trailingTX == nil {
            trailingTX = Task { [weak self] in
                try? await Task.sleep(for: Self.txInterval - elapsed)
                guard !Task.isCancelled, let self else { return }
                trailingTX = nil
                sendQueuedTX()
            }
        }
    }

    private func sendQueuedTX() {
        guard let hz = queuedTX else { return }
        queuedTX = nil
        guard txRefusal() == nil else { return }
        lastTXSend = .now
        if hub.rigState.subTransmits {
            hub.send(.setSecondaryFrequency(hz: hz))
        } else {
            hub.send(.setFrequency(hz: hz))
        }
    }

    // MARK: Push-to-talk

    var canTransmit: Bool { hub.transmitBlockReason == nil }

    func pressPTT() {
        guard !isKeying, canTransmit else { return }
        isKeying = true
        hub.send(.setPTT(true))
    }

    /// Unkeys only what this window keyed.
    func releasePTT() {
        guard isKeying else { return }
        isKeying = false
        hub.send(.setPTT(false))
    }
}
