/// One cell of the status strip: the indicators the rig shows on its scope
/// screen (operating manual p. 25) that CAT can read. S-DX has no readable
/// state, and neither do the battery, satellite, Bluetooth-link or memory
/// group icons.
public struct RigStatusItem: Identifiable, Equatable, Sendable {
    public enum Kind: String, CaseIterable, Sendable {
        case proc, keyer, moni, tune, breakIn, vox, msg, rec, shift, lock, fineFast
    }

    public let kind: Kind
    /// The rig's own label, not localized.
    public let label: String
    public let isOn: Bool
    /// TUNE while the tuner is tuning.
    public let isBlinking: Bool

    public var id: Kind { kind }

    /// Every cell, in the strip's order; the ones whose state isn't known
    /// yet are unlit.
    public static func items(for state: RigState) -> [RigStatusItem] {
        Kind.allCases.map { item($0, state) }
    }

    private static func item(_ kind: Kind, _ state: RigState) -> RigStatusItem {
        func cell(_ label: String, _ isOn: Bool, blinking: Bool = false) -> RigStatusItem {
            RigStatusItem(kind: kind, label: label, isOn: isOn, isBlinking: blinking)
        }
        switch kind {
        // Not read in C4FM, where the processor doesn't apply.
        case .proc: return cell("PROC", state.procEnabled == true && state.mode != .c4fm)
        case .keyer: return cell("KEYER", state.keyerEnabled == true)
        case .moni: return cell("MONI", state.moniEnabled == true)
        case .tune:
            let tuning = state.tunerTuning == true
            return cell("TUNE", tuning || state.tunerEnabled == true, blinking: tuning)
        case .breakIn: return cell("BK-IN", state.breakIn == true)
        case .vox: return cell("VOX", state.voxEnabled == true)
        case .msg: return cell("MSG", state.cwMessageStatus == .playing)
        case .rec: return cell("REC", state.cwMessageStatus == .recording)
        case .shift:
            // MAIN's repeater shift, which applies in FM only. With ARS,
            // CAT doesn't say which way the rig is shifting.
            if state.mode == .fm || state.mode == .dataFM {
                switch state.repeaterShiftMode {
                case 1: return cell("+", true)
                case 2: return cell("−", true)
                case 3: return cell("ARS", true)
                default: break
                }
            }
            return cell("+/−", false)
        case .lock: return cell("LOCK", state.lockEnabled == true)
        case .fineFast:
            switch state.fineTuningMode {
            case 1: return cell("FINE", true)
            case 2: return cell("FAST", true)
            default: return cell("FINE", false)
            }
        }
    }
}
