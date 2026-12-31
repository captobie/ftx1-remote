import Combine
import FTX1Core
import FTX1Digi
import SwiftUI

/// The iPad's RTTY / BPSK31 / BPSK63 window, on both routes: the Mac's
/// decoder (`FTX1Digi`) fed the route's 8 kHz MAIN/SUB audio, and its
/// sender (`DigiSendSection`). Decodes only while the window shows.
struct DigiPane<Controller: RigController & DigiTransmitLink>: View {
    let controller: Controller
    let rigInfo: DigiRigInfo

    @EnvironmentObject private var receiver: DigiReceiver
    @EnvironmentObject private var sender: DigiSender
    @Environment(\.scenePhase) private var scenePhase
    /// The send box has the keyboard: the settings and browser make room.
    @State private var isTyping = false

    var body: some View {
        VStack(spacing: 8) {
            DigiHeader(singleReceive: controller.rigState.singleReceive == true)
            if !isTyping {
                DigiSettings(controller: controller)
            }
            DigiStrip(meters: receiver.meters)
                .frame(height: isTyping ? 60 : 90)
            DigiStatus(meters: receiver.meters)
            if receiver.mode.isPSK, receiver.browserEnabled, !isTyping {
                DigiBrowser(store: receiver.browser, meters: receiver.meters)
                    .frame(height: 120)
            }
            DigiText()
            Divider()
            DigiSendSection(controller: controller, isTyping: $isTyping)
        }
        .onAppear {
            sender.use(controller)
            receiver.rigInfoChanged(rigInfo)
            receiver.start()
        }
        // Not left keyed with nobody watching: closing acts as RX (what's
        // typed goes out, then the tail and unkey).
        .onDisappear {
            sender.finish()
            receiver.stop()
        }
        .onChange(of: scenePhase) { _, phase in
            if phase != .active { sender.stop() }
        }
        .onChange(of: rigInfo) { _, info in receiver.rigInfoChanged(info) }
        .alert(Text(verbatim: "RTTY/PSK"), isPresented: Binding(
            get: { receiver.errorMessage != nil },
            set: { if !$0 { receiver.errorMessage = nil } }
        )) {
            Button("common.done", role: .cancel) {}
        } message: {
            Text(verbatim: receiver.errorMessage ?? "")
        }
    }
}

private struct DigiHeader: View {
    let singleReceive: Bool
    @EnvironmentObject private var receiver: DigiReceiver

    private var subUnavailableReason: String? {
        if singleReceive { return String(localized: "common.subIsOffThe") }
        if !receiver.isSubAudioAvailable { return String(localized: "cwPane.noSubAudioYet") }
        return nil
    }

    var body: some View {
        HStack(spacing: 12) {
            Picker("digiWindow.mode", selection: $receiver.mode) {
                ForEach(DigiMode.allCases, id: \.self) { mode in
                    Text(verbatim: mode.title).tag(mode)
                }
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .fixedSize()
            Picker("common.receiver", selection: $receiver.channel) {
                ForEach(ReceiveAudioChannel.rigReceivers, id: \.self) { channel in
                    Text(verbatim: channel.title).tag(channel)
                        .selectionDisabled(channel == .sub && subUnavailableReason != nil)
                }
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .fixedSize()
            Spacer(minLength: 0)
            Button {
                UIPasteboard.general.string = receiver.decodedText
            } label: {
                Image(systemName: "doc.on.doc")
            }
            .accessibilityLabel("common.copy")
            .disabled(receiver.decodedText.isEmpty)
            Button {
                receiver.clearText()
            } label: {
                Image(systemName: "trash")
            }
            .accessibilityLabel("common.clear")
            .disabled(receiver.decodedText.isEmpty)
        }
        .buttonStyle(.bordered)
    }
}

private struct DigiSettings<Controller: RigController>: View {
    let controller: Controller
    @EnvironmentObject private var receiver: DigiReceiver
    @State private var isReadingRigTones = false

    var body: some View {
        VStack(spacing: 6) {
            HStack(spacing: 12) {
                if receiver.mode == .rtty {
                    Text("digiWindow.shift")
                    Picker("digiWindow.shift", selection: $receiver.rttyShiftHz) {
                        ForEach(RTTYSettings.shifts, id: \.self) { shift in
                            Text(verbatim: "\(Int(shift)) Hz").tag(shift)
                        }
                    }
                    Text("digiWindow.baud")
                    Picker("digiWindow.baud", selection: $receiver.rttyBaud) {
                        ForEach(RTTYSettings.bauds, id: \.self) { baud in
                            Text(verbatim: baud == 45.45 ? "45.45" : "\(Int(baud))").tag(baud)
                        }
                    }
                    Toggle("digiWindow.reverse", isOn: $receiver.rttyReverse)
                    Toggle(isOn: $receiver.rttyUnshiftOnSpace) { Text(verbatim: "USOS") }
                } else {
                    Toggle("digiWindow.browser", isOn: $receiver.browserEnabled)
                }
                Spacer(minLength: 0)
            }
            .toggleStyle(.button)
            HStack(spacing: 12) {
                Toggle(isOn: $receiver.afcEnabled) { Text(verbatim: "AFC") }
                    .toggleStyle(.button)
                Text("digiWindow.squelch")
                Slider(value: $receiver.squelch, in: 0...0.9)
                Button("digiWindow.rigTones") {
                    Task { await useRigTones() }
                }
                .buttonStyle(.bordered)
                .disabled(isReadingRigTones)
            }
        }
        .lineLimit(1)
    }

    /// As on the Mac: RTTY from the rig's MARK FREQUENCY and SHIFT
    /// (EX010514/15), PSK from its PSK TONE (EX010417).
    private func useRigTones() async {
        isReadingRigTones = true
        defer { isReadingRigTones = false }
        if receiver.mode == .rtty {
            guard let markCode = await controller.readMenuItem(p1: 1, p2: 5, p3: 14).flatMap(Int.init),
                  let shiftCode = await controller.readMenuItem(p1: 1, p2: 5, p3: 15).flatMap(Int.init),
                  RTTYSettings.shifts.indices.contains(shiftCode)
            else {
                receiver.errorMessage = String(localized: "digiWindow.rigTonesFailed")
                return
            }
            let mark: Double = markCode == 0 ? 1275 : 2125
            let shift = RTTYSettings.shifts[shiftCode]
            receiver.rttyShiftHz = shift
            receiver.setCenter(mark + shift / 2)
        } else {
            guard let toneCode = await controller.readMenuItem(p1: 1, p2: 4, p3: 17).flatMap(Int.init) else {
                receiver.errorMessage = String(localized: "digiWindow.rigTonesFailed")
                return
            }
            receiver.setCenter(toneCode == 0 ? 1000 : 1500)
        }
    }
}

/// The tuning strip: a waterfall over 0–3 kHz of the decoder's audio with
/// the decoder's frequency marked. A tap tunes there, snapped to the signal.
private struct DigiStrip: View {
    @ObservedObject var meters: DigiMeterStore
    @EnvironmentObject private var receiver: DigiReceiver
    @StateObject private var waterfall = DigiStripModel()

    private static let spanHz = DigiDecoder.stripSpanHz
    private static let scaleHeight: CGFloat = 16

    var body: some View {
        GeometryReader { geometry in
            let width = geometry.size.width
            let height = geometry.size.height - Self.scaleHeight
            VStack(spacing: 0) {
                ZStack(alignment: .topLeading) {
                    Color.black
                    if let image = waterfall.image {
                        Image(decorative: image, scale: 1)
                            .resizable()
                            .interpolation(.none)
                    }
                    markers(width: width, height: height)
                    if receiver.mode.isPSK, receiver.browserEnabled {
                        DigiBrowserMarks(store: receiver.browser, width: width)
                    }
                }
                .frame(width: width, height: height)
                .clipped()
                .contentShape(Rectangle())
                .onTapGesture { location in
                    let hz = Double(location.x / max(width, 1)) * Self.spanHz
                    receiver.setCenter(waterfall.snap(hz, mode: receiver.mode, shiftHz: receiver.rttyShiftHz))
                }
                scale(width: width)
            }
        }
        .onReceive(meters.$row) { waterfall.append($0) }
    }

    private func x(_ hz: Double, width: CGFloat) -> CGFloat {
        CGFloat(hz / Self.spanHz) * width
    }

    @ViewBuilder
    private func markers(width: CGFloat, height: CGFloat) -> some View {
        let center = meters.trackedHz
        if receiver.mode == .rtty {
            let half = receiver.rttyShiftHz / 2
            ForEach([center - half, center + half], id: \.self) { hz in
                Rectangle()
                    .fill(Color.yellow.opacity(0.85))
                    .frame(width: 1.5, height: height)
                    .offset(x: x(hz, width: width) - 0.75)
            }
        } else {
            let bandwidth = receiver.mode.bandwidthHz(rtty: receiver.rttySettings)
            let left = x(center - bandwidth / 2, width: width)
            Rectangle()
                .strokeBorder(Color.yellow.opacity(0.85), lineWidth: 1.5)
                .frame(width: max(x(center + bandwidth / 2, width: width) - left, 3), height: height)
                .offset(x: left)
        }
    }

    private func scale(width: CGFloat) -> some View {
        ZStack(alignment: .topLeading) {
            ForEach(Array(stride(from: 500, to: Int(Self.spanHz), by: 500)), id: \.self) { hz in
                Text(verbatim: "\(hz)")
                    .font(.system(size: 10, design: .monospaced))
                    .foregroundStyle(.secondary)
                    .fixedSize()
                    .offset(x: x(Double(hz), width: width) - 12, y: 2)
            }
        }
        .frame(width: width, height: Self.scaleHeight, alignment: .topLeading)
    }
}

/// The strip's bitmap and newest row.
@MainActor
private final class DigiStripModel: ObservableObject {
    @Published private(set) var image: CGImage?
    private var bitmap: WaterfallBitmap?
    private var lastRow: [Float] = []

    func append(_ row: [Float]) {
        guard !row.isEmpty else { return }
        if bitmap == nil || lastRow.count != row.count {
            bitmap = WaterfallBitmap(binCount: row.count, historyRows: 64)
        }
        lastRow = row
        image = bitmap?.appendRow(row)
    }

    /// The Mac's `DigiWaterfallModel.snap`: RTTY, the centre with the most
    /// energy on both tones within half a shift; PSK, the strongest bin
    /// within 40 Hz (a finger is wider than a mouse pointer).
    func snap(_ hz: Double, mode: DigiMode, shiftHz: Double) -> Double {
        guard !lastRow.isEmpty else { return hz }
        let binHz = DigiDecoder.stripSpanHz / Double(lastRow.count)
        func level(_ frequency: Double) -> Float {
            let bin = Int((frequency / binHz).rounded())
            guard bin >= 1, bin < lastRow.count - 1 else { return 0 }
            return max(lastRow[bin - 1], lastRow[bin], lastRow[bin + 1])
        }
        let reach = mode == .rtty ? shiftHz / 2 : 40
        var best = hz
        var bestScore: Float = -1
        var candidate = hz - reach
        while candidate <= hz + reach {
            let score = mode == .rtty
                ? min(level(candidate - shiftHz / 2), level(candidate + shiftHz / 2))
                : level(candidate)
            if score > bestScore {
                bestScore = score
                best = candidate
            }
            candidate += binHz
        }
        return best
    }
}

/// Green ticks on the strip for the PSK browser's channels.
private struct DigiBrowserMarks: View {
    @ObservedObject var store: PSKBrowserStore
    let width: CGFloat

    var body: some View {
        ZStack(alignment: .topLeading) {
            ForEach(store.channels) { channel in
                Rectangle()
                    .fill(channel.isActive ? Color.green : Color.gray)
                    .frame(width: 2, height: 9)
                    .offset(x: CGFloat(channel.frequencyHz / DigiDecoder.stripSpanHz) * width - 1)
            }
        }
        .frame(width: width, alignment: .topLeading)
        .allowsHitTesting(false)
    }
}

private struct DigiStatus: View {
    @ObservedObject var meters: DigiMeterStore
    @EnvironmentObject private var receiver: DigiReceiver

    var body: some View {
        HStack(spacing: 12) {
            Text(verbatim: "\(Int(meters.trackedHz.rounded())) Hz")
                .font(.system(.callout, design: .monospaced))
                .frame(minWidth: 70, alignment: .leading)
            Text("digiWindow.quality")
                .foregroundStyle(.secondary)
            ProgressView(value: Double(meters.quality))
                .tint(Double(meters.quality) >= receiver.squelch ? .green : .secondary)
                .frame(width: 90)
            if let note {
                Text(verbatim: note)
                    .foregroundStyle(.secondary)
                    .lineLimit(2)
            }
            Spacer(minLength: 0)
        }
        .font(.callout)
    }

    private var note: String? {
        if receiver.isPausedForTransmit {
            return String(localized: "common.pausedWhileTransmitting")
        }
        if let mode = receiver.unsuitableSourceMode {
            return String(localized: "digiWindow.sourceIsIn \(receiver.channel.title) \(mode.displayName)")
        }
        return nil
    }
}

/// One line per PSK signal in the passband; a tap moves the main decoder.
private struct DigiBrowser: View {
    @ObservedObject var store: PSKBrowserStore
    @ObservedObject var meters: DigiMeterStore
    @EnvironmentObject private var receiver: DigiReceiver

    var body: some View {
        ScrollView {
            LazyVStack(spacing: 0) {
                ForEach(store.channels) { channel in
                    row(channel)
                }
            }
        }
        .overlay {
            if store.channels.isEmpty {
                Text("digiWindow.browserPlaceholder")
                    .font(.callout)
                    .foregroundStyle(.secondary)
            }
        }
        .background(Color(.systemBackground), in: RoundedRectangle(cornerRadius: 8))
    }

    private func row(_ channel: PSKBrowserChannel) -> some View {
        let isTracked = abs(channel.frequencyHz - meters.trackedHz) < receiver.mode.bandwidthHz(rtty: receiver.rttySettings) / 2
        return Button {
            receiver.setCenter(channel.frequencyHz)
        } label: {
            HStack(spacing: 10) {
                Text(verbatim: "\(Int(channel.frequencyHz.rounded()))")
                    .font(.system(.callout, design: .monospaced))
                    .frame(width: 44, alignment: .trailing)
                Capsule()
                    .fill(Double(channel.quality) >= receiver.squelch ? Color.green : Color.secondary.opacity(0.5))
                    .frame(width: max(3, 36 * CGFloat(channel.quality)), height: 5)
                    .frame(width: 36, alignment: .leading)
                Text(verbatim: channel.text)
                    .font(.system(size: 14, design: .monospaced))
                    .lineLimit(1)
                    .truncationMode(.head)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
            .opacity(channel.isActive ? 1 : 0.5)
            .padding(.horizontal, 8)
            .frame(minHeight: 32)
            .contentShape(Rectangle())
            .background(isTracked ? Color.accentColor.opacity(0.18) : Color.clear)
        }
        .buttonStyle(.plain)
    }
}

/// The decoded text, newest at the bottom, this station's own
/// transmissions in red.
private struct DigiText: View {
    @EnvironmentObject private var receiver: DigiReceiver

    private var attributed: AttributedString {
        var result = AttributedString()
        for run in receiver.runs {
            var part = AttributedString(run.text)
            if run.isTransmit { part.foregroundColor = .red }
            result += part
        }
        return result
    }

    var body: some View {
        ScrollView {
            Group {
                if receiver.runs.isEmpty {
                    Text("digiPane.placeholder")
                        .foregroundStyle(.secondary)
                } else {
                    Text(attributed)
                        .textSelection(.enabled)
                }
            }
            .font(.system(size: 17, design: .monospaced))
            .frame(maxWidth: .infinity, alignment: .topLeading)
            .padding(10)
        }
        .defaultScrollAnchor(.bottom, for: .sizeChanges)
        .frame(maxHeight: .infinity)
        .background(Color(.systemBackground), in: RoundedRectangle(cornerRadius: 8))
    }
}
