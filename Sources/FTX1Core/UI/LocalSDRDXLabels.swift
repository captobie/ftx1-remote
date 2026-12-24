import SwiftUI

/// Where each of the Kiwi's DX labels goes on the label strip: rows of
/// tags centred on their frequencies. A label that fits on no row keeps
/// only its tick, and is named in the detail of the tag that covers it.
/// Pure, so it's testable.
struct KiwiDXLabelLayout {
    struct Tag: Equatable {
        let label: KiwiDXLabel
        /// nil = no room for its tag (tick only).
        let rect: CGRect?
        let x: CGFloat
        /// This label and any without room that fall under its tag.
        var covered: [KiwiDXLabel]
    }

    static let rowHeight: CGFloat = 14
    static let rows = 3
    static let height: CGFloat = (rowHeight + 1) * CGFloat(rows) + 1
    static let gap: CGFloat = 3
    static let maxCharacters = 18

    static func title(_ label: KiwiDXLabel) -> String {
        guard label.name.count > maxCharacters else { return label.name.isEmpty ? "·" : label.name }
        return label.name.prefix(maxCharacters - 1) + "…"
    }

    /// Stations on the air get their places before off-schedule ones; else
    /// in the Kiwi's own (frequency) order.
    static func place(_ labels: [KiwiDXLabel], x: (Int) -> CGFloat, width: CGFloat,
                      charWidth: CGFloat = 6.2) -> [Tag] {
        let order = labels.indices.sorted {
            (labels[$0].isOffSchedule ? 1 : 0, $0) < (labels[$1].isOffSchedule ? 1 : 0, $1)
        }
        var taken = Array(repeating: [CGRect](), count: rows)
        var rects = [CGRect?](repeating: nil, count: labels.count)
        for index in order {
            let centre = x(labels[index].displayHz)
            guard centre >= 0, centre <= width else { continue }
            let tagWidth = CGFloat(title(labels[index]).count) * charWidth + 8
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
        var tags: [Tag] = labels.indices.compactMap { index in
            let centre = x(labels[index].displayHz)
            guard centre >= 0, centre <= width else { return nil }
            return Tag(label: labels[index], rect: rects[index], x: centre,
                       covered: rects[index] == nil ? [] : [labels[index]])
        }
        for hidden in tags where hidden.rect == nil {
            if let index = tags.firstIndex(where: { tag in
                tag.rect.map { $0.minX...$0.maxX ~= hidden.x } ?? false
            }) {
                tags[index].covered.append(hidden.label)
            }
        }
        return tags
    }

    /// "WWV · 10000.00 kHz · time signals", one line per label.
    static func detail(_ labels: [KiwiDXLabel]) -> String {
        labels.map { label in
            let kHz = String(format: "%.2f", locale: Locale(identifier: "en_US_POSIX"),
                             Double(label.frequencyHz) / 1000)
            var parts = [label.name, "\(kHz) kHz"]
            if !label.notes.isEmpty { parts.append(label.notes) }
            return parts.joined(separator: " · ")
        }
        .joined(separator: "\n")
    }
}

/// The strip of the Kiwi's DX labels under the band bar. It also asks for
/// the list: on every pan or zoom (once it settles), when the Kiwi says
/// its list changed, and every 5 minutes for the schedules.
struct LocalSDRDXLabelStrip: View {
    @ObservedObject var store: KiwiDXLabelStore
    let lowHz: Double
    let spanHz: Double
    let zoom: Int
    let width: CGFloat
    let request: (_ lowHz: Double, _ highHz: Double, _ zoom: Int, _ width: Int) -> Void
    let onTune: (KiwiDXLabel) -> Void

    private struct RequestKey: Equatable {
        let lowHz, spanHz: Double
        let zoom, width, generation: Int
    }

    var body: some View {
        let tags = KiwiDXLabelLayout.place(
            store.labels, x: { CGFloat((Double($0) - lowHz) / spanHz) * width }, width: width)
        ZStack(alignment: .topLeading) {
            Color.black
            Canvas { context, size in
                for tag in tags {
                    var stem = Path()
                    stem.move(to: CGPoint(x: tag.x, y: tag.rect?.maxY ?? size.height - 5))
                    stem.addLine(to: CGPoint(x: tag.x, y: size.height))
                    context.stroke(stem, with: .color(color(tag.label).opacity(0.7)), lineWidth: 1)
                }
            }
            .allowsHitTesting(false)
            ForEach(tags.filter { $0.rect != nil }, id: \.label.id) { tag in
                tagView(tag)
            }
        }
        .frame(width: width, height: KiwiDXLabelLayout.height)
        .clipped()
        .task(id: RequestKey(lowHz: lowHz, spanHz: spanHz, zoom: zoom, width: Int(width),
                             generation: store.generation)) {
            try? await Task.sleep(for: .milliseconds(350))
            while !Task.isCancelled {
                request(lowHz, lowHz + spanHz, zoom, Int(width))
                try? await Task.sleep(for: .seconds(300))
            }
        }
    }

    private func color(_ label: KiwiDXLabel) -> Color {
        let css = store.color(for: label)
        return Color(red: css.red, green: css.green, blue: css.blue)
    }

    private func tagView(_ tag: KiwiDXLabelLayout.Tag) -> some View {
        let rect = tag.rect!
        return Button {
            onTune(tag.label)
        } label: {
            Text(verbatim: KiwiDXLabelLayout.title(tag.label))
                .font(.system(size: 10, design: .monospaced).weight(.medium))
                .foregroundStyle(.black)
                .lineLimit(1)
                .frame(width: rect.width, height: rect.height)
                .background(RoundedRectangle(cornerRadius: 3).fill(color(tag.label)))
        }
        .buttonStyle(.plain)
        .opacity(tag.label.isOffSchedule ? 0.5 : 1)
        .help(Text(verbatim: KiwiDXLabelLayout.detail(tag.covered)))
        .contextMenu {
            ForEach(tag.covered) { label in
                Button {
                    onTune(label)
                } label: {
                    Text(verbatim: KiwiDXLabelLayout.detail([label]))
                }
            }
        }
        .offset(x: rect.minX, y: rect.minY)
    }
}

/// The DX Labels switch (remembered, on by default), beside Spots. Greyed
/// for a receiver that has none (an RTL-SDR).
public struct DXLabelsControl: View {
    @ObservedObject var model: LocalSDRModel
    @ObservedObject var store: KiwiDXLabelStore

    public init(model: LocalSDRModel) {
        self.model = model
        store = model.dxLabels
    }

    public var body: some View {
        Toggle(isOn: Binding(get: { store.isEnabled }, set: { store.setEnabled($0) })) {
            Text("localSDR.dxLabels.toggle", bundle: .module)
        }
        .fixedSize()
        .disabled(model.isRTL)
        .help(Text("localSDR.dxLabels.toggleHelp", bundle: .module))
    }
}
