import Foundation
import FTX1Core

// The iPad's two routes as `DigiSender`'s link. Both key and stream audio
// the way their TUNE carrier does (`TuneLink`): through the Mac hub's PTT
// and relay, or rigctld and the Pi's TX audio service. Either end unkeys if
// the audio stops.

extension RigClientViewModel: DigiTransmitLink {
    public func digiTransmitBlock(keyedBySender: Bool) -> String? {
        digiBlock(keyedBySender: keyedBySender)
    }
}

extension PiDirectViewModel: DigiTransmitLink {
    public func digiTransmitBlock(keyedBySender: Bool) -> String? {
        digiBlock(keyedBySender: keyedBySender)
    }
}

extension TuneLink {
    fileprivate func digiBlock(keyedBySender: Bool) -> String? {
        guard isTuneLinkUp else { return String(localized: "digiLink.notConnected", bundle: .module) }
        if let reason = tuneGateReason(for: rigState) { return reason }
        if rigState.memoryScan == .scanning || rigState.memoryScan == .paused {
            return String(localized: "tune.scanning", bundle: .module)
        }
        if !keyedBySender, rigState.ptt || rigState.moxEnabled == true || isTransmitting || isCarrierKeyed {
            return String(localized: "digiLink.alreadyTransmitting", bundle: .module)
        }
        return nil
    }

    public var digiTransmitMode: RigMode? {
        isTuneLinkUp ? rigState.transmitMode : nil
    }

    public var digiRigIsKeyed: Bool { rigState.ptt }

    public func digiSetKeyed(_ keyed: Bool) {
        if keyed { tuneKey() } else { tuneUnkey() }
    }

    public func digiSendAudio(_ pcm: Data) {
        tuneFeed(pcm)
    }
}
