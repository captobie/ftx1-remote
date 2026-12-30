import SwiftUI

/// The top row's MENU button: shows or hides the MENU window.
struct MenuWindowButton: View {
    @Binding var isShowing: Bool

    var body: some View {
        Button {
            isShowing.toggle()
        } label: {
            Text(verbatim: "MENU")
                .fontWeight(isShowing ? .bold : .regular)
                .foregroundStyle(isShowing ? Color.white : Color.primary)
        }
        .tint(isShowing ? .accentColor : nil)
        .accessibilityLabel(isShowing ? "menuWindow.hide" : "menuWindow.show")
    }
}

extension View {
    /// A floating window over the screen holding the MENU grid. The screen
    /// around it stays live (VFOs, meters, PTT), so a setting's effect can be
    /// watched with the window open; drag its title bar to move it. It stays
    /// in the hierarchy while closed, so the grid reopens on the page it was
    /// left on. `isConnected` false removes it.
    func menuWindow<Content: View>(isShowing: Binding<Bool>, isConnected: Bool,
                                   @ViewBuilder content: () -> Content) -> some View {
        modifier(MenuWindowModifier(isShowing: isShowing, isConnected: isConnected, panel: content()))
    }
}

/// Seven columns of buttons at a comfortable size.
private let maxWindowWidth: CGFloat = 780
private let windowMargin: CGFloat = 12

private struct MenuWindowModifier<Panel: View>: ViewModifier {
    @Binding var isShowing: Bool
    let isConnected: Bool
    let panel: Panel

    /// Where the window was dragged to, from its starting place (bottom
    /// center, which leaves the VFO boxes and meters in view).
    @State private var offset: CGSize = .zero
    @GestureState private var drag: CGSize = .zero
    @State private var windowSize: CGSize = .zero

    private var visible: Bool { isShowing && isConnected }

    func body(content: Content) -> some View {
        content
            .overlay {
                GeometryReader { proxy in
                    if isConnected {
                        window
                            .frame(width: max(0, min(proxy.size.width - 2 * windowMargin, maxWindowWidth)))
                            .onGeometryChange(for: CGSize.self) { $0.size } action: { windowSize = $0 }
                            .offset(clamped(offset.adding(drag), in: proxy.size))
                            .padding(.bottom, windowMargin)
                            .frame(width: proxy.size.width, height: proxy.size.height, alignment: .bottom)
                            .opacity(visible ? 1 : 0)
                            .allowsHitTesting(visible)
                            .accessibilityHidden(!visible)
                            // A rotation can leave a dragged window off screen.
                            .onChange(of: proxy.size) { _, size in offset = clamped(offset, in: size) }
                    }
                }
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
                .padding(10)
        }
        .background(Color(.secondarySystemBackground), in: RoundedRectangle(cornerRadius: 14))
        .overlay(RoundedRectangle(cornerRadius: 14).strokeBorder(Color(.separator)))
        .shadow(color: .black.opacity(0.5), radius: 18, y: 6)
    }

    private var titleBar: some View {
        HStack {
            Text(verbatim: "MENU")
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
                .onEnded { value in
                    offset = offset.adding(value.translation)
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
