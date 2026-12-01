import Combine
import Foundation
import FTX1Core
import os

/// The Mac's side of the shared `LocalSDRModel`: the hub is the rig host,
/// `HubService.webSDRSource` the decoders' SDR source, and recordings are
/// WAV files in the Recordings folder named "… KiwiSDR". The SDR window's
/// native Kiwi view; it holds MAIN's mute as the SDR (`.webSDR`).
extension LocalSDRModel {
    static func mac(hub: HubService?) -> LocalSDRModel {
        let recordingName = "KiwiSDR"
        return LocalSDRModel(
            rigHost: hub,
            audioTap: hub?.webSDRSource,
            logSubsystem: "com.ftx1remote.mac",
            audibleSource: .webSDR,
            configurePlayback: { engine in
                engine.setOutputDevice(AudioOutputDeviceLister.deviceID(forUID: AudioOutputSettings.deviceUID))
            },
            makeRecordingWriter: { frequencyHz, mode, date in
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
            })
    }
}

extension HubService: SDRRigHost {
    var sdrRigState: RigState { rigState }
    var sdrRigStatePublisher: AnyPublisher<RigState, Never> { rigStatePublisher.eraseToAnyPublisher() }
    var sdrRigConnected: Bool { connectionState == .connected }
    func sdrSend(_ command: RigCommand) { send(command) }
    func setSDRAudible(_ audible: Bool, source: SDRAudioSource) {
        switch source {
        case .localSDR: setMainAudioOverride(.localSDR, active: audible)
        case .webSDR: setMainAudioOverride(.webSDR, active: audible)
        }
    }
}

nonisolated extension SDRAudioFileWriter: LocalSDRRecordingWriter {}
