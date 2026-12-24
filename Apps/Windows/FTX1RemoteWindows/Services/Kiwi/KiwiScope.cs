namespace FTX1RemoteWindows.Services;

/// The spectrum scope's vertical scale: whole 5 dB steps around the
/// waterfall's colour range, so the grid only moves when the band's levels
/// really do — the Mac's LocalSDRScopeRange.
public readonly record struct KiwiScopeRange(double BottomDbm, double TopDbm)
{
    /// Room under the noise and over the colour ceiling.
    public static KiwiScopeRange Around(double floorDbm, double ceilingDbm) =>
        new(Math.Floor((floorDbm - 5) / 5) * 5, Math.Ceiling((ceilingDbm + 5) / 5) * 5);

    /// Where dBm sits from the top (0) to the bottom (1).
    public double Depth(double dbm) => Math.Clamp((TopDbm - dbm) / Math.Max(TopDbm - BottomDbm, 1), 0, 1);
}

/// The newest row as levels, with its own position (it can be ahead of the
/// waterfall, which holds still while the rig transmits) — the Mac's
/// LocalSDRScopeStore.
public sealed class KiwiScopeTrace
{
    /// How far each row moves the trace (1 = the raw row).
    private const float Smoothing = 0.55f;

    public float[] LevelsDbm { get; private set; } = [];
    public int Start { get; private set; }
    public int Zoom { get; private set; }

    public void Add(byte[] bins, int start, int zoom, int cal)
    {
        float offset = cal - 255;
        if (start == Start && zoom == Zoom && LevelsDbm.Length == bins.Length)
        {
            for (var i = 0; i < bins.Length; i++)
            {
                LevelsDbm[i] += (bins[i] + offset - LevelsDbm[i]) * Smoothing;
            }
            return;
        }
        LevelsDbm = new float[bins.Length];
        for (var i = 0; i < bins.Length; i++)
        {
            LevelsDbm[i] = bins[i] + offset;
        }
        Start = start;
        Zoom = zoom;
    }

    public void Reset() => LevelsDbm = [];
}
