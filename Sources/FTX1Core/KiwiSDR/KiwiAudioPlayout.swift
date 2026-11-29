import Foundation
import os

/// The KiwiSDR's audio path to the speaker, off the main actor: the sound
/// client hands each frame straight here (`KiwiSDRClient`'s `onAudio`), and
/// the playback engine, the playout adjuster and the 30 s playout report
/// all live on one serial queue. Every frame then goes on, unchanged and in
/// order, to `chunks`, which `LocalSDRModel` reads on the main actor for
/// the recording, the decoders and the S-meter — none of which is heard,
/// so a busy main thread only delays them.
///
/// Before (to 2026-11-29) every frame went through the main actor first,
/// and with the main thread busy (measured at 90–100% in a Debug build with
/// the main, CW and MyKiwiSDR windows open) frames reached the player in
/// bursts after stalls of up to ~3 s: underruns every couple of seconds.
///
/// The engine is made, configured and started on the main actor (its
/// output device comes from the app), then handed over with `attach`;
/// after that only this queue touches it until `detach`.
final class KiwiAudioPlayout: @unchecked Sendable {
    let chunks: AsyncStream<KiwiAudioChunk>

    private let continuation: AsyncStream<KiwiAudioChunk>.Continuation
    private let queue = DispatchQueue(label: "com.ftx1remote.kiwisdr.playout", qos: .userInteractive)
    private let logger: Logger

    // Only on `queue`.
    private var engine: AudioPlaybackEngine?
    private var adjuster: KiwiPlayoutAdjuster?
    private var monitor = KiwiPlayoutMonitor()

    init(logger: Logger) {
        self.logger = logger
        (chunks, continuation) = AsyncStream.makeStream(bufferingPolicy: .bufferingNewest(256))
    }

    /// Takes over a started engine; frames from now on are played.
    func attach(_ engine: AudioPlaybackEngine, adjuster: KiwiPlayoutAdjuster?, volume: Float) {
        nonisolated(unsafe) let engine = engine
        queue.async {
            self.engine?.stop()
            engine.volume = volume
            self.engine = engine
            self.adjuster = adjuster
            self.monitor = KiwiPlayoutMonitor()
        }
    }

    /// Stops and drops the engine; waits until it's stopped.
    func detach() {
        queue.sync {
            engine?.stop()
            engine = nil
            adjuster = nil
        }
    }

    /// Detaches and ends `chunks`.
    func finish() {
        detach()
        continuation.finish()
    }

    func setVolume(_ volume: Float) {
        queue.async { self.engine?.volume = volume }
    }

    /// One frame from the sound client (any thread).
    func push(_ chunk: KiwiAudioChunk) {
        queue.async {
            self.play(chunk)
            self.continuation.yield(chunk)
        }
    }

    private func play(_ chunk: KiwiAudioChunk) {
        guard let engine else { return }
        // Only the player's copy is adjusted: the recording and the
        // decoders get every sample as it came.
        if var adjuster {
            let adjusted = adjuster.process(chunk.samples, bufferedSeconds: engine.playoutStatus()?.bufferedSeconds,
                                            now: Self.now)
            self.adjuster = adjuster
            if !adjusted.isEmpty { engine.push(pcm: Self.littleEndianPCM(adjusted)) }
        } else {
            engine.push(pcm: Self.littleEndianPCM(chunk.samples))
        }
        notePlayout(engine)
    }

    /// One line per 30 s while connected: how far ahead the audio is
    /// queued. Its slow drift is the Kiwi's clock against the Mac's output.
    private func notePlayout(_ engine: AudioPlaybackEngine) {
        guard let status = engine.playoutStatus(),
              let report = monitor.add(bufferedSeconds: status.bufferedSeconds, underruns: status.underruns,
                                       now: Self.now) else { return }
        let text = String(format: "avg=%.1f min=%.1f max=%.1f", report.averageMs, report.minimumMs, report.maximumMs)
        let splices = adjuster?.splices ?? 0
        let discarded = adjuster?.discardedSeconds ?? 0
        let padded = adjuster?.paddedSeconds ?? 0
        logger.debug("playout: buffered ms \(text, privacy: .public) underruns=\(report.underruns) splices=\(splices) discarded=\(discarded, privacy: .public) padded=\(padded, privacy: .public) t=\(Int(report.elapsedSeconds))")
    }

    static var now: TimeInterval { ProcessInfo.processInfo.systemUptime }

    static func littleEndianPCM(_ samples: [Int16]) -> Data {
        var data = Data(count: samples.count * 2)
        data.withUnsafeMutableBytes { raw in
            let out = raw.bindMemory(to: Int16.self)
            for (i, sample) in samples.enumerated() { out[i] = sample.littleEndian }
        }
        return data
    }
}
