import AVFoundation
import FTX1Core

/// Turns a hub's 8 kHz Int16 receive audio (`AudioStreamFormat`) back into
/// what the rest of the app gets from the radio itself: 44.1 kHz float in
/// `chunkSize` blocks, so the waterfall, decoders and playback don't care
/// where it came from. It can't restore what 8 kHz leaves out (above 4 kHz).
///
/// Work runs on its own queue, not the main actor.
nonisolated final class HubAudioFeed: @unchecked Sendable {
    typealias Sink = @Sendable (_ samples: [Float], _ sampleRate: Double, _ side: FilterSide) -> Void

    private static let outputRate = 44_100.0

    private let queue = DispatchQueue(label: "com.ftx1remote.mac.hub-audio", qos: .userInitiated)
    private let chunkSize: Int
    private let sink: Sink
    // Queue-confined.
    private var channels: [FilterSide: Channel] = [:]

    init(chunkSize: Int, sink: @escaping Sink) {
        self.chunkSize = chunkSize
        self.sink = sink
    }

    func ingest(_ pcm: Data, side: FilterSide) {
        queue.async { [self] in
            guard let channel = channels[side] ?? Channel(outputRate: Self.outputRate) else { return }
            channels[side] = channel
            channel.pending += channel.upsample(pcm)
            while channel.pending.count >= chunkSize {
                sink(Array(channel.pending.prefix(chunkSize)), Self.outputRate, side)
                channel.pending.removeFirst(chunkSize)
            }
        }
    }

    /// One long-lived converter per channel, so its filter state carries
    /// over chunk boundaries.
    private final class Channel {
        var pending: [Float] = []
        private let input: AVAudioFormat
        private let output: AVAudioFormat
        private let converter: AVAudioConverter

        init?(outputRate: Double) {
            guard let input = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: AudioStreamFormat.sampleRate, channels: 1, interleaved: false),
                  let output = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: outputRate, channels: 1, interleaved: false),
                  let converter = AVAudioConverter(from: input, to: output)
            else { return nil }
            self.input = input
            self.output = output
            self.converter = converter
        }

        func upsample(_ pcm: Data) -> [Float] {
            let count = pcm.count / 2
            guard count > 0, let inBuffer = AVAudioPCMBuffer(pcmFormat: input, frameCapacity: AVAudioFrameCount(count)) else { return [] }
            inBuffer.frameLength = AVAudioFrameCount(count)
            pcm.withUnsafeBytes { raw in
                for i in 0..<count {
                    let value = Int16(littleEndian: raw.loadUnaligned(fromByteOffset: i * 2, as: Int16.self))
                    inBuffer.floatChannelData![0][i] = Float(value) / Float(Int16.max)
                }
            }
            let capacity = AVAudioFrameCount((Double(count) * output.sampleRate / input.sampleRate).rounded(.up)) + 16
            guard let outBuffer = AVAudioPCMBuffer(pcmFormat: output, frameCapacity: capacity) else { return [] }
            var supplied = false
            var error: NSError?
            let status = converter.convert(to: outBuffer, error: &error) { _, inputStatus in
                if supplied {
                    inputStatus.pointee = .noDataNow
                    return nil
                }
                supplied = true
                inputStatus.pointee = .haveData
                return inBuffer
            }
            guard status != .error, let data = outBuffer.floatChannelData else { return [] }
            return Array(UnsafeBufferPointer(start: data[0], count: Int(outBuffer.frameLength)))
        }
    }
}
