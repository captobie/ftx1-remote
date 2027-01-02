import SwiftUI

/// The rig's on-screen status indicators as lamps — lit when active, dim
/// when not. Display only. One row at its own size (the Mac), or `rows` rows
/// of equal-width lamps filling the width given (the iPad).
public struct RigStatusStrip: View {
    private let items: [RigStatusItem]
    private let rows: Int

    public init(items: [RigStatusItem], rows: Int = 1) {
        self.items = items
        self.rows = max(1, rows)
    }

    public var body: some View {
        if rows == 1 {
            HStack(spacing: 3) {
                ForEach(items) { cell($0) }
            }
            .fixedSize()
        } else {
            let perRow = (items.count + rows - 1) / rows
            Grid(horizontalSpacing: 3, verticalSpacing: 3) {
                ForEach(Array(stride(from: 0, to: items.count, by: perRow)), id: \.self) { start in
                    GridRow {
                        ForEach(items[start..<min(start + perRow, items.count)]) { cell($0) }
                    }
                }
            }
        }
    }

    @ViewBuilder
    private func cell(_ item: RigStatusItem) -> some View {
        if item.isBlinking {
            TimelineView(.periodic(from: .now, by: 0.4)) { context in
                lamp(item)
                    .opacity(Int(context.date.timeIntervalSinceReferenceDate / 0.4).isMultiple(of: 2) ? 1 : 0.3)
            }
        } else {
            lamp(item)
        }
    }

    private func lamp(_ item: RigStatusItem) -> some View {
        Text(verbatim: item.label)
            .font(.caption.weight(.semibold))
            .lineLimit(1)
            .minimumScaleFactor(0.7)
            // Wide enough for the longest label in a cell, so a lamp
            // changing text ("+/−" to "ARS") doesn't move its neighbours.
            .frame(minWidth: rows == 1 ? 30 : 0, maxWidth: rows == 1 ? nil : .infinity,
                   maxHeight: rows == 1 ? nil : .infinity)
            .padding(.horizontal, rows == 1 ? 4 : 2)
            .padding(.vertical, 3)
            .foregroundStyle(item.isOn ? AnyShapeStyle(.white) : AnyShapeStyle(.tertiary))
            .background {
                RoundedRectangle(cornerRadius: 4)
                    .fill(item.isOn ? AnyShapeStyle(.tint) : AnyShapeStyle(.quaternary.opacity(0.5)))
            }
            .accessibilityAddTraits(item.isOn ? .isSelected : [])
    }
}
