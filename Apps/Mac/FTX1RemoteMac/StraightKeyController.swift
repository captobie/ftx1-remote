import Combine
import FTX1Core
import Foundation
import os

/// Tools → CW Key: a key interface — the Arduino one (straight key and
/// paddle, its iambic keyer in the interface) or a MIDI one like HaliKey
/// (keyer and sidetone here, `CWMIDIKeySource`) — keying the rig over
/// RTS/DTR on its second USB port — on this Mac in Local mode
/// (`CWKeyingDriver`), on the Pi in Remote mode (`CWRemoteKeyingDriver`
/// forwarding to `Pi/ftx1-cwkey.py`), through the hub in Hub mode. Picked once at launch from
/// `activeConnectionMode`, like the rest of the hub. Owns the serial
/// source and the driver, feeds the driver the transmit gate from the
/// hub's state, and publishes what the window shows. Its own object,
/// like `cwSender`, so key presses never re-render the main window.
///
/// Runs from launch whether or not the window is open (the indicator
/// works while disarmed, for practice); arming is never remembered.
final class StraightKeyController: ObservableObject {
    @Published private(set) var snapshot = CWKeyingDriver.Snapshot() {
        didSet {
            if snapshot.link != oldValue.link || snapshot.deviceStatus != oldValue.deviceStatus {
                syncKeyerSettings()
                updateSidetone()
            }
        }
    }
    /// Why the last arm was refused before reaching the driver.
    @Published private(set) var armRefusal: String?
    /// What blocks keying on the hub's side (mode, port clash, rig link,
    /// Enable Transmit, band, license privileges) — nil when keying may go ahead.
    @Published private(set) var blockReason: String?
    /// Shown, not enforced: the transmitting side isn't in CW.
    @Published private(set) var modeWarning: String?

    @Published var interfacePort = StraightKeySettings.interfacePort {
        didSet {
            guard interfacePort != oldValue else { return }
            StraightKeySettings.interfacePort = interfacePort
            restartSource()
        }
    }
    @Published var inputKind = StraightKeySettings.inputKind {
        didSet {
            guard inputKind != oldValue else { return }
            StraightKeySettings.inputKind = inputKind
            disarmForInputChange()
            lastKeyerSync = nil
            source.select(Self.sourceIndex(inputKind))
            updateSidetone()
        }
    }
    @Published var midiDevice = StraightKeySettings.midiDevice {
        didSet {
            guard midiDevice != oldValue else { return }
            StraightKeySettings.midiDevice = midiDevice
            disarmForInputChange()
            midiSource.setDevice(midiDevice)
        }
    }
    @Published var keyType = StraightKeySettings.keyType {
        didSet {
            guard keyType != oldValue else { return }
            StraightKeySettings.keyType = keyType
            disarmForInputChange()
            midiSource.setKeyType(keyType)
        }
    }
    @Published var sidetoneLevel = StraightKeySettings.sidetoneLevel {
        didSet {
            StraightKeySettings.sidetoneLevel = sidetoneLevel
            sidetone.setLevel(sidetoneLevel)
        }
    }
    @Published var keyingPort = StraightKeySettings.keyingPort {
        didSet { keyingSettingChanged { StraightKeySettings.keyingPort = keyingPort } }
    }
    @Published var keyingLine = StraightKeySettings.keyingLine {
        didSet { keyingSettingChanged { StraightKeySettings.keyingLine = keyingLine } }
    }
    @Published var invertedPolarity = StraightKeySettings.invertedPolarity {
        didSet { keyingSettingChanged { StraightKeySettings.invertedPolarity = invertedPolarity } }
    }
    /// Local and Remote keep their own delay (Remote needs room for
    /// Tailscale's jitter); this is the active mode's.
    @Published var playoutDelayMs = StraightKeySettings.playoutDelayMs(remote: StraightKeyController.isRemote) {
        didSet {
            StraightKeySettings.setPlayoutDelayMs(playoutDelayMs, remote: Self.isRemote)
            driver.setPlayoutDelay(Double(StraightKeySettings.playoutDelayMs(remote: Self.isRemote)) / 1000)
        }
    }
    /// Remote only: how long the Pi waits without hearing from the hub
    /// before it keys up.
    @Published var remoteHeartbeatTimeoutMs = StraightKeySettings.remoteHeartbeatTimeoutMs {
        didSet {
            StraightKeySettings.remoteHeartbeatTimeoutMs = remoteHeartbeatTimeoutMs
            remoteDriver?.setSettings(Self.remoteSettings())
        }
    }
    @Published var maxKeyDownSeconds = StraightKeySettings.maxKeyDownSeconds {
        didSet {
            StraightKeySettings.maxKeyDownSeconds = maxKeyDownSeconds
            driver.setMaxKeyDown(Double(StraightKeySettings.maxKeyDownSeconds))
        }
    }

    // The paddle keyer's settings, pushed to the interface.
    @Published var keyerWPM = StraightKeySettings.keyerWPM {
        didSet { keyerSettingChanged { StraightKeySettings.keyerWPM = keyerWPM } }
    }
    @Published var keyerFollowsRig = StraightKeySettings.keyerFollowsRig {
        didSet { keyerSettingChanged { StraightKeySettings.keyerFollowsRig = keyerFollowsRig } }
    }
    @Published var iambicModeB = StraightKeySettings.iambicModeB {
        didSet { keyerSettingChanged { StraightKeySettings.iambicModeB = iambicModeB } }
    }
    @Published var paddleReversed = StraightKeySettings.paddleReversed {
        didSet { keyerSettingChanged { StraightKeySettings.paddleReversed = paddleReversed } }
    }
    @Published var sidetoneOn = StraightKeySettings.sidetoneOn {
        didSet {
            keyerSettingChanged { StraightKeySettings.sidetoneOn = sidetoneOn }
            updateSidetone()
        }
    }
    /// The rig's keyer speed ("KS"), for Follow rig.
    @Published private(set) var rigKeyerWPM: Int?

    /// The speed the interface should run at: the rig's while following
    /// (clamped to the sketch's 5–50), else the stepper's.
    var effectiveKeyerWPM: Int {
        if keyerFollowsRig, let rigKeyerWPM { return StraightKeySettings.clampedKeyerWPM(rigKeyerWPM) }
        return keyerWPM
    }

    /// Remote and Hub mode: the keying line is on another computer, which
    /// also plays the keying out.
    static let isRemote = RigctldSettings.activeConnectionMode != .local
    /// Where the Pi keyer or the hub is, for the window.
    let keyerAddress = RigctldSettings.isHubClient
        ? "\(hubHost):\(hubPort)"
        : "\(RigctldSettings.activeRemoteHost):\(CWRemoteKeyingDriver.defaultPort)"
    private static let hubHost = RigctldSettings.activeHubHost.trimmingCharacters(in: .whitespaces)
    /// `RigClientViewModel`'s.
    private static let hubPort: UInt16 = 8765

    private let serialSource: SerialCWKeySource
    private let midiSource: CWMIDIKeySource
    /// Whichever of the two is picked; what the driver reads.
    private let source: CWSelectableKeySource
    private let sidetone: CWSidetone
    private let driver: CWKeyingDriving
    private let remoteDriver: CWRemoteKeyingDriver?
    private var cancellables: Set<AnyCancellable> = []
    /// When keyer commands last went out, so a device that keeps reporting
    /// something else (an old sketch, a speed pot) isn't flooded.
    private var lastKeyerSync: Date?
    private var keyerSyncRetryPending = false
    private var started = false
    private static let logger = Logger(subsystem: "com.ftx1remote.mac", category: "cw-key")

    init(rigState: some Publisher<RigState, Never>, connection: some Publisher<HubService.ConnectionState, Never>,
         privileges: some Publisher<PrivilegeProfile?, Never>) {
        let serialSource = SerialCWKeySource(path: StraightKeySettings.interfacePort, logSubsystem: "com.ftx1remote.mac")
        let sidetone = CWSidetone(logSubsystem: "com.ftx1remote.mac",
                                  deviceID: { AudioOutputDeviceLister.deviceID(forUID: AudioOutputSettings.deviceUID) })
        sidetone.setLevel(StraightKeySettings.sidetoneLevel)
        let midiSource = CWMIDIKeySource(deviceName: StraightKeySettings.midiDevice,
                                         logSubsystem: "com.ftx1remote.mac",
                                         onKey: { sidetone.setKey($0) })
        midiSource.setKeyType(StraightKeySettings.keyType)
        let source = CWSelectableKeySource(sources: [serialSource, midiSource],
                                           selected: Self.sourceIndex(StraightKeySettings.inputKind))
        self.serialSource = serialSource
        self.midiSource = midiSource
        self.sidetone = sidetone
        self.source = source
        let relay = SnapshotRelay()
        let onSnapshot: @Sendable (CWKeyingDriver.Snapshot) -> Void = { snapshot in
            // FIFO onto main, so snapshots can't land out of order.
            DispatchQueue.main.async {
                MainActor.assumeIsolated { relay.target?.snapshot = snapshot }
            }
        }
        if Self.isRemote {
            let remote = CWRemoteKeyingDriver(
                source: source,
                route: RigctldSettings.isHubClient
                    ? .hub(host: Self.hubHost, port: Self.hubPort) : .pi(host: RigctldSettings.activeRemoteHost),
                clientID: Host.current().localizedName ?? "Mac",
                settings: Self.remoteSettings(), logSubsystem: "com.ftx1remote.mac",
                onSnapshot: onSnapshot)
            remoteDriver = remote
            driver = remote
        } else {
            remoteDriver = nil
            driver = CWKeyingDriver(
                source: source,
                engine: CWStraightKeyEngine(
                    playoutDelay: Double(StraightKeySettings.playoutDelayMs(remote: false)) / 1000,
                    maxKeyDown: Double(StraightKeySettings.maxKeyDownSeconds)),
                logSubsystem: "com.ftx1remote.mac",
                makeKeyer: {
                    let path = StraightKeySettings.keyingPort
                    guard !path.isEmpty else { return nil }
                    return ModemLineCWKeyer(path: path, line: StraightKeySettings.keyingLine,
                                            invertedPolarity: StraightKeySettings.invertedPolarity)
                },
                onSnapshot: onSnapshot)
        }
        relay.target = self

        rigState.combineLatest(connection, privileges)
            .receive(on: DispatchQueue.main)
            .sink { [weak self] state, connection, privileges in
                self?.rigChanged(state, connection: connection, privileges: privileges)
            }
            .store(in: &cancellables)
    }

    func start() {
        guard !started else { return }
        started = true
        driver.start()
    }

    /// App quit: unkeys and closes both ports before returning.
    func shutdown() {
        driver.shutdown()
    }

    /// The Armed toggle.
    func setArmed(_ armed: Bool) {
        armRefusal = nil
        if armed, let refusal = armRefusalReason() {
            armRefusal = refusal
            return
        }
        Self.logger.notice("\(armed ? "arm" : "disarm", privacy: .public) requested")
        driver.setArmed(armed)
    }

    func availableMIDIDevices() -> [String] {
        CWMIDIKeySource.availableDevices()
    }

    func availablePorts() -> [String] {
        POSIXSerialPort.availablePorts()
    }

    // MARK: - Private

    /// What the Pi needs for a session (sent in `cw_hello`).
    nonisolated private static func remoteSettings() -> CWRemoteKeyingDriver.Settings {
        CWRemoteKeyingDriver.Settings(
            line: StraightKeySettings.keyingLine,
            invertedPolarity: StraightKeySettings.invertedPolarity,
            playoutDelay: Double(StraightKeySettings.playoutDelayMs(remote: true)) / 1000,
            heartbeatTimeout: Double(StraightKeySettings.remoteHeartbeatTimeoutMs) / 1000,
            maxKeyDown: Double(StraightKeySettings.maxKeyDownSeconds))
    }

    private static func sourceIndex(_ kind: CWKeyInputKind) -> Int {
        kind == .serial ? 0 : 1
    }

    /// The Mac's sidetone runs while a MIDI key is connected and wants it
    /// (armed or not, for practice); the Arduino has its own.
    private func updateSidetone() {
        let wanted = inputKind == .midi && sidetoneOn && snapshot.link.isConnected
        if !wanted { sidetone.setKey(false) }
        sidetone.setRunning(wanted)
    }

    /// Never change what's keying under an armed line.
    private func disarmForInputChange() {
        sidetone.setKey(false)
        if snapshot.armed {
            driver.setArmed(false)
            armRefusal = String(localized: "straightKeyController.disarmedKeyingSettingsChanged")
        }
    }

    private func armRefusalReason() -> String? {
        if inputKind == .serial, interfacePort.isEmpty { return String(localized: "straightKeyController.pickTheKeyInterfaces") }
        if Self.isRemote { return nil }   // the keying port isn't here
        if keyingPort.isEmpty { return String(localized: "straightKeyController.pickTheRigsKeying") }
        if StraightKeySettings.sameDevice(keyingPort, RigctldSettings.devicePath)
            || StraightKeySettings.sameDevice(keyingPort, RigctldSettings.pttPort) {
            return String(localized: "straightKeyController.isRigctldsPortPick \(keyingPort)")
        }
        if inputKind == .serial, StraightKeySettings.sameDevice(keyingPort, interfacePort) {
            return String(localized: "straightKeyController.theKeyingPortCant")
        }
        return nil
    }

    private func keyingSettingChanged(_ persist: () -> Void) {
        persist()
        remoteDriver?.setSettings(Self.remoteSettings())
        // A different port/line/polarity applies at the next arm; never
        // swap the keyer under a live line.
        if snapshot.armed {
            driver.setArmed(false)
            armRefusal = String(localized: "straightKeyController.disarmedKeyingSettingsChanged")
        }
    }

    private func keyerSettingChanged(_ persist: () -> Void) {
        persist()
        lastKeyerSync = nil   // the operator's change goes out at once
        syncKeyerSettings()
    }

    /// Sends the keyer settings the interface doesn't report yet. Runs on
    /// connect, on every "S" line (the sketch sends one at boot and after
    /// every command, so a reset device is caught too) and on a change
    /// here. The Mac's settings win over the device's (and its speed pot,
    /// if the sketch was built with one).
    private func syncKeyerSettings() {
        guard snapshot.link.isConnected else { return }
        let wanted = (wpm: effectiveKeyerWPM, modeB: iambicModeB, reversed: paddleReversed, sidetone: sidetoneOn)
        var commands: [String] = []
        let status = snapshot.deviceStatus
        if status?.wpm != wanted.wpm { commands.append("W\(wanted.wpm)") }
        if status?.iambicModeB != wanted.modeB { commands.append(wanted.modeB ? "MB" : "MA") }
        if status?.paddleReversed != wanted.reversed { commands.append(wanted.reversed ? "R1" : "R0") }
        if status?.sidetoneOn != wanted.sidetone { commands.append(wanted.sidetone ? "T1" : "T0") }
        guard !commands.isEmpty else { return }
        if let lastKeyerSync, Date().timeIntervalSince(lastKeyerSync) < 1 {
            // The "S" lines answering the last batch are still arriving;
            // look again once they're in.
            guard !keyerSyncRetryPending else { return }
            keyerSyncRetryPending = true
            DispatchQueue.main.asyncAfter(deadline: .now() + 1) { [weak self] in
                self?.keyerSyncRetryPending = false
                self?.syncKeyerSettings()
            }
            return
        }
        lastKeyerSync = Date()
        Self.logger.info("keyer settings: \(commands.joined(separator: " "), privacy: .public)")
        for command in commands {
            switch inputKind {
            case .serial: serialSource.send(command: command)
            case .midi: midiSource.send(command: command)
            }
        }
    }

    private func restartSource() {
        serialSource.setPath(interfacePort)   // reopens by itself once started
    }

    private func rigChanged(_ state: RigState, connection: HubService.ConnectionState, privileges: PrivilegeProfile?) {
        let reason: String?
        if connection != .connected {
            reason = String(localized: "straightKeyController.rigNotConnected")
        } else {
            reason = TransmitGate.blockReason(transmitEnabled: state.transmitEnabled, state: state, privileges: privileges)
        }
        if reason != blockReason {
            blockReason = reason
            driver.setBlockReason(reason)
        }

        // Whose mode the rig transmits in: SUB's only with TX:SUB (split
        // follows MAIN's, see `RigState.splitEnabled`).
        let transmitsOnSub = state.splitEnabled != true && state.txSide == .sub
        let mode = state.transmitMode
        let warning = (connection == .connected && mode != nil && mode != .cw)
            ? String(localized: "straightKeyController.transmittingIsInNot \(transmitsOnSub ? "SUB" : "MAIN") \(mode!.displayName)")
            : nil
        if warning != modeWarning { modeWarning = warning }

        sidetone.setPitch(state.cwPitchHz ?? 700)

        if state.cwSpeedWpm != rigKeyerWPM {
            rigKeyerWPM = state.cwSpeedWpm
            if keyerFollowsRig { syncKeyerSettings() }
        }
    }
}

/// Hands driver snapshots (from its queue) to the controller on main.
private nonisolated final class SnapshotRelay: @unchecked Sendable {
    @MainActor weak var target: StraightKeyController?
}
