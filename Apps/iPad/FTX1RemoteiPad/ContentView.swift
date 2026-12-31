import FTX1CW
import FTX1Core
import FTX1Digi
import FreeDVKit
import SwiftUI

/// Top level: picks between the normal desktop-hub connection
/// (`HubControlView`) and the Pi-direct proof of concept (`PiDirectView`),
/// same switch as the iPhone's. Switching disconnects the side being left,
/// so only one link is ever live. The switch is hidden while the chosen
/// route is connected — disconnect to get it back.
struct ContentView: View {
    /// The app's FT8/FT4 decoders; nil in previews.
    var digital: DigitalSessions?

    enum ConnectionRoute: String, CaseIterable {
        // Raw value kept from when the hub was Mac-only, so a saved
        // `connectionRoute` still reads back.
        case desktopHub = "macHub"
        case piDirect

        var label: String {
            switch self {
            case .desktopHub: String(localized: "content.desktopHub")
            case .piDirect: String(localized: "content.piDirect")
            }
        }
    }

    @EnvironmentObject private var hubViewModel: RigClientViewModel
    @EnvironmentObject private var piViewModel: PiDirectViewModel
    /// The CW pane's sender, pointed at the route in use.
    @EnvironmentObject private var cwSender: CWSender
    @EnvironmentObject private var demo: DemoSession
    @AppStorage("connectionRoute") private var route: ConnectionRoute = .desktopHub

    var body: some View {
        VStack(spacing: 0) {
            if !isConnected {
                Picker("common.connection", selection: $route) {
                    ForEach(ConnectionRoute.allCases, id: \.self) { route in
                        Text(route.label).tag(route)
                    }
                }
                .pickerStyle(.segmented)
                .frame(maxWidth: 360)
                .padding(.horizontal, 32)
                .padding(.top, 12)
            }

            switch route {
            case .desktopHub: HubControlView(digital: digital)
            case .piDirect:
                // Demo Mode: the same screen on the demo's own objects;
                // the real model stays as it was.
                if let context = demo.context {
                    PiDirectView(isDemo: true)
                        .demoEnvironment(context)
                } else {
                    PiDirectView(digital: digital)
                }
            }
        }
        .onChange(of: route, initial: true) { _, newRoute in
            switch newRoute {
            case .desktopHub: cwSender.use(hubViewModel)
            case .piDirect: cwSender.use(piViewModel)
            }
        }
        .onChange(of: route) { _, newRoute in
            switch newRoute {
            case .desktopHub: piViewModel.disconnect()
            case .piDirect: hubViewModel.disconnect()
            }
        }
    }

    private var isConnected: Bool {
        if demo.context != nil { return true }
        return switch route {
        case .desktopHub: hubViewModel.connectionState == .connected
        case .piDirect: piViewModel.connectionState == .connected
        }
    }
}

/// Dense multi-pane control UI, modeled on the Mac's `ContentView` rather
/// than iPhone's single-focus flow (see repo root CLAUDE.md) — VFO A/B and
/// meters visible together; the numbered `MenuPageView` grid is in a floating
/// window behind the top row's MENU button (`menuWindow`; its S.LIST/M.LIST
/// swap in `APRSListPane` with the Mac's lists). Band
/// (MAIN only, VFO mode) and mode are picked in each VFO box's frequency
/// popover. Unlike the Mac, this is a WebSocket client only
/// (`RigClientViewModel`), never touches `RigctldClient` directly.
struct HubControlView: View {
    var digital: DigitalSessions?
    @EnvironmentObject private var viewModel: RigClientViewModel
    @AppStorage("hubHost") private var host: String = ""
    /// Hubs this iPad has connected to (`RecentHostField`).
    @AppStorage(RecentHosts.hubKey) private var recentHosts: String = ""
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
    /// The SDR's floating window (or split screen).
    @State private var showingSDR = false
    @EnvironmentObject private var sdrModels: SDRModels
    /// The SDR pane's split screen (`SDRSplitLayout`), shared with the
    /// Pi-direct screen.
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
                    SDRSplitLayout(sdr: SDRPane(model: sdrModels.hub, webModel: sdrModels.hubWeb, directory: sdrModels.directory,
                                                  isShowing: $showingSDR, isSplit: $sdrSplit)) { narrow in
                        vfoBoxes(stacked: narrow)
                        channelStrips(stacked: narrow)
                        transmitRow(stacked: narrow)
                        windowButtons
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
                        vfoBoxes(stacked: false)
                        channelStrips(stacked: false)
                        transmitRow(stacked: false)
                        windowButtons
                    }
                    .padding(32)
                }
            }
        }
        .sdrSession(isShowing: $showingSDR, routeConnected: viewModel.connectionState == .connected,
                    model: sdrModels.hub, webModel: sdrModels.hubWeb, sdrModels: sdrModels)
        .floatingWindows {
            FloatingWindow(title: "SDR", isShowing: $showingSDR,
                           isConnected: viewModel.connectionState == .connected, height: 820,
                           keepsContent: false, isSuppressed: sdrSplit) {
                SDRPane(model: sdrModels.hub, webModel: sdrModels.hubWeb, directory: sdrModels.directory,
                        isShowing: $showingSDR, isSplit: $sdrSplit, inWindow: true)
            }
            FloatingWindow(title: "CW", isShowing: $showingCW,
                           isConnected: viewModel.connectionState == .connected, height: 700,
                           keepsContent: false) {
                CWPane(singleReceive: viewModel.rigState.singleReceive == true,
                       showingKey: $showingCWKey,
                       sendSection: CWSendSection<RigClientViewModel>())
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
                WPSDPane(onLinkChanged: {})
            }
            FloatingWindow(title: "FILTER", isShowing: $showingFilters,
                           isConnected: viewModel.connectionState == .connected, lift: showingMenu ? 400 : 0) {
                FilterPanel<RigClientViewModel>(spectrumStore: viewModel.filterSpectrum,
                    isActive: showingFilters && viewModel.connectionState == .connected)
            }
            FloatingWindow(title: "MENU", isShowing: $showingMenu,
                           isConnected: viewModel.connectionState == .connected) { menuGrid }
        }
        .cwKeying(cwKey, isOpen: showingCWKey && viewModel.connectionState == .connected,
                  context: CWKeyContext(route: .hub(host: host.trimmingCharacters(in: .whitespaces), port: 8765),
                               state: viewModel.rigState, connected: viewModel.connectionState == .connected,
                               blockReason: TransmitGate.blockReason(transmitEnabled: viewModel.rigState.transmitEnabled,
                                                                     state: viewModel.rigState)))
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

    /// The top row.
    @ViewBuilder
    private var topSection: some View {
        HStack {
            if viewModel.connectionState != .connected {
                RecentHostField(placeholder: String(localized: "content.desktopHostnameTailscale"), host: $host, recentHosts: $recentHosts.recentHostList)
            }
            connectButton
            if viewModel.connectionState == .connected {
                Spacer(minLength: 0)
                rigButtonsFitting
            }
        }
        .zIndex(1)
        .onChange(of: viewModel.connectionState) { _, state in
            if state == .connected {
                recentHosts = RecentHosts.encode(RecentHosts.remember(host, in: RecentHosts.decode(recentHosts)))
            }
        }
    }

    /// SUB | MAIN, or stacked in the split screen's landscape column.
    private func vfoBoxes(stacked: Bool) -> some View {
        RigRow(stacked: stacked) {
            // In split the left box is the rig's split TX VFO, as on the Mac.
            if viewModel.rigState.splitEnabled == true {
                SplitVFOBox(state: viewModel.rigState, onSetFrequency: { viewModel.send(.setSecondaryFrequency(hz: $0)) })
            } else {
            VFODisplayBox(label: "SUB", frequencyHz: viewModel.rigState.secondaryFrequencyHz, isActive: viewModel.rigState.singleReceive != true, mode: viewModel.rigState.secondaryMode?.displayName ?? "—", txRxLabel: viewModel.rigState.subTxRxLabel, callsign: viewModel.rigState.secondaryMode == .c4fm ? viewModel.rigState.c4fmCallsign : (viewModel.rigState.aprsSubActive ? viewModel.rigState.aprsSubLastCallsign : nil), reflector: viewModel.rigState.secondaryMode == .c4fm ? viewModel.rigState.c4fmReflector : nil, aprsActive: viewModel.rigState.aprsSubActive, onSetFrequency: { viewModel.send(.setSecondaryFrequency(hz: $0)) }, vfoMemoryMode: viewModel.rigState.subVfoMemoryMode, memoryChannel: viewModel.rigState.subMemoryChannel, memoryChannelTag: viewModel.rigState.subMemoryChannelTag, onSetMemoryChannel: { viewModel.send(.setSubMemoryChannel($0)) }, onStepMemoryChannel: { viewModel.send(.stepSubMemoryChannel(up: $0)) }, memoryScan: viewModel.rigState.memoryScan(on: .sub), currentMode: viewModel.rigState.secondaryMode, onSetMode: { viewModel.send(.setSecondaryMode($0)) }, memoryList: viewModel.memoryList, onRefreshMemoryList: { viewModel.send(.refreshMemoryList) }, clarifier: viewModel.rigState.subClarifier, highSWR: viewModel.rigState.subShowsHighSWR, squelchTag: viewModel.rigState.subSquelchTag)
            }
            VFODisplayBox(label: "MAIN", frequencyHz: viewModel.rigState.frequencyHz, isActive: true, mode: viewModel.rigState.mode.displayName, txRxLabel: viewModel.rigState.mainTxRxLabel, callsign: viewModel.rigState.mode == .c4fm ? viewModel.rigState.c4fmCallsign : (viewModel.rigState.aprsActive ? viewModel.rigState.aprsLastCallsign : nil), reflector: viewModel.rigState.mode == .c4fm ? viewModel.rigState.c4fmReflector : nil, aprsActive: viewModel.rigState.aprsActive, onSetFrequency: { viewModel.send(.setFrequency(hz: $0)) }, vfoMemoryMode: viewModel.rigState.vfoMemoryMode, memoryChannel: viewModel.rigState.memoryChannel, memoryChannelTag: viewModel.rigState.memoryChannelTag, onSetMemoryChannel: { viewModel.send(.setMemoryChannel($0)) }, onStepMemoryChannel: { viewModel.send(.stepMemoryChannel(up: $0)) }, memoryScan: viewModel.rigState.memoryScan(on: .main), currentMode: viewModel.rigState.mode, onSetMode: { viewModel.send(.setMode($0)) }, memoryList: viewModel.memoryList, onRefreshMemoryList: { viewModel.send(.refreshMemoryList) }, currentBand: viewModel.rigState.band, onSetBand: { viewModel.send(.setBand($0)) }, clarifier: viewModel.rigState.mainClarifier, highSWR: viewModel.rigState.mainShowsHighSWR, squelchTag: viewModel.rigState.mainSquelchTag)
        }
    }

    /// Same SUB | MAIN columns as the VFO boxes above, so each strip sits
    /// under its own receiver.
    private func channelStrips(stacked: Bool) -> some View {
        RigRow(stacked: stacked) {
            ChannelStrip(
                label: "SUB",
                smeterDb: viewModel.rigState.subSmeterDb,
                txReadings: nil,
                ptt: viewModel.rigState.ptt,
                volume: $subAudioVolume,
                squelchThreshold: $subAudioSquelchThreshold,
                isMuted: viewModel.isSubAudioMuted,
                engine: viewModel.subAudioEngine,
                onToggleMute: viewModel.toggleSubAudioMuted
            )
            ChannelStrip(
                label: "MAIN",
                smeterDb: viewModel.rigState.smeterDb,
                txReadings: MeterReadings(powerWatts: viewModel.rigState.powerWatts, swr: viewModel.rigState.swr, tx: viewModel.rigState.txMeters),
                ptt: viewModel.rigState.ptt,
                volume: $mainAudioVolume,
                squelchThreshold: $mainAudioSquelchThreshold,
                isMuted: viewModel.isMainAudioMuted,
                engine: viewModel.audioEngine,
                onToggleMute: viewModel.toggleMainAudioMuted
            )
        }
    }

    /// The MENU window's content. S.LIST/M.LIST swap the Mac's APRS lists
    /// in for the grid, inside the window.
    private var menuGrid: some View {
        MenuPageView<RigClientViewModel>(showsPagePicker: false, onShowAPRSList: { aprsListKind = $0 })
            .frame(minHeight: aprsListKind == nil ? nil : 520, alignment: .top)
            .aprsListPane(
                kind: $aprsListKind,
                stations: viewModel.aprsList?.stations ?? [],
                messages: viewModel.aprsList?.messages ?? [],
                onClearHistory: nil
            )
    }

    /// The buttons for the floating windows, on their own line under PTT.
    private var windowButtons: some View {
        WindowButtonRow {
            CWKeyArmedButton(isShowing: $showingCWKey)
            WindowButton(title: "FILTER", isShowing: $showingFilters,
                         showLabel: "filterWindow.show", hideLabel: "filterWindow.hide")
            WindowButton(title: "SDR", isShowing: $showingSDR,
                         showLabel: "sdrPane.show", hideLabel: "sdrPane.hide")
            WindowButton(title: "CW", isShowing: $showingCW,
                         showLabel: "common.showTheCwDecoder", hideLabel: "common.hideTheCwDecoder")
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

    @ViewBuilder
    private func transmitRow(stacked: Bool) -> some View {
        TransmitRow(stacked: stacked, state: viewModel.rigState) {
            PTTButton(
                isTransmitting: viewModel.isTransmitting || viewModel.rigState.ptt,
                blockReason: tune.isTuning ? String(localized: "tuneButton.pressToStop") : transmitBlockReason,
                onPress: viewModel.startTransmit,
                onRelease: viewModel.stopTransmit
            )
        } lock: {
            transmitEnabledIndicator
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

    /// The Mac's Enable Transmit, where the Pi-direct screen has its own
    /// lock button: locked (gray) blocks PTT, MOX, ANT TUNE and CW sending
    /// for every client; unlocked (red) allows them. Tapping it sets the
    /// Mac's toggle (`.setTransmitEnabled`, user decision 2026-10-14 — lock
    /// and unlock both); the button follows the state the Mac echoes back.
    private var transmitEnabledIndicator: some View {
        let enabled = viewModel.rigState.transmitEnabled
        return TransmitLockButton(isEnabled: enabled) {
            viewModel.send(.setTransmitEnabled(!enabled))
        }
        .accessibilityLabel(enabled ? "content.transmitEnabledOnThe" : "content.transmitDisabledOnThe")
    }

    /// Scan/Skip, V/M, split, swap and audio-channel override — the same buttons,
    /// in the same order, as the Pi-direct screen's top row. Unlike Pi
    /// direct, swap and V/M stay enabled while the rig scans: the hub stops
    /// the scan first (`HubService.memoryScanStop`). The speaker button is
    /// the Mac's own override (`HubService.audioChannelsSwapped`), which
    /// also decides what the relayed MAIN/SUB audio is.
    private var rigButtons: some View {
        let state = viewModel.rigState
        let audioSwapped = state.audioChannelsSwapped == true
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
            .disabled(state.vfoMemoryMode == nil && state.subVfoMemoryMode == nil)

            SplitButtons(state: state, send: viewModel.send, quickSplit: viewModel.quickSplit)

            Button {
                viewModel.send(.swapActiveVFO)
            } label: {
                Image(systemName: "arrow.left.arrow.right")
            }
            .accessibilityLabel("common.swapMainAndSub")

            Button {
                viewModel.send(.setAudioChannelsSwapped(!audioSwapped))
            } label: {
                Image(systemName: "speaker.wave.2")
                    .foregroundStyle(audioSwapped ? Color.white : Color.primary)
            }
            .tint(audioSwapped ? .orange : nil)
            // nil: a hub from before this override was on the wire.
            .disabled(state.audioChannelsSwapped == nil)
            .accessibilityLabel(audioSwapped ? "common.audioChannelsSwappedTap" : "common.swapAudioChannels")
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

    /// Mirrors `HubService.send(_:)`'s TX gate (transmit-enabled toggle AND
    /// inside an amateur allocation) so the PTT button visibly reflects why
    /// a press won't do anything — the real enforcement happens on the Mac
    /// hub regardless, since every command here goes out over the
    /// WebSocket, but a silent no-op with no visual cue would be confusing.
    private var transmitBlockReason: String? {
        guard viewModel.rigState.transmitEnabled else { return String(localized: "content.transmitDisabledOnTheMac") }
        guard BandPlan.band(containing: viewModel.rigState.frequencyHz) != nil else {
            return String(localized: "common.transmitDisabledOutsideAn")
        }
        return nil
    }

    /// Replaces the old "Connect" button + separate tap-to-disconnect
    /// status text with a single button whose label and color reflect
    /// `connectionState`, same pattern as Mac's `ContentView`.
    private var connectButton: some View {
        Button {
            if tune.isTuning {
                tune.stop()
                Task {
                    try? await Task.sleep(for: .milliseconds(500))
                    viewModel.disconnect()
                }
            } else if viewModel.connectionState == .connected {
                viewModel.disconnect()
            } else {
                viewModel.connect(toHost: host)
            }
        } label: {
            Text(viewModel.connectionState == .connected ? "common.connected" : "common.disconnected")
                .font(.headline)
                .lineLimit(1)
                .minimumScaleFactor(0.7)
                .padding(.horizontal, 12)
                .padding(.vertical, 6)
                .fixedSize()
                .background(viewModel.connectionState == .connected ? Color.green : Color.red)
                .foregroundStyle(Color.white)
                .clipShape(RoundedRectangle(cornerRadius: 6))
        }
        .buttonStyle(.plain)
        .disabled(viewModel.connectionState != .connected && host.isEmpty)
    }

}

#Preview {
    ContentView()
        .environmentObject(RigClientViewModel())
        .environmentObject(PiDirectViewModel(logSubsystem: "com.ftx1remote.ipad"))
        .environmentObject(DemoSession())
        .environmentObject(SDRModels(hub: RigClientViewModel(), piDirect: PiDirectViewModel(logSubsystem: "com.ftx1remote.ipad")))
}
