import Combine
import Foundation
import os

/// MyKiwiSDR (the Mac's Tools → MyKiwiSDR window, the iPad's SDR pane):
/// native audio from the operator's own KiwiSDR over its sound WebSocket
/// (`KiwiSDRClient`), bypassing the Kiwi's web page (which the WebSDR
/// window embeds). Its own `ObservableObject`, never state on `HubService`
/// or the iPad's view models, so nothing here re-renders the main screen;
/// the S-meter goes to `meter`, observed only by the meter view.
///
/// Shared since 2026-11-26: the rig side is a `SDRRigHost` (the Mac's
/// `HubService`, the iPad's `RigClientViewModel`/`PiDirectViewModel`), the
/// decoders a `LocalSDRAudioTap` and recording a `LocalSDRRecordingWriter`
/// factory — both of the latter Mac-only today (nil = not offered).
/// Settings go through `SettingsStore.defaults` (`.standard` outside the
/// iPad's Demo Mode), under the same `localSDR.*` keys as before.
///
/// Explicit connect only: the window opens disconnected, and Disconnect or
/// closing the window closes the socket (the Kiwi frees the channel).
/// Playback goes through an `AudioPlaybackEngine` (on the Mac, Settings →
/// Audio's output device, set by `configurePlayback`), resampled from the rate the Kiwi reports (~11998.9 Hz,
/// not 12000), squelch off.
///
/// The waterfall (phase 2) is a second stream, `KiwiWaterfallClient`,
/// opened with the sound stream's timestamp once that one is ready (so it
/// takes no channel of its own). Its rows go to `waterfall`, observed only
/// by the waterfall view. A waterfall failure leaves the audio playing; the
/// sound stream ending, Disconnect or closing the window closes both.
/// Tuning inside the visible span never touches the waterfall; tuning near
/// or past an edge pans it (`KiwiWaterfallGeometry.startKeeping`).
///
/// Rig link (phase 3), the WebSDR window's rules on the open socket
/// (`KiwiRigLink` holds the pure part): Follow tunes the Kiwi to the rig's
/// MAIN frequency/mode from the host's rig state publisher (removeDuplicates + 400 ms
/// debounce, as `WebSDRFollowModel`) with one "SET mod=… freq=…", no
/// reconnect; Tune rig sends the window's own tunes to the rig through
/// the host's `sdrSend(_:)` (at most every 100 ms, the last always going out,
/// so a spun scroll wheel doesn't flood the command queue). Both only
/// while connected, subscribed on connect and cancelled on disconnect.
/// Mute on TX silences the playback while `rigState.ptt`; while the Kiwi
/// is audible the rig's Main playback is muted
/// (`setSDRAudible(_:source:)`; the Mac's
/// `HubService.setMainAudioOverride(.localSDR, …)`).
///
/// Decoders and recording (phase 4): every frame, as decoded and before
/// the volume/mute, goes to `audioTap` (the Mac's `HubService.
/// localSDRSource`) while a CW or
/// RTTY/PSK window has MyKiwiSDR selected (so a muted Kiwi still
/// decodes), and to the recording's `SDRAudioFileWriter` while Record is
/// on (the Mac's writer: 16-bit mono WAV at the Kiwi's rate), one file per frequency
/// (`KiwiRecordingSplit`: a retune of 500 Hz or more, or a mode change,
/// that holds for 1 s starts a new file). Disconnect, a dropped connection
/// and closing the window save the file.
///
/// Passband (phase 5): `passband` is the current mode's, each mode's last
/// one remembered (`localSDR.passband.<mode>`); the waterfall drags its
/// edges (`KiwiPassband`) and it goes out with the tuning on the open
/// socket, at most every 50 ms with the last always sent. With Follow on,
/// Follow width replaces it with MAIN's receive filter
/// (`KiwiPassband(rigFilterOf:)`), not saved; turning that off goes back
/// to the mode's saved passband, and a drag or Reset turns it off.
///
/// Receiver controls (phase 5): AGC, blanker and filter
/// (`KiwiReceiverSettings`) are saved one key each and sent again by every
/// new connection's setup; while connected a change goes out at most every
/// 100 ms, and only the group that changed.
///
/// Playback queue (phase 5): `KiwiPlayoutAdjuster` keeps it near 250 ms on
/// the player's copy of the audio only.
@MainActor
public final class LocalSDRModel: ObservableObject {
    public enum State: Equatable {
        case disconnected
        case connecting
        case connected(sampleRate: Double)
        case failed(KiwiSDRError)
    }

    /// The address, set in Settings → Devices ("host" or "host:port").
    public static let hostKey = "localSDR.host"
    /// The RTL-SDR's rtl_tcp server, Settings → Devices ("host" or
    /// "host:port", 1234 when absent).
    public static let rtlHostKey = "rtlSDR.host"
    /// The dongle's frequency correction, ppm (Settings → Devices).
    public static let rtlPPMKey = "rtlSDR.ppm"
    /// The tuner gain, tenths of a dB; −1 = automatic.
    public static let rtlGainKey = "rtlSDR.gainTenthsDB"
    public static let defaultRTLGainTenthsDB = 297
    /// The RTL-SDR's FM noise squelch, 0 (open) … 1.
    public static let rtlSquelchKey = "rtlSDR.fmSquelch"
    /// How an RTL-SDR is addressed wherever a Kiwi's host goes (the SDR
    /// window's host field and favorites): "rtl_tcp://host[:port]".
    nonisolated public static let rtlScheme = "rtl_tcp://"

    private enum Keys {
        static let frequencyHz = "localSDR.frequencyHz"
        /// An RTL-SDR's last frequency (its range barely overlaps a Kiwi's).
        static let rtlFrequencyHz = "rtlSDR.frequencyHz"
        static let mode = "localSDR.mode"
        static let volume = "localSDR.volume"
        static let muted = "localSDR.muted"
        static let waterfallZoom = "localSDR.waterfallZoom"
        static let followRig = "localSDR.followRig"
        static let followSide = "localSDR.followSide"
        static let tuneRig = "localSDR.tuneRig"
        static let muteOnTransmit = "localSDR.muteOnTransmit"
        static let followRigWidth = "localSDR.followRigWidth"
        static let agc = "localSDR.agc"
        static let manualGain = "localSDR.agc.manualGain"
        static let threshold = "localSDR.agc.threshold"
        static let decay = "localSDR.agc.decay"
        static let noiseBlanker = "localSDR.nb.algorithm"
        static let gate = "localSDR.nb.gate"
        static let blankerThreshold = "localSDR.nb.threshold"
        static let wildThreshold = "localSDR.nb.wildThreshold"
        static let noiseFilter = "localSDR.nr.algorithm"
        static let denoise = "localSDR.nr.denoise"
        static let autonotch = "localSDR.nr.autonotch"
        static func passband(_ mode: KiwiSDRMode) -> String { "localSDR.passband.\(mode.rawValue)" }
    }

    private struct RigTarget: Equatable {
        let side: FilterSide
        let frequencyHz: Int
        let mode: RigMode
        /// The followed receiver's filter as a Kiwi passband, nil if unknown
        /// (or the filter block is on the other side).
        let filter: KiwiPassband?

        init(_ rig: RigState, side: FilterSide) {
            self.side = side
            frequencyHz = rig.receiverFrequencyHz(side)
            mode = rig.receiverMode(side)
            filter = KiwiPassband(rigFilterOf: rig, side: side)
        }
    }

    public enum WaterfallState: Equatable {
        case off
        case connecting
        case running
        case failed(KiwiSDRError)
    }

    /// The waterfall position asked for (start in x_bin units, zoom).
    /// Rows arrive at it ~150 ms later; until then the view draws the
    /// picture offset to it, so a drag follows the mouse at once.
    public struct WaterfallView: Equatable {
        public var start: Int
        public var zoom: Int

        public init(start: Int, zoom: Int) {
            self.start = start
            self.zoom = zoom
        }
    }

    @Published public private(set) var state: State = .disconnected {
        didSet { if state != oldValue { updateMainAudio() } }
    }
    /// "host" or "host:port" (8073 when absent), from Settings → Devices.
    /// Read at each connect, so a change there applies to the next one.
    public static var savedHostPort: String {
        (SettingsStore.defaults.string(forKey: hostKey) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
    }
    /// Connect's keychain read is running (macOS may be showing its prompt).
    @Published public private(set) var isLoadingPassword = false
    @Published public private(set) var frequencyHz: Int
    /// Set through `selectMode` (the window) or by Follow.
    @Published public private(set) var mode: KiwiSDRMode
    /// The current mode's passband.
    @Published public private(set) var passband: KiwiPassband
    @Published public var volume: Double {
        didSet {
            SettingsStore.defaults.set(volume, forKey: Keys.volume)
            applyVolume()
        }
    }
    @Published public private(set) var isMuted: Bool
    /// Whether this model plays audio to the speaker (and holds the rig's
    /// Main audio override while connected). Not persisted here: the
    /// Integrated View sets this false when its audio output is switched to
    /// the radio, leaving `isMuted` (shared with the SDR window) untouched.
    @Published public var playsAudio = true {
        didSet {
            guard playsAudio != oldValue else { return }
            applyVolume()
        }
    }
    /// AGC, noise blanker and noise filter.
    @Published public private(set) var receiver: KiwiReceiverSettings
    /// The session (or the last one) is an RTL-SDR on rtl_tcp, not a Kiwi:
    /// the Receiver section shows the tuner gain instead, and the range is
    /// the tuner's (24–1766 MHz).
    @Published public private(set) var isRTL = false
    /// The RTL-SDR's tuner gain, tenths of a dB; nil = automatic.
    @Published public private(set) var rtlGainTenthsDB: Int?
    /// The RTL-SDR's FM/WFM noise squelch, 0 (always open) … 1. Saved and
    /// sent at once.
    @Published public var fmSquelch: Double {
        didSet {
            SettingsStore.defaults.set(fmSquelch, forKey: Self.rtlSquelchKey)
            rtlSession?.setSquelch(fmSquelch)
        }
    }
    /// The RTL-SDR's frequency correction, ppm (the dongle's crystal
    /// error; an R820T without a TCXO is often 50–100 ppm off). Saved and
    /// sent at once; Settings → Devices writes the same key.
    @Published public var rtlPPM: Int {
        didSet {
            rtlPPM = min(max(rtlPPM, Self.rtlPPMRange.lowerBound), Self.rtlPPMRange.upperBound)
            guard rtlPPM != oldValue else { return }
            SettingsStore.defaults.set(rtlPPM, forKey: Self.rtlPPMKey)
            rtlSession?.setPPM(rtlPPM)
        }
    }
    public static let rtlPPMRange = -200...200
    private var settingsCancellable: AnyCancellable?

    /// The modes the connected receiver can demodulate (WFM: an RTL-SDR).
    public var availableModes: [KiwiSDRMode] { KiwiSDRMode.modes(wideFM: isRTL) }

    /// Rig → Kiwi.
    @Published public var followRig: Bool {
        didSet {
            guard followRig != oldValue else { return }
            if !lockedRigLink { SettingsStore.defaults.set(followRig, forKey: Keys.followRig) }
            if followRig, let rigTarget {
                follow(rigTarget)
            } else {
                rigLinkNote = nil
                if !followRig, followRigWidth { restoreSavedPassband() }
            }
        }
    }
    /// With Follow on, the passband follows MAIN's filter. Changed through
    /// `setFollowRigWidth` (the toggle) or by a manual drag.
    @Published public private(set) var followRigWidth: Bool {
        didSet { SettingsStore.defaults.set(followRigWidth, forKey: Keys.followRigWidth) }
    }
    /// Which receiver Follow, Tune rig and the rig-audio mute use. Always
    /// MAIN with `lockedRigLink` (the Integrated View transmits on MAIN).
    @Published public var followSide: SDRFollowSide {
        didSet {
            guard followSide != oldValue else { return }
            if !lockedRigLink { SettingsStore.defaults.set(followSide.rawValue, forKey: Keys.followSide) }
            link.reset()
            if let rigHost { rigChanged(rigHost.sdrRigState) }
        }
    }
    /// The receiver being followed now (`followSide` resolved against the
    /// rig and this receiver's range); nil when SUB was picked and isn't
    /// receiving.
    @Published public private(set) var followedSide: FilterSide? = .main

    /// Kiwi → rig.
    @Published public var tuneRig: Bool {
        didSet {
            guard tuneRig != oldValue else { return }
            if !lockedRigLink { SettingsStore.defaults.set(tuneRig, forKey: Keys.tuneRig) }
            if !tuneRig { cancelRigSend(); link.reset(); rigLinkNote = nil }
        }
    }
    /// Silences the playback while the rig transmits; the Mute button and
    /// the rig's own audio are left alone.
    @Published public var muteOnTransmit: Bool {
        didSet {
            SettingsStore.defaults.set(muteOnTransmit, forKey: Keys.muteOnTransmit)
            applyVolume()
        }
    }
    /// The last refusal or "not following" reason, for the rig-link line.
    @Published public private(set) var rigLinkNote: String?

    @Published public private(set) var isRecording = false
    /// When the current file started (the Stop button's timer).
    @Published public private(set) var segmentStartedAt: Date?
    /// "Saved …" after a file is finished, for the status line.
    @Published public private(set) var recordingNote: String?

    public let meter = LocalSDRMeterStore()
    public let waterfall = LocalSDRWaterfallStore()
    /// The Kiwi's own DX labels and their switch.
    public let dxLabels = KiwiDXLabelStore()

    @Published public private(set) var waterfallState: WaterfallState = .off
    /// nil until the waterfall stream is set up.
    @Published public private(set) var waterfallView: WaterfallView?
    /// Remembered across sessions (default 8 = ~117 kHz).
    private var preferredZoom: Int

    private var client: (any SDRSoundStream)?
    private var rtlSession: RTLSDRSession?
    private var eventsTask: Task<Void, Never>?
    /// The audio path to the speaker, off the main actor (one per session).
    private var playout: KiwiAudioPlayout?
    /// Reads `playout.chunks` here: recording, decoders, S-meter.
    private var audioTask: Task<Void, Never>?
    private var connectedHost = ""
    private var passwordInUse = ""
    /// Read once per session, so the sound and waterfall streams agree.
    private var identUserInUse = "NOCALL"
    private var passwordTask: Task<Void, Never>?
    private var lastMeterPublish = ContinuousClock.now
    private var lastRetune = ContinuousClock.now - .seconds(1)
    private var trailingRetune: Task<Void, Never>?
    private var trailingReceiverSend: Task<Void, Never>?
    private var waterfallClient: (any SDRWaterfallStream)?
    private var waterfallTask: Task<Void, Never>?
    /// The sound stream's URL timestamp, shared with the waterfall's.
    private var sessionTimestamp = Date()
    private var lastViewSend = ContinuousClock.now - .seconds(1)
    private var trailingViewSend: Task<Void, Never>?
    private let logger: Logger
    private let logSubsystem: String
    private let configurePlayback: ((AudioPlaybackEngine) -> Void)?
    /// Which holder of MAIN's mute this model is (`.localSDR` for
    /// MyKiwiSDR, `.webSDR` for the WebSDR window's native Kiwi view).
    private let audibleSource: SDRAudioSource
    private let makeRecordingWriter: LocalSDRRecordingWriterFactory?
    /// Follow and Tune rig start on and aren't saved (the Mac's Integrated
    /// View, where the Kiwi is the rig's receiver); else the saved choices.
    public let lockedRigLink: Bool
    /// When true, the rig's Main playback stays muted even while `isMuted`
    /// is true (as long as connected and `playsAudio` is on): used by the
    /// Integrated View, where Mute silences the app and the audio-output
    /// switch is what hands playback back to the radio.
    private let holdMainWhileMuted: Bool
    /// The rig sits this far from the Kiwi's dial (rig = Kiwi + offset):
    /// the Integrated View's Offset link, a split on the waterfall. 0 = the
    /// same frequency (every other window). Follow and Tune rig apply it in
    /// both directions; `setRigOffset` changes it.
    @Published public private(set) var rigOffsetHz = 0

    private weak var rigHost: SDRRigHost?
    private weak var audioTap: LocalSDRAudioTap?
    private var link = KiwiRigLink()
    private var rigCancellables: Set<AnyCancellable> = []
    /// The rig's last (debounced) MAIN frequency/mode.
    private var rigTarget: RigTarget?
    private var isTransmitting = false
    /// What the throttle will send the rig next (nil = leave that alone).
    private var queuedRigFrequency: Int?
    private var queuedRigMode: RigMode?
    private var lastRigSend = ContinuousClock.now - .seconds(1)
    private var trailingRigSend: Task<Void, Never>?
    private var pendingExpiry: Task<Void, Never>?

    private var recorder: LocalSDRRecordingWriter?
    private var recordingSplit: KiwiRecordingSplit?
    private var splitCheck: Task<Void, Never>?
    private var audioSampleRate: Double?

    public static let frequencyRange = 10_000...30_000_000
    private static var kiwiFrequencyRange: ClosedRange<Int> { frequencyRange }
    private static let rigSendInterval = Duration.milliseconds(100)
    private static let retuneInterval = Duration.milliseconds(50)
    /// How far ahead the playback queue is kept (`KiwiPlayoutAdjuster`).
    private static let playoutTargetSeconds = 0.25

    /// `logSubsystem` is the app's ("com.ftx1remote.mac", "…ipad"); the
    /// category is "kiwisdr". `configurePlayback` runs on each new player
    /// before it starts (the Mac picks its output device there).
    public init(rigHost: SDRRigHost?, audioTap: LocalSDRAudioTap? = nil, logSubsystem: String,
                audibleSource: SDRAudioSource = .localSDR,
                configurePlayback: ((AudioPlaybackEngine) -> Void)? = nil,
                makeRecordingWriter: LocalSDRRecordingWriterFactory? = nil,
                lockedRigLink: Bool = false,
                holdMainWhileMuted: Bool = false) {
        self.rigHost = rigHost
        self.lockedRigLink = lockedRigLink
        self.holdMainWhileMuted = holdMainWhileMuted
        self.audibleSource = audibleSource
        self.audioTap = audioTap
        self.logSubsystem = logSubsystem
        logger = Logger(subsystem: logSubsystem, category: "kiwisdr")
        self.configurePlayback = configurePlayback
        self.makeRecordingWriter = makeRecordingWriter
        let defaults = SettingsStore.defaults
        let savedFrequency = defaults.integer(forKey: Keys.frequencyHz)
        frequencyHz = Self.frequencyRange.contains(savedFrequency) ? savedFrequency : 14_074_000
        let savedMode = defaults.string(forKey: Keys.mode).flatMap(KiwiSDRMode.init(rawValue:)) ?? .usb
        mode = savedMode
        passband = Self.savedPassband(for: savedMode)
        volume = defaults.object(forKey: Keys.volume) as? Double ?? 0.8
        isMuted = defaults.bool(forKey: Keys.muted)
        receiver = Self.savedReceiver()
        preferredZoom = defaults.object(forKey: Keys.waterfallZoom) as? Int ?? 8
        followRigWidth = defaults.bool(forKey: Keys.followRigWidth)
        followRig = lockedRigLink || (defaults.object(forKey: Keys.followRig) as? Bool ?? true)
        tuneRig = lockedRigLink || (defaults.object(forKey: Keys.tuneRig) as? Bool ?? true)
        followSide = lockedRigLink ? .main
            : defaults.string(forKey: Keys.followSide).flatMap(SDRFollowSide.init(rawValue:)) ?? .auto
        muteOnTransmit = defaults.object(forKey: Keys.muteOnTransmit) as? Bool ?? true
        // Saved −1 = automatic. Unset = 29.7 dB: the R820T's own AGC ran
        // the dongle into overload on the 2 m band here (2026-12-12).
        let savedGain = defaults.object(forKey: Self.rtlGainKey) as? Int ?? Self.defaultRTLGainTenthsDB
        rtlGainTenthsDB = savedGain < 0 ? nil : savedGain
        fmSquelch = defaults.object(forKey: Self.rtlSquelchKey) as? Double ?? 0
        rtlPPM = defaults.integer(forKey: Self.rtlPPMKey)
        // A change made in Settings applies to an open session too.
        settingsCancellable = NotificationCenter.default
            .publisher(for: UserDefaults.didChangeNotification, object: defaults)
            .receive(on: RunLoop.main)
            .sink { [weak self] _ in
                MainActor.assumeIsolated {
                    guard let self else { return }
                    let saved = SettingsStore.defaults.integer(forKey: Self.rtlPPMKey)
                    if saved != self.rtlPPM { self.rtlPPM = saved }
                }
            }
    }

    public var isConnected: Bool {
        switch state {
        case .connecting, .connected: true
        case .disconnected, .failed: false
        }
    }

    /// `hostPort` is the address in Settings → Devices.
    public static func isSavedHost(_ hostPort: String) -> Bool {
        isSameHost(savedHostPort, hostPort)
    }

    /// The same Kiwi: case, "http://", a trailing slash and the default
    /// port 8073 ignored. Two empty addresses aren't.
    nonisolated public static func isSameHost(_ a: String, _ b: String) -> Bool {
        func normalized(_ value: String) -> String {
            let trimmed = WebSDRFavorite.key(value)
            guard !trimmed.isEmpty else { return "" }
            return trimmed.contains(":") ? trimmed : trimmed + ":8073"
        }
        let left = normalized(a)
        return !left.isEmpty && left == normalized(b)
    }

    public static func isValidHost(_ hostPort: String) -> Bool {
        let trimmed = hostPort.trimmingCharacters(in: .whitespacesAndNewlines)
        if isRTLHost(trimmed) { return RTLTCPProtocol.endpoint(hostPort: trimmed) != nil }
        return KiwiProtocol.soundURL(hostPort: trimmed) != nil
    }

    /// An "rtl_tcp://…" address: an RTL-SDR, not a Kiwi.
    nonisolated public static func isRTLHost(_ hostPort: String) -> Bool {
        hostPort.trimmingCharacters(in: .whitespacesAndNewlines).lowercased().hasPrefix(rtlScheme)
    }

    /// Settings → Devices' RTL-SDR as an "rtl_tcp://" address, or "".
    public static var savedRTLHostPort: String {
        let host = (SettingsStore.defaults.string(forKey: rtlHostKey) ?? "")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        guard !host.isEmpty else { return "" }
        return isRTLHost(host) ? host : rtlScheme + host
    }

    // MARK: - Connection

    /// Reads the password (Settings → Devices) off the main actor, then
    /// connects to the saved address.
    public func connect() {
        connect(hostPort: Self.savedHostPort)
    }

    /// Connects to any Kiwi (the WebSDR window's native view of a public
    /// one). The keychain password is used only for the address saved in
    /// Settings → Devices (the operator's own Kiwi); any other host gets
    /// none, as its web page would.
    public func connect(hostPort rawHostPort: String) {
        guard !isLoadingPassword else { return }
        closeSession()
        let hostPort = rawHostPort.trimmingCharacters(in: .whitespacesAndNewlines)
        guard Self.isValidHost(hostPort) else {
            state = .failed(.invalidHost)
            return
        }
        state = .disconnected
        if Self.isRTLHost(hostPort) {
            startRTLSession(hostPort: hostPort)
            return
        }
        isRTL = false
        if mode == .wfm {
            // A Kiwi has no wide FM.
            mode = .fm
            passband = Self.savedPassband(for: .fm)
        }
        if !Self.kiwiFrequencyRange.contains(frequencyHz) {
            frequencyHz = Self.savedFrequency(key: Keys.frequencyHz, range: Self.kiwiFrequencyRange,
                                              fallback: 14_074_000)
        }
        guard Self.isSavedHost(hostPort) else {
            startSession(hostPort: hostPort, password: "")
            return
        }
        isLoadingPassword = true
        let subsystem = logSubsystem
        passwordTask = Task { [weak self] in
            let password = await Task.detached { LocalSDRPassword.read(logSubsystem: subsystem) }.value
            guard let self, !Task.isCancelled else { return }
            isLoadingPassword = false
            passwordTask = nil
            startSession(hostPort: hostPort, password: password)
        }
    }

    private func startSession(hostPort: String, password: String) {
        identUserInUse = KiwiProtocol.identUser(callsign: StationSettings.callsign)
        prepareSession()
        let playout = KiwiAudioPlayout(logger: logger)
        self.playout = playout
        let client = KiwiSDRClient(hostPort: hostPort, password: password, identUser: identUserInUse,
                                   compression: false, tuning: currentTuning, receiver: receiver,
                                   timestamp: sessionTimestamp,
                                   logSubsystem: logSubsystem,
                                   onAudio: { playout.push($0) })
        passwordInUse = password
        run(client, playout: playout, hostPort: hostPort)
    }

    /// An RTL-SDR on rtl_tcp: the same session shape, with the IQ
    /// demodulated here (`RTLSDRSession`).
    private func startRTLSession(hostPort: String) {
        isRTL = true
        if !RTLSDRSession.frequencyRange.contains(frequencyHz) {
            frequencyHz = Self.savedFrequency(key: Keys.rtlFrequencyHz, range: RTLSDRSession.frequencyRange,
                                              fallback: 145_000_000)
        }
        prepareSession()
        let playout = KiwiAudioPlayout(logger: logger)
        self.playout = playout
        let ppm = rtlPPM
        let session = RTLSDRSession(hostPort: hostPort, tuning: currentTuning, gainTenthsDB: rtlGainTenthsDB,
                                    ppm: ppm, squelch: fmSquelch, logSubsystem: logSubsystem,
                                    onAudio: { playout.push($0) })
        rtlSession = session
        passwordInUse = ""
        run(session.sound, playout: playout, hostPort: hostPort)
    }

    private static func savedFrequency(key: String, range: ClosedRange<Int>, fallback: Int) -> Int {
        let saved = SettingsStore.defaults.integer(forKey: key)
        return range.contains(saved) ? saved : fallback
    }

    /// The rig link and timestamp for a new session (either kind).
    private func prepareSession() {
        // Start where the rig is, so the first tune is already right.
        if followRig, let rigHost, let rig = target(for: rigHost.sdrRigState) {
            rigTarget = rig
            if case let .tune(hz, kiwiMode) = link.follow(
                rigFrequencyHz: rig.frequencyHz, rigMode: rig.mode, kiwiFrequencyHz: frequencyHz, kiwiMode: mode,
                minFrequencyHz: minFrequencyHz, maxFrequencyHz: maxFrequencyHz, now: Self.now) {
                applyTuning(frequencyHz: hz, mode: kiwiMode)
            }
            applyRigWidth(rig)
        }
        subscribeToRig()
        sessionTimestamp = Date()
    }

    private func run(_ client: any SDRSoundStream, playout: KiwiAudioPlayout, hostPort: String) {
        self.client = client
        audioTask = Task { [weak self] in
            for await chunk in playout.chunks {
                guard let self, self.playout === playout else { return }
                self.handleAudio(chunk)
            }
        }
        connectedHost = hostPort
        state = .connecting
        eventsTask = Task { [weak self] in
            await client.start()
            for await event in client.events {
                guard let self, self.client === client else { return }
                self.handle(event)
            }
        }
    }

    public func disconnect() {
        closeSession()
        state = .disconnected
    }

    private func closeSession() {
        passwordTask?.cancel()
        passwordTask = nil
        isLoadingPassword = false
        endAudioSession()
        stopRigLink()
        // The sound stream holds its session weakly: stop it here.
        rtlSession?.stop()
        if let client {
            Task { await client.stop() }
        }
        client = nil
        rtlSession = nil
        cancelTrailingRetune()
        cancelReceiverSend()
        eventsTask?.cancel()
        eventsTask = nil
        stopWaterfall()
        endPlayout()
        meter.reset()
    }

    private func endPlayout() {
        playout?.finish()
        playout = nil
        audioTask?.cancel()
        audioTask = nil
    }

    private func handle(_ event: KiwiSDRClient.Event) {
        switch event {
        case .ready(let sampleRate):
            logger.notice("connected, audio at \(sampleRate, privacy: .public) Hz")
            state = .connected(sampleRate: sampleRate)
            audioSampleRate = sampleRate
            audioTap?.sessionStarted(sampleRate: sampleRate, mode: mode, frequencyHz: frequencyHz, hostPort: connectedHost)
            startPlayback(sampleRate: sampleRate)
            startWaterfall()
        case .audio(let chunk):
            // Only without `onAudio`; the playout plays it and hands it back.
            playout?.push(chunk)
        case .dxDatabase(let database):
            dxLabels.setDatabase(database)
        case .dxColors(let colors, let community):
            dxLabels.setColors(colors, community: community)
        case .closed(let error):
            client = nil
            rtlSession = nil
            cancelTrailingRetune()
            cancelReceiverSend()
            endAudioSession()
            stopRigLink()
            stopWaterfall()
            endPlayout()
            meter.reset()
            state = error.map(State.failed) ?? .disconnected
        }
    }

    /// A frame the playout has already queued for the speaker: the
    /// recording, the decoders and the S-meter. Both before the
    /// volume/mute: a muted Kiwi still decodes and records.
    private func handleAudio(_ chunk: KiwiAudioChunk) {
        if let recorder, let audioSampleRate {
            recorder.append(pcm: KiwiAudioPlayout.littleEndianPCM(chunk.samples), sampleRate: audioSampleRate)
        }
        if let source = audioTap, source.isWanted {
            source.deliver(chunk.samples)
        }
        let now = ContinuousClock.now
        if now - lastMeterPublish >= .milliseconds(100) {
            lastMeterPublish = now
            meter.update(dBm: chunk.smeterDBm, overload: chunk.flags.contains(.adcOverflow))
        }
    }

    private func startPlayback(sampleRate: Double) {
        // A larger warm-up than the relay's 0.12 s: a Kiwi frame is ~43 ms,
        // and the link may cross Tailscale.
        let engine = AudioPlaybackEngine(squelchEnabled: false, inputSampleRate: sampleRate,
                                         prebufferSeconds: Self.playoutTargetSeconds)
        configurePlayback?(engine)
        engine.start()
        var target = Self.playoutTargetSeconds
        #if DEBUG
        // Pass e.g. "-localSDR.playoutTargetOverride 0.20" at launch to make
        // the queue be off target, so the slow corrections can be heard.
        if SettingsStore.defaults.object(forKey: "localSDR.playoutTargetOverride") != nil {
            target = SettingsStore.defaults.double(forKey: "localSDR.playoutTargetOverride")
        }
        #endif
        playout?.attach(engine, adjuster: KiwiPlayoutAdjuster(sampleRate: sampleRate, targetSeconds: target),
                        volume: playbackVolume)
        applyVolume()
    }

    // MARK: - Tuning and audio

    private var currentTuning: KiwiTuning {
        KiwiTuning(dialHz: frequencyHz, mode: mode, lowCut: passband.low, highCut: passband.high,
                   cwShiftHz: passband.cwShiftHz)
    }

    /// The Kiwi's reported bandwidth (30 MHz until the waterfall says), or
    /// the RTL-SDR tuner's top.
    public var maxFrequencyHz: Int {
        isRTL ? RTLSDRSession.frequencyRange.upperBound : Int(waterfall.geometry.bandwidthHz)
    }

    /// 10 kHz for a Kiwi, the tuner's bottom for an RTL-SDR.
    public var minFrequencyHz: Int {
        isRTL ? RTLSDRSession.frequencyRange.lowerBound : Self.frequencyRange.lowerBound
    }

    /// A frequency the window tuned to (entry, steppers). Clamped to the
    /// Kiwi's range (from 10 kHz).
    public func setFrequency(_ hz: Int) {
        let clamped = min(max(hz, minFrequencyHz), maxFrequencyHz)
        guard clamped != frequencyHz else { return }
        applyTuning(frequencyHz: clamped, mode: nil)
        windowTuned()
    }

    /// The window's mode picker.
    public func selectMode(_ newMode: KiwiSDRMode) {
        guard newMode != mode else { return }
        applyTuning(frequencyHz: nil, mode: newMode)
        windowTuned()
    }

    public func step(byHz delta: Int) { setFrequency(frequencyHz + delta) }

    /// A click on the waterfall: the dial goes there, snapped to the
    /// mode's step (the dial is the carrier, or the signal in CW).
    public func tune(toWaterfallHz hz: Double) {
        let step = Double(mode.waterfallStepHz)
        setFrequency(Int((hz / step).rounded() * step))
    }

    /// A DX spot's tag on the waterfall: the dial to `hz`, in `mode` when
    /// the spot says which (nil = keep the mode). Like any window tune, the
    /// rig follows with Tune rig on.
    public func tune(toSpotHz hz: Int, mode newMode: KiwiSDRMode?) {
        let clamped = min(max(hz, minFrequencyHz), maxFrequencyHz)
        let changeMode = newMode.flatMap { $0 == mode ? nil : $0 }
        guard clamped != frequencyHz || changeMode != nil else { return }
        applyTuning(frequencyHz: clamped == frequencyHz ? nil : clamped, mode: changeMode)
        windowTuned()
    }

    /// One scroll-wheel step up (+1) or down (−1), landing on the step
    /// grid: from an off-grid frequency the first step snaps to it.
    public func scrollStep(_ direction: Int) {
        guard direction != 0 else { return }
        let step = mode.waterfallStepHz
        let base = Int((Double(frequencyHz) / Double(step)).rounded(direction > 0 ? .down : .up)) * step
        setFrequency(base + direction * step)
    }

    /// Changes the Kiwi's tuning (nil = keep) and sends it on the open
    /// socket, panning the waterfall only if the passband nears an edge.
    /// Doesn't touch the rig: `windowTuned` does that for the window's own
    /// tunes, and Follow's must not echo back.
    private func applyTuning(frequencyHz newFrequency: Int?, mode newMode: KiwiSDRMode?) {
        var changed = false
        if let newFrequency, newFrequency != frequencyHz {
            frequencyHz = newFrequency
            SettingsStore.defaults.set(newFrequency, forKey: isRTL ? Keys.rtlFrequencyHz : Keys.frequencyHz)
            changed = true
        }
        if let newMode, newMode != mode {
            mode = newMode
            passband = rigBand(for: rigTarget, mode: newMode) ?? Self.savedPassband(for: newMode)
            SettingsStore.defaults.set(newMode.rawValue, forKey: Keys.mode)
            changed = true
        }
        guard changed else { return }
        retune()
        keepPassbandVisible()
        audioTap?.modeChanged(mode)
        checkRecordingSplit()
    }

    /// Retunes the open socket ("SET mod=… freq=…"), no reconnect. At most
    /// every 50 ms (a drag asks for one per mouse event), the last one
    /// always going out.
    private func retune() {
        guard client != nil else { return }
        let elapsed = ContinuousClock.now - lastRetune
        if elapsed >= Self.retuneInterval {
            cancelTrailingRetune()
            sendRetune()
        } else if trailingRetune == nil {
            trailingRetune = Task { [weak self] in
                try? await Task.sleep(for: Self.retuneInterval - elapsed)
                guard !Task.isCancelled, let self else { return }
                trailingRetune = nil
                sendRetune()
            }
        }
    }

    private func sendRetune() {
        guard let client else { return }
        lastRetune = .now
        audioTap?.frequencyChanged(frequencyHz)
        let tuning = currentTuning
        Task { await client.tune(tuning) }
    }

    private func cancelTrailingRetune() {
        trailingRetune?.cancel()
        trailingRetune = nil
    }

    // MARK: - Receiver controls

    /// A change from the Receiver section: saved at once, and sent at most
    /// every 100 ms so a dragged slider doesn't flood the socket.
    public func updateReceiver(_ change: (inout KiwiReceiverSettings) -> Void) {
        var new = receiver
        change(&new)
        new = new.clamped
        guard new != receiver else { return }
        receiver = new
        Self.saveReceiver(new)
        guard client != nil, trailingReceiverSend == nil else { return }
        trailingReceiverSend = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(100))
            guard !Task.isCancelled, let self else { return }
            trailingReceiverSend = nil
            guard let client else { return }
            let settings = receiver
            await client.setReceiver(settings)
        }
    }

    /// The RTL-SDR's tuner gain (nil = automatic), saved and sent at once.
    public func setRTLGain(tenthsDB: Int?) {
        guard tenthsDB != rtlGainTenthsDB else { return }
        rtlGainTenthsDB = tenthsDB
        SettingsStore.defaults.set(tenthsDB ?? -1, forKey: Self.rtlGainKey)
        rtlSession?.setGain(tenthsDB: tenthsDB)
    }

    private func cancelReceiverSend() {
        trailingReceiverSend?.cancel()
        trailingReceiverSend = nil
    }

    private static func savedReceiver() -> KiwiReceiverSettings {
        let defaults = SettingsStore.defaults
        var settings = KiwiReceiverSettings()
        if let value = defaults.object(forKey: Keys.agc) as? Bool { settings.agc = value }
        if let value = defaults.object(forKey: Keys.manualGain) as? Int { settings.manualGain = value }
        if let value = defaults.object(forKey: Keys.threshold) as? Int { settings.threshold = value }
        if let value = defaults.object(forKey: Keys.decay) as? Int { settings.decay = value }
        if let value = (defaults.object(forKey: Keys.noiseBlanker) as? Int).flatMap(KiwiReceiverSettings.NoiseBlanker.init(rawValue:)) {
            settings.noiseBlanker = value
        }
        if let value = defaults.object(forKey: Keys.gate) as? Int { settings.gate = value }
        if let value = defaults.object(forKey: Keys.blankerThreshold) as? Int { settings.blankerThreshold = value }
        if let value = defaults.object(forKey: Keys.wildThreshold) as? Double { settings.wildThreshold = value }
        if let value = (defaults.object(forKey: Keys.noiseFilter) as? Int).flatMap(KiwiReceiverSettings.NoiseFilter.init(rawValue:)) {
            settings.noiseFilter = value
        }
        if let value = defaults.object(forKey: Keys.denoise) as? Bool { settings.denoise = value }
        if let value = defaults.object(forKey: Keys.autonotch) as? Bool { settings.autonotch = value }
        return settings.clamped
    }

    private static func saveReceiver(_ settings: KiwiReceiverSettings) {
        let defaults = SettingsStore.defaults
        defaults.set(settings.agc, forKey: Keys.agc)
        defaults.set(settings.manualGain, forKey: Keys.manualGain)
        defaults.set(settings.threshold, forKey: Keys.threshold)
        defaults.set(settings.decay, forKey: Keys.decay)
        defaults.set(settings.noiseBlanker.rawValue, forKey: Keys.noiseBlanker)
        defaults.set(settings.gate, forKey: Keys.gate)
        defaults.set(settings.blankerThreshold, forKey: Keys.blankerThreshold)
        defaults.set(settings.wildThreshold, forKey: Keys.wildThreshold)
        defaults.set(settings.noiseFilter.rawValue, forKey: Keys.noiseFilter)
        defaults.set(settings.denoise, forKey: Keys.denoise)
        defaults.set(settings.autonotch, forKey: Keys.autonotch)
    }

    // MARK: - Passband

    public var isPassbandDefault: Bool { passband == KiwiPassband(defaultFor: mode) }

    /// A drag of one edge on the waterfall; `hz` is where the mouse is.
    public func dragPassbandEdge(_ edge: KiwiPassband.Edge, toWaterfallHz hz: Double) {
        if followRigWidth { followRigWidth = false }
        setPassband(passband.dragging(edge, toOffsetHz: hz - Double(frequencyHz), mode: mode))
    }

    public func resetPassband() {
        if followRigWidth { followRigWidth = false }
        setPassband(KiwiPassband(defaultFor: mode))
        keepPassbandVisible()
    }

    /// The Follow width toggle.
    public func setFollowRigWidth(_ on: Bool) {
        guard on != followRigWidth else { return }
        followRigWidth = on
        if on, let rigTarget {
            applyRigWidth(rigTarget)
        } else if !on {
            restoreSavedPassband()
        }
    }

    private var isFollowingRigWidth: Bool { followRig && followRigWidth }

    /// MAIN's filter as a passband, if it's being followed and applies to
    /// `mode`.
    private func rigBand(for target: RigTarget?, mode: KiwiSDRMode) -> KiwiPassband? {
        guard isFollowingRigWidth, let target, KiwiSDRMode(rigMode: target.mode) == mode else { return nil }
        return target.filter
    }

    private func applyRigWidth(_ target: RigTarget) {
        guard let band = rigBand(for: target, mode: mode), band != passband else { return }
        logger.debug("rig link: passband \(band.low)…\(band.high) from the rig")
        passband = band
        retune()
        keepPassbandVisible()
    }

    /// Following stopped: the mode's own passband again.
    private func restoreSavedPassband() {
        let saved = Self.savedPassband(for: mode)
        guard saved != passband else { return }
        passband = saved
        retune()
        keepPassbandVisible()
    }

    private func setPassband(_ newPassband: KiwiPassband) {
        guard newPassband != passband else { return }
        passband = newPassband
        SettingsStore.defaults.set([newPassband.low, newPassband.high], forKey: Keys.passband(mode))
        retune()
    }

    private static func savedPassband(for mode: KiwiSDRMode) -> KiwiPassband {
        guard let saved = SettingsStore.defaults.array(forKey: Keys.passband(mode)) as? [Int], saved.count == 2
        else { return KiwiPassband(defaultFor: mode) }
        let band = KiwiPassband(low: saved[0], high: saved[1])
        return band.isValid(for: mode) ? band : KiwiPassband(defaultFor: mode)
    }

    public func toggleMuted() {
        isMuted.toggle()
        SettingsStore.defaults.set(isMuted, forKey: Keys.muted)
        applyVolume()
    }

    /// Mute is volume 0, so the player keeps its buffer and unmuting is
    /// immediate. Mute on TX and `playsAudio == false` work the same way,
    /// without touching `isMuted`.
    private var playbackVolume: Float {
        Self.effectivePlaybackVolume(playsAudio: playsAudio, isMuted: isMuted,
                                     muteOnTransmit: muteOnTransmit, isTransmitting: isTransmitting,
                                     volume: volume)
    }

    nonisolated static func effectivePlaybackVolume(playsAudio: Bool, isMuted: Bool,
                                                muteOnTransmit: Bool, isTransmitting: Bool,
                                                volume: Double) -> Float {
        !playsAudio || isMuted || (muteOnTransmit && isTransmitting) ? 0 : Float(volume)
    }

    private func applyVolume() {
        playout?.setVolume(playbackVolume)
        updateMainAudio()
    }

    /// While the Kiwi is audible (connected, `playsAudio` on, and —
    /// unless `holdMainWhileMuted` — not muted here), the rig's Main
    /// Mac playback is muted, and given back once it isn't.
    private func updateMainAudio() {
        guard let rigHost else { return }
        let connected = if case .connected = state { true } else { false }
        let audible = Self.shouldHoldRigAudio(connected: connected, playsAudio: playsAudio,
                                              isMuted: isMuted, holdMainWhileMuted: holdMainWhileMuted)
        rigHost.setSDRAudible(audible, source: audibleSource, side: followedSide ?? .main)
    }

    nonisolated static func shouldHoldRigAudio(connected: Bool, playsAudio: Bool,
                                            isMuted: Bool, holdMainWhileMuted: Bool) -> Bool {
        connected && playsAudio && (holdMainWhileMuted || !isMuted)
    }

    // MARK: - Recording

    /// Whether this app records (a writer factory was given).
    public var canRecord: Bool { makeRecordingWriter != nil }

    /// Record while connected; Stop saves the file.
    public func toggleRecording() {
        if isRecording {
            stopRecording()
        } else {
            guard canRecord, case .connected = state else { return }
            isRecording = true
            recordingNote = nil
            beginFile()
        }
    }

    private var splitTuning: KiwiRecordingSplit.Tuning {
        KiwiRecordingSplit.Tuning(frequencyHz: frequencyHz, mode: mode)
    }

    private func beginFile() {
        recordingSplit = KiwiRecordingSplit(fileTuning: splitTuning)
        let date = Date()
        recorder = makeRecordingWriter?(frequencyHz, mode, date, isRTL)
        segmentStartedAt = date
    }

    /// Closes the current file once everything handed over is written.
    private func finishFile() {
        guard let recorder else { return }
        self.recorder = nil
        Task { [weak self] in
            let url = await recorder.finish()
            guard let self else { return }
            if let url {
                logger.notice("saved \(url.lastPathComponent, privacy: .public)")
                recordingNote = String(localized: "localSDR.recording.saved \(url.deletingPathExtension().lastPathComponent)", bundle: .module)
            }
        }
    }

    private func stopRecording() {
        guard isRecording else { return }
        finishFile()
        isRecording = false
        segmentStartedAt = nil
        recordingSplit = nil
        splitCheck?.cancel()
        splitCheck = nil
    }

    /// After every tune, and again when a pending split has had time to
    /// settle: starts a new file once a retune has held.
    private func checkRecordingSplit() {
        guard isRecording, var split = recordingSplit else { return }
        splitCheck?.cancel()
        splitCheck = nil
        if let tuning = split.update(tuning: splitTuning, now: Self.now) {
            logger.notice("recording: retuned to \(tuning.frequencyHz) Hz \(tuning.mode.label, privacy: .public), new file")
            finishFile()
            beginFile()
            return
        }
        recordingSplit = split
        guard let next = split.nextCheck else { return }
        splitCheck = Task { [weak self] in
            try? await Task.sleep(for: .seconds(max(0, next - Self.now) + 0.02))
            guard !Task.isCancelled, let self else { return }
            splitCheck = nil
            checkRecordingSplit()
        }
    }

    /// The Kiwi's audio stopped (Disconnect, a dropped connection, the
    /// window closing): the recording is saved and the decoders told.
    private func endAudioSession() {
        stopRecording()
        audioSampleRate = nil
        audioTap?.sessionEnded()
    }

    // MARK: - Rig link

    private static var now: TimeInterval { ProcessInfo.processInfo.systemUptime }

    private func stopRigLink() {
        rigCancellables.removeAll()
        if isFollowingRigWidth { restoreSavedPassband() }
        rigTarget = nil
        isTransmitting = false
        cancelRigSend()
        pendingExpiry?.cancel()
        pendingExpiry = nil
        link.reset()
        rigLinkNote = nil
        applyVolume()
    }

    private func subscribeToRig() {
        rigCancellables.removeAll()
        guard let rigHost else { return }
        let rigState = rigHost.sdrRigStatePublisher
        rigState
            .debounce(for: .milliseconds(400), scheduler: RunLoop.main)
            .sink { [weak self] state in
                MainActor.assumeIsolated { self?.rigChanged(state) }
            }
            .store(in: &rigCancellables)
        // Not debounced: the playback should go quiet as soon as the rig is
        // seen transmitting.
        rigState
            .transmitHeld()
            .sink { [weak self] ptt in
                guard let self, isTransmitting != ptt else { return }
                isTransmitting = ptt
                applyVolume()
            }
            .store(in: &rigCancellables)
    }

    /// The followed receiver's target in `state` (updating `followedSide`
    /// and the rig-audio mute when the side changes), nil when SUB was
    /// picked and isn't receiving.
    private func target(for state: RigState) -> RigTarget? {
        let side = followSide.resolved(for: state, range: minFrequencyHz...maxFrequencyHz)
        if side != followedSide {
            followedSide = side
            link.reset()
            applyVolume()
        }
        return side.map { RigTarget(state, side: $0) }
    }

    /// A (debounced) rig change, or a new follow side: follow it if what's
    /// followed changed.
    private func rigChanged(_ state: RigState) {
        guard let target = target(for: state) else {
            rigTarget = nil
            // Only when the rig says so: before its first read SUB just
            // has no frequency yet.
            if followRig, isConnected, state.singleReceive == true || state.splitEnabled == true {
                rigLinkNote = String(localized: "localSDR.rigLink.subNotReceiving", bundle: .module)
            } else if rigLinkNote != nil {
                rigLinkNote = nil
            }
            return
        }
        guard target != rigTarget else { return }
        rigTarget = target
        follow(target)
    }

    private func follow(_ target: RigTarget) {
        guard followRig, isConnected else { return }
        // The link works in the Kiwi's frequencies; the offset is applied
        // where it meets the rig (here, `rigSnapshot`, `sendQueuedRigTune`).
        let rigAsKiwi = target.frequencyHz > 0 ? target.frequencyHz - rigOffsetHz : 0
        switch link.follow(rigFrequencyHz: rigAsKiwi, rigMode: target.mode, kiwiFrequencyHz: frequencyHz,
                           kiwiMode: mode, minFrequencyHz: minFrequencyHz, maxFrequencyHz: maxFrequencyHz,
                           now: Self.now) {
        case let .tune(hz, kiwiMode):
            logger.debug("rig link: follow → Kiwi \(hz) Hz \(kiwiMode?.label ?? "-", privacy: .public)")
            if rigLinkNote != nil { rigLinkNote = nil }
            applyTuning(frequencyHz: hz, mode: kiwiMode)
            applyRigWidth(target)
        case .alreadyThere:
            if rigLinkNote != nil { rigLinkNote = nil }
            applyRigWidth(target)
        case .outOfRange(let hz):
            if isRTL {
                rigLinkNote = String(localized: "localSDR.rigLink.outOfTuningRange \(FrequencyFormat.mhz(hz, fractionDigits: 3)) \(FrequencyFormat.mhz(minFrequencyHz, fractionDigits: 0)) \(FrequencyFormat.mhz(maxFrequencyHz, fractionDigits: 0))", bundle: .module)
            } else {
                rigLinkNote = String(localized: "localSDR.rigLink.outOfRange \(FrequencyFormat.mhz(hz, fractionDigits: 3)) \(FrequencyFormat.mhz(maxFrequencyHz, fractionDigits: 0))", bundle: .module)
            }
        case .waitingForRig:
            logger.debug("rig link: ignored rig \(target.frequencyHz) Hz while it catches up")
        case .noRigFrequency:
            break
        }
    }

    private var rigSnapshot: KiwiRigSnapshot? {
        guard let rigHost else { return nil }
        let rig = rigHost.sdrRigState
        let side = followedSide ?? .main
        let hz = rig.receiverFrequencyHz(side)
        return KiwiRigSnapshot(connected: rigHost.sdrRigConnected, transmitting: rig.ptt,
                               memoryMode: rig.receiverInMemoryMode(side),
                               frequencyHz: hz > 0 ? hz - rigOffsetHz : 0,
                               mode: rig.receiverMode(side))
    }

    /// A tune made in the window: to the rig too, if Tune rig is on.
    private func windowTuned() {
        guard tuneRig, isConnected, followedSide != nil, let rig = rigSnapshot else { return }
        switch link.windowTuned(kiwiFrequencyHz: frequencyHz, kiwiMode: mode, rig: rig, now: Self.now) {
        case let .send(hz, rigMode):
            if let hz { queuedRigFrequency = hz }
            if let rigMode { queuedRigMode = rigMode }
            scheduleRigSend()
            schedulePendingExpiry()
        case .refused(let refusal):
            noteRefusal(refusal)
        case .nothing:
            break
        }
    }

    /// A new offset between the rig and the Kiwi. With Tune rig on and the
    /// session open, the rig moves to the Kiwi's dial + the new offset (the
    /// Kiwi stays); otherwise only the offset changes, and Follow applies it
    /// from the next rig change.
    public func setRigOffset(_ hz: Int) {
        guard hz != rigOffsetHz else { return }
        rigOffsetHz = hz
        link.reset()
        windowTuned()
    }

    private func noteRefusal(_ refusal: KiwiRigLink.Refusal) {
        let time = Date().formatted(date: .omitted, time: .standard)
        let reason = switch refusal {
        case .rigDisconnected: String(localized: "localSDR.rigLink.refused.disconnected", bundle: .module)
        case .noRigFrequency: String(localized: "localSDR.rigLink.refused.noFrequency", bundle: .module)
        case .transmitting: String(localized: "localSDR.rigLink.refused.transmitting", bundle: .module)
        case .memoryMode: String(localized: "localSDR.rigLink.refused.memory", bundle: .module)
        }
        rigLinkNote = String(localized: "localSDR.rigLink.refused \(reason) \(time)", bundle: .module)
    }

    /// At most one rig tune every 100 ms, the last always going out.
    private func scheduleRigSend() {
        let elapsed = ContinuousClock.now - lastRigSend
        if elapsed >= Self.rigSendInterval {
            trailingRigSend?.cancel()
            trailingRigSend = nil
            sendQueuedRigTune()
        } else if trailingRigSend == nil {
            trailingRigSend = Task { [weak self] in
                try? await Task.sleep(for: Self.rigSendInterval - elapsed)
                guard !Task.isCancelled, let self else { return }
                trailingRigSend = nil
                sendQueuedRigTune()
            }
        }
    }

    private func sendQueuedRigTune() {
        let hz = queuedRigFrequency, rigMode = queuedRigMode
        queuedRigFrequency = nil
        queuedRigMode = nil
        guard hz != nil || rigMode != nil, let rigHost, let rig = rigSnapshot else { return }
        // The rig may have started transmitting (etc.) since the tune.
        if let refusal = KiwiRigLink.refusal(for: rig) {
            link.reset()
            noteRefusal(refusal)
            return
        }
        lastRigSend = .now
        logger.debug("rig link: Kiwi → rig \(hz ?? 0) Hz \(rigMode?.rawValue ?? "-", privacy: .public)")
        if rigLinkNote != nil { rigLinkNote = nil }
        guard let side = followedSide else { return }
        if let hz {
            rigHost.sdrSend(side == .main ? .setFrequency(hz: hz + rigOffsetHz)
                                          : .setSecondaryFrequency(hz: hz + rigOffsetHz))
        }
        if let rigMode { rigHost.sdrSend(side == .main ? .setMode(rigMode) : .setSecondaryMode(rigMode)) }
    }

    private func cancelRigSend() {
        trailingRigSend?.cancel()
        trailingRigSend = nil
        queuedRigFrequency = nil
        queuedRigMode = nil
    }

    /// If the rig never shows the window's tune (rejected, link lost),
    /// follow its actual state again once the grace period is over.
    private func schedulePendingExpiry() {
        pendingExpiry?.cancel()
        pendingExpiry = Task { [weak self] in
            try? await Task.sleep(for: .seconds(KiwiRigLink.rigTuneGrace + 0.1))
            guard !Task.isCancelled, let self else { return }
            pendingExpiry = nil
            if link.expirePending(now: Self.now), let rigTarget { follow(rigTarget) }
        }
    }

    public var connectedHostPort: String { connectedHost }

    // MARK: - Waterfall

    /// The demodulated passband in absolute Hz.
    public var passbandHz: (low: Double, high: Double) {
        let tuning = currentTuning
        let carrier = Double(tuning.carrierHz)
        return (carrier + Double(tuning.lowCut), carrier + Double(tuning.highCut))
    }

    private var passbandCentreHz: Double {
        let band = passbandHz
        return (band.low + band.high) / 2
    }

    public var canZoomIn: Bool { (waterfallView?.zoom ?? Int.max) < waterfall.geometry.zoomMax }
    public var canZoomOut: Bool { (waterfallView?.zoom ?? 0) > waterfall.geometry.zoomMin }

    private func startWaterfall() {
        stopWaterfall()
        let client: any SDRWaterfallStream = rtlSession?.makeWaterfall()
            ?? KiwiWaterfallClient(hostPort: connectedHost, password: passwordInUse, identUser: identUserInUse,
                                   timestamp: sessionTimestamp, logSubsystem: logSubsystem)
        waterfallClient = client
        waterfallState = .connecting
        waterfall.reset()
        waterfallTask = Task { [weak self] in
            await client.start()
            for await event in client.events {
                guard let self, self.waterfallClient === client else { return }
                self.handle(event)
            }
        }
    }

    /// Asks the Kiwi for the DX labels in a range (nothing for an RTL-SDR).
    func requestDXLabels(lowHz: Double, highHz: Double, zoom: Int, width: Int) {
        guard let client = waterfallClient as? KiwiWaterfallClient, dxLabels.isEnabled else { return }
        let database = dxLabels.database
        Task { await client.requestDXLabels(database: database, lowHz: lowHz, highHz: highHz,
                                            zoom: zoom, width: width) }
    }

    private func stopWaterfall() {
        dxLabels.setAvailable(false)
        if let waterfallClient {
            Task { await waterfallClient.stop() }
        }
        waterfallClient = nil
        waterfallTask?.cancel()
        waterfallTask = nil
        trailingViewSend?.cancel()
        trailingViewSend = nil
        waterfallView = nil
        waterfallState = .off
        waterfall.reset()
    }

    private func handle(_ event: KiwiWaterfallClient.Event) {
        switch event {
        case .ready(let geometry, let cal):
            logger.notice("waterfall running")
            waterfall.configure(geometry: geometry, cal: cal)
            waterfallState = .running
            dxLabels.setAvailable(!isRTL)
            let zoom = geometry.clampZoom(preferredZoom)
            requestView(WaterfallView(start: geometry.start(centredOn: passbandCentreHz, zoom: zoom), zoom: zoom))
        case .row(let row):
            // The waterfall holds still while the rig transmits; the
            // spectrum scope carries on.
            waterfall.add(row, holdsHistory: isTransmitting && TransmitHold.pausesWaterfall
                && rigHost?.sdrRigConnected == true)
        case .dxLabels(let payload):
            dxLabels.receive(payload)
        case .dxStale:
            dxLabels.markStale()
        case .closed(let error):
            // The audio carries on: only the waterfall stopped.
            waterfallClient = nil
            waterfallView = nil
            dxLabels.setAvailable(false)
            trailingViewSend?.cancel()
            trailingViewSend = nil
            waterfallState = error.map(WaterfallState.failed) ?? .off
        }
    }

    /// Pans only when the passband is near or past an edge of the span.
    private func keepPassbandVisible() {
        guard let view = waterfallView else { return }
        let band = passbandHz
        if let start = waterfall.geometry.startKeeping(lowHz: band.low, highHz: band.high,
                                                       start: view.start, zoom: view.zoom) {
            requestView(WaterfallView(start: start, zoom: view.zoom))
        }
    }

    /// Zooms one step, centred on the passband (the Kiwi page's rule),
    /// or on the middle of the span when the passband is out of view.
    public func zoom(by delta: Int) {
        guard let view = waterfallView else { return }
        let geometry = waterfall.geometry
        let zoom = geometry.clampZoom(view.zoom + delta)
        guard zoom != view.zoom else { return }
        let band = passbandHz
        let visible = geometry.startKeeping(lowHz: band.low, highHz: band.high, start: view.start,
                                            zoom: view.zoom, marginFraction: 0) == nil
        let centre = visible
            ? passbandCentreHz
            : geometry.hz(column: Double(geometry.fftSize) / 2, start: view.start, zoom: view.zoom)
        preferredZoom = zoom
        SettingsStore.defaults.set(zoom, forKey: Keys.waterfallZoom)
        requestView(WaterfallView(start: geometry.start(centredOn: centre, zoom: zoom), zoom: zoom))
    }

    /// A drag: the new left edge (clamped to the band and a whole bin).
    public func pan(toStart start: Int) {
        guard let view = waterfallView else { return }
        let clamped = waterfall.geometry.clampStart(start, zoom: view.zoom)
        guard clamped != view.start else { return }
        requestView(WaterfallView(start: clamped, zoom: view.zoom))
    }

    /// Publishes the view at once and sends it at most every 60 ms (a
    /// drag asks for one per mouse event), the last one always going out.
    private func requestView(_ view: WaterfallView) {
        waterfallView = view
        guard waterfallClient != nil else { return }
        let interval = Duration.milliseconds(60)
        let elapsed = ContinuousClock.now - lastViewSend
        if elapsed >= interval {
            trailingViewSend?.cancel()
            trailingViewSend = nil
            sendView()
        } else if trailingViewSend == nil {
            trailingViewSend = Task { [weak self] in
                try? await Task.sleep(for: interval - elapsed)
                guard !Task.isCancelled, let self else { return }
                self.trailingViewSend = nil
                self.sendView()
            }
        }
    }

    private func sendView() {
        guard let client = waterfallClient, let view = waterfallView else { return }
        lastViewSend = .now
        Task { await client.setView(zoom: view.zoom, start: view.start) }
    }
}

extension KiwiSDRMode {
    /// The waterfall's click snap and scroll step.
    public var waterfallStepHz: Int {
        switch self {
        case .cw: 10
        case .usb, .lsb: 100
        case .am: 1_000
        case .fm: 5_000
        case .wfm: 100_000
        }
    }
}

/// The S-meter, ~10 updates a second while connected — observed only by
/// the meter view.
@MainActor
public final class LocalSDRMeterStore: ObservableObject {
    @Published public private(set) var dBm: Double?
    @Published public private(set) var overload = false

    public init() {}

    public func update(dBm: Double, overload: Bool) {
        self.dBm = dBm
        if self.overload != overload { self.overload = overload }
    }

    public func reset() {
        dBm = nil
        overload = false
    }
}


// MARK: - What the model talks to

/// Which SDR is audible (`SDRRigHost.setSDRAudible`): each is its own
/// holder of MAIN's mute, as on the Mac (`HubService.MainAudioOverride`).
public enum SDRAudioSource: Hashable, Sendable {
    case localSDR
    case webSDR
    /// The iPad's FreeDV window while it plays decoded speech.
    case freeDV
}

/// The rig side of MyKiwiSDR and the WebSDR page: Follow, Tune rig, Mute on
/// TX and the rig's own Main audio while the SDR is audible.
@MainActor
public protocol SDRRigHost: AnyObject {
    var sdrRigState: RigState { get }
    /// Every rig state change (the model removes duplicates and debounces).
    var sdrRigStatePublisher: AnyPublisher<RigState, Never> { get }
    /// The rig answers (Tune rig is refused otherwise).
    var sdrRigConnected: Bool { get }
    func sdrSend(_ command: RigCommand)
    /// `source` is (or no longer is) audible: mute (or give back) the rig's
    /// Main playback while any source is.
    /// `side`: the receiver the SDR follows, whose playback is muted.
    func setSDRAudible(_ audible: Bool, source: SDRAudioSource, side: FilterSide)
}

/// Where decoders take the Kiwi's audio from (the Mac's
/// `LocalSDRAudioSource`). Every frame goes here before the volume/mute.
@MainActor
public protocol LocalSDRAudioTap: AnyObject {
    /// Whether anything listens; frames are delivered only then.
    var isWanted: Bool { get }
    /// `hostPort`: the Kiwi connected to (the operator's own or another).
    func sessionStarted(sampleRate: Double, mode: KiwiSDRMode, frequencyHz: Int, hostPort: String)
    func frequencyChanged(_ hz: Int)
    func modeChanged(_ kiwiMode: KiwiSDRMode)
    func sessionEnded()
    func deliver(_ pcm: [Int16])
}

/// One recording file (the Mac's `SDRAudioFileWriter`).
public protocol LocalSDRRecordingWriter: AnyObject, Sendable {
    func append(pcm: Data, sampleRate: Double)
    /// Closes the file once everything handed over is written.
    func finish() async -> URL?
}

/// Makes the next file for a recording at this tuning, started at `date`;
/// `isRTL`: from an RTL-SDR, not a Kiwi.
public typealias LocalSDRRecordingWriterFactory =
    @MainActor (_ frequencyHz: Int, _ mode: KiwiSDRMode, _ date: Date, _ isRTL: Bool) -> LocalSDRRecordingWriter?

extension KiwiSDRError {
    /// For the status line and the waterfall's placeholder.
    public var localizedMessage: String {
        switch self {
        case .invalidHost: String(localized: "localSDR.error.invalidHost", bundle: .module)
        case .badPassword: String(localized: "localSDR.error.badPassword", bundle: .module)
        case .busy: String(localized: "localSDR.error.busy", bundle: .module)
        case .down: String(localized: "localSDR.error.down", bundle: .module)
        case .redirect(let target): String(localized: "localSDR.error.redirect \(target)", bundle: .module)
        case .refused(let code): String(localized: "localSDR.error.refused \(code)", bundle: .module)
        case .unreachable(let reason): String(localized: "localSDR.error.unreachable \(reason)", bundle: .module)
        case .noResponse: String(localized: "localSDR.error.noResponse", bundle: .module)
        }
    }
}
