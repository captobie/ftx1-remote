import CoreGraphics
import FTX1Core
import SwiftUI

/// Which `AudioCaptureEngine` frame `ScopeDisplayView` shows — both are
/// always being produced (see `AudioCaptureFrame`), so switching is just a
/// selection change, no capture restart.
enum ScopeDisplayMode: String {
    case waterfall
    case oscilloscope
    case off

    /// The `@AppStorage` key `ContentView` persists the selection under.
    static let storageKey = "ui.scopeDisplayMode"

    /// The persisted selection as of right now — what `ContentView`'s
    /// `@AppStorage` would read. `HubService` uses this at init so
    /// `AudioCaptureEngine` starts out matching the saved setting even
    /// before (or without) a window ever appearing; live changes are
    /// forwarded by `ContentView` via `HubService.setScopeDisplayMode`.
    static var persisted: ScopeDisplayMode {
        UserDefaults.standard.string(forKey: storageKey).flatMap(ScopeDisplayMode.init(rawValue:)) ?? .waterfall
    }
}

/// Dense multi-pane control UI (see repo root CLAUDE.md) — still growing.
struct ContentView: View {
    @EnvironmentObject private var hub: HubService
    @Environment(\.openWindow) private var openWindow
    @State private var isPTTPressed = false
    /// View → Show/Hide Tool Buttons (`FTX1RemoteMacApp`), on by default.
    static let showToolButtonsKey = "ui.showToolButtons"
    @AppStorage(ContentView.showToolButtonsKey) private var showToolButtons = true
    @AppStorage(ScopeDisplayMode.storageKey) private var scopeDisplayMode: ScopeDisplayMode = .waterfall
    /// Settings → Appearance → S-Meter: lighted (default), unlighted or digital.
    @AppStorage(AppearanceSettings.sMeterStyleKey) private var sMeterStyle: SMeterStyle = .lighted
    /// Settings → Appearance's theme, for the filter block's panel and the
    /// buttons that only show "on" under a theme.
    @Environment(\.appTheme) private var appTheme

    /// Height of the waterfall/oscilloscope, matching the S-meters
    /// (`meterWidth` at `SMeterView`'s 280:120 aspect) since they share a row.
    private let scopeHeight: CGFloat = 190 * 120 / 280
    /// Width of each VFO's S-meter; its height follows from `SMeterView`'s
    /// fixed aspect ratio (280:120 Main, cropped for Sub).
    private let meterWidth: CGFloat = 190

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack {
                connectButton
                // The Tools menu's windows as buttons too, like the Windows
                // app's top row (the menu stays). Right after Connect so they
                // don't move when the connection labels below change width.
                if showToolButtons {
                    ToolWindowButtons(hub: hub)
                        .padding(.leading, 8)
                }
                if case .failed(let problem) = hub.connectionState {
                    ConnectionProblemLabel(problem: problem)
                }
                // The Connect button shows whether the app is connected, so
                // the rigctld process state appears only when it failed to
                // start: that message (too old, another rig model…) isn't
                // shown anywhere else. Local mode only — nothing is spawned
                // in .remote mode (see HubService.startRigctld()).
                if RigctldSettings.activeConnectionMode == .local,
                   case .failed(let message) = hub.rigctldProcessState {
                    Text("content.failed \(message)")
                        .themedSecondaryForeground()
                }
                Spacer()
            }

            // A Grid so each VFO's meter/audio row shares a column with its
            // VFO box (Sub left, Main right) and the waterfall/oscilloscope
            // sits between the two meters. The middle column's top line
            // (V/M, swap, room for more buttons later) is top-aligned with
            // the VFO boxes; the scope mode buttons sit below it.
            Grid(horizontalSpacing: 12, verticalSpacing: 6) {
                GridRow(alignment: .top) {
                    subVFOBox
                    // The rig buttons share the scope buttons' column, so
                    // they start at Waterfall's left edge and end at Off's
                    // right, spread evenly between.
                    VStack(spacing: 8) {
                        HStack(spacing: 0) {
                            vmToggleButton
                            Spacer(minLength: 8)
                            txSideButton
                            Spacer(minLength: 8)
                            splitButton
                            Spacer(minLength: 8)
                            vfoSwapButton
                            Spacer(minLength: 8)
                            audioChannelSwapButton
                        }
                        VStack(spacing: 4) {
                            scopeDisplayModeButtons
                            // Under Waterfall: the same three equal
                            // columns.
                            HStack(spacing: 4) {
                                memoryListButton
                                memoryScanButton
                                memoryScanSkipButton
                            }
                        }
                    }
                    VFODisplayBox(label: "MAIN", frequencyHz: hub.rigState.frequencyHz, isActive: true, mode: hub.rigState.mode.displayName, txRxLabel: hub.rigState.mainTxRxLabel, callsign: hub.rigState.mode == .c4fm ? hub.rigState.c4fmCallsign : (hub.rigState.aprsActive ? hub.rigState.aprsLastCallsign : nil), reflector: hub.rigState.mode == .c4fm ? hub.rigState.c4fmReflector : nil, aprsActive: hub.rigState.aprsActive, onSetFrequency: { hub.send(.setFrequency(hz: $0)) }, vfoMemoryMode: hub.rigState.vfoMemoryMode, memoryChannel: hub.rigState.memoryChannel, memoryChannelTag: hub.rigState.memoryChannelTag, onSetMemoryChannel: { hub.send(.setMemoryChannel($0)) }, onStepMemoryChannel: { hub.send(.stepMemoryChannel(up: $0)) }, memoryScan: hub.rigState.memoryScan(on: .main), currentMode: hub.rigState.mode, onSetMode: { hub.send(.setMode($0)) }, showsModeMenu: true, clarifier: hub.rigState.mainClarifier, highSWR: hub.rigState.mainShowsHighSWR, squelchTag: hub.rigState.mainSquelchTag)
                }
                GridRow(alignment: .top) {
                    channelControls(isSub: true)
                    HStack(spacing: 8) {
                        zoomControls
                        // `hub.scopeFrames` is a plain `let` on HubService, not
                        // `@Published` state, so reading it here adds no
                        // dependency — only ScopeDisplayView observes the
                        // store's per-frame updates (see ScopeFrameStore).
                        ScopeDisplayView(frames: hub.scopeFrames, mode: scopeDisplayMode, isActive: hub.connectionState == .connected)
                            .frame(maxWidth: .infinity)
                    }
                    .frame(height: scopeHeight)
                    channelControls(isSub: false)
                }
            }

            // PTT and the rig's status lamps (Mac only: just its hub
            // reads all of them).
            TrailingAccessoryLayout(spacing: 12, minimumLeadingWidth: 160) {
                pttButton
                statusLampBox
            }

            HStack(spacing: 16) {
                Picker("common.band", selection: bandBinding) {
                    Section("common.amateur") {
                        ForEach(BandPlan.all, id: \.name) { band in
                            Text(band.name).tag(band.name)
                        }
                    }
                    Section("common.broadcast") {
                        ForEach(GeneralCoverageSegments.all.filter { $0.category == .broadcast }, id: \.name) { segment in
                            Text(segment.name).tag(segment.name)
                        }
                    }
                    Section("common.utility") {
                        ForEach(GeneralCoverageSegments.all.filter { $0.category == .utility }, id: \.name) { segment in
                            Text(segment.name).tag(segment.name)
                        }
                    }
                }
                .pickerStyle(.menu)
                // Sized to its label and longest band name: a fixed width
                // truncated the band once the label got longer.
                .fixedSize()

                Picker("common.mode", selection: modeBinding) {
                    ForEach(RigMode.allCases.filter { $0 != .unknown }, id: \.self) { mode in
                        Text(mode.displayName).tag(mode)
                    }
                }
                .pickerStyle(.segmented)

                TuneButton(tune: hub.tuneTone, blockReason: hub.tuneTone.blockReason)
            }

            // Filter block: the rig's MAIN-knob function-menu controls in
            // two rows (kept off the Band/Mode row above since that one is
            // full at the default window width) with the Filter Function
            // Display on the right spanning both. Row 1: WIDTH, SHIFT.
            // Row 2: CONTOUR-or-APF (one slot, face picked by mode), N/W
            // (narrow), NOTCH. Rows left-aligned so later controls append.
            // The MAIN/SUB selector sits just left of the display and picks
            // which receiver the controls and the display address.
            HStack(alignment: .center, spacing: 16) {
                VStack(alignment: .leading, spacing: 8) {
                    HStack(spacing: 16) {
                        FilterWidthControl<HubService>()
                        IFShiftControl<HubService>()
                        Spacer()
                    }
                    HStack(spacing: 16) {
                        ContourAPFControl<HubService>()
                        NarrowControl<HubService>()
                        IFNotchControl<HubService>()
                        Spacer()
                    }
                    // Row 3: the clarifier of the same side.
                    HStack(spacing: 16) {
                        ClarifierControl<HubService>()
                        Spacer()
                    }
                }
                FilterSideSelector<HubService>()
                FilterDisplayHost(frames: hub.scopeFrames, scopeMode: scopeDisplayMode)
            }
            .padding(12)
            .background(
                RoundedRectangle(cornerRadius: 8)
                    .fill(appTheme?.theme.panelBackground?.style ?? AnyShapeStyle(Color.clear))
            )
            .overlay(
                RoundedRectangle(cornerRadius: 8)
                    .strokeBorder(Color.secondary.opacity(0.3), lineWidth: 1)
            )

            MenuPageView<HubService>()
        }
        .padding(40)
        // The window's minimum without measuring the content on every
        // update (see `fixedWindowMinimum`).
        .fixedWindowMinimum(width: 560, height: 360)
        // Forwarded rather than read by HubService directly: @AppStorage is
        // what makes this view track the setting, and the engine needs to
        // hear about changes too (see HubService.setScopeDisplayMode).
        .onChange(of: scopeDisplayMode) {
            hub.setScopeDisplayMode(scopeDisplayMode)
        }
    }

    /// Momentary press-and-hold, not a toggle — keys on press-down and
    /// unkeys on release, matching how PTT actually works. A plain
    /// `Button` only fires on release, so this uses a zero-distance
    /// `DragGesture` instead (fires `onChanged` immediately on press,
    /// `onEnded` on release; works the same for a mouse click as it does
    /// for touch). `isPTTPressed` guards against sending `.setPTT(true)`
    /// repeatedly while `onChanged` keeps firing during the hold.
    /// Swaps which of Main/Sub is the active VFO — the rig's own physical
    /// A/B button, over CAT. `VFODisplayBox`'s existing live-state bindings
    /// (`rigState.frequencyHz`/`.secondaryFrequencyHz`) already relabel
    /// which box shows which frequency once the active VFO changes, so this
    /// button is the entire feature — no other display logic needed.
    private var vfoSwapButton: some View {
        Button {
            hub.send(.swapActiveVFO)
        } label: {
            Image(systemName: "arrow.left.arrow.right")
        }
        .buttonStyle(ThemedButtonStyle())
    }

    /// Moves the transmitter between MAIN and SUB (raw "FT", see
    /// `RigState.txSide`); the caption shows the side currently transmitting.
    private var txSideButton: some View {
        Button {
            hub.send(.setTXSide(hub.rigState.txSide == .sub ? .main : .sub))
        } label: {
            Text(hub.rigState.txSide == .sub ? "TX:SUB" : "TX:MAIN")
                .font(.caption)
        }
        .buttonStyle(ThemedButtonStyle())
        .help("content.switchTheTransmitSide")
    }

    /// The left box: the SUB receiver, or in split the rig's split TX VFO
    /// — "FB" with MAIN's mode, no memory channel, frequency entry writes
    /// "FB" (rig-confirmed 2026-10-31; see `RigState.splitEnabled`).
    @ViewBuilder
    private var subVFOBox: some View {
        if hub.rigState.splitEnabled == true {
            VFODisplayBox(label: "SPLIT", frequencyHz: hub.rigState.secondaryFrequencyHz, isActive: true, mode: hub.rigState.mode.displayName, txRxLabel: hub.rigState.subTxRxLabel, onSetFrequency: { hub.send(.setSecondaryFrequency(hz: $0)) }, clarifier: hub.rigState.splitTransmitClarifier, highSWR: hub.rigState.subShowsHighSWR)
        } else {
            VFODisplayBox(label: "SUB", frequencyHz: hub.rigState.secondaryFrequencyHz, isActive: hub.rigState.singleReceive != true, mode: hub.rigState.secondaryMode?.displayName ?? "—", txRxLabel: hub.rigState.subTxRxLabel, callsign: hub.rigState.secondaryMode == .c4fm ? hub.rigState.c4fmCallsign : (hub.rigState.aprsSubActive ? hub.rigState.aprsSubLastCallsign : nil), reflector: hub.rigState.secondaryMode == .c4fm ? hub.rigState.c4fmReflector : nil, aprsActive: hub.rigState.aprsSubActive, onSetFrequency: { hub.send(.setSecondaryFrequency(hz: $0)) }, vfoMemoryMode: hub.rigState.subVfoMemoryMode, memoryChannel: hub.rigState.subMemoryChannel, memoryChannelTag: hub.rigState.subMemoryChannelTag, onSetMemoryChannel: { hub.send(.setSubMemoryChannel($0)) }, onStepMemoryChannel: { hub.send(.stepSubMemoryChannel(up: $0)) }, memoryScan: hub.rigState.memoryScan(on: .sub), currentMode: hub.rigState.secondaryMode, onSetMode: { hub.send(.setSecondaryMode($0)) }, showsModeMenu: true, clarifier: hub.rigState.subClarifier, highSWR: hub.rigState.subShowsHighSWR, squelchTag: hub.rigState.subSquelchTag)
        }
    }

    /// SPLIT on/off (raw "ST", see `RigState.splitEnabled`): receive on
    /// MAIN, transmit on the split TX VFO. The chevron beside it is quick
    /// split — split on, then the TX VFO to MAIN's frequency plus an offset
    /// (`HubService.quickSplit`). Both refused while transmitting.
    private var splitButton: some View {
        let isOn = hub.rigState.splitEnabled == true
        return HStack(spacing: 2) {
            Button {
                hub.send(.setSplit(!isOn))
            } label: {
                Text("SPLIT")
                    .font(.caption)
                    .fontWeight(isOn ? .bold : .regular)
            }
            .buttonStyle(ThemedButtonStyle(isOn: isOn, prominentWhenOn: false))
            .disabled(!hub.canChangeSplit)
            .help("content.splitHelp")
            Menu {
                ForEach(Self.quickSplitOffsetsKHz, id: \.self) { kHz in
                    if kHz > 0 {
                        Button("content.quickSplitUp \(kHz)") { hub.quickSplit(offsetHz: kHz * 1000) }
                    } else {
                        Button("content.quickSplitDown \(-kHz)") { hub.quickSplit(offsetHz: kHz * 1000) }
                    }
                }
            } label: {
                Image(systemName: "chevron.down")
                    .font(.caption2)
                    .accessibilityLabel(Text("content.quickSplit"))
            }
            .menuStyle(.button)
            .menuIndicator(.hidden)
            .fixedSize()
            .disabled(!hub.canQuickSplit)
            .help("content.quickSplitHelp")
        }
    }

    /// Quick split offsets, kHz: the usual "up 1"/"up 5" and friends.
    private static let quickSplitOffsetsKHz = [1, 2, 3, 5, 10, -1, -5]

    /// Manual override for which physical audio channel (L/R) plays under
    /// the Main/Sub controls — see `HubService.audioChannelsSwapped`. The
    /// app tracks swaps on its own, but the rig has no readout of the true
    /// mapping, so this is the escape hatch when the tracked state has
    /// drifted (a front-panel swap made while the app wasn't running).
    /// Highlighted while the channels are swapped relative to the default.
    private var audioChannelSwapButton: some View {
        Button {
            hub.toggleAudioChannelsSwapped()
        } label: {
            Image(systemName: "hifispeaker.2")
                .foregroundStyle(audioSwapIconColor)
                .padding(.horizontal, 2)
        }
        .buttonStyle(ThemedButtonStyle(isOn: hub.audioChannelsSwapped, prominentWhenOn: false))
        .tint(hub.audioChannelsSwapped ? .orange : nil)
        .help(hub.audioChannelsSwapped
              ? "content.audioChannelsAreSwapped"
              : "content.swapWhichAudioChannel")
    }

    /// The rig's V/M (VFO vs Memory, raw "VM") for either receiver: a
    /// menu of MAIN and SUB (`VFOMemoryMenuItems`), each sending that
    /// side's opposite mode as an explicit target rather than a blind
    /// toggle (see git history on the "PR"/MIC EQ "backwards toggle" bug).
    /// SUB is greyed in split and single-receive display. Bold and "on"
    /// while either side is in a memory mode.
    private var vmToggleButton: some View {
        let anyMemory = VFOMemoryMenuItems.anyMemory(hub.rigState)
        return Menu {
            VFOMemoryMenuItems(state: hub.rigState, send: hub.send)
        } label: {
            Text("V/M")
                .font(.caption)
                .fontWeight(anyMemory ? .bold : .regular)
        }
        .menuStyle(.button)
        .menuIndicator(.hidden)
        .fixedSize()
        .buttonStyle(ThemedButtonStyle(isOn: anyMemory, prominentWhenOn: false))
    }

    /// White on the orange tint while swapped; a theme's button face
    /// brings its own text colour.
    private var audioSwapIconColor: AnyShapeStyle {
        if appTheme?.theme.stylesButtons == true { return AnyShapeStyle(.foreground) }
        return AnyShapeStyle(hub.audioChannelsSwapped ? Color.white : Color.primary)
    }

    /// The theme's caption colour, else `.secondary`.
    private var secondaryStyle: AnyShapeStyle {
        Color(themeHex: appTheme?.theme.secondaryText).map(AnyShapeStyle.init) ?? AnyShapeStyle(.secondary)
    }

    /// `HubService.send(_:)`'s TX gate (Enable Transmit, the amateur
    /// bands, license privileges) so the button visibly reflects why a
    /// press won't do anything, rather than silently no-opping.
    private var canTransmit: Bool { hub.transmitBlockReason == nil }

    private var pttButton: some View {
        Text(hub.rigState.ptt ? "TRANSMITTING" : "PTT")
            .font(.headline)
            .frame(maxWidth: .infinity)
            .padding(.vertical, 10)
            .background(hub.rigState.ptt ? Color.red : Color.gray.opacity(0.25))
            .foregroundStyle(hub.rigState.ptt ? Color.white : Color.primary)
            .clipShape(RoundedRectangle(cornerRadius: 8))
            .opacity(canTransmit ? 1 : 0.4)
            .help(hub.transmitBlockReason ?? "")
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { _ in
                        guard !isPTTPressed, canTransmit else { return }
                        isPTTPressed = true
                        hub.setVoicePTT(true)
                    }
                    .onEnded { _ in
                        isPTTPressed = false
                        hub.setVoicePTT(false)
                    }
            )
            .alert(hub.voicePTTProblem ?? "", isPresented: Binding(
                get: { hub.voicePTTProblem != nil },
                set: { if !$0 { hub.voicePTTProblem = nil; isPTTPressed = false } }
            )) {}
    }

    /// The status lamps in a box like the filter block's, as tall as the
    /// PTT button beside it.
    private var statusLampBox: some View {
        RigStatusStrip(items: RigStatusItem.items(for: hub.rigState))
            .padding(.horizontal, 8)
            .padding(.vertical, 6)
            .frame(maxHeight: .infinity)
            .background(
                RoundedRectangle(cornerRadius: 8)
                    .fill(appTheme?.theme.panelBackground?.style ?? AnyShapeStyle(Color.clear))
            )
            .overlay(
                RoundedRectangle(cornerRadius: 8)
                    .strokeBorder(Color.secondary.opacity(0.3), lineWidth: 1)
            )
    }

    private var scopeDisplayModeButtons: some View {
        HStack(spacing: 4) {
            scopeDisplayModeButton(String(localized: "content.waterfall"), mode: .waterfall)
            scopeDisplayModeButton(String(localized: "content.oscilloscope"), mode: .oscilloscope)
            scopeDisplayModeButton(String(localized: "content.off"), mode: .off)
        }
    }

    /// Opens the memory list window (`MemoryListView`).
    private var memoryListButton: some View {
        Button {
            openWindow(id: "memory-list")
        } label: {
            Text("content.memList")
                .font(.caption)
                .lineLimit(1)
                .minimumScaleFactor(0.7)
                .frame(maxWidth: .infinity)
                .padding(.vertical, 4)
        }
        .buttonStyle(ThemedTileButtonStyle())
    }

    /// Starts the rig's memory scan (upward) — a menu to pick MAIN or SUB —
    /// or, while one runs, stops it ("Stop MAIN"/"Stop SUB"). See
    /// `RigCommand.setMemoryScan`. A side is offered only in its Memory
    /// mode, where "SC" is a memory scan (`RigState.canStartMemoryScan`).
    @ViewBuilder
    private var memoryScanButton: some View {
        let isConnected = hub.connectionState == .connected
        if let side = activeMemoryScanSide {
            Button {
                hub.send(.setMemoryScan(.off, side: side))
            } label: {
                memoryScanLabel(String(localized: "content.stop \(side.displayName)"))
            }
            .buttonStyle(ThemedTileButtonStyle(isOn: true))
            .disabled(!isConnected)
            .help("common.stopTheMemoryScan \(side.displayName)")
        } else {
            let canStartAny = FilterSide.allCases.contains { hub.rigState.canStartMemoryScan(on: $0) }
            Menu {
                // SUB first, matching the VFO boxes' left-to-right order.
                ForEach([FilterSide.sub, .main], id: \.self) { side in
                    Button("common.scan \(side.displayName)") { hub.send(.setMemoryScan(.up, side: side)) }
                        .disabled(!hub.rigState.canStartMemoryScan(on: side))
                }
            } label: {
                ThemedTile {
                    memoryScanLabel(String(localized: "content.scan"))
                }
            }
            .menuStyle(.button)
            .menuIndicator(.hidden)
            .buttonStyle(.plain)
            .disabled(!isConnected || !canStartAny)
            .help("content.scanMAINsOrSUBs")
        }
    }

    /// The side whose memory scan is running or paused, nil when none is.
    private var activeMemoryScanSide: FilterSide? {
        let state = hub.rigState.memoryScan
        return state == .scanning || state == .paused ? (hub.rigState.memoryScanSide ?? .main) : nil
    }

    private func memoryScanLabel(_ title: String) -> some View {
        Text(title)
            .font(.caption)
            .lineLimit(1)
            .minimumScaleFactor(0.7)
            .frame(maxWidth: .infinity)
            .padding(.vertical, 4)
    }

    /// Moves a paused memory scan on past the busy channel, whichever side
    /// it's on.
    private var memoryScanSkipButton: some View {
        Button(action: hub.skipMemoryScanChannel) {
            memoryScanLabel(String(localized: "common.skip"))
        }
        .buttonStyle(ThemedTileButtonStyle())
        .disabled(hub.connectionState != .connected || hub.rigState.memoryScan != .paused)
        .help("common.resumeTheScanPast")
    }

    private func scopeDisplayModeButton(_ title: String, mode: ScopeDisplayMode) -> some View {
        let isSelected = scopeDisplayMode == mode
        return Button {
            scopeDisplayMode = mode
        } label: {
            Text(title)
                .font(.caption)
                .lineLimit(1)
                .minimumScaleFactor(0.7)
                .frame(maxWidth: .infinity)
                .padding(.vertical, 4)
        }
        .buttonStyle(ThemedTileButtonStyle(isOn: isSelected))
    }

    /// Generic over which channel it mutes — `scopeDisplayModeButtons`
    /// always shows both, side by side.
    private func channelMuteButton(label: String, isMuted: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(label)
                .font(.caption2)
                .lineLimit(1)
                .minimumScaleFactor(0.7)
                .frame(maxWidth: .infinity)
                .padding(.vertical, 4)
        }
        .buttonStyle(ThemedTileButtonStyle(isOn: isMuted, onColor: .red))
    }

    /// One VFO's meter and audio playback controls, laid out under its VFO
    /// box: the S-meter on the left, Mute plus horizontal SQL/VOL sliders
    /// (see `HubService.mainAudioVolume`/`.mainSquelchThreshold` and the Sub
    /// equivalents) on the right. The sliders exist because the squelch
    /// default (0.02) gated quiet-but-real audio out with no Mac-side way
    /// to adjust it; Sub's are shown in both `.local` and `.remote` (Sub
    /// capture works in both when the input device is stereo — otherwise
    /// they're just inert, see `HubService.isSubAudioMuted`). Independent of
    /// the waterfall/oscilloscope, which mute/volume don't affect.
    private func channelControls(isSub: Bool) -> some View {
        HStack(alignment: .top, spacing: 10) {
            SMeterView(
                smeterDb: isSub ? hub.rigState.subSmeterDb : hub.rigState.smeterDb,
                swr: hub.rigState.swr,
                ptt: hub.rigState.ptt,
                powerWatts: hub.rigState.powerWatts,
                txMeters: hub.rigState.txMeters,
                isSub: isSub,
                transmits: isSub == hub.rigState.subTransmits,
                style: sMeterStyle
            )
            .frame(width: meterWidth, height: meterWidth * 120 / 280)
            VStack(spacing: 4) {
                if isSub {
                    channelMuteButton(label: String(localized: "content.mute"), isMuted: hub.isSubAudioMuted, action: hub.toggleSubAudioMuted)
                    horizontalSlider(value: subSquelchBinding, label: "SQL", range: 0...Self.squelchDisplayRange)
                    horizontalSlider(value: subVolumeBinding, label: "VOL")
                } else {
                    channelMuteButton(label: String(localized: "content.mute"), isMuted: hub.isMainAudioMuted, action: hub.toggleMainAudioMuted)
                    horizontalSlider(value: mainSquelchBinding, label: "SQL", range: 0...Self.squelchDisplayRange)
                    horizontalSlider(value: mainVolumeBinding, label: "VOL")
                }
            }
            .frame(maxWidth: .infinity)
        }
        .frame(maxWidth: .infinity)
    }

    /// Upper bound of the squelch slider's *displayed* range — chosen to
    /// give useful resolution around real quieting-dip/static-floor values
    /// (~0.001-0.08 in the 2026-09-08 hardware capture `SquelchGate`'s
    /// design is based on), not the old 0...0.2 loudness-threshold range.
    /// Shared by Main and Sub — no evidence yet Sub needs a different range.
    private static let squelchDisplayRange: Float = 0.05

    /// `SquelchGate.threshold` is now "how close to true silence counts as
    /// quieting" — *smaller* is stricter (see its doc comment). That reads
    /// backwards on a slider, where raising it should tighten the squelch
    /// like a normal radio's knob, so this inverts the displayed position:
    /// dragging up lowers the stored threshold (stricter), dragging down
    /// raises it (more lenient).
    private var mainSquelchBinding: Binding<Float> {
        Binding(
            get: { Self.squelchDisplayRange - hub.mainSquelchThreshold },
            set: { hub.mainSquelchThreshold = Self.squelchDisplayRange - $0 }
        )
    }

    private var subSquelchBinding: Binding<Float> {
        Binding(
            get: { Self.squelchDisplayRange - hub.subSquelchThreshold },
            set: { hub.subSquelchThreshold = Self.squelchDisplayRange - $0 }
        )
    }

    private var mainVolumeBinding: Binding<Float> {
        Binding(get: { hub.mainAudioVolume }, set: { hub.mainAudioVolume = $0 })
    }

    private var subVolumeBinding: Binding<Float> {
        Binding(get: { hub.subAudioVolume }, set: { hub.subAudioVolume = $0 })
    }

    private func horizontalSlider(value: Binding<Float>, label: String, range: ClosedRange<Float> = 0...1) -> some View {
        HStack(spacing: 6) {
            Text(label)
                .font(.caption2)
                .themedSecondaryForeground()
                .frame(width: 26, alignment: .leading)
            Slider(value: value, in: range)
                .controlSize(.small)
        }
    }

    /// Adjusts whichever display `scopeDisplayMode` currently shows — the
    /// waterfall's color-zoom and the oscilloscope's vertical scale are
    /// independent settings (`HubService.waterfallZoom`/`oscilloscopeZoom`),
    /// this just routes the same pair of arrows to whichever one is active
    /// rather than showing four buttons at once. Dimmed and inert while
    /// `.off` — nothing to zoom, but keeps the same width reserved so the
    /// row doesn't jump when switching modes.
    private var zoomControls: some View {
        VStack(spacing: 4) {
            zoomButton(systemImage: "chevron.up") { stepZoom(up: true) }
            Text(zoomLabel)
                .font(.caption2)
                .themedSecondaryForeground()
                .monospacedDigit()
            zoomButton(systemImage: "chevron.down") { stepZoom(up: false) }
        }
        .frame(width: 28)
        .opacity(scopeDisplayMode == .off ? 0.3 : 1)
        .disabled(scopeDisplayMode == .off)
    }

    private func zoomButton(systemImage: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: systemImage)
                .font(.caption)
                .frame(width: 24, height: 20)
        }
        .buttonStyle(ThemedTileButtonStyle())
    }

    private func stepZoom(up: Bool) {
        switch scopeDisplayMode {
        case .waterfall: hub.stepWaterfallZoom(up: up)
        case .oscilloscope: hub.stepOscilloscopeZoom(up: up)
        case .off: break
        }
    }

    private var zoomLabel: String {
        switch scopeDisplayMode {
        case .waterfall: String(format: "%.1fx", hub.waterfallZoom)
        case .oscilloscope: String(format: "%.1fx", hub.oscilloscopeZoom)
        case .off: "—"
        }
    }

    /// Falls back to the first band in the plan if the active frequency
    /// isn't within any known band (e.g. rigctld hasn't reported yet).
    private var bandBinding: Binding<String> {
        Binding(
            get: { hub.rigState.band ?? BandPlan.all.first?.name ?? "" },
            set: { hub.send(.setBand($0)) }
        )
    }

    private var modeBinding: Binding<RigMode> {
        Binding(
            get: { hub.rigState.mode },
            set: { hub.send(.setMode($0)) }
        )
    }

    /// Replaces the old rigctld on/off `Toggle` with a button whose label
    /// and color reflect `connectionState` (what the user actually cares
    /// about — is the app talking to the rig), while its tap action still
    /// starts/stops the rigctld process itself, same as the toggle did.
    private var connectButton: some View {
        Button {
            if isRigctldActive {
                hub.stopRigctld()
            } else {
                hub.startRigctld()
            }
        } label: {
            Text(hub.connectionState == .connected ? "common.connected" : "common.disconnected")
                .font(.headline)
                .padding(.horizontal, 12)
                .padding(.vertical, 6)
                .background(hub.connectionState == .connected ? Color.green : Color.red)
                .foregroundStyle(Color.white)
                .clipShape(RoundedRectangle(cornerRadius: 6))
        }
        .buttonStyle(.plain)
    }

    private var isRigctldActive: Bool {
        hub.isActive
    }

}

#Preview {
    ContentView()
        .environmentObject(HubService())
}


/// The Tools menu's windows (`FTX1RemoteMacApp`'s `CommandMenu`) as a row of
/// buttons beside Connect, in the menu's order — the Windows app's top row.
/// All open while disconnected, like the menu items. Keep the two lists in
/// step when a tool window is added.
private struct ToolWindowButtons: View {
    let hub: HubService
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        HStack(spacing: 6) {
            Menu {
                Button("app.list") { openWindow(id: "aprs-stations") }
                Button("app.messages") { openWindow(id: "aprs-messages") }
                Button("app.map") { openWindow(id: "aprs-map") }
                Divider()
                Button("aprsTransmit.beaconNow") { hub.aprsMessaging.beaconNow() }
            } label: {
                Label { Text(verbatim: "APRS") } icon: { Image(systemName: "mappin.and.ellipse") }
            }
            .menuStyle(.button)
            .fixedSize()
            .help("content.tools.aprsHelp")

            tool("FT8", icon: "waveform", window: "ft8", help: "content.tools.ft8Help")
            tool("FT4", icon: "waveform", window: "ft4", help: "content.tools.ft4Help")
            tool("CW", icon: "ellipsis", window: "cw", help: "content.tools.cwHelp")
            tool("RTTY/PSK", icon: "text.alignleft", window: "digi", help: "content.tools.digiHelp")
            tool("FreeDV", icon: "mic", window: "freedv", help: "content.tools.freeDVHelp")
            tool("CW Key", icon: "pianokeys", window: "straight-key", help: "content.tools.cwKeyHelp")
            tool("SDR", icon: "antenna.radiowaves.left.and.right", window: "websdr-follow",
                 help: "content.tools.webSDRHelp")
            tool(String(localized: "app.profiles"), icon: "slider.horizontal.3", window: "profiles",
                 help: "content.tools.profilesHelp")
        }
        .labelStyle(.titleAndIcon)
    }

    /// `title` is a radio/product name, shown as is (not a catalog key).
    private func tool(_ title: String, icon: String, window: String, help: LocalizedStringKey) -> some View {
        Button {
            openWindow(id: window)
        } label: {
            Label { Text(verbatim: title) } icon: { Image(systemName: icon) }
        }
        .buttonStyle(ThemedButtonStyle())
        .fixedSize()
        .help(help)
    }
}

/// TUNE: keys a tone for an external auto-tuner (ATU-100 Plus); press again
/// to stop. Its own view so the per-second countdown re-renders only this
/// button, not `ContentView`.
struct TuneButton: View {
    @ObservedObject var tune: TuneTone
    let blockReason: String?

    var body: some View {
        Button {
            tune.toggle()
        } label: {
            Text(tune.isTuning ? "TUNE \(tune.secondsLeft)" : "TUNE")
                .font(.caption)
                .fontWeight(tune.isTuning ? .bold : .regular)
                .monospacedDigit()
        }
        .buttonStyle(ThemedButtonStyle(isOn: tune.isTuning, prominentWhenOn: true))
        .tint(tune.isTuning ? .red : nil)
        .fixedSize()
        .disabled(!tune.isTuning && blockReason != nil)
        .help(helpText)
    }

    private var helpText: String {
        if tune.isTuning { return String(localized: "tune.helpStop") }
        if let reason = blockReason { return reason }
        if let message = tune.message { return message }
        return String(localized: "tune.help \(Int(TuneTone.timeout))")
    }
}

/// Why the rig isn't connected, next to the Connect button — worded by
/// where the fault is (`RigLinkProblem`), since "the Pi is off the
/// tailnet", "rigctld isn't running" and "the radio isn't answering" each
/// need a different fix. The tooltip says what to check.
private struct ConnectionProblemLabel: View {
    let problem: RigLinkProblem

    private var isRemote: Bool { RigctldSettings.activeConnectionMode == .remote }
    private var host: String { RigctldSettings.activeRemoteHost }

    var body: some View {
        Label(message, systemImage: symbol)
            .foregroundStyle(color)
            .lineLimit(1)
            .truncationMode(.tail)
            .help(advice)
    }

    private var message: String {
        switch problem {
        case .hostNotFound:
            isRemote ? String(localized: "connectionProblem.hostNotFound \(host)")
                : String(localized: "connectionProblem.cantReachRigctld")
        case .hostUnreachable:
            isRemote ? String(localized: "connectionProblem.hostUnreachable \(host)")
                : String(localized: "connectionProblem.cantReachRigctld")
        case .rigctldNotRunning:
            isRemote ? String(localized: "connectionProblem.rigctldNotRunningOn \(host)")
                : String(localized: "connectionProblem.rigctldNotRunning")
        case .rigNotResponding:
            isRemote ? String(localized: "connectionProblem.rigNotRespondingOn \(host)")
                : String(localized: "connectionProblem.rigNotResponding")
        case .connectionLost:
            String(localized: "connectionProblem.connectionLost")
        case .other(let description):
            description
        }
    }

    private var advice: String {
        switch problem {
        case .hostNotFound:
            isRemote ? String(localized: "connectionProblem.hostNotFound.advice") : message
        case .hostUnreachable:
            isRemote ? String(localized: "connectionProblem.hostUnreachable.advice") : message
        case .rigctldNotRunning:
            isRemote ? String(localized: "connectionProblem.rigctldNotRunningOn.advice")
                : String(localized: "connectionProblem.rigctldNotRunning.advice")
        case .rigNotResponding:
            isRemote ? String(localized: "connectionProblem.rigNotRespondingOn.advice")
                : String(localized: "connectionProblem.rigNotResponding.advice")
        case .connectionLost, .other:
            message
        }
    }

    private var symbol: String {
        switch problem {
        case .hostNotFound, .hostUnreachable: "network.slash"
        case .rigctldNotRunning: "exclamationmark.triangle"
        case .rigNotResponding: "antenna.radiowaves.left.and.right.slash"
        case .connectionLost: "arrow.triangle.2.circlepath"
        case .other: "exclamationmark.triangle"
        }
    }

    /// Red when the computer running rigctld can't be reached at all,
    /// orange when it can and the fault is behind it.
    private var color: Color {
        problem.isHostProblem ? .red : .orange
    }
}

/// Two views on one line: the first takes whatever width the second, at its
/// own size, leaves over; under `minimumLeadingWidth` the second goes below.
/// A `Layout` rather than `ViewThatFits`, which would recreate the first view
/// on switching — PTT, held, would then never see its release.
private struct TrailingAccessoryLayout: Layout {
    let spacing: CGFloat
    let minimumLeadingWidth: CGFloat

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let frames = frames(width: proposal.width, subviews: subviews)
        return CGSize(width: max(frames.leading.maxX, frames.trailing.maxX),
                      height: max(frames.leading.maxY, frames.trailing.maxY))
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        let frames = frames(width: bounds.width, subviews: subviews)
        for (subview, frame) in zip(subviews, [frames.leading, frames.trailing]) {
            subview.place(at: CGPoint(x: bounds.minX + frame.minX, y: bounds.minY + frame.minY),
                          proposal: ProposedViewSize(frame.size))
        }
    }

    private func frames(width: CGFloat?, subviews: Subviews) -> (leading: CGRect, trailing: CGRect) {
        let trailing = subviews[1].sizeThatFits(.unspecified)
        let available = width.flatMap { $0.isFinite ? $0 : nil } ?? minimumLeadingWidth + spacing + trailing.width
        let beside = available - spacing - trailing.width
        if beside >= minimumLeadingWidth {
            let height = max(subviews[0].sizeThatFits(ProposedViewSize(width: beside, height: nil)).height, trailing.height)
            return (CGRect(x: 0, y: 0, width: beside, height: height),
                    CGRect(x: beside + spacing, y: 0, width: trailing.width, height: height))
        }
        let height = subviews[0].sizeThatFits(ProposedViewSize(width: available, height: nil)).height
        return (CGRect(x: 0, y: 0, width: available, height: height),
                CGRect(x: 0, y: height + 8, width: trailing.width, height: trailing.height))
    }
}
