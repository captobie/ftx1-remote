import Combine
import Foundation

/// "Transmitting" as Mute on TX and the paused waterfalls mean it: on as
/// soon as PTT is, off only after it has stayed off for a while. With
/// semi break-in the rig unkeys between CW words (and the next key-down
/// is only seen at the next poll), and a network SDR's audio of the last
/// elements arrives after the unkey.
public enum TransmitHold {
    /// The operator's CW hold (both apps' settings write these keys).
    public static let cwHangKey = "tx.cwHoldSeconds"
    public static let defaultCWHang: TimeInterval = 1.5
    public static let cwHangRange: ClosedRange<TimeInterval> = 0.3...5
    public static var cwHang: TimeInterval {
        let saved = SettingsStore.defaults.object(forKey: cwHangKey) as? Double ?? defaultCWHang
        return min(max(saved, cwHangRange.lowerBound), cwHangRange.upperBound)
    }
    /// "Pause waterfall on TX" (on unless switched off).
    public static let pauseWaterfallKey = "tx.pauseWaterfall"
    public static var pausesWaterfall: Bool {
        SettingsStore.defaults.object(forKey: pauseWaterfallKey) as? Bool ?? true
    }
    /// Other modes: only the SDR's audio delay, so a reply isn't cut off.
    public static let hang: TimeInterval = 0.5
}

extension Publisher where Output == RigState, Failure == Never {
    /// `cwHang` nil = the setting, read at each release.
    public func transmitHeld(cwHang: TimeInterval? = nil,
                             hang: TimeInterval = TransmitHold.hang) -> AnyPublisher<Bool, Never> {
        map { (ptt: $0.ptt, cw: $0.transmitMode == .cw) }
            .removeDuplicates { $0.ptt == $1.ptt }
            .map { key -> AnyPublisher<Bool, Never> in
                guard !key.ptt else { return Just(true).eraseToAnyPublisher() }
                return Just(false)
                    .delay(for: .seconds(key.cw ? cwHang ?? TransmitHold.cwHang : hang), scheduler: DispatchQueue.main)
                    .eraseToAnyPublisher()
            }
            // A key-down cancels a pending release.
            .switchToLatest()
            .removeDuplicates()
            .eraseToAnyPublisher()
    }
}
