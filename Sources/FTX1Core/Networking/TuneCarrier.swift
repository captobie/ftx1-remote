import Combine
import Foundation

/// What a TUNE run needs from a route (the iPad's hub and Pi-direct models).
@MainActor
public protocol TuneLink: AnyObject {
    var rigState: RigState { get }
    var isTuneLinkUp: Bool { get }
    /// Voice PTT in progress on this device.
    var isTransmitting: Bool { get }
    /// Already keyed for a generated transmission (TUNE, RTTY/PSK).
    var isCarrierKeyed: Bool { get }
    /// This route's transmit gate, judged on `state`.
    func tuneGateReason(for state: RigState) -> String?
    /// A mode or power change, in order with the keying.
    func tuneSend(_ command: RigCommand)
    /// Key, and open the silent audio stream (see `TuneCarrier`).
    func tuneKey()
    /// One tick's worth of silence.
    func tuneFeed(_ silence: Data)
    func tuneUnkey()
}

/// The Mac's TUNE button (`TuneTone`) for the iPad: CW, a plain carrier for
/// an external auto-tuner, at 15 W; the next press or `timeout` unkeys and
/// puts the mode and power back.
///
/// Silence is streamed for as long as it's keyed (CW ignores it): a hub
/// unkeys a transmission that sends no audio, and it is what makes a hub or
/// the Pi's TX audio service unkey if this device vanishes mid-carrier.
@MainActor
public final class TuneCarrier: ObservableObject {
    public struct Timing: Sendable {
        var timeout: TimeInterval = 20
        var tick: TimeInterval = 0.1
        var keyLossGrace: TimeInterval = 2.0
        var keyLossLimit: TimeInterval = 1.0

        public init() {}
    }

    /// RF POWER while tuning: 15 W (the setting is 0–1 of 100 W).
    public static let tunePowerLevel = 0.15

    @Published public private(set) var isTuning = false
    /// Whole seconds left while tuning.
    @Published public private(set) var secondsLeft = 0
    /// Why the last run ended early or couldn't start; cleared on the next.
    @Published public private(set) var message: String?

    private let timing: Timing
    private weak var link: (any TuneLink)?
    private var loop: Task<Void, Never>?
    private var previousMode: RigMode?
    private var previousPower: Double?
    /// The rig has reported the tuning mode / power since this run began.
    /// Until then a different reading is just old news (the hub route
    /// doesn't apply changes optimistically), not the operator's own change.
    private var sawCW = false
    private var sawTunePower = false

    public init(timing: Timing = Timing()) {
        self.timing = timing
    }

    /// Why TUNE would be refused right now, nil when it would start.
    public func blockReason(for link: any TuneLink) -> String? {
        if isTuning { return nil }
        let state = link.rigState
        guard link.isTuneLinkUp else { return String(localized: "digiLink.notConnected", bundle: .module) }
        if state.ptt || state.moxEnabled == true || link.isTransmitting || link.isCarrierKeyed {
            return String(localized: "digiLink.alreadyTransmitting", bundle: .module)
        }
        if state.splitEnabled != true, state.txSide == .sub {
            return String(localized: "tune.txOnSub", bundle: .module)
        }
        if state.memoryScan == .scanning || state.memoryScan == .paused {
            return String(localized: "tune.scanning", bundle: .module)
        }
        // The gate judges the transmission as it will be: in CW.
        var cwState = state
        cwState.mode = .cw
        return link.tuneGateReason(for: cwState)
    }

    public func toggle(_ link: any TuneLink) {
        if isTuning { stop() } else { start(link) }
    }

    public func start(_ link: any TuneLink) {
        guard !isTuning else { return }
        if let reason = blockReason(for: link) {
            message = reason
            return
        }
        message = nil
        self.link = link
        secondsLeft = Int(timing.timeout)
        let state = link.rigState
        previousMode = state.mode
        previousPower = state.powerLevel.flatMap { abs($0 - Self.tunePowerLevel) > 0.005 ? $0 : nil }
        sawCW = false
        sawTunePower = false
        isTuning = true
        // In order: mode, power, then key.
        if state.mode != .cw { link.tuneSend(.setMode(.cw)) }
        if previousPower != nil { link.tuneSend(.setPowerLevel(Self.tunePowerLevel)) }
        link.tuneKey()
        loop = Task { [weak self] in await self?.run() }
    }

    /// Unkeys and restores the mode and power. Safe to call when idle.
    public func stop(reason: String? = nil) {
        guard isTuning else { return }
        loop?.cancel()
        loop = nil
        isTuning = false
        message = reason
        guard let link else { return }
        link.tuneUnkey()
        // Only what the operator hasn't changed meanwhile.
        let state = link.rigState
        if let previous = previousMode, previous != .cw, state.mode == .cw || !sawCW {
            link.tuneSend(.setMode(previous))
        }
        if let previous = previousPower,
           state.powerLevel.map({ abs($0 - Self.tunePowerLevel) < 0.005 }) == true || !sawTunePower {
            link.tuneSend(.setPowerLevel(previous))
        }
    }

    private func run() async {
        let start = ProcessInfo.processInfo.systemUptime
        var keyLostAt: TimeInterval?
        // 8 kHz Int16 mono, the relay's transmit format.
        let silence = Data(count: Int(AudioStreamFormat.sampleRate * timing.tick) * 2)
        while !Task.isCancelled, let link {
            let now = ProcessInfo.processInfo.systemUptime
            let elapsed = now - start
            if elapsed >= timing.timeout {
                stop(reason: String(localized: "tune.timeout \(Int(timing.timeout))", bundle: .module))
                return
            }
            link.tuneFeed(silence)
            let left = Int((timing.timeout - elapsed).rounded(.up))
            if left != secondsLeft { secondsLeft = left }
            let state = link.rigState
            if state.mode == .cw { sawCW = true }
            if state.powerLevel.map({ abs($0 - Self.tunePowerLevel) < 0.005 }) == true { sawTunePower = true }
            if !link.isTuneLinkUp {
                stop(reason: String(localized: "digiLink.notConnected", bundle: .module))
                return
            }
            if !state.transmitEnabled {
                stop(reason: String(localized: "tune.transmitOff", bundle: .module))
                return
            }
            if elapsed > timing.keyLossGrace, !state.ptt {
                if let lostAt = keyLostAt {
                    if now - lostAt > timing.keyLossLimit {
                        stop(reason: String(localized: "tune.keyingEnded", bundle: .module))
                        return
                    }
                } else {
                    keyLostAt = now
                }
            } else {
                keyLostAt = nil
            }
            try? await Task.sleep(for: .seconds(timing.tick))
        }
    }
}
