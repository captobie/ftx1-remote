import Accelerate
import XCTest
@testable import FTX1Core

final class RTLSDRDSPTests: XCTestCase {
    private let rate = Double(RTLSDRSession.sampleRate)

    /// IQ for a carrier at `offsetHz` from the centre, optionally FM/AM
    /// modulated by a tone, plus a little noise.
    private func iq(seconds: Double, offsetHz: Double, amplitude: Float = 0.3,
                    fmDeviationHz: Double = 0, amDepth: Double = 0, toneHz: Double = 1_000,
                    noise: Float = 0.001) -> (i: [Float], q: [Float]) {
        let count = Int(seconds * rate)
        var i = [Float](repeating: 0, count: count)
        var q = [Float](repeating: 0, count: count)
        var phase = 0.0
        var generator = SystemRandomNumberGenerator()
        for n in 0..<count {
            let t = Double(n) / rate
            let instantaneous = offsetHz + fmDeviationHz * sin(2 * .pi * toneHz * t)
            phase += 2 * .pi * instantaneous / rate
            let envelope = 1 + amDepth * sin(2 * .pi * toneHz * t)
            let a = Double(amplitude) * envelope
            i[n] = Float(a * cos(phase)) + Float.random(in: -noise...noise, using: &generator)
            q[n] = Float(a * sin(phase)) + Float.random(in: -noise...noise, using: &generator)
        }
        return (i, q)
    }

    /// Feeds IQ in 8192-sample blocks, as the session does.
    private func run(_ receiver: RTLChannelReceiver, _ signal: (i: [Float], q: [Float])) -> [Float] {
        var out: [Float] = []
        var start = 0
        while start < signal.i.count {
            let end = min(start + 8_192, signal.i.count)
            out += receiver.process(i: Array(signal.i[start..<end]), q: Array(signal.q[start..<end]))
            start = end
        }
        return out
    }

    /// The strongest frequency in `samples` (16 kHz), by a 4096-point DFT.
    private func dominantHz(_ samples: [Float]) -> Double {
        let n = 4_096
        let tail = Array(samples.suffix(n))
        var best = 0.0, bestPower = 0.0
        for bin in 4..<(n / 2) {
            var re = 0.0, im = 0.0
            for k in stride(from: 0, to: n, by: 1) {
                let angle = 2 * Double.pi * Double(bin) * Double(k) / Double(n)
                re += Double(tail[k]) * cos(angle)
                im -= Double(tail[k]) * sin(angle)
            }
            let power = re * re + im * im
            if power > bestPower { bestPower = power; best = Double(bin) }
        }
        return best * RTLChannelReceiver.audioRate / Double(n)
    }

    private func rms(_ samples: [Float]) -> Float {
        var value: Float = 0
        vDSP_rmsqv(samples, 1, &value, vDSP_Length(samples.count))
        return value
    }

    func testUSBGivesTheToneAboveTheCarrier() {
        let receiver = RTLChannelReceiver(inputRate: rate)
        receiver.centreHz = 145_000_000
        // Carrier 200 kHz above the centre; a signal 1.2 kHz above that.
        receiver.setTuning(KiwiTuning(dialHz: 145_200_000, mode: .usb))
        let audio = run(receiver, iq(seconds: 0.6, offsetHz: 201_200))
        XCTAssertEqual(audio.count, Int(0.6 * RTLChannelReceiver.audioRate), accuracy: 400)
        XCTAssertEqual(dominantHz(audio), 1_200, accuracy: 10)
        XCTAssertGreaterThan(rms(audio.suffix(4_000)), 0.1)
    }

    func testUSBRejectsTheOtherSideband() {
        let receiver = RTLChannelReceiver(inputRate: rate)
        receiver.centreHz = 145_000_000
        receiver.setTuning(KiwiTuning(dialHz: 145_200_000, mode: .usb))
        // 1.2 kHz *below* the carrier: outside USB's passband. With the
        // AGC pulling the noise up, compare the channel power instead.
        _ = run(receiver, iq(seconds: 0.4, offsetHz: 198_800))
        let below = receiver.takePowerDBFS()!
        _ = run(receiver, iq(seconds: 0.4, offsetHz: 201_200))
        let above = receiver.takePowerDBFS()!
        XCTAssertGreaterThan(above - below, 40)
    }

    func testLSBGivesTheToneBelowTheCarrier() {
        let receiver = RTLChannelReceiver(inputRate: rate)
        receiver.centreHz = 7_100_000 + 300_000
        receiver.setTuning(KiwiTuning(dialHz: 7_100_000, mode: .lsb))
        let audio = run(receiver, iq(seconds: 0.6, offsetHz: -300_000 - 800))
        XCTAssertEqual(dominantHz(audio), 800, accuracy: 10)
    }

    func testFMRecoversTheModulatingTone() {
        let onCarrier = RTLChannelReceiver(inputRate: rate)
        onCarrier.centreHz = 146_000_000
        onCarrier.setTuning(KiwiTuning(dialHz: 146_040_000, mode: .fm))
        let fm = run(onCarrier, iq(seconds: 0.6, offsetHz: 40_000, fmDeviationHz: 3_000, toneHz: 1_000))
        XCTAssertEqual(dominantHz(fm), 1_000, accuracy: 10)
        // 3 kHz of 5 kHz full deviation, ×0.5 headroom → peak ~0.3.
        XCTAssertEqual(rms(Array(fm.suffix(4_000))), Float(0.3 / 2.squareRoot()), accuracy: 0.05)
    }

    func testAMRecoversTheModulatingTone() {
        let receiver = RTLChannelReceiver(inputRate: rate)
        receiver.centreHz = 120_000_000
        receiver.setTuning(KiwiTuning(dialHz: 120_100_000, mode: .am))
        let audio = run(receiver, iq(seconds: 1.0, offsetHz: 100_000, amDepth: 0.6, toneHz: 700))
        XCTAssertEqual(dominantHz(audio), 700, accuracy: 10)
    }

    func testWFMRecoversTheModulatingTone() {
        let receiver = RTLChannelReceiver(inputRate: rate)
        receiver.centreHz = 100_000_000
        receiver.setTuning(KiwiTuning(dialHz: 100_200_000, mode: .wfm, lowCut: -100_000, highCut: 100_000))
        let audio = run(receiver, iq(seconds: 0.6, offsetHz: 200_000, fmDeviationHz: 50_000, toneHz: 1_000))
        XCTAssertEqual(audio.count, Int(0.6 * RTLChannelReceiver.audioRate), accuracy: 400)
        XCTAssertEqual(dominantHz(audio), 1_000, accuracy: 10)
        // 50 of 75 kHz, ×0.5, less ~1 dB of de-emphasis at 1 kHz.
        XCTAssertEqual(rms(Array(audio.suffix(4_000))), Float(0.33 * 0.89 / 2.squareRoot()), accuracy: 0.05)
    }

    func testFMSquelchShutsOnNoiseAndOpensOnACarrier() {
        for mode in [KiwiSDRMode.fm, .wfm] {
            let receiver = RTLChannelReceiver(inputRate: rate)
            receiver.centreHz = 146_000_000
            receiver.setTuning(KiwiTuning(dialHz: 146_040_000, mode: mode,
                                          lowCut: mode.defaultPassband.low, highCut: mode.defaultPassband.high))
            receiver.squelch = 0.5
            let noise = run(receiver, iq(seconds: 0.5, offsetHz: 40_000, amplitude: 0, noise: 0.05))
            XCTAssertFalse(receiver.squelchOpen, "\(mode)")
            XCTAssertEqual(rms(Array(noise.suffix(4_000))), 0, "\(mode)")
            let signal = run(receiver, iq(seconds: 0.5, offsetHz: 40_000, amplitude: 0.3,
                                          fmDeviationHz: 3_000, noise: 0.05))
            XCTAssertTrue(receiver.squelchOpen, "\(mode)")
            XCTAssertGreaterThan(rms(Array(signal.suffix(4_000))), 0.01, "\(mode)")
            // Off passes noise.
            receiver.squelch = 0
            let open = run(receiver, iq(seconds: 0.3, offsetHz: 40_000, amplitude: 0, noise: 0.05))
            XCTAssertGreaterThan(rms(Array(open.suffix(4_000))), 0.01, "\(mode)")
        }
    }

    func testFollowSideAutoPicksTheReceiverInRange() {
        var state = RigState()
        state.frequencyHz = 14_074_000
        state.secondaryFrequencyHz = 146_520_000
        let rtl = 24_000_000...1_766_000_000
        let kiwi = 0...30_000_000
        XCTAssertEqual(SDRFollowSide.auto.resolved(for: state, range: rtl), .sub)
        XCTAssertEqual(SDRFollowSide.auto.resolved(for: state, range: kiwi), .main)
        XCTAssertEqual(SDRFollowSide.main.resolved(for: state, range: rtl), .main)
        XCTAssertEqual(SDRFollowSide.sub.resolved(for: state, range: kiwi), .sub)
        // Both in range: MAIN.
        state.frequencyHz = 145_000_000
        XCTAssertEqual(SDRFollowSide.auto.resolved(for: state, range: rtl), .main)
        // SUB not receiving: Auto falls back to MAIN, SUB gives nothing.
        state.frequencyHz = 14_074_000
        state.singleReceive = true
        XCTAssertEqual(SDRFollowSide.auto.resolved(for: state, range: rtl), .main)
        XCTAssertNil(SDRFollowSide.sub.resolved(for: state, range: rtl))
        state.singleReceive = false
        state.splitEnabled = true
        XCTAssertNil(SDRFollowSide.sub.resolved(for: state, range: rtl))
    }

    func testSpectrumPeakLandsOnTheSignalsBin() {
        let spectrum = RTLSpectrum()
        spectrum.configure(fftSize: 1_024)
        let signal = iq(seconds: 0.1, offsetHz: 100_000)
        guard let row = spectrum.process(i: signal.i, q: signal.q, rowSamples: 65_536) else {
            return XCTFail("no row")
        }
        XCTAssertEqual(row.count, 1_024)
        let peak = row.indices.max { row[$0] < row[$1] }!
        // Bin 1 kHz wide, index 0 = −512 kHz: +100 kHz is bin 612.
        XCTAssertEqual(peak, 612, accuracy: 1)
        let bytes = RTLSpectrum.bytes(from: row, firstBin: 0, columns: 1_024)
        // 0.3 amplitude ≈ −10.5 dBFS → byte ≈ 244.
        XCTAssertEqual(Int(bytes[612]), 244, accuracy: 3)
    }

    func testRTLTCPHeaderAndCommands() {
        let header = RTLTCPProtocol.Header([0x52, 0x54, 0x4C, 0x30, 0, 0, 0, 5, 0, 0, 0, 29])
        XCTAssertEqual(header?.tunerName, "R820T")
        XCTAssertEqual(header?.gainCount, 29)
        XCTAssertNil(RTLTCPProtocol.Header([0x48, 0x54, 0x54, 0x50, 0, 0, 0, 5, 0, 0, 0, 29]))
        XCTAssertEqual([UInt8](RTLTCPProtocol.command(.frequency, 146_520_000)), [0x01, 0x08, 0xBB, 0xB7, 0xC0])
        XCTAssertEqual([UInt8](RTLTCPProtocol.command(.frequencyCorrection, signed: -3)), [0x05, 0xFF, 0xFF, 0xFF, 0xFD])
        XCTAssertEqual(RTLTCPProtocol.r820tGains.count, 29)
        XCTAssertEqual(RTLTCPProtocol.endpoint(hostPort: "raspberrypi")?.port, 1234)
        XCTAssertEqual(RTLTCPProtocol.endpoint(hostPort: "rtl_tcp://pi:5555/")?.host, "pi")
        XCTAssertEqual(RTLTCPProtocol.endpoint(hostPort: "pi:5555")?.port, 5555)
        XCTAssertNil(RTLTCPProtocol.endpoint(hostPort: "  "))
    }

    func testRTLGeometryShowsOneCaptureAtMost() {
        let geometry = RTLSDRSession.geometry
        XCTAssertEqual(geometry.spanHz(zoom: geometry.zoomMin), Double(RTLSDRSession.sampleRate))
        XCTAssertEqual(geometry.clampZoom(0), geometry.zoomMin)
        // A view can't start below 24 MHz or run past 1766 MHz.
        let zoom = geometry.zoomMin
        let low = geometry.hz(xBin: Double(geometry.clampStart(0, zoom: zoom)))
        XCTAssertGreaterThanOrEqual(low, 24_000_000)
        let high = geometry.hz(column: 1_024, start: geometry.clampStart(Int.max / 4, zoom: zoom), zoom: zoom)
        XCTAssertLessThanOrEqual(high, 1_766_000_000)
        // The Kiwi's defaults are unchanged.
        let kiwi = KiwiWaterfallGeometry()
        XCTAssertEqual(kiwi.clampStart(-5, zoom: 3), 0)
        XCTAssertEqual(kiwi.clampZoom(-1), 0)
    }
}
