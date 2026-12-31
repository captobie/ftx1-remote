using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1RemoteWindows.Services;

/// One mode a VFO box offers.
public readonly record struct ModeChoice(string Name, bool Current, Func<Task> Select);

/// What a MAIN or SUB box shows, worked out from the session, so the Windows and
/// Linux windows can't drift apart. The Mac's VFODisplayBox and RigState rules.
public sealed record VfoBox
{
    /// "MAIN", "SUB", or "SPLIT" while the left box is MAIN's split TX VFO.
    public required string Label { get; init; }
    /// "TXRX", "TX" or "RX"; anything but RX is shown in red.
    public required string TxRx { get; init; }
    /// This side is the one that transmits.
    public required bool Transmits { get; init; }
    public required bool HighSwr { get; init; }
    /// "CH n TAG" in Memory mode, "VM nn" in the radio's other sub-modes,
    /// "SCANNING"; null in VFO mode.
    public required string? Memory { get; init; }
    public required string Mode { get; init; }
    /// The FM squelch type: ENC, TSQ, DCS, PR, RTN.
    public required string? Squelch { get; init; }
    /// "SCAN" or "SCAN PAUSED".
    public required string? Scan { get; init; }
    public required string? RxClarifier { get; init; }
    public required string? TxClarifier { get; init; }
    /// In C4FM: who is transmitting through the WPSD hotspot, and its reflector. On the
    /// APRS frequency: the station just decoded, and "APRS".
    public required string? Caller { get; init; }
    public required string? Reflector { get; init; }
    /// SUB while the radio shows a single receiver.
    public required bool Hidden { get; init; }

    public static VfoBox For(RigSession session, bool sub, HubAprsTags aprs = default)
    {
        var state = session.State;
        var split = session.SplitOn == true;
        var left = split || session.TxSideSub == true;
        var scan = state.MemoryScanOn(sub);
        var scanning = scan == MemoryScanState.Scanning;
        // In split the left box is the TX VFO: it receives nothing, has no
        // channel, and always follows MAIN's mode.
        var splitTx = sub && split;
        var clarifier = sub && !split ? null : state.MainClarifier;
        var c4fm = !splitTx && !scanning && (sub ? state.SubIsC4fm : state.MainIsC4fm) == true;
        // A split TX VFO receives nothing.
        var onAprs = !c4fm && !splitTx && !scanning && (sub ? aprs.Sub : aprs.Main);
        return new VfoBox
        {
            Label = splitTx ? "SPLIT" : RigSession.SideName(sub),
            TxRx = splitTx ? "TX" : sub == left ? "TXRX" : "RX",
            Transmits = sub == left,
            HighSwr = state.HighSwr == true && sub == left,
            Memory = scanning ? "SCANNING" : splitTx ? null : sub
                ? MemoryLabel(state.SubVfoMemoryRaw, state.SubMemoryChannel, state.SubMemoryChannelTag)
                : MemoryLabel(state.VfoMemoryRaw, state.MemoryChannel, state.MemoryChannelTag),
            Mode = ModeText(state, splitTx ? false : sub),
            // Mid-scan these are a random channel's.
            Squelch = scanning || splitTx ? null : sub
                ? RigState.SquelchTag(state.SubSquelchType, state.SubMode, state.SubIsC4fm)
                : RigState.SquelchTag(state.SquelchType, state.Mode, state.MainIsC4fm),
            Scan = scan switch
            {
                MemoryScanState.Scanning => "SCAN",
                MemoryScanState.Paused => "SCAN PAUSED",
                _ => null,
            },
            RxClarifier = !sub && clarifier is { RxOn: true }
                ? Loc.F("clarifierIndicator.rx", Clarifier.Label(clarifier.OffsetHz)) : null,
            TxClarifier = clarifier is { TxOn: true }
                ? Loc.F("clarifierIndicator.tx", Clarifier.Label(clarifier.OffsetHz)) : null,
            Caller = c4fm ? state.C4fmCallsign : onAprs ? (sub ? aprs.SubCallsign : aprs.MainCallsign) : null,
            Reflector = c4fm ? state.C4fmReflector : onAprs ? "APRS" : null,
            Hidden = sub && !split && session.SingleReceive == true,
        };
    }

    private static string ModeText(RigState state, bool sub) =>
        state.MemoryScanOn(sub) == MemoryScanState.Scanning ? "—"
        : (sub ? state.SubIsC4fm : state.MainIsC4fm) == true ? "C4FM"
        : (sub ? state.SubMode : state.Mode)?.DisplayName() ?? "";

    /// "VM nn" isn't labelled on the Mac; shown so a lit V/M button with no
    /// channel isn't a mystery.
    private static string? MemoryLabel(int? raw, int? channel, string? tag) => raw switch
    {
        null or 0 => null,
        11 => channel is { } c ? (tag is null ? $"CH {c}" : $"CH {c} {tag}") : "MEM",
        { } other => $"VM {other:00}",
    };

    /// Whether the box offers modes: connected, not scanning that side, and not
    /// the split TX VFO.
    public static bool CanChooseMode(RigSession session, bool sub) =>
        session.IsConnected && !(sub && session.SplitOn == true)
        && session.State.MemoryScanOn(sub) != MemoryScanState.Scanning;

    /// The modes in the Mac's order; empty when there is no mode to set.
    public static IReadOnlyList<ModeChoice> ModeChoices(RigSession session, bool sub)
    {
        if (!CanChooseMode(session, sub))
        {
            return [];
        }
        var state = session.State;
        var isC4fm = (sub ? state.SubIsC4fm : state.MainIsC4fm) == true;
        var current = sub ? state.SubMode : state.Mode;
        var choices = Enum.GetValues<RigMode>()
            .Select(mode => new ModeChoice(mode.DisplayName(), !isC4fm && current == mode,
                () => sub ? session.SetSubModeAsync(mode, false) : session.SetMainModeAsync(mode)))
            .ToList();
        choices.Add(new ModeChoice("C4FM", isC4fm,
            () => sub ? session.SetSubModeAsync(null, true) : session.SetMainModeC4fmAsync()));
        return choices;
    }

    /// The box takes a memory channel instead of a frequency.
    public static bool InMemoryMode(RigSession session, bool sub) =>
        sub ? session.SplitOn != true && session.State.SubVfoMemoryRaw == 11 : session.State.InMemoryMode;

    /// A frequency can be set only in plain VFO mode: the radio refuses it
    /// elsewhere. The split TX VFO always takes one, whatever SUB is on.
    public static bool CanTune(RigSession session, bool sub) =>
        session.IsConnected && !session.LinkLost && !session.RigSilent
        && session.State.MemoryScanOn(sub) != MemoryScanState.Scanning
        && ((sub && session.SplitOn == true)
            || (sub ? session.State.SubVfoMemoryRaw : session.State.VfoMemoryRaw) is null or 0);
}
