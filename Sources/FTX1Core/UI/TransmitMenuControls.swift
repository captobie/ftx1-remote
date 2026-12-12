import SwiftUI

/// The MENU grid's transmit-side items, as buttons that can stand on their
/// own: `MenuPageView` places them in its grid, and the Mac's Integrated
/// View shows the ones for the transmitting mode (`items(for:)`). Each
/// renders and sends exactly as the grid always did — same labels, same
/// popovers, same `RigCommand`s — so a fix lands in both places.
public enum TransmitMenuItem: String, CaseIterable, Identifiable, Sendable {
    // Voice (SSB/AM)
    case micGain, procLevel, micEQ, amcLevel, vox, voxGain, voxDelay, txw
    // CW
    case keyer, breakIn, cwSpeed, cwPitch, bkDelay, cwSpot, zeroIn
    // Any mode
    case moniLevel
    // FM
    case repeaterShift, squelchType, toneFreq, dcsCode
    // Antenna and carrier
    case antennaTune, tuner, antenna, mox

    public var id: String { rawValue }

    /// The items worth having beside the transmitter in a mode, in the
    /// order an operator reaches for them: the mode's own first, then
    /// monitor, then the antenna row. RTTY/DATA-U take their audio from
    /// USB, so the mic items don't apply; C4FM and DATA-FM share FM's
    /// tone/shift settings.
    public static func items(for mode: RigMode?) -> [TransmitMenuItem] {
        let antennaRow: [TransmitMenuItem] = [.antennaTune, .tuner, .antenna, .mox]
        switch mode {
        case .usb, .lsb, .am:
            return [.micGain, .procLevel, .amcLevel, .micEQ, .txw, .moniLevel,
                    .vox, .voxGain, .voxDelay] + antennaRow
        case .cw:
            return [.cwSpeed, .cwPitch, .keyer, .breakIn, .bkDelay, .moniLevel,
                    .cwSpot, .zeroIn] + antennaRow
        case .fm, .c4fm, .dataFM:
            return [.repeaterShift, .squelchType, .toneFreq, .dcsCode, .micGain,
                    .moniLevel] + antennaRow
        case .rtty, .dataUSB:
            return [.moniLevel, .txw] + antennaRow
        default:
            return [.moniLevel] + antennaRow
        }
    }
}

/// One `TransmitMenuItem` as a MENU-grid button (name on top, setting
/// below in the button value colour). Reads `RigController` from the
/// environment, like `MenuPageView`.
public struct TransmitMenuButton<Controller: RigController>: View {
    @EnvironmentObject private var hub: Controller
    @State private var showingPopover = false
    private let item: TransmitMenuItem

    public init(_ item: TransmitMenuItem) {
        self.item = item
    }

    public var body: some View {
        let state = hub.rigState
        switch item {
        case .micGain:
            stepperButton(top: "MIC GAIN", value: state.micGain.map { "\($0)" } ?? "—",
                          title: "\(state.micGain ?? 50)",
                          get: state.micGain ?? 50, range: 0...100) { hub.send(.setMicGain($0)) }
        case .procLevel:
            stepperButton(top: "PROC LEVEL", value: Self.offOrNumber(state.procLevel),
                          title: Self.offOrNumber(state.procLevel ?? 50),
                          get: state.procLevel ?? 50, range: 0...100) { hub.send(.setProcLevel($0)) }
        case .amcLevel:
            stepperButton(top: "AMC LEVEL", value: state.amcLevel.map { "\($0)" } ?? "—",
                          title: "\(state.amcLevel ?? 50)",
                          get: state.amcLevel ?? 50, range: 1...100) { hub.send(.setAMCLevel($0)) }
        case .micEQ:
            toggle(top: "MIC EQ", on: state.micEQEnabled) { hub.send(.setMicEQ($0)) }
        case .vox:
            toggle(top: "VOX", on: state.voxEnabled) { hub.send(.setVox($0)) }
        case .voxGain:
            stepperButton(top: "VOX GAIN", value: state.voxGain.map { "\($0)" } ?? "—",
                          title: "\(state.voxGain ?? 50)",
                          get: state.voxGain ?? 50, range: 0...100) { hub.send(.setVoxGain($0)) }
        case .voxDelay:
            delayButton(top: "VOX DELAY", ms: state.voxDelayMs) { hub.send(.setVoxDelay(ms: $0)) }
        case .txw:
            toggle(top: "TXW", on: state.txwEnabled) { hub.send(.setTXW($0)) }
        case .keyer:
            toggle(top: "KEYER", on: state.keyerEnabled) { hub.send(.setKeyer($0)) }
        case .breakIn:
            toggle(top: "BK-IN", on: state.breakIn) { hub.send(.setBreakIn($0)) }
        case .cwSpeed:
            stepperButton(top: "CW SPEED", value: state.cwSpeedWpm.map { "\($0) WPM" } ?? "—",
                          title: "\(state.cwSpeedWpm ?? 20) WPM",
                          get: state.cwSpeedWpm ?? 20, range: 4...60) { hub.send(.setCWSpeed(wpm: $0)) }
        case .cwPitch:
            stepperButton(top: "CW PITCH", value: state.cwPitchHz.map { "\($0) Hz" } ?? "—",
                          title: "\(state.cwPitchHz ?? 700) Hz",
                          get: state.cwPitchHz ?? 700, range: 300...1050, step: 10) { hub.send(.setCWPitch(hz: $0)) }
        case .bkDelay:
            delayButton(top: "BK-DELAY", ms: state.bkDelayMs) { hub.send(.setBreakInDelay(ms: $0)) }
        case .cwSpot:
            toggle(top: "CW SPOT", on: state.cwSpot) { hub.send(.setCWSpot($0)) }
        case .zeroIn:
            MenuItemShell(action: { hub.send(.triggerZeroIn) }) {
                MenuItemLabel(top: "ZIN", bottom: "PUSH")
            }
        case .moniLevel:
            stepperButton(top: "MONI LEVEL", value: Self.offOrNumber(state.moniLevel),
                          title: Self.offOrNumber(state.moniLevel ?? 50),
                          get: state.moniLevel ?? 50, range: 0...100) { hub.send(.setMoniLevel(level: $0)) }
        case .repeaterShift:
            MenuItemShell(action: {
                hub.send(.setRepeaterShift(mode: ((state.repeaterShiftMode ?? 0) + 1) % 4))
            }) {
                MenuItemLabel(top: "RPT SHIFT", bottom: Self.repeaterShiftLabel(state.repeaterShiftMode))
            }
        case .squelchType:
            MenuItemShell(action: {
                hub.send(.setSquelchType(((state.squelchType ?? 0) + 1) % 6))
            }) {
                MenuItemLabel(top: "SQL TYPE", bottom: Self.sqlTypeLabel(state.squelchType))
            }
        case .toneFreq:
            stepperButton(top: "TONE FREQ", value: Self.toneFreqLabel(state.ctcssToneIndex),
                          title: Self.toneFreqLabel(state.ctcssToneIndex ?? 12),
                          get: state.ctcssToneIndex ?? 12,
                          range: 0...(RigCTCSSTone.allValuesHz.count - 1)) { hub.send(.setToneFreq(index: $0)) }
        case .dcsCode:
            stepperButton(top: "DCS", value: Self.dcsCodeLabel(state.dcsCodeIndex),
                          title: Self.dcsCodeLabel(state.dcsCodeIndex ?? 0),
                          get: state.dcsCodeIndex ?? 0,
                          range: 0...(RigDCSCode.allValues.count - 1)) { hub.send(.setDCSCode(index: $0)) }
        case .antennaTune:
            MenuItemShell(disabled: !state.transmitEnabled, action: { hub.send(.triggerAntennaTune) }) {
                MenuItemLabel(top: "ANT TUNE", bottom: "PUSH")
            }
        case .tuner:
            toggle(top: "TUNER", on: state.tunerEnabled) { hub.send(.setTuner($0)) }
        case .antenna:
            MenuItemShell(action: { hub.send(.setAntSelect(((state.antSelect ?? 0) + 1) % 2)) }) {
                MenuItemLabel(top: "ANT", bottom: Self.antSelectLabel(state.antSelect))
            }
        case .mox:
            toggle(top: "MOX", on: state.moxEnabled, disabled: !state.transmitEnabled) { hub.send(.setMox($0)) }
        }
    }

    // MARK: - Shapes

    private func toggle(top: String, on: Bool?, disabled: Bool = false,
                        send: @escaping (Bool) -> Void) -> some View {
        MenuItemShell(disabled: disabled, action: { send(!(on ?? false)) }) {
            MenuItemLabel(top: top, bottom: (on ?? false) ? "ON" : "OFF")
        }
    }

    /// Tap opens a popover `Stepper`, the rig's own "select the item, then
    /// dial in a value".
    private func stepperButton(top: String, value: String, title: String, get: Int,
                               range: ClosedRange<Int>, step: Int = 1,
                               send: @escaping (Int) -> Void) -> some View {
        MenuItemShell(action: { showingPopover = true }) {
            MenuItemLabel(top: top, bottom: value)
        }
        .popover(isPresented: $showingPopover) {
            Stepper(title, value: Binding(get: { get }, set: send), in: range, step: step)
                .padding()
                .frame(width: 180)
        }
    }

    /// BK-DELAY and VOX DELAY step through `RigDelayCode`'s uneven 0-33
    /// code table, converting to milliseconds only at the command.
    private func delayButton(top: String, ms: Int?, send: @escaping (Int) -> Void) -> some View {
        let code = RigDelayCode.code(forMilliseconds: ms ?? 300) ?? 6
        return stepperButton(top: top, value: ms.map { "\($0) ms" } ?? "—",
                             title: "\(RigDelayCode.milliseconds(forCode: code) ?? 300) ms",
                             get: code, range: 0...(RigDelayCode.allValuesMs.count - 1)) { newCode in
            if let ms = RigDelayCode.milliseconds(forCode: newCode) { send(ms) }
        }
    }

    // MARK: - Labels

    /// MONI LEVEL and PROC LEVEL read 0 as "OFF" (the manual's convention);
    /// `nil` (not read yet) as "—".
    static func offOrNumber(_ level: Int?) -> String {
        guard let level else { return "—" }
        return level == 0 ? "OFF" : "\(level)"
    }

    /// "OS"'s own P2 order: 0 simplex, 1 plus, 2 minus, 3 ARS.
    static func repeaterShiftLabel(_ mode: Int?) -> String {
        switch mode {
        case 0: "SIMPLEX"
        case 1: "+"
        case 2: "-"
        case 3: "ARS"
        default: "—"
        }
    }

    /// "CT"'s P2: OFF/ENC/TSQ/DCS/PR FREQ/REV TONE.
    static func sqlTypeLabel(_ mode: Int?) -> String {
        switch mode {
        case 0: "OFF"
        case 1: "ENC"
        case 2: "TSQ"
        case 3: "DCS"
        case 4: "PR FREQ"
        case 5: "REV TONE"
        default: "—"
        }
    }

    static func toneFreqLabel(_ index: Int?) -> String {
        guard let index, let hz = RigCTCSSTone.hertz(forIndex: index) else { return "—" }
        return "\(hz) Hz"
    }

    static func dcsCodeLabel(_ index: Int?) -> String {
        guard let index, let code = RigDCSCode.code(forIndex: index) else { return "—" }
        return code
    }

    static func antSelectLabel(_ mode: Int?) -> String {
        switch mode {
        case 0: "ANT1"
        case 1: "ANT2"
        default: "—"
        }
    }
}

extension EnvironmentValues {
    /// Smaller MENU-item buttons: less padding and a smaller value font.
    /// The Mac's Integrated View sets it; the MENU grid keeps full size.
    @Entry public var compactMenuItems = false
}

/// A MENU-grid button's frame: full width, themed, dimmed when disabled.
struct MenuItemShell<Label: View>: View {
    var disabled = false
    let action: () -> Void
    @ViewBuilder let label: () -> Label
    @Environment(\.compactMenuItems) private var compact

    var body: some View {
        Button(action: action) {
            label()
                .frame(maxWidth: .infinity)
                .padding(.vertical, compact ? 3 : 10)
        }
        .buttonStyle(ThemedButtonStyle())
        .disabled(disabled)
        .opacity(disabled ? 0.4 : 1)
    }
}

/// Name on top; the setting below in the button value colour — the theme's
/// own, else Settings → Appearance's (orange by default), as on the rig.
struct MenuItemLabel: View {
    let top: String
    let bottom: String
    var colorizeValue = true
    @AppStorage(AppearanceSettings.buttonValueColorKey) private var buttonValueColorRawValue = ButtonValueColor.orange.rawValue
    @Environment(\.appTheme) private var appTheme
    @Environment(\.compactMenuItems) private var compact

    var body: some View {
        VStack(spacing: compact ? 0 : 2) {
            Text(top).font(compact ? .system(size: 9) : .caption2)
                .lineLimit(1)
            if colorizeValue {
                Text(bottom)
                    .font(compact ? .system(.caption, design: .monospaced) : .system(.body, design: .monospaced))
                    .foregroundStyle(themeColor(appTheme?.theme.menuValueColor)
                        ?? (ButtonValueColor(rawValue: buttonValueColorRawValue) ?? .orange).color)
            } else {
                Text(bottom)
                    .font(compact ? .system(.caption, design: .monospaced) : .system(.body, design: .monospaced))
            }
        }
    }
}
