import Combine
import FT8Kit
import FTX1Core
import os
import SwiftUI

/// The app's two decoders, sharing one PSK Reporter upload (one switch for
/// both, as on the Mac).
@MainActor
struct DigitalSessions {
    let ft8: FT8Session
    let ft4: FT8Session

    init(ptt: AnyPublisher<Bool, Never>) {
        let uploader = PSKReporterUploader(ptt: ptt, logSubsystem: "com.ftx1remote.ipad")
        ft8 = FT8Session(mode: .ft8, uploader: uploader)
        ft4 = FT8Session(mode: .ft4, uploader: uploader)
    }

    func ingest(pcm: Data, channel: ReceiveAudioChannel) {
        ft8.ingest(pcm: pcm, channel: channel)
        ft4.ingest(pcm: pcm, channel: channel)
    }
}

/// The iPad's FT8 or FT4 decoder: the Mac's (`FT8Kit`) fed the route's
/// 8 kHz MAIN/SUB audio (`onReceiveAudio`). Owned by the app, so the decoded
/// list outlives the window; decoding runs only while the window shows.
@MainActor
final class FT8Session {
    let store: FT8Store
    let uploader: PSKReporterUploader
    private let coordinator: FT8DecodeCoordinator
    /// MAIN's and SUB's frequencies, read by the decoder on its own queue
    /// at the start of each slot.
    private let dials = OSAllocatedUnfairLock(initialState: (main: 0, sub: 0))

    init(mode: FT8Kit.Mode, uploader: PSKReporterUploader) {
        store = FT8Store(mode: mode, channels: ReceiveAudioChannel.rigReceivers)
        coordinator = FT8DecodeCoordinator(mode: mode, logSubsystem: "com.ftx1remote.ipad")
        self.uploader = uploader
        let dials = dials
        coordinator.dialFrequencyProvider = { @Sendable channel in
            dials.withLock { channel == .sub ? $0.sub : $0.main }
        }
        coordinator.setChannel(store.channel)
        store.onChannelChanged = { [coordinator] in coordinator.setChannel($0) }
        coordinator.onSpotsDecoded = { [store, uploader] decoded in
            MainActor.assumeIsolated {
                let spots = decoded.map { FT8Spot(coordinatorSpot: $0, mode: store.mode.name) }
                store.record(spots)
                uploader.enqueue(spots)
            }
        }
        coordinator.onCycleStatusChanged = { [store] status in
            MainActor.assumeIsolated { store.updateCycleStatus(status) }
        }
    }

    func setDials(main: Int, sub: Int) {
        dials.withLock { $0 = (main, sub) }
    }

    func ingest(pcm: Data, channel: ReceiveAudioChannel) {
        store.noteAudio(from: channel)
        guard store.isRunning, channel == store.channel else { return }
        // Int16 little-endian, the relay's format.
        let samples = pcm.withUnsafeBytes { raw in
            raw.bindMemory(to: Int16.self).map { Float($0) / 32768 }
        }
        coordinator.ingest(samples: samples, sampleRate: AudioStreamFormat.sampleRate, channel: channel)
    }

    func start() {
        store.isRunning = true
        coordinator.start()
        uploader.start(store.mode)
    }

    func stop() {
        store.isRunning = false
        coordinator.stop()
        uploader.stop(store.mode)
    }
}

/// The FT8 or FT4 floating window's content, on both routes.
struct FT8Pane: View {
    let session: FT8Session
    let mainHz: Int
    let subHz: Int
    /// The rig is in single-receive display: no SUB.
    let singleReceive: Bool

    @ObservedObject private var store: FT8Store
    @ObservedObject private var uploader: PSKReporterUploader
    @AppStorage(StationSettings.callsignKey) private var myCall = ""
    @AppStorage(StationSettings.gridSquareKey) private var myGrid = ""
    @State private var showingStation = false

    init(session: FT8Session, mainHz: Int, subHz: Int, singleReceive: Bool) {
        self.session = session
        self.mainHz = mainHz
        self.subHz = subHz
        self.singleReceive = singleReceive
        store = session.store
        uploader = session.uploader
    }

    var body: some View {
        VStack(spacing: 8) {
            statusRow
            sourceRow
            pskReporterRow
            Divider()
            spotList
        }
        .onAppear {
            session.setDials(main: mainHz, sub: subHz)
            session.start()
        }
        .onDisappear { session.stop() }
        .onChange(of: mainHz) { session.setDials(main: mainHz, sub: subHz) }
        .onChange(of: subHz) { session.setDials(main: mainHz, sub: subHz) }
        .sheet(isPresented: $showingStation) { FT8StationSheet() }
    }

    private var statusRow: some View {
        TimelineView(.periodic(from: .now, by: 1)) { context in
            HStack {
                statusLabel
                Spacer()
                if let last = store.lastCycleCompletedAt {
                    Text("ft8List.lastCycle \(last, style: .time)")
                }
                // Rounded up, as on the Mac.
                Text("ft8List.nextInS \(Self.secondsToNextSlot(context.date, store.mode.slotTimeSeconds))")
                    .monospacedDigit()
            }
            .font(.callout)
            .foregroundStyle(.secondary)
        }
    }

    private static func secondsToNextSlot(_ date: Date, _ slot: Double) -> Int {
        Int((slot - date.timeIntervalSince1970.truncatingRemainder(dividingBy: slot)).rounded(.up))
    }

    @ViewBuilder
    private var statusLabel: some View {
        switch store.cycleStatus {
        case .idle: Label("ft8List.idle", systemImage: "waveform")
        case .accumulating: Label("ft8List.receiving", systemImage: "waveform").foregroundStyle(.blue)
        case .decoding: Label("ft8List.decoding", systemImage: "waveform").foregroundStyle(.orange)
        }
    }

    private var subUnavailableReason: String? {
        if singleReceive { return String(localized: "common.subIsOffThe") }
        if !store.isSubAudioAvailable { return String(localized: "cwPane.noSubAudioYet") }
        return nil
    }

    private var sourceRow: some View {
        HStack(spacing: 12) {
            Picker("common.receiver", selection: $store.channel) {
                ForEach(store.offeredChannels, id: \.self) { channel in
                    Text(verbatim: channel.title).tag(channel)
                        .selectionDisabled(channel == .sub && subUnavailableReason != nil)
                }
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .fixedSize()
            if store.channel == .sub, let subUnavailableReason {
                Text(verbatim: subUnavailableReason)
                    .font(.callout)
                    .foregroundStyle(.secondary)
            }
            Spacer(minLength: 0)
            Button("common.clear") { store.clear() }
                .buttonStyle(.bordered)
                .disabled(store.spots.isEmpty)
        }
    }

    private var call: String { myCall.trimmingCharacters(in: .whitespaces) }
    private var stationIsSet: Bool { !call.isEmpty && !myGrid.trimmingCharacters(in: .whitespaces).isEmpty }

    private var pskReporterRow: some View {
        HStack(spacing: 10) {
            Toggle("ft8List.uploadToPskReporter", isOn: $uploader.isEnabled)
                .fixedSize()
                .disabled(!stationIsSet)
            Group {
                if !stationIsSet {
                    Text("ft8Pane.setStation")
                } else if let error = uploader.lastError {
                    Text("ft8List.uploadFailed \(error)").foregroundStyle(.red)
                } else if uploader.isEnabled {
                    Text("ft8List.pskQueuedSent \(uploader.pendingCount) \(uploader.sentThisSession)")
                }
            }
            .font(.footnote)
            .foregroundStyle(.secondary)
            .lineLimit(2)
            Spacer(minLength: 0)
            if stationIsSet, let url = mapURL {
                Link("ft8List.viewOnPskReporter", destination: url)
                    .font(.callout)
            }
            Button("cwSendSection.station") { showingStation = true }
                .buttonStyle(.bordered)
        }
    }

    private var mapURL: URL? {
        var components = URLComponents(string: "https://pskreporter.info/pskmap.html")
        components?.queryItems = [URLQueryItem(name: "callsign", value: call.uppercased())]
        return components?.url
    }

    private var spotList: some View {
        VStack(spacing: 4) {
            FT8Row(time: Text("ft8List.time"), receiver: Text("ft8List.source"), mhz: Text("ft8List.freqMHz"),
                   snr: Text(verbatim: "SNR"), dt: Text(verbatim: "DT"),
                   message: Text("common.message"), grid: Text("ft8List.grid"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .padding(.horizontal, 8)
            List(store.spots.reversed()) { spot in
                FT8Row(time: Text(spot.utcTimestamp, format: .dateTime.hour().minute().second()),
                       receiver: Text(verbatim: spot.channel.title),
                       mhz: Text(verbatim: FrequencyFormat.mhz(spot.absoluteFrequencyHz, fractionDigits: 4)),
                       snr: Text(verbatim: spot.snrDb > 0 ? "+\(spot.snrDb)" : "\(spot.snrDb)"),
                       dt: Text(verbatim: String(format: "%+.1f", spot.dtSeconds)),
                       message: Text(verbatim: spot.messageText),
                       grid: Text(verbatim: spot.spottedGrid ?? ""))
                    .font(.footnote.monospaced())
                    .listRowInsets(EdgeInsets(top: 2, leading: 8, bottom: 2, trailing: 8))
                    .environment(\.defaultMinListRowHeight, 24)
            }
            .listStyle(.plain)
            .environment(\.defaultMinListRowHeight, 24)
            .clipShape(RoundedRectangle(cornerRadius: 8))
            .overlay {
                if store.spots.isEmpty {
                    ContentUnavailableView(
                        "ft8List.noDecodesYet",
                        systemImage: "antenna.radiowaves.left.and.right",
                        description: Text("ft8List.decodedMessagesWill \(store.mode.name) \(store.mode.name)"))
                }
            }
        }
    }
}

/// One line of the spot list, and its header.
private struct FT8Row: View {
    let time: Text
    let receiver: Text
    let mhz: Text
    let snr: Text
    let dt: Text
    let message: Text
    let grid: Text

    var body: some View {
        HStack(spacing: 8) {
            time.frame(width: 84, alignment: .leading)
            receiver.frame(width: 42, alignment: .leading)
            mhz.frame(width: 72, alignment: .trailing)
            snr.frame(width: 30, alignment: .trailing)
            dt.frame(width: 36, alignment: .trailing)
            message.frame(maxWidth: .infinity, alignment: .leading)
            grid.frame(width: 40, alignment: .leading)
        }
        .lineLimit(1)
        .minimumScaleFactor(0.8)
    }
}

/// The operator's call and grid (`StationSettings`, this iPad's copy — the
/// CW macros' too), which PSK Reporter uploads are sent as.
private struct FT8StationSheet: View {
    @AppStorage(StationSettings.callsignKey) private var myCall = ""
    @AppStorage(StationSettings.gridSquareKey) private var myGrid = ""
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            Form {
                TextField("cwSendSection.myCallsign", text: $myCall)
                    .textInputAutocapitalization(.characters)
                TextField("cwSendSection.myGridSquare", text: $myGrid)
            }
            .autocorrectionDisabled()
            .navigationTitle("cwSendSection.station")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("common.done") { dismiss() }
                }
            }
        }
        .presentationDetents([.medium])
    }
}
