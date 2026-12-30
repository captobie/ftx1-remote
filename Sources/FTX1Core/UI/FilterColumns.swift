import SwiftUI

/// Shared column widths that line the Filter controls up with each other:
/// a name (or on/off button) column, sliders that fill what's left, a value
/// column and a trailing button column. Set by the iPad's `FilterPanel`;
/// nil (the Mac) leaves every control at its own size.
public struct FilterColumns: Equatable, Sendable {
    public var label: CGFloat
    public var value: CGFloat
    public var trailing: CGFloat

    public init(label: CGFloat = 96, value: CGFloat = 80, trailing: CGFloat = 48) {
        self.label = label
        self.value = value
        self.trailing = trailing
    }
}

extension EnvironmentValues {
    @Entry public var filterColumns: FilterColumns?
}

extension View {
    /// A slider's width: what's left of the row in columns, else `width`.
    @ViewBuilder
    func filterSliderWidth(_ width: CGFloat, columns: FilterColumns?) -> some View {
        if columns == nil {
            frame(width: width)
        } else {
            frame(minWidth: 60, maxWidth: .infinity)
        }
    }
}
