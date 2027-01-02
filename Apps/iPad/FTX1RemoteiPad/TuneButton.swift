import FTX1Core
import SwiftUI

/// TUNE, beside the transmit lock: a CW carrier for an auto-tuner
/// (`TuneCarrier`), counting down while it's keyed; press again to stop.
struct TuneButton: View {
    @ObservedObject var tune: TuneCarrier
    /// Non-nil: dimmed and inert.
    let blockReason: String?
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            VStack(spacing: 0) {
                Text(verbatim: "TUNE")
                    .font(.headline)
                if tune.isTuning {
                    Text(verbatim: "\(tune.secondsLeft)")
                        .font(.caption)
                        .monospacedDigit()
                }
            }
            .lineLimit(1)
            .minimumScaleFactor(0.7)
            .frame(width: 64)
            .frame(maxHeight: .infinity)
            .background(tune.isTuning ? Color.red : Color.gray.opacity(0.25))
            .foregroundStyle(tune.isTuning ? Color.white : Color.primary)
            .clipShape(RoundedRectangle(cornerRadius: 6))
        }
        .buttonStyle(.plain)
        .opacity(tune.isTuning || blockReason == nil ? 1 : 0.4)
        .disabled(!tune.isTuning && blockReason != nil)
        .accessibilityHint(tune.isTuning ? String(localized: "tuneButton.pressToStop") : blockReason ?? "")
    }
}
