import FTX1Core
import SwiftUI

/// Tools → Integrated View: one transceiver made of two radios — the
/// operator's own KiwiSDR (Settings → Devices) is the receiver, the FTX-1
/// the transmitter. The Kiwi's dial is the receive frequency and the rig's
/// MAIN the transmit frequency; phase 1 keeps them locked together (the
/// model's Follow and Tune rig always on, `LocalSDRModel.lockedRigLink`).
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
    /// Why the session ended when the SDR window took the Kiwi over.
    @State private var takeoverNote: String?
    @Environment(\.openSettings) private var openSettings

    init(hub: HubService) {
        self.hub = hub
        _sdr = StateObject(wrappedValue: .mac(hub: hub, audibleSource: .localSDR, lockedRigLink: true))
    }

    private var hasKiwi: Bool { LocalSDRModel.isValidHost(kiwiHost) }

    var body: some View {
        Group {
            if hasKiwi {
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
        .onDisappear {
            sdr.disconnect()
            spots.setEnabled(false)
            hub.kiwiSessions.drop(.integrated)
        }
        .onChange(of: sdr.isConnected) { _, connected in
            if !connected { hub.kiwiSessions.drop(.integrated) }
        }
        .onChange(of: kiwiHost) { _, _ in
            // A different Kiwi in Settings: the session was to the old one.
            if sdr.isConnected { sdr.disconnect() }
        }
        .fixedWindowMinimum(width: 1280, height: 760)
    }

    private var content: some View {
        VStack(spacing: 0) {
            IntegratedTopBar(hub: hub, sdr: sdr, takeoverNote: takeoverNote, connect: connect)
            Divider()
            HStack(alignment: .top, spacing: 0) {
                IntegratedReceiveColumn(sdr: sdr, spots: spots)
                    .frame(width: 320)
                    .padding(12)
                Divider()
                VStack(spacing: 10) {
                    LocalSDRWaterfallView(model: sdr, store: sdr.waterfall, spots: spots)
                        .frame(minHeight: 300, maxHeight: .infinity)
                    IntegratedDialStrip(hub: hub, sdr: sdr)
                }
                .padding(12)
                Divider()
                IntegratedTransmitColumn(hub: hub)
                    .frame(width: 290)
                    .padding(12)
            }
        }
    }

    private func connect() {
        takeoverNote = nil
        hub.kiwiSessions.claim(.integrated) { [sdr] in
            sdr.disconnect()
            takeoverNote = String(localized: "integrated.takenOver")
        }
        sdr.connect()
    }
}

// MARK: - Top bar

/// Rig and Kiwi connection, plus Connect/Disconnect for the Kiwi. The rig
/// is connected from the main window, as everywhere else.
private struct IntegratedTopBar: View {
    @ObservedObject var hub: HubService
    @ObservedObject var sdr: LocalSDRModel
    let takeoverNote: String?
    let connect: () -> Void

    var body: some View {
        HStack(spacing: 14) {
            statusPill(title: "FTX-1", connected: hub.connectionState == .connected)
            statusPill(title: "MyKiwiSDR", connected: { if case .connected = sdr.state { true } else { false } }())
            if sdr.isConnected || sdr.isLoadingPassword {
                Button("common.disconnect", systemImage: "stop.circle", action: sdr.disconnect)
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
                : String(localized: "integrated.kiwiAt \(LocalSDRModel.savedHostPort)")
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
    @ObservedObject var sdr: LocalSDRModel
    @ObservedObject var spots: DXSpotStore
    @State private var receiverExpanded = false

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 12) {
                IntegratedColumnHeader(title: "integrated.receive", subtitle: "MyKiwiSDR")
                LocalSDRMeterView(meter: sdr.meter)
                HStack(spacing: 8) {
                    Image(systemName: "speaker.fill").themedSecondaryForeground()
                    Slider(value: $sdr.volume, in: 0...1)
                        .help("localSDR.volume")
                    Button(action: sdr.toggleMuted) {
                        Label(sdr.isMuted ? "localSDR.muted" : "localSDR.mute",
                              systemImage: sdr.isMuted ? "speaker.slash.fill" : "speaker.wave.2")
                    }
                    .labelStyle(.titleAndIcon)
                    .buttonStyle(ThemedButtonStyle(isOn: sdr.isMuted, prominentWhenOn: false))
                    .foregroundStyle(sdr.isMuted ? .red : .primary)
                    .fixedSize()
                }
                VStack(alignment: .leading, spacing: 6) {
                    Toggle("localSDR.muteOnTx", isOn: $sdr.muteOnTransmit)
                        .help("localSDR.muteOnTxHelp")
                    Toggle("localSDR.followRigWidth", isOn: Binding(get: { sdr.followRigWidth }, set: sdr.setFollowRigWidth))
                        .help("localSDR.followRigWidthHelp")
                    DXSpotsControl(store: spots)
                }
                .toggleStyle(.switch)
                DisclosureGroup("common.receiver", isExpanded: $receiverExpanded) {
                    LocalSDRReceiverControls(model: sdr)
                        .padding(.top, 6)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }
}

// MARK: - Dial strip

/// RX (the Kiwi) and TX (the rig) frequencies, the link, tuning steps,
/// band and mode. Band and mode go to the rig; the Kiwi follows.
private struct IntegratedDialStrip: View {
    @ObservedObject var hub: HubService
    @ObservedObject var sdr: LocalSDRModel
    @State private var frequencyDraft = ""
    @FocusState private var frequencyFocused: Bool

    private static let steps = [100, 1_000, 5_000]

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .center, spacing: 10) {
                frequencyBox(label: "RX", hz: sdr.frequencyHz, size: 30, width: 240, highlight: false)
                Image(systemName: "link")
                    .font(.title3)
                    .foregroundStyle(.secondary)
                    .help("integrated.linkedHelp")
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
                Label("integrated.link.locked", systemImage: "lock.fill")
                    .font(.caption.bold())
                    .fixedSize()
                Text(verbatim: linkNote)
                    .font(.caption)
                    .foregroundStyle(sdr.rigLinkNote == nil ? AnyShapeStyle(.secondary) : AnyShapeStyle(.orange))
                    .lineLimit(2)
                    .frame(maxWidth: .infinity, alignment: .leading)
                bandPicker
                modePicker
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
        if let note = sdr.rigLinkNote { return note }
        return String(localized: "integrated.link.lockedDetail")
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
            set: { hub.send(.setMode($0)) }
        )) {
            ForEach(RigMode.allCases.filter { $0 != .unknown }, id: \.self) { mode in
                Text(mode.displayName).tag(mode)
            }
        }
        .pickerStyle(.menu)
        .fixedSize()
    }

    private func commitFrequency() {
        let text = frequencyDraft.trimmingCharacters(in: .whitespaces).replacingOccurrences(of: ",", with: ".")
        if let kHz = Double(text), kHz > 0 {
            sdr.setFrequency(Int((kHz * 1000).rounded()))
        }
        frequencyDraft = LocalSDRPanel<EmptyView>.kHzText(sdr.frequencyHz)
    }
}

// MARK: - Transmit column (the rig)

private struct IntegratedTransmitColumn: View {
    @ObservedObject var hub: HubService
    @AppStorage(AppearanceSettings.sMeterStyleKey) private var sMeterStyle: SMeterStyle = .lighted
    @State private var isPTTPressed = false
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
            pttButton
            HStack(spacing: 10) {
                TuneButton(tune: hub.tuneTone, blockReason: hub.tuneTone.blockReason)
                Text(verbatim: txSideText)
                    .font(.caption)
                    .themedSecondaryForeground()
                Spacer()
            }
            rfPower
            Divider()
            Toggle("settings.rigctld.enableTransmit", isOn: $hub.transmitEnabled)
                .toggleStyle(.switch)
            if let reason = hub.transmitBlockReason {
                Label(reason, systemImage: "exclamationmark.triangle.fill")
                    .font(.caption)
                    .foregroundStyle(.orange)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 0)
        }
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
                    .onChanged { _ in
                        guard !isPTTPressed, canTransmit else { return }
                        isPTTPressed = true
                        hub.send(.setPTT(true))
                    }
                    .onEnded { _ in
                        guard isPTTPressed else { return }
                        isPTTPressed = false
                        hub.send(.setPTT(false))
                    }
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
/// KiwiSDR (it's the view's receiver). Not among the main window's tool
/// buttons (user decision, for now).
struct IntegratedViewMenuItem: View {
    @AppStorage(LocalSDRModel.hostKey) private var kiwiHost = ""
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        if LocalSDRModel.isValidHost(kiwiHost) {
            Button("integrated.menuItem") {
                openWindow(id: "integrated")
            }
        }
    }
}
