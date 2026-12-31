import Foundation
import FTX1Core

// The iPad's two routes as `FreeDVSender`'s link: keyed and fed the way
// their TUNE carrier is (`TuneLink`), with this device's receive playback
// held silent meanwhile so it can't get back into the microphone.

extension RigClientViewModel: FreeDVTransmitLink {
    public func freeDVTransmitBlock(keyedBySender: Bool) -> String? {
        freeDVBlock(keyedBySender: keyedBySender)
    }

    public func freeDVSetKeyed(_ keyed: Bool) {
        holdsPlaybackForMicrophone = keyed
        freeDVKey(keyed)
    }
}

extension PiDirectViewModel: FreeDVTransmitLink {
    public func freeDVTransmitBlock(keyedBySender: Bool) -> String? {
        freeDVBlock(keyedBySender: keyedBySender)
    }

    public func freeDVSetKeyed(_ keyed: Bool) {
        holdsPlaybackForMicrophone = keyed
        freeDVKey(keyed)
    }
}

extension TuneLink {
    /// MAIN to a FreeDV Reporter station's frequency, on the band's sideband
    /// (DATA-U kept from 10 MHz up if MAIN is already in it); nil, or why
    /// it couldn't. The Mac's `tuneFromFreeDVReporter`.
    public func tuneFromFreeDVReporter(frequencyHz: Int) -> String? {
        guard isTuneLinkUp else { return String(localized: "digiLink.notConnected", bundle: .module) }
        if rigState.ptt || isTransmitting || isCarrierKeyed {
            return String(localized: "digiLink.alreadyTransmitting", bundle: .module)
        }
        if rigState.memoryScan == .scanning || rigState.memoryScan == .paused {
            return String(localized: "tune.scanning", bundle: .module)
        }
        guard rigState.vfoMemoryMode != .memory else {
            return String(localized: "hubService.mainIsInMemory", bundle: .module)
        }
        let sideband = FreeDVSideband(frequencyHz: frequencyHz)
        let mode: RigMode = sideband == .lower ? .lsb : (rigState.mode == .dataUSB ? .dataUSB : .usb)
        if frequencyHz != rigState.frequencyHz { tuneSend(.setFrequency(hz: frequencyHz)) }
        if mode != rigState.mode { tuneSend(.setMode(mode)) }
        return nil
    }

    fileprivate func freeDVBlock(keyedBySender: Bool) -> String? {
        guard isTuneLinkUp else { return String(localized: "digiLink.notConnected", bundle: .module) }
        if let reason = tuneGateReason(for: rigState) { return reason }
        if rigState.memoryScan == .scanning || rigState.memoryScan == .paused {
            return String(localized: "tune.scanning", bundle: .module)
        }
        // The band's sideband (freedv.org: LSB below 10 MHz, USB above).
        let expected = FreeDVSideband(frequencyHz: rigState.transmitFrequencyHz)
        guard let mode = rigState.transmitMode, expected.suitableModes.contains(mode) else {
            let wanted = expected == .lower ? "LSB" : "USB / DATA-U"
            return String(localized: "freeDVLink.wrongMode \(rigState.transmitMode?.displayName ?? "—") \(wanted)", bundle: .module)
        }
        if !keyedBySender, rigState.ptt || rigState.moxEnabled == true || isTransmitting || isCarrierKeyed {
            return String(localized: "digiLink.alreadyTransmitting", bundle: .module)
        }
        return nil
    }

    fileprivate func freeDVKey(_ keyed: Bool) {
        if keyed {
            tuneKey()
            // 200 ms of silence: the microphone takes a moment to start, and
            // the modem's 120 ms frames mustn't starve the far end.
            tuneFeed(Data(count: Int(AudioStreamFormat.sampleRate * 0.2) * 2))
        } else {
            tuneUnkey()
        }
    }

    public var freeDVRigIsKeyed: Bool { rigState.ptt }

    public func freeDVSendAudio(_ pcm: Data) {
        tuneFeed(pcm)
    }
}
