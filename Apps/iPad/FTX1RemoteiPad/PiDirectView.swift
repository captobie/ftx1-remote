import FTX1CW
import FTX1Core
import FTX1Digi
import FreeDVKit
import SwiftUI

/// The iPad's Pi-direct proof-of-concept screen (see `PiDirectViewModel`):
/// a cut-down `HubControlView` — SUB/MAIN `VFODisplayBox`es (showing
/// everything the Mac's do: TX/RX tags, memory channel + tag,
/// scan state, SUB dimmed in single receive, and — with a WPSD host set —
/// the C4FM callsign/reflector), a meter + audio `ChannelStrip` under
/// each. Tapping a box's frequency tunes it and sets its mode (VFO mode)
/// or picks a memory channel from the list (Memory mode), MAIN and SUB
/// alike — not while the rig is scanning (see `PiDirectViewModel.send`).
///
/// The top row adds, once connected, the memory scan (`MemoryScanButtons`),
/// V/M (MAIN only), the Mac's swap (`SV`) and audio-channel override
/// (speaker, orange while swapped) — the model tracks the audio parity
/// across swaps like `HubService`.
///
/// Transmit (2026-10-09): hold-to-talk `PTTButton` right of Connected,
/// with the iPad's microphone streamed to the Pi's TX audio service, and a
/// lock button beside it — this route's own Enable Transmit (off by
/// default), since the Mac's toggle isn't in the path.
///
/// The hub screen's `MenuPageView` (2026-10-09) is in a floating window
/// opened by the top row's MENU button (`menuWindow`), running on `PiDirectViewModel` (a `RigController`): the same three
/// pages, with MOX/ANT TUNE behind this route's lock and RECORD/PLAY
/// unavailable as on the hub route; power is
/// the grid's RF POWER, as on the hub screen. MAIN's frequency popover has
/// the band picker too, without the hub's band memory (see
/// `PiDirectViewModel.send`).
///
/// APRS (2026-10-14): S.LIST/M.LIST show `APRSListPane` in place of the
/// grid in that window, with this iPad's own decode (`PiDirectViewModel.aprsStore`); its
/// gear button turns decoding on and sets the frequency.
///
/// The filter block (`FilterPanel`, 2026-10-11) sits is under the
/// strips, as on the hub screen, with the spectrum computed from this
/// route's own audio (`PiDirectViewModel.filterSpectrum`).
///
/// Unlike the iPhone's `PiDirectView` (single focused VFO, Main audio
/// only), this shows both receivers, as the hub screen does.
///
/// Demo Mode (2026-10-15): a "Demo Mode" button under the host fields,
/// shown while disconnected, runs this same screen against a simulated Pi
/// (`DemoSession`); `isDemo` is that copy, with a DEMO banner and "Exit
/// Demo" in place of Connected.
struct PiDirectView: View {
    /// The Demo Mode copy of this screen (`ContentView` hands it the
    /// demo's own objects).
    var isDemo = false
    /// The app's FT8/FT4 decoders; nil in Demo Mode, which has no signals.
    var digital: DigitalSessions?
    @EnvironmentObject private var viewModel: PiDirectViewModel
    @EnvironmentObject private var demo: DemoSession
    @AppStorage("piHost") private var host: String = "ftx1pi"
    /// Pis this iPad has connected to (`RecentHostField`).
    @AppStorage(RecentHosts.piKey) private var recentHosts: String = ""
    /// This device's own copy of the Mac's WPSD host key; empty = no C4FM
    /// callsign/reflector lookup.
    @AppStorage(WPSDSettings.hostKey) private var wpsdHost: String = ""
    @AppStorage(AudioPlaybackSettings.volumeKey) private var mainAudioVolume: Double = 0.8
    @AppStorage(AudioPlaybackSettings.squelchThresholdKey) private var mainAudioSquelchThreshold: Double = 0.015
    @AppStorage(AudioPlaybackSettings.subVolumeKey) private var subAudioVolume: Double = 0.8
    @AppStorage(AudioPlaybackSettings.subSquelchThresholdKey) private var subAudioSquelchThreshold: Double = 0.015
    @Environment(\.scenePhase) private var scenePhase
    /// S.LIST/M.LIST shown in place of the MENU grid (`APRSListPane`).
    @State private var aprsListKind: APRSListKind?
    /// The FT8 and FT4 decoders' windows.
    @State private var showingFT8 = false
    @State private var showingFT4 = false
    /// The RTTY/PSK window.
    @State private var showingDigi = false
    @State private var showingFreeDV = false
    /// The WPSD window (the C4FM hotspot's control panel).
    @State private var showingWPSD = false
    /// The CW decoder's floating window.
    @State private var showingCW = false
    /// The CW KEY window (a HaliKey), opened from the CW window.
    @State private var showingCWKey = false
    @EnvironmentObject private var cwKey: CWKeyController
    /// The SDR's floating window (or split screen); not in Demo Mode
    /// (there's no simulated Kiwi).
    @State private var showingSDR = false
    @EnvironmentObject private var sdrModels: SDRModels
    /// The SDR pane's split screen (`SDRSplitLayout`), shared with the hub
    /// screen.
    @AppStorage("ipad.sdrSplit") private var sdrSplit = false
    /// The MENU grid's floating window (`menuWindow`).
    @State private var showingMenu = false
    @StateObject private var tune = TuneCarrier()
    /// The filter block's floating window.
    @State private var showingFilters = false

    private var isSplit: Bool {
        showingSDR && sdrSplit && viewModel.connectionState == .connected
    }

    var body: some View {
        Group {
            if isSplit {
                VStack(alignment: .leading, spacing: 16) {
                    topSection
                    SDRSplitLayout(sdr: SDRPane(model: sdrModels.piDirect, webModel: sdrModels.piDirectWeb, directory: sdrModels.directory,
                                                  isShowing: $showingSDR, isSplit: $sdrSplit)) { narrow in
                        vfoBoxes(stacked: narrow)
                        channelStrips(stacked: narrow)
                        transmitRow(stacked: narrow)
                        windowButtons
                        audioWaitingLine
                    }
                }
                .padding(32)
                // The keyboard (a host field) mustn't turn portrait into
                // landscape: that rebuilt the layout under the field.
                .ignoresSafeArea(.keyboard)
            } else {
                ScrollView {
                    VStack(alignment: .leading, spacing: 16) {
                        topSection
                        if viewModel.connectionState == .connected {
                            connectedContent
                        }
                    }
                    .padding(32)
                }
            }
        }
        .sdrSession(isShowing: $showingSDR, routeConnected: viewModel.connectionState == .connected,
                    model: sdrModels.piDirect, webModel: sdrModels.piDirectWeb, sdrModels: sdrModels)
        .floatingWindows {
            FloatingWindow(title: "SDR", isShowing: $showingSDR,
                           isConnected: viewModel.connectionState == .connected, height: 820,
                           keepsContent: false, isSuppressed: sdrSplit) {
                SDRPane(model: sdrModels.piDirect, webModel: sdrModels.piDirectWeb, directory: sdrModels.directory,
                        isShowing: $showingSDR, isSplit: $sdrSplit, inWindow: true)
            }
            FloatingWindow(title: "CW", isShowing: $showingCW,
                           isConnected: viewModel.connectionState == .connected, height: 700,
                           keepsContent: false) {
                CWPane(singleReceive: viewModel.rigState.singleReceive == true,
                       showingKey: isDemo ? nil : $showingCWKey,
                       sendSection: CWSendSection<PiDirectViewModel>())
            }
            FloatingWindow(title: "CW KEY", isShowing: $showingCWKey,
                           isConnected: viewModel.connectionState == .connected, height: 620,
                           keepsContent: false) {
                CWKeyPanel()
            }
            FloatingWindow(title: "FT8", isShowing: $showingFT8,
                           isConnected: viewModel.connectionState == .connected, height: 720,
                           keepsContent: false) {
                if let digital {
                    FT8Pane(session: digital.ft8, mainHz: viewModel.rigState.frequencyHz,
                            subHz: viewModel.rigState.secondaryFrequencyHz ?? 0,
                            singleReceive: viewModel.rigState.singleReceive == true)
                }
            }
            FloatingWindow(title: "FT4", isShowing: $showingFT4,
                           isConnected: viewModel.connectionState == .connected, height: 720,
                           keepsContent: false) {
                if let digital {
                    FT8Pane(session: digital.ft4, mainHz: viewModel.rigState.frequencyHz,
                            subHz: viewModel.rigState.secondaryFrequencyHz ?? 0,
                            singleReceive: viewModel.rigState.singleReceive == true)
                }
            }
            FloatingWindow(title: "RTTY/PSK", isShowing: $showingDigi,
                           isConnected: viewModel.connectionState == .connected, height: 960,
                           keepsContent: false) {
                DigiPane(controller: viewModel,
                         rigInfo: DigiRigInfo(state: viewModel.rigState, connected: viewModel.connectionState == .connected))
            }
            FloatingWindow(title: "FreeDV", isShowing: $showingFreeDV,
                           isConnected: viewModel.connectionState == .connected, height: 960,
                           keepsContent: false) {
                FreeDVPane(singleReceive: viewModel.rigState.singleReceive == true,
                           rigInfo: FreeDVRigInfo(state: viewModel.rigState, connected: viewModel.connectionState == .connected),
                           link: viewModel,
                           muteRig: { viewModel.setSDRAudible($0, source: .freeDV, side: $1) })
            }
            FloatingWindow(title: "WPSD", isShowing: $showingWPSD,
                           isConnected: viewModel.connectionState == .connected, height: 660,
                           keepsContent: false) {
                WPSDPane(onLinkChanged: { viewModel.refreshWPSDReflector() })
            }
            FloatingWindow(title: "FILTER", isShowing: $showingFilters,
                           isConnected: viewModel.connectionState == .connected, lift: showingMenu ? 400 : 0) {
                FilterPanel<PiDirectViewModel>(spectrumStore: viewModel.filterSpectrum,
                    isActive: showingFilters && viewModel.connectionState == .connected)
            }
            FloatingWindow(title: "MENU", isShowing: $showingMenu,
                           isConnected: viewModel.connectionState == .connected) { menuGrid }
        }
        .modifier(CWKeyRoute(key: cwKey, isDemo: isDemo, isOpen: showingCWKey && !isDemo && viewModel.connectionState == .connected,
                             context: CWKeyContext(route: .pi(host: host), state: viewModel.rigState,
                               connected: viewModel.connectionState == .connected,
                               blockReason: viewModel.transmitBlockReason)))
        .cwDecoding(isActive: showingCW && viewModel.connectionState == .connected,
                    rigInfo: CWRigInfo(state: viewModel.rigState, connected: viewModel.connectionState == .connected,
                                       transmitting: viewModel.isTransmitting))
        // A press can't be released from the background; don't stay keyed.
        .onChange(of: scenePhase) { _, phase in
            if phase != .active {
                viewModel.stopTransmit()
                tune.stop()
            }
        }
        .onChange(of: viewModel.connectionState) { _, state in
            if state != .connected { tune.stop() }
        }
        .onDisappear { tune.stop() }
    }

    /// The demo banner, the top row and the lines under it.
    @ViewBuilder
    private var topSection: some View {
        if isDemo { DemoBanner() }

        HStack {
            if viewModel.connectionState != .connected && !isDemo {
                RecentHostField(placeholder: String(localized: "common.piHostnameTailscale"), host: $host, recentHosts: $recentHosts.recentHostList)
                TextField("piDirect.wpsdHotspotOptionalC4fm", text: $wpsdHost)
                    .textFieldStyle(.roundedBorder)
                    .textInputAutocapitalization(.never)
                    .autocorrectionDisabled()
            }
            connectButton
            if viewModel.connectionState == .connected {
                Spacer(minLength: 0)
                rigButtonsFitting
            }
        }
        .zIndex(1)
        .onChange(of: viewModel.connectionState) { _, state in
            // The demo connects to loopback ports, not `host`.
            if state == .connected && !isDemo {
                recentHosts = RecentHosts.encode(RecentHosts.remember(host, in: RecentHosts.decode(recentHosts)))
            }
        }

        if !isDemo, viewModel.connectionState == .disconnected {
            demoButton
        }

        if case .failed(let message) = viewModel.connectionState {
            Text(message)
                .font(.footnote)
                .foregroundStyle(.secondary)
        }
    }

    /// This route's Enable Transmit: locked (gray) blocks PTT; unlocked
    /// (red) allows it. Persisted by the model, off on first use.
    private var transmitEnableButton: some View {
        TransmitLockButton(isEnabled: viewModel.transmitEnabled) {
            viewModel.transmitEnabled.toggle()
        }
        .accessibilityLabel(viewModel.transmitEnabled ? "common.transmitEnabledTapTo" : "common.transmitDisabledTapTo")
    }

    @ViewBuilder
    private var connectedContent: some View {
        vfoBoxes(stacked: false)
        channelStrips(stacked: false)
        transmitRow(stacked: false)
        windowButtons
        audioWaitingLine
        routeNote
    }

    /// SUB | MAIN, or stacked in the split screen's landscape column.
    private func vfoBoxes(stacked: Bool) -> some View {
        let state = viewModel.rigState
        // No editing while the rig scans — see `PiDirectViewModel.send`.
        let editable = state.memoryScan != .scanning && state.memoryScan != .paused
        return RigRow(stacked: stacked) {
            // Same arguments as the hub screen's boxes; the APRS
            // indicator comes from this iPad's own decode.
            // In split the left box is the rig's split TX VFO, as on the Mac.
            if state.splitEnabled == true {
                SplitVFOBox(state: state, onSetFrequency: editable ? { viewModel.send(.setSecondaryFrequency(hz: $0)) } : nil)
            } else {
                VFODisplayBox(
                    label: "SUB",
                    frequencyHz: state.secondaryFrequencyHz,
                    isActive: state.singleReceive != true,
                    mode: state.secondaryMode?.displayName ?? "—",
                    txRxLabel: state.subTxRxLabel,
                    callsign: state.secondaryMode == .c4fm ? state.c4fmCallsign : (state.aprsSubActive ? state.aprsSubLastCallsign : nil),
                    reflector: state.secondaryMode == .c4fm ? state.c4fmReflector : nil,
                    aprsActive: state.aprsSubActive,
                    onSetFrequency: editable ? { viewModel.send(.setSecondaryFrequency(hz: $0)) } : nil,
                    vfoMemoryMode: state.subVfoMemoryMode,
                    memoryChannel: state.subMemoryChannel,
                    memoryChannelTag: state.subMemoryChannelTag,
                    onSetMemoryChannel: editable ? { viewModel.send(.setSubMemoryChannel($0)) } : nil,
                    onStepMemoryChannel: editable ? { viewModel.send(.stepSubMemoryChannel(up: $0)) } : nil,
                    memoryScan: state.memoryScan(on: .sub),
                    currentMode: state.secondaryMode,
                    onSetMode: { viewModel.send(.setSecondaryMode($0)) },
                    memoryList: viewModel.memoryListSnapshot,
                    onRefreshMemoryList: { viewModel.send(.refreshMemoryList) },
                    clarifier: state.subClarifier,
                    highSWR: state.subShowsHighSWR,
                    squelchTag: state.subSquelchTag
                )
            }
            VFODisplayBox(
                label: "MAIN",
                frequencyHz: state.frequencyHz,
                isActive: true,
                mode: state.mode.displayName,
                txRxLabel: state.mainTxRxLabel,
                callsign: state.mode == .c4fm ? state.c4fmCallsign : (state.aprsActive ? state.aprsLastCallsign : nil),
                reflector: state.mode == .c4fm ? state.c4fmReflector : nil,
                aprsActive: state.aprsActive,
                onSetFrequency: editable ? { viewModel.send(.setFrequency(hz: $0)) } : nil,
                vfoMemoryMode: state.vfoMemoryMode,
                memoryChannel: state.memoryChannel,
                memoryChannelTag: state.memoryChannelTag,
                onSetMemoryChannel: editable ? { viewModel.send(.setMemoryChannel($0)) } : nil,
                onStepMemoryChannel: editable ? { viewModel.send(.stepMemoryChannel(up: $0)) } : nil,
                memoryScan: state.memoryScan(on: .main),
                currentMode: state.mode,
                onSetMode: { viewModel.send(.setMode($0)) },
                memoryList: viewModel.memoryListSnapshot,
                onRefreshMemoryList: { viewModel.send(.refreshMemoryList) },
                currentBand: BandPicker.name(containing: state.frequencyHz),
                onSetBand: editable ? { viewModel.send(.setBand($0)) } : nil,
                clarifier: state.mainClarifier,
                highSWR: state.mainShowsHighSWR,
                squelchTag: state.mainSquelchTag
            )
        }

    }

    /// Same SUB | MAIN columns as the VFO boxes above. MAIN's bar shows
    /// the TX meter while the rig transmits, as on the hub screen.
    private func channelStrips(stacked: Bool) -> some View {
        let state = viewModel.rigState
        return RigRow(stacked: stacked) {
            ChannelStrip(
                label: "SUB",
                smeterDb: state.subSmeterDb,
                txReadings: nil,
                ptt: false,
                volume: $subAudioVolume,
                squelchThreshold: $subAudioSquelchThreshold,
                isMuted: viewModel.isSubAudioMuted,
                engine: viewModel.subAudioEngine,
                onToggleMute: viewModel.toggleSubAudioMuted
            )
            ChannelStrip(
                label: "MAIN",
                smeterDb: state.smeterDb,
                txReadings: MeterReadings(powerWatts: state.powerWatts, swr: state.swr, tx: state.txMeters),
                ptt: state.ptt,
                volume: $mainAudioVolume,
                squelchThreshold: $mainAudioSquelchThreshold,
                isMuted: viewModel.isMainAudioMuted,
                engine: viewModel.mainAudioEngine,
                onToggleMute: viewModel.toggleMainAudioMuted
            )
        }

    }

    /// Only the problem case gets a line; playing/off need no text.
    @ViewBuilder
    private var audioWaitingLine: some View {
        if viewModel.audioState == .waiting {
            Text("common.waitingForAudioIs")
                .font(.footnote)
                .foregroundStyle(.secondary)
                .lineLimit(1)
        }
    }

    /// The MENU window's content. S.LIST/M.LIST swap the APRS lists in for
    /// the grid, inside the window.
    @ViewBuilder
    private var menuGrid: some View {
        if let store = viewModel.aprsStore {
            ObservingAPRSStore(store: store) { store in
                MenuPageView<PiDirectViewModel>(showsPagePicker: false, onShowAPRSList: { aprsListKind = $0 })
                    .frame(minHeight: aprsListKind == nil ? nil : 520, alignment: .top)
                    .aprsListPane(
                        kind: $aprsListKind,
                        stations: store.stations,
                        messages: store.messages,
                        onClearHistory: store.clearHistory
                    )
            }
        } else {
            MenuPageView<PiDirectViewModel>(showsPagePicker: false)
        }
    }

    /// The buttons for the floating windows, on their own line under PTT.
    private var windowButtons: some View {
        WindowButtonRow {
            if !isDemo { CWKeyArmedButton(isShowing: $showingCWKey) }
            WindowButton(title: "FILTER", isShowing: $showingFilters,
                         showLabel: "filterWindow.show", hideLabel: "filterWindow.hide")
            // The demo has no simulated Kiwi or hotspot.
            if !isDemo {
                WindowButton(title: "SDR", isShowing: $showingSDR,
                             showLabel: "sdrPane.show", hideLabel: "sdrPane.hide")
            }
            WindowButton(title: "CW", isShowing: $showingCW,
                         showLabel: "common.showTheCwDecoder", hideLabel: "common.hideTheCwDecoder")
            if !isDemo {
                WindowButton(title: "FT8", isShowing: $showingFT8,
                             showLabel: "ft8Pane.show", hideLabel: "ft8Pane.hide")
                WindowButton(title: "FT4", isShowing: $showingFT4,
                             showLabel: "ft4Pane.show", hideLabel: "ft4Pane.hide")
                WindowButton(title: "RTTY/PSK", isShowing: $showingDigi,
                             showLabel: "digiPane.show", hideLabel: "digiPane.hide")
                WindowButton(title: "FreeDV", isShowing: $showingFreeDV,
                             showLabel: "freeDVPane.show", hideLabel: "freeDVPane.hide")
                WindowButton(title: "WPSD", isShowing: $showingWPSD,
                             showLabel: "wpsdPane.show", hideLabel: "wpsdPane.hide")
            }
        }
    }

    @ViewBuilder
    private func transmitRow(stacked: Bool) -> some View {
        TransmitRow(stacked: stacked, state: viewModel.rigState) {
            PTTButton(
                isTransmitting: viewModel.isTransmitting || viewModel.rigState.ptt,
                blockReason: tune.isTuning ? String(localized: "tuneButton.pressToStop") : viewModel.transmitBlockReason,
                onPress: viewModel.startTransmit,
                onRelease: viewModel.stopTransmit
            )
        } lock: {
            transmitEnableButton
        } tune: {
            TuneButton(tune: tune, blockReason: tune.blockReason(for: viewModel)) {
                tune.toggle(viewModel)
            }
        }
        if let message = tune.message {
            Text(message)
                .font(.footnote)
                .foregroundStyle(.secondary)
        }
        if let problem = viewModel.transmitProblem {
            Text(problem)
                .font(.footnote)
                .foregroundStyle(.secondary)
        }
    }

    private var routeNote: some View {
        Text(isDemo
             ? "piDirect.demoModeASimulated"
             : "piDirect.directToRigctldOn")
            .font(.caption)
            .foregroundStyle(.secondary)
    }

    /// Scan/Skip, V/M, split, swap and audio-channel override — same as the Mac's
    /// buttons by the VFO boxes. Swap and V/M are refused while the rig
    /// scans; stop the scan first.
    private var rigButtons: some View {
        let state = viewModel.rigState
        let scanning = state.memoryScan == .scanning || state.memoryScan == .paused
        return HStack(spacing: 8) {
            WindowButton(title: "MENU", isShowing: $showingMenu,
                         showLabel: "menuWindow.show", hideLabel: "menuWindow.hide")
            MemoryScanButtons(state: state, isConnected: true, send: viewModel.send)

            // V/M for either receiver: a MAIN/SUB menu, as on the Mac.
            Menu {
                VFOMemoryMenuItems(state: state, send: viewModel.send)
            } label: {
                Text("V/M")
                    .fontWeight(VFOMemoryMenuItems.anyMemory(state) ? .bold : .regular)
            }
            .disabled(scanning || (state.vfoMemoryMode == nil && state.subVfoMemoryMode == nil))

            SplitButtons(state: state, send: viewModel.send, quickSplit: viewModel.quickSplit)

            Button {
                viewModel.send(.swapActiveVFO)
            } label: {
                Image(systemName: "arrow.left.arrow.right")
            }
            .disabled(scanning)
            .accessibilityLabel("common.swapMainAndSub")

            Button {
                viewModel.toggleAudioChannelsSwapped()
            } label: {
                Image(systemName: "speaker.wave.2")
                    .foregroundStyle(viewModel.audioChannelsSwapped ? Color.white : Color.primary)
            }
            .tint(viewModel.audioChannelsSwapped ? .orange : nil)
            .accessibilityLabel(viewModel.audioChannelsSwapped ? "common.audioChannelsSwappedTap" : "common.swapAudioChannels")
        }
        .buttonStyle(.bordered)
        .lineLimit(1)
        .fixedSize()
    }

    /// The rig buttons at their natural size, or smaller when the row is
    /// full (portrait, longer translations): Connected and PTT keep theirs.
    /// Last, a sideways scroll, so a row that still doesn't fit (German
    /// "Überspringen") can't widen the whole screen past its edges.
    private var rigButtonsFitting: some View {
        ViewThatFits(in: .horizontal) {
            rigButtons
            rigButtons.controlSize(.small)
            rigButtons.controlSize(.mini)
            // Leading: SDR and CW, the pane buttons, stay in view.
            ScrollView(.horizontal, showsIndicators: false) {
                rigButtons.controlSize(.mini)
            }
        }
    }

    /// Under the host fields while disconnected: the same screen against a
    /// simulated Pi (`DemoSession`).
    private var demoButton: some View {
        HStack(spacing: 12) {
            Button {
                demo.start()
            } label: {
                Label("common.demoMode", systemImage: "play.rectangle")
            }
            .buttonStyle(.bordered)
            .disabled(demo.isStarting)
            Text(demo.problem ?? String(localized: "piDirect.tryTheAppWith"))
                .font(.footnote)
                .foregroundStyle(.secondary)
        }
    }

    @ViewBuilder
    private var connectButton: some View {
        if isDemo {
            exitDemoButton
        } else {
            realConnectButton
        }
    }

    /// In place of Connected while the demo runs, whatever the link state.
    private var exitDemoButton: some View {
        Button {
            demo.stop()
        } label: {
            Text("common.exitDemo")
                .font(.headline)
                .lineLimit(1)
                .minimumScaleFactor(0.7)
                .padding(.horizontal, 12)
                .padding(.vertical, 6)
                .fixedSize()
                .background(Color.yellow)
                .foregroundStyle(Color.black)
                .clipShape(RoundedRectangle(cornerRadius: 6))
        }
        .buttonStyle(.plain)
    }

    private var realConnectButton: some View {
        Button {
            if viewModel.connectionState == .disconnected {
                viewModel.connect(toHost: host, wpsdHost: wpsdHost)
            } else if tune.isTuning {
                tune.stop()
                Task {
                    try? await Task.sleep(for: .milliseconds(500))
                    viewModel.disconnect()
                }
            } else {
                viewModel.disconnect()
            }
        } label: {
            Text(buttonTitle)
                .font(.headline)
                .lineLimit(1)
                .minimumScaleFactor(0.7)
                .padding(.horizontal, 12)
                .padding(.vertical, 6)
                .fixedSize()
                .background(buttonColor)
                .foregroundStyle(Color.white)
                .clipShape(RoundedRectangle(cornerRadius: 6))
        }
        .buttonStyle(.plain)
        .disabled(viewModel.connectionState == .disconnected && host.isEmpty)
    }

    /// Connecting/retrying is tappable too — it cancels the retry loop.
    private var buttonTitle: String {
        switch viewModel.connectionState {
        case .disconnected: String(localized: "common.disconnected")
        case .connecting: String(localized: "common.connecting")
        case .connected: String(localized: "common.connected")
        case .failed: String(localized: "common.retrying")
        }
    }

    private var buttonColor: Color {
        switch viewModel.connectionState {
        case .disconnected: .red
        case .connecting, .failed: .orange
        case .connected: .green
        }
    }
}
