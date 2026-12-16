import Foundation
import XCTest
@testable import FTX1Core

final class AudioPlaybackGainTests: XCTestCase {
    private var suiteName = ""
    private var directory: URL!

    override func setUp() {
        super.setUp()
        suiteName = "AudioPlaybackGainTests-\(UUID().uuidString)"
        directory = FileManager.default.temporaryDirectory.appendingPathComponent(suiteName, isDirectory: true)
        let defaults = UserDefaults(suiteName: suiteName)!
        SettingsStore.use(defaults: defaults, dataDirectory: directory)
    }

    override func tearDown() {
        SettingsStore.useStandard()
        UserDefaults().removePersistentDomain(forName: suiteName)
        try? FileManager.default.removeItem(at: directory)
        super.tearDown()
    }

    func testDefaultOutputBoostAndLinearGain() {
        XCTAssertEqual(AudioPlaybackSettings.outputBoostDb, 12.0)
        XCTAssertEqual(AudioPlaybackSettings.linearGain(forBoostDb: 0), 1.0, accuracy: 0.0001)
        XCTAssertEqual(AudioPlaybackSettings.linearGain(forBoostDb: 12), powf(10, 12.0 / 20.0), accuracy: 0.0001)
        XCTAssertEqual(AudioPlaybackSettings.linearGain(forBoostDb: 24), powf(10, 24.0 / 20.0), accuracy: 0.001)
    }

    func testOutputBoostDbIsClampedToRange() {
        AudioPlaybackSettings.outputBoostDb = -5
        XCTAssertEqual(AudioPlaybackSettings.outputBoostDb, AudioPlaybackSettings.outputBoostDbRange.lowerBound)

        AudioPlaybackSettings.outputBoostDb = 50
        XCTAssertEqual(AudioPlaybackSettings.outputBoostDb, AudioPlaybackSettings.outputBoostDbRange.upperBound)

        AudioPlaybackSettings.outputBoostDb = 18
        XCTAssertEqual(AudioPlaybackSettings.outputBoostDb, 18)
    }

    func testApplyGainUnityLeavesSamplesUntouched() {
        var samples: [Float] = [-0.5, 0, 0.25, 0.9]
        let expected = samples
        samples.withUnsafeMutableBufferPointer { ptr in
            AudioPlaybackEngine.applyGain(1.0, to: ptr.baseAddress!, count: ptr.count)
        }
        XCTAssertEqual(samples, expected)
    }

    func testApplyGainScalesLinearlyBelowSoftKnee() {
        var samples: [Float] = [-0.1, -0.05, 0, 0.05, 0.1]
        samples.withUnsafeMutableBufferPointer { ptr in
            AudioPlaybackEngine.applyGain(4.0, to: ptr.baseAddress!, count: ptr.count)
        }
        XCTAssertEqual(samples[0], -0.4, accuracy: 0.0001)
        XCTAssertEqual(samples[1], -0.2, accuracy: 0.0001)
        XCTAssertEqual(samples[2], 0, accuracy: 0.0001)
        XCTAssertEqual(samples[3], 0.2, accuracy: 0.0001)
        XCTAssertEqual(samples[4], 0.4, accuracy: 0.0001)
    }

    func testApplyGainSoftLimitsHotPeaksInsideUnitRange() {
        var samples: [Float] = [-0.8, 0.3, 0.8, 1.0]
        samples.withUnsafeMutableBufferPointer { ptr in
            AudioPlaybackEngine.applyGain(8.0, to: ptr.baseAddress!, count: ptr.count)
        }
        XCTAssertGreaterThanOrEqual(samples[0], -1.0)
        XCTAssertLessThan(samples[0], -0.7)
        for sample in samples.dropFirst() {
            XCTAssertGreaterThan(sample, 0.7)
            XCTAssertLessThanOrEqual(sample, 1.0)
        }
        XCTAssertLessThan(samples[1], samples[2])
        XCTAssertLessThanOrEqual(samples[2], samples[3])
    }

    func testOutputGainClampsNegativeValuesToZero() {
        let engine = AudioPlaybackEngine()
        XCTAssertEqual(engine.outputGain, 1.0)
        engine.outputGain = -2.0
        XCTAssertEqual(engine.outputGain, 0.0)
        engine.outputGain = 4.0
        XCTAssertEqual(engine.outputGain, 4.0)
    }
}
