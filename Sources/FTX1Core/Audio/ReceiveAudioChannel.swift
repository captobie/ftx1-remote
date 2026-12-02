/// Which audio a decoder listens to (the CW decoder, the RTTY/PSK
/// decoder). MAIN/SUB are roles, not L/R channels: every audio path
/// already swaps the channels to follow a Main/Sub swap (the Mac's
/// `HubService.audioChannelsSwapped`, the relay the hub sends the iPad,
/// `PiDirectViewModel.audioChannelsSwapped`), so `.main` is always the
/// Main VFO's audio. `.sdr` is whatever the Mac's SDR window is playing —
/// a KiwiSDR in its native view, or a web page (the Mac's
/// `WebSDRAudioSource`). The iPad doesn't offer it — it lists
/// `rigReceivers`.
public enum ReceiveAudioChannel: String, CaseIterable, Sendable {
    case main
    case sub
    /// Saved as "webSDR" (its name before the SDR windows merged).
    case sdr = "webSDR"

    /// The rig's own receivers — what an app without the Mac's SDR windows
    /// (the iPad) offers.
    public static let rigReceivers: [ReceiveAudioChannel] = [.main, .sub]

    /// Radio terms and product names, not translated.
    public var title: String {
        switch self {
        case .main: "MAIN"
        case .sub: "SUB"
        case .sdr: "SDR"
        }
    }

    /// The rig's MAIN or SUB audio (rather than an SDR's).
    public var isRigReceiver: Bool {
        self == .main || self == .sub
    }

    /// A saved choice, if this app offers it; MAIN otherwise (nothing
    /// saved, a value from a newer version, or a source this app doesn't
    /// have — the iPad reading `webSDR`). The old MyKiwiSDR source
    /// ("myKiwiSDR") is the SDR source now.
    public static func restored(rawValue: String?, offered: [ReceiveAudioChannel]) -> ReceiveAudioChannel {
        let rawValue = rawValue == "myKiwiSDR" ? ReceiveAudioChannel.sdr.rawValue : rawValue
        guard let channel = rawValue.flatMap(ReceiveAudioChannel.init(rawValue:)),
              offered.contains(channel) else { return .main }
        return channel
    }
}
