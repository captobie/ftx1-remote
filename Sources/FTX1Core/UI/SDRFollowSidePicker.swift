import SwiftUI

/// Auto / MAIN / SUB for an SDR's rig link (`LocalSDRModel.followSide`),
/// with the receiver Auto picked. MAIN/SUB are radio terms, not localized.
public struct SDRFollowSidePicker: View {
    @ObservedObject var model: LocalSDRModel

    public init(model: LocalSDRModel) {
        self.model = model
    }

    public var body: some View {
        HStack(spacing: 6) {
            Picker(selection: $model.followSide) {
                Text("localSDR.followSide.auto", bundle: .module).tag(SDRFollowSide.auto)
                Text(verbatim: "MAIN").tag(SDRFollowSide.main)
                Text(verbatim: "SUB").tag(SDRFollowSide.sub)
            } label: {
                Text("localSDR.followSide", bundle: .module)
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .fixedSize()
            .help(Text("localSDR.followSideHelp", bundle: .module))
            if model.followSide == .auto, let side = model.followedSide {
                Text(verbatim: side == .main ? "→ MAIN" : "→ SUB")
                    .font(.caption.monospacedDigit())
                    .foregroundStyle(.secondary)
                    .fixedSize()
            }
        }
        .disabled(!model.followRig && !model.tuneRig)
    }
}
