using System.Globalization;

namespace FTX1RemoteWindows.Models;

/// One receiver's clarifier (CLAR): RigState.swift's ClarifierState. The
/// offset is shared by that side's RX and TX clarifiers.
public sealed record ClarifierState(int OffsetHz, bool RxOn, bool TxOn)
{
    /// The shift on this side's transmit frequency: the offset while TX
    /// CLAR is on, else 0.
    public int TransmitOffsetHz => TxOn ? OffsetHz : 0;

    /// TX CLAR on with a nonzero offset.
    public bool ShiftsTransmit => TransmitOffsetHz != 0;
}

/// The FTX-1's clarifier CAT commands — a port of FTX1Core's Clarifier.swift
/// (the Swift file stays the source of truth). "CF<s>00<rx><tx>000" sets
/// both enables, "CF<s>01±dddd" the offset; "IF" (MAIN) and "OI" (SUB)
/// read all three. Answers checked against the rig, 2026-11-28.
public static class Clarifier
{
    /// The side CLAR works on: MAIN only on the rig, from the app and the
    /// front panel, receive and keyed (user-tested 2026-11-28; SUB's CF
    /// sets answer "?;") — though the CAT manual's CF takes P1 = SUB.
    public const FilterSide Side = FilterSide.Main;

    /// The CF table says 0000-9999 Hz, IF/OI 0000-9990; the rig took and
    /// read back ±9999 in 1 Hz steps (2026-11-28, MAIN).
    public const int MaxOffsetHz = 9999;
    /// The slider's end and step, on the 10 Hz grid (nudges go to ±9999).
    public const int SliderMaxHz = 9990;
    public const int StepHz = 10;

    public static int Clamped(int hz) => Math.Clamp(hz, -MaxOffsetHz, MaxOffsetHz);

    public static string EnablesCommand(FilterSide side, bool rx, bool tx) =>
        $"CF{side.P1()}00{(rx ? 1 : 0)}{(tx ? 1 : 0)}000";

    public static string OffsetCommand(FilterSide side, int hz)
    {
        var value = Clamped(hz);
        return $"CF{side.P1()}01{(value < 0 ? "-" : "+")}{Math.Abs(value).ToString("0000", CultureInfo.InvariantCulture)}";
    }

    public static string EnablesRead(FilterSide side) => $"CF{side.P1()}00";

    public static string InformationRead(FilterSide side) => side == FilterSide.Main ? "IF" : "OI";

    /// "CF<s>00<rx><tx>000;" → the two enables, or null.
    public static (bool Rx, bool Tx)? ParseEnables(string answer, FilterSide side)
    {
        var text = Trimmed(answer);
        var prefix = $"CF{side.P1()}00";
        if (text.Length != 10 || !text.StartsWith(prefix, StringComparison.Ordinal)
            || Flag(text[5]) is not { } rx || Flag(text[6]) is not { } tx)
        {
            return null;
        }
        return (rx, tx);
    }

    /// "CF<s>01±dddd;" → the offset, or null.
    public static int? ParseOffset(string answer, FilterSide side)
    {
        var text = Trimmed(answer);
        var prefix = $"CF{side.P1()}01";
        return text.StartsWith(prefix, StringComparison.Ordinal) ? SignedOffset(text[prefix.Length..]) : null;
    }

    /// The clarifier fields of an "IF"/"OI" answer: after the prefix, 5
    /// channel and 9 frequency characters, then ±dddd, RX, TX.
    public static ClarifierState? ParseInformation(string answer, string prefix)
    {
        var text = Trimmed(answer);
        if (!text.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }
        var body = text[prefix.Length..];
        if (body.Length < 21 || SignedOffset(body.Substring(14, 5)) is not { } offset
            || Flag(body[19]) is not { } rx || Flag(body[20]) is not { } tx)
        {
            return null;
        }
        return new ClarifierState(offset, rx, tx);
    }

    /// Always signed: "+150 Hz", "−20 Hz", "±0 Hz".
    public static string Label(int? hz) => hz switch
    {
        null => "— Hz",
        0 => "±0 Hz",
        > 0 => $"+{hz} Hz",
        _ => $"−{-hz} Hz",
    };

    /// Where the rig may transmit, as offsets from the frequency read —
    /// RigState.swift's transmitCandidateOffsetsHz. Only MAIN's clarifier
    /// counts (Side). With RX CLAR on, "FA" answers the clarified receive
    /// frequency (rig-confirmed 2026-11-28), so the VFO is that minus the
    /// RX offset and the rig transmits on the VFO plus the TX offset. In
    /// split ("FB", MAIN's TX VFO) and with TX:SUB, MAIN's TX offset (with
    /// TX:SUB only in case it applies, so the check stays strict). Zeros
    /// left out. <paramref name="sub"/> is ignored; kept so callers read
    /// the same as the Mac's.
    public static IReadOnlyList<int> TransmitOffsets(bool? splitOn, bool? txSideSub, ClarifierState? main, ClarifierState? sub)
    {
        if (main is null)
        {
            return [];
        }
        var offset = splitOn == true || txSideSub == true
            ? main.TransmitOffsetHz
            : -(main.RxOn ? main.OffsetHz : 0) + main.TransmitOffsetHz;
        return offset == 0 ? [] : [offset];
    }

    /// The offset to warn about (RigState.swift's
    /// transmitClarifierWarningHz): MAIN's while it moves the transmitter
    /// (TX:MAIN or split), else 0.
    public static int TransmitWarningHz(bool? splitOn, bool? txSideSub, ClarifierState? main, ClarifierState? sub) =>
        splitOn != true && txSideSub == true ? 0 : main?.TransmitOffsetHz ?? 0;

    private static string Trimmed(string answer) => answer.Trim().TrimEnd(';', '\0');

    private static bool? Flag(char c) => c switch { '0' => false, '1' => true, _ => null };

    private static int? SignedOffset(string field)
    {
        if (field.Length != 5 || field[0] is not ('+' or '-') || !field[1..].All(char.IsAsciiDigit))
        {
            return null;
        }
        var magnitude = int.Parse(field[1..], CultureInfo.InvariantCulture);
        return field[0] == '-' ? -magnitude : magnitude;
    }
}
