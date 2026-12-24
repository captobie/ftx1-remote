import Combine
import Foundation

/// The KiwiSDR's own DX labels: the station names its web page draws over
/// the waterfall, from the receiver's database (not the DX cluster's
/// spots). Asked for on the waterfall socket with "SET MARKER …" for the
/// visible range, answered with "MSG mkr=[header, label, …]" (checked
/// against KiwiSDR v1.902).
public struct KiwiDXLabel: Equatable, Sendable, Identifiable {
    /// The database's index of the entry.
    public let id: Int
    /// The dial frequency (the carrier for AM, the USB/LSB dial for SSB).
    public let frequencyHz: Int
    public let name: String
    public let notes: String
    /// nil for a mode the app can't demodulate (IQ): tuning keeps the mode.
    public let mode: KiwiSDRMode?
    /// Into the database's type list, for the label's colour.
    public let typeIndex: Int
    public let isEiBi: Bool
    /// Outside its schedule right now: drawn dimmed.
    public let isOffSchedule: Bool
    /// Where the label sits: the passband's centre for SSB, as the Kiwi's
    /// page places it.
    public let displayHz: Int

    public init(id: Int, frequencyHz: Int, name: String, notes: String = "", mode: KiwiSDRMode? = .am,
                typeIndex: Int = 0, isEiBi: Bool = false, isOffSchedule: Bool = false, displayHz: Int? = nil) {
        self.id = id
        self.frequencyHz = frequencyHz
        self.name = name
        self.notes = notes
        self.mode = mode
        self.typeIndex = typeIndex
        self.isEiBi = isEiBi
        self.isOffSchedule = isOffSchedule
        self.displayHz = displayHz ?? frequencyHz
    }
}

public enum KiwiDXProtocol {
    /// The Kiwi's three label databases, and the one its owner set as
    /// default (`dx_default_db` in its configuration).
    public enum Database: Int, Sendable {
        case stored = 0, eibi = 1, community = 2
    }

    public static func request(database: Database, lowHz: Double, highHz: Double, zoom: Int, width: Int) -> String {
        String(format: "SET MARKER db=%d min=%.3f max=%.3f zoom=%d width=%d eibi_types_mask=0xffffffff filter_tod=1 anti_clutter=1",
               locale: Locale(identifier: "en_US_POSIX"),
               database.rawValue, lowHz / 1000, highHz / 1000, zoom, width)
    }

    private static let messagePrefix = Array("mkr=".utf8)

    /// The JSON of a "MSG mkr=…" frame, taken as sent: each string in it is
    /// percent-encoded on its own, so decoding the whole value first (as
    /// `parseMessage` does) could put a bare quote into it.
    public static func markerPayload(frame: Data) -> Data? {
        let head = 4 // "MSG" and its separator byte
        guard frame.count > head + messagePrefix.count,
              frame.prefix(3).elementsEqual(Array("MSG".utf8)),
              frame.dropFirst(head).prefix(messagePrefix.count).elementsEqual(messagePrefix) else { return nil }
        return Data(frame.dropFirst(head + messagePrefix.count))
    }

    private static let typeMask = 0x1f0
    private static let typeShift = 4
    private static let eibiBase = 0x100
    private static let offScheduleFlag = 0x10000
    private static let mode16Flag = 0x40000
    /// The Kiwi's `modes_lc`, in the order its flags number them.
    private static let modeNames = ["am", "amn", "usb", "lsb", "cw", "cwn", "nbfm", "iq", "drm",
                                    "usn", "lsn", "sam", "sau", "sal", "sas", "qam", "nnfm", "amw"]

    /// nil when the payload isn't a label list (a label-step reply, or
    /// garbage). An empty list is a real answer: nothing in view.
    public static func parse(_ payload: Data, database: Database) -> [KiwiDXLabel]? {
        guard let array = try? JSONSerialization.jsonObject(with: payload) as? [[String: Any]],
              let header = array.first, (header["t"] as? Int) == 4 else { return nil }
        return array.dropFirst().compactMap { entry in
            guard let id = entry["g"] as? Int,
                  let kHz = (entry["f"] as? NSNumber)?.doubleValue, kHz > 0, kHz < 1e8,
                  let flags = entry["fl"] as? Int else { return nil }
            let modeIndex = (flags & 0xf) | (flags & mode16Flag != 0 ? 16 : 0)
            let modeName = modeNames.indices.contains(modeIndex) ? modeNames[modeIndex] : ""
            let type = flags & typeMask
            let isEiBi = database == .eibi
            let frequencyHz = Int((kHz * 1000).rounded())
            let low = entry["lo"] as? Int ?? 0, high = entry["hi"] as? Int ?? 0
            return KiwiDXLabel(
                id: id, frequencyHz: frequencyHz,
                name: decoded(entry["i"]), notes: decoded(entry["n"]),
                mode: kiwiMode(modeName),
                typeIndex: (isEiBi ? max(type - eibiBase, 0) : type) >> typeShift,
                isEiBi: isEiBi,
                isOffSchedule: flags & offScheduleFlag != 0,
                displayHz: frequencyHz + labelOffset(mode: modeName, low: low, high: high))
        }
    }

    private static func decoded(_ value: Any?) -> String {
        guard let text = value as? String else { return "" }
        return (text.removingPercentEncoding ?? text)
            .replacingOccurrences(of: "\\n", with: "\n")
            .trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private static func kiwiMode(_ name: String) -> KiwiSDRMode? {
        switch name {
        case "usb", "usn": .usb
        case "lsb", "lsn": .lsb
        case "cw", "cwn": .cw
        case "nbfm", "nnfm": .fm
        case "am", "amn", "amw", "sam", "sau", "sal", "sas", "qam", "drm": .am
        default: nil
        }
    }

    /// The entry's own passband, else the Kiwi page's default for the mode.
    private static func labelOffset(mode: String, low: Int, high: Int) -> Int {
        let sign: Int
        switch mode {
        case "usb", "usn": sign = 1
        case "lsb", "lsn": sign = -1
        default: return 0
        }
        if low != 0 || high != 0 { return (low + high) / 2 }
        return sign * 1500
    }

    /// The label database a `load_cfg` names as the receiver's default.
    public static func defaultDatabase(configJSON: String) -> Database? {
        guard let object = try? JSONSerialization.jsonObject(with: Data(configJSON.utf8)) as? [String: Any],
              let value = object["dx_default_db"] as? Int else { return nil }
        return Database(rawValue: value)
    }

    /// The colour names of a `load_dxcfg`/`load_dxcomm_cfg` type list, by
    /// type index.
    public static func typeColors(configJSON: String) -> [String]? {
        guard let object = try? JSONSerialization.jsonObject(with: Data(configJSON.utf8)) as? [String: Any],
              let types = object["dx_type"] as? [[String: Any]], !types.isEmpty else { return nil }
        return types.map { $0["color"] as? String ?? "" }
    }

    /// The Kiwi page's fixed colours for the EiBi database's types.
    static let eibiColors = [
        "cyan", "hsl(300,100%,80%)", "deepSkyBlue", "silver", "hsl(50,100%,70%)", "peachPuff",
        "mediumAquaMarine", "hsl(270,100%,80%)", "hsl(180,100%,80%)", "hsl(70,100%,45%)",
        "springGreen", "hsl(0,100%,75%)",
    ]
}

/// A CSS colour as the Kiwi's configuration writes them: a name it uses,
/// "#rgb", "#rrggbb" or "hsl(h,s%,l%)".
public struct KiwiCSSColor: Equatable, Sendable {
    public let red: Double
    public let green: Double
    public let blue: Double

    private static let named: [String: UInt32] = [
        "aqua": 0x00FFFF, "aquamarine": 0x7FFFD4, "black": 0x000000, "blue": 0x0000FF, "coral": 0xFF7F50,
        "cyan": 0x00FFFF, "darkturquoise": 0x00CED1, "deepskyblue": 0x00BFFF, "fuchsia": 0xFF00FF,
        "gold": 0xFFD700, "gray": 0x808080, "green": 0x008000, "grey": 0x808080, "hotpink": 0xFF69B4,
        "khaki": 0xF0E68C, "lavender": 0xE6E6FA, "lightblue": 0xADD8E6, "lightcoral": 0xF08080,
        "lightcyan": 0xE0FFFF, "lightgreen": 0x90EE90, "lightgrey": 0xD3D3D3, "lightgray": 0xD3D3D3,
        "lightpink": 0xFFB6C1, "lightsalmon": 0xFFA07A, "lightskyblue": 0x87CEFA, "lightyellow": 0xFFFFE0,
        "lime": 0x00FF00, "magenta": 0xFF00FF, "mediumaquamarine": 0x66CDAA, "orange": 0xFFA500,
        "orchid": 0xDA70D6, "peachpuff": 0xFFDAB9, "pink": 0xFFC0CB, "plum": 0xDDA0DD, "purple": 0x800080,
        "red": 0xFF0000, "salmon": 0xFA8072, "silver": 0xC0C0C0, "skyblue": 0x87CEEB,
        "springgreen": 0x00FF7F, "tan": 0xD2B48C, "turquoise": 0x40E0D0, "violet": 0xEE82EE,
        "wheat": 0xF5DEB3, "white": 0xFFFFFF, "yellow": 0xFFFF00, "yellowgreen": 0x9ACD32,
    ]

    public init(red: Double, green: Double, blue: Double) {
        self.red = red
        self.green = green
        self.blue = blue
    }

    private init(hex: UInt32) {
        self.init(red: Double((hex >> 16) & 0xff) / 255, green: Double((hex >> 8) & 0xff) / 255,
                  blue: Double(hex & 0xff) / 255)
    }

    /// nil for anything else; the caller picks a fallback.
    public init?(css: String) {
        let text = css.trimmingCharacters(in: .whitespaces).lowercased()
        if let hex = Self.named[text] {
            self.init(hex: hex)
        } else if text.hasPrefix("#") {
            var digits = String(text.dropFirst())
            if digits.count == 3 { digits = digits.map { "\($0)\($0)" }.joined() }
            guard digits.count == 6, let value = UInt32(digits, radix: 16) else { return nil }
            self.init(hex: value)
        } else if text.hasPrefix("hsl(") {
            let parts = text.dropFirst(4).split(whereSeparator: { ",)% ".contains($0) }).compactMap { Double($0) }
            guard parts.count == 3 else { return nil }
            let h = parts[0].truncatingRemainder(dividingBy: 360) / 360
            let s = min(max(parts[1] / 100, 0), 1), l = min(max(parts[2] / 100, 0), 1)
            let q = l < 0.5 ? l * (1 + s) : l + s - l * s
            let p = 2 * l - q
            func channel(_ offset: Double) -> Double {
                var t = h + offset
                if t < 0 { t += 1 }
                if t > 1 { t -= 1 }
                if t < 1.0 / 6 { return p + (q - p) * 6 * t }
                if t < 0.5 { return q }
                if t < 2.0 / 3 { return p + (q - p) * (2.0 / 3 - t) * 6 }
                return p
            }
            self.init(red: channel(1.0 / 3), green: channel(0), blue: channel(-1.0 / 3))
        } else {
            return nil
        }
    }
}

/// The labels in view, and the DX Labels switch. Its own object, so a new
/// list redraws the label strip and not the window.
@MainActor
public final class KiwiDXLabelStore: ObservableObject {
    public static let enabledKey = "localSDR.dxLabels"

    @Published public private(set) var labels: [KiwiDXLabel] = []
    @Published public private(set) var isEnabled: Bool
    /// A Kiwi waterfall is running: labels can be asked for.
    @Published public private(set) var isAvailable = false
    /// Bumped when the Kiwi says its list changed.
    @Published public private(set) var generation = 0
    /// Type colours from the Kiwi's configuration, per database.
    private(set) var storedColors: [String] = []
    private(set) var communityColors: [String] = []
    private(set) var database = KiwiDXProtocol.Database.stored

    public init() {
        isEnabled = SettingsStore.defaults.object(forKey: Self.enabledKey) as? Bool ?? true
    }

    public func setEnabled(_ enabled: Bool) {
        guard enabled != isEnabled else { return }
        isEnabled = enabled
        SettingsStore.defaults.set(enabled, forKey: Self.enabledKey)
        if !enabled { labels = [] }
    }

    func setAvailable(_ available: Bool) {
        if !available { labels = [] }
        if available != isAvailable { isAvailable = available }
    }

    func setDatabase(_ database: KiwiDXProtocol.Database) {
        self.database = database
        generation += 1
    }

    func setColors(_ colors: [String], community: Bool) {
        if community { communityColors = colors } else { storedColors = colors }
    }

    func markStale() {
        generation += 1
    }

    func receive(_ payload: Data) {
        guard isEnabled, let parsed = KiwiDXProtocol.parse(payload, database: database) else { return }
        if parsed != labels { labels = parsed }
    }

    /// The label's colour, as the Kiwi's page would draw it.
    public func color(for label: KiwiDXLabel) -> KiwiCSSColor {
        let list = label.isEiBi ? KiwiDXProtocol.eibiColors
            : database == .community ? communityColors : storedColors
        let name = list.indices.contains(label.typeIndex) ? list[label.typeIndex] : ""
        return KiwiCSSColor(css: name) ?? KiwiCSSColor(red: 1, green: 1, blue: 1)
    }
}
