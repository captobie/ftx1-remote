using System.Text.Json;
using System.Text.Json.Serialization;
using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services.Hub;

/// The Mac hub's state push, `{"type":"state","state":{…}}` —
/// Sources/FTX1Core/Networking/WireMessage.swift's RigStatePush. The iPad
/// decodes it with Swift's synthesized Codable, so the shapes here are
/// copied from Swift, not designed: see Tests/WireFixtures/README.md for the
/// ones that are easy to get wrong. Compiled into the test project too
/// (Apps/Windows/FTX1RemoteWindows.Tests), so keep it free of WinUI types.
public sealed class RigStatePushWire
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "state";

    [JsonPropertyName("state")]
    public RigStateWire State { get; set; } = new();
}

/// RigState.swift's RigState, field for field. The non-nullable properties
/// are the ones Swift requires (`frequencyHz`, `mode`, `ptt`,
/// `lastUpdated`, `aprsActive`, `aprsSubActive`, `transmitEnabled`): a push
/// missing any of them fails to decode on the iPad, which then sits on
/// "Connecting…". Every other field is left out when null, as Swift does.
public sealed class RigStateWire
{
    [JsonPropertyName("frequencyHz")] public long FrequencyHz { get; set; }
    /// RigMode raw values ("USB", "PKTUSB", "FM-D", "C4FM", "UNKNOWN"…).
    [JsonPropertyName("mode")] public string Mode { get; set; } = "UNKNOWN";
    [JsonPropertyName("band")] public string? Band { get; set; }
    [JsonPropertyName("powerWatts")] public double? PowerWatts { get; set; }
    [JsonPropertyName("swr")] public double? Swr { get; set; }
    [JsonPropertyName("highSWR")] public bool? HighSwr { get; set; }
    [JsonPropertyName("ptt")] public bool Ptt { get; set; }
    /// Seconds since 2001-01-01T00:00:00Z (Swift's default Date coding).
    [JsonPropertyName("lastUpdated")] public double LastUpdated { get; set; }
    [JsonPropertyName("secondaryFrequencyHz")] public long? SecondaryFrequencyHz { get; set; }
    [JsonPropertyName("secondaryMode")] public string? SecondaryMode { get; set; }
    [JsonPropertyName("powerLevel")] public double? PowerLevel { get; set; }
    [JsonPropertyName("breakIn")] public bool? BreakIn { get; set; }
    [JsonPropertyName("keyerEnabled")] public bool? KeyerEnabled { get; set; }
    [JsonPropertyName("cwSpeedWpm")] public int? CwSpeedWpm { get; set; }
    [JsonPropertyName("cwPitchHz")] public int? CwPitchHz { get; set; }
    [JsonPropertyName("bkDelayMs")] public int? BkDelayMs { get; set; }
    [JsonPropertyName("cwSpot")] public bool? CwSpot { get; set; }
    [JsonPropertyName("moniLevel")] public int? MoniLevel { get; set; }
    /// 0 stopped, 1 recording, 2 playing.
    [JsonPropertyName("cwMessageStatus")] public int? CwMessageStatus { get; set; }
    [JsonPropertyName("procEnabled")] public bool? ProcEnabled { get; set; }
    [JsonPropertyName("moniEnabled")] public bool? MoniEnabled { get; set; }
    [JsonPropertyName("lockEnabled")] public bool? LockEnabled { get; set; }
    [JsonPropertyName("fineTuningMode")] public int? FineTuningMode { get; set; }
    [JsonPropertyName("tunerTuning")] public bool? TunerTuning { get; set; }
    [JsonPropertyName("moxEnabled")] public bool? MoxEnabled { get; set; }
    [JsonPropertyName("attEnabled")] public bool? AttEnabled { get; set; }
    [JsonPropertyName("preampMode")] public int? PreampMode { get; set; }
    [JsonPropertyName("tunerEnabled")] public bool? TunerEnabled { get; set; }
    [JsonPropertyName("displayContrast")] public int? DisplayContrast { get; set; }
    [JsonPropertyName("displayDimmer")] public int? DisplayDimmer { get; set; }
    [JsonPropertyName("displayLevel")] public double? DisplayLevel { get; set; }
    [JsonPropertyName("displayPeak")] public int? DisplayPeak { get; set; }
    [JsonPropertyName("displayMarker")] public bool? DisplayMarker { get; set; }
    [JsonPropertyName("displayColor")] public int? DisplayColor { get; set; }
    [JsonPropertyName("micGain")] public int? MicGain { get; set; }
    [JsonPropertyName("amcLevel")] public int? AmcLevel { get; set; }
    [JsonPropertyName("voxEnabled")] public bool? VoxEnabled { get; set; }
    [JsonPropertyName("voxGain")] public int? VoxGain { get; set; }
    [JsonPropertyName("voxDelayMs")] public int? VoxDelayMs { get; set; }
    [JsonPropertyName("smeterDb")] public double? SmeterDb { get; set; }
    [JsonPropertyName("subSmeterDb")] public double? SubSmeterDb { get; set; }
    [JsonPropertyName("singleReceive")] public bool? SingleReceive { get; set; }
    [JsonPropertyName("audioChannelsSwapped")] public bool? AudioChannelsSwapped { get; set; }
    [JsonPropertyName("txMeters")] public TxMetersWire? TxMeters { get; set; }
    [JsonPropertyName("dnfEnabled")] public bool? DnfEnabled { get; set; }
    [JsonPropertyName("agcMode")] public int? AgcMode { get; set; }
    [JsonPropertyName("micEQEnabled")] public bool? MicEqEnabled { get; set; }
    [JsonPropertyName("procLevel")] public int? ProcLevel { get; set; }
    /// MAIN's; `narrowEnabled` is the selected filter side's.
    [JsonPropertyName("mainNarrowEnabled")] public bool? MainNarrowEnabled { get; set; }
    [JsonPropertyName("vhfPreampEnabled")] public bool? VhfPreampEnabled { get; set; }
    [JsonPropertyName("uhfPreampEnabled")] public bool? UhfPreampEnabled { get; set; }
    [JsonPropertyName("nbLevel")] public int? NbLevel { get; set; }
    [JsonPropertyName("dnrLevel")] public int? DnrLevel { get; set; }
    [JsonPropertyName("filterWidthIndex")] public int? FilterWidthIndex { get; set; }
    [JsonPropertyName("ifShiftHz")] public int? IfShiftHz { get; set; }
    [JsonPropertyName("mainClarifier")] public ClarifierWire? MainClarifier { get; set; }
    [JsonPropertyName("subClarifier")] public ClarifierWire? SubClarifier { get; set; }
    [JsonPropertyName("notchEnabled")] public bool? NotchEnabled { get; set; }
    [JsonPropertyName("notchHz")] public int? NotchHz { get; set; }
    [JsonPropertyName("contourEnabled")] public bool? ContourEnabled { get; set; }
    [JsonPropertyName("contourHz")] public int? ContourHz { get; set; }
    [JsonPropertyName("apfEnabled")] public bool? ApfEnabled { get; set; }
    [JsonPropertyName("apfHz")] public int? ApfHz { get; set; }
    [JsonPropertyName("narrowEnabled")] public bool? NarrowEnabled { get; set; }
    [JsonPropertyName("narrowWidthHz")] public int? NarrowWidthHz { get; set; }
    /// 0 MAIN, 1 SUB.
    [JsonPropertyName("filterSide")] public int? FilterSide { get; set; }
    [JsonPropertyName("antSelect")] public int? AntSelect { get; set; }
    [JsonPropertyName("txwEnabled")] public bool? TxwEnabled { get; set; }
    [JsonPropertyName("splitEnabled")] public bool? SplitEnabled { get; set; }
    /// 0 MAIN, 1 SUB.
    [JsonPropertyName("txSide")] public int? TxSide { get; set; }
    [JsonPropertyName("squelchType")] public int? SquelchType { get; set; }
    [JsonPropertyName("subSquelchType")] public int? SubSquelchType { get; set; }
    [JsonPropertyName("ctcssToneIndex")] public int? CtcssToneIndex { get; set; }
    [JsonPropertyName("dcsCodeIndex")] public int? DcsCodeIndex { get; set; }
    [JsonPropertyName("repeaterShiftMode")] public int? RepeaterShiftMode { get; set; }
    [JsonPropertyName("aprsBeaconType")] public int? AprsBeaconType { get; set; }
    [JsonPropertyName("fmChannelStep")] public int? FmChannelStep { get; set; }
    [JsonPropertyName("c4fmCallsign")] public string? C4fmCallsign { get; set; }
    [JsonPropertyName("c4fmReflector")] public string? C4fmReflector { get; set; }
    [JsonPropertyName("aprsActive")] public bool AprsActive { get; set; }
    [JsonPropertyName("aprsLastCallsign")] public string? AprsLastCallsign { get; set; }
    [JsonPropertyName("aprsSubActive")] public bool AprsSubActive { get; set; }
    [JsonPropertyName("aprsSubLastCallsign")] public string? AprsSubLastCallsign { get; set; }
    [JsonPropertyName("vfoMemoryMode")] public VfoMemoryModeWire? VfoMemoryMode { get; set; }
    [JsonPropertyName("memoryChannel")] public int? MemoryChannel { get; set; }
    [JsonPropertyName("memoryChannelTag")] public string? MemoryChannelTag { get; set; }
    [JsonPropertyName("subVfoMemoryMode")] public VfoMemoryModeWire? SubVfoMemoryMode { get; set; }
    [JsonPropertyName("subMemoryChannel")] public int? SubMemoryChannel { get; set; }
    [JsonPropertyName("subMemoryChannelTag")] public string? SubMemoryChannelTag { get; set; }
    /// "stopped" / "scanning" / "paused".
    [JsonPropertyName("memoryScan")] public string? MemoryScan { get; set; }
    /// 0 MAIN, 1 SUB.
    [JsonPropertyName("memoryScanSide")] public int? MemoryScanSide { get; set; }
    [JsonPropertyName("transmitEnabled")] public bool TransmitEnabled { get; set; }
    /// Not in Swift, whose decoder leaves it alone, and never sent by the Mac: whether the
    /// radio answers the hub. False while it is off, unplugged or out of the hub's reach.
    [JsonPropertyName("radioAnswers")] public bool? RadioAnswers { get; set; }

    public RigStateWire Copy() => (RigStateWire)MemberwiseClone();
}

/// ClarifierState (Clarifier.swift): one side's clarifier.
public sealed record ClarifierWire
{
    [JsonPropertyName("offsetHz")] public int OffsetHz { get; set; }
    [JsonPropertyName("rxOn")] public bool RxOn { get; set; }
    [JsonPropertyName("txOn")] public bool TxOn { get; set; }

    public static ClarifierWire? From(ClarifierState? state) =>
        state is null ? null : new ClarifierWire { OffsetHz = state.OffsetHz, RxOn = state.RxOn, TxOn = state.TxOn };

    public ClarifierState ToState() => new(OffsetHz, RxOn, TxOn);
}

/// TXMeterReadings (MeterSelection.swift): raw RM values, 0-255.
public sealed record TxMetersWire
{
    [JsonPropertyName("comp")] public int? Comp { get; set; }
    [JsonPropertyName("alc")] public int? Alc { get; set; }
    [JsonPropertyName("idd")] public int? Idd { get; set; }
    [JsonPropertyName("vdd")] public int? Vdd { get; set; }
}

/// VFOMemoryMode in Swift's synthesized enum-with-payload coding:
/// `{"vfo":{}}`, `{"memory":{}}` or `{"other":{"rawP2":n}}`.
[JsonConverter(typeof(VfoMemoryModeWireConverter))]
public sealed record VfoMemoryModeWire(int RawP2)
{
    /// The raw "VM" P2: 0 VFO, 11 Memory, anything else `other`.
    public static VfoMemoryModeWire FromRawP2(int rawP2) => new(rawP2);
}

public sealed class VfoMemoryModeWireConverter : JsonConverter<VfoMemoryModeWire>
{
    public override VfoMemoryModeWire Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("vfoMemoryMode: expected an object");
        }
        foreach (var property in root.EnumerateObject())
        {
            switch (property.Name)
            {
                case "vfo":
                    return new VfoMemoryModeWire(0);
                case "memory":
                    return new VfoMemoryModeWire(11);
                case "other":
                    return new VfoMemoryModeWire(property.Value.GetProperty("rawP2").GetInt32());
            }
        }
        throw new JsonException("vfoMemoryMode: no vfo/memory/other key");
    }

    public override void Write(Utf8JsonWriter writer, VfoMemoryModeWire value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        switch (value.RawP2)
        {
            case 0:
                writer.WriteStartObject("vfo");
                writer.WriteEndObject();
                break;
            case 11:
                writer.WriteStartObject("memory");
                writer.WriteEndObject();
                break;
            default:
                writer.WriteStartObject("other");
                writer.WriteNumber("rawP2", value.RawP2);
                writer.WriteEndObject();
                break;
        }
        writer.WriteEndObject();
    }
}

/// What the hub's state needs from outside Models/RigState: values that
/// live elsewhere (the session's FR/ST/FT reads, the APRS indicator),
/// the Enable Transmit switch and the swap tracker.
public sealed record HubStateExtras(
    bool TransmitEnabled,
    bool? AudioChannelsSwapped = null,
    bool? SingleReceive = null,
    bool? SplitEnabled = null,
    bool? TxSideSub = null,
    bool AprsActive = false,
    string? AprsLastCallsign = null,
    bool AprsSubActive = false,
    string? AprsSubLastCallsign = null,
    bool? RadioAnswers = null);

public static class HubWire
{
    /// Swift's reference date, 2001-01-01T00:00:00Z.
    public static readonly DateTimeOffset ReferenceDate = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static double SwiftDate(DateTimeOffset date) => (date - ReferenceDate).TotalSeconds;

    public static string Serialize(RigStatePushWire push) => JsonSerializer.Serialize(push, JsonOptions);

    public static RigStatePushWire? Deserialize(string json) => JsonSerializer.Deserialize<RigStatePushWire>(json, JsonOptions);

    /// The list pushes and menu replies (HubListWire.cs), same options.
    public static string Serialize<T>(T message) => JsonSerializer.Serialize(message, JsonOptions);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonOptions);

    public static DateTimeOffset FromSwiftDate(double seconds) => ReferenceDate.AddSeconds(seconds);
}

/// Models/RigState (+ <see cref="HubStateExtras"/>) → the wire. A field this
/// app has no value for is left out rather than guessed: `cwMessageStatus`
/// (the CW page's PLAY/RECORD are the app's own recorder, not the rig's
/// "RI" P3) is never sent.
public static class RigStateWireMapper
{
    public static RigStatePushWire Push(RigState s, HubStateExtras x) => new() { State = From(s, x) };

    public static RigStateWire From(RigState s, HubStateExtras x)
    {
        // C4FM isn't a RigMode case here; it's tracked beside the mode.
        // Main's mode is required on the wire, so an unread one is UNKNOWN
        // (Swift's own placeholder case) rather than a made-up mode.
        var mode = s.MainIsC4fm == true ? "C4FM" : s.Mode?.RawValue() ?? "UNKNOWN";
        var subMode = s.SubIsC4fm == true ? "C4FM" : s.SubMode?.RawValue();
        return new RigStateWire
        {
            FrequencyHz = s.FrequencyHz,
            Mode = mode,
            Band = s.FrequencyHz > 0 ? BandPlan.BandContaining(s.FrequencyHz)?.Name : null,
            PowerWatts = s.PowerWatts,
            Swr = s.Swr,
            HighSwr = s.HighSwr,
            Ptt = s.Ptt,
            LastUpdated = HubWire.SwiftDate(s.LastUpdated),
            SecondaryFrequencyHz = s.SecondaryFrequencyHz,
            SecondaryMode = subMode,
            PowerLevel = s.PowerLevel,
            BreakIn = s.BreakIn,
            KeyerEnabled = s.KeyerEnabled,
            CwSpeedWpm = s.CwSpeedWpm,
            CwPitchHz = s.CwPitchHz,
            BkDelayMs = s.BkDelayMs,
            CwSpot = s.CwSpot,
            MoniLevel = s.MoniLevel,
            MoxEnabled = s.MoxEnabled,
            AttEnabled = s.AttEnabled,
            PreampMode = s.PreampMode,
            TunerEnabled = s.TunerEnabled,
            DisplayContrast = s.DisplayContrast,
            DisplayDimmer = s.DisplayDimmer,
            DisplayLevel = s.DisplayLevel,
            DisplayPeak = s.DisplayPeak,
            DisplayMarker = s.DisplayMarker,
            DisplayColor = s.DisplayColor,
            MicGain = s.MicGain,
            AmcLevel = s.AmcLevel,
            VoxEnabled = s.VoxEnabled,
            CwMessageStatus = s.CwMessageStatus,
            ProcEnabled = s.ProcEnabled,
            MoniEnabled = s.MoniEnabled,
            LockEnabled = s.LockEnabled,
            FineTuningMode = s.FineTuningMode,
            TunerTuning = s.TunerTuning,
            VoxGain = s.VoxGain,
            VoxDelayMs = s.VoxDelayMs,
            SmeterDb = s.SmeterDb,
            SubSmeterDb = s.SubSmeterDb,
            SingleReceive = x.SingleReceive,
            AudioChannelsSwapped = x.AudioChannelsSwapped,
            TxMeters = s.TxMeters is { } tx
                ? new TxMetersWire { Comp = tx.Comp, Alc = tx.Alc, Idd = tx.Idd, Vdd = tx.Vdd }
                : null,
            DnfEnabled = s.DnfEnabled,
            AgcMode = s.AgcMode,
            MicEqEnabled = s.MicEqEnabled,
            ProcLevel = s.ProcLevel,
            MainNarrowEnabled = s.MainNarrowEnabled,
            VhfPreampEnabled = s.VhfPreampEnabled,
            UhfPreampEnabled = s.UhfPreampEnabled,
            NbLevel = s.NbLevel,
            DnrLevel = s.DnrLevel,
            FilterWidthIndex = s.FilterWidthIndex,
            IfShiftHz = s.IfShiftHz,
            MainClarifier = ClarifierWire.From(s.MainClarifier),
            SubClarifier = ClarifierWire.From(s.SubClarifier),
            NotchEnabled = s.NotchEnabled,
            NotchHz = s.NotchHz,
            ContourEnabled = s.ContourEnabled,
            ContourHz = s.ContourHz,
            ApfEnabled = s.ApfEnabled,
            ApfHz = s.ApfHz,
            NarrowEnabled = s.NarrowEnabled,
            NarrowWidthHz = s.NarrowWidthHz,
            FilterSide = (int)s.FilterSide,
            AntSelect = s.AntSelect,
            TxwEnabled = s.TxwEnabled,
            SplitEnabled = x.SplitEnabled,
            TxSide = x.TxSideSub is { } sub ? (sub ? 1 : 0) : null,
            SquelchType = s.SquelchType,
            SubSquelchType = s.SubSquelchType,
            CtcssToneIndex = s.CtcssToneIndex,
            DcsCodeIndex = s.DcsCodeIndex,
            RepeaterShiftMode = s.RepeaterShiftMode,
            AprsBeaconType = s.AprsBeaconType,
            FmChannelStep = s.FmChannelStep,
            C4fmCallsign = s.C4fmCallsign,
            C4fmReflector = s.C4fmReflector,
            AprsActive = x.AprsActive,
            AprsLastCallsign = x.AprsActive ? x.AprsLastCallsign : null,
            AprsSubActive = x.AprsSubActive,
            AprsSubLastCallsign = x.AprsSubActive ? x.AprsSubLastCallsign : null,
            VfoMemoryMode = s.VfoMemoryRaw is { } vm ? VfoMemoryModeWire.FromRawP2(vm) : null,
            MemoryChannel = s.MemoryChannel,
            MemoryChannelTag = s.MemoryChannelTag,
            SubVfoMemoryMode = s.SubVfoMemoryRaw is { } svm ? VfoMemoryModeWire.FromRawP2(svm) : null,
            SubMemoryChannel = s.SubMemoryChannel,
            SubMemoryChannelTag = s.SubMemoryChannelTag,
            MemoryScan = s.MemoryScan switch
            {
                MemoryScanState.Stopped => "stopped",
                MemoryScanState.Scanning => "scanning",
                MemoryScanState.Paused => "paused",
                _ => null,
            },
            MemoryScanSide = s.MemoryScan is null ? null : s.MemoryScanSub ? 1 : 0,
            TransmitEnabled = x.TransmitEnabled,
            RadioAnswers = x.RadioAnswers,
        };
    }

    /// The other way, for a hub's client; what <see cref="HubStateExtras"/> holds is the
    /// caller's. A mode this app doesn't know counts as unread.
    public static void Apply(RigStateWire w, RigState s)
    {
        s.MainIsC4fm = w.Mode == HubMode.Unknown ? null : w.Mode == HubMode.C4fm;
        s.Mode = RigModeExtensions.FromRawValue(w.Mode);
        s.SubIsC4fm = w.SecondaryMode is null or HubMode.Unknown ? null : w.SecondaryMode == HubMode.C4fm;
        s.SubMode = w.SecondaryMode is { } subMode ? RigModeExtensions.FromRawValue(subMode) : null;
        s.Band = w.Band;
        s.LastUpdated = HubWire.FromSwiftDate(w.LastUpdated);
        s.TxMeters = w.TxMeters is { } tx ? new TxMeterReadings(Comp: tx.Comp, Alc: tx.Alc, Idd: tx.Idd, Vdd: tx.Vdd) : null;
        s.MainClarifier = w.MainClarifier?.ToState();
        s.SubClarifier = w.SubClarifier?.ToState();
        s.FilterSide = w.FilterSide == 1 ? FilterSide.Sub : FilterSide.Main;
        s.VfoMemoryRaw = w.VfoMemoryMode?.RawP2;
        s.SubVfoMemoryRaw = w.SubVfoMemoryMode?.RawP2;
        s.MemoryScan = w.MemoryScan switch
        {
            "stopped" => MemoryScanState.Stopped,
            "scanning" => MemoryScanState.Scanning,
            "paused" => MemoryScanState.Paused,
            _ => null,
        };
        s.MemoryScanSub = w.MemoryScanSide == 1;
        s.FrequencyHz = w.FrequencyHz;
        s.PowerWatts = w.PowerWatts;
        s.Swr = w.Swr;
        s.HighSwr = w.HighSwr;
        s.Ptt = w.Ptt;
        s.SecondaryFrequencyHz = w.SecondaryFrequencyHz;
        s.PowerLevel = w.PowerLevel;
        s.BreakIn = w.BreakIn;
        s.KeyerEnabled = w.KeyerEnabled;
        s.CwSpeedWpm = w.CwSpeedWpm;
        s.CwPitchHz = w.CwPitchHz;
        s.BkDelayMs = w.BkDelayMs;
        s.CwSpot = w.CwSpot;
        s.MoniLevel = w.MoniLevel;
        s.MoxEnabled = w.MoxEnabled;
        s.AttEnabled = w.AttEnabled;
        s.PreampMode = w.PreampMode;
        s.TunerEnabled = w.TunerEnabled;
        s.DisplayContrast = w.DisplayContrast;
        s.DisplayDimmer = w.DisplayDimmer;
        s.DisplayLevel = w.DisplayLevel;
        s.DisplayPeak = w.DisplayPeak;
        s.DisplayMarker = w.DisplayMarker;
        s.DisplayColor = w.DisplayColor;
        s.MicGain = w.MicGain;
        s.AmcLevel = w.AmcLevel;
        s.VoxEnabled = w.VoxEnabled;
        s.CwMessageStatus = w.CwMessageStatus;
        s.ProcEnabled = w.ProcEnabled;
        s.MoniEnabled = w.MoniEnabled;
        s.LockEnabled = w.LockEnabled;
        s.FineTuningMode = w.FineTuningMode;
        s.TunerTuning = w.TunerTuning;
        s.VoxGain = w.VoxGain;
        s.VoxDelayMs = w.VoxDelayMs;
        s.SmeterDb = w.SmeterDb;
        s.SubSmeterDb = w.SubSmeterDb;
        s.DnfEnabled = w.DnfEnabled;
        s.AgcMode = w.AgcMode;
        s.MicEqEnabled = w.MicEqEnabled;
        s.ProcLevel = w.ProcLevel;
        s.MainNarrowEnabled = w.MainNarrowEnabled;
        s.VhfPreampEnabled = w.VhfPreampEnabled;
        s.UhfPreampEnabled = w.UhfPreampEnabled;
        s.NbLevel = w.NbLevel;
        s.DnrLevel = w.DnrLevel;
        s.FilterWidthIndex = w.FilterWidthIndex;
        s.IfShiftHz = w.IfShiftHz;
        s.NotchEnabled = w.NotchEnabled;
        s.NotchHz = w.NotchHz;
        s.ContourEnabled = w.ContourEnabled;
        s.ContourHz = w.ContourHz;
        s.ApfEnabled = w.ApfEnabled;
        s.ApfHz = w.ApfHz;
        s.NarrowEnabled = w.NarrowEnabled;
        s.NarrowWidthHz = w.NarrowWidthHz;
        s.AntSelect = w.AntSelect;
        s.TxwEnabled = w.TxwEnabled;
        s.SquelchType = w.SquelchType;
        s.SubSquelchType = w.SubSquelchType;
        s.CtcssToneIndex = w.CtcssToneIndex;
        s.DcsCodeIndex = w.DcsCodeIndex;
        s.RepeaterShiftMode = w.RepeaterShiftMode;
        s.AprsBeaconType = w.AprsBeaconType;
        s.FmChannelStep = w.FmChannelStep;
        s.C4fmCallsign = w.C4fmCallsign;
        s.C4fmReflector = w.C4fmReflector;
        s.MemoryChannel = w.MemoryChannel;
        s.MemoryChannelTag = w.MemoryChannelTag;
        s.SubMemoryChannel = w.SubMemoryChannel;
        s.SubMemoryChannelTag = w.SubMemoryChannelTag;
    }
}
