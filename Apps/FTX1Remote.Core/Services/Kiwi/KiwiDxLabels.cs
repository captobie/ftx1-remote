using System.Globalization;
using System.Text;
using System.Text.Json;

namespace FTX1RemoteWindows.Services;

// The KiwiSDR's own DX labels: the station names its web page draws over the
// waterfall, from the receiver's database (not the DX cluster's spots). Port
// of the Mac's KiwiDXLabels.swift and KiwiDXLabelLayout (the Swift files stay
// the source of truth). WinUI-free (unit-tested).

/// One entry of the Kiwi's database.
public sealed record KiwiDxLabel(
    /// The database's index of the entry.
    int Id,
    /// The dial frequency (the carrier for AM, the USB/LSB dial for SSB).
    int FrequencyHz,
    string Name,
    string Notes = "",
    /// Null for a mode the app can't demodulate (IQ): tuning keeps the mode.
    KiwiSdrMode? Mode = KiwiSdrMode.Am,
    /// Into the database's type list, for the label's colour.
    int TypeIndex = 0,
    bool IsEiBi = false,
    /// Outside its schedule right now: drawn dimmed.
    bool IsOffSchedule = false,
    /// Where the label sits: the passband's centre for SSB, as the Kiwi's
    /// page places it. 0 = at FrequencyHz.
    int LabelHz = 0)
{
    public int DisplayHz => LabelHz == 0 ? FrequencyHz : LabelHz;
}

/// The Kiwi's three label databases; its owner sets one as the default.
public enum KiwiDxDatabase { Stored = 0, EiBi = 1, Community = 2 }

public static class KiwiDxProtocol
{
    public static string Request(KiwiDxDatabase database, double lowHz, double highHz, int zoom, int width) =>
        string.Create(CultureInfo.InvariantCulture,
            $"SET MARKER db={(int)database} min={lowHz / 1000:F3} max={highHz / 1000:F3} zoom={zoom} width={width} eibi_types_mask=0xffffffff filter_tod=1 anti_clutter=1");

    /// The JSON of a "MSG mkr=…" frame, taken as sent (else null): each string
    /// in it is percent-encoded on its own, so decoding the whole value first
    /// (as ParseMessage does) could put a bare quote into it.
    public static string? MarkerPayload(ReadOnlySpan<byte> frame)
    {
        const int Head = 4; // "MSG" and its separator byte
        ReadOnlySpan<byte> prefix = "mkr="u8;
        if (frame.Length <= Head + prefix.Length || !frame.StartsWith("MSG"u8) || !frame[Head..].StartsWith(prefix))
        {
            return null;
        }
        return Encoding.UTF8.GetString(frame[(Head + prefix.Length)..]);
    }

    private const int TypeMask = 0x1f0;
    private const int TypeShift = 4;
    private const int EiBiBase = 0x100;
    private const int OffScheduleFlag = 0x10000;
    private const int Mode16Flag = 0x40000;

    /// The Kiwi's modes_lc, in the order its flags number them.
    private static readonly string[] ModeNames =
        ["am", "amn", "usb", "lsb", "cw", "cwn", "nbfm", "iq", "drm",
         "usn", "lsn", "sam", "sau", "sal", "sas", "qam", "nnfm", "amw"];

    /// Null when the payload isn't a label list (a label-step reply, or
    /// garbage). An empty list is a real answer: nothing in view.
    public static List<KiwiDxLabel>? Parse(string payload, KiwiDxDatabase database)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0 || Int(root[0], "t") != 4)
            {
                return null;
            }
            var labels = new List<KiwiDxLabel>();
            foreach (var entry in root.EnumerateArray().Skip(1))
            {
                if (Int(entry, "g") is not { } id || Int(entry, "fl") is not { } flags
                    || !entry.TryGetProperty("f", out var f) || f.ValueKind != JsonValueKind.Number
                    || f.GetDouble() is not (> 0 and < 1e8))
                {
                    continue;
                }
                var modeIndex = (flags & 0xf) | ((flags & Mode16Flag) != 0 ? 16 : 0);
                var mode = modeIndex < ModeNames.Length ? ModeNames[modeIndex] : "";
                var type = flags & TypeMask;
                var isEiBi = database == KiwiDxDatabase.EiBi;
                var hz = (int)Math.Round(f.GetDouble() * 1000, MidpointRounding.AwayFromZero);
                labels.Add(new KiwiDxLabel(
                    id, hz, Decoded(entry, "i"), Decoded(entry, "n"), KiwiMode(mode),
                    (isEiBi ? Math.Max(type - EiBiBase, 0) : type) >> TypeShift,
                    isEiBi, (flags & OffScheduleFlag) != 0,
                    hz + LabelOffset(mode, Int(entry, "lo") ?? 0, Int(entry, "hi") ?? 0)));
            }
            return labels;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int? Int(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

    private static string Decoded(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return "";
        }
        var text = value.GetString() ?? "";
        return Uri.UnescapeDataString(text).Replace("\\n", "\n").Trim();
    }

    private static KiwiSdrMode? KiwiMode(string name) => name switch
    {
        "usb" or "usn" => KiwiSdrMode.Usb,
        "lsb" or "lsn" => KiwiSdrMode.Lsb,
        "cw" or "cwn" => KiwiSdrMode.Cw,
        "nbfm" or "nnfm" => KiwiSdrMode.Fm,
        "am" or "amn" or "amw" or "sam" or "sau" or "sal" or "sas" or "qam" or "drm" => KiwiSdrMode.Am,
        _ => null,
    };

    /// The entry's own passband, else the Kiwi page's default for the mode.
    private static int LabelOffset(string mode, int low, int high)
    {
        var sign = mode switch { "usb" or "usn" => 1, "lsb" or "lsn" => -1, _ => 0 };
        if (sign == 0)
        {
            return 0;
        }
        return low != 0 || high != 0 ? (low + high) / 2 : sign * 1500;
    }

    /// The label database a load_cfg names as the receiver's default.
    public static KiwiDxDatabase? DefaultDatabase(string configJson)
    {
        try
        {
            using var document = JsonDocument.Parse(configJson);
            return Int(document.RootElement, "dx_default_db") is { } value && value is >= 0 and <= 2
                ? (KiwiDxDatabase)value
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// The colour names of a load_dxcfg/load_dxcomm_cfg type list, by type
    /// index.
    public static List<string>? TypeColors(string configJson)
    {
        try
        {
            using var document = JsonDocument.Parse(configJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("dx_type", out var types)
                || types.ValueKind != JsonValueKind.Array || types.GetArrayLength() == 0)
            {
                return null;
            }
            return types.EnumerateArray()
                .Select(t => t.ValueKind == JsonValueKind.Object && t.TryGetProperty("color", out var c)
                             && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "")
                .ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// The Kiwi page's fixed colours for the EiBi database's types.
    public static readonly IReadOnlyList<string> EiBiColors =
    [
        "cyan", "hsl(300,100%,80%)", "deepSkyBlue", "silver", "hsl(50,100%,70%)", "peachPuff",
        "mediumAquaMarine", "hsl(270,100%,80%)", "hsl(180,100%,80%)", "hsl(70,100%,45%)",
        "springGreen", "hsl(0,100%,75%)",
    ];
}

/// A CSS colour as the Kiwi's configuration writes them: a name it uses,
/// "#rgb", "#rrggbb" or "hsl(h,s%,l%)".
public readonly record struct KiwiCssColor(byte R, byte G, byte B)
{
    private static readonly Dictionary<string, int> Named = new()
    {
        ["aqua"] = 0x00FFFF, ["aquamarine"] = 0x7FFFD4, ["black"] = 0x000000, ["blue"] = 0x0000FF,
        ["coral"] = 0xFF7F50, ["cyan"] = 0x00FFFF, ["darkturquoise"] = 0x00CED1, ["deepskyblue"] = 0x00BFFF,
        ["fuchsia"] = 0xFF00FF, ["gold"] = 0xFFD700, ["gray"] = 0x808080, ["green"] = 0x008000,
        ["grey"] = 0x808080, ["hotpink"] = 0xFF69B4, ["khaki"] = 0xF0E68C, ["lavender"] = 0xE6E6FA,
        ["lightblue"] = 0xADD8E6, ["lightcoral"] = 0xF08080, ["lightcyan"] = 0xE0FFFF,
        ["lightgreen"] = 0x90EE90, ["lightgrey"] = 0xD3D3D3, ["lightgray"] = 0xD3D3D3,
        ["lightpink"] = 0xFFB6C1, ["lightsalmon"] = 0xFFA07A, ["lightskyblue"] = 0x87CEFA,
        ["lightyellow"] = 0xFFFFE0, ["lime"] = 0x00FF00, ["magenta"] = 0xFF00FF,
        ["mediumaquamarine"] = 0x66CDAA, ["orange"] = 0xFFA500, ["orchid"] = 0xDA70D6,
        ["peachpuff"] = 0xFFDAB9, ["pink"] = 0xFFC0CB, ["plum"] = 0xDDA0DD, ["purple"] = 0x800080,
        ["red"] = 0xFF0000, ["salmon"] = 0xFA8072, ["silver"] = 0xC0C0C0, ["skyblue"] = 0x87CEEB,
        ["springgreen"] = 0x00FF7F, ["tan"] = 0xD2B48C, ["turquoise"] = 0x40E0D0, ["violet"] = 0xEE82EE,
        ["wheat"] = 0xF5DEB3, ["white"] = 0xFFFFFF, ["yellow"] = 0xFFFF00, ["yellowgreen"] = 0x9ACD32,
    };

    private static KiwiCssColor FromHex(int hex) => new((byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);

    /// Null for anything else; the caller picks a fallback.
    public static KiwiCssColor? Parse(string css)
    {
        var text = css.Trim().ToLowerInvariant();
        if (Named.TryGetValue(text, out var named))
        {
            return FromHex(named);
        }
        if (text.StartsWith('#'))
        {
            var digits = text[1..];
            if (digits.Length == 3)
            {
                digits = string.Concat(digits.Select(c => $"{c}{c}"));
            }
            return digits.Length == 6 && int.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
                ? FromHex(value)
                : null;
        }
        if (!text.StartsWith("hsl(", StringComparison.Ordinal))
        {
            return null;
        }
        var parts = new List<double>();
        foreach (var part in text[4..].Split([',', ')', '%', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                parts.Add(number);
            }
        }
        if (parts.Count != 3)
        {
            return null;
        }
        var h = parts[0] % 360 / 360;
        var s = Math.Clamp(parts[1] / 100, 0, 1);
        var l = Math.Clamp(parts[2] / 100, 0, 1);
        var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p = 2 * l - q;
        byte Channel(double offset)
        {
            var t = h + offset;
            if (t < 0) { t += 1; }
            if (t > 1) { t -= 1; }
            var v = t < 1.0 / 6 ? p + (q - p) * 6 * t
                : t < 0.5 ? q
                : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6
                : p;
            return (byte)Math.Round(Math.Clamp(v, 0, 1) * 255, MidpointRounding.AwayFromZero);
        }
        return new KiwiCssColor(Channel(1.0 / 3), Channel(0), Channel(-1.0 / 3));
    }
}

/// The labels in view, the DX Labels switch and the Kiwi's colours. Used from
/// the UI thread only.
public sealed class KiwiDxLabelStore
{
    private readonly Action<bool> _save;
    private List<string> _storedColors = [];
    private List<string> _communityColors = [];

    public KiwiDxLabelStore(bool enabled, Action<bool> save)
    {
        Enabled = enabled;
        _save = save;
    }

    public bool Enabled { get; private set; }
    public IReadOnlyList<KiwiDxLabel> Labels { get; private set; } = [];
    public KiwiDxDatabase Database { get; private set; } = KiwiDxDatabase.Stored;
    /// Bumped when the Kiwi says its list changed: ask again.
    public int Generation { get; private set; }
    /// Bumped with anything the label strip draws.
    public int Version { get; private set; }
    public event Action? Changed;

    private void Raise()
    {
        Version++;
        Changed?.Invoke();
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled == Enabled)
        {
            return;
        }
        Enabled = enabled;
        _save(enabled);
        if (!enabled)
        {
            Labels = [];
        }
        Raise();
    }

    public void Clear()
    {
        if (Labels.Count > 0)
        {
            Labels = [];
            Raise();
        }
    }

    public void SetDatabase(KiwiDxDatabase database)
    {
        Database = database;
        Generation++;
        Raise();
    }

    public void SetColors(List<string> colors, bool community)
    {
        if (community) { _communityColors = colors; } else { _storedColors = colors; }
        Raise();
    }

    public void MarkStale()
    {
        Generation++;
        Raise();
    }

    public void Receive(string payload)
    {
        if (!Enabled || KiwiDxProtocol.Parse(payload, Database) is not { } parsed || parsed.SequenceEqual(Labels))
        {
            return;
        }
        Labels = parsed;
        Raise();
    }

    /// The label's colour, as the Kiwi's page would draw it.
    public KiwiCssColor ColorFor(KiwiDxLabel label)
    {
        IReadOnlyList<string> list = label.IsEiBi ? KiwiDxProtocol.EiBiColors
            : Database == KiwiDxDatabase.Community ? _communityColors : _storedColors;
        var name = label.TypeIndex >= 0 && label.TypeIndex < list.Count ? list[label.TypeIndex] : "";
        return KiwiCssColor.Parse(name) ?? new KiwiCssColor(255, 255, 255);
    }
}

/// Where each label goes on the strip: rows of tags centred on their
/// frequencies. A label that fits on no row keeps only its tick, and is named
/// by the tag that covers it.
public static class KiwiDxLabelLayout
{
    public sealed record Tag(KiwiDxLabel Label, DxCluster.DxSpotLayout.Box? Box, double X, List<KiwiDxLabel> Covered);

    public const double RowHeight = 14;
    public const int Rows = 3;
    public const double Height = (RowHeight + 1) * Rows + 1;
    private const double Gap = 3;
    public const int MaxCharacters = 18;

    public static string Title(KiwiDxLabel label)
    {
        if (label.Name.Length == 0)
        {
            return "·";
        }
        return label.Name.Length <= MaxCharacters ? label.Name : label.Name[..(MaxCharacters - 1)] + "…";
    }

    /// Stations on the air get their places before off-schedule ones; else in
    /// the Kiwi's own (frequency) order.
    public static List<Tag> Place(IReadOnlyList<KiwiDxLabel> labels, Func<int, double> x, double width,
                                  double charWidth = 5.8)
    {
        var order = Enumerable.Range(0, labels.Count).OrderBy(i => labels[i].IsOffSchedule).ThenBy(i => i);
        var taken = Enumerable.Range(0, Rows).Select(_ => new List<DxCluster.DxSpotLayout.Box>()).ToArray();
        var boxes = new DxCluster.DxSpotLayout.Box?[labels.Count];
        foreach (var index in order)
        {
            var centre = x(labels[index].DisplayHz);
            if (centre < 0 || centre > width)
            {
                continue;
            }
            var tagWidth = Title(labels[index]).Length * charWidth + 8;
            var left = Math.Min(Math.Max(centre - tagWidth / 2, 0), Math.Max(width - tagWidth, 0));
            for (var row = 0; row < Rows; row++)
            {
                var box = new DxCluster.DxSpotLayout.Box(left, row * (RowHeight + 1), tagWidth, RowHeight);
                var padded = box with { X = box.X - Gap / 2, Width = box.Width + Gap };
                if (!taken[row].Any(t => t.Intersects(padded)))
                {
                    taken[row].Add(padded);
                    boxes[index] = box;
                    break;
                }
            }
        }
        var tags = new List<Tag>();
        for (var i = 0; i < labels.Count; i++)
        {
            var centre = x(labels[i].DisplayHz);
            if (centre >= 0 && centre <= width)
            {
                tags.Add(new Tag(labels[i], boxes[i], centre, boxes[i] is null ? [] : [labels[i]]));
            }
        }
        foreach (var hidden in tags.Where(t => t.Box is null))
        {
            tags.FirstOrDefault(t => t.Box is { } b && hidden.X >= b.X && hidden.X <= b.Right)?.Covered.Add(hidden.Label);
        }
        return tags;
    }

    /// "WWV · 10000.00 kHz · time signals", one line per label.
    public static string Detail(IEnumerable<KiwiDxLabel> labels) => string.Join("\n", labels.Select(label =>
    {
        var text = $"{label.Name} · {(label.FrequencyHz / 1000.0).ToString("F2", CultureInfo.InvariantCulture)} kHz";
        return label.Notes.Length == 0 ? text : $"{text} · {label.Notes}";
    }));
}
