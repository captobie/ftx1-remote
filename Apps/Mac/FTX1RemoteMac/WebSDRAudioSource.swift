import FTX1Core
import Combine
import Foundation

/// The decoders' SDR source: what the SDR window is playing. A web page
/// goes through
/// one `WebSDRAudioTap` shared by every window that wants it (the CW
/// window, the RTTY/PSK window). Mac-only, so it lives beside the shared
/// receivers rather than in them.
///
/// Each consumer says whether it wants WebSDR audio right now and gets the
/// samples while it does; the tap runs while any consumer wants it. A
/// consumer calls `update()` whenever its answer may have changed (the
/// receivers' `onSourceChanged`).
///
/// While the tap runs, the WebSDR window's Mute moves off the page and onto
/// the tap (`WebSDRAudioRouting`), so the page keeps playing into the tap.
/// Two taps (one per window) would each try to own that hand-off, which is
/// why there is only one.
///
/// A KiwiSDR in the window's native view (`LocalSDRModel`) plays through
/// our own audio engine, which the WebKit tap can't hear, so the native
/// session hands its frames straight here instead (`LocalSDRAudioTap`,
/// before its volume/mute); the tap stays off meanwhile.
final class WebSDRAudioSource: ObservableObject {
    /// The tap's state while some consumer wants it; `.stopped` otherwise.
    @Published private(set) var status = WebSDRAudioTap.Status.stopped

    private struct Consumer {
        let isWanted: @MainActor () -> Bool
        let onSamples: @MainActor ([Float], Double) -> Void
    }

    private let routing: WebSDRAudioRouting
    private var consumers: [String: Consumer] = [:]
    /// Created on first use: the tap's permission prompt should only ever
    /// appear once someone picks the WebSDR source.
    private var tap: WebSDRAudioTap?
    private var muteCancellable: AnyCancellable?
    /// The native session's audio rate while it runs, nil otherwise.
    private var nativeSampleRate: Double?
    /// The Kiwi's demodulation as a rig mode while a native session runs,
    /// nil otherwise (a web page's mode isn't known).
    @Published private(set) var mode: RigMode?
    /// The Kiwi's dial frequency while a native session runs — the FT8/FT4
    /// decoders read it at each slot start. Not published: it changes on
    /// every tuning step.
    private(set) var frequencyHz: Int?
    /// A native session on the operator's own Kiwi (Settings → Devices),
    /// which is at our QTH: only its decodes go to PSK Reporter and
    /// FreeDV Reporter.
    private(set) var isOwnKiwi = false
    /// A native Kiwi session (rather than a web page) is the source.
    var isNative: Bool { nativeSampleRate != nil }
    /// Native silence: below −80 dBFS for 3 s, as the page tap's.
    private var quietSince: Date?
    private static let silenceThreshold: Float = 1e-4
    private static let silenceDuration: TimeInterval = 3

    init(routing: WebSDRAudioRouting) {
        self.routing = routing
        // The WebSDR window's Mute, applied to the tap while it runs.
        muteCancellable = routing.$muteRequested
            .removeDuplicates()
            .sink { [weak self] muted in self?.tap?.setMuted(muted) }
    }

    /// Adds (or replaces) the consumer named `id`.
    func addConsumer(
        id: String,
        isWanted: @escaping @MainActor () -> Bool,
        onSamples: @escaping @MainActor ([Float], Double) -> Void
    ) {
        consumers[id] = Consumer(isWanted: isWanted, onSamples: onSamples)
        update()
    }

    private(set) var isWanted = false

    /// Starts or stops the tap to match what the consumers want.
    func update() {
        isWanted = consumers.values.contains { $0.isWanted() }
        if nativeSampleRate != nil {
            // Native frames come in directly; no page audio to tap.
            routing.captureActive = false
            tap?.stop()
            if !isWanted {
                if status != .stopped { status = .stopped }
            } else if status != .silent, status != .capturing {
                quietSince = nil
                status = .capturing
            }
        } else if isWanted {
            if tap == nil {
                tap = WebSDRAudioTap(
                    onSamples: { [weak self] samples, sampleRate in
                        self?.deliver(samples, sampleRate: sampleRate)
                    },
                    onStatus: { [weak self] status in
                        self?.statusChanged(status)
                    }
                )
            }
            // Before `start()`, so a tap built while muted starts muted.
            tap?.setMuted(routing.muteRequested)
            tap?.start()
            // A quick switch away and back can restart a tap whose status
            // never changed, so recompute rather than wait for a callback.
            statusChanged(status)
        } else {
            // The page mutes itself again right away; the tap holds its
            // own mute a moment longer (see `WebSDRAudioTap.stop()`).
            routing.captureActive = false
            tap?.stop()
        }
    }

    private func deliver(_ samples: [Float], sampleRate: Double) {
        for consumer in consumers.values where consumer.isWanted() {
            consumer.onSamples(samples, sampleRate)
        }
    }

    private func statusChanged(_ status: WebSDRAudioTap.Status) {
        guard nativeSampleRate == nil else { return }
        self.status = status
        // Only once the tap is attached (and so muted, if asked) does the
        // page unmute: no gap where both are open or both are muted.
        let attached = status == .capturing || status == .silent
        let active = attached && isWanted
        if routing.captureActive != active {
            routing.captureActive = active
        }
    }
}

// MARK: - The native Kiwi view's frames

extension WebSDRAudioSource: LocalSDRAudioTap {
    func sessionStarted(sampleRate: Double, mode: KiwiSDRMode, frequencyHz: Int, hostPort: String) {
        nativeSampleRate = sampleRate
        isOwnKiwi = LocalSDRModel.isSavedHost(hostPort)
        self.frequencyHz = frequencyHz
        quietSince = nil
        status = .stopped
        modeChanged(mode)
        update()
    }

    func frequencyChanged(_ hz: Int) {
        guard nativeSampleRate != nil else { return }
        frequencyHz = hz
    }

    func modeChanged(_ kiwiMode: KiwiSDRMode) {
        guard nativeSampleRate != nil else { return }
        let rigMode = kiwiMode.rigMode
        if mode != rigMode { mode = rigMode }
    }

    func sessionEnded() {
        guard nativeSampleRate != nil else { return }
        nativeSampleRate = nil
        isOwnKiwi = false
        frequencyHz = nil
        if mode != nil { mode = nil }
        if status != .stopped { status = .stopped }
        update()
    }

    func deliver(_ pcm: [Int16]) {
        guard let nativeSampleRate, !pcm.isEmpty else { return }
        let samples = pcm.map { Float($0) / 32768 }
        trackSilence(samples)
        deliver(samples, sampleRate: nativeSampleRate)
    }

    private func trackSilence(_ samples: [Float]) {
        var peak: Float = 0
        for sample in samples { peak = max(peak, abs(sample)) }
        if peak > Self.silenceThreshold {
            quietSince = nil
            if status != .capturing { status = .capturing }
        } else if let quietSince {
            if Date().timeIntervalSince(quietSince) >= Self.silenceDuration, status != .silent { status = .silent }
        } else {
            quietSince = Date()
        }
    }
}
