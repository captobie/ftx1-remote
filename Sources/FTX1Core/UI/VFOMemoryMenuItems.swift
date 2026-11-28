import SwiftUI

/// The V/M button's MAIN/SUB choices, shared by the Mac and both iPad
/// screens: each app wraps them in a `Menu` with its own label and style.
/// Each item sends the opposite of that side's current mode — compared
/// against `.vfo`, not `.memory`, since the rig's other channel modes
/// (PMS, 5 MHz band…, `VFOMemoryMode.other`) must exit to VFO too.
/// Labels are radio terms (MAIN/SUB, VFO/MEM), so not localized.
public struct VFOMemoryMenuItems: View {
    let state: RigState
    let send: (RigCommand) -> Void

    public init(state: RigState, send: @escaping (RigCommand) -> Void) {
        self.state = state
        self.send = send
    }

    /// SUB first, matching the VFO boxes' left-to-right order (as the Scan
    /// menu does).
    public var body: some View {
        Button(Self.label(side: "SUB", mode: state.subVfoMemoryMode)) {
            send(.setSubVFOMemoryMode(memory: state.subVfoMemoryMode == .vfo))
        }
        .disabled(!state.canChangeSubVFOMemoryMode)
        Button(Self.label(side: "MAIN", mode: state.vfoMemoryMode)) {
            send(.setVFOMemoryMode(memory: state.vfoMemoryMode == .vfo))
        }
        .disabled(state.vfoMemoryMode == nil)
    }

    /// "MAIN → MEM" in VFO mode, "MAIN → VFO" in a memory mode: what the
    /// item does.
    static func label(side: String, mode: VFOMemoryMode?) -> String {
        "\(side) → \(mode == .vfo ? "MEM" : "VFO")"
    }

    /// Whether either side is in a memory mode, for the V/M button's
    /// bold/"on" look.
    public static func anyMemory(_ state: RigState) -> Bool {
        (state.vfoMemoryMode.map { $0 != .vfo } ?? false)
            || (state.subVfoMemoryMode.map { $0 != .vfo } ?? false)
    }
}
