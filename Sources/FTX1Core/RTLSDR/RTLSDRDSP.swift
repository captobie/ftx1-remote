import Accelerate
import Foundation

// The receiver for an RTL-SDR's raw IQ (`RTLSDRSession`): what a KiwiSDR
// does on its own board — demodulate one channel and draw the waterfall —
// done here on the Mac. Everything at the IQ rate (1.024 MS/s) goes through
// vDSP, so the Debug build Xcode runs stays cheap; the per-sample Swift loops
// run at the 32 kHz channel rate or below. Not thread-safe: the session uses
// it on its own serial queue only.

/// Windowed-sinc filter design.
enum RTLFilterDesign {
    /// A lowpass with unity gain at DC, Blackman window. `cutoffHz` is the
    /// −6 dB point; the transition is about 5.5 × sampleRate / taps wide.
    static func lowpass(cutoffHz: Double, sampleRate: Double, taps: Int) -> [Float] {
        let count = taps | 1
        let middle = Double(count - 1) / 2
        let fc = cutoffHz / sampleRate
        var h = [Float](repeating: 0, count: count)
        var sum = 0.0
        for n in 0..<count {
            let x = Double(n) - middle
            let sinc = x == 0 ? 2 * fc : sin(2 * .pi * fc * x) / (.pi * x)
            let w = 0.42 - 0.5 * cos(2 * .pi * Double(n) / Double(count - 1))
                + 0.08 * cos(4 * .pi * Double(n) / Double(count - 1))
            let value = sinc * w
            h[n] = Float(value)
            sum += value
        }
        let scale = Float(1 / sum)
        return h.map { $0 * scale }
    }
}

/// A real FIR that keeps every `factor`-th output (1 = plain filtering),
/// carrying its history across blocks.
final class RTLDecimator {
    private(set) var taps: [Float]
    let factor: Int
    private var buffer: [Float]

    init(taps: [Float], factor: Int) {
        self.taps = taps
        self.factor = factor
        buffer = [Float](repeating: 0, count: taps.count - 1)
    }

    /// New taps of the same length keep the history (a passband change
    /// mid-stream); another length restarts it.
    func setTaps(_ newTaps: [Float]) {
        if newTaps.count != taps.count {
            buffer = [Float](repeating: 0, count: newTaps.count - 1)
        }
        taps = newTaps
    }

    func reset() {
        buffer = [Float](repeating: 0, count: taps.count - 1)
    }

    func process(_ input: UnsafeBufferPointer<Float>) -> [Float] {
        buffer.append(contentsOf: input)
        let length = taps.count
        guard buffer.count >= length else { return [] }
        let outputs = (buffer.count - length) / factor + 1
        var out = [Float](repeating: 0, count: outputs)
        buffer.withUnsafeBufferPointer { a in
            taps.withUnsafeBufferPointer { f in
                vDSP_desamp(a.baseAddress!, vDSP_Stride(factor), f.baseAddress!, &out,
                            vDSP_Length(outputs), vDSP_Length(length))
            }
        }
        buffer.removeFirst(outputs * factor)
        return out
    }

    func process(_ input: [Float]) -> [Float] {
        input.withUnsafeBufferPointer { process($0) }
    }
}

/// One channel out of the IQ: mixed to baseband, decimated to 32 kHz,
/// filtered to the passband, demodulated (USB/LSB/CW real part, AM
/// envelope, FM discriminator), AGC'd and decimated to 16 kHz mono Int16.
final class RTLChannelReceiver {
    static let channelRate = 32_000.0
    static let audioRate = 16_000.0

    let inputRate: Double
    /// The tuner's centre; the carrier sits `carrierHz − centreHz` from it.
    var centreHz = 0
    private(set) var tuning = KiwiTuning(dialHz: 0, mode: .usb)

    private var ncoPhase = 0.0
    private let stage1I: RTLDecimator
    private let stage1Q: RTLDecimator
    private let stage2I: RTLDecimator
    private let stage2Q: RTLDecimator
    private let channelI: RTLDecimator
    private let channelQ: RTLDecimator
    private let audio: RTLDecimator
    private var channelShiftPhase = 0.0
    private var unshiftPhase = 0.0
    private var previousI: Float = 0
    private var previousQ: Float = 0
    private var amDC: Float = 0
    private var agcPeak: Float = 0
    private var agcHold = 0
    /// Channel power summed since the S-meter was last read.
    private var powerSum: Double = 0
    private var powerCount = 0

    private static let channelTaps = 255

    init(inputRate: Double) {
        self.inputRate = inputRate
        // 1.024 MHz → 128 kHz: flat to 40 kHz, gone well before 112 kHz
        // (nothing aliases into the ±16 kHz that's kept).
        let s1 = RTLFilterDesign.lowpass(cutoffHz: 50_000, sampleRate: inputRate, taps: 63)
        stage1I = RTLDecimator(taps: s1, factor: 8)
        stage1Q = RTLDecimator(taps: s1, factor: 8)
        // 128 kHz → 32 kHz: flat to ~14 kHz, gone by ~20 kHz.
        let rate2 = inputRate / 8
        let s2 = RTLFilterDesign.lowpass(cutoffHz: 16_000, sampleRate: rate2, taps: 95)
        stage2I = RTLDecimator(taps: s2, factor: 4)
        stage2Q = RTLDecimator(taps: s2, factor: 4)
        let ch = RTLFilterDesign.lowpass(cutoffHz: 1_200, sampleRate: Self.channelRate, taps: Self.channelTaps)
        channelI = RTLDecimator(taps: ch, factor: 1)
        channelQ = RTLDecimator(taps: ch, factor: 1)
        audio = RTLDecimator(taps: RTLFilterDesign.lowpass(cutoffHz: 7_200, sampleRate: Self.channelRate, taps: 63),
                             factor: 2)
    }

    func setTuning(_ new: KiwiTuning) {
        let widthChanged = new.highCut - new.lowCut != tuning.highCut - tuning.lowCut
        let modeChanged = new.mode != tuning.mode
        tuning = new
        if widthChanged || modeChanged {
            let half = Double(min(max(new.highCut - new.lowCut, 60), 28_000)) / 2
            let taps = RTLFilterDesign.lowpass(cutoffHz: half, sampleRate: Self.channelRate, taps: Self.channelTaps)
            channelI.setTaps(taps)
            channelQ.setTaps(taps)
        }
        if modeChanged {
            agcPeak = 0
            amDC = 0
        }
    }

    /// The carrier's offset from the tuner's centre.
    var offsetHz: Int { tuning.carrierHz - centreHz }

    /// A retune of the tuner: filters keep running, the AGC restarts.
    func resetForRetune() {
        agcPeak = 0
        agcHold = 0
    }

    /// Mean channel power since the last call, dB relative to full scale
    /// (nil if no samples went through).
    func takePowerDBFS() -> Double? {
        guard powerCount > 0 else { return nil }
        let mean = powerSum / Double(powerCount)
        powerSum = 0
        powerCount = 0
        return 10 * log10(mean + 1e-20)
    }

    /// One block of IQ (±1 full scale) in; audio at 16 kHz out.
    func process(i: [Float], q: [Float]) -> [Float] {
        let count = i.count
        guard count > 0 else { return [] }
        // Mix the carrier to 0 Hz.
        var phases = [Double](repeating: 0, count: count)
        var start = ncoPhase
        var step = -2 * Double.pi * Double(offsetHz) / inputRate
        vDSP_vrampD(&start, &step, &phases, 1, vDSP_Length(count))
        ncoPhase = remainder(start + step * Double(count), 2 * .pi)
        var sinD = [Double](repeating: 0, count: count)
        var cosD = [Double](repeating: 0, count: count)
        var n32 = Int32(count)
        vvsincos(&sinD, &cosD, phases, &n32)
        var c = [Float](repeating: 0, count: count)
        var s = [Float](repeating: 0, count: count)
        vDSP_vdpsp(cosD, 1, &c, 1, vDSP_Length(count))
        vDSP_vdpsp(sinD, 1, &s, 1, vDSP_Length(count))
        var mixedI = [Float](repeating: 0, count: count)
        var mixedQ = [Float](repeating: 0, count: count)
        // (i + jq)(c + js) = (ic − qs) + j(is + qc)
        vDSP_vmmsb(i, 1, c, 1, q, 1, s, 1, &mixedI, 1, vDSP_Length(count))
        vDSP_vmma(i, 1, s, 1, q, 1, c, 1, &mixedQ, 1, vDSP_Length(count))

        let i2 = stage2I.process(stage1I.process(mixedI))
        let q2 = stage2Q.process(stage1Q.process(mixedQ))
        let n = min(i2.count, q2.count)
        guard n > 0 else { return [] }

        // Centre the passband on 0 Hz, lowpass it, shift it back.
        let centreOffset = Double(tuning.lowCut + tuning.highCut) / 2
        let shift = 2 * Double.pi * centreOffset / Self.channelRate
        var shiftedI = [Float](repeating: 0, count: n)
        var shiftedQ = [Float](repeating: 0, count: n)
        if centreOffset == 0 {
            shiftedI = Array(i2[0..<n])
            shiftedQ = Array(q2[0..<n])
        } else {
            var phase = channelShiftPhase
            for k in 0..<n {
                let cs = Float(cos(phase)), sn = Float(sin(phase))
                shiftedI[k] = i2[k] * cs + q2[k] * sn
                shiftedQ[k] = q2[k] * cs - i2[k] * sn   // × e^(−j·phase)
                phase += shift
            }
            channelShiftPhase = remainder(phase, 2 * .pi)
        }
        let fi = channelI.process(shiftedI)
        let fq = channelQ.process(shiftedQ)
        let m = min(fi.count, fq.count)
        guard m > 0 else { return [] }

        var power: Float = 0
        var energy = [Float](repeating: 0, count: m)
        vDSP_vmma(fi, 1, fi, 1, fq, 1, fq, 1, &energy, 1, vDSP_Length(m))
        vDSP_meanv(energy, 1, &power, vDSP_Length(m))
        powerSum += Double(power) * Double(m)
        powerCount += m

        var demodulated = [Float](repeating: 0, count: m)
        switch tuning.mode {
        case .usb, .lsb, .cw:
            var phase = unshiftPhase
            for k in 0..<m {
                // Real part of the passband moved back to its audio place.
                demodulated[k] = fi[k] * Float(cos(phase)) - fq[k] * Float(sin(phase))
                phase += shift
            }
            unshiftPhase = remainder(phase, 2 * .pi)
        case .am:
            for k in 0..<m {
                let envelope = (fi[k] * fi[k] + fq[k] * fq[k]).squareRoot()
                amDC += (envelope - amDC) * 0.0005
                demodulated[k] = envelope - amDC
            }
        case .fm:
            // 1.0 at 5 kHz deviation.
            let scale = Float(Self.channelRate / (2 * .pi * 5_000))
            for k in 0..<m {
                let re = fi[k] * previousI + fq[k] * previousQ
                let im = fq[k] * previousI - fi[k] * previousQ
                demodulated[k] = atan2f(im, re) * scale * 0.5
                previousI = fi[k]
                previousQ = fq[k]
            }
        }

        var out = audio.process(demodulated)
        if tuning.mode != .fm { applyAGC(&out) }
        return out
    }

    /// Peak-following AGC at 16 kHz: fast attack, 0.3 s hang, slow decay,
    /// at most 70 dB of gain.
    private func applyAGC(_ samples: inout [Float]) {
        let target: Float = 0.35
        let maxGain: Float = 3_000
        let hangSamples = Int(Self.audioRate * 0.3)
        let decay: Float = 0.9997
        for k in samples.indices {
            let level = abs(samples[k])
            if level > agcPeak {
                agcPeak = level
                agcHold = hangSamples
            } else if agcHold > 0 {
                agcHold -= 1
            } else {
                agcPeak *= decay
            }
            let gain = min(target / max(agcPeak, 1e-9), maxGain)
            samples[k] *= gain
        }
    }
}

/// The waterfall's rows from the IQ: Hann-windowed FFTs of `fftSize`
/// points, power averaged over each row's span of samples, then the
/// `columns` bins the view shows, as dB relative to a full-scale tone.
final class RTLSpectrum {
    let columns: Int
    private(set) var fftSize = 0
    private var setup: vDSP_DFT_Setup?
    private var window: [Float] = []
    private var fillI: [Float] = []
    private var fillQ: [Float] = []
    private var filled = 0
    private var accumulator: [Float] = []
    private var frames = 0
    private var samplesInRow = 0
    /// Samples to skip after a retune (still in flight from the old centre).
    private var settle = 0

    init(columns: Int = 1024) {
        self.columns = columns
    }

    deinit {
        if let setup { vDSP_DFT_DestroySetup(setup) }
    }

    func configure(fftSize size: Int) {
        guard size != fftSize else { return }
        if let setup { vDSP_DFT_DestroySetup(setup) }
        fftSize = size
        setup = vDSP_DFT_zop_CreateSetup(nil, vDSP_Length(size), .FORWARD)
        window = [Float](repeating: 0, count: size)
        vDSP_hann_window(&window, vDSP_Length(size), Int32(vDSP_HANN_DENORM))
        fillI = [Float](repeating: 0, count: size)
        fillQ = [Float](repeating: 0, count: size)
        accumulator = [Float](repeating: 0, count: size)
        restart(settleSamples: 0)
    }

    func restart(settleSamples: Int) {
        filled = 0
        frames = 0
        samplesInRow = 0
        settle = settleSamples
        if !accumulator.isEmpty {
            vDSP_vclr(&accumulator, 1, vDSP_Length(accumulator.count))
        }
    }

    /// Adds a block; returns the averaged, DC-centred power spectrum
    /// (index 0 = −rate/2) whenever a row's worth of samples has gone in.
    func process(i: [Float], q: [Float], rowSamples: Int) -> [Float]? {
        guard let setup, fftSize > 0 else { return nil }
        var offset = 0
        let count = i.count
        if settle > 0 {
            let skip = min(settle, count)
            settle -= skip
            offset = skip
        }
        var row: [Float]?
        while offset < count {
            let take = min(fftSize - filled, count - offset)
            fillI.withUnsafeMutableBufferPointer { dst in
                i.withUnsafeBufferPointer { src in
                    (dst.baseAddress! + filled).update(from: src.baseAddress! + offset, count: take)
                }
            }
            fillQ.withUnsafeMutableBufferPointer { dst in
                q.withUnsafeBufferPointer { src in
                    (dst.baseAddress! + filled).update(from: src.baseAddress! + offset, count: take)
                }
            }
            filled += take
            offset += take
            samplesInRow += take
            if filled == fftSize {
                transformAndAccumulate(setup)
                filled = 0
            }
            if samplesInRow >= rowSamples, frames > 0 {
                row = takeRow()
            }
        }
        return row
    }

    private func transformAndAccumulate(_ setup: vDSP_DFT_Setup) {
        let n = vDSP_Length(fftSize)
        var wi = [Float](repeating: 0, count: fftSize)
        var wq = [Float](repeating: 0, count: fftSize)
        vDSP_vmul(fillI, 1, window, 1, &wi, 1, n)
        vDSP_vmul(fillQ, 1, window, 1, &wq, 1, n)
        var oi = [Float](repeating: 0, count: fftSize)
        var oq = [Float](repeating: 0, count: fftSize)
        vDSP_DFT_Execute(setup, wi, wq, &oi, &oq)
        var power = [Float](repeating: 0, count: fftSize)
        vDSP_vmma(oi, 1, oi, 1, oq, 1, oq, 1, &power, 1, n)
        vDSP_vadd(accumulator, 1, power, 1, &accumulator, 1, n)
        frames += 1
    }

    private func takeRow() -> [Float] {
        let n = fftSize
        // Average, normalised so a full-scale tone reads 0 dB (a Hann
        // window's coherent gain is n/2).
        var scale = Float(1) / (Float(frames) * Float(n / 2) * Float(n / 2))
        var averaged = [Float](repeating: 0, count: n)
        vDSP_vsmul(accumulator, 1, &scale, &averaged, 1, vDSP_Length(n))
        // fftshift: index 0 = −rate/2.
        var shifted = Array(averaged[(n / 2)...]) + Array(averaged[..<(n / 2)])
        // The tuner's DC spike: the neighbours' mean.
        let dc = n / 2
        if n >= 4 {
            shifted[dc] = (shifted[dc - 2] + shifted[dc + 2]) / 2
            shifted[dc - 1] = (shifted[dc - 2] + shifted[dc]) / 2
            shifted[dc + 1] = (shifted[dc] + shifted[dc + 2]) / 2
        }
        vDSP_vclr(&accumulator, 1, vDSP_Length(n))
        frames = 0
        samplesInRow = 0
        return shifted
    }

    /// `columns` bytes from `firstBin` of a shifted spectrum: dB + 255,
    /// clamped (so the waterfall's calibration 0 reads dBFS).
    static func bytes(from spectrum: [Float], firstBin: Int, columns: Int) -> Data {
        var slice = [Float](repeating: 1e-20, count: columns)
        for k in 0..<columns {
            let index = firstBin + k
            if index >= 0, index < spectrum.count { slice[k] = max(spectrum[index], 1e-20) }
        }
        var reference: Float = 1
        var db = [Float](repeating: 0, count: columns)
        vDSP_vdbcon(slice, 1, &reference, &db, 1, vDSP_Length(columns), 0)
        var bytes = Data(count: columns)
        bytes.withUnsafeMutableBytes { raw in
            let out = raw.bindMemory(to: UInt8.self)
            for k in 0..<columns {
                out[k] = UInt8(min(max(db[k] + 255, 0), 255))
            }
        }
        return bytes
    }
}
