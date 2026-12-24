import Combine
import FTX1Core
import SwiftUI

/// The SDR pane's native Kiwi view: the Mac's `LocalSDRPanel` on the shared
/// `LocalSDRModel` — any KiwiSDR (the operator's own from the pane's
/// MyKiwiSDR settings, or a public one), shown by `WebSDRPaneContent` in
/// place of the station's web page while a native session runs
/// (`WebSDRFollowModel.isNativeSession`). The Kiwi is reached straight from
/// the iPad (over Tailscale, as the Pi or the hub is); the rig side —
/// Follow, Tune rig, Mute on TX and MAIN muted while the Kiwi is audible —
/// goes through the route's view model (`SDRRigHost`).
///
/// `WebSDRFollowModel` connects and disconnects it (explicit Connect;
/// closing the pane or leaving the route disconnects). No recording and no
/// decoder feed here (both Mac-only). Until 2026-12 this was the pane's
/// separate MyKiwiSDR side.
struct KiwiSDRPaneContent: View {
    @AppStorage(TransmitHold.pauseWaterfallKey) private var pauseWaterfall = true
    @AppStorage(TransmitHold.cwHangKey) private var txHold = TransmitHold.defaultCWHang
    @ObservedObject var model: LocalSDRModel
    /// What the station row shows (`WebSDRFollowModel.stationName`).
    let stationName: String
    /// DX cluster spots (one store for both routes, `SDRModels.spots`).
    @EnvironmentObject private var sdrModels: SDRModels

    @State private var showingReceiver = false
    @State private var showingFrequencyEntry = false

    private static let steps = [100, 1_000, 5_000]

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            header
            Divider()
            LocalSDRWaterfallView(model: model, store: model.waterfall, spots: sdrModels.spots)
                .frame(minHeight: 260, maxHeight: .infinity)
                .padding(.horizontal, 12)
                .padding(.vertical, 8)
            Divider()
            VStack(alignment: .leading, spacing: 12) {
                tuningRow
                meterAndAudioRow
                rigLinkRow
                HStack(spacing: 16) {
                    DXLabelsControl(model: model)
                    DXSpotsControl(store: sdrModels.spots)
                }
                Text(verbatim: statusText)
                    .font(.caption)
                    .foregroundStyle(isFailed ? AnyShapeStyle(.orange) : AnyShapeStyle(.secondary))
                    .lineLimit(2)
            }
            .padding(12)
        }
        .sheet(isPresented: $showingReceiver) { receiverSheet }
    }

    // MARK: - Header

    /// The station and the Receiver settings (Connect is in the host row
    /// above).
    private var header: some View {
        HStack(spacing: 12) {
            Text(verbatim: stationName)
                .font(.callout)
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .truncationMode(.middle)
            Spacer(minLength: 0)
            Button {
                showingReceiver = true
            } label: {
                Label("common.receiver", systemImage: "slider.horizontal.3")
            }
            .labelStyle(.iconOnly)
            .accessibilityLabel("sdrPane.receiverSettings")
        }
        .buttonStyle(.bordered)
        .lineLimit(1)
        .padding(.horizontal, 12)
        .padding(.vertical, 8)
    }

    // MARK: - Rows

    private var tuningRow: some View {
        HStack(spacing: 10) {
            Button {
                showingFrequencyEntry = true
            } label: {
                Text(verbatim: FrequencyFormat.dotted(model.frequencyHz))
                    .font(.system(size: 26, weight: .semibold, design: .monospaced))
                    .foregroundStyle(.green)
                    .lineLimit(1)
                    .minimumScaleFactor(0.7)
                    .padding(.horizontal, 10)
                    .frame(width: 200, height: 40, alignment: .trailing)
                    .background(RoundedRectangle(cornerRadius: 8).fill(Color.black))
                    .overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(Color.gray.opacity(0.6), lineWidth: 1.5))
            }
            .buttonStyle(.plain)
            .accessibilityLabel("sdrPane.enterFrequency")
            .popover(isPresented: $showingFrequencyEntry) {
                FrequencyEntryView(currentHz: model.frequencyHz, onSetFrequency: model.setFrequency)
                    .padding()
            }

            ViewThatFits(in: .horizontal) {
                HStack(spacing: 10) { stepButtons(Self.steps) }
                HStack(spacing: 10) { stepButtons([1_000]) }
                EmptyView()
            }

            Spacer(minLength: 0)

            Picker("common.mode", selection: Binding(get: { model.mode }, set: model.selectMode)) {
                ForEach(model.availableModes, id: \.self) { mode in
                    Text(verbatim: mode.label).tag(mode)
                }
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .fixedSize()
        }
    }

    private func stepButtons(_ steps: [Int]) -> some View {
        ForEach(steps, id: \.self) { step in
            HStack(spacing: 2) {
                Button { model.step(byHz: -step) } label: { Image(systemName: "chevron.left") }
                Text(verbatim: Self.stepLabel(step))
                    .font(.caption.monospacedDigit())
                    .frame(minWidth: 40)
                Button { model.step(byHz: step) } label: { Image(systemName: "chevron.right") }
            }
            .buttonStyle(.bordered)
            .fixedSize()
        }
    }

    private var meterAndAudioRow: some View {
        ViewThatFits(in: .horizontal) {
            HStack(spacing: 16) { meterAndAudio }
            VStack(alignment: .leading, spacing: 10) { meterAndAudio }
        }
    }

    @ViewBuilder
    private var meterAndAudio: some View {
        Group {
            SDRPaneMeter(meter: model.meter)
                .frame(maxWidth: .infinity, alignment: .leading)
            HStack(spacing: 8) {
                Image(systemName: "speaker.fill").foregroundStyle(.secondary)
                Slider(value: $model.volume, in: 0...1)
                    .frame(width: 160)
                    .accessibilityLabel("localSDR.volume")
                Button(action: model.toggleMuted) {
                    Image(systemName: model.isMuted ? "speaker.slash.fill" : "speaker.wave.2")
                        .foregroundStyle(model.isMuted ? Color.white : Color.primary)
                }
                .buttonStyle(.bordered)
                .tint(model.isMuted ? .red : nil)
                .accessibilityLabel(model.isMuted ? "localSDR.muted" : "localSDR.mute")
            }
        }
    }

    private var rigLinkRow: some View {
        VStack(alignment: .leading, spacing: 6) {
            // One row, or two in a narrower pane (the split screen).
            ViewThatFits(in: .horizontal) {
                HStack(spacing: 18) {
                    followToggles
                    rigToggles
                }
                VStack(alignment: .leading, spacing: 8) {
                    HStack(spacing: 18) { followToggles }
                    HStack(spacing: 18) { rigToggles }
                }
            }
            .toggleStyle(.switch)
            .font(.callout)
            if let note = model.rigLinkNote {
                Text(verbatim: note)
                    .font(.caption)
                    .foregroundStyle(.orange)
                    .lineLimit(2)
            }
        }
    }

    @ViewBuilder
    private var followToggles: some View {
        Toggle("localSDR.followRig", isOn: $model.followRig)
            .fixedSize()
        SDRFollowSidePicker(model: model)
        Toggle("localSDR.followRigWidth", isOn: Binding(get: { model.followRigWidth }, set: model.setFollowRigWidth))
            .fixedSize()
            .disabled(!model.followRig)
    }

    @ViewBuilder
    private var rigToggles: some View {
        Toggle("localSDR.tuneRig", isOn: $model.tuneRig)
            .fixedSize()
        Toggle("localSDR.muteOnTx", isOn: $model.muteOnTransmit)
            .fixedSize()
        Toggle("localSDR.pauseWaterfallOnTx", isOn: $pauseWaterfall)
            .fixedSize()
    }

    private var receiverSheet: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 16) {
                    LocalSDRReceiverControls(model: model)
                    LabeledContent("localSDR.txHold") {
                        HStack {
                            Slider(value: $txHold, in: TransmitHold.cwHangRange, step: 0.1)
                            Text(verbatim: String(format: "%.1f s", txHold))
                                .monospacedDigit()
                        }
                    }
                    Text("localSDR.txHoldHelp")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                .padding()
            }
            .navigationTitle("common.receiver")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("common.done") { showingReceiver = false }
                }
            }
        }
        .presentationDetents([.medium, .large])
    }

    // MARK: - Text

    private var isFailed: Bool {
        if case .failed = model.state { return true }
        return false
    }

    private var statusText: String {
        switch model.state {
        case .disconnected:
            model.isLoadingPassword
                ? String(localized: "localSDR.status.readingPassword")
                : String(localized: "localSDR.status.disconnected")
        case .connecting:
            String(localized: "localSDR.status.connecting \(model.connectedHostPort)")
        case .connected(let rate):
            String(localized: "localSDR.status.connected \(model.connectedHostPort) \(String(format: "%.1f", locale: Locale(identifier: "en_US_POSIX"), rate))")
        case .failed(let error):
            error.localizedMessage
        }
    }

    /// Which direction is active, then the last refusal, if any (the Mac
    /// window's line).
    private static func stepLabel(_ hz: Int) -> String {
        hz >= 1000 ? "\(hz / 1000) kHz" : "\(hz) Hz"
    }
}

/// The iPad's SDR pane, in the area the CW pane and the APRS lists use (or
/// the split screen): one SDR view (`WebSDRPaneContent`, as the Mac's SDR
/// window) — a KiwiSDR in the native view, or a web page. Until 2026-12 the
/// pane had separate MyKiwiSDR and WebSDR sides. The header has the
/// operator's own Kiwi (MyKiwiSDR, pinned first in Favorites — the iPad
/// has no Settings screen), Split and Close.
struct SDRPane: View {
    /// The native Kiwi client (`webModel.native`).
    @ObservedObject var model: LocalSDRModel
    @ObservedObject var webModel: WebSDRFollowModel
    let directory: KiwiSDRDirectory
    @Binding var isShowing: Bool
    /// The split screen (`SDRSplitLayout`) instead of the overlay.
    @Binding var isSplit: Bool
    @State private var showingMyKiwi = false

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 12) {
                Text(verbatim: "SDR")
                    .font(.headline)
                Spacer(minLength: 0)
                Button {
                    showingMyKiwi = true
                } label: {
                    Label("sdrPane.myKiwiSettings", systemImage: "gearshape")
                }
                .labelStyle(.iconOnly)
                .accessibilityLabel("sdrPane.myKiwiSettings")
                Button {
                    isSplit.toggle()
                } label: {
                    Image(systemName: isSplit ? "rectangle.inset.filled" : "rectangle.split.2x1")
                }
                .accessibilityLabel(isSplit ? "sdrPane.leaveSplit" : "sdrPane.split")
                Button {
                    isShowing = false
                } label: {
                    Label("common.close", systemImage: "xmark")
                }
                .labelStyle(.iconOnly)
            }
            .buttonStyle(.bordered)
            .padding(12)
            WebSDRPaneContent(model: webModel, directory: directory)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .background(Color(.secondarySystemBackground), in: RoundedRectangle(cornerRadius: 10))
        .clipShape(RoundedRectangle(cornerRadius: 10))
        .sheet(isPresented: $showingMyKiwi) { MyKiwiSettingsSheet() }
    }
}

/// The operator's own KiwiSDR (the Mac's Settings → Devices): address
/// (`localSDR.host`) and password (the keychain item the Mac uses, in this
/// device's own store). While an address is set it's pinned first in the
/// SDR pane's Favorites as MyKiwiSDR, and only it gets the password.
private struct MyKiwiSettingsSheet: View {
    @AppStorage(LocalSDRModel.hostKey) private var hostPort = ""
    @State private var draftHost = ""
    @State private var password = ""
    @State private var passwordLoaded = false
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    TextField("sdrPane.address", text: $draftHost)
                        .textInputAutocapitalization(.never)
                        .autocorrectionDisabled()
                        .keyboardType(.URL)
                        .fontDesign(.monospaced)
                    SecureField("sdrPane.password", text: $password)
                        .disabled(!passwordLoaded)
                } footer: {
                    Text("sdrPane.myKiwiFooter")
                }
            }
            .navigationTitle(Text(verbatim: WebSDRFollowModel.ownKiwiName))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("common.cancel") { dismiss() }
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button("common.done", action: save)
                        .disabled(!draftHost.isEmpty && !LocalSDRModel.isValidHost(draftHost))
                }
            }
        }
        .presentationDetents([.medium])
        .task {
            draftHost = hostPort
            password = await Task.detached { LocalSDRPassword.read(logSubsystem: "com.ftx1remote.ipad") }.value
            passwordLoaded = true
        }
    }

    private func save() {
        hostPort = draftHost.trimmingCharacters(in: .whitespacesAndNewlines)
        if passwordLoaded {
            let password = password
            Task.detached { LocalSDRPassword.write(password, logSubsystem: "com.ftx1remote.ipad") }
        }
        dismiss()
    }
}

/// The Kiwi's S-meter as the iPad strips' bar (S9 = −73 dBm, 6 dB per
/// unit, so dB over S9 is dBm + 73), with the dBm reading and the ADC
/// overload flag. Its own view, so ~10 meter updates a second redraw only
/// this.
private struct SDRPaneMeter: View {
    @ObservedObject var meter: LocalSDRMeterStore

    var body: some View {
        HStack(spacing: 12) {
            BarSMeterView(label: "KIWI", smeterDb: meter.dBm.map { $0 + 73 }, txReadings: nil, ptt: false,
                          transmits: false)
                .frame(maxWidth: 320)
            Text(verbatim: meter.dBm.map { "\(Int($0.rounded())) dBm" } ?? "— dBm")
                .font(.callout.monospacedDigit())
                .foregroundStyle(.secondary)
                .fixedSize()
            if meter.overload {
                Text("localSDR.adcOverload")
                    .font(.caption.bold())
                    .foregroundStyle(.red)
                    .fixedSize()
            }
        }
    }
}

/// The top row's SDR button: shows or hides `SDRPane`. Turning it on
/// closes the CW pane and the APRS lists, which use the same area.
struct SDRPaneButton: View {
    @Binding var isShowing: Bool
    @Binding var showingCW: Bool
    @Binding var aprsListKind: APRSListKind?

    var body: some View {
        Button {
            isShowing.toggle()
            if isShowing {
                showingCW = false
                aprsListKind = nil
            }
        } label: {
            Text(verbatim: "SDR")
                .fontWeight(isShowing ? .bold : .regular)
                .foregroundStyle(isShowing ? Color.white : Color.primary)
        }
        .tint(isShowing ? .accentColor : nil)
        .accessibilityLabel(isShowing ? "sdrPane.hide" : "sdrPane.show")
    }
}

/// The two routes' SDR models, made once for the app (each needs its
/// route's view model as its rig side): the native Kiwi client and the SDR
/// view that owns it.
@MainActor
final class SDRModels: ObservableObject {
    /// The native Kiwi clients (`hubWeb.native`, `piDirectWeb.native`).
    let hub: LocalSDRModel
    let piDirect: LocalSDRModel
    /// The SDR view on each route (`WebSDRPaneContent`).
    let hubWeb: WebSDRFollowModel
    let piDirectWeb: WebSDRFollowModel
    /// The public KiwiSDR list, shared (its disk cache is anyway).
    let directory = KiwiSDRDirectory()
    /// DX cluster spots on the MyKiwiSDR waterfall, either route; off when
    /// the pane closes.
    let spots = DXSpotStore(logSubsystem: "com.ftx1remote.ipad")

    init(hub: RigClientViewModel, piDirect: PiDirectViewModel) {
        self.hub = LocalSDRModel(rigHost: hub, logSubsystem: "com.ftx1remote.ipad")
        self.piDirect = LocalSDRModel(rigHost: piDirect, logSubsystem: "com.ftx1remote.ipad")
        hubWeb = WebSDRFollowModel(rigHost: hub, native: self.hub)
        piDirectWeb = WebSDRFollowModel(rigHost: piDirect, native: self.piDirect)
    }
}

extension View {
    /// Shows `SDRPane` over this view (the filter block + MENU grid, under
    /// the CW pane and APRS lists) while `isShowing`, hiding — not removing
    /// — the view underneath, as `cwPane` does; the area grows to fit the
    /// waterfall. The connection's lifetime is `sdrSession`'s.
    func sdrPane(isShowing: Binding<Bool>, isSplit: Binding<Bool>, model: LocalSDRModel,
                 webModel: WebSDRFollowModel, directory: KiwiSDRDirectory) -> some View {
        modifier(SDRPaneModifier(isShowing: isShowing, isSplit: isSplit, model: model, webModel: webModel,
                                 directory: directory))
    }
}

/// The waterfall wants more than the ~490 pt the filter block + MENU grid
/// take in portrait.
private let sdrMinHeight: CGFloat = 700

private struct SDRPaneModifier: ViewModifier {
    @Binding var isShowing: Bool
    @Binding var isSplit: Bool
    let model: LocalSDRModel
    let webModel: WebSDRFollowModel
    let directory: KiwiSDRDirectory

    func body(content: Content) -> some View {
        content
            .frame(minHeight: isShowing ? sdrMinHeight : nil, alignment: .top)
            .opacity(isShowing ? 0 : 1)
            .allowsHitTesting(!isShowing)
            .accessibilityHidden(isShowing)
            .overlay {
                if isShowing {
                    SDRPane(model: model, webModel: webModel, directory: directory, isShowing: $isShowing,
                            isSplit: $isSplit)
                }
            }
    }
}
