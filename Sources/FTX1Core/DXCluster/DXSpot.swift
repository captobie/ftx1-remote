import Foundation

/// One DX cluster spot: "DX de <spotter>: <kHz> <call> <comment> <hhmm>Z",
/// the line every DX Spider / AR-Cluster / CC Cluster node sends (and the
/// Reverse Beacon Network, whose spotters end in "-#").
public struct DXSpot: Equatable, Sendable, Identifiable {
    public let dxCall: String
    public let spotter: String
    public let frequencyHz: Int
    public let comment: String
    /// The spot's own time (UTC hh:mm on the line, put on the right day).
    public let time: Date
    /// The spotter's locator when the node adds one after the time.
    public let spotterLocator: String?
    /// When this app last heard the spot (a re-spot moves it).
    public var receivedAt: Date
    /// How many times it was spotted (same call within `sameSignalHz`).
    public var count: Int

    public var id: String { "\(dxCall)@\(frequencyHz)" }

    public init(dxCall: String, spotter: String, frequencyHz: Int, comment: String, time: Date,
                spotterLocator: String? = nil, receivedAt: Date, count: Int = 1) {
        self.dxCall = dxCall
        self.spotter = spotter
        self.frequencyHz = frequencyHz
        self.comment = comment
        self.time = time
        self.spotterLocator = spotterLocator
        self.receivedAt = receivedAt
        self.count = count
    }

    /// Two spots of one call closer than this are the same signal.
    public static let sameSignalHz = 3_000

    // MARK: - Parsing

    private static let pattern = try! NSRegularExpression(
        pattern: #"^DX de ([A-Z0-9/#@\-]+):?\s*(\d+(?:\.\d+)?)\s+(\S+)\s+(.*?)\s*(\d{4})Z(?:\s+([A-R]{2}\d{2}[A-X]{0,2}))?\s*$"#,
        options: [.caseInsensitive])

    /// The spot on `line`, or nil if it isn't one. `now` places the hh:mm:
    /// today (UTC), or yesterday when that would be over an hour ahead.
    public static func parse(line: String, now: Date = Date()) -> DXSpot? {
        let text = line.trimmingCharacters(in: .whitespacesAndNewlines)
        let range = NSRange(text.startIndex..., in: text)
        guard let match = pattern.firstMatch(in: text, range: range) else { return nil }
        func group(_ index: Int) -> String? {
            guard let r = Range(match.range(at: index), in: text) else { return nil }
            return String(text[r])
        }
        guard let spotter = group(1), let kHzText = group(2), let kHz = Double(kHzText),
              let call = group(3), let hhmm = group(5) else { return nil }
        let hz = Int((kHz * 1000).rounded())
        guard hz >= 10_000 else { return nil }
        // A frequency where the call should be: not a spot.
        guard call.rangeOfCharacter(from: .letters) != nil else { return nil }
        let hour = Int(hhmm.prefix(2)) ?? 0, minute = Int(hhmm.suffix(2)) ?? 0
        guard hour < 24, minute < 60 else { return nil }
        return DXSpot(dxCall: call.uppercased(), spotter: spotter.uppercased(), frequencyHz: hz,
                      comment: group(4) ?? "", time: spotTime(hour: hour, minute: minute, now: now),
                      spotterLocator: group(6)?.uppercased(), receivedAt: now)
    }

    static func spotTime(hour: Int, minute: Int, now: Date) -> Date {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC")!
        var parts = calendar.dateComponents([.year, .month, .day], from: now)
        parts.hour = hour
        parts.minute = minute
        let today = calendar.date(from: parts) ?? now
        return today.timeIntervalSince(now) > 3600 ? today.addingTimeInterval(-86_400) : today
    }

    // MARK: - Mode

    /// The Kiwi mode to hear the spot in: from the comment ("CW", "FT8",
    /// "SSB" …), else from where it is (CW/data sub-band → CW, phone →
    /// the band's sideband, broadcast → AM, near an FT8/FT4/… dial →
    /// USB). nil = keep the current mode.
    public var kiwiMode: KiwiSDRMode? {
        let words = commentWords
        if words.contains("CW") { return .cw }
        if !words.isDisjoint(with: Self.digitalWords)
            || words.contains(where: { $0.hasPrefix("FT8") || $0.hasPrefix("FT4") }) {
            return .usb
        }
        if words.contains("USB") { return .usb }
        if words.contains("LSB") { return .lsb }
        if words.contains("SSB") { return Self.sideband(frequencyHz) }
        if words.contains("AM") { return .am }
        if words.contains("FM") { return .fm }
        if let band = BandPlan.band(containing: frequencyHz) {
            // Within 3 kHz above a digital dial frequency: the dial's USB.
            if ARRLBandPlan.markers(for: band).contains(where: {
                $0.kind.isDigitalMode && frequencyHz >= $0.lowerHz && frequencyHz <= $0.lowerHz + 3_000
            }) { return .usb }
            guard let segment = AmateurBandPlan.segments(for: band)
                .first(where: { frequencyHz >= $0.lowerHz && frequencyHz < $0.upperHz }) else { return nil }
            switch segment.usage {
            case .cwData, .cwOnly: return .cw
            case .phone: return Self.sideband(frequencyHz)
            case .channel: return .usb
            case .allModes: return nil
            }
        }
        if BandHints.hints(lowHz: Double(frequencyHz), highHz: Double(frequencyHz + 1))
            .contains(where: { $0.kind == .broadcast }) { return .am }
        return nil
    }

    /// Where to put the dial: a spot within 3 kHz above an FT8/FT4/JS8/
    /// WSPR/PSK31 dial frequency, heard in USB, goes to that dial (the
    /// spot is the signal's audio offset on top of it); anything else to
    /// the spot itself (the carrier, or the signal in CW).
    /// Only when the comment names that mode, or no mode at all (an
    /// "RTTY" spot 2 kHz above the JS8 dial stays where it is).
    public var tuneFrequencyHz: Int {
        guard kiwiMode == .usb, let band = BandPlan.band(containing: frequencyHz) else { return frequencyHz }
        let words = commentWords
        let named = words.intersection(Self.modeWords)
        let dial = ARRLBandPlan.markers(for: band).first { marker in
            guard marker.kind.isDigitalMode, frequencyHz >= marker.lowerHz,
                  frequencyHz <= marker.lowerHz + 3_000 else { return false }
            return named.isEmpty || !named.isDisjoint(with: Self.words(for: marker.kind))
        }
        return dial?.lowerHz ?? frequencyHz
    }

    private var commentWords: Set<String> {
        Set(comment.uppercased().split(whereSeparator: { !$0.isLetter && !$0.isNumber }).map(String.init))
    }

    private static let digitalWords: Set<String> = [
        "FT8", "FT4", "RTTY", "PSK", "PSK31", "PSK63", "BPSK", "JS8", "FSK", "DIGI", "OLIVIA", "SSTV", "MSK144",
        "Q65", "JT65", "JT9", "WSPR", "FREEDV", "RADE", "MFSK", "VARA", "PACKET"]
    private static let modeWords = digitalWords.union(["CW", "SSB", "USB", "LSB", "AM", "FM"])

    private static func words(for kind: BandPlanMarker.Kind) -> Set<String> {
        switch kind {
        case .ft8: ["FT8"]
        case .ft4: ["FT4"]
        case .js8: ["JS8"]
        case .wspr: ["WSPR"]
        case .psk31: ["PSK", "PSK31", "BPSK"]
        default: []
        }
    }

    /// LSB below 10 MHz (60 m is USB), USB from there up.
    static func sideband(_ hz: Int) -> KiwiSDRMode {
        if BandPlan.band(containing: hz)?.name == "60m" { return .usb }
        return hz < 10_000_000 ? .lsb : .usb
    }
}
