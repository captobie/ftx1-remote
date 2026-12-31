#if os(iOS)
import AVFoundation
import FTX1Core
import os

/// The iPad's microphone for `FreeDVSender`, at the device's own rate (RADE
/// wants 16 kHz speech, more than the PTT path's 8 kHz). Runs only while
/// transmitting, on `SharedAudioSession`; the engine starts and stops on its
/// own queue, never the main thread (see `TXAudioCapture`).
@MainActor
public final class FreeDVDeviceMicrophone: FreeDVMicrophoneSource {
    /// Samples on the main queue, in order.
    public var onSamples: (@MainActor ([Float], Double) -> Void)?
    /// The engine couldn't start, after `start()` had already returned.
    public var onFailure: (@MainActor (String) -> Void)?
    private let engine: Engine

    struct Failure: LocalizedError {
        let errorDescription: String?
    }

    public init(logSubsystem: String) {
        engine = Engine(logger: Logger(subsystem: logSubsystem, category: "freedv-tx"))
    }

    public func start() throws {
        switch AVAudioApplication.shared.recordPermission {
        case .granted:
            break
        case .undetermined:
            // Asks now; this over can't use it yet.
            Task { _ = await TXAudioCapture.requestPermission() }
            throw Failure(errorDescription: String(localized: "freeDVMic.askedForAccess", bundle: .module))
        default:
            throw Failure(errorDescription: String(localized: "freeDVMic.accessDenied", bundle: .module))
        }
        engine.start(
            samples: { [weak self] samples, rate in self?.onSamples?(samples, rate) },
            failure: { [weak self] message in
                self?.onFailure?(String(localized: "freeDVMic.couldntStart \(message)", bundle: .module))
            })
    }

    public func stop() {
        engine.stop()
    }

    /// Everything touching `AVAudioEngine`, on `queue` only.
    private final class Engine: @unchecked Sendable {
        private let engine = AVAudioEngine()
        private let queue = DispatchQueue(label: "com.ftx1remote.freedv-mic", qos: .userInitiated)
        private let logger: Logger
        private var isRunning = false

        init(logger: Logger) { self.logger = logger }

        func start(samples: @escaping @MainActor @Sendable ([Float], Double) -> Void,
                   failure: @escaping @MainActor @Sendable (String) -> Void) {
            queue.async { [self] in
                guard !isRunning else { return }
                do {
                    try SharedAudioSession.acquire()
                } catch {
                    let message = error.localizedDescription
                    DispatchQueue.main.async { failure(message) }
                    return
                }
                let input = engine.inputNode
                let format = input.outputFormat(forBus: 0)
                var problem = "no input format"
                if format.sampleRate > 0, format.channelCount > 0 {
                    let rate = format.sampleRate
                    input.installTap(onBus: 0, bufferSize: 1024, format: format) { buffer, _ in
                        guard let data = buffer.floatChannelData else { return }
                        let chunk = Array(UnsafeBufferPointer(start: data[0], count: Int(buffer.frameLength)))
                        DispatchQueue.main.async { samples(chunk, rate) }
                    }
                    engine.prepare()
                    do {
                        try engine.start()
                        isRunning = true
                        logger.notice("microphone started at \(rate, privacy: .public) Hz")
                        return
                    } catch {
                        input.removeTap(onBus: 0)
                        problem = error.localizedDescription
                    }
                }
                SharedAudioSession.release()
                let message = problem
                DispatchQueue.main.async { failure(message) }
            }
        }

        func stop() {
            queue.async { [self] in
                guard isRunning else { return }
                engine.inputNode.removeTap(onBus: 0)
                engine.stop()
                isRunning = false
                SharedAudioSession.release()
                logger.notice("microphone stopped")
            }
        }
    }
}
#endif
