import FTX1Core
import SwiftUI

/// Record while connected; Stop (red, with the current file's elapsed
/// time) while recording.
struct LocalSDRRecordButton: View {
    @ObservedObject var model: LocalSDRModel

    var body: some View {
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
            .buttonStyle(ThemedButtonStyle())
            .foregroundStyle(.red)
            .help("localSDR.stopRecordingHelp")
        } else {
            Button("localSDR.record", systemImage: "record.circle", action: model.toggleRecording)
                .labelStyle(.titleAndIcon)
                .buttonStyle(ThemedButtonStyle())
                .disabled(!isAudioReady)
                .help(isAudioReady ? "localSDR.recordHelp" : "localSDR.recordNeedsConnection")
        }
    }

    private var isAudioReady: Bool {
        if case .connected = model.state { return true }
        return false
    }
}

/// The native Kiwi view: waterfall, `header` (the window's own connection
/// row), tuning, meter and audio, rig link, spots, receiver controls and
/// the status line. The MyKiwiSDR window and the WebSDR window's native
/// view of any Kiwi. The owner connects/disconnects `model` and turns
/// `spots` off when it goes away.
struct LocalSDRPanel<Header: View>: View {
    @AppStorage(TransmitHold.pauseWaterfallKey) private var pauseWaterfall = true
    @ObservedObject var model: LocalSDRModel
    @ObservedObject var spots: DXSpotStore
    @ViewBuilder var header: Header

    /// The frequency field's text in kHz, committed on Return.
    @State private var frequencyDraft = ""
    @FocusState private var frequencyFocused: Bool
    @State private var receiverExpanded = false

    private static var steps: [Int] { [100, 1_000, 5_000] }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            LocalSDRWaterfallView(model: model, store: model.waterfall, spots: spots)
                .frame(minHeight: 240, maxHeight: .infinity)
            Divider()
            header
            Divider()
            tuningRow
            HStack(spacing: 16) {
                LocalSDRMeterView(meter: model.meter)
                    .frame(maxWidth: .infinity, alignment: .leading)
                audioControls
            }
            rigLinkRow
            HStack(spacing: 16) {
                DXLabelsControl(model: model)
                DXSpotsControl(store: spots)
            }
            .toggleStyle(.switch)
            DisclosureGroup("common.receiver", isExpanded: $receiverExpanded) {
                LocalSDRReceiverControls(model: model)
                    .padding(.top, 6)
            }
            Divider()
            Text(verbatim: model.recordingNote.map { "\(statusText) · \($0)" } ?? statusText)
                .font(.caption)
                .themedSecondaryForeground()
                .lineLimit(2)
                .frame(maxWidth: .infinity, alignment: .leading)
        }
        .onAppear { frequencyDraft = Self.kHzText(model.frequencyHz) }
        .onChange(of: model.frequencyHz) { _, hz in
            if !frequencyFocused { frequencyDraft = Self.kHzText(hz) }
        }
    }

    // MARK: - Rows

    private var tuningRow: some View {
        HStack(spacing: 10) {
            // In a box like the S-meter's under it, same width, in the VFO
            // boxes' themed digits — a size down where the font (7-segment,
            // padded with unlit 8s) is too wide for the box.
            ViewThatFits(in: .horizontal) {
                ForEach([26, 22, 18] as [CGFloat], id: \.self) { size in
                    VFODigitsText(text: FrequencyFormat.dotted(model.frequencyHz), size: size)
                }
            }
            .padding(.horizontal, 10)
            .frame(width: 190, height: 40, alignment: .trailing)
            .background(RoundedRectangle(cornerRadius: 8).fill(Color.black))
            .overlay(
                RoundedRectangle(cornerRadius: 8)
                    .strokeBorder(Color.gray.opacity(0.6), lineWidth: 1.5)
            )
            TextField("localSDR.frequencyKHz", text: $frequencyDraft)
                .textFieldStyle(.roundedBorder)
                .fontDesign(.monospaced)
                .frame(width: 110)
                .focused($frequencyFocused)
                .onSubmit(commitFrequency)
                .help("localSDR.frequencyHelp")
            ForEach(Self.steps, id: \.self) { step in
                HStack(spacing: 2) {
                    Button { model.step(byHz: -step) } label: { Image(systemName: "chevron.left") }
                        .buttonStyle(ThemedButtonStyle())
                    Text(verbatim: Self.stepLabel(step))
                        .font(.caption.monospacedDigit())
                        .frame(minWidth: 34)
                    Button { model.step(byHz: step) } label: { Image(systemName: "chevron.right") }
                        .buttonStyle(ThemedButtonStyle())
                }
            }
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

    /// One line where it fits, else the TX and rig switches on a second.
    private var rigLinkRow: some View {
        ViewThatFits(in: .horizontal) {
            HStack(spacing: 14) {
                followControls
                rigControls
                rigLinkNote
            }
            VStack(alignment: .leading, spacing: 6) {
                HStack(spacing: 14) {
                    followControls
                    rigLinkNote
                }
                HStack(spacing: 14) { rigControls }
            }
        }
        .toggleStyle(.switch)
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    @ViewBuilder
    private var followControls: some View {
        Toggle("localSDR.followRig", isOn: $model.followRig)
            .help("localSDR.followRigHelp")
            .fixedSize()
        if !model.lockedRigLink {
            SDRFollowSidePicker(model: model)
                .fixedSize()
        }
        Toggle("localSDR.followRigWidth", isOn: Binding(get: { model.followRigWidth }, set: model.setFollowRigWidth))
            .help("localSDR.followRigWidthHelp")
            .disabled(!model.followRig)
            .fixedSize()
    }

    @ViewBuilder
    private var rigControls: some View {
        Toggle("localSDR.tuneRig", isOn: $model.tuneRig)
            .help("localSDR.tuneRigHelp")
            .fixedSize()
        Toggle("localSDR.muteOnTx", isOn: $model.muteOnTransmit)
            .help("localSDR.muteOnTxHelp")
            .fixedSize()
        Toggle("localSDR.pauseWaterfallOnTx", isOn: $pauseWaterfall)
            .help("localSDR.pauseWaterfallOnTxHelp")
            .fixedSize()
    }

    /// Why Follow or Tune rig isn't acting, if it isn't.
    @ViewBuilder
    private var rigLinkNote: some View {
        if let note = model.rigLinkNote {
            Text(verbatim: note)
                .font(.caption)
                .foregroundStyle(.orange)
                .lineLimit(2)
                .frame(minWidth: 120, maxWidth: 260, alignment: .leading)
        }
    }

    private var audioControls: some View {
        HStack(spacing: 8) {
            Image(systemName: "speaker.fill").themedSecondaryForeground()
            Slider(value: $model.volume, in: 0...1)
                .frame(width: 140)
                .help("localSDR.volume")
            Button(action: model.toggleMuted) {
                Label(model.isMuted ? "localSDR.muted" : "localSDR.mute",
                      systemImage: model.isMuted ? "speaker.slash.fill" : "speaker.wave.2")
            }
            .labelStyle(.titleAndIcon)
            .buttonStyle(ThemedButtonStyle(isOn: model.isMuted, prominentWhenOn: false))
            .foregroundStyle(model.isMuted ? .red : .primary)
            .fixedSize()
        }
    }

    // MARK: - Helpers

    private func commitFrequency() {
        let text = frequencyDraft.trimmingCharacters(in: .whitespaces).replacingOccurrences(of: ",", with: ".")
        if let kHz = Double(text), kHz > 0 {
            model.setFrequency(Int((kHz * 1000).rounded()))
        }
        frequencyDraft = Self.kHzText(model.frequencyHz)
    }

    /// kHz with only the decimals it needs, always with a "." (frequencies
    /// don't follow the locale).
    static func kHzText(_ hz: Int) -> String {
        let kHz = Double(hz) / 1000
        var text = String(format: "%.3f", locale: Locale(identifier: "en_US_POSIX"), kHz)
        while text.hasSuffix("0") { text.removeLast() }
        if text.hasSuffix(".") { text.removeLast() }
        return text
    }

    private static func stepLabel(_ hz: Int) -> String {
        hz >= 1000 ? "\(hz / 1000) kHz" : "\(hz) Hz"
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
            Self.message(for: error)
        }
    }

    static func message(for error: KiwiSDRError) -> String { error.localizedMessage }
}

/// The Kiwi's S-meter on the main window's meter face (Settings →
/// Appearance → S-Meter), with the dBm reading and the ADC overload flag
/// beside it. S9 = −73 dBm, 6 dB per unit (the HF convention — the Kiwi
/// covers 0–30 MHz), so the face's dB-over-S9 is dBm + 73.
struct LocalSDRMeterView: View {
    @ObservedObject var meter: LocalSDRMeterStore
    @AppStorage(AppearanceSettings.sMeterStyleKey) private var style: SMeterStyle = .lighted
    /// The receiver's name on the meter's face.
    var label = "MyKiwiSDR"

    /// The main window's meter size (`ContentView.meterWidth`, 280:120).
    private static let width: CGFloat = 190

    var body: some View {
        HStack(spacing: 12) {
            SMeterView(
                smeterDb: meter.dBm.map { $0 + 73 },
                swr: nil,
                ptt: false,
                style: style,
                receiveOnly: true,
                label: label
            )
            // Digital is a single S line here (no TX meter), so it's short.
            .frame(width: Self.width, height: style == .digital ? 30 : Self.width * 120 / 280)
            VStack(alignment: .leading, spacing: 4) {
                Text(verbatim: sUnits)
                    .font(.title3.monospacedDigit().bold())
                Text(verbatim: dBmText)
                    .font(.callout.monospacedDigit())
                    .themedSecondaryForeground()
                if meter.overload {
                    Text("localSDR.adcOverload")
                        .font(.caption.bold())
                        .foregroundStyle(.red)
                }
            }
            .frame(minWidth: 90, alignment: .leading)
        }
    }

    private var sUnits: String {
        guard let dBm = meter.dBm else { return "S–" }
        if dBm > -73 { return "S9+\(Int((dBm + 73).rounded()))" }
        return "S\(max(0, Int(((dBm + 127) / 6).rounded(.down))))"
    }

    private var dBmText: String {
        guard let dBm = meter.dBm else { return "— dBm" }
        return "\(Int(dBm.rounded())) dBm"
    }
}
