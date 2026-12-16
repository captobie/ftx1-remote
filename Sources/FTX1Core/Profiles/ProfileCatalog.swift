import Foundation

/// The groups a profile's settings fall into — the Apply sheet's checkboxes.
/// The raw values from `radio` on are the SET menu's categories.
public enum ProfileGroup: String, CaseIterable, Codable, Sendable {
    /// VFO/memory mode, frequency, mode, split, TX side, clarifier.
    case operating
    /// The MENU grid's and knobs' settings. The rig keeps several of these
    /// per band and mode, so a profile holds them as they were then.
    case functions
    case radio, cw, operation, display, extensions, aprsSetting, aprsBeacon, aprsFilter

    /// The SET menu's own name for a category; nil for the two groups the
    /// app words itself.
    public var menuName: String? {
        switch self {
        case .operating, .functions: nil
        case .radio: "RADIO SETTING"
        case .cw: "CW SETTING"
        case .operation: "OPERATION SETTING"
        case .display: "DISPLAY SETTING"
        case .extensions: "EXTENSION SETTING"
        case .aprsSetting: "APRS SETTING"
        case .aprsBeacon: "APRS BEACON"
        case .aprsFilter: "APRS FILTER"
        }
    }
}

/// How a setting's raw value reads on screen. Display only: a profile stores
/// and writes back the rig's own characters.
public enum ProfileValueFormat: Sendable {
    case onOff
    /// The number after leading zeros, with an optional unit.
    case number(unit: String?)
    /// Names by the value as a number.
    case list([String])
    case mode, frequency, vfoMemory, clarifierSwitches
    case keyPitch, delayCode, ctcssTone, dcsCode, power, tuner
    case menu(DeepSettingItem)
    /// "DA": contrast, brightness and LED brightness, two digits each.
    case display
    /// An "SS" scope setting: one code, then fixed zeros.
    case scope([String])
    case raw
}

/// One setting a profile holds. `id` is the rig's read command; the rig
/// answers it with the same characters followed by the value, and writing
/// id + value sets it (the few exceptions are in `ProfileEngine`).
public struct ProfileItem: Identifiable, Sendable {
    public let id: String
    public let group: ProfileGroup
    public let label: String
    public let format: ProfileValueFormat

    /// Whether `payload` is something this setting can be set back to.
    func accepts(_ payload: String) -> Bool {
        guard !payload.contains("?"), !payload.contains(";") else { return false }
        if case .menu(let item) = format {
            if case .text = item.valueType { return true }
            return !payload.isEmpty
        }
        // Everything else is digits, signs and a decimal point. A SUB side
        // without a notch answers e.g. "F35", which isn't a setting.
        guard !payload.isEmpty, payload.allSatisfy({ "0123456789+-.ABCDEFHI".contains($0) }) else { return false }
        if id.hasPrefix("BP") { return payload.allSatisfy(\.isNumber) }
        // "AC"'s last digit 3 is a tuning cycle, which keys the rig.
        if id == "AC" { return payload.count == 3 && (payload.hasSuffix("0") || payload.hasSuffix("1")) }
        return true
    }

    /// The value as it would be written: "GT" answers AUTO as 4, 5 or 6 (by
    /// what AUTO picked) but only takes 4.
    func normalized(_ payload: String) -> String {
        if id.hasPrefix("GT"), let value = Int(payload), value > 4 { return "4" }
        return payload
    }

    public func displayValue(_ payload: String) -> String {
        let number = Int(payload)
        func named(_ names: [String]) -> String {
            guard let number, names.indices.contains(number) else { return payload }
            return names[number]
        }
        switch format {
        case .onOff:
            return number.map { $0 == 0 ? "OFF" : "ON" } ?? payload
        case .number(let unit):
            let text = number.map(String.init) ?? Double(payload).map { String($0) } ?? payload
            return unit.map { "\(text) \($0)" } ?? text
        case .list(let names):
            return named(names)
        case .mode:
            return Self.modeNames[payload] ?? payload
        case .frequency:
            return number.map(FrequencyFormat.dotted) ?? payload
        case .vfoMemory:
            return payload == "00" ? "VFO" : (payload == "11" ? "MEMORY" : payload)
        case .clarifierSwitches:
            let flags = Array(payload)
            guard flags.count >= 2 else { return payload }
            return "RX \(flags[0] == "1" ? "ON" : "OFF"), TX \(flags[1] == "1" ? "ON" : "OFF")"
        case .keyPitch:
            return number.map { "\(300 + $0 * 10) Hz" } ?? payload
        case .delayCode:
            return number.flatMap(RigDelayCode.milliseconds(forCode:)).map { "\($0) ms" } ?? payload
        case .ctcssTone:
            guard let number, RigCTCSSTone.allValuesHz.indices.contains(number) else { return payload }
            return "\(RigCTCSSTone.allValuesHz[number]) Hz"
        case .dcsCode:
            return named(RigDCSCode.allValues)
        case .power:
            // P1 (1 field head, 2 SPA-1) then watts.
            guard let watts = Int(payload.dropFirst()) else { return payload }
            return "\(watts) W"
        case .tuner:
            return payload.hasSuffix("1") ? "ON" : "OFF"
        case .menu(let item):
            return Self.menuValue(item, payload)
        case .display:
            guard payload.count == 8 else { return payload }
            let digits = Array(payload)
            return stride(from: 2, to: 8, by: 2).map { String(Int(String(digits[$0...($0 + 1)])) ?? 0) }.joined(separator: " / ")
        case .scope(let names):
            guard let code = payload.first.flatMap({ Int(String($0), radix: 16) }), names.indices.contains(code) else { return payload }
            return names[code]
        case .raw:
            return payload
        }
    }

    private static func menuValue(_ item: DeepSettingItem, _ payload: String) -> String {
        switch (item.valueType, item.decode(payload)) {
        case (.toggle(let off, let on), .bool(let value)):
            return value ? on : off
        case (.enumeration(let cases, _), .int(let index)):
            return cases.first { $0.index == index }?.label ?? payload
        case (.intRange(_, _, let unit, _), .int(let value)), (.signedRange(_, _, let unit, _), .int(let value)):
            return unit.map { "\(value) \($0)" } ?? "\(value)"
        case (.text, .text(let text)):
            return text.trimmingCharacters(in: .whitespaces)
        default:
            return payload
        }
    }

    private static let modeNames: [String: String] = [
        "1": "LSB", "2": "USB", "3": "CW-U", "4": "FM", "5": "AM", "6": "RTTY-L", "7": "CW-L",
        "8": "DATA-L", "9": "RTTY-U", "A": "DATA-FM", "B": "FM-N", "C": "DATA-U", "D": "AM-N",
        "E": "PSK", "F": "DATA-FM-N", "H": "C4FM-DN", "I": "C4FM-VW",
    ]
}

/// Every setting a profile holds, in the order they're written. Each read
/// was checked against the rig (2026-12-16).
///
/// Left out: actions (reset, format, ...), read-only items, memory channel
/// contents, keyer memories, MOX/PTT, and the CAT ports' rate, time-out and
/// stop-bit items, which could cut the app's own link to the rig.
public enum ProfileCatalog {
    public static let items: [ProfileItem] = operatingItems + functionItems + menuItems
    public static let itemsByID: [String: ProfileItem] = Dictionary(uniqueKeysWithValues: items.map { ($0.id, $0) })

    private static func operating(_ id: String, _ label: String, _ format: ProfileValueFormat) -> ProfileItem {
        ProfileItem(id: id, group: .operating, label: label, format: format)
    }

    /// Order matters: split before the dual display, a channel before the
    /// memory mode that needs it, frequency before mode (a frequency on
    /// another band brings that band's stored mode).
    private static let operatingItems: [ProfileItem] = [
        operating("ST", "SPLIT", .onOff),
        operating("FR", "RECEIVE", .list(["DUAL", "SINGLE"])),
        operating("MC0", "MAIN MEMORY CH", .number(unit: nil)),
        operating("VM0", "MAIN V/M", .vfoMemory),
        operating("MC1", "SUB MEMORY CH", .number(unit: nil)),
        operating("VM1", "SUB V/M", .vfoMemory),
        operating("FT", "TX SIDE", .list(["MAIN", "SUB"])),
        operating("FA", "MAIN FREQUENCY", .frequency),
        operating("MD0", "MAIN MODE", .mode),
        operating("FB", "SUB FREQUENCY", .frequency),
        operating("MD1", "SUB MODE", .mode),
        operating("CF000", "CLAR", .clarifierSwitches),
        operating("CF001", "CLAR OFFSET", .number(unit: "Hz")),
    ]

    private static func function(_ id: String, _ label: String, _ format: ProfileValueFormat) -> ProfileItem {
        ProfileItem(id: id, group: .functions, label: label, format: format)
    }

    /// A setting each receiver has its own copy of: P1 0 MAIN, 1 SUB.
    private static func both(_ prefix: String, _ suffix: String, _ label: String, _ format: ProfileValueFormat) -> [ProfileItem] {
        [("0", "MAIN"), ("1", "SUB")].map { digit, side in
            function(prefix + digit + suffix, "\(side) \(label)", format)
        }
    }

    private static let functionItems: [ProfileItem] = {
        var items = [function("PC", "RF POWER", .power)]
        // NARROW before WIDTH: in AM/FM the width follows it.
        items += both("NA", "", "NARROW", .onOff)
        items += both("SH", "", "WIDTH", .number(unit: nil))
        items += both("IS", "", "SHIFT", .number(unit: "Hz"))
        items += both("BP", "0", "NOTCH", .onOff)
        items += both("BP", "1", "NOTCH FREQ (×10 Hz)", .number(unit: nil))
        items += both("CO", "0", "CONTOUR", .onOff)
        items += both("CO", "1", "CONTOUR FREQ", .number(unit: "Hz"))
        items += both("CO", "2", "APF", .onOff)
        items += both("CO", "3", "APF OFFSET", .number(unit: nil))
        items += [
            function("RA0", "ATT", .onOff),
            function("PA0", "IPO/AMP (HF/50)", .list(["IPO", "AMP1", "AMP2"])),
            function("PA1", "PREAMP (VHF)", .onOff),
            function("PA2", "PREAMP (UHF)", .onOff),
        ]
        items += both("GT", "", "AGC", .list(["OFF", "FAST", "MID", "SLOW", "AUTO", "AUTO", "AUTO"]))
        items += both("NL", "", "NB LEVEL", .number(unit: nil))
        items += both("RL", "", "DNR LEVEL", .number(unit: nil))
        items += both("BC", "", "DNF", .onOff)
        items += both("AG", "", "AF GAIN", .number(unit: nil))
        items += both("RG", "", "RF GAIN", .number(unit: nil))
        items += both("SQ", "", "SQL LEVEL", .number(unit: nil))
        items += [
            function("MG", "MIC GAIN", .number(unit: nil)),
            function("AO", "AMC LEVEL", .number(unit: nil)),
            function("PL", "PROC LEVEL", .number(unit: nil)),
            function("PR0", "SPEECH PROC", .onOff),
            function("PR1", "MIC EQ", .onOff),
            function("VX", "VOX", .onOff),
            function("VG", "VOX GAIN", .number(unit: nil)),
            function("VD", "VOX DELAY", .delayCode),
            function("ML0", "MONI", .onOff),
            function("ML1", "MONI LEVEL", .number(unit: nil)),
            function("BI", "BK-IN", .onOff),
            function("SD", "BK-DELAY", .delayCode),
            function("KR", "KEYER", .onOff),
            function("KS", "KEY SPEED", .number(unit: "WPM")),
            function("KP", "CW PITCH", .keyPitch),
            function("CS", "CW SPOT", .onOff),
        ]
        items += both("CT", "", "SQL TYPE", .list(["OFF", "ENC", "TSQ", "DCS", "PR FREQ", "REV TONE"]))
        items += both("CN", "0", "TONE", .ctcssTone)
        items += both("CN", "1", "DCS CODE", .dcsCode)
        items += both("OS", "", "RPT SHIFT", .list(["SIMPLEX", "+", "-", "ARS"]))
        items += [
            function("DA", "LCD CONTRAST/BRIGHTNESS/LED", .display),
            function("SS00", "SCOPE SPEED", .scope(["SLOW1", "SLOW2", "FAST1", "FAST2", "FAST3", "STOP"])),
            function("SS01", "SCOPE PEAK", .scope(["LV1", "LV2", "LV3", "LV4", "LV5"])),
            function("SS02", "SCOPE MARKER", .scope(["OFF", "ON"])),
            function("SS03", "SCOPE COLOR", .scope((1...11).map { "COLOR-\($0)" })),
            function("SS04", "SCOPE LEVEL", .number(unit: "dB")),
            function("SS05", "SCOPE SPAN", .scope(["-", "-", "5 kHz", "10 kHz", "20 kHz", "50 kHz", "100 kHz", "200 kHz", "500 kHz", "1 MHz"])),
            function("SS06", "SCOPE MODE", .raw),
            function("SS07", "AF-FFT/OSCILLOSCOPE", .raw),
            function("AC", "TUNER", .tuner),
            function("MS", "METER", .raw),
            function("FN", "FINE TUNING", .list(["OFF", "FINE", "FAST"])),
            function("TS", "TXW", .onOff),
        ]
        return items
    }()

    private static let menuItems: [ProfileItem] = {
        let groups: [Int: ProfileGroup] = [
            1: .radio, 2: .cw, 3: .operation, 4: .display,
            5: .extensions, 6: .aprsSetting, 7: .aprsBeacon, 8: .aprsFilter,
        ]
        return DeepSettingsCatalog.items
            .sorted { ($0.p1, $0.p2, $0.p3) < ($1.p1, $1.p2, $1.p3) }
            .compactMap { item -> ProfileItem? in
                guard let group = groups[item.p1], !item.label.hasPrefix("CAT-") else { return nil }
                switch item.valueType {
                case .action, .readOnly:
                    return nil
                default:
                    let id = String(format: "EX%02d%02d%02d", item.p1, item.p2, item.p3)
                    return ProfileItem(id: id, group: group, label: "\(item.tab) · \(item.label)", format: .menu(item))
                }
            }
    }()
}
