import FTX1Core
import SwiftUI

/// Below the meter strips on both iPad screens: PTT and this route's
/// transmit lock on the left, the rig's status lamps on the right, as on the
/// Mac. Stacked in the split screen's narrow column.
struct TransmitRow<PTT: View, Lock: View>: View {
    let stacked: Bool
    let state: RigState
    @ViewBuilder let ptt: PTT
    @ViewBuilder let lock: Lock

    var body: some View {
        RigRow(stacked: stacked) {
            HStack(spacing: 8) {
                ptt
                lock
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
