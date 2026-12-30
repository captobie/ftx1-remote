import SwiftUI

/// Hold-to-talk PTT for both iPad screens, below the meter strips beside the
/// status lamps; it fills the frame it's given. Keys on touch-down and
/// unkeys on release — the `DragGesture` pattern the hub screen's old
/// full-width PTT used.
///
/// `blockReason` non-nil: dimmed and inert (the route's transmit gate
/// says no). The models check the gate again on press regardless.
struct PTTButton: View {
    let isTransmitting: Bool
    let blockReason: String?
    let onPress: () -> Void
    let onRelease: () -> Void

    @State private var isPressed = false

    var body: some View {
        Text(isTransmitting ? "TX" : "PTT")
            .font(.title2.weight(.semibold))
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(isTransmitting ? Color.red : Color.gray.opacity(0.25))
        .foregroundStyle(isTransmitting ? Color.white : Color.primary)
        .clipShape(RoundedRectangle(cornerRadius: 6))
        .opacity(blockReason == nil || isTransmitting ? 1 : 0.4)
        .contentShape(Rectangle())
        .gesture(
            DragGesture(minimumDistance: 0)
                .onChanged { _ in
                    guard !isPressed else { return }
                    isPressed = true
                    if blockReason == nil { onPress() }
                }
                .onEnded { _ in
                    isPressed = false
                    onRelease()
                }
        )
        .accessibilityLabel(isTransmitting ? "pttButton.transmitting" : "pttButton.pushToTalk")
        .accessibilityHint(blockReason ?? String(localized: "pttButton.holdToTransmit"))
        .accessibilityAddTraits(.isButton)
    }
}

#Preview {
    HStack {
        PTTButton(isTransmitting: false, blockReason: nil, onPress: {}, onRelease: {})
        PTTButton(isTransmitting: true, blockReason: nil, onPress: {}, onRelease: {})
        PTTButton(isTransmitting: false, blockReason: String(localized: "common.transmitDisabled"), onPress: {}, onRelease: {})
    }
    .padding()
}
