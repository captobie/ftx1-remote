using System.Globalization;

namespace FTX1RemoteWindows.Models;

/// The groups a profile's settings fall into — the Apply dialog's checkboxes,
/// in this order. Port of Swift's ProfileGroup.
public enum ProfileGroup
{
    /// VFO/memory mode, frequency, mode, split, TX side, clarifier.
    Operating,
    /// The MENU grid's and knobs' settings. The rig keeps several of these
    /// per band and mode, so a profile holds them as they were then.
    Functions,
    Radio, Cw, Operation, Display, Extensions, AprsSetting, AprsBeacon, AprsFilter,
}

/// How a setting's raw value reads on screen. Display only: a profile stores
/// and writes back the rig's own characters.
public abstract record ProfileValueFormat
{
    public sealed record OnOff : ProfileValueFormat;
    public sealed record Number(string? Unit = null) : ProfileValueFormat;
    public sealed record Names(string[] Values) : ProfileValueFormat;
    public sealed record Mode : ProfileValueFormat;
    public sealed record Frequency : ProfileValueFormat;
    public sealed record VfoMemory : ProfileValueFormat;
    public sealed record ClarifierSwitches : ProfileValueFormat;
    public sealed record KeyPitch : ProfileValueFormat;
    public sealed record DelayCode : ProfileValueFormat;
    public sealed record CtcssTone : ProfileValueFormat;
    public sealed record DcsCode : ProfileValueFormat;
    public sealed record Power : ProfileValueFormat;
    public sealed record Tuner : ProfileValueFormat;
    public sealed record Menu(DeepSettingItem Item) : ProfileValueFormat;
    /// "DA": contrast, brightness and LED brightness, two digits each.
    public sealed record Lcd : ProfileValueFormat;
    /// An "SS" scope setting: one code, then fixed zeros.
    public sealed record Scope(string[] Values) : ProfileValueFormat;
    public sealed record Raw : ProfileValueFormat;
}

/// One setting a profile holds. Id is the rig's read command; the rig
/// answers it with the same characters followed by the value, and writing
/// Id + value sets it (the few exceptions are in ProfileEngine).
public sealed record ProfileItem(string Id, ProfileGroup Group, string Label, ProfileValueFormat Format)
{
    /// Whether payload is something this setting can be set back to.
    public bool Accepts(string payload)
    {
        if (payload.Contains('?') || payload.Contains(';') || payload.Contains('\n'))
        {
            return false;
        }
        if (Format is ProfileValueFormat.Menu menu)
        {
            return menu.Item.ValueType is DeepSettingValueType.Text || payload.Length > 0;
        }
        // Everything else is digits, signs and a decimal point. A SUB side
        // without a notch answers e.g. "F35", which isn't a setting.
        if (payload.Length == 0 || !payload.All(c => "0123456789+-.ABCDEFHI".Contains(c)))
        {
            return false;
        }
        if (Id.StartsWith("BP", StringComparison.Ordinal))
        {
            return payload.All(char.IsAsciiDigit);
        }
        // "AC"'s last digit 3 is a tuning cycle, which keys the rig.
        if (Id == "AC")
        {
            return payload.Length == 3 && (payload.EndsWith('0') || payload.EndsWith('1'));
        }
        return true;
    }

    /// The value as it would be written: "GT" answers AUTO as 4, 5 or 6 (by
    /// what AUTO picked) but only takes 4.
    public string Normalized(string payload) =>
        Id.StartsWith("GT", StringComparison.Ordinal) && Int(payload) is > 4 ? "4" : payload;

    public string DisplayValue(string payload)
    {
        var number = Int(payload);
        var culture = CultureInfo.InvariantCulture;
        string Named(string[] names) => number is { } n && n >= 0 && n < names.Length ? names[n] : payload;
        switch (Format)
        {
            case ProfileValueFormat.OnOff:
                return number is { } flag ? (flag == 0 ? "OFF" : "ON") : payload;
            case ProfileValueFormat.Number format:
                var text = number?.ToString(culture)
                    ?? (double.TryParse(payload, NumberStyles.Float, culture, out var real) ? real.ToString("0.0#", culture) : payload);
                return format.Unit is null ? text : $"{text} {format.Unit}";
            case ProfileValueFormat.Names names:
                return Named(names.Values);
            case ProfileValueFormat.Mode:
                return ModeNames.GetValueOrDefault(payload, payload);
            case ProfileValueFormat.Frequency:
                return number is { } hz ? $"{hz / 1_000_000}.{hz / 1_000 % 1_000:000}.{hz % 1_000:000}" : payload;
            case ProfileValueFormat.VfoMemory:
                return payload == "00" ? "VFO" : payload == "11" ? "MEMORY" : payload;
            case ProfileValueFormat.ClarifierSwitches:
                return payload.Length >= 2
                    ? $"RX {(payload[0] == '1' ? "ON" : "OFF")}, TX {(payload[1] == '1' ? "ON" : "OFF")}"
                    : payload;
            case ProfileValueFormat.KeyPitch:
                return number is { } pitch ? $"{300 + pitch * 10} Hz" : payload;
            case ProfileValueFormat.DelayCode:
                return number is { } code && RigDelayCode.Milliseconds(code) is { } ms ? $"{ms} ms" : payload;
            case ProfileValueFormat.CtcssTone:
                return number is { } tone && RigCtcssTone.Hertz(tone) is { } toneHz
                    ? $"{toneHz.ToString("0.0", culture)} Hz"
                    : payload;
            case ProfileValueFormat.DcsCode:
                return Named(RigDcsCode.AllValues);
            case ProfileValueFormat.Power:
                // P1 (1 field head, 2 SPA-1) then watts.
                return payload.Length > 1 && Int(payload[1..]) is { } watts ? $"{watts} W" : payload;
            case ProfileValueFormat.Tuner:
                return payload.EndsWith('1') ? "ON" : "OFF";
            case ProfileValueFormat.Menu menu:
                return MenuValue(menu.Item, payload);
            case ProfileValueFormat.Lcd:
                return payload.Length == 8
                    ? string.Join(" / ", new[] { 2, 4, 6 }.Select(i => (Int(payload.Substring(i, 2)) ?? 0).ToString(culture)))
                    : payload;
            case ProfileValueFormat.Scope scope:
                var index = payload.Length > 0 ? "0123456789ABCDEF".IndexOf(payload[0]) : -1;
                return index >= 0 && index < scope.Values.Length ? scope.Values[index] : payload;
            default:
                return payload;
        }
    }

    private static int? Int(string text) =>
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static string MenuValue(DeepSettingItem item, string payload)
    {
        switch (item.ValueType, item.Decode(payload))
        {
            case (DeepSettingValueType.Toggle toggle, bool on):
                return on ? toggle.OnLabel : toggle.OffLabel;
            case (DeepSettingValueType.Enumeration enumeration, int index):
                return enumeration.Cases.Where(c => c.Index == index).Select(c => c.Label).FirstOrDefault() ?? payload;
            case (DeepSettingValueType.IntRange range, int value):
                return range.Unit is null ? $"{value}" : $"{value} {range.Unit}";
            case (DeepSettingValueType.SignedRange range, int value):
                return range.Unit is null ? $"{value}" : $"{value} {range.Unit}";
            case (DeepSettingValueType.Text, string text):
                return text.Trim();
            default:
                return payload;
        }
    }

    private static readonly Dictionary<string, string> ModeNames = new()
    {
        ["1"] = "LSB", ["2"] = "USB", ["3"] = "CW-U", ["4"] = "FM", ["5"] = "AM", ["6"] = "RTTY-L", ["7"] = "CW-L",
        ["8"] = "DATA-L", ["9"] = "RTTY-U", ["A"] = "DATA-FM", ["B"] = "FM-N", ["C"] = "DATA-U", ["D"] = "AM-N",
        ["E"] = "PSK", ["F"] = "DATA-FM-N", ["H"] = "C4FM-DN", ["I"] = "C4FM-VW",
    };
}

/// Every setting a profile holds, in the order they're written — port of
/// ProfileCatalog.swift, which is the source of truth (its reads were checked
/// against the rig).
///
/// Left out: actions (reset, format, ...), read-only items, memory channel
/// contents, keyer memories, MOX/PTT, and the CAT ports' rate, time-out and
/// stop-bit items, which could cut the app's own link to the rig.
public static class ProfileCatalog
{
    public static readonly ProfileItem[] Items;
    public static readonly Dictionary<string, ProfileItem> ById;

    static ProfileCatalog()
    {
        Items = [.. OperatingItems(), .. FunctionItems(), .. MenuItems()];
        ById = Items.ToDictionary(item => item.Id);
    }

    /// The SET menu's own name for a category; null for the two groups the
    /// app words itself.
    public static string? MenuName(ProfileGroup group) => group switch
    {
        ProfileGroup.Radio => "RADIO SETTING",
        ProfileGroup.Cw => "CW SETTING",
        ProfileGroup.Operation => "OPERATION SETTING",
        ProfileGroup.Display => "DISPLAY SETTING",
        ProfileGroup.Extensions => "EXTENSION SETTING",
        ProfileGroup.AprsSetting => "APRS SETTING",
        ProfileGroup.AprsBeacon => "APRS BEACON",
        ProfileGroup.AprsFilter => "APRS FILTER",
        _ => null,
    };

    /// Order matters: split before the dual display, a channel before the
    /// memory mode that needs it, frequency before mode (a frequency on
    /// another band brings that band's stored mode).
    private static ProfileItem[] OperatingItems()
    {
        static ProfileItem Item(string id, string label, ProfileValueFormat format) =>
            new(id, ProfileGroup.Operating, label, format);
        return
        [
            Item("ST", "SPLIT", new ProfileValueFormat.OnOff()),
            Item("FR", "RECEIVE", new ProfileValueFormat.Names(["DUAL", "SINGLE"])),
            Item("MC0", "MAIN MEMORY CH", new ProfileValueFormat.Number()),
            Item("VM0", "MAIN V/M", new ProfileValueFormat.VfoMemory()),
            Item("MC1", "SUB MEMORY CH", new ProfileValueFormat.Number()),
            Item("VM1", "SUB V/M", new ProfileValueFormat.VfoMemory()),
            Item("FT", "TX SIDE", new ProfileValueFormat.Names(["MAIN", "SUB"])),
            Item("FA", "MAIN FREQUENCY", new ProfileValueFormat.Frequency()),
            Item("MD0", "MAIN MODE", new ProfileValueFormat.Mode()),
            Item("FB", "SUB FREQUENCY", new ProfileValueFormat.Frequency()),
            Item("MD1", "SUB MODE", new ProfileValueFormat.Mode()),
            Item("CF000", "CLAR", new ProfileValueFormat.ClarifierSwitches()),
            Item("CF001", "CLAR OFFSET", new ProfileValueFormat.Number("Hz")),
        ];
    }

    private static List<ProfileItem> FunctionItems()
    {
        static ProfileItem Item(string id, string label, ProfileValueFormat format) =>
            new(id, ProfileGroup.Functions, label, format);
        // A setting each receiver has its own copy of: P1 0 MAIN, 1 SUB.
        static ProfileItem[] Both(string prefix, string suffix, string label, ProfileValueFormat format) =>
        [
            Item(prefix + "0" + suffix, "MAIN " + label, format),
            Item(prefix + "1" + suffix, "SUB " + label, format),
        ];
        var onOff = new ProfileValueFormat.OnOff();
        var number = new ProfileValueFormat.Number();
        var delay = new ProfileValueFormat.DelayCode();
        var raw = new ProfileValueFormat.Raw();

        var items = new List<ProfileItem> { Item("PC", "RF POWER", new ProfileValueFormat.Power()) };
        // NARROW before WIDTH: in AM/FM the width follows it.
        items.AddRange(Both("NA", "", "NARROW", onOff));
        items.AddRange(Both("SH", "", "WIDTH", number));
        items.AddRange(Both("IS", "", "SHIFT", new ProfileValueFormat.Number("Hz")));
        items.AddRange(Both("BP", "0", "NOTCH", onOff));
        items.AddRange(Both("BP", "1", "NOTCH FREQ (×10 Hz)", number));
        items.AddRange(Both("CO", "0", "CONTOUR", onOff));
        items.AddRange(Both("CO", "1", "CONTOUR FREQ", new ProfileValueFormat.Number("Hz")));
        items.AddRange(Both("CO", "2", "APF", onOff));
        items.AddRange(Both("CO", "3", "APF OFFSET", number));
        items.AddRange(
        [
            Item("RA0", "ATT", onOff),
            Item("PA0", "IPO/AMP (HF/50)", new ProfileValueFormat.Names(["IPO", "AMP1", "AMP2"])),
            Item("PA1", "PREAMP (VHF)", onOff),
            Item("PA2", "PREAMP (UHF)", onOff),
        ]);
        items.AddRange(Both("GT", "", "AGC", new ProfileValueFormat.Names(["OFF", "FAST", "MID", "SLOW", "AUTO", "AUTO", "AUTO"])));
        items.AddRange(Both("NL", "", "NB LEVEL", number));
        items.AddRange(Both("RL", "", "DNR LEVEL", number));
        items.AddRange(Both("BC", "", "DNF", onOff));
        items.AddRange(Both("AG", "", "AF GAIN", number));
        items.AddRange(Both("RG", "", "RF GAIN", number));
        items.AddRange(Both("SQ", "", "SQL LEVEL", number));
        items.AddRange(
        [
            Item("MG", "MIC GAIN", number),
            Item("AO", "AMC LEVEL", number),
            Item("PL", "PROC LEVEL", number),
            Item("PR0", "SPEECH PROC", onOff),
            Item("PR1", "MIC EQ", onOff),
            Item("VX", "VOX", onOff),
            Item("VG", "VOX GAIN", number),
            Item("VD", "VOX DELAY", delay),
            Item("ML0", "MONI", onOff),
            Item("ML1", "MONI LEVEL", number),
            Item("BI", "BK-IN", onOff),
            Item("SD", "BK-DELAY", delay),
            Item("KR", "KEYER", onOff),
            Item("KS", "KEY SPEED", new ProfileValueFormat.Number("WPM")),
            Item("KP", "CW PITCH", new ProfileValueFormat.KeyPitch()),
            Item("CS", "CW SPOT", onOff),
        ]);
        items.AddRange(Both("CT", "", "SQL TYPE", new ProfileValueFormat.Names(["OFF", "ENC", "TSQ", "DCS", "PR FREQ", "REV TONE"])));
        items.AddRange(Both("CN", "0", "TONE", new ProfileValueFormat.CtcssTone()));
        items.AddRange(Both("CN", "1", "DCS CODE", new ProfileValueFormat.DcsCode()));
        items.AddRange(Both("OS", "", "RPT SHIFT", new ProfileValueFormat.Names(["SIMPLEX", "+", "-", "ARS"])));
        items.AddRange(
        [
            Item("DA", "LCD CONTRAST/BRIGHTNESS/LED", new ProfileValueFormat.Lcd()),
            Item("SS00", "SCOPE SPEED", new ProfileValueFormat.Scope(["SLOW1", "SLOW2", "FAST1", "FAST2", "FAST3", "STOP"])),
            Item("SS01", "SCOPE PEAK", new ProfileValueFormat.Scope(["LV1", "LV2", "LV3", "LV4", "LV5"])),
            Item("SS02", "SCOPE MARKER", new ProfileValueFormat.Scope(["OFF", "ON"])),
            Item("SS03", "SCOPE COLOR", new ProfileValueFormat.Scope(Enumerable.Range(1, 11).Select(n => $"COLOR-{n}").ToArray())),
            Item("SS04", "SCOPE LEVEL", new ProfileValueFormat.Number("dB")),
            Item("SS05", "SCOPE SPAN", new ProfileValueFormat.Scope(["-", "-", "5 kHz", "10 kHz", "20 kHz", "50 kHz", "100 kHz", "200 kHz", "500 kHz", "1 MHz"])),
            Item("SS06", "SCOPE MODE", raw),
            Item("SS07", "AF-FFT/OSCILLOSCOPE", raw),
            Item("AC", "TUNER", new ProfileValueFormat.Tuner()),
            Item("MS", "METER", raw),
            Item("FN", "FINE TUNING", new ProfileValueFormat.Names(["OFF", "FINE", "FAST"])),
            Item("TS", "TXW", onOff),
        ]);
        return items;
    }

    private static IEnumerable<ProfileItem> MenuItems() =>
        DeepSettingsCatalog.Items
            .Where(item => item.ValueType is not (DeepSettingValueType.Momentary or DeepSettingValueType.ReadOnly)
                && !item.Label.StartsWith("CAT-", StringComparison.Ordinal)
                && item.P1 is >= 1 and <= 8)
            .OrderBy(item => item.P1).ThenBy(item => item.P2).ThenBy(item => item.P3)
            .Select(item => new ProfileItem(
                $"EX{item.P1:00}{item.P2:00}{item.P3:00}",
                ProfileGroup.Radio + (item.P1 - 1),
                $"{item.Tab} · {item.Label}",
                new ProfileValueFormat.Menu(item)));
}
