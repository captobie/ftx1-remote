import SwiftUI

/// The clarifier (CLAR): RX and TX chips, a slider, ±10/±100 Hz nudges,
/// the signed offset and CLEAR. Always MAIN's (`Clarifier.side`), whichever
/// receiver the rest of the filter block addresses; a MAIN tag says so
/// while the block is on SUB.
/// Generic over `RigController` like the other Filter-block views, so the
/// Mac and both iPad routes share it; `touchSized` gives the iPad 44 pt
/// targets.
///
/// The slider sends on release, not per 10 Hz tick (each value is a raw
/// "CF<s>01±dddd" write). Nudges send at once, from the value the last
/// nudge sent if the rig hasn't answered yet — the iPad's hub route has no
/// optimistic update, so quick taps would otherwise all start from the
/// same stale offset. An offset or TX CLAR change is refused while keyed
/// (`RigState.canChangeClarifierTransmit`): it would move the transmit
/// frequency after the transmit gate checked it.
public struct ClarifierControl<Controller: RigController>: View {
    @EnvironmentObject private var hub: Controller
    @Environment(\.filterColumns) private var columns
    private let touchSized: Bool
    private let twoLines: Bool
    @State private var dragValue: Double?
    @State private var pendingHz: Int?

    /// `twoLines`: always put the nudges and slider on a second line. The
    /// iPad does, so the row never widens its filter panel past the
    /// layout it would otherwise pick (`ViewThatFits` measures the ideal,
    /// one-line width).
    public init(touchSized: Bool = false, twoLines: Bool = false) {
        self.touchSized = touchSized
        self.twoLines = twoLines
    }

    public var body: some View {
        let side = Clarifier.side
        let clarifier = hub.rigState.clarifier(on: side)
        // One line where it fits; in a narrow column (the iPad's SDR split
        // screen) the nudges and slider go on a second line.
        Group {
            if let columns {
                columnLayout(clarifier, side: side, columns: columns)
            } else if twoLines {
                twoLineLayout(clarifier, side: side)
            } else {
                ViewThatFits(in: .horizontal) {
                    HStack(spacing: spacing) {
                        enables(clarifier, side: side)
                        adjusters(clarifier, side: side)
                        readoutAndClear(clarifier, side: side)
                    }
                    twoLineLayout(clarifier, side: side)
                }
            }
        }
        .disabled(clarifier == nil)
        // The rig answered (or 2 s passed): drop the pending value.
        .onChange(of: clarifier?.offsetHz) { _, hz in
            if hz == pendingHz { pendingHz = nil }
        }
        .task(id: pendingHz) {
            guard pendingHz != nil else { return }
            try? await Task.sleep(for: .seconds(2))
            pendingHz = nil
        }
    }

    private func twoLineLayout(_ clarifier: ClarifierState?, side: FilterSide) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: spacing) {
                enables(clarifier, side: side)
                readoutAndClear(clarifier, side: side)
            }
            HStack(spacing: spacing) {
                adjusters(clarifier, side: side)
            }
        }
    }

    /// Name column, chips, then offset and CLEAR at the right edge; the
    /// nudges and slider span the second line.
    private func columnLayout(_ clarifier: ClarifierState?, side: FilterSide, columns: FilterColumns) -> some View {
        VStack(spacing: 10) {
            // Offset and CLEAR drop to their own line in a narrow column.
            ViewThatFits(in: .horizontal) {
                HStack(spacing: 8) {
                    title.frame(width: columns.label)
                    chips(clarifier, side: side)
                    Spacer(minLength: 0)
                    readoutAndClear(clarifier, side: side)
                }
                VStack(spacing: 10) {
                    HStack(spacing: 8) {
                        title.frame(width: columns.label)
                        chips(clarifier, side: side)
                        Spacer(minLength: 0)
                    }
                    HStack(spacing: 8) {
                        Spacer(minLength: 0)
                        readoutAndClear(clarifier, side: side)
                    }
                }
            }
            // The slider gets its own line when the nudges would squeeze it.
            ViewThatFits(in: .horizontal) {
                HStack(spacing: 8) {
                    adjusters(clarifier, side: side)
                }
                .frame(minWidth: 420)
                VStack(spacing: 10) {
                    slider(clarifier, side: side)
                        .disabled(!canShiftTransmit)
                    HStack(spacing: 8) {
                        nudge("−100", by: -100, from: clarifier, side: side)
                        nudge("−10", by: -10, from: clarifier, side: side)
                        Spacer(minLength: 0)
                        nudge("+10", by: 10, from: clarifier, side: side)
                        nudge("+100", by: 100, from: clarifier, side: side)
                    }
                    .disabled(!canShiftTransmit)
                }
            }
        }
    }

    private var spacing: CGFloat { touchSized ? 10 : 6 }
    private var canShiftTransmit: Bool { hub.rigState.canChangeClarifierTransmit }

    @ViewBuilder
    private func enables(_ clarifier: ClarifierState?, side: FilterSide) -> some View {
        title
        chips(clarifier, side: side)
    }

    private var title: some View {
        VStack(spacing: 0) {
            Text("clarifierControl.clar", bundle: .module)
            if hub.rigState.activeFilterSide != Clarifier.side {
                // The filter block is on SUB; CLAR still acts on MAIN.
                Text(verbatim: "MAIN")
                    .font(.caption2)
                    .foregroundStyle(.secondary)
            }
        }
    }

    @ViewBuilder
    private func chips(_ clarifier: ClarifierState?, side: FilterSide) -> some View {
        chip("clarifierControl.rx", isOn: clarifier?.rxOn ?? false, warn: false) {
            if let clarifier { hub.send(.setClarifierRX(side: side, on: !clarifier.rxOn)) }
        }
        .help(String(localized: "clarifierControl.rxHelp", bundle: .module))

        chip("clarifierControl.tx", isOn: clarifier?.txOn ?? false, warn: true) {
            if let clarifier { hub.send(.setClarifierTX(side: side, on: !clarifier.txOn)) }
        }
        .disabled(!canShiftTransmit)
        .help(String(localized: "clarifierControl.txHelp", bundle: .module))
    }

    @ViewBuilder
    private func adjusters(_ clarifier: ClarifierState?, side: FilterSide) -> some View {
        Group {
            nudge("−100", by: -100, from: clarifier, side: side)
            nudge("−10", by: -10, from: clarifier, side: side)

            slider(clarifier, side: side)

            nudge("+10", by: 10, from: clarifier, side: side)
            nudge("+100", by: 100, from: clarifier, side: side)
        }
        .disabled(!canShiftTransmit)
    }

    private func slider(_ clarifier: ClarifierState?, side: FilterSide) -> some View {
        Slider(
            value: sliderValue(clarifier),
            in: Double(-Clarifier.sliderMaxHz)...Double(Clarifier.sliderMaxHz),
            step: Double(Clarifier.stepHz),
            onEditingChanged: { editing in
                if !editing, let dragValue {
                    send(Int(dragValue), side: side)
                    self.dragValue = nil
                }
            }
        )
        // Shrinks in a narrow column (the Mac's Integrated View) rather
        // than squeezing the nudge buttons' labels onto several lines.
        .frame(minWidth: 70, idealWidth: touchSized ? 200 : 150,
               maxWidth: columns != nil ? .infinity : touchSized ? 200 : 150)
    }

    @ViewBuilder
    private func readoutAndClear(_ clarifier: ClarifierState?, side: FilterSide) -> some View {
        Text(Clarifier.label(displayedHz(clarifier)))
            .monospacedDigit()
            .foregroundStyle(clarifier?.shiftsTransmit == true ? Color.orange : Color.primary)
            .frame(minWidth: touchSized ? 84 : 72, alignment: .trailing)

        Button {
            send(0, side: side)
        } label: {
            Text("clarifierControl.clear", bundle: .module)
                .frame(minHeight: touchSized ? 32 : nil)
        }
        .buttonStyle(ThemedButtonStyle())
        .disabled(displayedHz(clarifier) == 0 || !canShiftTransmit)
        .help(String(localized: "clarifierControl.clearHelp", bundle: .module))
    }

    private func chip(_ key: LocalizedStringKey, isOn: Bool, warn: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(key, bundle: .module)
                .frame(minWidth: touchSized ? 36 : nil, minHeight: touchSized ? 32 : nil)
        }
        .buttonStyle(ThemedButtonStyle(isOn: isOn))
        .tint(warn && isOn ? .orange : nil)
    }

    private func nudge(_ title: String, by delta: Int, from clarifier: ClarifierState?, side: FilterSide) -> some View {
        Button {
            send((pendingHz ?? clarifier?.offsetHz ?? 0) + delta, side: side)
        } label: {
            Text(verbatim: title)
                .monospacedDigit()
                .lineLimit(1)
                .frame(minWidth: touchSized ? 44 : nil, minHeight: touchSized ? 32 : nil)
        }
        .buttonStyle(ThemedButtonStyle())
        .fixedSize()
    }

    private func send(_ hz: Int, side: FilterSide) {
        let value = Clarifier.clamped(hz)
        pendingHz = value
        hub.send(.setClarifierOffset(side: side, hz: value))
    }

    private func displayedHz(_ clarifier: ClarifierState?) -> Int? {
        if let dragValue { return Clarifier.clamped(Int(dragValue)) }
        return pendingHz ?? clarifier?.offsetHz
    }

    private func sliderValue(_ clarifier: ClarifierState?) -> Binding<Double> {
        Binding(
            get: { dragValue ?? Double(pendingHz ?? clarifier?.offsetHz ?? 0) },
            set: { dragValue = $0 }
        )
    }
}

/// The VFO boxes' clarifier line: "RX CLAR +120" while RX CLAR is on, and
/// "TX CLAR +150" in orange while TX CLAR shifts the transmitter — so a
/// transmission off the dial frequency never goes unnoticed. Empty when
/// neither is on.
struct ClarifierIndicator: View {
    let clarifier: ClarifierState

    var body: some View {
        if clarifier.rxOn {
            Text("clarifierIndicator.rx \(Clarifier.label(clarifier.offsetHz))", bundle: .module)
                .font(.caption2)
                .foregroundStyle(.secondary)
                .lineLimit(1)
        }
        if clarifier.txOn {
            Text("clarifierIndicator.tx \(Clarifier.label(clarifier.offsetHz))", bundle: .module)
                .font(.caption2.weight(.semibold))
                .foregroundStyle(clarifier.shiftsTransmit ? Color.orange : Color.secondary)
                .lineLimit(1)
        }
    }
}
