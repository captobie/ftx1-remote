import Foundation

/// Keeps the SDR window and the Integrated View from holding receiver
/// sessions at once. Both play the Kiwi through the Mac's speakers, both
/// feed the decoders' SDR source (`HubService.webSDRSource`) and both mute
/// MAIN while audible, so two sessions would play twice and fight over
/// those — and each takes one of the Kiwi's few channels. Connecting in one
/// window disconnects the other.
@MainActor
final class KiwiSessionArbiter {
    enum Owner: Hashable {
        case sdrWindow
        case integrated
    }

    private var releases: [Owner: () -> Void] = [:]
    private(set) var current: Owner?

    /// `owner` is connecting: whoever else holds a session is told to let
    /// go first. `release` disconnects `owner` when the other one claims.
    func claim(_ owner: Owner, release: @escaping () -> Void) {
        if let holder = current, holder != owner, let releaseHolder = releases[holder] {
            releases[holder] = nil
            current = nil
            releaseHolder()
        }
        current = owner
        releases[owner] = release
    }

    /// `owner` disconnected by itself.
    func drop(_ owner: Owner) {
        releases[owner] = nil
        if current == owner { current = nil }
    }
}
