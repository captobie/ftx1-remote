using System.Text.Json;
using System.Text.Json.Serialization;
using FTX1Remote.Desktop.Appearance;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.CwKey;

namespace FTX1Remote.Desktop;

/// One receiver's sound. The defaults are the Windows app's.
public sealed class ChannelAudio
{
    public double Volume { get; set; } = 0.8;
    public double SquelchThreshold { get; set; } = 0.015;
    public bool Muted { get; set; }
}

/// Versions before 0.23.
public enum DesktopTheme { System, Light, Dark }

/// Where the radio's USB is: on another computer, or on this one.
public enum RadioConnection { Remote, Local, Hub }

/// This app's settings, ~/.config/ftx1-remote/settings.json. Saved whenever one
/// changes.
public sealed class DesktopSettings
{
    /// The computer the radio is connected to: a name or an address.
    public string Host { get; set; } = "";
    /// Taken at Connect.
    public RadioConnection Connection { get; set; }
    /// Local: the radio's first serial port, "" for the one that is plugged in; and its
    /// CAT-1 RATE.
    public string RadioPort { get; set; } = "";
    public const int DefaultBaudRate = 115_200;
    internal static readonly int[] BaudRates = [4_800, 9_600, 19_200, 38_400, 115_200];
    public int BaudRate { get; set; } = DefaultBaudRate;
    public double WindowWidth { get; set; } = 1000;
    public double WindowHeight { get; set; } = 700;
    /// The step of the frequency entry's arrows.
    public int FrequencyStepHz { get; set; } = 1_000;
    /// What each meter shows while its side transmits.
    /// The Integrated View, and its transmit meter.
    public IntegratedData Integrated { get; set; } = new();
    public MeterSelection IntegratedMeter { get; set; } = MeterSelection.Po;
    public MeterSelection MainMeter { get; set; } = MeterSelection.Po;
    public MeterSelection SubMeter { get; set; } = MeterSelection.Po;
    /// The radio's left and right audio against MAIN and SUB: it can't be read
    /// back, so what the swaps did is remembered.
    public bool AudioChannelsSwapped { get; set; }
    public ChannelAudio MainAudio { get; set; } = new();
    public ChannelAudio SubAudio { get; set; } = new();
    /// ALSA's name for the chosen output, "" for the system default; and what it is
    /// called, to show while it is unplugged.
    public string OutputDevice { get; set; } = "";
    public string OutputDeviceName { get; set; } = "";
    /// The same for the PTT's microphone.
    public string MicrophoneDevice { get; set; } = "";
    public string MicrophoneDeviceName { get; set; } = "";
    /// A PrivilegeChoice: "us.general", "itu.region1"…, or "off" for just the
    /// amateur bands. Enable Transmit isn't saved: it is off at every start.
    public string License { get; set; } = PrivilegeChoice.Off;
    /// The operator's own table, for "custom".
    public PrivilegeProfile CustomLicense { get; set; } = new("Custom", []);

    /// How long the squelch stays open after a signal ends.
    public double SquelchTailSeconds { get; set; } = SquelchGate.DefaultHangSeconds;
    /// Read once, from an older version's file. An older version would refuse a theme's name
    /// here, and with it the whole file.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DesktopTheme? Theme { get; set; }
    /// One of ThemePresets.Names.
    public string ThemeName { get; set; } = ThemePresets.Auto;
    /// Null: the theme's.
    public DigitFont? DigitFont { get; set; }
    public ButtonValueColor? DigitColor { get; set; }
    public SMeterStyle MeterStyle { get; set; }
    /// The Windows app's ranges and defaults.
    internal const int MinPollMs = 100, MaxPollMs = 5_000, MaxSlowPollEvery = 60;
    public int PollIntervalMs { get; set; } = 500;
    public int SlowPollEvery { get; set; } = 10;

    /// Which sections of the main window are open.
    public bool ShowsMenu { get; set; }
    public bool ShowsFilter { get; set; }
    public bool ShowsScope { get; set; }
    /// Which of the two the SCOPE section shows.
    public ScopeDisplayMode ScopeMode { get; set; }
    public bool PausesWaterfallOnTransmit { get; set; } = true;

    /// The HOME button's frequency for each group, by HomeBand.Name; only the changed ones.
    public Dictionary<string, long> HomeFrequencies { get; set; } = new();

    public long HomeFrequencyHz(HomeBand band) =>
        HomeFrequencies.TryGetValue(band.Name, out var hz) && hz >= band.LowHz && hz <= band.HighHz ? hz : band.FrequencyHz;

    public void SetHomeFrequencyHz(HomeBand band, long hz)
    {
        if (hz == band.FrequencyHz)
        {
            HomeFrequencies.Remove(band.Name);
        }
        else
        {
            HomeFrequencies[band.Name] = hz;
        }
    }

    /// The WPSD hotspot's name or address, "" for none; and whether the boxes show its
    /// C4FM caller and reflector. The panel works either way.
    public string HotspotHost { get; set; } = "";
    public bool ShowsHotspotCaller { get; set; } = true;
    public const string DefaultHotspotUser = "pi-star";
    public string HotspotUser { get; set; } = "";
    /// Not in this file, which may be shown to someone when looking for a fault.
    [JsonIgnore]
    public PrivateFile HotspotPassword => new(Path.Combine(Path.GetDirectoryName(_path) ?? "", "wpsd-password"));

    /// The SDR window's, and the operator's own receivers.
    public LocalSdrData Sdr { get; set; } = new();
    /// With both a KiwiSDR and an RTL-SDR, the SDR window uses the latter.
    public bool SdrIsRtl { get; set; }
    /// Another station than the operator's own, "" for theirs; the one last picked from the
    /// list or Favorites; and the saved ones.
    public string SdrStationHost { get; set; } = "";
    public WebSdrFavorite? SdrPicked { get; set; }
    public List<WebSdrFavorite> SdrFavorites { get; set; } = [];
    public string? SdrDirectoryETag { get; set; }
    /// The Stations window shows websdr.org rather than the KiwiSDRs.
    public bool ShowsWebSdrStations { get; set; }
    /// A KiwiSDR in this app's own view rather than as its web page, and what the pages' own
    /// switches say; the other view's are in Sdr.
    public bool SdrNativeKiwi { get; set; } = true;
    public bool SdrPageFollowsRig { get; set; } = true;
    public bool SdrPageTunesRig { get; set; } = true;
    public bool SdrPageMuted { get; set; }
    public bool SdrPageMutesOnTransmit { get; set; } = true;
    public bool ShowsSdrStationsOnMap { get; set; }
    [JsonIgnore]
    public PrivateFile KiwiPassword => new(Path.Combine(Path.GetDirectoryName(_path) ?? "", "kiwi-password"));

    /// The operator's own, for the macros and the log.
    public string Callsign { get; set; } = "";
    public string GridSquare { get; set; } = "";
    public CwReceiverSettings Cw { get; set; } = new();
    public CwSenderSettings CwSend { get; set; } = new();
    public FTX1RemoteWindows.Services.Ft8.Ft8Settings Ft8 { get; set; } = new();
    public FTX1RemoteWindows.Services.Digi.DigiSettings Digi { get; set; } = new();
    /// The microphone is the PTT's, so the one in here isn't used.
    public FTX1RemoteWindows.Services.FreeDv.FreeDvData FreeDv { get; set; } = new();
    public AprsSettings Aprs { get; set; } = new();
    public bool ShowsDigiSend { get; set; } = true;
    public bool ShowsDigiLog { get; set; } = true;
    /// Which parts of the CW window are open.
    public bool ShowsCwSend { get; set; } = true;
    public bool ShowsCwLog { get; set; } = true;

    public WavelogSettings Wavelog { get; set; } = new();
    [JsonIgnore]
    public PrivateFile WavelogToken => new(Path.Combine(Path.GetDirectoryName(_path) ?? "", "wavelog-token"));

    public CwKeySettings CwKey { get; set; } = new() { UseMidi = true };

    /// A newer version's settings survive being saved by this one.
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; set; }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private string _path = "";

    /// Never throws: a file that can't be read is set aside, not overwritten.
    public static DesktopSettings Load(string path)
    {
        var settings = new DesktopSettings();
        try
        {
            if (File.Exists(path))
            {
                settings = JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(path), Options) ?? settings;
            }
        }
        catch (JsonException ex)
        {
            AppLog.Write($"settings: {path} isn't valid, kept as {path}.bad: {ex.Message}");
            try
            {
                File.Move(path, path + ".bad", overwrite: true);
            }
            catch (Exception move) when (move is IOException or UnauthorizedAccessException)
            {
                AppLog.Write($"settings: can't rename it: {move.Message}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write($"settings: can't read {path}: {ex.Message}");
        }
        settings.Host ??= "";
        settings.RadioPort ??= "";
        if (!BaudRates.Contains(settings.BaudRate))
        {
            settings.BaudRate = DefaultBaudRate;
        }
        if (settings.Theme is { } old)
        {
            (settings.ThemeName, settings.Theme) = (ThemePresets.FromLegacy((int)old), null);
        }
        settings.ThemeName ??= ThemePresets.Auto;
        settings.License = PrivilegeChoice.Normalize(settings.License);
        settings.CustomLicense ??= new("Custom", []);
        settings.CustomLicense.Name ??= "Custom";
        settings.CustomLicense.Segments = [.. (settings.CustomLicense.Segments ?? []).Where(segment => segment is { Emissions: not null })];
        settings.HomeFrequencies ??= new();
        settings.HotspotHost ??= "";
        settings.HotspotUser ??= "";
        settings.MainAudio ??= new();
        settings.SubAudio ??= new();
        settings.CwKey ??= new() { UseMidi = true };
        settings.Cw ??= new();
        settings.CwSend ??= new();
        settings.Ft8 ??= new();
        settings.Digi ??= new();
        settings.FreeDv ??= new();
        settings.Aprs ??= new();
        settings.Sdr ??= new();
        settings.Integrated ??= new();
        settings.Sdr.Mend();
        settings.Aprs.Mend();
        settings.FreeDv.ReporterMessage ??= "";
        settings.Digi.Macros?.RemoveAll(macro => macro is not { Label: not null, Text: not null });
        settings.CwSend.Macros?.RemoveAll(macro => macro is not { Label: not null, Text: not null });
        settings.Wavelog ??= new();
        settings.Wavelog.Url ??= "";
        settings.Wavelog.RadioName ??= "";
        settings.Wavelog.StationId ??= "";
        settings.Wavelog.StationName ??= "";
        settings.Wavelog.StationCallsign ??= "";
        if (settings.Wavelog.TunePort is < 1024 or > 65535)
        {
            settings.Wavelog.TunePort = WavelogSettings.DefaultTunePort;
        }
        settings.Callsign ??= "";
        settings.GridSquare ??= "";
        settings.SdrStationHost ??= "";
        settings.SdrFavorites = [.. (settings.SdrFavorites ?? []).Where(f => f is { HostPort: not null, Name: not null, Location: not null })];
        settings.OutputDevice ??= "";
        settings.OutputDeviceName ??= "";
        settings.MicrophoneDevice ??= "";
        settings.MicrophoneDeviceName ??= "";
        settings.SquelchTailSeconds = Math.Clamp(settings.SquelchTailSeconds, 0.3, 5);
        settings.PollIntervalMs = Math.Clamp(settings.PollIntervalMs, MinPollMs, MaxPollMs);
        settings.SlowPollEvery = Math.Clamp(settings.SlowPollEvery, 1, MaxSlowPollEvery);
        if (settings.ScopeMode != ScopeDisplayMode.Oscilloscope)
        {
            settings.ScopeMode = ScopeDisplayMode.Waterfall;
        }
        settings._path = path;
        return settings;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            // Written beside it first, so a crash can't leave half a file.
            var temporary = _path + ".new";
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, Options));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write($"settings: can't save {_path}: {ex.Message}");
        }
    }
}
