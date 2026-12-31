using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// Settings → APRS. The defaults and limits are the Windows app's.
public sealed class AprsSettings
{
    public const long DefaultFrequencyHz = 144_390_000;
    public const int DefaultTolerance = 5_000, MinTolerance = 100, MaxTolerance = 100_000;
    public const int DefaultKept = 1_000, MinKept = 10, MaxKept = 100_000;

    public bool Decodes { get; set; }
    public long FrequencyHz { get; set; } = DefaultFrequencyHz;
    public int ToleranceHz { get; set; } = DefaultTolerance;
    public int MaxStations { get; set; } = DefaultKept;
    public int MaxMessages { get; set; } = DefaultKept;

    public bool Transmits { get; set; }
    public int Ssid { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public int Ambiguity { get; set; }
    public string Symbol { get; set; } = AprsTransmitSettings.DefaultSymbol;
    public string Comment { get; set; } = "";
    public string Path { get; set; } = AprsTransmitSettings.DefaultPath;
    public int BeaconMinutes { get; set; }
    public bool AutoAck { get; set; } = true;
    public double LevelDb { get; set; } = AprsTransmitSettings.DefaultLevelDb;
    public int TxDelayMs { get; set; } = AprsTransmitSettings.DefaultTxDelayMs;
    /// The last message's number, so they don't repeat soon.
    public int MessageCounter { get; set; }

    /// Whether a receiver on this frequency is decoded. Also asked on the audio thread.
    public bool IsActive(long? hz) => Decodes && hz is { } f and > 0 && Math.Abs(f - FrequencyHz) <= ToleranceHz;

    /// A file edited by hand can say anything.
    internal void Mend()
    {
        FrequencyHz = FrequencyHz > 0 ? FrequencyHz : DefaultFrequencyHz;
        ToleranceHz = Math.Clamp(ToleranceHz, MinTolerance, MaxTolerance);
        MaxStations = Math.Clamp(MaxStations, MinKept, MaxKept);
        MaxMessages = Math.Clamp(MaxMessages, MinKept, MaxKept);
        BeaconMinutes = AprsTransmitSettings.BeaconChoices.Contains(BeaconMinutes) ? BeaconMinutes : 0;
        MessageCounter = Math.Max(0, MessageCounter);
        Symbol ??= AprsTransmitSettings.DefaultSymbol;
        Comment ??= "";
        Path ??= AprsTransmitSettings.DefaultPath;
    }
}

/// The settings as Core's APRS code asks for them.
internal sealed class AprsConfig(DesktopSettings settings) : IAprsTransmitConfig
{
    private AprsSettings Aprs => settings.Aprs;
    public bool Enabled => Aprs.Transmits;
    public int Ssid => Aprs.Ssid;
    public double? Latitude => Aprs.Latitude;
    public double? Longitude => Aprs.Longitude;
    public int Ambiguity => Aprs.Ambiguity;
    public string Symbol => Aprs.Symbol;
    public string Comment => Aprs.Comment;
    public string Path => Aprs.Path;
    public int BeaconMinutes => Aprs.BeaconMinutes;
    public bool AutoAck => Aprs.AutoAck;
    public double LevelDb => Aprs.LevelDb;
    public int TxDelayMs => Aprs.TxDelayMs;
    public string StationCallsign => settings.Callsign;

    public int NextMessageNumber()
    {
        Aprs.MessageCounter = Aprs.MessageCounter % 99_999 + 1;
        settings.Save();
        return Aprs.MessageCounter;
    }
}
