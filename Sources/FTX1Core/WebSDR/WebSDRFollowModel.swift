import Combine
import Foundation
import SwiftUI  // IndexSet-based move for the Manage Favorites list

/// Persisted settings for the WebSDR window, `UserDefaults`-backed like
/// `APRSSettings`/`WPSDSettings`. One current host (picked from the
/// directory or Favorites, or typed), plus the Favorites list itself.
public enum WebSDRSettings {
    public static let hostPortKey = "webSDR.hostPort"
    public static let followRigKey = "webSDR.followRig"
    public static let tuneRigKey = "webSDR.tuneRig"
    public static let mutedKey = "webSDR.muted"
    public static let muteOnTransmitKey = "webSDR.muteOnTransmit"
    /// The receive ranges of the station last picked from the directory,
    /// as "lo-hi,lo-hi" (the listing's own format), plus the host they
    /// belong to — only applied while `hostPort` still equals that host.
    public static let stationBandsKey = "webSDR.stationBands"
    public static let stationBandsHostKey = "webSDR.stationBandsHost"
    /// The station last picked from the directory or Favorites, as a JSON
    /// `WebSDRFavorite` (host, name, location, ranges). Replaces the two
    /// keys above, which are only read once to migrate.
    public static let pickedStationKey = "webSDR.pickedStation"
    /// JSON `[WebSDRFavorite]`, in the user's order.
    public static let favoritesKey = "webSDR.favorites"
    /// A KiwiSDR station opens in the native view (`LocalSDRModel`: our own
    /// audio, waterfall, band bar, spots, passband) rather than its web
    /// page. On by default.
    public static let nativeKiwiKey = "webSDR.nativeKiwi"
}

/// Drives the WebSDR window: follows the rig's Main VFO frequency/mode and
/// publishes the page `KiwiWebView` should show — a KiwiSDR, a classic
/// WebSDR or an OpenWebRX (`SDRPlatform`). A Kiwi is retuned by loading a
/// new `?f=` URL; the other two are loaded once per connection and then
/// retuned in place through the page's own functions (`retuneInPlace`),
/// with no reload or reconnect.
///
/// Subscribes to `hub.$rigState` — the same value every
/// `server.broadcast(rigState)` call sends to WebSocket clients — rather
/// than adding a second poll. `$rigState` fires on every individual field
/// write (the fast tier sets `frequencyHz` and `mode` separately, so a
/// transient new-frequency/old-mode pair is possible); `removeDuplicates` +
/// the 400 ms debounce absorb that as well as VFO-knob spinning. Kept as
/// its own `ObservableObject` so nothing here re-renders `ContentView`.
///
/// The other direction, click-to-tune (Kiwi → rig, "Tune rig"): while
/// connected, the Kiwi page's own tuning globals are read ~4×/s
/// (`SDRPageBridge.readTuning`); a change the user makes in the page —
/// clicking the waterfall, typing a frequency, a mode button — is sent to
/// the rig once it has held still for one poll. The rig's echo of that
/// change must not reload the Kiwi: `evaluate` skips the reload while the
/// Kiwi is already where the rig is, and holds off while the rig hasn't
/// caught up yet (`pendingRigTune`), since a poll cycle can still report
/// the old frequency after the set went out.
///
/// v1.1 seam, deliberately not built: following Sub (`secondaryFrequencyHz`/`secondaryMode`).
@MainActor
public final class WebSDRFollowModel: ObservableObject {
    private struct FollowTarget: Equatable {
        let frequencyHz: Int
        let mode: RigMode
    }

    /// Committed host (the text field commits on Return, not per keystroke,
    /// so a half-typed host never triggers a load). Setting it doesn't load
    /// anything by itself — `connect()` does.
    @Published public var hostPort: String {
        didSet {
            SettingsStore.defaults.set(hostPort, forKey: WebSDRSettings.hostPortKey)
        }
    }

    /// The station last picked from the directory or Favorites. Its ranges
    /// drive the retune range check while its host is the current one (else
    /// KiwiSDR's 0–30 MHz), and its name/location/ranges are what a star
    /// press saves for that host.
    private var pickedStation: WebSDRFavorite? {
        didSet {
            let data = pickedStation.flatMap { try? JSONEncoder().encode($0) }
            SettingsStore.defaults.set(data, forKey: WebSDRSettings.pickedStationKey)
        }
    }

    /// `pickedStation`, while its host is still the current one.
    private var currentStation: WebSDRFavorite? {
        guard let pickedStation, pickedStation.id == WebSDRFavorite.key(hostPort) else { return nil }
        return pickedStation
    }

    /// The current host's platform. A host with no known platform (typed by
    /// hand, not yet loaded) is treated as a Kiwi; `pageDidLoad` records
    /// what the page turns out to be.
    public var currentPlatform: SDRPlatform {
        currentStation?.platform ?? .kiwiSDR
    }

    /// The range check for retunes: the station's own ranges when known,
    /// else KiwiSDR's 0–30 MHz for a Kiwi and no check for a WebSDR (its
    /// ranges are read from its page on the first connect).
    public var activeBands: [ClosedRange<Int>]? {
        if let bands = currentStation?.bandRanges { return bands }
        return currentPlatform == .kiwiSDR ? KiwiSDRURLBuilder.defaultBands : nil
    }

    /// Saved stations, in the user's order. Small (a handful of hosts), so
    /// `UserDefaults` rather than a file like the directory cache.
    @Published public private(set) var favorites: [WebSDRFavorite] {
        didSet {
            if let data = try? JSONEncoder().encode(favorites) {
                SettingsStore.defaults.set(data, forKey: WebSDRSettings.favoritesKey)
            }
        }
    }

    /// The rig frequency the window is following (after the debounce), for
    /// the directory's "covers rig frequency" filter. nil before the first
    /// rig value, or 0 while the rig isn't connected.
    @Published public private(set) var rigFrequencyHz: Int?

    /// Whether the window should hold a live receiver session. Starts false on
    /// every open (public Kiwis have few listener slots, so a session is
    /// only opened on an explicit Connect / Return), and `disconnect()` is
    /// also called when the window closes (`WebSDRFollowView.onDisappear`).
    @Published public private(set) var isConnected = false

    @Published public var followRig: Bool {
        didSet {
            SettingsStore.defaults.set(followRig, forKey: WebSDRSettings.followRigKey)
            evaluate()
        }
    }

    /// Click-to-tune: tuning in the page tunes the rig's Main VFO (and its
    /// mode, where the two map — see `SDRPlatform.rigMode`).
    /// Independent of `followRig`.
    @Published public var tuneRig: Bool {
        didSet { SettingsStore.defaults.set(tuneRig, forKey: WebSDRSettings.tuneRigKey) }
    }

    /// One page load for `KiwiWebView`. `id` distinguishes a deliberate
    /// reload of the same URL (Return in the host field, e.g. to retry after
    /// an error) from a repeat that should be ignored.
    public struct PageRequest: Equatable {
        let url: URL
        /// What the page is expected to be (corrected on load if wrong).
        let platform: SDRPlatform
        let id: Int
    }

    /// What `KiwiWebView` should be showing. Only changes when a genuinely
    /// different page is wanted — every change is a full page reload (Kiwi
    /// reconnect), so rig-driven repeats are filtered out here.
    @Published public private(set) var pageRequest: PageRequest?
    @Published public private(set) var status = ""

    // MARK: Mute

    /// The WebSDR window's Mute. While the Kiwi is audible — connected and
    /// not muted here — the rig's Main playback is muted so the two don't
    /// play over each other; muting here (or disconnecting) unmutes Main
    /// again (`HubService.setMainAudioOverride`, which only ever undoes a
    /// mute it made itself). Applied to the page live via `SDRPageBridge.
    /// setPageMuted` — and on every Kiwi load as the Kiwi's own `mute=1` URL
    /// parameter, so it survives the reload each retune causes; a WebSDR
    /// has no such parameter, so `pageDidLoad` asserts it instead.
    @Published public private(set) var isMuted: Bool {
        didSet { SettingsStore.defaults.set(isMuted, forKey: WebSDRSettings.mutedKey) }
    }
    private weak var rigHost: SDRRigHost?
    /// Where the Mac's decoders capture this page's audio
    /// (`WebSDRAudioSource`); the iPad has its own, never captured.
    private let audioRouting: WebSDRAudioRouting
    private var muteTask: Task<Void, Never>?

    /// Mutes the page while the rig transmits (`rigState.ptt`), so the
    /// operator doesn't hear their own signal come back from the receiver,
    /// delayed. Only the page is muted: `isMuted` (the user's Mute) and the
    /// rig's Main audio are left as they are, and the page comes back on
    /// its own after TX. Recordings are unaffected (taken before the page's
    /// mute, same as Mute).
    @Published public var muteOnTransmit: Bool {
        didSet {
            SettingsStore.defaults.set(muteOnTransmit, forKey: WebSDRSettings.muteOnTransmitKey)
            applyPageMute()
        }
    }
    private var isTransmitting = false
    private var pttCancellable: AnyCancellable?
    private var captureCancellable: AnyCancellable?

    /// Whether the WebSDR's audio should be silent: the user's Mute, or TX
    /// while Mute on Transmit is on.
    private var pageShouldBeMuted: Bool {
        isMuted || (muteOnTransmit && isTransmitting)
    }

    /// What the page's own mute actually is. While the CW window is decoding
    /// this window's audio, a muted page would leave it nothing to decode,
    /// so the page stays unmuted and the CW window's capture does the
    /// muting instead (`WebSDRAudioRouting`).
    private var pageMuteApplied: Bool {
        pageShouldBeMuted && !(audioRouting.captureActive)
    }

    public func toggleMuted() {
        isMuted.toggle()
        updateMainAudio()
        applyPageMute()
    }

    private func applyPageMute() {
        if audioRouting.muteRequested != pageShouldBeMuted {
            audioRouting.muteRequested = pageShouldBeMuted
        }
        guard pageRequest != nil else { return }
        muteTask?.cancel()
        let muted = pageMuteApplied
        muteTask = Task { [weak self] in await self?.pageBridge.setPageMuted(muted) }
    }

    private func updateMainAudio() {
        // The native session holds `.webSDR` itself (`LocalSDRModel`'s
        // `audibleSource`) while it runs.
        guard !isNativeSession else { return }
        rigHost?.setSDRAudible(isConnected && !isMuted, source: .webSDR, side: .main)
    }

    // MARK: Native Kiwi view (the MyKiwiSDR client, for any Kiwi)

    /// The native Kiwi client for KiwiSDR stations; nil = web pages only
    /// (the iPad's pane, which has MyKiwiSDR beside it for now). Its Follow,
    /// Tune rig, Mute on TX, Mute and Record are its own (the `localSDR.*`
    /// settings, shared with the MyKiwiSDR window); this model only picks
    /// the station and starts and ends the session.
    public let native: LocalSDRModel?

    /// The native view rather than the web page for a Kiwi (user choice,
    /// `WebSDRSettings.nativeKiwiKey`). Changing it while connected to a
    /// Kiwi reconnects the other way.
    @Published public var prefersNativeKiwi: Bool {
        didSet {
            guard prefersNativeKiwi != oldValue else { return }
            SettingsStore.defaults.set(prefersNativeKiwi, forKey: WebSDRSettings.nativeKiwiKey)
            if isConnected, isNativeSession != nativeApplies {
                disconnect()
                connect()
            }
        }
    }

    /// The current session is the native one (no page loaded).
    @Published public private(set) var isNativeSession = false

    /// The current host is known to be a KiwiSDR the native client can
    /// tune: a directory pick, a favorite or a page that turned out to be a
    /// Kiwi, or the operator's own (Settings → Devices) — and not one behind
    /// a converter (ranges above 30 MHz), which the native view's 0–30 MHz
    /// tuning can't follow; those keep the page.
    public var nativeAvailable: Bool {
        guard native != nil else { return false }
        if isRTLHost { return true }
        let key = WebSDRFavorite.key(hostPort)
        let known = currentStation ?? favorites.first { $0.id == key }
        let isKiwi = known?.platform == .kiwiSDR || LocalSDRModel.isSavedHost(hostPort)
        guard isKiwi else { return false }
        if let bands = known?.bandRanges, let top = bands.map(\.upperBound).max(),
           top > LocalSDRModel.frequencyRange.upperBound {
            return false
        }
        return true
    }

    private var nativeApplies: Bool { nativeAvailable && (prefersNativeKiwi || isRTLHost) }

    /// The host is an RTL-SDR on rtl_tcp ("rtl_tcp://…"): native only,
    /// there's no web page to show.
    public var isRTLHost: Bool { LocalSDRModel.isRTLHost(hostPort) }

    /// The current station's name (the directory's, a favorite's or the
    /// page title), else its host. The operator's own Kiwi is "MyKiwiSDR".
    public var stationName: String {
        if native != nil, LocalSDRModel.isSavedHost(hostPort) { return Self.ownKiwiName }
        if let ownRTL, LocalSDRModel.isSameHost(hostPort, ownRTL.hostPort) { return Self.ownRTLName }
        let key = WebSDRFavorite.key(hostPort)
        return (currentStation ?? favorites.first { $0.id == key })?.name ?? hostPort
    }

    /// A product name, the same in every language.
    public static let ownKiwiName = "MyKiwiSDR"
    public static let ownRTLName = "RTL-SDR"

    /// Settings → Devices' RTL-SDR as a favorite, pinned after the own
    /// Kiwi; nil without one (or without the native view).
    public var ownRTL: WebSDRFavorite? {
        guard native != nil else { return nil }
        let host = LocalSDRModel.savedRTLHostPort
        guard LocalSDRModel.isValidHost(host) else { return nil }
        return WebSDRFavorite(hostPort: host, name: Self.ownRTLName, platform: nil)
    }

    /// The operator's own Kiwi (Settings → Devices) as a favorite, pinned
    /// first in the Favorites menu; nil without one, or without the native
    /// view. Not stored, so it can't be removed or renamed — it changes with
    /// the setting (views showing it observe `LocalSDRModel.hostKey`).
    public var ownKiwi: WebSDRFavorite? {
        guard native != nil else { return nil }
        let host = LocalSDRModel.savedHostPort
        guard LocalSDRModel.isValidHost(host) else { return nil }
        return WebSDRFavorite(hostPort: host, name: Self.ownKiwiName, platform: .kiwiSDR)
    }

    /// The Favorites menu: the own Kiwi first, then the saved ones (a saved
    /// copy of the own Kiwi's address left out).
    public var menuFavorites: [WebSDRFavorite] {
        let pinned = [ownKiwi, ownRTL].compactMap { $0 }
        return pinned + favorites.filter { favorite in
            !pinned.contains { LocalSDRModel.isSameHost(favorite.hostPort, $0.hostPort) }
        }
    }

    /// The current host is the pinned own Kiwi (its star can't be toggled).
    public var isOwnKiwi: Bool {
        [ownKiwi, ownRTL].compactMap { $0 }.contains { LocalSDRModel.isSameHost(hostPort, $0.hostPort) }
    }

    private func startNativeSession() {
        guard let native else { return }
        // Hand MAIN's mute over: the native session sets `.webSDR` again
        // once its audio plays (unless muted there).
        rigHost?.setSDRAudible(false, source: .webSDR, side: .main)
        isConnected = true
        isNativeSession = true
        status = ""
        native.connect(hostPort: hostPort)
    }

    /// A page that turned out to be a Kiwi: unload it and open the native
    /// session instead (only when nothing is being recorded from the page).
    private func switchPageToNative() {
        stopTuningPoll()
        loadTask = nil
        loadedPlatform = nil
        pendingReload = nil
        pendingInPlace = nil
        lastIssuedURL = nil
        pageRequest = nil
        tunedTarget = nil
        startNativeSession()
    }

    // MARK: Recording (the page's own recorder — see SDRPageBridge)

    public let pageBridge = SDRPageBridge()

    /// The user's Record/Stop intent. Stays true across retunes: each
    /// retune saves the current file and starts a new one for the new
    /// frequency once the reloaded (Kiwi) or retuned (WebSDR) page's audio
    /// is running (user decision: one file per frequency, not paused
    /// following).
    @Published public private(set) var isRecording = false
    /// When the current file's recording actually began; nil while between
    /// files (saving, reloading, waiting for the Kiwi's audio).
    @Published public private(set) var segmentStartedAt: Date?
    /// Last save/failure note, shown at the right of the status line.
    @Published public private(set) var recordingNote: String?

    /// What the page on screen is tuned to — the saved file's label.
    /// nil for the bare host page (no `?f=`).
    private var tunedTarget: FollowTarget?
    private var startTask: Task<Void, Never>?
    /// A reload waiting for the current recording to finish saving; only
    /// the newest survives if the rig moves again meanwhile.
    private var pendingReload: (request: PageRequest, tuned: FollowTarget?)?
    private var reloadTask: Task<Void, Never>?

    private var latest: FollowTarget?
    private var lastIssuedURL: URL?
    private var lastTunedDescription: String?
    private var lastTunedAt = Date()
    private var cancellable: AnyCancellable?

    /// `rigHost`: Follow, Tune rig, Mute on TX and MAIN's mute (the Mac's
    /// `HubService`, the iPad's route). `recordingsDirectory` nil = no
    /// Record (the iPad).
    public init(rigHost: SDRRigHost, audioRouting: WebSDRAudioRouting? = nil,
                recordingsDirectory: URL? = nil, native: LocalSDRModel? = nil) {
        let defaults = SettingsStore.defaults
        self.native = native
        prefersNativeKiwi = defaults.object(forKey: WebSDRSettings.nativeKiwiKey) as? Bool ?? true
        hostPort = defaults.string(forKey: WebSDRSettings.hostPortKey) ?? ""
        followRig = defaults.object(forKey: WebSDRSettings.followRigKey) as? Bool ?? true
        tuneRig = defaults.object(forKey: WebSDRSettings.tuneRigKey) as? Bool ?? true
        isMuted = defaults.bool(forKey: WebSDRSettings.mutedKey)
        muteOnTransmit = defaults.object(forKey: WebSDRSettings.muteOnTransmitKey) as? Bool ?? true
        self.rigHost = rigHost
        self.audioRouting = audioRouting ?? WebSDRAudioRouting()
        pageBridge.recordingsDirectory = recordingsDirectory
        favorites = defaults.data(forKey: WebSDRSettings.favoritesKey)
            .flatMap { try? JSONDecoder().decode([WebSDRFavorite].self, from: $0) } ?? []
        if let data = defaults.data(forKey: WebSDRSettings.pickedStationKey) {
            pickedStation = try? JSONDecoder().decode(WebSDRFavorite.self, from: data)
        } else if let host = defaults.string(forKey: WebSDRSettings.stationBandsHostKey),
                  let raw = defaults.string(forKey: WebSDRSettings.stationBandsKey) {
            // Pre-favorites settings: only the host and its ranges were kept.
            // (`didSet` doesn't fire in init, so this isn't re-saved until
            // the next pick — harmless, it migrates again next launch.)
            pickedStation = WebSDRFavorite(hostPort: host, name: host,
                                           bands: KiwiSDRStation.parseBands(raw))
        }

        cancellable = rigHost.sdrRigStatePublisher
            .map { FollowTarget(frequencyHz: $0.frequencyHz, mode: $0.mode) }
            .removeDuplicates()
            .debounce(for: .milliseconds(400), scheduler: RunLoop.main)
            .sink { [weak self] target in
                guard let self else { return }
                latest = target
                rigFrequencyHz = target.frequencyHz
                // First value (~400 ms after open, since `$rigState` emits
                // its current value on subscribe): load *something* even if
                // there's nothing to tune to. Not done in `init` itself —
                // loading the bare host there and then the tuned URL 400 ms
                // later would open two Kiwi sessions back to back, and some
                // Kiwis reject a second connection from the same IP.
                evaluate(forceHostPage: isConnected && pageRequest == nil)
            }
        // Not debounced like the follow subscription above: the page should
        // go quiet as soon as the rig is seen transmitting.
        pttCancellable = rigHost.sdrRigStatePublisher
            .map(\.ptt)
            .removeDuplicates()
            .sink { [weak self] ptt in
                guard let self else { return }
                let wasMuted = pageShouldBeMuted
                isTransmitting = ptt
                if pageShouldBeMuted != wasMuted { applyPageMute() }
            }
        // The CW window starting or stopping its capture of this window's
        // audio moves the mute between the page and that capture.
        self.audioRouting.muteRequested = pageShouldBeMuted
        captureCancellable = self.audioRouting.$captureActive
            .removeDuplicates()
            .dropFirst()
            .sink { [weak self] _ in
                // `sink` runs before the property is set; apply after.
                DispatchQueue.main.async { self?.applyPageMute() }
            }
        pageBridge.onUnexpectedSave = { [weak self] url in
            self?.kiwiEndedRecording(savedTo: url)
        }
        evaluate()
    }

    /// Opens (or, if already connected, reloads) the receiver session. Before
    /// the first rig value has arrived (<400 ms after open), the load is
    /// left to the subscription above so it goes straight to the tuned URL.
    public func connect() {
        if nativeApplies {
            if isNativeSession { native?.connect(hostPort: hostPort) } else { startNativeSession() }
            return
        }
        // A typed host that isn't a known Kiwi, after a native session.
        if isNativeSession { disconnect() }
        isConnected = true
        updateMainAudio()
        lastIssuedURL = nil
        evaluate(forceHostPage: latest != nil)
    }

    /// Picks a station from the directory: fills the host and remembers the
    /// station's receive ranges, but does NOT connect — connecting is always
    /// a separate, explicit Connect. If a different Kiwi is currently
    /// connected, that session is ended (never switched to the new one
    /// automatically).
    public func select(_ station: KiwiSDRStation) {
        select(WebSDRFavorite(station: station))
    }

    /// Picks a favorite — same rules as a directory pick. A favorite with no
    /// saved ranges (added from a typed host) uses 0–30 MHz.
    public func select(_ favorite: WebSDRFavorite) {
        if isConnected, favorite.id != WebSDRFavorite.key(hostPort) { disconnect() }
        pickedStation = favorite
        hostPort = favorite.hostPort
        evaluate()
    }

    /// A station clicked in the Stations sheet's websdr.org tab. Reuses
    /// what's already known about that host (a favorite, or the current
    /// pick — its ranges and title are learned on the first connect) rather
    /// than starting over from the bare host.
    public func selectWebSDR(hostPort: String) {
        let key = WebSDRFavorite.key(hostPort)
        var station = favorites.first { $0.id == key }
            ?? (pickedStation?.id == key ? pickedStation : nil)
            ?? WebSDRFavorite(hostPort: hostPort, name: hostPort)
        station.platform = .webSDR
        select(station)
    }

    /// Records what the loaded page turned out to be (and, for a WebSDR, its
    /// ranges and title) on the current pick and on a matching favorite, so
    /// the next load uses the right URL form and range check. A name the
    /// user or the directory gave is kept; only a bare-host name is
    /// replaced by the page title.
    private func learnStation(platform: SDRPlatform, bands: [ClosedRange<Int>]?, title: String?) {
        let host = hostPort.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !host.isEmpty else { return }
        func learned(_ station: WebSDRFavorite) -> WebSDRFavorite {
            var station = station
            station.platform = platform
            if let bands { station.bands = WebSDRFavorite.encode(bands) }
            if let title, !title.isEmpty, station.name == station.hostPort { station.name = title }
            return station
        }
        let updated = learned(currentStation ?? WebSDRFavorite(hostPort: host, name: host))
        if updated != pickedStation { pickedStation = updated }
        if let index = favorites.firstIndex(where: { $0.id == updated.id }) {
            let favorite = learned(favorites[index])
            if favorite != favorites[index] { favorites[index] = favorite }
        }
    }

    // MARK: Favorites

    public func isFavorite(hostPort: String) -> Bool {
        let key = WebSDRFavorite.key(hostPort)
        return favorites.contains { $0.id == key }
    }

    /// The star next to the host field: saves the current host — with the
    /// picked station's name/location/ranges if that's where it came from,
    /// else the directory's entry for a typed host that happens to be listed
    /// (`directoryStations` is empty until the Stations sheet has loaded
    /// once; `fillInFavorites` catches up then) — or removes it if it's
    /// already a favorite.
    public func toggleFavoriteForCurrentHost(directoryStations: [KiwiSDRStation]) {
        let host = hostPort.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !host.isEmpty else { return }
        if isFavorite(hostPort: host) {
            removeFavorite(hostPort: host)
        } else {
            let key = WebSDRFavorite.key(host)
            let listed = directoryStations.first { WebSDRFavorite.key($0.hostPort) == key }
            favorites.append(listed.map(WebSDRFavorite.init(station:))
                             ?? currentStation
                             ?? WebSDRFavorite(hostPort: host, name: host))
        }
    }

    /// Gives favorites saved from a typed host (named after the host, no
    /// location/ranges) the directory's details once it's loaded. A name the
    /// user has changed is kept.
    public func fillInFavorites(from stations: [KiwiSDRStation]) {
        let byKey = Dictionary(stations.map { (WebSDRFavorite.key($0.hostPort), $0) },
                               uniquingKeysWith: { first, _ in first })
        var updated = favorites
        for i in updated.indices {
            guard let station = byKey[updated[i].id] else { continue }
            if updated[i].name == updated[i].hostPort { updated[i].name = station.name }
            if updated[i].location.isEmpty { updated[i].location = station.location }
            if updated[i].bands == nil || updated[i].bands == WebSDRFavorite.encode(KiwiSDRURLBuilder.defaultBands) {
                updated[i].bands = WebSDRFavorite.encode(station.bands)
            }
            if updated[i].platform == nil { updated[i].platform = .kiwiSDR }
        }
        if updated != favorites { favorites = updated }
    }

    /// The Stations sheet's star column.
    public func toggleFavorite(_ station: KiwiSDRStation) {
        if isFavorite(hostPort: station.hostPort) {
            removeFavorite(hostPort: station.hostPort)
        } else {
            favorites.append(WebSDRFavorite(station: station))
        }
    }

    public func removeFavorite(hostPort: String) {
        let key = WebSDRFavorite.key(hostPort)
        favorites.removeAll { $0.id == key }
    }

    public func moveFavorites(fromOffsets source: IndexSet, toOffset destination: Int) {
        favorites.move(fromOffsets: source, toOffset: destination)
    }

    /// Blank names fall back to the host rather than leaving an empty menu item.
    public func renameFavorite(id: WebSDRFavorite.ID, to name: String) {
        guard let index = favorites.firstIndex(where: { $0.id == id }) else { return }
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        favorites[index].name = trimmed.isEmpty ? favorites[index].hostPort : trimmed
        if pickedStation?.id == id { pickedStation?.name = favorites[index].name }
    }

    /// Ends the receiver session: `KiwiWebView` navigates to about:blank
    /// when `pageRequest` goes nil, which unloads the page and closes its
    /// WebSocket (freeing the listener slot).
    ///
    /// A recording in progress is saved first — unloading the page would
    /// throw it away — so the unload waits for that (≤5 s). The UI shows
    /// disconnected immediately.
    public func disconnect() {
        if isNativeSession {
            isNativeSession = false
            isConnected = false
            native?.disconnect()
            evaluate()
            return
        }
        isConnected = false
        updateMainAudio()
        muteTask?.cancel()
        pendingReload = nil
        pendingInPlace = nil
        lastIssuedURL = nil
        if isRecording {
            endRecording()
            Task { [weak self] in
                let url = await self?.pageBridge.stop()
                self?.noteSaved(url)
                self?.unloadIfStillDisconnected()
            }
        } else {
            unloadIfStillDisconnected()
        }
        evaluate()
    }

    private func unloadIfStillDisconnected() {
        guard !isConnected else { return }
        stopTuningPoll()
        loadTask?.cancel()
        loadTask = nil
        loadedPlatform = nil
        pageRequest = nil
        tunedTarget = nil
    }

    public func toggleRecording() {
        if isRecording {
            endRecording()
            Task { [weak self] in
                let url = await self?.pageBridge.stop()
                self?.noteSaved(url)
            }
        } else {
            guard isConnected, pageRequest != nil else { return }
            isRecording = true
            recordingNote = nil
            startSegment()
        }
    }

    /// The platform of the page on screen, once it has loaded and been
    /// checked (`SDRPageBridge.detectPlatform`); nil while none is, or one
    /// is still loading. Only a loaded WebSDR or OpenWebRX page is retuned
    /// in place.
    private var loadedPlatform: SDRPlatform?
    private var loadTask: Task<Void, Never>?

    /// `KiwiWebView` finished loading a receiver page: check what it is
    /// (a typed host was loaded as a Kiwi, which may be wrong) and record
    /// that, apply Mute to a WebSDR or OpenWebRX (neither has a URL
    /// parameter for it), and if a recording spans the reload (a retune),
    /// start the next file. A host that turned out not to be a Kiwi is then
    /// retuned in place to the rig, since the `?f=` it was loaded with means
    /// nothing to it — and an OpenWebRX always is, since it's loaded without
    /// a frequency (see `issue`) and may need a profile switch.
    public func pageDidLoad() {
        loadTask?.cancel()
        loadTask = Task { [weak self] in
            guard let self else { return }
            let expected = pageBridge.platform
            let detected = await pageBridge.detectPlatform()
            guard !Task.isCancelled, isConnected else { return }
            let platform = detected ?? expected
            loadedPlatform = platform
            if detected != nil {
                let bands = await pageBridge.readBands()
                let title = platform != .kiwiSDR ? await pageBridge.pageTitle() : nil
                guard !Task.isCancelled else { return }
                learnStation(platform: platform, bands: bands, title: title)
                if platform == .kiwiSDR, nativeApplies, !isRecording {
                    switchPageToNative()
                    return
                }
            }
            startTuningPoll()
            if platform != .kiwiSDR, pageMuteApplied { applyPageMute() }
            if isRecording, reloadTask == nil { startSegment() }
            if platform != expected || platform == .openWebRX {
                lastIssuedURL = nil
                evaluate()
            }
        }
    }

    // MARK: Click-to-tune (Kiwi → rig)

    private struct PageTuning: Equatable {
        let frequencyHz: Int
        let mode: String
    }

    /// Frequencies closer than this count as the same: `?f=` carries 10 Hz
    /// resolution, so a round trip through the rig can land that far off.
    private static let sameFrequencyToleranceHz = 10
    private static let tuningPollInterval = Duration.milliseconds(250)
    /// How long a rig tune sent from the Kiwi may take to show up in
    /// `rigState` before the rig's (still old) value is followed again.
    private static let rigTuneGrace: TimeInterval = 3

    /// What the current page is tuned to, per the last poll; nil before
    /// the page has settled on its first frequency, and cleared whenever a
    /// new page is requested.
    private var pageTuning: PageTuning?
    /// The tuning already acted on (or the page's initial tuning), so each
    /// change is sent to the rig once.
    private var handledPageTuning: PageTuning?
    private var tuningPollTask: Task<Void, Never>?
    /// A rig tune sent from the Kiwi that `rigState` hasn't shown yet.
    private var pendingRigTune: (frequencyHz: Int, mode: RigMode?, until: Date)?

    /// Starts on each finished page load (not on request) so a read can't
    /// come from the page being navigated away from.
    private func startTuningPoll() {
        stopTuningPoll()
        tuningPollTask = Task { [weak self] in
            while !Task.isCancelled {
                guard let self else { return }
                let reading = await pageBridge.readTuning()
                guard !Task.isCancelled else { return }
                if let reading { pageTuningRead(PageTuning(frequencyHz: reading.frequencyHz, mode: reading.mode)) }
                try? await Task.sleep(for: Self.tuningPollInterval)
            }
        }
    }

    private func stopTuningPoll() {
        tuningPollTask?.cancel()
        tuningPollTask = nil
        pageTuning = nil
        handledPageTuning = nil
    }

    private func pageTuningRead(_ reading: PageTuning) {
        // An in-place retune is moving the page (on an OpenWebRX, through a
        // profile switch that briefly lands on the profile's own start
        // frequency); none of that is the user tuning. The baseline is
        // reset once it's done.
        guard inPlaceTask == nil else { return }
        // The page's first settled tuning is where it was loaded to (the
        // rig's frequency, or the Kiwi's own last one for a bare host
        // page) — never something the user did, so never sent to the rig.
        guard pageTuning != nil else {
            pageTuning = reading
            handledPageTuning = reading
            return
        }
        // Wait for the tuning to hold still for a poll, so a drag or a
        // spun mouse wheel sends where it stopped, not every step on the way.
        guard reading == pageTuning else {
            pageTuning = reading
            return
        }
        guard reading != handledPageTuning else { return }
        handledPageTuning = reading
        tuneRigFromPage(reading)
    }

    private func tuneRigFromPage(_ reading: PageTuning) {
        guard tuneRig, let rigHost else { return }
        let rig = rigHost.sdrRigState
        let frequencyChanged = abs(reading.frequencyHz - rig.frequencyHz) > Self.sameFrequencyToleranceHz
        let newMode = pageBridge.platform.rigMode(forPageMode: reading.mode, current: rig.mode)
        guard frequencyChanged || newMode != nil else { return }

        let description = KiwiSDRURLBuilder.kHzString(reading.frequencyHz) + " kHz " + reading.mode.uppercased()
        guard rig.frequencyHz > 0 else {
            status = String(localized: "webSDRFollowModel.rigNotTunedTo \(description)", bundle: .module)
            return
        }
        guard !rig.ptt else {
            status = String(localized: "webSDRFollowModel.rigNotTunedToIts \(description)", bundle: .module)
            return
        }
        // The rig rejects a VFO frequency set while in Memory mode.
        guard rig.vfoMemoryMode != .memory else {
            status = String(localized: "webSDRFollowModel.rigNotTunedToX \(description)", bundle: .module)
            return
        }

        pendingRigTune = (reading.frequencyHz, newMode, Date().addingTimeInterval(Self.rigTuneGrace))
        if frequencyChanged { rigHost.sdrSend(.setFrequency(hz: reading.frequencyHz)) }
        if let newMode { rigHost.sdrSend(.setMode(newMode)) }
        lastTunedDescription = description
        let time = Date().formatted(date: .omitted, time: .standard)
        status = String(localized: "webSDRFollowModel.tunedRigFrom \(description) \(pageBridge.platform.displayName) \(time)", bundle: .module)
        // If the rig never shows the new tuning (rejected, disconnected),
        // follow its actual state again once the grace period is over.
        Task { [weak self] in
            try? await Task.sleep(for: .seconds(Self.rigTuneGrace + 0.1))
            guard let self, let pending = pendingRigTune, Date() >= pending.until else { return }
            pendingRigTune = nil
            evaluate()
        }
    }

    /// Whether the page on screen is already at `hz`/`token` (after
    /// click-to-tune, or the rig tuned to where the Kiwi was), so following
    /// the rig there needs no reload.
    private func pageAlreadyAt(_ hz: Int, modeToken token: String?) -> Bool {
        guard let pageTuning,
              abs(pageTuning.frequencyHz - hz) <= Self.sameFrequencyToleranceHz
        else { return false }
        // A page mode with no rig equivalent (Kiwi IQ/DRM) was picked in the
        // page on purpose; reloading to the rig's mode after every click
        // would keep undoing it.
        guard token != nil, let family = pageBridge.platform.modeFamily(ofPageMode: pageTuning.mode) else { return true }
        return family == token
    }

    private func startSegment() {
        startTask?.cancel()
        segmentStartedAt = nil
        let label = tunedTarget.map { RecordingNames.label(frequencyHz: $0.frequencyHz, mode: $0.mode) } ?? ""
        startTask = Task { [weak self] in
            guard let self else { return }
            let started = await pageBridge.start(fallbackLabel: label)
            guard !Task.isCancelled, isRecording else { return }
            if started {
                segmentStartedAt = Date()
            } else {
                endRecording()
                recordingNote = String(localized: "webSDRFollowModel.recordingDidntStartThe \(pageBridge.platform.displayName)", bundle: .module)
            }
        }
    }

    private func endRecording() {
        isRecording = false
        segmentStartedAt = nil
        startTask?.cancel()
        startTask = nil
    }

    private func noteSaved(_ url: URL?) {
        recordingNote = url.map { String(localized: "webSDRFollowModel.saved \($0.deletingPathExtension().lastPathComponent)", bundle: .module) }
            ?? recordingNote
    }

    /// The Kiwi stopped (and saved) on its own — its audio connection
    /// closed, e.g. a listening time limit. Not restarted automatically.
    private func kiwiEndedRecording(savedTo url: URL?) {
        guard isRecording, reloadTask == nil else { noteSaved(url); return }
        endRecording()
        recordingNote = url.map { String(localized: "webSDRFollowModel.recordingStoppedByKiwiSaved \($0.deletingPathExtension().lastPathComponent)", bundle: .module) }
            ?? String(localized: "webSDRFollowModel.recordingStoppedByKiwi", bundle: .module)
    }

    /// Called by `KiwiWebView` when a load fails outright (bad host, Kiwi
    /// down) so the status line says so instead of a stale "Tuned to".
    public func reportLoadFailure(_ message: String) {
        status = String(localized: "webSDRFollowModel.couldntLoad \(hostPort) \(message)", bundle: .module)
    }

    /// `forceHostPage`: on window open / host change, show the Kiwi even
    /// when there's nothing to tune to yet (rig out of range, not
    /// connected, or Follow off), so the user isn't staring at a blank view.
    /// Whether the window can connect to `hostPort`: a web address, or an
    /// RTL-SDR's `rtl_tcp://` one (native only).
    public static func isConnectable(_ hostPort: String) -> Bool {
        KiwiSDRURLBuilder.baseURL(from: hostPort) != nil || LocalSDRModel.isRTLHost(hostPort)
    }

    private func evaluate(forceHostPage: Bool = false) {
        if isRTLHost, !hostPort.isEmpty {
            // No page to build: an RTL-SDR is native only.
            status = isConnected ? ""
                : lastTunedDescription.map { String(localized: "webSDRFollowModel.disconnectedLastTuned \($0)", bundle: .module) }
                    ?? String(localized: "common.disconnected", bundle: .module)
            return
        }
        guard let base = KiwiSDRURLBuilder.baseURL(from: hostPort) else {
            status = hostPort.isEmpty
                ? String(localized: "webSDRFollowModel.enterAKiwiSDRWebSDR", bundle: .module)
                : String(localized: "webSDRFollowModel.isntAValidHost \(hostPort)", bundle: .module)
            return
        }

        guard isConnected else {
            status = lastTunedDescription.map { String(localized: "webSDRFollowModel.disconnectedLastTuned \($0)", bundle: .module) }
                ?? String(localized: "common.disconnected", bundle: .module)
            return
        }

        // The native client follows the rig itself (`LocalSDRModel`).
        guard !isNativeSession else {
            status = ""
            return
        }

        guard followRig else {
            if forceHostPage { issue(base) }
            status = lastTunedDescription.map { String(localized: "webSDRFollowModel.followOffLastTuned \($0)", bundle: .module) }
                ?? String(localized: "webSDRFollowModel.followOff", bundle: .module)
            return
        }

        guard let latest else {
            if forceHostPage { issue(base) }
            status = String(localized: "webSDRFollowModel.waitingForRigState", bundle: .module)
            return
        }

        switch currentPlatform.retune(hostPort: hostPort, frequencyHz: latest.frequencyHz, mode: latest.mode,
                                      bands: activeBands) {
        case let .tune(tuneURL, hz, token):
            // The rig hasn't caught up with a tune sent from the page yet:
            // following its old value would undo the user's click.
            if let pending = pendingRigTune {
                let caughtUp = abs(hz - pending.frequencyHz) <= Self.sameFrequencyToleranceHz
                    && (pending.mode == nil || latest.mode == pending.mode)
                guard caughtUp || Date() >= pending.until else { return }
                pendingRigTune = nil
            }
            let description = KiwiSDRURLBuilder.kHzString(hz) + " kHz " + (token?.uppercased() ?? "")
            lastTunedDescription = description.trimmingCharacters(in: .whitespaces)
            // Status is refreshed even when the URL is unchanged (e.g. back
            // in range at the same frequency), so it never goes stale.
            if !forceHostPage, tuneURL != lastIssuedURL, pageAlreadyAt(hz, modeToken: token) {
                lastIssuedURL = tuneURL
                tunedTarget = latest
                lastTunedAt = Date()
            } else if forceHostPage || tuneURL != lastIssuedURL {
                issue(tuneURL, tuned: latest,
                      inPlace: forceHostPage ? nil : InPlaceTuning(frequencyHz: hz, modeToken: token))
                lastTunedAt = Date()
            }
            let time = lastTunedAt.formatted(date: .omitted, time: .standard)
            status = token == nil
                ? String(localized: "webSDRFollowModel.tunedToAtModeUnchanged \(lastTunedDescription!) \(time) \(latest.mode.displayName) \(currentPlatform.displayName)", bundle: .module)
                : String(localized: "webSDRFollowModel.tunedToAt \(lastTunedDescription!) \(time)", bundle: .module)
        case let .outOfRange(hz, bands):
            if forceHostPage { issue(base) }
            let range = bands.map(KiwiSDRStation.describe).joined(separator: ", ")
            status = String(localized: "webSDRFollowModel.notRetunedOutOfRange \(FrequencyFormat.mhz(hz, fractionDigits: 3)) \(currentPlatform.displayName) \(range)", bundle: .module)
        case .noFrequency:
            if forceHostPage { issue(base) }
            status = String(localized: "webSDRFollowModel.notRetunedNoRig", bundle: .module)
        case .noHost, .invalidHost:
            break  // handled by the baseURL guard above
        }
    }

    /// Adds the Kiwi's own `mute=1` when muted here (or transmitting with
    /// Mute on Transmit on), so a reload comes up muted. Kept out of `lastIssuedURL`, which dedups on the tuning alone
    /// — toggling Mute must not trigger a reload.
    private func withMuteParameter(_ url: URL) -> URL {
        guard pageMuteApplied, currentPlatform == .kiwiSDR,
              var components = URLComponents(url: url, resolvingAgainstBaseURL: false) else { return url }
        components.queryItems = (components.queryItems ?? []) + [URLQueryItem(name: "mute", value: "1")]
        return components.url ?? url
    }

    /// Loads `newURL` — unless a recording is running on the current page,
    /// in which case that file is saved first (a reload would lose it) and
    /// the load follows; `pageDidLoad` then starts the next file.
    ///
    /// `inPlace`: the same tuning, used instead of a load when the page on
    /// screen is a loaded WebSDR or OpenWebRX.
    ///
    /// An OpenWebRX is always loaded without its `#freq=` hash: the page
    /// ignores a hash outside the profile the SDR happens to be on, and
    /// `KiwiWebView` cancels an OpenWebRX navigation that differs from the
    /// current URL only by its hash (see `isOpenWebRXHashUpdate` there), so
    /// a hash-only reload would never happen. `pageDidLoad` tunes it in
    /// place instead; a rig change while it's still loading is left to that
    /// too, rather than starting the load over.
    private func issue(_ newURL: URL, tuned: FollowTarget? = nil, inPlace: InPlaceTuning? = nil) {
        if let inPlace, let tuned, loadedPlatform?.retunesInPlace == true, pageRequest != nil, reloadTask == nil {
            retuneInPlace(newURL, tuning: inPlace, tuned: tuned)
            return
        }
        if inPlace != nil, currentPlatform == .openWebRX, pageRequest?.platform == .openWebRX, loadedPlatform == nil {
            lastIssuedURL = newURL
            tunedTarget = tuned
            return
        }
        stopTuningPoll()
        loadTask?.cancel()
        loadTask = nil
        loadedPlatform = nil
        pendingInPlace = nil
        lastIssuedURL = newURL
        var loadURL = withMuteParameter(newURL)
        if currentPlatform == .openWebRX, var components = URLComponents(url: loadURL, resolvingAgainstBaseURL: false) {
            components.fragment = nil
            loadURL = components.url ?? loadURL
        }
        let request = PageRequest(url: loadURL, platform: currentPlatform,
                                  id: (pendingReload?.request.id ?? pageRequest?.id ?? 0) + 1)
        guard isRecording, pageRequest != nil else {
            tunedTarget = tuned
            pageBridge.platform = request.platform
            pageRequest = request
            return
        }
        // The bridge keeps the old page's platform until the new page is
        // requested: the stop below is still the old page's recorder.
        pendingReload = (request, tuned)
        guard reloadTask == nil else { return }
        startTask?.cancel()
        segmentStartedAt = nil
        reloadTask = Task { [weak self] in
            let url = await self?.pageBridge.stop()
            guard let self else { return }
            noteSaved(url)
            reloadTask = nil
            guard isConnected, let next = pendingReload else { return }
            pendingReload = nil
            tunedTarget = next.tuned
            pageBridge.platform = next.request.platform
            pageRequest = next.request
        }
    }

    // MARK: In-place retune (WebSDR, OpenWebRX)

    private struct InPlaceTuning {
        let frequencyHz: Int
        let modeToken: String?
    }

    /// The newest in-place retune waiting its turn; only the newest survives
    /// if the rig moves again while a recording is being saved (or, on an
    /// OpenWebRX, a profile switch is under way).
    private var pendingInPlace: (tuning: InPlaceTuning, tuned: FollowTarget)?
    private var inPlaceTask: Task<Void, Never>?

    /// Retunes the loaded WebSDR or OpenWebRX page through its own
    /// functions (`SDRPageBridge.retuneInPlace`) — no reload. While
    /// recording, the current file is saved first and a new one started
    /// afterwards (one file per frequency, same as a Kiwi retune). The
    /// click-to-tune baseline is reset so the page reporting its new
    /// frequency isn't taken for the user tuning it.
    private func retuneInPlace(_ url: URL, tuning: InPlaceTuning, tuned: FollowTarget) {
        lastIssuedURL = url
        pendingInPlace = (tuning, tuned)
        guard inPlaceTask == nil else { return }
        inPlaceTask = Task { [weak self] in
            guard let self else { return }
            while let next = pendingInPlace {
                pendingInPlace = nil
                if isRecording {
                    startTask?.cancel()
                    segmentStartedAt = nil
                    noteSaved(await pageBridge.stop())
                }
                guard isConnected, loadedPlatform?.retunesInPlace == true else { break }
                pageTuning = nil
                handledPageTuning = nil
                let tuned = await pageBridge.retuneInPlace(frequencyHz: next.tuning.frequencyHz,
                                                           modeToken: next.tuning.modeToken)
                if !tuned, pendingInPlace == nil, isConnected {
                    let platform = pageBridge.platform.displayName
                    let kHz = KiwiSDRURLBuilder.kHzString(next.tuning.frequencyHz)
                    status = pageBridge.platform == .openWebRX
                        ? String(localized: "webSDRFollowModel.couldntRetuneProfile \(platform) \(kHz)", bundle: .module)
                        : String(localized: "webSDRFollowModel.couldntRetune \(platform) \(kHz)", bundle: .module)
                }
                tunedTarget = next.tuned
                pageTuning = nil
                handledPageTuning = nil
                if isRecording, pendingInPlace == nil { startSegment() }
            }
            inPlaceTask = nil
        }
    }
}
