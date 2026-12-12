import Combine
import Foundation

/// The rig's transmit frequency over a Kiwi waterfall (the Mac's Integrated
/// View, where the Kiwi receives and the rig transmits). Its own object so
/// only the marker's layers observe it — the waterfall view itself reads it
/// only when the pointer asks what's under it.
@MainActor
public final class LocalSDRTransmitMarker: ObservableObject {
    /// Where the rig transmits; nil hides the marker.
    @Published public var frequencyHz: Int?
    /// Drawn brighter while the rig transmits.
    @Published public var isTransmitting = false
    /// Whether ⌥-click and dragging the marker may move it.
    @Published public private(set) var isMovable = false

    /// Called with the frequency ⌥-click or a drag of the marker asks for.
    private var onSet: ((Int) -> Void)?

    public init() {}

    /// nil: the marker can't be moved (it follows the dial, say).
    public func setHandler(_ handler: ((Int) -> Void)?) {
        onSet = handler
        isMovable = handler != nil
    }

    func requestFrequency(_ hz: Int) {
        onSet?(hz)
    }
}
