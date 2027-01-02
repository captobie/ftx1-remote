#if os(macOS) || os(iOS)
import AudioToolbox
import AVFoundation
#if os(macOS)
import CoreAudio
#endif
import os
import Synchronization

/// The live sidetone for a key interface that has none of its own (HaliKey):
/// an oscillator that stays running, gated by the keyer. The gate is an
/// atomic the audio thread reads, so a key change is heard within one
/// buffer — unlike `CWMonitor`, which plays whole prepared messages.
@MainActor
public final class CWSidetone {
    /// What the audio thread reads.
    private nonisolated final class Gate: Sendable {
        let down = Atomic<Bool>(false)
        let pitchHz = Atomic<Int>(700)
        /// 0…1000.
        let level = Atomic<Int>(250)
    }

    private nonisolated static let rampSeconds = 0.005
    private nonisolated static let bufferFrames: UInt32 = 128

    private let gate = Gate()
    private var engine: AVAudioEngine?
    #if os(macOS)
    private var deviceID: (() -> AudioDeviceID?)?
    #else
    /// This sidetone's share of `SharedAudioSession`, while the engine runs.
    private var holdsSession = false
    #endif
    private var configurationObserver: NSObjectProtocol?
    private let logger: Logger

    #if os(macOS)
    public init(logSubsystem: String, deviceID: (() -> AudioDeviceID?)? = nil) {
        logger = Logger(subsystem: logSubsystem, category: "cw-sidetone")
        self.deviceID = deviceID
    }
    #else
    public init(logSubsystem: String) {
        logger = Logger(subsystem: logSubsystem, category: "cw-sidetone")
    }
    #endif

    /// Key down or up. Any thread.
    public nonisolated func setKey(_ down: Bool) {
        gate.down.store(down, ordering: .relaxed)
    }

    public func setPitch(_ hz: Int) {
        gate.pitchHz.store(hz, ordering: .relaxed)
    }

    /// 0…1.
    public func setLevel(_ level: Double) {
        gate.level.store(Int(min(max(level, 0), 1) * 1000), ordering: .relaxed)
    }

    /// Runs the audio engine while wanted, so a key-down needs no start-up.
    public func setRunning(_ running: Bool) {
        if running {
            if engine?.isRunning != true { start() }
        } else {
            stop()
        }
    }

    private func start() {
        stop()
        #if os(iOS)
        do {
            try SharedAudioSession.acquire()
        } catch {
            logger.error("audio session: \(error.localizedDescription, privacy: .public)")
            return
        }
        holdsSession = true
        // Short buffers, so the tone follows the key closely.
        try? AVAudioSession.sharedInstance().setPreferredIOBufferDuration(0.005)
        #endif
        let engine = AVAudioEngine()
        #if os(macOS)
        if var device = deviceID?(), let audioUnit = engine.outputNode.audioUnit {
            let status = AudioUnitSetProperty(
                audioUnit, kAudioOutputUnitProperty_CurrentDevice, kAudioUnitScope_Global, 0,
                &device, UInt32(MemoryLayout<AudioDeviceID>.size))
            if status != noErr { logger.error("output device: OSStatus \(status, privacy: .public)") }
        }
        if let audioUnit = engine.outputNode.audioUnit {
            var frames = Self.bufferFrames
            AudioUnitSetProperty(audioUnit, kAudioDevicePropertyBufferFrameSize, kAudioUnitScope_Global, 0,
                                 &frames, UInt32(MemoryLayout<UInt32>.size))
        }
        #endif
        // No usable output (e.g. a DarkWake): connecting a 0 Hz format raises.
        let rate = engine.outputNode.outputFormat(forBus: 0).sampleRate
        guard rate > 0, let format = AVAudioFormat(standardFormatWithSampleRate: rate, channels: 1) else {
            logger.error("no audio output for the sidetone")
            return
        }
        let node = Self.makeNode(gate: gate, format: format)
        engine.attach(node)
        engine.connect(node, to: engine.mainMixerNode, format: format)
        do {
            try engine.start()
        } catch {
            logger.error("sidetone start failed: \(error.localizedDescription, privacy: .public)")
            return
        }
        self.engine = engine
        configurationObserver = NotificationCenter.default.addObserver(
            forName: .AVAudioEngineConfigurationChange, object: engine, queue: .main
        ) { [weak self] _ in
            // Only when the change stopped the engine, so a change that
            // our own settings announce can't loop.
            MainActor.assumeIsolated {
                if self?.engine?.isRunning == false { self?.start() }
            }
        }
    }

    private func stop() {
        if let configurationObserver { NotificationCenter.default.removeObserver(configurationObserver) }
        configurationObserver = nil
        engine?.stop()
        engine = nil
        #if os(iOS)
        if holdsSession {
            holdsSession = false
            try? AVAudioSession.sharedInstance().setPreferredIOBufferDuration(0.023)
            SharedAudioSession.release()
        }
        #endif
    }

    /// Outside the main actor: the render block runs on Core Audio's thread.
    private nonisolated static func makeNode(gate: Gate, format: AVAudioFormat) -> AVAudioSourceNode {
        let rate = format.sampleRate
        let step = Float(1 / (rampSeconds * rate))
        var phase = 0.0
        var envelope: Float = 0
        return AVAudioSourceNode(format: format) { isSilence, _, frameCount, buffers in
            let down = gate.down.load(ordering: .relaxed)
            let level = Float(gate.level.load(ordering: .relaxed)) / 1000
            let increment = 2 * Double.pi * Double(gate.pitchHz.load(ordering: .relaxed)) / rate
            let list = UnsafeMutableAudioBufferListPointer(buffers)
            if !down, envelope == 0 {
                for buffer in list { memset(buffer.mData, 0, Int(buffer.mDataByteSize)) }
                isSilence.pointee = true
                return noErr
            }
            for frame in 0..<Int(frameCount) {
                envelope = down ? min(envelope + step, 1) : max(envelope - step, 0)
                // Raised-cosine edges, so elements don't click.
                let shaped = 0.5 - 0.5 * cos(Float.pi * envelope)
                let sample = level * shaped * Float(sin(phase))
                phase += increment
                if phase > 2 * Double.pi { phase -= 2 * Double.pi }
                for buffer in list {
                    buffer.mData?.assumingMemoryBound(to: Float.self)[frame] = sample
                }
            }
            return noErr
        }
    }
}
#endif
