import Foundation

/// One receiver's clarifier (CLAR): the offset and its RX/TX enables. The
/// rig has one per side (MAIN, SUB), each with one offset shared by its RX
/// and TX clarifiers — RX on shifts what that side receives, TX on shifts
/// what it transmits.
public struct ClarifierState: Codable, Equatable, Sendable {
    /// Signed offset in Hz (`Clarifier.offsetRange`). Kept while both
    /// enables are off: the rig remembers it.
    public var offsetHz: Int
    public var rxOn: Bool
    public var txOn: Bool

    public init(offsetHz: Int = 0, rxOn: Bool = false, txOn: Bool = false) {
        self.offsetHz = offsetHz
        self.rxOn = rxOn
        self.txOn = txOn
    }

    /// The shift applied to this side's transmit frequency: the offset
    /// while TX CLAR is on, else 0.
    public var transmitOffsetHz: Int { txOn ? offsetHz : 0 }

    /// TX CLAR on with a nonzero offset: this side would transmit off its
    /// dial frequency.
    public var shiftsTransmit: Bool { transmitOffsetHz != 0 }
}

/// The FTX-1's clarifier CAT commands (CAT manual 2508-C, "CF"; read back
/// through "IF"/"OI" too). Checked against the rig with read-only probes
/// over the Pi, 2026-11-28:
///
/// - Set/read the enables: "CF<s>00<rx><tx>000;" — `s` 0 MAIN / 1 SUB,
///   P2 fixed 0, P3 = 0, then RX and TX as 0/1 and a fixed "000". Read
///   with "CF<s>00;"; the rig answered "CF00000000;"/"CF10000000;".
/// - Set/read the offset: "CF<s>01<±><dddd>;", read with "CF<s>01;"; the
///   rig answered "CF001+0000;"/"CF101+0000;".
/// - "IF" (MAIN) and "OI" (SUB) carry the same three fields at fixed
///   places: 2-char prefix, 5-char channel field, 9-digit frequency, then
///   sign + 4 digits, RX, TX ("IF00000007050690+000000300000;").
///
/// Hamlib 4.7.2's RIT/XIT for this model (`ftx1_clarifier.c`) can't read
/// these answers — it wants 12 characters and reads P3 as the RX flag —
/// and answers RPRT -8, so the app uses the raw commands.
public enum Clarifier {
    /// The side the clarifier works on. The CAT manual's "CF" takes P1 =
    /// SUB and "OI" carries SUB clarifier fields, but on the rig CLAR only
    /// works on MAIN — from the app and from the front panel, receive and
    /// keyed (user-tested 2026-11-28; SUB's CF sets answer "?;"). So the
    /// controls, polling and transmit gate use MAIN's alone.
    public static let side: FilterSide = .main

    /// The largest offset. The CF table says 0000-9999 Hz, the IF/OI
    /// tables 0000-9990; the rig took and read back ±9999 in 1 Hz steps
    /// (2026-11-28, MAIN; `ftx1-cat-manual-errata.md` §8).
    public static let maxOffsetHz = 9999
    /// The slider's end: a whole number of `stepHz` from 0, so its values
    /// stay on the 10 Hz grid (the nudges and the rig go to ±9999).
    public static let sliderMaxHz = 9990
    public static var offsetRange: ClosedRange<Int> { -maxOffsetHz...maxOffsetHz }
    /// The slider's step (the rig itself takes 1 Hz).
    public static let stepHz = 10

    public static func clamped(_ hz: Int) -> Int {
        min(max(hz, -maxOffsetHz), maxOffsetHz)
    }

    /// "CF<s>00<rx><tx>000" — both enables in one write (the command has
    /// no way to set one alone).
    public static func enablesCommand(side: FilterSide, rx: Bool, tx: Bool) -> String {
        "CF\(side.p1)00\(rx ? 1 : 0)\(tx ? 1 : 0)000"
    }

    /// "CF<s>01<±dddd>", clamped to `offsetRange`. Zero is sent as "+0000".
    public static func offsetCommand(side: FilterSide, hz: Int) -> String {
        let value = clamped(hz)
        return "CF\(side.p1)01\(value < 0 ? "-" : "+")\(String(format: "%04d", abs(value)))"
    }

    /// The read for the enables, "CF<s>00".
    public static func enablesRead(side: FilterSide) -> String { "CF\(side.p1)00" }
    /// The read for the offset, "CF<s>01".
    public static func offsetRead(side: FilterSide) -> String { "CF\(side.p1)01" }

    /// Parses "CF<s>00<rx><tx>000;" for `side`. nil for any other shape.
    public static func parseEnables(_ answer: String, side: FilterSide) -> (rx: Bool, tx: Bool)? {
        let chars = Array(trimmed(answer))
        let prefix = Array("CF\(side.p1)00")
        guard chars.count == 10, Array(chars[0..<5]) == prefix,
              let rx = flag(chars[5]), let tx = flag(chars[6]) else { return nil }
        return (rx, tx)
    }

    /// Parses "CF<s>01<±dddd>;" for `side`. nil for any other shape.
    public static func parseOffset(_ answer: String, side: FilterSide) -> Int? {
        let text = trimmed(answer)
        let prefix = "CF\(side.p1)01"
        guard text.hasPrefix(prefix) else { return nil }
        return signedOffset(text.dropFirst(prefix.count))
    }

    /// Parses the clarifier fields of an "IF" or "OI" answer (`prefix`).
    /// nil if the answer is too short or the fields aren't the documented
    /// sign + 4 digits and two 0/1 flags.
    public static func parseInformation(_ answer: String, prefix: String) -> ClarifierState? {
        let text = trimmed(answer)
        guard text.hasPrefix(prefix) else { return nil }
        let chars = Array(text.dropFirst(prefix.count))
        // 5 channel + 9 frequency, then ±dddd (5), RX, TX.
        guard chars.count >= 21,
              let offset = signedOffset(chars[14..<19]),
              let rx = flag(chars[19]), let tx = flag(chars[20]) else { return nil }
        return ClarifierState(offsetHz: offset, rxOn: rx, txOn: tx)
    }

    /// "IF" reads MAIN, "OI" SUB.
    public static func informationRead(side: FilterSide) -> String {
        side == .main ? "IF" : "OI"
    }

    /// "+0150 Hz", "−0020 Hz", "±0 Hz"-style readout: always signed.
    public static func label(_ hz: Int?) -> String {
        guard let hz else { return "— Hz" }
        if hz == 0 { return "±0 Hz" }
        return "\(hz > 0 ? "+" : "−")\(abs(hz)) Hz"
    }

    private static func trimmed(_ answer: String) -> Substring {
        var text = Substring(answer.trimmingCharacters(in: .whitespacesAndNewlines))
        while text.last == ";" || text.last == "\0" { text = text.dropLast() }
        return text
    }

    private static func flag(_ char: Character) -> Bool? {
        switch char {
        case "0": return false
        case "1": return true
        default: return nil
        }
    }

    private static func signedOffset<S: Collection>(_ field: S) -> Int? where S.Element == Character {
        let chars = Array(field)
        guard chars.count == 5, chars[0] == "+" || chars[0] == "-",
              chars[1...].allSatisfy({ $0.isASCII && $0.isNumber }),
              let magnitude = Int(String(chars[1...])) else { return nil }
        return chars[0] == "-" ? -magnitude : magnitude
    }
}
