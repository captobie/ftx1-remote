import FTX1Core
import FreeDVKit
import SwiftUI

/// The iPad's FreeDV window, on both routes: the Mac's RADE V1 receiver
/// (`FreeDVKit`) fed the route's 8 kHz MAIN/SUB audio, its decoded speech
/// played here and the callsigns heard at each end-of-over listed, and its
/// transmitter (`FreeDVSender`) from the iPad's microphone, and FreeDV
/// Reporter (opt-in). Decodes and stays on the Reporter only while the
/// window shows.
struct FreeDVPane: View {
    let singleReceive: Bool
    let rigInfo: FreeDVRigInfo
    /// The route in use, for transmit.
    let link: any FreeDVTransmitLink & TuneLink
    /// Mutes (and gives back) the rig's own audio on a receiver while the
    /// decoded speech of that receiver plays.
    let muteRig: (Bool, FilterSide) -> Void

    @EnvironmentObject private var receiver: FreeDVReceiver
    @EnvironmentObject private var sender: FreeDVSender
    @EnvironmentObject private var reporter: FreeDVReporter
    @Environment(\.scenePhase) private var scenePhase
    @AppStorage("freedv.listTab") private var listTab = "heard"
    @AppStorage(StationSettings.callsignKey) private var callsign = ""
    @AppStorage(StationSettings.gridSquareKey) private var grid = ""

    var body: some View {
        VStack(spacing: 8) {
            header
            FreeDVStatusLine(status: receiver.status)
            notes
            FreeDVReporterRow()
            if reporter.enabled {
                Picker("freeDVWindow.list", selection: $listTab) {
                    Text("freeDVWindow.heardTab \(receiver.heard.count)").tag("heard")
                    Text("freeDVWindow.reporterTab \(reporter.stations.count)").tag("reporter")
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .fixedSize()
            }
            if reporter.enabled, listTab == "reporter" {
                FreeDVReporterList { link.tuneFromFreeDVReporter(frequencyHz: $0) }
            } else {
                heard
            }
            Divider()
            FreeDVTransmitRow()
        }
        .onAppear {
            sender.use(link)
            receiver.rigInfoChanged(rigInfo)
            receiver.start()
            updateReporter()
            reporter.setActive(true)
        }
        .onDisappear {
            // Not left keyed with nobody watching: closing ends the over.
            sender.finish()
            receiver.stop()
            reporter.setActive(false)
            muteRig(false, .main)
            muteRig(false, .sub)
        }
        .onChange(of: scenePhase) { _, phase in
            if phase != .active { sender.stop() }
        }
        .onChange(of: rigInfo) { _, info in
            receiver.rigInfoChanged(info)
            updateReporter()
        }
        .onChange(of: receiver.isReceivingVoice) { _, _ in updateRigAudio() }
        .onChange(of: receiver.channel) { _, _ in
            updateRigAudio()
            updateReporter()
        }
        .onChange(of: sender.isActive) { _, active in reporter.setTransmitting(active) }
        // Reconnects with the new call or grid.
        .onChange(of: "\(callsign)|\(grid)") { _, _ in reporter.stationChanged() }
    }

    /// Our frequency on the Reporter: the receiver this window listens to.
    private func updateReporter() {
        let hz = receiver.channel == .sub ? rigInfo.subFrequencyHz : rigInfo.mainFrequencyHz
        reporter.setFrequency(hz.flatMap { $0 > 0 ? $0 : nil })
        reporter.setTransmitting(sender.isActive)
    }

    private func updateRigAudio() {
        muteRig(receiver.isReceivingVoice && receiver.channel == .main, .main)
        muteRig(receiver.isReceivingVoice && receiver.channel == .sub, .sub)
    }

    private var header: some View {
        HStack(spacing: 12) {
            Picker("common.receiver", selection: $receiver.channel) {
                ForEach(ReceiveAudioChannel.rigReceivers, id: \.self) { channel in
                    Text(verbatim: channel.title).tag(channel)
                        .selectionDisabled(channel == .sub && (singleReceive || !receiver.isSubAudioAvailable))
                }
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .fixedSize()
            Spacer(minLength: 0)
            Button {
                receiver.isMuted.toggle()
            } label: {
                Image(systemName: receiver.isMuted ? "speaker.slash.fill" : "speaker.wave.2.fill")
                    .frame(width: 22)
            }
            .accessibilityLabel(receiver.isMuted ? "freeDVWindow.unmuteHelp" : "freeDVWindow.muteHelp")
            Slider(value: $receiver.volume, in: 0...1)
                .frame(maxWidth: 160)
                .disabled(receiver.isMuted)
                .accessibilityLabel("freeDVWindow.volume")
            Button {
                receiver.clearHeard()
            } label: {
                Image(systemName: "trash")
            }
            .accessibilityLabel("freeDVWindow.clearTheList")
            .disabled(receiver.heard.isEmpty)
        }
        .buttonStyle(.bordered)
    }

    /// What might keep FreeDV from being heard, and what's happening to the
    /// rig's audio.
    @ViewBuilder
    private var notes: some View {
        VStack(alignment: .leading, spacing: 3) {
            if receiver.isPausedForTransmit {
                Text("common.pausedWhileTransmitting")
            }
            if let hint = receiver.modeHint {
                let source = receiver.channel.title, mode = hint.mode.displayName
                switch hint.expected {
                case .lower: Text("freeDVWindow.useLSB \(source) \(mode)")
                case .upper: Text("freeDVWindow.useUSB \(source) \(mode)")
                case .either: Text("freeDVWindow.useSSB \(source) \(mode)")
                }
            }
            if receiver.isReceivingVoice {
                Text("freeDVWindow.rigAudioMuted \(receiver.channel.title)")
            }
        }
        .font(.footnote)
        .foregroundStyle(.secondary)
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var heard: some View {
        List(receiver.heard) { station in
            HStack(spacing: 12) {
                Text(verbatim: Self.timeFormatter.string(from: station.time))
                    .monospacedDigit()
                    .foregroundStyle(.secondary)
                Text(verbatim: station.callsign)
                    .font(.body.monospaced().weight(.semibold))
                    .textSelection(.enabled)
                Spacer(minLength: 0)
                Text(verbatim: station.snrDB.map { "\(Int($0.rounded())) dB" } ?? "—")
                    .monospacedDigit()
                Text(verbatim: station.frequencyHz.map { FrequencyFormat.dotted($0) } ?? "—")
                    .monospacedDigit()
                Text(verbatim: station.channel.title)
                    .foregroundStyle(.secondary)
            }
            .font(.callout)
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .background(Color(.systemBackground), in: RoundedRectangle(cornerRadius: 8))
        .overlay {
            if receiver.heard.isEmpty {
                Text("freeDVPane.placeholder")
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
                    .padding(30)
                    .allowsHitTesting(false)
            }
        }
    }

    private static let timeFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.dateFormat = "HH:mm:ss"
        formatter.timeZone = TimeZone(identifier: "UTC")
        formatter.locale = Locale(identifier: "en_US_POSIX")
        return formatter
    }()
}

/// TX/RX, elapsed time, microphone meter, output level, and what the
/// end-of-over will carry.
private struct FreeDVTransmitRow: View {
    @EnvironmentObject private var sender: FreeDVSender
    @AppStorage(StationSettings.callsignKey) private var callsign = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 12) {
                Button {
                    if sender.state == .idle { sender.start(.toggle) } else { sender.finish() }
                } label: {
                    Label(sender.state == .idle ? "freeDVWindow.transmit" : "freeDVWindow.receive",
                          systemImage: sender.state == .idle ? "mic.fill" : "ear")
                        .frame(minWidth: 90, minHeight: 30)
                }
                .buttonStyle(.borderedProminent)
                .tint(sender.state == .idle ? .accentColor : .red)
                .keyboardShortcut("t")
                .disabled(sender.state == .finishing)
                if let startedAt = sender.startedAt {
                    TimelineView(.periodic(from: startedAt, by: 1)) { context in
                        let total = max(0, Int(context.date.timeIntervalSince(startedAt)))
                        Text(verbatim: String(format: "%d:%02d", total / 60, total % 60))
                            .monospacedDigit()
                            .foregroundStyle(.red)
                    }
                    FreeDVMicMeter(level: sender.micLevel)
                }
                Spacer(minLength: 0)
                Text("freeDVWindow.level")
                Slider(value: $sender.levelDB, in: FreeDVSender.levelRange, step: 1)
                    .frame(maxWidth: 140)
                Text(verbatim: "\(Int(sender.levelDB)) dB")
                    .monospacedDigit()
            }
            Group {
                if let message = sender.statusMessage {
                    Text(verbatim: message).foregroundStyle(.orange)
                } else if callsign.trimmingCharacters(in: .whitespaces).isEmpty {
                    Text("freeDVPane.noCallsign")
                } else {
                    Text("freeDVWindow.sendsCallsign \(callsign.uppercased())")
                }
            }
            .font(.footnote)
            .foregroundStyle(.secondary)
        }
        .font(.callout)
    }
}

/// The microphone's peak, −60…0 dBFS: green, yellow above −12, red above
/// −3. The only view observing `FreeDVMicLevelStore`.
private struct FreeDVMicMeter: View {
    @ObservedObject var level: FreeDVMicLevelStore

    var body: some View {
        let fraction = CGFloat((level.peakDB + 60) / 60)
        ZStack(alignment: .leading) {
            Capsule().fill(Color.secondary.opacity(0.2))
            Capsule()
                .fill(level.peakDB > -3 ? Color.red : (level.peakDB > -12 ? Color.yellow : Color.green))
                .frame(width: max(0, min(1, fraction)) * 90)
        }
        .frame(width: 90, height: 8)
    }
}

/// Sync, SNR and tuning offset: the only view observing `status`.
private struct FreeDVStatusLine: View {
    @ObservedObject var status: FreeDVStatusStore

    var body: some View {
        HStack(spacing: 16) {
            HStack(spacing: 6) {
                Circle()
                    .fill(status.sync ? Color.green : Color.secondary.opacity(0.4))
                    .frame(width: 10, height: 10)
                Text(status.sync ? "freeDVWindow.receiving" : "freeDVWindow.noSignal")
                    .fontWeight(status.sync ? .semibold : .regular)
            }
            Group {
                Text("freeDVWindow.snr \(Int(status.snrDB.rounded()))")
                Text("freeDVWindow.offset \(Self.signed(status.frequencyOffsetHz))")
            }
            .monospacedDigit()
            .foregroundStyle(status.sync ? .primary : .secondary)
            Spacer(minLength: 0)
        }
        .font(.callout)
    }

    private static func signed(_ hz: Float) -> String {
        let value = Int(hz.rounded())
        return value > 0 ? "+\(value)" : "\(value)"
    }
}
