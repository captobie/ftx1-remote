import FTX1Core
import SwiftUI

/// Below the meter strips on both iPad screens: PTT, this route's transmit
/// lock and TUNE on the left, the rig's status lamps on the right, as on the
/// Mac. Stacked in the split screen's narrow column.
struct TransmitRow<PTT: View, Lock: View, Tune: View>: View {
    let stacked: Bool
    let state: RigState
    @ViewBuilder let ptt: PTT
    @ViewBuilder let lock: Lock
    @ViewBuilder let tune: Tune

    var body: some View {
        RigRow(stacked: stacked) {
            HStack(spacing: 8) {
                ptt
                lock
                tune
            }
            .frame(width: stacked ? nil : 260)
            .frame(minHeight: 56, maxHeight: .infinity)

            RigStatusStrip(items: RigStatusItem.items(for: state), rows: 2)
                .padding(6)
                .overlay(
                    RoundedRectangle(cornerRadius: 8)
                        .strokeBorder(Color.secondary.opacity(0.3), lineWidth: 1)
                )
        }
        .fixedSize(horizontal: false, vertical: true)
    }
}

/// The transmit lock, the same shape as PTT and TUNE beside it. A dim red
/// while transmit is enabled, so it doesn't read as transmitting.
struct TransmitLockButton: View {
    let isEnabled: Bool
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Image(systemName: isEnabled ? "lock.open.fill" : "lock.fill")
                .font(.title3)
                .frame(width: 64)
                .frame(maxHeight: .infinity)
                .background(isEnabled ? Color.red.opacity(0.35) : Color.gray.opacity(0.25))
                .foregroundStyle(isEnabled ? Color.white : Color.primary)
                .clipShape(RoundedRectangle(cornerRadius: 6))
        }
        .buttonStyle(.plain)
    }
}
