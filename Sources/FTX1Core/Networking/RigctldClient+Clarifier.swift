import Foundation

/// The clarifier's raw CAT reads and writes — see `Clarifier` for the
/// command shapes and why these don't go through hamlib's RIT/XIT.
extension RigctldClient {
    /// One side's clarifier from "IF" (MAIN) / "OI" (SUB): offset and both
    /// enables in one round trip. nil for an answer of the wrong shape.
    public func getClarifier(side: FilterSide) async throws -> ClarifierState? {
        let prefix = Clarifier.informationRead(side: side)
        return Clarifier.parseInformation(try await sendRawCommand(prefix), prefix: prefix)
    }

    /// One side's RX/TX enables from "CF<s>00".
    public func getClarifierEnables(side: FilterSide) async throws -> (rx: Bool, tx: Bool)? {
        Clarifier.parseEnables(try await sendRawCommand(Clarifier.enablesRead(side: side)), side: side)
    }

    /// One side's offset from "CF<s>01".
    public func getClarifierOffset(side: FilterSide) async throws -> Int? {
        Clarifier.parseOffset(try await sendRawCommand(Clarifier.offsetRead(side: side)), side: side)
    }

    /// "CF<s>01±dddd", clamped.
    public func setClarifierOffset(side: FilterSide, hz: Int) async throws {
        try await sendRawFireAndForget(Clarifier.offsetCommand(side: side, hz: hz))
    }

    /// "CF<s>00<rx><tx>000" — both enables together.
    public func setClarifierEnables(side: FilterSide, rx: Bool, tx: Bool) async throws {
        try await sendRawFireAndForget(Clarifier.enablesCommand(side: side, rx: rx, tx: tx))
    }

    /// Sets one enable and keeps the other as the rig has it now: "CF" has
    /// no single-flag form. Throws `RigctldError.badResponse` (sending
    /// nothing) when the current enables can't be read, rather than guess
    /// the other flag and maybe switch TX CLAR on or off unasked.
    public func setClarifierEnable(side: FilterSide, rx: Bool? = nil, tx: Bool? = nil) async throws {
        guard let current = try await getClarifierEnables(side: side) else {
            throw RigctldError.badResponse
        }
        try await setClarifierEnables(side: side, rx: rx ?? current.rx, tx: tx ?? current.tx)
    }
}
