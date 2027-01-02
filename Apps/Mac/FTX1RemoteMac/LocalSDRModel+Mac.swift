import Combine
import Foundation
import FTX1Core
import os

/// The Mac's side of the shared `LocalSDRModel`: the hub is the rig host,
/// `HubService.webSDRSource` the decoders' SDR source, and recordings are
/// WAV files in the Recordings folder named "… KiwiSDR" or "… RTL-SDR". The SDR window's
/// native Kiwi view; it holds MAIN's mute as the SDR (`.webSDR`). The
/// Integrated View's passes `.localSDR` and a locked rig link.
extension LocalSDRModel {
    static func mac(hub: HubService?, audibleSource: SDRAudioSource = .webSDR,
                    lockedRigLink: Bool = false,
                    holdMainWhileMuted: Bool = false) -> LocalSDRModel {
        return LocalSDRModel(
            rigHost: hub,
            audioTap: hub?.webSDRSource,
            logSubsystem: "com.ftx1remote.mac",
            audibleSource: audibleSource,
            configurePlayback: { engine in
                engine.setOutputDevice(AudioOutputDeviceLister.deviceID(forUID: AudioOutputSettings.deviceUID))
            },
            makeRecordingWriter: { frequencyHz, mode, date, isRTL in
                let recordingName = isRTL ? "RTL-SDR" : "KiwiSDR"
                let label = "\(AudioRecorder.label(frequencyHz: frequencyHz, modeName: mode.label)) \(recordingName)"
                var url = AudioRecorder.newRecordingURL(label: label, date: date)
                var n = 2
                while FileManager.default.fileExists(atPath: url.path) {
                    url = AudioRecorder.newRecordingURL(label: "\(label) \(n)", date: date)
                    n += 1
                }
                Logger(subsystem: "com.ftx1remote.mac", category: "kiwisdr")
                    .notice("recording to \(url.lastPathComponent, privacy: .public)")
                return SDRAudioFileWriter(url: url)
            },
            lockedRigLink: lockedRigLink,
            holdMainWhileMuted: holdMainWhileMuted)
    }
}

extension HubService: SDRRigHost {
    var sdrRigState: RigState { rigState }
    var sdrRigStatePublisher: AnyPublisher<RigState, Never> { rigStatePublisher.eraseToAnyPublisher() }
    var sdrRigConnected: Bool { connectionState == .connected }
    func sdrSend(_ command: RigCommand) { send(command) }
    func setSDRAudible(_ audible: Bool, source: SDRAudioSource, side: FilterSide) {
        let holder: MainAudioOverride = switch source {
        case .localSDR: .localSDR
        case .webSDR: .webSDR
        // The iPad's; the Mac's FreeDV window mutes through its own path.
        case .freeDV: .freeDV
        }
        // Only the followed receiver's playback; the other is given back.
        setMainAudioOverride(holder, active: audible && side == .main)
        setSubAudioOverride(holder, active: audible && side == .sub)
    }
}

nonisolated extension SDRAudioFileWriter: LocalSDRRecordingWriter {}
