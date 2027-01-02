import Combine
import FTX1Core
import SwiftUI

/// The iPad's CW key: a HaliKey MIDI (or other MoMIDI interface) on the
/// iPad, its keyer and sidetone here (the Mac's `CWMIDIKeySource` and
/// `CWSidetone`), keying the rig through `CWRemoteKeyingDriver`: to the
/// Pi's `ftx1-cwkey.py` on Pi direct, through a hub's `/cw-key` on the
/// Desktop hub route. No serial (Arduino) interface: iPadOS has no serial
/// ports.
///
/// Armed is switched on in the CW KEY window and stays on with the window
/// closed (`CWKeyArmedButton` shows it) until it's switched off or the app
/// quits; it's never remembered. While the app isn't in front, the rig is
/// disconnected or the route's transmit gate (`CWKeyContext.blockReason`)
/// is closed, the keying session ends, and it resumes afterwards. A change
/// of route, host, MIDI device, key type or keying line disarms.
final class CWKeyController: ObservableObject {
    @Published private(set) var snapshot = CWKeyingDriver.Snapshot() {
        didSet { if snapshot.link != oldValue.link || snapshot.armed != oldValue.armed { updateSidetone() } }
    }
    @Published private(set) var context = CWKeyContext()
    @Published private(set) var devices: [String] = []

    @Published var midiDevice = SettingsStore.defaults.string(forKey: Key.midiDevice) ?? "" {
        didSet {
            guard midiDevice != oldValue else { return }
            SettingsStore.defaults.set(midiDevice, forKey: Key.midiDevice)
            disarm()
            source.setDevice(midiDevice)
        }
    }
    @Published var keyType = SettingsStore.defaults.string(forKey: Key.keyType).flatMap(CWKeyType.init) ?? .paddle {
        didSet {
            guard keyType != oldValue else { return }
            SettingsStore.defaults.set(keyType.rawValue, forKey: Key.keyType)
            disarm()
            source.setKeyType(keyType)
        }
    }
    /// The rig's PC KEYING menu names the same line.
    @Published var keyingLine = SettingsStore.defaults.string(forKey: Key.line).flatMap(CWKeyingLine.init) ?? .rts {
        didSet {
            guard keyingLine != oldValue else { return }
            SettingsStore.defaults.set(keyingLine.rawValue, forKey: Key.line)
            disarm()
            driver.setSettings(settings)
        }
    }
    /// The Mac's Remote-mode default: room for network jitter.
    @Published var playoutDelayMs = SettingsStore.defaults.object(forKey: Key.delay) as? Int ?? 300 {
        didSet {
            SettingsStore.defaults.set(playoutDelayMs, forKey: Key.delay)
            driver.setPlayoutDelay(Double(playoutDelayMs) / 1000)
        }
    }
    @Published var keyerWPM = SettingsStore.defaults.object(forKey: Key.wpm) as? Int ?? 20 {
        didSet {
            SettingsStore.defaults.set(keyerWPM, forKey: Key.wpm)
            sendKeyerSettings()
        }
    }
    @Published var followsRig = SettingsStore.defaults.bool(forKey: Key.followRig) {
        didSet {
            SettingsStore.defaults.set(followsRig, forKey: Key.followRig)
            sendKeyerSettings()
        }
    }
    @Published var iambicModeB = SettingsStore.defaults.object(forKey: Key.modeB) as? Bool ?? true {
        didSet {
            SettingsStore.defaults.set(iambicModeB, forKey: Key.modeB)
            sendKeyerSettings()
        }
    }
    @Published var paddleReversed = SettingsStore.defaults.bool(forKey: Key.reversed) {
        didSet {
            SettingsStore.defaults.set(paddleReversed, forKey: Key.reversed)
            sendKeyerSettings()
        }
    }
    @Published var sidetoneOn = SettingsStore.defaults.object(forKey: Key.sidetoneOn) as? Bool ?? true {
        didSet {
            SettingsStore.defaults.set(sidetoneOn, forKey: Key.sidetoneOn)
            updateSidetone()
        }
    }
    @Published var sidetoneLevel = SettingsStore.defaults.object(forKey: Key.sidetoneLevel) as? Double ?? 0.25 {
        didSet {
            SettingsStore.defaults.set(sidetoneLevel, forKey: Key.sidetoneLevel)
            sidetone.setLevel(sidetoneLevel)
        }
    }

    static let delayRange = 20...1000
    /// The Arduino sketch's range, which `CWSoftKeyer` takes too.
    static let wpmRange = 5...50

    var effectiveWPM: Int {
        if followsRig, let rig = context.rigWPM {
            return min(max(rig, Self.wpmRange.lowerBound), Self.wpmRange.upperBound)
        }
        return keyerWPM
    }

    /// The Mac's `cw.straightKey.*` names.
    private enum Key {
        static let midiDevice = "cw.straightKey.midiDevice"
        static let keyType = "cw.straightKey.keyType"
        static let line = "cw.straightKey.keyingLine"
        static let delay = "cw.straightKey.remotePlayoutDelayMs"
        static let wpm = "cw.straightKey.keyerWPM"
        static let followRig = "cw.straightKey.keyerFollowsRig"
        static let modeB = "cw.straightKey.iambicModeB"
        static let reversed = "cw.straightKey.paddleReversed"
        static let sidetoneOn = "cw.straightKey.sidetoneOn"
        static let sidetoneLevel = "cw.straightKey.sidetoneLevel"
    }

    private let source: CWMIDIKeySource
    private let sidetone: CWSidetone
    private let driver: CWRemoteKeyingDriver
    private var isOpen = false
    private var started = false
    private var appIsActive = true

    init() {
        let sidetone = CWSidetone(logSubsystem: "com.ftx1remote.ipad")
        let source = CWMIDIKeySource(deviceName: SettingsStore.defaults.string(forKey: Key.midiDevice) ?? "",
                                     logSubsystem: "com.ftx1remote.ipad",
                                     onKey: { sidetone.setKey($0) })
        self.sidetone = sidetone
        self.source = source
        let relay = SnapshotRelay()
        driver = CWRemoteKeyingDriver(
            source: source, route: .pi(host: ""), clientID: "iPad",
            settings: CWRemoteKeyingDriver.Settings(line: .rts, invertedPolarity: false, playoutDelay: 0.3,
                                                    heartbeatTimeout: 1, maxKeyDown: CWKeyingSafety.defaultMaxKeyDown),
            logSubsystem: "com.ftx1remote.ipad",
            onSnapshot: { snapshot in
                // FIFO onto main, so snapshots can't land out of order.
                DispatchQueue.main.async {
                    MainActor.assumeIsolated { relay.target?.snapshot = snapshot }
                }
            })
        relay.target = self
        sidetone.setLevel(sidetoneLevel)
        source.setKeyType(keyType)
        driver.setSettings(settings)
        sendKeyerSettings()
        driver.setBlockReason(blockReason)
    }

    /// iPadOS suspends an app behind another, so it mustn't stay keyed there.
    private var blockReason: String? {
        appIsActive ? context.blockReason : String(localized: "cwKey.appNotInFront")
    }

    private var settings: CWRemoteKeyingDriver.Settings {
        CWRemoteKeyingDriver.Settings(line: keyingLine, invertedPolarity: false,
                                      playoutDelay: Double(playoutDelayMs) / 1000, heartbeatTimeout: 1,
                                      maxKeyDown: CWKeyingSafety.defaultMaxKeyDown)
    }

    /// The window opened or closed. The key interface is first looked for
    /// when it first opens.
    func setOpen(_ open: Bool) {
        guard open != isOpen else { return }
        isOpen = open
        if open {
            if !started {
                started = true
                driver.start()
            }
            refreshDevices()
        }
        updateSidetone()
    }

    /// The app came to the front or left it.
    func setAppActive(_ active: Bool) {
        guard active != appIsActive else { return }
        appIsActive = active
        if !active { sidetone.setKey(false) }
        driver.setBlockReason(blockReason)
        updateSidetone()
    }

    /// The route in use and what its rig says.
    func update(_ context: CWKeyContext) {
        let old = self.context
        guard context != old else { return }
        self.context = context
        if context.route != old.route { driver.setRoute(context.route) }
        if context.blockReason != old.blockReason { driver.setBlockReason(blockReason) }
        sidetone.setPitch(context.pitchHz)
        if context.rigWPM != old.rigWPM, followsRig { sendKeyerSettings() }
    }

    func setArmed(_ armed: Bool) {
        driver.setArmed(armed && isOpen)
    }

    func disarm() {
        sidetone.setKey(false)
        driver.setArmed(false)
    }

    func refreshDevices() {
        devices = CWMIDIKeySource.availableDevices()
    }

    /// The Arduino sketch's host commands, which the MIDI source takes.
    private func sendKeyerSettings() {
        source.send(command: "W\(effectiveWPM)")
        source.send(command: iambicModeB ? "MB" : "MA")
        source.send(command: paddleReversed ? "R1" : "R0")
    }

    /// Runs while the key is connected and either armed or the window is
    /// open (for practice).
    private func updateSidetone() {
        let wanted = (isOpen || snapshot.armed) && appIsActive && sidetoneOn && snapshot.link.isConnected
        if !wanted { sidetone.setKey(false) }
        sidetone.setRunning(wanted)
    }
}

/// What the CW key needs from the route in use.
struct CWKeyContext: Equatable {
    var route: CWRemoteKeyingDriver.Route = .pi(host: "")
    /// nil when keying may go ahead.
    var blockReason: String? = String(localized: "straightKeyController.rigNotConnected")
    var pitchHz = 700
    var rigWPM: Int?
    var warning: String?

    init() {}

    init(route: CWRemoteKeyingDriver.Route, state: RigState, connected: Bool, blockReason: String?) {
        self.route = route
        self.blockReason = connected ? blockReason : String(localized: "straightKeyController.rigNotConnected")
        pitchHz = state.cwPitchHz ?? 700
        rigWPM = state.cwSpeedWpm
        // Whose mode the rig transmits in: SUB's only with TX:SUB (split
        // follows MAIN's).
        let onSub = state.splitEnabled != true && state.txSide == .sub
        if connected, let mode = state.transmitMode, mode != .cw {
            warning = String(localized: "straightKeyController.transmittingIsInNot \(onSub ? "SUB" : "MAIN") \(mode.displayName)")
        }
    }
}

extension View {
    /// Keeps the CW key told about its window, the route and whether the app
    /// is in front.
    func cwKeying(_ key: CWKeyController, isOpen: Bool, context: CWKeyContext) -> some View {
        modifier(CWKeyingModifier(key: key, isOpen: isOpen, context: context))
    }
}

private struct CWKeyingModifier: ViewModifier {
    let key: CWKeyController
    let isOpen: Bool
    let context: CWKeyContext
    @Environment(\.scenePhase) private var scenePhase

    func body(content: Content) -> some View {
        content
            // The context first: a new route must be in place before arming.
            .onChange(of: context, initial: true) { _, context in key.update(context) }
            .onChange(of: isOpen, initial: true) { _, open in key.setOpen(open) }
            .onChange(of: scenePhase, initial: true) { _, phase in key.setAppActive(phase == .active) }
            .onDisappear { key.setOpen(false) }
    }
}

/// `cwKeying`, except in Demo Mode: its screen leaves the key alone (there's
/// no simulated keyer, and it mustn't reach the real Pi's).
struct CWKeyRoute: ViewModifier {
    let key: CWKeyController
    let isDemo: Bool
    let isOpen: Bool
    let context: CWKeyContext

    func body(content: Content) -> some View {
        if isDemo {
            content
        } else {
            content.cwKeying(key, isOpen: isOpen, context: context)
        }
    }
}

/// Hands driver snapshots (from its queue) to the controller on main.
private nonisolated final class SnapshotRelay: @unchecked Sendable {
    @MainActor weak var target: CWKeyController?
}
