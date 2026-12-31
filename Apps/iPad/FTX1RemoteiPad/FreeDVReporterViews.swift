import FTX1Core
import FreeDVKit
import SwiftUI

/// The FreeDV window's opt-in switch for FreeDV Reporter (qso.freedv.org),
/// the connection's state and our status message.
struct FreeDVReporterRow: View {
    @EnvironmentObject private var reporter: FreeDVReporter
    @State private var draft = ""
    @FocusState private var editingMessage: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 10) {
                Toggle("freeDVWindow.reportToFreeDVReporter", isOn: $reporter.enabled)
                    .fixedSize()
                if reporter.enabled {
                    Spacer(minLength: 0)
                    TextField("freeDVWindow.message", text: $draft)
                        .textFieldStyle(.roundedBorder)
                        .frame(maxWidth: 240)
                        .focused($editingMessage)
                        .onSubmit { reporter.message = draft }
                        .onChange(of: editingMessage) { _, editing in
                            if !editing { reporter.message = draft }
                        }
                }
            }
            if reporter.enabled {
                HStack(spacing: 6) {
                    Circle().fill(statusColor).frame(width: 8, height: 8)
                    Text(statusText).lineLimit(2)
                }
            } else {
                Text("freeDVPane.reportHelp")
            }
        }
        .font(.footnote)
        .foregroundStyle(.secondary)
        .frame(maxWidth: .infinity, alignment: .leading)
        .onAppear { draft = reporter.message }
    }

    private var statusColor: Color {
        switch reporter.status {
        case .connected: .green
        case .connecting: .yellow
        case .retrying, .needsStation: .orange
        case .off: .secondary
        }
    }

    private var statusText: String {
        switch reporter.status {
        case .off: ""
        case .needsStation: String(localized: "freeDVPane.reporterNeedsStation")
        case .connecting: String(localized: "freeDVWindow.reporterConnecting")
        case .connected: String(localized: "freeDVWindow.reporterConnected \(reporter.stations.count)")
        case .retrying(let reason): String(localized: "freeDVWindow.reporterRetrying \(reason)")
        }
    }
}

/// Everyone on FreeDV Reporter. A double tap (or the touch-and-hold menu)
/// tunes MAIN there; a single tap does nothing, so scrolling can't retune.
struct FreeDVReporterList: View {
    /// Tunes MAIN; returns why it couldn't.
    let tune: (Int) -> String?

    @EnvironmentObject private var reporter: FreeDVReporter
    @State private var tuneError: String?

    var body: some View {
        List(reporter.stations) { station in
            row(station)
                .contentShape(Rectangle())
                .onTapGesture(count: 2) { tuneTo(station) }
                .contextMenu {
                    if let hz = station.frequencyHz {
                        Button("freeDVWindow.tuneMain \(FrequencyFormat.dotted(hz))") { tuneTo(station) }
                    }
                }
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .background(Color(.systemBackground), in: RoundedRectangle(cornerRadius: 8))
        .overlay {
            if reporter.stations.isEmpty {
                Text(reporter.status == .connected ? "freeDVWindow.reporterEmpty" : "freeDVWindow.reporterNotConnected")
                    .foregroundStyle(.secondary)
                    .allowsHitTesting(false)
            }
        }
        .alert("FreeDV", isPresented: Binding(get: { tuneError != nil }, set: { if !$0 { tuneError = nil } })) {
            Button("common.ok", role: .cancel) {}
        } message: {
            Text(tuneError ?? "")
        }
    }

    private func row(_ station: FreeDVReporterStation) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            HStack(spacing: 10) {
                Text(verbatim: station.callsign)
                    .font(.body.monospaced().weight(.semibold))
                Text(verbatim: station.gridSquare)
                    .font(.callout.monospaced())
                    .foregroundStyle(.secondary)
                if station.transmitting {
                    Text(verbatim: "TX")
                        .font(.caption.weight(.bold))
                        .foregroundStyle(.white)
                        .padding(.horizontal, 4)
                        .background(Color.red, in: RoundedRectangle(cornerRadius: 3))
                }
                Spacer(minLength: 0)
                Text(verbatim: station.mode ?? (station.receiveOnly ? "RX" : "—"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                Text(verbatim: station.frequencyHz.map { FrequencyFormat.dotted($0) } ?? "—")
                    .font(.callout)
                    .monospacedDigit()
            }
            HStack(spacing: 10) {
                if let call = station.lastHeardCallsign {
                    Text(verbatim: "◂ \(call) \(station.lastHeardSNR.map { "\(Int($0.rounded())) dB" } ?? "")")
                        .monospacedDigit()
                }
                Text(verbatim: station.message)
                    .lineLimit(1)
                Spacer(minLength: 0)
                Text(verbatim: station.lastUpdate.map { Self.timeFormatter.string(from: $0) } ?? "")
                    .monospacedDigit()
            }
            .font(.caption)
            .foregroundStyle(.secondary)
        }
    }

    private func tuneTo(_ station: FreeDVReporterStation) {
        guard let hz = station.frequencyHz else { return }
        tuneError = tune(hz)
    }

    private static let timeFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.dateFormat = "HH:mm"
        formatter.timeZone = TimeZone(identifier: "UTC")
        formatter.locale = Locale(identifier: "en_US_POSIX")
        return formatter
    }()
}
