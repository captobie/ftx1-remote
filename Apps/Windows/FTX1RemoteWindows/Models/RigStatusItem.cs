namespace FTX1RemoteWindows.Models;

public enum RigStatusKind { Proc, Keyer, Moni, Tune, BreakIn, Vox, Msg, Rec, Shift, Lock, FineFast }

/// One cell of the status strip: the indicators the rig shows on its scope
/// screen (operating manual p. 25) that CAT can read — the Mac's
/// RigStatusItem (the Swift file is the source of truth). Label is the
/// rig's own, not localized; IsBlinking is TUNE while the tuner is tuning.
public sealed record RigStatusItem(RigStatusKind Kind, string Label, bool IsOn, bool IsBlinking = false)
{
    /// Every cell, in the strip's order; the ones whose state isn't known
    /// yet are unlit.
    public static IReadOnlyList<RigStatusItem> Items(RigState state) =>
        Enum.GetValues<RigStatusKind>().Select(kind => Item(kind, state)).ToArray();

    private static RigStatusItem Item(RigStatusKind kind, RigState state)
    {
        RigStatusItem Cell(string label, bool on, bool blinking = false) => new(kind, label, on, blinking);
        switch (kind)
        {
            // Not read in C4FM, where the processor doesn't apply.
            case RigStatusKind.Proc: return Cell("PROC", state.ProcEnabled == true && state.MainIsC4fm != true);
            case RigStatusKind.Keyer: return Cell("KEYER", state.KeyerEnabled == true);
            case RigStatusKind.Moni: return Cell("MONI", state.MoniEnabled == true);
            case RigStatusKind.Tune:
                var tuning = state.TunerTuning == true;
                return Cell("TUNE", tuning || state.TunerEnabled == true, tuning);
            case RigStatusKind.BreakIn: return Cell("BK-IN", state.BreakIn == true);
            case RigStatusKind.Vox: return Cell("VOX", state.VoxEnabled == true);
            case RigStatusKind.Msg: return Cell("MSG", state.CwMessageStatus == 2);
            case RigStatusKind.Rec: return Cell("REC", state.CwMessageStatus == 1);
            case RigStatusKind.Shift:
                // MAIN's repeater shift, which applies in FM only. With ARS,
                // CAT doesn't say which way the rig is shifting.
                if (state.Mode is RigMode.Fm or RigMode.DataFm && state.MainIsC4fm != true)
                {
                    switch (state.RepeaterShiftMode)
                    {
                        case 1: return Cell("+", true);
                        case 2: return Cell("−", true);
                        case 3: return Cell("ARS", true);
                    }
                }
                return Cell("+/−", false);
            case RigStatusKind.Lock: return Cell("LOCK", state.LockEnabled == true);
            default:
                return state.FineTuningMode switch
                {
                    1 => Cell("FINE", true),
                    2 => Cell("FAST", true),
                    _ => Cell("FINE", false),
                };
        }
    }
}
