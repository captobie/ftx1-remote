import AVFoundation
import Foundation
import os

#if os(macOS)
import AudioToolbox
import CoreAudio
#endif

/// Plays the Mac's relayed radio audio (see `AudioStreamFormat`/
/// `RigWebSocketClient.onAudioData`) with a user-adjustable volume and a
/// client-side "virtual" noise-gate squelch (`SquelchGate`) — entirely
/// independent of the rig's own hardware squelch. Lives in `FTX1Core`
/// rather than a single app target even though only the iPad wires up UI
/// for it today — same precedent as `RigWebSocketClient` sitting unused by
/// the Mac target: this plumbing is generic to "any WebSocket client," not
/// iPad-specific.
///
/// Compiles into the Mac target too via the shared package — `AVAudioSession`
/// doesn't exist there, hence the `#if os(iOS)` guards below.
public final class AudioPlaybackEngine {
    private let engine = AVAudioEngine()
    private let player = AVAudioPlayerNode()
    /// Exists purely as a gate: its `outputVolume` is snapped to 0/1 by
    /// `squelchGate`'s open/closed state, chained ahead of the engine's main
    /// mixer. The user's volume is handled separately via `player.volume` —
    /// no need for a second gain stage here.
    private let gateMixer = AVAudioMixerNode()

    private var squelchGate: SquelchGate
    private var converter: AVAudioConverter?
    private var playbackFormat: AVAudioFormat?
    private var isRunning = false
    #if os(iOS)
    /// This player's share of `SharedAudioSession`, released on `stop()`.
    private var holdsSession = false
    #endif
    /// Throttles the "push while not running" diagnostic below to once per
    /// not-running streak, rather than once per ~50ms audio chunk.
    private var hasLoggedPushWhileNotRunning = false

    /// Chunks accumulated before the very first `scheduleBuffer` call —
    /// absorbs ordinary network jitter so a real first-packet timing hiccup
    /// doesn't immediately stutter. A fixed warm-up, not a full adaptive
    /// jitter buffer: once primed, every later chunk is scheduled as it
    /// arrives.
    private var prebuffer: [AVAudioPCMBuffer] = []
    private var hasPrimed = false
    private let prebufferTargetSeconds: Double
    /// For audio that arrives in bursts (a hub over a slow network): after
    /// running dry, hold playback until the reserve is full again, and gate
    /// each buffer itself so the squelch stays in step with what's heard.
    private let rebuffersAfterUnderrun: Bool

    /// Where the last scheduled buffer ends on the player's timeline, and
    /// how often a buffer arrived with nothing left queued. Bookkeeping
    /// only (`playoutStatus`): it doesn't affect what's played.
    private var scheduledEndFrame: AVAudioFramePosition?
    private var underrunCount = 0

    private let outputGainLock = NSLock()
    private var _outputGain: Float = 1

    #if os(macOS)
    /// Resolved to a live `AudioDeviceID` by the caller (`HubService`, via
    /// `AudioOutputDeviceLister`) and applied in `start()` — Mac-only, since
    /// picking among named Core Audio output devices isn't a concept on iOS.
    /// Must be set before `start()` to take effect: like
    /// `AudioCaptureEngine.startEngine(deviceUID:)`'s input-side selection,
    /// `kAudioOutputUnitProperty_CurrentDevice` needs to land before the
    /// underlying audio unit is initialized, or it's silently ignored and
    /// playback stays on the system default device.
    private var outputDeviceID: AudioDeviceID?
    #endif

    public var volume: Float {
        get { player.volume }
        set { player.volume = newValue }
    }

    /// Linear gain applied to decoded Float32 audio before scheduling on
    /// `player` (with soft-knee peak limiting above 0.7 so peaks never
    /// hard-clip past `[-1, 1]`). Defaults to `1` (unity) so pass-through
    /// players (TX, SDR, FreeDV) are unaffected unless configured. Applied
    /// after `SquelchGate.rms` so squelch calibration stays untouched.
    public var outputGain: Float {
        get {
            outputGainLock.lock()
            defer { outputGainLock.unlock() }
            return _outputGain
        }
        set {
            let clamped = max(0, newValue)
            outputGainLock.lock()
            _outputGain = clamped
            outputGainLock.unlock()
        }
    }

    public var squelchThreshold: Float {
        get { squelchGate.threshold }
        set { squelchGate.threshold = newValue }
    }

    /// Seconds the squelch stays open after the last quieting dip — see
    /// `SquelchGate.releaseDuration`.
    public var squelchHangTime: TimeInterval {
        get { squelchGate.releaseDuration }
        set { squelchGate.releaseDuration = newValue }
    }

    /// false for a pass-through player (the Mac's transmit audio sink),
    /// which must never gate the operator's voice.
    private let squelchEnabled: Bool
    /// The rate of the Int16 PCM `push(pcm:)` takes: the relay's 8 kHz
    /// by default; the Mac's Local SDR window passes the KiwiSDR's own
    /// reported rate (~11998.9 Hz), so the converter resamples from that.
    private let inputSampleRate: Double

    public init(squelchEnabled: Bool = true, inputSampleRate: Double = AudioStreamFormat.sampleRate,
                prebufferSeconds: Double = 0.12, rebuffersAfterUnderrun: Bool = false) {
        self.squelchEnabled = squelchEnabled
        self.prebufferTargetSeconds = prebufferSeconds
        self.rebuffersAfterUnderrun = rebuffersAfterUnderrun
        self.inputSampleRate = inputSampleRate
        squelchGate = SquelchGate(threshold: Float(AudioPlaybackSettings.squelchThreshold))
        squelchGate.releaseDuration = AudioPlaybackSettings.squelchHangTime
        player.volume = squelchEnabled ? Float(AudioPlaybackSettings.volume) : 1
    }

    #if os(macOS)
    /// `nil` means "system default output device". Call before `start()` —
    /// see `outputDeviceID`'s doc comment for why a call after `start()`
    /// doesn't reliably take effect.
    public func setOutputDevice(_ deviceID: AudioDeviceID?) {
        outputDeviceID = deviceID
    }
    #endif

    /// Idempotent — safe to call when already running. Builds the node
    /// graph against whatever format the engine's output actually wants
    /// right now (queried fresh each call, since the hardware output
    /// device/rate can differ between sessions) and passes that same
    /// explicit format to every `connect()` call in the chain. Relying on
    /// implicit format negotiation between an 8kHz mono wire buffer and
    /// whatever the main mixer happens to be running at is the likely
    /// source of audible clicks or an outright crash.
    public func start() {
        guard !isRunning else { return }

        #if os(iOS)
        // Shared with the other player and the transmit microphone (see
        // `SharedAudioSession`), so starting or stopping one doesn't
        // reconfigure the session under the others.
        do {
            try SharedAudioSession.acquire()
            holdsSession = true
        } catch {
            // Playback can still work without an explicit category on some
            // configurations — not worth failing start() over.
            Self.logger.error("audio session: \(String(describing: error), privacy: .public)")
        }
        #endif

        let hardwareFormat = engine.outputNode.inputFormat(forBus: 0)
        // With no output device (seen in a lid-closed DarkWake, when a
        // reconnect started playback) this reads 0 Hz / 0 channels, and
        // `connect` with it raises an Objective-C exception. AppKit
        // swallowed it, but it left the main thread's Swift executor
        // tracking pointing at a dead stack frame, so the next hover
        // crashed the app (2026-10-28). Stay stopped; the next `start()`
        // (reconnect or `HubService`'s wake restart) tries again.
        guard hardwareFormat.sampleRate > 0, hardwareFormat.channelCount > 0 else {
            Self.logger.error("start: no usable output format (sampleRate=\(hardwareFormat.sampleRate, privacy: .public) channels=\(hardwareFormat.channelCount, privacy: .public)) — not starting")
            releaseSessionIfHeld()
            return
        }
        let format = AVAudioFormat(
            commonFormat: .pcmFormatFloat32,
            sampleRate: hardwareFormat.sampleRate,
            channels: 1,
            interleaved: false
        ) ?? hardwareFormat
        playbackFormat = format

        engine.attach(player)
        engine.attach(gateMixer)
        engine.connect(player, to: gateMixer, format: format)
        engine.connect(gateMixer, to: engine.mainMixerNode, format: format)

        guard let wireFormat = AVAudioFormat(
            commonFormat: .pcmFormatInt16,
            sampleRate: inputSampleRate,
            channels: 1,
            interleaved: true
        ), let newConverter = AVAudioConverter(from: wireFormat, to: format) else {
            releaseSessionIfHeld()
            return
        }
        converter = newConverter

        prebuffer.removeAll()
        hasPrimed = false
        scheduledEndFrame = nil
        underrunCount = 0
        gateMixer.outputVolume = rebuffersAfterUnderrun ? 1 : 0

        #if os(macOS)
        if let outputDeviceID, let audioUnit = engine.outputNode.audioUnit {
            var mutableDeviceID = outputDeviceID
            let status = AudioUnitSetProperty(
                audioUnit,
                kAudioOutputUnitProperty_CurrentDevice,
                kAudioUnitScope_Global,
                0,
                &mutableDeviceID,
                UInt32(MemoryLayout<AudioDeviceID>.size)
            )
            if status != noErr {
                Self.logger.error("setOutputDevice failed: OSStatus \(status, privacy: .public)")
            }
        }
        #endif

        do {
            try engine.start()
            player.play()
            isRunning = true
            Self.logger.notice("started, playbackFormat sampleRate=\(format.sampleRate, privacy: .public)")
        } catch {
            // This used to fail completely silently — no log, no error
            // surfaced to the caller — which made "isRunning stays false,
            // every later push(pcm:) silently no-ops" indistinguishable
            // from "actually playing, just squelched" from the outside.
            Self.logger.error("engine.start() failed: \(String(describing: error), privacy: .public)")
            engine.disconnectNodeInput(player)
            engine.disconnectNodeInput(gateMixer)
            releaseSessionIfHeld()
        }
    }

    private func releaseSessionIfHeld() {
        #if os(iOS)
        if holdsSession {
            holdsSession = false
            SharedAudioSession.release()
        }
        #endif
    }

    private static let logger = Logger(subsystem: "com.ftx1remote", category: "audio-playback")

    /// Fully tears the engine down rather than just pausing the player —
    /// leaving it running across a disconnect risks double-scheduling
    /// buffers (and hearing the previous session's tail) on the next
    /// `start()`.
    public func stop() {
        guard isRunning else { return }
        player.stop()
        engine.stop()
        engine.disconnectNodeInput(player)
        engine.disconnectNodeInput(gateMixer)
        converter = nil
        playbackFormat = nil
        prebuffer.removeAll()
        hasPrimed = false
        isRunning = false

        releaseSessionIfHeld()
    }

    /// One chunk of raw Int16 mono PCM at `inputSampleRate`, as
    /// delivered by `RigWebSocketClient.onAudioData` (tag byte already
    /// stripped). Converts to the engine's playback format, updates the
    /// squelch gate from this chunk's RMS level, and schedules it — after a
    /// small warm-up window is buffered on the very first chunks.
    public func push(pcm: Data) {
        guard isRunning, let converter, let playbackFormat else {
            if !hasLoggedPushWhileNotRunning {
                hasLoggedPushWhileNotRunning = true
                Self.logger.error("push(pcm:) called while not running (isRunning=\(self.isRunning, privacy: .public)) — every push silently no-ops until start() succeeds")
            }
            return
        }
        hasLoggedPushWhileNotRunning = false
        guard let buffer = convert(pcm: pcm, converter: converter, format: playbackFormat) else {
            Self.logger.error("convert(pcm:) failed for a \(pcm.count, privacy: .public)-byte chunk")
            return
        }

        let rms = SquelchGate.rms(ofInt16Bytes: pcm)
        let isOpen = squelchEnabled ? squelchGate.update(rms: rms) : true
        if !rebuffersAfterUnderrun {
            gateMixer.outputVolume = isOpen ? 1 : 0
        } else if !isOpen, let channelData = buffer.floatChannelData {
            for ch in 0..<Int(buffer.format.channelCount) {
                channelData[ch].update(repeating: 0, count: Int(buffer.frameLength))
            }
        }

        let gain = outputGain
        if gain != 1, let channelData = buffer.floatChannelData {
            let frameCount = Int(buffer.frameLength)
            for ch in 0..<Int(buffer.format.channelCount) {
                Self.applyGain(gain, to: channelData[ch], count: frameCount)
            }
        }

        pushLogCounter += 1
        if pushLogCounter % 40 == 0 {
            // Roughly every ~2s at typical chunk sizes — confirms buffers
            // are actually being scheduled, and whether the squelch gate
            // (which can silence output even while everything else is
            // working correctly) is open or closed, without logging every
            // single chunk.
            Self.logger.notice("push: rms=\(rms, privacy: .public) threshold=\(self.squelchGate.threshold, privacy: .public) gateOpen=\(isOpen, privacy: .public) volume=\(self.player.volume, privacy: .public) outputGain=\(gain, privacy: .public) engineRunning=\(self.engine.isRunning, privacy: .public)")
        }

        if rebuffersAfterUnderrun, hasPrimed, let end = scheduledEndFrame,
           let now = currentPlayerFrame(), end <= now {
            underrunCount += 1
            scheduledEndFrame = nil
            hasPrimed = false
            Self.logger.notice("ran dry (\(self.underrunCount, privacy: .public) so far) — refilling")
        }

        guard hasPrimed else {
            prebuffer.append(buffer)
            let bufferedSeconds = prebuffer.reduce(0.0) { $0 + Double($1.frameLength) / playbackFormat.sampleRate }
            guard bufferedSeconds >= prebufferTargetSeconds else { return }
            for buffered in prebuffer {
                noteScheduled(buffered)
                player.scheduleBuffer(buffered)
            }
            prebuffer.removeAll()
            hasPrimed = true
            return
        }

        noteScheduled(buffer)
        player.scheduleBuffer(buffer)
    }

    private var pushLogCounter = 0

    /// How much audio is queued ahead of the output right now, and how
    /// often the queue has run dry. nil until playback has started.
    public func playoutStatus() -> (bufferedSeconds: Double, underruns: Int)? {
        guard let end = scheduledEndFrame, let now = currentPlayerFrame(), let rate = playbackFormat?.sampleRate else {
            return nil
        }
        return (Double(max(end - now, 0)) / rate, underrunCount)
    }

    private func currentPlayerFrame() -> AVAudioFramePosition? {
        guard let nodeTime = player.lastRenderTime, nodeTime.isSampleTimeValid,
              let playerTime = player.playerTime(forNodeTime: nodeTime) else { return nil }
        return playerTime.sampleTime
    }

    private func noteScheduled(_ buffer: AVAudioPCMBuffer) {
        guard let now = currentPlayerFrame() else { return }
        let frames = AVAudioFramePosition(buffer.frameLength)
        if let end = scheduledEndFrame, end > now {
            scheduledEndFrame = end + frames
        } else {
            if scheduledEndFrame != nil { underrunCount += 1 }
            scheduledEndFrame = now + frames
        }
    }

    /// Scales Float32 samples by `gain` with a C1-continuous soft-knee limiter
    /// above `0.7` (-3.1 dBFS) so boosted peaks smoothly asymptote toward `±1`
    /// instead of hard-clipping.
    static func applyGain(_ gain: Float, to samples: UnsafeMutablePointer<Float>, count: Int) {
        guard gain != 1, count > 0 else { return }
        let knee: Float = 0.7
        let headroom: Float = 1.0 - knee
        for i in 0..<count {
            let x = samples[i] * gain
            let absX = abs(x)
            if absX <= knee {
                samples[i] = x
            } else if absX > knee {
                let compressed = knee + headroom * tanhf((absX - knee) / headroom)
                samples[i] = x >= 0 ? compressed : -compressed
            } else {
                samples[i] = 0
            }
        }
    }

    private func convert(pcm: Data, converter: AVAudioConverter, format: AVAudioFormat) -> AVAudioPCMBuffer? {
        let frameCount = pcm.count / MemoryLayout<Int16>.size
        guard frameCount > 0,
              let inputBuffer = AVAudioPCMBuffer(pcmFormat: converter.inputFormat, frameCapacity: AVAudioFrameCount(frameCount))
        else { return nil }
        inputBuffer.frameLength = AVAudioFrameCount(frameCount)
        pcm.withUnsafeBytes { raw in
            guard let src = raw.bindMemory(to: Int16.self).baseAddress else { return }
            inputBuffer.int16ChannelData?[0].update(from: src, count: frameCount)
        }

        // Generous headroom over the naive ratio — the converter can emit a
        // few extra frames around a resample boundary; undersizing the
        // output buffer truncates audio rather than erroring.
        let estimatedOutputFrames = Int(Double(frameCount) * format.sampleRate / inputSampleRate) + 16
        guard let outputBuffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: AVAudioFrameCount(estimatedOutputFrames)) else { return nil }

        // One-shot conversion: hand the converter the whole input buffer
        // exactly once, then tell it there's nothing more this call.
        var suppliedInput = false
        var conversionError: NSError?
        let status = converter.convert(to: outputBuffer, error: &conversionError) { _, inputStatus in
            if suppliedInput {
                inputStatus.pointee = .noDataNow
                return nil
            }
            suppliedInput = true
            inputStatus.pointee = .haveData
            return inputBuffer
        }
        guard status != .error, conversionError == nil, outputBuffer.frameLength > 0 else { return nil }
        return outputBuffer
    }
}
