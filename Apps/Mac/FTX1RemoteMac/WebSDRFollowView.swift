import FTX1Core
import SwiftUI

/// The Tools menu's "WebSDR" item opens this in its own window
/// (`websdr-follow`, declared in `FTX1RemoteMacApp`): an embedded KiwiSDR,
/// classic WebSDR or OpenWebRX that retunes to follow the rig. Mac-only — see `WebSDRFollowModel` for
/// how it follows rig state and what's deliberately left for v1.1.
struct WebSDRFollowView: View {
    @StateObject private var model: WebSDRFollowModel
    /// The text field's in-progress edit; committed to `model.hostPort` on
    /// Return so a half-typed host never triggers a load.
    @State private var hostDraft: String
    /// Owned here (not per sheet presentation) so reopening the sheet shows
    /// the already-loaded list; its disk cache outlives the window anyway.
    @StateObject private var directory = KiwiSDRDirectory()
    @State private var showingDirectory = false
    @State private var showingManageFavorites = false
    @Environment(\.openWindow) private var openWindow
    /// The native Kiwi view's own (`model.native`), observed here for its
    /// Mute/Record in the toolbar.
    @ObservedObject private var native: LocalSDRModel
    /// DX cluster spots on the native view's waterfall; off whenever the
    /// window opens.
    @StateObject private var spots = DXSpotStore(logSubsystem: "com.ftx1remote.mac")
    /// Settings → Devices' Kiwi: redraws the pinned favorite when it changes.
    @AppStorage(LocalSDRModel.hostKey) private var ownKiwiHost = ""
    @AppStorage(LocalSDRModel.rtlHostKey) private var ownRTLHost = ""

    private let sessions: KiwiSessionArbiter

    init(hub: HubService) {
        sessions = hub.kiwiSessions
        let native = LocalSDRModel.mac(hub: hub)
        let model = WebSDRFollowModel(rigHost: hub, audioRouting: hub.webSDRAudioRouting,
                                      recordingsDirectory: AudioRecorder.recordingsDirectory,
                                      native: native)
        _model = StateObject(wrappedValue: model)
        _native = ObservedObject(wrappedValue: native)
        _hostDraft = State(initialValue: model.hostPort)
    }

    /// Native view or web page, for a Kiwi the native client can tune.
    @ViewBuilder
    private var viewPicker: some View {
        if model.nativeAvailable, !model.isRTLHost {
            Picker("webSDRFollow.kiwiView", selection: $model.prefersNativeKiwi) {
                Text("webSDRFollow.kiwiView.native").tag(true)
                Text("webSDRFollow.kiwiView.page").tag(false)
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .fixedSize()
            .help("webSDRFollow.kiwiViewHelp")
        }
    }

    /// The native view's own row under its waterfall: what it's connected
    /// to, and its Record.
    private var nativeHeader: some View {
        HStack(spacing: 10) {
            Text(verbatim: model.stationName)
                .lineLimit(1)
                .truncationMode(.middle)
            Spacer()
            LocalSDRRecordButton(model: native)
        }
    }

    /// Return in the host field and the Connect button both land here, so
    /// an edited-but-uncommitted host is never silently ignored by Connect.
    /// Return while already connected reloads (e.g. to retry after an error).
    private func commitHostAndConnect() {
        hostDraft = hostDraft.trimmingCharacters(in: .whitespacesAndNewlines)
        model.hostPort = hostDraft
        model.connect()
    }

    /// Mutes the receiver page. While it's audible (connected, not muted here)
    /// the rig's Main audio is muted; muting here brings Main back — see
    /// `WebSDRFollowModel.isMuted`. Usable while disconnected too, to pick
    /// how the next connection starts.
    private var muteButton: some View {
        Button(action: model.toggleMuted) {
            Label(model.isMuted ? "webSDRFollow.muted" : "webSDRFollow.mute",
                  systemImage: model.isMuted ? "speaker.slash.fill" : "speaker.wave.2")
        }
        .labelStyle(.titleAndIcon)
        .foregroundStyle(model.isMuted ? .red : .primary)
        .help(model.isMuted
              ? "webSDRFollow.unmuteTheWebSDRMutes"
              : "webSDRFollow.muteTheWebSDRAnd")
    }

    /// Picks a saved station (fills the host, never connects — same as a
    /// directory pick). Disabled-looking but still openable when empty, so
    /// Manage stays reachable.
    private var favoritesMenu: some View {
        Menu {
            if model.menuFavorites.isEmpty {
                Text("webSDRFollow.noFavoritesYetStar")
            } else {
                // A Toggle is how a macOS menu item gets its checkmark (a
                // Label's icon is dropped); unchecking does nothing.
                ForEach(model.menuFavorites) { favorite in
                    Toggle(favorite.name, isOn: Binding(
                        get: { LocalSDRModel.isSameHost(favorite.hostPort, model.hostPort) },
                        set: { _ in model.select(favorite) }
                    ))
                }
            }
            Divider()
            Button("webSDRFollow.manageFavorites") { showingManageFavorites = true }
                .disabled(model.favorites.isEmpty)
        } label: {
            Label("webSDRFollow.favorites", systemImage: "star")
        }
        .fixedSize()
        .help("webSDRFollow.chooseASavedStation")
    }

    /// Saves or removes the current host. Uses the committed host, not the
    /// field's draft, so it matches what Connect would load.
    @ViewBuilder
    private var favoriteToggle: some View {
        if model.isOwnKiwi {
            // Pinned first in Favorites while it's set in Settings → Devices.
            Image(systemName: "star.fill")
                .foregroundStyle(.yellow)
                .help("webSDRFollow.ownKiwiPinned")
        } else {
            starButton
        }
    }

    private var starButton: some View {
        let isFavorite = model.isFavorite(hostPort: model.hostPort)
        return Button {
            model.toggleFavoriteForCurrentHost(directoryStations: directory.stations)
        } label: {
            Image(systemName: isFavorite ? "star.fill" : "star")
                .foregroundStyle(isFavorite ? .yellow : .secondary)
        }
        .buttonStyle(.borderless)
        .disabled(model.hostPort.isEmpty || hostDraft != model.hostPort)
        .help(isFavorite ? "webSDRFollow.removeThisStationFrom"
              : hostDraft != model.hostPort ? "webSDRFollow.pressReturnToUse"
              : "webSDRFollow.addThisStationTo")
    }

    /// Record while connected; Stop (red, with the current file's elapsed
    /// time) while recording. The time is blank between files — saving,
    /// reloading after a retune, or waiting for the Kiwi's audio.
    @ViewBuilder
    private var recordButton: some View {
        if model.isRecording {
            Button(action: model.toggleRecording) {
                HStack(spacing: 4) {
                    Image(systemName: "stop.circle.fill")
                    Text("common.stop")
                    if let started = model.segmentStartedAt {
                        Text(started, style: .timer).monospacedDigit()
                    }
                }
            }
            .tint(.red)
            .foregroundStyle(.red)
            .help("webSDRFollow.stopRecordingAndSave")
        } else {
            Button("webSDRFollow.record", systemImage: "record.circle", action: model.toggleRecording)
                .labelStyle(.titleAndIcon)
                .disabled(!model.isConnected)
                .help(model.isConnected ? "webSDRFollow.recordTheWebSDRsAudio" : "webSDRFollow.connectToAStation")
        }
    }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 12) {
                Button("webSDRFollow.stations", systemImage: "list.bullet") { showingDirectory = true }
                    .labelStyle(.titleAndIcon)
                    .help("webSDRFollow.chooseAPublicKiwiSDR")
                favoritesMenu
                TextField("webSDRFollow.kiwiSDRWebSDROrOpenWebRX", text: $hostDraft)
                    .textFieldStyle(.roundedBorder)
                    .fontDesign(.monospaced)
                    .frame(maxWidth: 360)
                    .onSubmit(commitHostAndConnect)
                favoriteToggle
                viewPicker
                if model.isConnected {
                    Button("common.disconnect", systemImage: "stop.circle", action: model.disconnect)
                        .labelStyle(.titleAndIcon)
                } else {
                    Button("common.connect", systemImage: "play.circle", action: commitHostAndConnect)
                        .labelStyle(.titleAndIcon)
                        .disabled(KiwiSDRURLBuilder.baseURL(from: hostDraft) == nil)
                }
                // The native view has its own (under its waterfall).
                if !model.isNativeSession {
                    Toggle("webSDRFollow.followRig", isOn: $model.followRig)
                        .toggleStyle(.switch)
                        .help("webSDRFollow.retuneTheWebSDRWhen")
                    Toggle("webSDRFollow.tuneRig", isOn: $model.tuneRig)
                        .toggleStyle(.switch)
                        .help("webSDRFollow.tuneTheRigsMain")
                    Toggle("webSDRFollow.muteOnTx", isOn: $model.muteOnTransmit)
                        .toggleStyle(.switch)
                        .help("webSDRFollow.muteTheWebSDRWhile")
                }
                Spacer()
                if !model.isNativeSession {
                    muteButton
                    recordButton
                }
                // Same window as the CW page's PLAY button: WebSDR/KiwiSDR
                // recordings are saved alongside the rig's own.
                Button("webSDRFollow.play", systemImage: "waveform") { openWindow(id: "recordings") }
                    .labelStyle(.titleAndIcon)
                    .help("webSDRFollow.openRecordings")
            }
            .padding(10)

            Divider()

            // Hidden rather than removed while disconnected: it has to stay in
            // the hierarchy to see `pageRequest` go nil and unload the Kiwi.
            KiwiWebView(request: model.pageRequest,
                        pageBridge: model.pageBridge,
                        onLoadFailure: model.reportLoadFailure,
                        onPageLoaded: model.pageDidLoad)
            .opacity(model.isConnected && !model.isNativeSession ? 1 : 0)
            .overlay {
                if model.isNativeSession {
                    LocalSDRPanel(model: native, spots: spots) { nativeHeader }
                        .padding(14)
                        .background(.background)
                } else if !model.isConnected {
                    ContentUnavailableView(
                        "webSDRFollow.notConnected",
                        systemImage: "antenna.radiowaves.left.and.right.slash",
                        description: Text("webSDRFollow.pickAStationOr")
                    )
                }
            }

            if !model.isNativeSession {
                Divider()
                pageStatusBar
            }
        }
        .navigationTitle("SDR")
        .sheet(isPresented: $showingDirectory) {
            WebSDRStationsView(directory: directory,
                               rigFrequencyHz: model.rigFrequencyHz,
                               favoriteIDs: Set(model.menuFavorites.map(\.id)),
                               onToggleFavorite: model.toggleFavorite,
                               onChooseKiwi: { model.select($0) },
                               onChooseWebSDR: { model.selectWebSDR(hostPort: WebSDRFavorite.hostPort(from: $0)) })
        }
        .sheet(isPresented: $showingManageFavorites) {
            WebSDRFavoritesView(model: model)
        }
        // `select` sets the committed host; mirror it into the field.
        .onChange(of: model.hostPort) { _, newHost in hostDraft = newHost }
        .onChange(of: directory.stations) { _, stations in model.fillInFavorites(from: stations) }
        // One receiver session at a time with the Integrated View.
        .onChange(of: model.isConnected) { _, connected in
            if connected {
                sessions.claim(.sdrWindow) { [model] in model.disconnect() }
            } else {
                sessions.drop(.sdrWindow)
            }
        }
        // Closing the window ends the receiver session (see also
        // `KiwiWebView.dismantleNSView`, the backstop for the same thing).
        .onDisappear {
            model.disconnect()
            spots.setEnabled(false)
        }
        // Not measured on every update: the native view's meter changes
        // ~10 times a second (`fixedWindowMinimum`).
        .fixedWindowMinimum(width: 900, height: 620)
    }

    private var pageStatusBar: some View {
        HStack(spacing: 12) {
            Text(model.status)
                .lineLimit(1)
                .truncationMode(.tail)
                .frame(maxWidth: .infinity, alignment: .leading)
            if let note = model.recordingNote {
                Text(note)
                    .lineLimit(1)
                    .truncationMode(.middle)
            }
        }
        .font(.caption)
        .foregroundStyle(.secondary)
        .padding(.horizontal, 10)
        .padding(.vertical, 5)
    }
}
