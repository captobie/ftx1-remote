import FTX1Core
import SwiftUI

/// The Mac `ContentView`'s Filter block on the iPad, in a floating window
/// behind the top row's FILTER button (and in the SDR split screen's rig
/// column), as three boxes: MAIN/SUB and the Filter Function Display; the
/// filter controls, one per line; the clarifier. All the controls are the
/// shared `FTX1Core` views, lined up by `FilterColumns`, so this only
/// arranges them. Generic over `RigController` so both iPad screens can use
/// it — the hub screen drives it with `RigClientViewModel`, whose commands
/// and filter state already cross the WebSocket, and the Pi-direct screen
/// with `PiDirectViewModel` (`readsFilters`).
///
/// `spectrumStore` is the display's audio overlay, computed on the iPad
/// from the receive audio it already gets (`FilterSpectrumStore`); the
/// display turns it on only while it's on screen.
struct FilterPanel<Controller: RigController>: View {
    let spectrumStore: FilterSpectrumStore
    let isActive: Bool
    /// This panel's claim on the shared spectrum (`setActive`).
    @State private var holder = UUID()

    var body: some View {
        // Narrower columns where the panel is (the split screen's rig column).
        ViewThatFits(in: .horizontal) {
            boxes(FilterColumns()).frame(minWidth: 520)
            boxes(FilterColumns(label: 72, value: 72, trailing: 36))
        }
        // Out here, not on the display: each `ViewThatFits` layout has its
        // own display, and on rotation the new one can appear before the
        // old one disappears.
        // Inactive too while hidden under the APRS pane, which keeps this
        // on screen (opacity 0) rather than removing it.
        .onAppear { spectrumStore.setActive(isActive, holder: holder) }
        .onChange(of: isActive) { _, active in spectrumStore.setActive(active, holder: holder) }
        .onDisappear { spectrumStore.setActive(false, holder: holder) }
    }

    private func boxes(_ columns: FilterColumns) -> some View {
        VStack(spacing: 10) {
            box {
                HStack(spacing: 6) {
                    FilterSideSelector<Controller>()
                    FilterDisplayHostView<Controller>(spectrumStore: spectrumStore, isActive: isActive)
                }
            }
            box {
                VStack(alignment: .leading, spacing: 10) {
                    ViewThatFits(in: .horizontal) {
                        HStack(spacing: 6) {
                            FilterWidthControl<Controller>()
                            NarrowControl<Controller>()
                        }
                        VStack(alignment: .leading, spacing: 10) {
                            FilterWidthControl<Controller>()
                            NarrowControl<Controller>()
                                .frame(width: columns.label)
                        }
                    }
                    IFShiftControl<Controller>()
                    ContourAPFControl<Controller>()
                    IFNotchControl<Controller>()
                }
            }
            box {
                ClarifierControl<Controller>(touchSized: true)
            }
        }
        .environment(\.filterColumns, columns)
    }

    private func box(@ViewBuilder content: () -> some View) -> some View {
        content()
            .padding(10)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(Color.black.opacity(0.25), in: RoundedRectangle(cornerRadius: 10))
            .overlay(
                RoundedRectangle(cornerRadius: 10)
                    .strokeBorder(Color.secondary.opacity(0.35), lineWidth: 1)
            )
    }
}

/// Builds the display's `FilterPassbandModel` from the controller's state
/// and draws the spectrum over it. The only view observing
/// `spectrumStore`, so its ~21 updates a second re-render nothing else.
private struct FilterDisplayHostView<Controller: RigController>: View {
    @EnvironmentObject private var hub: Controller
    @ObservedObject var spectrumStore: FilterSpectrumStore
    let isActive: Bool

    var body: some View {
        FilterDisplayView(
            model: FilterPassbandModel(state: hub.rigState),
            spectrum: isActive ? spectrumStore.spectrum : [],
            isActive: isActive,
            height: 90
        )
    }
}
