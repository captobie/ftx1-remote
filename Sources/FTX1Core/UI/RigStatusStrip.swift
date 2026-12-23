import SwiftUI

/// The rig's on-screen status indicators as one row of lamps — lit when
/// active, dim when not. Display only.
public struct RigStatusStrip: View {
    private let items: [RigStatusItem]

    public init(items: [RigStatusItem]) {
        self.items = items
    }

    public var body: some View {
        HStack(spacing: 3) {
            ForEach(items) { item in
                if item.isBlinking {
                    TimelineView(.periodic(from: .now, by: 0.4)) { context in
                        lamp(item)
                            .opacity(Int(context.date.timeIntervalSinceReferenceDate / 0.4).isMultiple(of: 2) ? 1 : 0.3)
                    }
                } else {
                    lamp(item)
                }
            }
        }
        .fixedSize()
    }

    private func lamp(_ item: RigStatusItem) -> some View {
        Text(verbatim: item.label)
            .font(.caption.weight(.semibold))
            // Wide enough for the longest label in a cell, so a lamp
            // changing text ("+/−" to "ARS") doesn't move its neighbours.
            .frame(minWidth: 30)
            .padding(.horizontal, 4)
            .padding(.vertical, 3)
            .foregroundStyle(item.isOn ? AnyShapeStyle(.white) : AnyShapeStyle(.tertiary))
            .background {
                RoundedRectangle(cornerRadius: 4)
                    .fill(item.isOn ? AnyShapeStyle(.tint) : AnyShapeStyle(.quaternary.opacity(0.5)))
            }
            .accessibilityAddTraits(item.isOn ? .isSelected : [])
    }
}
