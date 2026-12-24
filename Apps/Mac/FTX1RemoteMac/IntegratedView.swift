import Combine
import FTX1Core
import SwiftUI

/// Tools → Integrated View: one transceiver made of two radios — the
/// operator's own SDR (Settings → Devices) is the receiver, the FTX-1
/// the transmitter. The receiver is the KiwiSDR or the RTL-SDR
/// (`SDRReceiverChoice`: by default the Kiwi on HF, the RTL-SDR above
/// 30 MHz, by the rig's MAIN frequency); one `LocalSDRModel` drives either,
/// and after Connect a band change moves the session to the other. "Kiwi"
/// below means whichever is receiving. The Kiwi's dial is the receive frequency and the rig's
/// transmitting VFO the transmit frequency, a red marker on the waterfall.
/// `IntegratedLinkMode` says how they move: Locked and Offset run the Kiwi
/// model's own rig link (Follow + Tune rig, never saved —
/// `LocalSDRModel.lockedRigLink` — with `rigOffsetHz` for Offset); Free
/// turns the link off and moves TX through `IntegratedRigControl`.
/// Entering a linked mode keeps TX where it is and moves RX to it.
///
/// Space bar (while the window has the keyboard) is push-to-talk, like the
/// PTT button; both release when the window stops being active.
///
/// Three columns: Receive (the Kiwi's meter, audio and receiver), the
/// waterfall with the dial strip under it, and Transmit (TX meter, PTT,
/// TUNE, RF POWER, Enable Transmit). Each column observes only what it
/// draws: the hub is observed by the transmit column and the dial strip,
/// never by the window root, so a rig poll doesn't re-render the waterfall.
///
/// Its own Kiwi session (one of the Kiwi's channels), never at the same
/// time as the SDR window's (`KiwiSessionArbiter`). Connects only on
/// Connect; closing the window disconnects.
struct IntegratedView: View {
    let hub: HubService
    @StateObject private var sdr: LocalSDRModel
    /// DX cluster spots on the waterfall; off whenever the window opens.
    @StateObject private var spots = DXSpotStore(logSubsystem: "com.ftx1remote.mac")
    @AppStorage(LocalSDRModel.hostKey) private var kiwiHost = ""
    @AppStorage(LocalSDRModel.rtlHostKey) private var rtlHost = ""
    @AppStorage("integrated.receiver") private var receiverChoice: SDRReceiverChoice = .auto
    /// The rig's MAIN frequency is above the KiwiSDR's range; nil until read.
    @State private var rigAboveKiwi: Bool?
    /// Connect was pressed (and not Disconnect since): a band change may move
    /// the session to the other receiver.
    @State private var sessionWanted = false
    /// The address last connected to.
    @State private var targetHost = ""
    /// Why the session ended when the SDR window took the Kiwi over.
    @State private var takeoverNote: String?
    @Environment(\.openSettings) private var openSettings
    @Environment(\.controlActiveState) private var controlActiveState
    /// Held, not observed: only the waterfall's marker layers observe it
    /// (observing it here re-rendered the root, which resubscribed
    /// `onReceive`, which wrote the marker again — an endless update).
    @State private var marker = LocalSDRTransmitMarker()
    @State private var rigControl: IntegratedRigControl
    @AppStorage(IntegratedLinkMode.storageKey) private var linkMode: IntegratedLinkMode = .locked
    @AppStorage(IntegratedLinkMode.offsetKey) private var offsetHz = IntegratedLinkMode.defaultOffsetHz
    @AppStorage(IntegratedAudioOutput.storageKey) private var audioOutput: IntegratedAudioOutput = .kiwiSDR
    @FocusState private var windowFocused: Bool

    init(hub: HubService) {
        self.hub = hub
        _sdr = StateObject(wrappedValue: .mac(hub: hub, audibleSource: .localSDR,
                                              lockedRigLink: true, holdMainWhileMuted: true))
        _rigControl = State(initialValue: IntegratedRigControl(hub: hub))
    }

    private var hasKiwi: Bool { LocalSDRModel.isValidHost(kiwiHost) }
    private var hasRTL: Bool { LocalSDRModel.isValidHost(rtlAddress) }
    private var hasReceiver: Bool { hasKiwi || hasRTL }

    /// Settings → Devices' RTL-SDR as an "rtl_tcp://" address, or "".
    private var rtlAddress: String {
        let host = rtlHost.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !host.isEmpty else { return "" }
        return LocalSDRModel.isRTLHost(host) ? host : LocalSDRModel.rtlScheme + host
    }

    /// The receiver to use now.
    private var receiver: SDRReceiverChoice.Receiver {
        receiverChoice.receiver(
            rigFrequencyHz: rigAboveKiwi.map { $0 ? SDRReceiverChoice.kiwiTopHz + 1 : 1 } ?? 0,
            hasKiwi: hasKiwi, hasRTL: hasRTL,
            current: targetHost.isEmpty ? nil : LocalSDRModel.isRTLHost(targetHost) ? .rtlSDR : .kiwiSDR
        ) ?? .kiwiSDR
    }

    private var receiverName: String { receiver == .rtlSDR ? "RTL-SDR" : "KiwiSDR" }

    private var receiverHost: String {
        receiver == .rtlSDR ? rtlAddress : kiwiHost.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    var body: some View {
        Group {
            if hasReceiver {
                content
            } else {
                ContentUnavailableView {
                    Label("integrated.noKiwi", systemImage: "antenna.radiowaves.left.and.right.slash")
                } description: {
                    Text("integrated.noKiwiDescription")
                } actions: {
                    Button("integrated.openSettings") { openSettings() }
                }
            }
        }
        .navigationTitle(Text("integrated.title"))
        // Hold the space bar to talk (while this window has the keyboard;
        // a focused text field keeps its spaces).
        .focusable()
        .focusEffectDisabled()
        .focused($windowFocused)
        .onKeyPress(.space, phases: [.down, .up]) { press in
            guard hasReceiver else { return .ignored }
            if press.phase == .down { rigControl.pressPTT() } else { rigControl.releasePTT() }
            return .handled
        }
        .onChange(of: controlActiveState) { _, state in
            // A key-up can't arrive once another window has the keyboard.
            if state != .key { rigControl.releasePTT() }
        }
        .onReceive(hub.rigStatePublisher.map { ($0.transmitFrequencyHz ?? 0, $0.ptt) }
            .removeDuplicates(by: ==)) { hz, ptt in
            let frequency: Int? = hz > 0 ? hz : nil
            if marker.frequencyHz != frequency { marker.frequencyHz = frequency }
            if marker.isTransmitting != ptt { marker.isTransmitting = ptt }
        }
        .onAppear {
            windowFocused = true
            applyLink()
            sdr.playsAudio = (audioOutput == .kiwiSDR)
        }
        .onChange(of: audioOutput) { _, output in
            sdr.playsAudio = (output == .kiwiSDR)
        }
        .onChange(of: linkMode) { _, _ in applyLink() }
        .onChange(of: offsetHz) { _, hz in
            if linkMode == .offset { sdr.setRigOffset(hz) }
        }
        .onDisappear {
            rigControl.releasePTT()
            sdr.disconnect()
            spots.setEnabled(false)
            sessionWanted = false
            hub.kiwiSessions.drop(.integrated)
        }
        .onChange(of: sdr.isConnected) { _, connected in
            // Still reading the password means a session is on its way.
            if !connected, !sdr.isLoadingPassword { hub.kiwiSessions.drop(.integrated) }
        }
        .onChange(of: [kiwiHost, rtlHost]) { _, _ in
            // Another address in Settings: the session was to the old one.
            if sdr.isConnected || sdr.isLoadingPassword,
               targetHost != kiwiHost.trimmingCharacters(in: .whitespacesAndNewlines), targetHost != rtlAddress {
                disconnect()
            }
        }
        .onReceive(hub.rigStatePublisher.map { $0.frequencyHz }.filter { $0 > 0 }
            .map { $0 > SDRReceiverChoice.kiwiTopHz }.removeDuplicates()) { above in
            if rigAboveKiwi != above { rigAboveKiwi = above }
        }
        .task(id: receiverHost) {
            // Settled for a second, so a memory scan hopping between bands
            // doesn't reconnect at each hop.
            try? await Task.sleep(for: .seconds(1))
            if !Task.isCancelled { switchReceiver() }
        }
        .fixedWindowMinimum(width: 1280, height: 760)
    }

    private var content: some View {
        VStack(spacing: 0) {
            IntegratedTopBar(hub: hub, sdr: sdr, receiverName: receiverName, receiverHost: receiverHost,
                             hasKiwi: hasKiwi, hasRTL: hasRTL,
                             choice: hasKiwi && hasRTL ? $receiverChoice : nil,
                             takeoverNote: takeoverNote, connect: connect, disconnect: disconnect)
            Divider()
            HStack(alignment: .top, spacing: 0) {
                IntegratedReceiveColumn(hub: hub, sdr: sdr, receiverName: receiverName, spots: spots,
                                        audioOutput: $audioOutput)
                    .frame(width: 320)
                    .padding(12)
                Divider()
                VStack(spacing: 10) {
                    LocalSDRWaterfallView(model: sdr, store: sdr.waterfall, spots: spots, transmit: marker)
                        .frame(minHeight: 300, maxHeight: .infinity)
                    IntegratedDialStrip(hub: hub, sdr: sdr, rigControl: rigControl,
                                        linkMode: $linkMode, offsetHz: $offsetHz)
                }
                .padding(12)
                Divider()
                IntegratedTransmitColumn(hub: hub, rigControl: rigControl, sdr: sdr, linkMode: linkMode)
                    .frame(width: 290)
                    .padding(12)
            }
        }
    }

    /// Puts the Kiwi model's rig link and the marker's handler in step with
    /// the link mode. The link is turned off first and Follow back on last,
    /// so TX stays where it is and RX moves to it (− the offset).
    private func applyLink() {
        sdr.tuneRig = false
        sdr.followRig = false
        switch linkMode {
        case .locked:
            sdr.setRigOffset(0)
            sdr.followRig = true
            sdr.tuneRig = true
            marker.setHandler(nil)
        case .offset:
            sdr.setRigOffset(offsetHz)
            sdr.followRig = true
            sdr.tuneRig = true
            marker.setHandler { [sdr] tx in
                let limit = IntegratedLinkMode.maxOffsetHz
                offsetHz = min(max(tx - sdr.frequencyHz, -limit), limit)
            }
        case .free:
            sdr.setRigOffset(0)
            marker.setHandler { [rigControl] tx in rigControl.setTransmitFrequency(tx) }
        }
    }

    private func connect() {
        takeoverNote = nil
        sessionWanted = true
        startSession(receiverHost)
    }

    private func disconnect() {
        sessionWanted = false
        sdr.disconnect()
    }

    /// A band change (or another receiver picked) while a session is wanted.
    private func switchReceiver() {
        guard sessionWanted, receiverHost != targetHost else { return }
        // The SDR window connected meanwhile: it keeps the receiver.
        guard hub.kiwiSessions.current != .sdrWindow else {
            sessionWanted = false
            return
        }
        startSession(receiverHost)
    }

    private func startSession(_ host: String) {
        hub.kiwiSessions.claim(.integrated) { [sdr] in
            sessionWanted = false
            sdr.disconnect()
            takeoverNote = String(localized: "integrated.takenOver")
        }
        targetHost = host
        sdr.connect(hostPort: host)
        // Linked, the new session follows the rig; Free, start it there too.
        if linkMode == .free, hub.rigState.frequencyHz > 0 {
            sdr.setFrequency(hub.rigState.frequencyHz)
        }
    }
}

// MARK: - Top bar

/// Rig and Kiwi connection, plus Connect/Disconnect for the Kiwi. The rig
/// is connected from the main window, as everywhere else.
private struct IntegratedTopBar: View {
    @ObservedObject var hub: HubService
    @ObservedObject var sdr: LocalSDRModel
    let receiverName: String
    let receiverHost: String
    /// Which receivers are set up: a light for each.
    let hasKiwi: Bool
    let hasRTL: Bool
    /// nil with only one receiver set up.
    let choice: Binding<SDRReceiverChoice>?
    let takeoverNote: String?
    let connect: () -> Void
    let disconnect: () -> Void

    var body: some View {
        HStack(spacing: 14) {
            statusPill(title: "FTX-1", connected: hub.connectionState == .connected)
            // One session at a time, so at most one of these is lit.
            if hasKiwi {
                statusPill(title: "KiwiSDR", connected: isReceiving && !sdr.isRTL)
            }
            if hasRTL {
                statusPill(title: "RTL-SDR", connected: isReceiving && sdr.isRTL)
            }
            if let choice {
                Picker("integrated.receiver", selection: choice) {
                    Text("integrated.receiver.auto").tag(SDRReceiverChoice.auto)
                    Text(verbatim: "KiwiSDR").tag(SDRReceiverChoice.kiwiSDR)
                    Text(verbatim: "RTL-SDR").tag(SDRReceiverChoice.rtlSDR)
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .fixedSize()
                .help("integrated.receiverHelp")
            }
            if sdr.isConnected || sdr.isLoadingPassword {
                Button("common.disconnect", systemImage: "stop.circle", action: disconnect)
                    .labelStyle(.titleAndIcon)
                    .buttonStyle(ThemedButtonStyle())
            } else {
                Button("common.connect", systemImage: "play.circle", action: connect)
                    .labelStyle(.titleAndIcon)
                    .buttonStyle(ThemedButtonStyle())
                    .help("integrated.connectHelp")
            }
            Text(verbatim: kiwiStatus)
                .font(.caption)
                .themedSecondaryForeground()
                .lineLimit(1)
                .truncationMode(.tail)
            Spacer()
            LocalSDRRecordButton(model: sdr)
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 8)
    }

    private var isReceiving: Bool {
        if case .connected = sdr.state { true } else { false }
    }

    private func statusPill(title: String, connected: Bool) -> some View {
        HStack(spacing: 5) {
            Circle()
                .fill(connected ? Color.green : Color.red)
                .frame(width: 8, height: 8)
            Text(verbatim: title)
                .font(.caption.bold())
        }
        .padding(.horizontal, 8)
        .padding(.vertical, 4)
        .background(Capsule().fill(Color.secondary.opacity(0.15)))
    }

    private var kiwiStatus: String {
        if let takeoverNote, !sdr.isConnected { return takeoverNote }
        if let note = sdr.recordingNote { return note }
        switch sdr.state {
        case .disconnected:
            return sdr.isLoadingPassword
                ? String(localized: "localSDR.status.readingPassword")
                : String(localized: "integrated.receiverAt \(receiverName) \(receiverHost)")
        case .connecting:
            return String(localized: "localSDR.status.connecting \(sdr.connectedHostPort)")
        case .connected(let rate):
            return String(localized: "localSDR.status.connected \(sdr.connectedHostPort) \(String(format: "%.1f", locale: Locale(identifier: "en_US_POSIX"), rate))")
        case .failed(let error):
            return error.localizedMessage
        }
    }
}

// MARK: - Receive column (the Kiwi)

private struct IntegratedReceiveColumn: View {
    @AppStorage(TransmitHold.pauseWaterfallKey) private var pauseWaterfall = true
    /// Not observed here: the filter section's controls observe it.
    let hub: HubService
    @ObservedObject var sdr: LocalSDRModel
    let receiverName: String
    @ObservedObject var spots: DXSpotStore
    @Binding var audioOutput: IntegratedAudioOutput

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 12) {
                IntegratedColumnHeader(title: "integrated.receive", subtitle: receiverName)
                LocalSDRMeterView(meter: sdr.meter, label: receiverName)
                HStack(spacing: 8) {
                    Text("integrated.audioOutput")
                        .font(.caption.weight(.semibold))
                    Picker("integrated.audioOutput", selection: $audioOutput) {
                        Text(verbatim: "SDR").tag(IntegratedAudioOutput.kiwiSDR)
                        Text("integrated.audioOutput.radio").tag(IntegratedAudioOutput.radio)
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    .fixedSize()
                    .help("integrated.audioOutputHelp")
                }
                switch audioOutput {
                case .kiwiSDR:
                    IntegratedVolumeMuteRow(
                        volume: $sdr.volume,
                        isMuted: sdr.isMuted,
                        volumeHelp: "localSDR.volume",
                        toggleMuted: sdr.toggleMuted
                    )
                case .radio:
                    IntegratedRadioAudioControls(hub: hub)
                }
                VStack(alignment: .leading, spacing: 6) {
                    Toggle("localSDR.muteOnTx", isOn: $sdr.muteOnTransmit)
                        .help("localSDR.muteOnTxHelp")
                    Toggle("localSDR.pauseWaterfallOnTx", isOn: $pauseWaterfall)
                        .help("localSDR.pauseWaterfallOnTxHelp")
                    Toggle("localSDR.followRigWidth", isOn: Binding(get: { sdr.followRigWidth }, set: sdr.setFollowRigWidth))
                        .help("localSDR.followRigWidthHelp")
                    DXLabelsControl(model: sdr)
                    DXSpotsControl(store: spots)
                }
                .toggleStyle(.switch)
                Divider()
                IntegratedFilterSection(hub: hub)
                Divider()
                Text("common.receiver")
                    .font(.caption.weight(.semibold))
                LocalSDRReceiverControls(model: sdr, stacked: true)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }
}

/// Leaf view so only the radio audio controls observe `hub`.
private struct IntegratedRadioAudioControls: View {
    @ObservedObject var hub: HubService

    var body: some View {
        IntegratedVolumeMuteRow(
            volume: Binding(get: { Double(hub.mainAudioVolume) },
                            set: { hub.mainAudioVolume = Float($0) }),
            isMuted: hub.isMainAudioMuted,
            volumeHelp: "integrated.radioVolumeHelp",
            toggleMuted: hub.toggleMainAudioMuted
        )
    }
}

private struct IntegratedVolumeMuteRow: View {
    @Binding var volume: Double
    let isMuted: Bool
    let volumeHelp: LocalizedStringKey
    let toggleMuted: () -> Void

    var body: some View {
        HStack(spacing: 8) {
            Image(systemName: "speaker.fill").themedSecondaryForeground()
            Slider(value: $volume, in: 0...1)
                .help(volumeHelp)
            Button(action: toggleMuted) {
                Label(isMuted ? "localSDR.muted" : "localSDR.mute",
                      systemImage: isMuted ? "speaker.slash.fill" : "speaker.wave.2")
            }
            .labelStyle(.titleAndIcon)
            .buttonStyle(ThemedButtonStyle(isOn: isMuted, prominentWhenOn: false))
            .foregroundStyle(isMuted ? .red : .primary)
            .fixedSize()
        }
    }
}

// MARK: - Filter (the rig's IF filter)

/// The main window's filter block for a narrow column, MAIN only: the
/// Filter Function Display (passband shape over the rig's audio spectrum),
/// then WIDTH, SHIFT, CONTOUR/APF, N/W and NOTCH one per
/// line, as the iPad's narrow layout. They set MAIN's IF filter; with Follow width on, the Kiwi's passband follows MAIN's
/// WIDTH and SHIFT. Each control observes the hub itself.
private struct IntegratedFilterSection: View {
    let hub: HubService
    /// The main window's scope column: Off stops the FFT, so the display
    /// shows the shape alone then.
    @AppStorage(ScopeDisplayMode.storageKey) private var scopeDisplayMode: ScopeDisplayMode = .waterfall

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("integrated.filter")
                .font(.caption.weight(.semibold))
            FilterDisplayHost(frames: hub.scopeFrames, scopeMode: scopeDisplayMode, height: 96)
            // Each at its natural size: offered the narrow column's width,
            // the labels wrap a letter per line.
            HStack(spacing: 12) {
                FilterWidthControl<HubService>()
                    .fixedSize()
                NarrowControl<HubService>()
                    .fixedSize()
            }
            IFShiftControl<HubService>()
                .fixedSize()
            ContourAPFControl<HubService>()
                .fixedSize()
            IFNotchControl<HubService>()
                .fixedSize()
        }
        .environmentObject(hub)
        .background(IntegratedFilterMainLock(hub: hub))
    }
}

/// This window works with MAIN only, so the filter block is kept on MAIN
/// while it's open: switched there on open, and back if the main window's
/// MAIN/SUB selector moves it to SUB meanwhile.
private struct IntegratedFilterMainLock: View {
    let hub: HubService

    var body: some View {
        Color.clear
            .onReceive(hub.rigStatePublisher.map { $0.filterSide ?? .main }.removeDuplicates()) { side in
                if side != .main { hub.send(.setFilterSide(.main)) }
            }
    }
}

// MARK: - Dial strip

/// RX (the Kiwi) and TX (the rig) frequencies, the link, tuning steps,
/// band and mode. Band and mode go to the rig; the Kiwi follows.
private struct IntegratedDialStrip: View {
    @ObservedObject var hub: HubService
    @ObservedObject var sdr: LocalSDRModel
    let rigControl: IntegratedRigControl
    @Binding var linkMode: IntegratedLinkMode
    @Binding var offsetHz: Int
    @State private var frequencyDraft = ""
    @FocusState private var frequencyFocused: Bool
    @State private var offsetDraft = ""
    @FocusState private var offsetFocused: Bool

    private static let steps = [100, 1_000, 5_000]

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .center, spacing: 10) {
                frequencyBox(label: "RX", hz: sdr.frequencyHz, size: 30, width: 240, highlight: false)
                Image(systemName: linkMode == .free ? "link.badge.plus" : "link")
                    .font(.title3)
                    .foregroundStyle(linkMode == .free ? AnyShapeStyle(.tertiary) : AnyShapeStyle(.secondary))
                    .help(linkHelp)
                frequencyBox(label: "TX", hz: hub.rigState.transmitFrequencyHz ?? 0, size: 22, width: 190,
                             highlight: hub.rigState.ptt)
                Spacer(minLength: 0)
            }
            HStack(spacing: 10) {
                TextField("localSDR.frequencyKHz", text: $frequencyDraft)
                    .textFieldStyle(.roundedBorder)
                    .fontDesign(.monospaced)
                    .frame(width: 100)
                    .focused($frequencyFocused)
                    .onSubmit(commitFrequency)
                    .help("localSDR.frequencyHelp")
                ForEach(Self.steps, id: \.self) { step in
                    HStack(spacing: 2) {
                        Button { sdr.step(byHz: -step) } label: { Image(systemName: "chevron.left") }
                            .buttonStyle(ThemedButtonStyle())
                        Text(verbatim: step >= 1000 ? "\(step / 1000) kHz" : "\(step) Hz")
                            .font(.caption.monospacedDigit())
                            .fixedSize()
                            .frame(minWidth: 40)
                        Button { sdr.step(byHz: step) } label: { Image(systemName: "chevron.right") }
                            .buttonStyle(ThemedButtonStyle())
                    }
                }
                Spacer(minLength: 0)
            }
            HStack(spacing: 10) {
                Picker("integrated.link", selection: $linkMode) {
                    Text("integrated.link.locked").tag(IntegratedLinkMode.locked)
                    Text("integrated.link.offset").tag(IntegratedLinkMode.offset)
                    Text("integrated.link.free").tag(IntegratedLinkMode.free)
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .fixedSize()
                .help(linkHelp)
                switch linkMode {
                case .locked:
                    EmptyView()
                case .offset:
                    offsetControls
                case .free:
                    Button("integrated.txToRx") { rigControl.setTransmitFrequency(sdr.frequencyHz) }
                        .buttonStyle(ThemedButtonStyle())
                        .fixedSize()
                        .help("integrated.txToRxHelp")
                }
                Text(verbatim: linkNote)
                    .font(.caption)
                    .foregroundStyle(linkMode != .free && sdr.rigLinkNote != nil
                                     ? AnyShapeStyle(.orange) : AnyShapeStyle(.secondary))
                    .lineLimit(2)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
        }
        .onAppear { frequencyDraft = LocalSDRPanel<EmptyView>.kHzText(sdr.frequencyHz) }
        .onChange(of: sdr.frequencyHz) { _, hz in
            if !frequencyFocused { frequencyDraft = LocalSDRPanel<EmptyView>.kHzText(hz) }
        }
    }

    private func frequencyBox(label: String, hz: Int, size: CGFloat, width: CGFloat, highlight: Bool) -> some View {
        HStack(spacing: 8) {
            Text(verbatim: label)
                .font(.caption.bold())
                .foregroundStyle(highlight ? Color.red : Color.gray)
            ViewThatFits(in: .horizontal) {
                ForEach([size, size * 0.85, size * 0.7], id: \.self) { s in
                    VFODigitsText(text: FrequencyFormat.dotted(hz), lit: hz > 0, size: s)
                }
            }
        }
        .padding(.horizontal, 10)
        .frame(width: width, height: size + 18, alignment: .trailing)
        .background(RoundedRectangle(cornerRadius: 8).fill(Color.black))
        .overlay(
            RoundedRectangle(cornerRadius: 8)
                .strokeBorder(highlight ? Color.red : Color.gray.opacity(0.6), lineWidth: 1.5)
        )
    }

    private var linkNote: String {
        if linkMode != .free, let note = sdr.rigLinkNote { return note }
        if linkMode != .free, hub.rigState.subTransmits { return String(localized: "integrated.link.mainOnly") }
        switch linkMode {
        case .locked: return String(localized: "integrated.link.lockedDetail")
        case .offset: return String(localized: "integrated.link.offsetDetail")
        case .free: return rigControl.txRefusal() ?? String(localized: "integrated.link.freeDetail")
        }
    }

    private var linkHelp: LocalizedStringKey {
        switch linkMode {
        case .locked: "integrated.linkedHelp"
        case .offset: "integrated.offsetHelp"
        case .free: "integrated.freeHelp"
        }
    }

    /// The offset in kHz (committed on Return), and ± 1 kHz.
    private var offsetControls: some View {
        HStack(spacing: 4) {
            Button { offsetHz = clampedOffset(offsetHz - 1_000) } label: { Image(systemName: "minus") }
                .buttonStyle(ThemedButtonStyle())
            TextField("integrated.offsetKHz", text: $offsetDraft)
                .textFieldStyle(.roundedBorder)
                .fontDesign(.monospaced)
                .multilineTextAlignment(.trailing)
                .frame(width: 70)
                .focused($offsetFocused)
                .onSubmit(commitOffset)
                .help("integrated.offsetFieldHelp")
            Text(verbatim: "kHz").font(.caption)
            Button { offsetHz = clampedOffset(offsetHz + 1_000) } label: { Image(systemName: "plus") }
                .buttonStyle(ThemedButtonStyle())
        }
        .fixedSize()
        .onAppear { offsetDraft = Self.offsetText(offsetHz) }
        .onChange(of: offsetHz) { _, hz in
            if !offsetFocused { offsetDraft = Self.offsetText(hz) }
        }
    }

    private func clampedOffset(_ hz: Int) -> Int {
        min(max(hz, -IntegratedLinkMode.maxOffsetHz), IntegratedLinkMode.maxOffsetHz)
    }

    private func commitOffset() {
        let text = offsetDraft.trimmingCharacters(in: .whitespaces).replacingOccurrences(of: ",", with: ".")
        if let kHz = Double(text) { offsetHz = clampedOffset(Int((kHz * 1000).rounded())) }
        offsetDraft = Self.offsetText(offsetHz)
    }

    /// Signed kHz, "." always (frequencies don't follow the locale).
    static func offsetText(_ hz: Int) -> String {
        let text = LocalSDRPanel<EmptyView>.kHzText(abs(hz))
        return hz < 0 ? "-" + text : "+" + text
    }

    private func commitFrequency() {
        let text = frequencyDraft.trimmingCharacters(in: .whitespaces).replacingOccurrences(of: ",", with: ".")
        if let kHz = Double(text), kHz > 0 {
            sdr.setFrequency(Int((kHz * 1000).rounded()))
        }
        frequencyDraft = LocalSDRPanel<EmptyView>.kHzText(sdr.frequencyHz)
    }
}

// MARK: - Band and mode (the rig)

/// Band and mode go to the rig (MAIN); linked, the Kiwi follows. In Free
/// the mode is set on the Kiwi too, the band only on the rig.
private struct IntegratedBandModeRow: View {
    @ObservedObject var hub: HubService
    let sdr: LocalSDRModel
    let linkMode: IntegratedLinkMode

    var body: some View {
        HStack(spacing: 8) {
            bandPicker
            modePicker
            Spacer(minLength: 0)
        }
    }

    private var bandPicker: some View {
        Picker("common.band", selection: Binding(
            get: { hub.rigState.band ?? BandPlan.all.first?.name ?? "" },
            set: { hub.send(.setBand($0)) }
        )) {
            ForEach(BandPlan.all, id: \.name) { band in
                Text(band.name).tag(band.name)
            }
        }
        .pickerStyle(.menu)
        .fixedSize()
    }

    private var modePicker: some View {
        Picker("common.mode", selection: Binding(
            get: { hub.rigState.mode },
            set: { mode in
                hub.send(.setMode(mode))
                // Linked, the Kiwi follows the rig; Free, it's told too.
                if linkMode == .free, let kiwiMode = KiwiSDRMode(rigMode: mode) { sdr.selectMode(kiwiMode) }
            }
        )) {
            ForEach(RigMode.allCases.filter { $0 != .unknown }, id: \.self) { mode in
                Text(mode.displayName).tag(mode)
            }
        }
        .pickerStyle(.menu)
        .fixedSize()
    }

}

// MARK: - Transmit column (the rig)

private struct IntegratedTransmitColumn: View {
    @ObservedObject var hub: HubService
    let rigControl: IntegratedRigControl
    let sdr: LocalSDRModel
    let linkMode: IntegratedLinkMode
    @AppStorage(AppearanceSettings.sMeterStyleKey) private var sMeterStyle: SMeterStyle = .lighted
    /// The RF POWER slider while dragging; sent on release.
    @State private var draggingPower: Double?

    private static let meterWidth: CGFloat = 266

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            IntegratedColumnHeader(title: "integrated.transmit", subtitle: "FTX-1")
            SMeterView(
                smeterDb: hub.rigState.subTransmits ? hub.rigState.subSmeterDb : hub.rigState.smeterDb,
                swr: hub.rigState.swr,
                ptt: hub.rigState.ptt,
                powerWatts: hub.rigState.powerWatts,
                txMeters: hub.rigState.txMeters,
                isSub: hub.rigState.subTransmits,
                transmits: true,
                style: sMeterStyle
            )
            .frame(width: Self.meterWidth, height: Self.meterWidth * 120 / 280)
            IntegratedBandModeRow(hub: hub, sdr: sdr, linkMode: linkMode)
            pttButton
            HStack(spacing: 10) {
                TuneButton(tune: hub.tuneTone, blockReason: hub.tuneTone.blockReason)
                Text(verbatim: txSideText)
                    .font(.caption)
                    .themedSecondaryForeground()
                Spacer()
            }
            rfPower
            Toggle("settings.rigctld.enableTransmit", isOn: $hub.transmitEnabled)
                .toggleStyle(.switch)
            if let reason = hub.transmitBlockReason {
                Label(reason, systemImage: "exclamationmark.triangle.fill")
                    .font(.caption)
                    .foregroundStyle(.orange)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Divider()
            transmitSettings
        }
    }

    /// The MENU grid's transmit-side items for the mode the rig transmits
    /// in (`TransmitMenuItem.items(for:)`), the same buttons the grid shows,
    /// plus the clarifier. Scrolls when the window is short.
    private var transmitSettings: some View {
        let mode = hub.rigState.transmitMode
        return VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 6) {
                Text("integrated.txSettings")
                    .font(.caption.weight(.semibold))
                Text(verbatim: mode?.displayName ?? "—")
                    .font(.caption.monospaced())
                    .themedSecondaryForeground()
            }
            ScrollView {
                VStack(alignment: .leading, spacing: 10) {
                    LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 4), count: 3),
                              spacing: 4) {
                        ForEach(TransmitMenuItem.items(for: mode)) { item in
                            TransmitMenuButton<HubService>(item)
                        }
                    }
                    .environment(\.compactMenuItems, true)
                    ClarifierControl<HubService>(twoLines: true)
                }
                .padding(.trailing, 2)
            }
            .environmentObject(hub)
        }
        .frame(maxHeight: .infinity, alignment: .top)
    }

    private var canTransmit: Bool { hub.transmitBlockReason == nil }

    /// Hold to transmit, like the main window's.
    private var pttButton: some View {
        Text(hub.rigState.ptt ? "TRANSMITTING" : "PTT")
            .font(.title3.bold())
            .frame(maxWidth: .infinity)
            .frame(height: 56)
            .background(hub.rigState.ptt ? Color.red : Color.gray.opacity(0.25))
            .foregroundStyle(hub.rigState.ptt ? Color.white : Color.primary)
            .clipShape(RoundedRectangle(cornerRadius: 10))
            .opacity(canTransmit ? 1 : 0.4)
            .help(hub.transmitBlockReason ?? String(localized: "integrated.pttHelp"))
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { _ in rigControl.pressPTT() }
                    .onEnded { _ in rigControl.releasePTT() }
            )
    }

    private var txSideText: String {
        let state = hub.rigState
        if state.splitEnabled == true { return String(localized: "integrated.txSplit") }
        return state.subTransmits ? String(localized: "integrated.txSub") : String(localized: "integrated.txMain")
    }

    /// RF POWER: 5–100 %, read ×100 W like the MENU grid's. Sent on release
    /// and per ±1 W click, never per pixel of drag.
    private var rfPower: some View {
        let level = draggingPower ?? hub.rigState.powerLevel ?? RigState.minimumPowerLevel
        return VStack(alignment: .leading, spacing: 4) {
            HStack {
                Text(verbatim: "RF POWER")
                    .font(.caption.bold())
                Spacer()
                Text(verbatim: hub.rigState.powerLevel == nil && draggingPower == nil
                     ? "—" : "\(Int((level * 100).rounded())) W")
                    .font(.callout.monospacedDigit())
            }
            HStack(spacing: 6) {
                Button { stepPower(-1) } label: { Image(systemName: "chevron.left") }
                    .buttonStyle(ThemedButtonStyle())
                    .disabled(hub.rigState.powerLevel == nil)
                Slider(value: Binding(get: { level }, set: { draggingPower = $0 }),
                       in: RigState.minimumPowerLevel...1,
                       onEditingChanged: { editing in
                           if !editing, let value = draggingPower {
                               hub.send(.setPowerLevel((value * 100).rounded() / 100))
                               draggingPower = nil
                           }
                       })
                    .disabled(hub.rigState.powerLevel == nil)
                Button { stepPower(1) } label: { Image(systemName: "chevron.right") }
                    .buttonStyle(ThemedButtonStyle())
                    .disabled(hub.rigState.powerLevel == nil)
            }
        }
    }

    private func stepPower(_ watts: Int) {
        guard let current = hub.rigState.powerLevel else { return }
        let next = min(max((current * 100).rounded() + Double(watts), RigState.minimumPowerLevel * 100), 100) / 100
        hub.send(.setPowerLevel(next))
    }
}

private struct IntegratedColumnHeader: View {
    let title: LocalizedStringKey
    let subtitle: String

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Text(title)
                .font(.headline)
            Text(verbatim: subtitle)
                .font(.caption)
                .themedSecondaryForeground()
        }
    }
}

/// Tools → Integrated View, shown only while Settings → Devices has a
/// KiwiSDR or RTL-SDR (the view's receiver). Not among the main window's tool
/// buttons (user decision, for now).
struct IntegratedViewMenuItem: View {
    @AppStorage(LocalSDRModel.hostKey) private var kiwiHost = ""
    @AppStorage(LocalSDRModel.rtlHostKey) private var rtlHost = ""
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        if LocalSDRModel.isValidHost(kiwiHost)
            || !rtlHost.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            Button("integrated.menuItem") {
                openWindow(id: "integrated")
            }
        }
    }
}
