using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services;

public readonly record struct SdrColor(byte A, byte R, byte G, byte B);

/// One thing to draw on the band bar, in points.
public abstract record BandBarItem;

/// Extra-only segments are hatched: lines rising to the right, 6 points apart.
public sealed record BandBarBox(double X, double Y, double Width, double Height, SdrColor Fill, SdrColor? Stroke, bool Hatched = false, double Radius = 0) : BandBarItem;

/// In medium weight, its middle at a point.
public sealed record BandBarText(string Text, SdrColor Color, double Size, double CentreX, double CentreY) : BandBarItem;

/// What the band bar over an SDR's waterfall shows, for both apps to draw — the Mac's
/// LocalSDRBandBar: the
/// bands in view by name ("40m Amateur", "MW Broadcast") on the top line and,
/// once an amateur band fills at least a third of the view
/// (BandHints.ShowsPlan), its US band plan on the second (CW/data, phone,
/// all-mode and CW-only sub-bands in their own colours, each labelled with the
/// lowest class allowed there — Technician only when that's the license picked
/// in Settings, else General — Extra-only parts hatched), and on the third the
/// ARRL's voluntary plan inside them plus the usual FT8/FT4/JS8/WSPR/PSK31 dial
/// frequencies (pink). A maritime band, zoomed in the same way, gets its GMDSS
/// frequencies on that line instead. Labels sit in the visible part of their
/// band, shortened or left out when they don't fit.
public sealed class KiwiBandBarLayout
{
    public const double RowHeight = 15;
    public const double Height = RowHeight * 3 + 2;
    private static readonly SdrColor White = new(255, 255, 255, 255);

    private readonly record struct Rect(double X, double Y, double Width, double Height);

    private readonly List<BandBarItem> _items = [];
    private readonly Func<string, double, double> _measure;

    private KiwiBandBarLayout(Func<string, double, double> measure) => _measure = measure;

    /// Whether a license choice is a Technician (or Novice, the same HF
    /// privileges): only then are Technician-class labels shown.
    public static bool ShowsTechnician(string privileges) => privileges is "us.technician" or "us.novice";

    /// <paramref name="measure"/>: the width of a text at a size.
    public static IReadOnlyList<BandBarItem> Place(KiwiWaterfallGeometry geometry, int start, int zoom, double width, bool showsTechnician, Func<string, double, double> measure)
    {
        var layout = new KiwiBandBarLayout(measure);
        var span = geometry.SpanHz(zoom);
        var lowHz = geometry.HzAtColumn(0, start, zoom);
        var highHz = lowHz + span;
        double X(long hz) => (hz - lowHz) / span * width;

        var planRowY = RowHeight + 1;
        var markerRowY = planRowY + RowHeight + 1;
        foreach (var hint in BandHints.Hints(lowHz, highHz))
        {
            var rect = Clamp(X(hint.LowerHz), X(hint.UpperHz), 0, RowHeight, width);
            layout.DrawBand(hint, rect, width);
            if (!BandHints.ShowsPlan(hint, lowHz, highHz))
            {
                continue;
            }
            if (hint.Band is not { } band)
            {
                // A maritime band: its GMDSS frequencies on the marker line.
                layout.DrawMarkers(GmdssFrequencies.MarkersIn(hint), markerRowY, X, width);
                continue;
            }
            foreach (var segment in AmateurBandPlan.Segments(band, showsTechnician))
            {
                layout.DrawSegment(segment, Clamp(X(segment.LowerHz), X(segment.UpperHz), planRowY, RowHeight, width), width);
            }
            layout.DrawMarkers(ArrlBandPlan.MarkersFor(band), markerRowY, X, width);
        }
        return layout._items;
    }

    /// A rect on a row whose far edges are pulled in to just outside the bar
    /// (a band much wider than the view would give shapes millions of pixels
    /// wide); the border there is clipped away, as in the Mac's.
    private static Rect Clamp(double x0, double x1, double y, double height, double width)
    {
        var left = Math.Clamp(x0, -3, width + 3);
        var right = Math.Clamp(x1, -3, width + 3);
        return new Rect(left, y, Math.Max(right - left, 0), height);
    }

    private static SdrColor C(double r, double g, double b) =>
        new(255, (byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));

    private static SdrColor ColorFor(BandHintKind kind) => kind switch
    {
        BandHintKind.Amateur => C(0.25, 0.65, 0.35),
        BandHintKind.Broadcast => C(0.35, 0.5, 0.75),
        BandHintKind.Aeronautical => C(0.75, 0.55, 0.3),
        BandHintKind.Maritime => C(0.2, 0.6, 0.6),
        _ => C(0.5, 0.5, 0.5),
    };

    private static SdrColor ColorFor(AmateurBandUsage usage) => usage switch
    {
        AmateurBandUsage.CwData or AmateurBandUsage.CwOnly => C(0.3, 0.55, 0.95),
        AmateurBandUsage.Phone => C(0.95, 0.6, 0.2),
        AmateurBandUsage.AllModes => C(0.7, 0.45, 0.9),
        _ => C(0.25, 0.75, 0.75),
    };

    private static SdrColor ColorFor(BandPlanMarkerKind kind) => kind switch
    {
        BandPlanMarkerKind.Data or BandPlanMarkerKind.DataDX or BandPlanMarkerKind.Packet => C(0.45, 0.75, 1),
        BandPlanMarkerKind.DxWindow or BandPlanMarkerKind.QrpCW => C(0.4, 0.9, 0.85),
        BandPlanMarkerKind.QrpSSB or BandPlanMarkerKind.Sstv or BandPlanMarkerKind.AmCalling or BandPlanMarkerKind.Am => C(1, 0.75, 0.4),
        BandPlanMarkerKind.Beacons or BandPlanMarkerKind.NcdxfBeacons or BandPlanMarkerKind.Experimental => C(0.95, 0.9, 0.4),
        BandPlanMarkerKind.Satellite or BandPlanMarkerKind.RepeaterInputs or BandPlanMarkerKind.RepeaterOutputs
            or BandPlanMarkerKind.FmSimplex => C(0.55, 0.9, 0.5),
        BandPlanMarkerKind.Ft8 or BandPlanMarkerKind.Ft4 or BandPlanMarkerKind.Js8 or BandPlanMarkerKind.Wspr
            or BandPlanMarkerKind.Psk31 => C(1, 0.5, 0.85),
        BandPlanMarkerKind.DscDistress or BandPlanMarkerKind.VoiceDistress or BandPlanMarkerKind.NbdpDistress => C(1, 0.35, 0.3),
        _ => C(0.95, 0.9, 0.4),
    };

    private static string LabelFor(BandPlanMarkerKind kind) => kind switch
    {
        BandPlanMarkerKind.Data => "RTTY/Data",
        BandPlanMarkerKind.DataDX => "RTTY/Data DX",
        BandPlanMarkerKind.Packet => Loc.S("localSdr.bandBar.arrl.packet"),
        BandPlanMarkerKind.DxWindow => Loc.S("localSdr.bandBar.arrl.dxWindow"),
        BandPlanMarkerKind.QrpCW => "QRP CW",
        BandPlanMarkerKind.QrpSSB => "QRP SSB",
        BandPlanMarkerKind.Sstv => "SSTV",
        BandPlanMarkerKind.AmCalling => Loc.S("localSdr.bandBar.arrl.amCalling"),
        BandPlanMarkerKind.Am => "AM",
        BandPlanMarkerKind.Beacons => Loc.S("localSdr.bandBar.arrl.beacons"),
        BandPlanMarkerKind.NcdxfBeacons => "NCDXF",
        BandPlanMarkerKind.Experimental => Loc.S("localSdr.bandBar.arrl.experimental"),
        BandPlanMarkerKind.Satellite => Loc.S("localSdr.bandBar.arrl.satellite"),
        BandPlanMarkerKind.RepeaterInputs => Loc.S("localSdr.bandBar.arrl.repeaterIn"),
        BandPlanMarkerKind.RepeaterOutputs => Loc.S("localSdr.bandBar.arrl.repeaterOut"),
        BandPlanMarkerKind.FmSimplex => Loc.S("localSdr.bandBar.arrl.fmSimplex"),
        BandPlanMarkerKind.Ft8 => "FT8",
        BandPlanMarkerKind.Ft4 => "FT4",
        BandPlanMarkerKind.Js8 => "JS8",
        BandPlanMarkerKind.Wspr => "WSPR",
        BandPlanMarkerKind.Psk31 => "PSK31",
        BandPlanMarkerKind.DscDistress => "DSC",
        BandPlanMarkerKind.VoiceDistress => Loc.S("localSdr.bandBar.gmdss.voice"),
        BandPlanMarkerKind.NbdpDistress => "NBDP",
        BandPlanMarkerKind.Navtex => "NAVTEX",
        _ => "MSI",
    };

    private void DrawBand(BandHint hint, Rect rect, double width)
    {
        var color = ColorFor(hint.Kind);
        AddBox(new Rect(rect.X + 0.5, rect.Y + 1, Math.Max(rect.Width - 1, 0), Math.Max(rect.Height - 2, 0)),
            color with { A = 89 }, color with { A = 230 });
        string[] candidates = hint.Kind switch
        {
            BandHintKind.Amateur => [Loc.F("localSdr.bandBar.amateur", hint.Label), hint.Label],
            BandHintKind.Broadcast => [Loc.F("localSdr.bandBar.broadcast", hint.Label), hint.Label],
            BandHintKind.Aeronautical => [Loc.F("localSdr.bandBar.aeronautical", hint.Label), Loc.S("localSdr.bandBar.aero"), hint.Label],
            BandHintKind.Maritime => [Loc.F("localSdr.bandBar.maritime", hint.Label), Loc.S("localSdr.bandBar.marine"), hint.Label],
            _ => [hint.Label],
        };
        DrawLabel(candidates, rect, width);
    }

    private void DrawSegment(AmateurBandPlanSegment segment, Rect rect, double width)
    {
        var color = ColorFor(segment.Usage);
        var shown = new Rect(rect.X + 0.5, rect.Y + 0.5, Math.Max(rect.Width - 1, 0), Math.Max(rect.Height - 1, 0));
        AddBox(shown, color with { A = 102 }, color, hatched: segment.LowestClass == USLicenseClass.Extra);
        var usage = segment.Usage switch
        {
            AmateurBandUsage.CwData => Loc.S("localSdr.bandBar.cwData"),
            AmateurBandUsage.Phone => Loc.S("localSdr.bandBar.phone"),
            AmateurBandUsage.AllModes => Loc.S("localSdr.bandBar.allModes"),
            AmateurBandUsage.CwOnly => "CW",
            _ => Loc.S("localSdr.bandBar.channel"),
        };
        // US class names, English in every language (as in Settings → License).
        var licence = segment.LowestClass.ToString();
        var both = Loc.F("localSdr.bandBar.segment", usage, licence);
        DrawLabel(segment.LowestClass == USLicenseClass.Extra ? [both, licence, usage] : [both, usage], rect, width);
    }

    /// The ARRL line: ranges as outlined boxes labelled inside, single
    /// frequencies as a tick with its label in a dark tab beside it. Labels
    /// never overlap: each goes where it fits among those already placed
    /// (ranges first, then spots by label priority), else the mark is drawn
    /// unlabelled.
    private void DrawMarkers(List<BandPlanMarker> markers, double rowY, Func<long, double> x, double width)
    {
        var placed = new List<Rect>();
        // Ticks of spots already labelled: no other label may cover them, or
        // a label would sit beside the wrong tick.
        var labelledTicks = new List<double>();
        const double fontSize = 9.5;

        bool Place(string text, SdrColor color, Func<double, Rect?>[] candidates, bool background)
        {
            var labelWidth = _measure(text, fontSize) + 6;
            foreach (var candidate in candidates)
            {
                if (candidate(labelWidth) is not { } rect || rect.X < 0 || rect.X + rect.Width > width
                    || placed.Any(p => Intersects(p, rect))
                    || labelledTicks.Any(t => t >= rect.X - 1 && t <= rect.X + rect.Width + 1))
                {
                    continue;
                }
                if (background)
                {
                    _items.Add(new BandBarBox(rect.X, rect.Y, rect.Width, rect.Height, new SdrColor(217, 0, 0, 0), null, Radius: 2));
                }
                AddCentredText(text, background ? color : White, fontSize, rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
                placed.Add(rect);
                return true;
            }
            return false;
        }

        foreach (var marker in markers.Where(m => !m.IsSpot))
        {
            var color = ColorFor(marker.Kind);
            var box = Clamp(x(marker.LowerHz), x(marker.UpperHz), rowY, RowHeight, width);
            var inset = new Rect(box.X + 0.5, box.Y + 0.5, Math.Max(box.Width - 1, 0), Math.Max(box.Height - 1, 0));
            AddBox(inset, color with { A = 64 }, color with { A = 230 });
            var visibleLeft = Math.Max(inset.X, 0);
            var visibleRight = Math.Min(inset.X + inset.Width, width);
            if (visibleRight <= visibleLeft)
            {
                continue;
            }
            Place(LabelFor(marker.Kind), color,
            [
                w => w <= visibleRight - visibleLeft
                    ? new Rect((visibleLeft + visibleRight) / 2 - w / 2, rowY, w, RowHeight)
                    : null,
            ], background: false);
        }

        // Every tick first, so a label's dark tab covers its neighbours'
        // ticks instead of being crossed by them (FT8/FT4/JS8 sit 2–5 kHz
        // apart).
        var spots = markers.Where(m => m.IsSpot && x(m.LowerHz) >= 0 && x(m.LowerHz) <= width).ToList();
        foreach (var marker in spots)
        {
            var tick = x(marker.LowerHz);
            _items.Add(new BandBarBox(tick - 0.75, rowY, 1.5, RowHeight, ColorFor(marker.Kind), null));
        }
        foreach (var marker in spots)
        {
            var color = ColorFor(marker.Kind);
            var tick = x(marker.LowerHz);
            double top = rowY + 1, height = RowHeight - 2;
            if (Place(LabelFor(marker.Kind), color,
                [
                    w => new Rect(tick + 2, top, w, height),
                    w => new Rect(tick - 2 - w, top, w, height),
                ], background: true))
            {
                labelledTicks.Add(tick);
            }
        }
    }

    private static bool Intersects(Rect a, Rect b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

    /// The first of candidates that fits the visible part of rect, centred
    /// there; nothing if none does.
    private void DrawLabel(string[] candidates, Rect rect, double width)
    {
        var left = Math.Max(rect.X, 0);
        var right = Math.Min(rect.X + rect.Width, width);
        if (right - left <= 12)
        {
            return;
        }
        foreach (var candidate in candidates)
        {
            if (_measure(candidate, 10) + 6 <= right - left)
            {
                AddCentredText(candidate, White, 10, (left + right) / 2, rect.Y + rect.Height / 2);
                return;
            }
        }
    }

    private void AddBox(Rect rect, SdrColor fill, SdrColor stroke, bool hatched = false) =>
        _items.Add(new BandBarBox(rect.X, rect.Y, rect.Width, rect.Height, fill, stroke, hatched));

    private void AddCentredText(string text, SdrColor color, double size, double centreX, double centreY) =>
        _items.Add(new BandBarText(text, color, size, centreX, centreY));
}
