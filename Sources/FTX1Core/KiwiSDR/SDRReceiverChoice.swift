/// Which of the operator's own SDRs receives for the Mac's Integrated View.
public enum SDRReceiverChoice: String, CaseIterable, Sendable {
    /// By the rig's MAIN frequency: the KiwiSDR on HF, the RTL-SDR above.
    case auto
    case kiwiSDR
    case rtlSDR

    public enum Receiver: Hashable, Sendable {
        case kiwiSDR
        case rtlSDR
    }

    /// The KiwiSDR's top: above this only the RTL-SDR can receive. Where
    /// both cover (24–30 MHz) the KiwiSDR is used.
    public static let kiwiTopHz = 30_000_000

    /// The receiver to use, or nil if neither is set up. A single one set up
    /// is always used. In `auto` with the rig's frequency unknown, the
    /// `current` one is kept.
    public func receiver(rigFrequencyHz: Int, hasKiwi: Bool, hasRTL: Bool, current: Receiver?) -> Receiver? {
        guard hasKiwi else { return hasRTL ? .rtlSDR : nil }
        guard hasRTL else { return .kiwiSDR }
        switch self {
        case .kiwiSDR: return .kiwiSDR
        case .rtlSDR: return .rtlSDR
        case .auto:
            guard rigFrequencyHz > 0 else { return current ?? .kiwiSDR }
            return rigFrequencyHz > Self.kiwiTopHz ? .rtlSDR : .kiwiSDR
        }
    }
}
