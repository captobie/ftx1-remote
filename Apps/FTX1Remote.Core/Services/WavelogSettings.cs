namespace FTX1RemoteWindows.Services;

/// Everything about Wavelog but its API token, which isn't kept with the settings.
public sealed class WavelogSettings
{
    public const string DefaultRadioName = "FTX-1";
    /// The one Wavelog's pages use when a radio has no CAT URL.
    public const int DefaultTunePort = 54321;

    /// Every logged QSO goes there too.
    public bool Enabled { get; set; }
    public string Url { get; set; } = "";
    public string StationId { get; set; } = "";
    public string StationName { get; set; } = "";
    public string StationCallsign { get; set; } = "";
    /// Wavelog is told the rig's frequency and mode, as the radio <see cref="RadioName"/>.
    public bool CatEnabled { get; set; }
    public string RadioName { get; set; } = "";
    /// A spot clicked in Wavelog tunes MAIN.
    public bool TuneEnabled { get; set; }
    public int TunePort { get; set; } = DefaultTunePort;

    /// Wavelog keys radios by name (at most 250 characters).
    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveRadioName => RadioName.Trim() is not { Length: > 0 } name ? DefaultRadioName : name.Length > 250 ? name[..250] : name;
}
