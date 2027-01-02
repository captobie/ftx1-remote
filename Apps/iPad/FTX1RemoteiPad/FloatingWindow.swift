import SwiftUI

/// A top-row button (MENU, FILTER, SDR, CW, WPSD): shows or hides its floating window.
struct WindowButton: View {
    /// The rig's own word, not localized.
    let title: String
    @Binding var isShowing: Bool
    let showLabel: LocalizedStringKey
    let hideLabel: LocalizedStringKey

    var body: some View {
        Button {
            isShowing.toggle()
        } label: {
            Text(verbatim: title)
                .fontWeight(isShowing ? .bold : .regular)
                .foregroundStyle(isShowing ? Color.white : Color.primary)
        }
        .tint(isShowing ? .accentColor : nil)
        .accessibilityLabel(isShowing ? hideLabel : showLabel)
    }
}

/// The window buttons' line, smaller (then scrolling) where they don't fit:
/// the split screen's narrow column.
struct WindowButtonRow<Buttons: View>: View {
    @ViewBuilder let buttons: Buttons

    var body: some View {
        ViewThatFits(in: .horizontal) {
            row
            row.controlSize(.small)
            ScrollView(.horizontal, showsIndicators: false) {
                row.controlSize(.small)
            }
        }
    }

    private var row: some View {
        HStack(spacing: 8) { buttons }
            .buttonStyle(.bordered)
            .buttonBorderShape(.capsule)
    }
}

extension View {
    /// The screen's floating windows (MENU, FILTER, SDR, CW, WPSD), in one layer
    /// over it. The one opened or touched last is on top.
    func floatingWindows<Windows: View>(@ViewBuilder _ windows: () -> Windows) -> some View {
        modifier(FloatingWindowLayer(windows: windows()))
    }
}

/// Seven columns of buttons at a comfortable size.
private let maxWindowWidth: CGFloat = 780
private let windowMargin: CGFloat = 12
/// The title bar, the panel's padding and a little air above.
private let windowChrome: CGFloat = 90

/// Back to front, by window title.
@Observable private final class WindowOrder {
    var titles: [String] = []

    func raise(_ title: String) {
        guard titles.last != title else { return }
        titles.removeAll { $0 == title }
        titles.append(title)
    }
}

private extension EnvironmentValues {
    /// The space the windows move in.
    @Entry var floatingSpace: CGSize = .zero
}

private struct FloatingWindowLayer<Windows: View>: ViewModifier {
    let windows: Windows
    @State private var order = WindowOrder()

    func body(content: Content) -> some View {
        content
            .overlay {
                GeometryReader { proxy in
                    ZStack {
                        windows
                    }
                    .frame(width: proxy.size.width, height: proxy.size.height, alignment: .bottom)
                    .environment(\.floatingSpace, proxy.size)
                    .environment(order)
                }
            }
    }
}

/// One floating window. The screen around it stays live (VFOs, meters,
/// PTT), so a setting's effect can be watched with the window open; drag its
/// title bar to move it. `isConnected` false removes it. `lift` is how far
/// above the bottom it starts, so that two windows don't open on top of each
/// other. `height` gives a pane that fills its space (CW, SDR) a size,
/// shrunk to what fits.
struct FloatingWindow<Panel: View>: View {
    let title: String
    @Binding var isShowing: Bool
    let isConnected: Bool
    var lift: CGFloat = 0
    var height: CGFloat?
    /// False: the content exists only while the window shows. True keeps it
    /// while closed, so it reopens as it was left.
    var keepsContent = true
    /// Shown elsewhere for now (the SDR split screen).
    var isSuppressed = false
    @ViewBuilder let panel: Panel

    @Environment(\.floatingSpace) private var space
    @Environment(WindowOrder.self) private var order

    /// Where the window was dragged to, from the bottom center; `lift` above
    /// it until first dragged. Low on the screen leaves the VFO boxes and
    /// meters in view.
    @State private var dragged: CGSize?
    @GestureState private var drag: CGSize = .zero
    @State private var windowSize: CGSize = .zero

    private var visible: Bool { isShowing && isConnected && !isSuppressed }
    private var offset: CGSize { dragged ?? CGSize(width: 0, height: -lift) }

    var body: some View {
        ZStack {
            if isConnected && (keepsContent || visible) {
                window
                    .frame(width: max(0, min(space.width - 2 * windowMargin, maxWindowWidth)))
                    .onGeometryChange(for: CGSize.self) { $0.size } action: { windowSize = $0 }
                    .simultaneousGesture(TapGesture().onEnded { order.raise(title) })
                    .offset(clamped(offset.adding(drag), in: space))
                    .padding(.bottom, windowMargin)
                    .frame(width: space.width, height: space.height, alignment: .bottom)
                    .opacity(visible ? 1 : 0)
                    .allowsHitTesting(visible)
                    .accessibilityHidden(!visible)
            }
        }
        .zIndex(Double(order.titles.firstIndex(of: title) ?? -1))
        // A rotation can leave a dragged window off screen.
        .onChange(of: space) { _, size in
            if let moved = dragged { dragged = clamped(moved, in: size) }
        }
        .onChange(of: visible, initial: true) { _, shown in
            if shown { order.raise(title) }
        }
        .onChange(of: isConnected) { _, connected in
            if !connected { isShowing = false }
        }
    }

    private var window: some View {
        VStack(spacing: 0) {
            titleBar
            Divider()
            panel
                .frame(height: height.map { max(0, min($0, space.height - windowChrome)) })
                .padding(10)
        }
        .background(Color(.secondarySystemBackground), in: RoundedRectangle(cornerRadius: 14))
        .overlay(RoundedRectangle(cornerRadius: 14).strokeBorder(Color(.separator)))
        .shadow(color: .black.opacity(0.5), radius: 18, y: 6)
    }

    private var titleBar: some View {
        HStack {
            Text(verbatim: title)
                .font(.headline)
            Spacer()
            Button {
                isShowing = false
            } label: {
                Image(systemName: "xmark.circle.fill")
                    .font(.title2)
                    .foregroundStyle(.secondary)
            }
            .buttonStyle(.plain)
            .accessibilityLabel("common.close")
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
        .contentShape(Rectangle())
        // Global space: the title bar moves with the window being dragged.
        .gesture(
            DragGesture(coordinateSpace: .global)
                .updating($drag) { value, state, _ in state = value.translation }
                .onChanged { _ in order.raise(title) }
                .onEnded { value in
                    dragged = offset.adding(value.translation)
                }
        )
    }

    /// Keeps the whole window inside the screen.
    private func clamped(_ proposed: CGSize, in container: CGSize) -> CGSize {
        let sideways = max(0, (container.width - windowSize.width) / 2)
        let upward = max(0, container.height - windowSize.height - windowMargin)
        return CGSize(width: min(max(proposed.width, -sideways), sideways),
                      height: min(max(proposed.height, -upward), windowMargin))
    }
}

private extension CGSize {
    func adding(_ other: CGSize) -> CGSize {
        CGSize(width: width + other.width, height: height + other.height)
    }
}
