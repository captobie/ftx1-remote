import Combine
import SwiftUI

/// Where each DX spot's callsign tag goes on the waterfall's spot strip:
/// two rows of tags, each centred on its frequency and kept inside the
/// strip. The newest and most-spotted get their place first; a spot whose
/// tag fits on neither row still gets its tick. Pure, so it's testable.
struct DXSpotLayout {
    struct Tag: Equatable {
        let spot: DXSpot
        /// nil = no room for its tag (tick only).
        let rect: CGRect?
        let x: CGFloat
    }

    static let rowHeight: CGFloat = 14
    static let rows = 2
    static let height: CGFloat = rowHeight * CGFloat(rows) + 2
    static let gap: CGFloat = 3

    /// `charWidth` is the tag font's advance (monospaced).
    static func place(_ spots: [DXSpot], x: (Int) -> CGFloat, width: CGFloat,
                      charWidth: CGFloat = 6.7) -> [Tag] {
        let order = spots.indices.sorted { a, b in
            let sa = spots[a], sb = spots[b]
            if sa.receivedAt != sb.receivedAt { return sa.receivedAt > sb.receivedAt }
            if sa.count != sb.count { return sa.count > sb.count }
            return sa.frequencyHz < sb.frequencyHz
        }
        var taken = Array(repeating: [CGRect](), count: rows)
        var rects = [CGRect?](repeating: nil, count: spots.count)
        for index in order {
            let centre = x(spots[index].frequencyHz)
            guard centre >= 0, centre <= width else { continue }
            let tagWidth = CGFloat(spots[index].dxCall.count) * charWidth + 8
            let left = min(max(centre - tagWidth / 2, 0), max(width - tagWidth, 0))
            for row in 0..<rows {
                let rect = CGRect(x: left, y: CGFloat(row) * (rowHeight + 1), width: tagWidth, height: rowHeight)
                let padded = rect.insetBy(dx: -gap / 2, dy: 0)
                if !taken[row].contains(where: { $0.intersects(padded) }) {
                    taken[row].append(padded)
                    rects[index] = rect
                    break
                }
            }
        }
        return spots.indices.compactMap { index in
            let centre = x(spots[index].frequencyHz)
            guard centre >= 0, centre <= width else { return nil }
            return Tag(spot: spots[index], rect: rects[index], x: centre)
        }
    }

    /// Full colour up to 5 minutes old, fading to 45% at `DXSpotStore.maxAge`.
    static func opacity(age: TimeInterval) -> Double {
        let fresh: TimeInterval = 5 * 60
        guard age > fresh else { return 1 }
        let t = min((age - fresh) / (DXSpotStore.maxAge - fresh), 1)
        return 1 - 0.55 * t
    }
}

/// The strip of callsign tags between the band bar and the waterfall. Its
/// own observed view, so a spot arriving redraws only this and the ticks.
struct LocalSDRSpotStrip: View {
    @ObservedObject var store: DXSpotStore
    let lowHz: Double
    let spanHz: Double
    let width: CGFloat
    let onTune: (DXSpot) -> Void

    var body: some View {
        TimelineView(.periodic(from: .now, by: 30)) { timeline in
            let tags = layout
            ZStack(alignment: .topLeading) {
                Color.black
                Canvas { context, size in
                    for tag in tags where tag.rect == nil {
                        var tick = Path()
                        tick.move(to: CGPoint(x: tag.x, y: size.height - 6))
                        tick.addLine(to: CGPoint(x: tag.x, y: size.height))
                        context.stroke(tick, with: .color(.cyan.opacity(0.6)), lineWidth: 1)
                    }
                    for tag in tags {
                        guard let rect = tag.rect else { continue }
                        var stem = Path()
                        stem.move(to: CGPoint(x: tag.x, y: rect.maxY))
                        stem.addLine(to: CGPoint(x: tag.x, y: size.height))
                        context.stroke(stem, with: .color(.cyan.opacity(0.7)), lineWidth: 1)
                    }
                }
                .allowsHitTesting(false)
                ForEach(tags.filter { $0.rect != nil }, id: \.spot.id) { tag in
                    tagView(tag, now: timeline.date)
                }
                if store.isEnabled, tags.isEmpty {
                    Text(emptyText)
                        .font(.caption2)
                        .foregroundStyle(.white.opacity(0.45))
                        .padding(.leading, 6)
                        .padding(.top, 1)
                        .allowsHitTesting(false)
                }
            }
        }
        .frame(width: width, height: DXSpotLayout.height)
        .clipped()
    }

    private var layout: [DXSpotLayout.Tag] {
        let spots = store.spots(lowHz: lowHz, highHz: lowHz + spanHz)
        return DXSpotLayout.place(spots, x: { CGFloat((Double($0) - lowHz) / spanHz) * width }, width: width)
    }

    private var emptyText: LocalizedStringKey {
        store.state == .connected ? "localSDR.spots.noneInView" : "localSDR.spots.waiting"
    }

    private func tagView(_ tag: DXSpotLayout.Tag, now: Date) -> some View {
        let rect = tag.rect!
        let spot = tag.spot
        return Button {
            onTune(spot)
        } label: {
            Text(verbatim: spot.dxCall)
                .font(.caption2.monospaced().weight(.semibold))
                .foregroundStyle(.black)
                .lineLimit(1)
                .fixedSize()
                .frame(width: rect.width, height: rect.height)
                .background(RoundedRectangle(cornerRadius: 3).fill(spot.count > 1 ? Color.cyan : Color.teal))
        }
        .buttonStyle(.plain)
        .opacity(DXSpotLayout.opacity(age: now.timeIntervalSince(spot.receivedAt)))
        .help(Text(verbatim: Self.detail(spot, now: now)))
        .contextMenu {
            Button { onTune(spot) } label: { Text("localSDR.spots.tune", bundle: .module) }
            Text(verbatim: Self.detail(spot, now: now))
        }
        .offset(x: rect.minX, y: rect.minY)
    }

    /// "JA1XYZ 14025.0 kHz · de W3LPL 12:34Z (6 min) · CW 599 · ×2".
    static func detail(_ spot: DXSpot, now: Date) -> String {
        let kHz = String(format: "%.1f", locale: Locale(identifier: "en_US_POSIX"),
                         Double(spot.frequencyHz) / 1000)
        var formatter = Date.FormatStyle(date: .omitted, time: .shortened, timeZone: TimeZone(identifier: "UTC")!)
        formatter.locale = Locale(identifier: "en_GB")
        let minutes = max(Int(now.timeIntervalSince(spot.receivedAt) / 60), 0)
        let age = String(localized: "localSDR.spots.age \(minutes)", bundle: .module)
        var parts = ["\(spot.dxCall) \(kHz) kHz",
                     "de \(spot.spotter) \(spot.time.formatted(formatter))Z (\(age))"]
        if !spot.comment.isEmpty { parts.append(spot.comment) }
        if spot.count > 1 { parts.append("×\(spot.count)") }
        return parts.joined(separator: " · ")
    }
}

/// Each spot in view as a faint line down the waterfall.
struct LocalSDRSpotTicks: View {
    @ObservedObject var store: DXSpotStore
    let lowHz: Double
    let spanHz: Double

    var body: some View {
        let spots = store.spots(lowHz: lowHz, highHz: lowHz + spanHz)
        Canvas { context, size in
            for spot in spots {
                let x = CGFloat((Double(spot.frequencyHz) - lowHz) / spanHz) * size.width
                var line = Path()
                line.move(to: CGPoint(x: x, y: 0))
                line.addLine(to: CGPoint(x: x, y: size.height))
                context.stroke(line, with: .color(.cyan.opacity(0.28)),
                               style: StrokeStyle(lineWidth: 1, dash: [3, 4]))
            }
        }
        .allowsHitTesting(false)
    }
}

/// The waterfall's Spots switch and the cluster's state: "Spots" (off
/// whenever the window opens), then "dxc.ve7cc.net · 42 spots", what's
/// missing, or why the link is down. On iOS a gear beside it edits the
/// node (the iPad has no Settings screen); the Mac's is in Settings →
/// Devices.
public struct DXSpotsControl: View {
    @ObservedObject var store: DXSpotStore
    #if os(iOS)
    @AppStorage(DXSpotStore.hostKey) private var host = ""
    @State private var editingHost = false
    #endif

    public init(store: DXSpotStore) {
        self.store = store
    }

    public var body: some View {
        HStack(spacing: 8) {
            Toggle(isOn: Binding(get: { store.isEnabled }, set: { store.setEnabled($0) })) {
                Text("localSDR.spots.toggle", bundle: .module)
            }
            .fixedSize()
            .help(Text("localSDR.spots.toggleHelp", bundle: .module))
            #if os(iOS)
            Button {
                editingHost = true
            } label: {
                Image(systemName: "gearshape")
            }
            .popover(isPresented: $editingHost) { hostEditor }
            #endif
            if store.isEnabled {
                Text(statusText)
                    .font(.caption)
                    .foregroundStyle(isProblem ? AnyShapeStyle(.orange) : AnyShapeStyle(.secondary))
                    .lineLimit(1)
                    .truncationMode(.middle)
            }
        }
    }

    private var isProblem: Bool {
        switch store.state {
        case .needsCallsign, .badHost, .failed: true
        default: false
        }
    }

    private var statusText: String {
        let host = DXSpotStore.savedHost
        switch store.state {
        case .off: return ""
        case .needsCallsign:
            #if os(iOS)
            return String(localized: "localSDR.spots.needsCallsign.ios", bundle: .module)
            #else
            return String(localized: "localSDR.spots.needsCallsign", bundle: .module)
            #endif
        case .badHost: return String(localized: "localSDR.spots.badHost \(host)", bundle: .module)
        case .connecting, .loggingIn: return String(localized: "localSDR.spots.connecting \(host)", bundle: .module)
        case .connected: return String(localized: "localSDR.spots.connected \(host) \(store.spots.count)", bundle: .module)
        case .failed(let problem, let retrying):
            let reason = Self.reason(problem, host: host)
            return retrying ? String(localized: "localSDR.spots.retrying \(reason)", bundle: .module) : reason
        }
    }

    static func reason(_ problem: DXClusterProblem, host: String) -> String {
        switch problem {
        case .hostNotFound: String(localized: "localSDR.spots.problem.hostNotFound \(host)", bundle: .module)
        case .refused: String(localized: "localSDR.spots.problem.refused \(host)", bundle: .module)
        case .timedOut: String(localized: "localSDR.spots.problem.timedOut \(host)", bundle: .module)
        case .closed: String(localized: "localSDR.spots.problem.closed \(host)", bundle: .module)
        case .passwordRequired: String(localized: "localSDR.spots.problem.password \(host)", bundle: .module)
        case .other(let text): text
        }
    }

    #if os(iOS)
    private var hostEditor: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("localSDR.spots.node", bundle: .module).font(.headline)
            TextField(DXSpotStore.defaultHost, text: $host)
                .textFieldStyle(.roundedBorder)
                .textInputAutocapitalization(.never)
                .autocorrectionDisabled()
                .keyboardType(.URL)
                .frame(minWidth: 260)
            Text("localSDR.spots.nodeHelp", bundle: .module)
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
        .padding()
        .frame(maxWidth: 340)
    }
    #endif
}
