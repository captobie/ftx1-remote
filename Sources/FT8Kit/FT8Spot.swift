import FTX1Core
import Foundation

/// One decoded FT8 or FT4 message, mapped from `FT8Kit.RawMessage` into the shape
/// this app displays and reports to PSK Reporter (`PSKReporterUploader`). Shared by the Mac and
/// the iPad.
public struct FT8Spot: Identifiable, Equatable {
    public let id = UUID()
    public let utcTimestamp: Date
    /// "FT8"/"FT4" (`FT8Kit.Mode.name`) — what PSK Reporter is sent.
    public let mode: String
    public let messageText: String
    public let audioFrequencyOffsetHz: Double
    /// `RigState.frequencyHz` captured at slot start, not decode-completion
    /// — see `FT8DecodeCoordinator.beginSlot`.
    public let dialFrequencyHz: Int
    /// The source the slot was decoded from.
    public let channel: ReceiveAudioChannel
    /// Sync-candidate score converted the same way ft8_lib's own demo does
    /// (`score * 0.5`) — an approximation of signal quality, not a
    /// calibrated noise-floor SNR. ft8_lib's own source marks this exact
    /// computation with `// TODO: compute better approximation of SNR`.
    public let snrDb: Int
    public let dtSeconds: Double
    public let ldpcErrors: Int
    /// The callsign this message is addressed to, when the message's first
    /// field is itself a callsign rather than a token like CQ/DE/QRZ (which
    /// aren't addressed to anyone in particular).
    public let toCallsign: String?
    /// The transmitting/spotted station — the last classified callsign
    /// field in the message. In both "CQ CALL GRID" and "TO_CALL DE_CALL
    /// REPORT" message shapes, that's the station that sent this
    /// transmission (the one worth reporting as heard).
    public let spottedCallsign: String?
    public let spottedGrid: String?
    public let reportText: String?
    public let reporterCallsign: String?
    public let reporterGrid: String?

    public var absoluteFrequencyHz: Double {
        Double(dialFrequencyHz) + audioFrequencyOffsetHz
    }

    public init(coordinatorSpot: FT8DecodeCoordinator.Spot, mode: String) {
        let message = coordinatorSpot.message
        let fields = message.fields

        utcTimestamp = coordinatorSpot.utcTimestamp
        self.mode = mode
        messageText = message.text
        audioFrequencyOffsetHz = message.frequencyOffsetHz
        dialFrequencyHz = coordinatorSpot.dialFrequencyHz
        channel = coordinatorSpot.channel
        snrDb = Int((Double(message.score) * 0.5).rounded())
        dtSeconds = message.dtSeconds
        ldpcErrors = message.ldpcErrors

        toCallsign = fields.first?.kind == .call ? fields.first?.text : nil
        spottedCallsign = fields.last(where: { $0.kind == .call })?.text
        spottedGrid = fields.first(where: { $0.kind == .grid })?.text
        reportText = fields.first(where: { $0.kind == .rst })?.text

        let callsign = StationSettings.callsign
        let gridSquare = StationSettings.gridSquare
        reporterCallsign = callsign.isEmpty ? nil : callsign
        reporterGrid = gridSquare.isEmpty ? nil : gridSquare
    }
}
