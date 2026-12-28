using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FTX1RemoteWindows.Services;

/// A saved snapshot of the rig's settings. The file (and Export/Import) is
/// this as JSON — the same on the Mac and Windows (RadioProfile.swift).
public sealed record RadioProfile
{
    public const int CurrentFormat = 1;

    [JsonPropertyName("format")]
    public int Format { get; init; } = CurrentFormat;

    [JsonPropertyName("id")]
    public Guid Id { get; init; } = Guid.NewGuid();

    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// Written without fractions of a second, which the Mac's ISO 8601
    /// reader doesn't take.
    [JsonPropertyName("created")]
    [JsonConverter(typeof(SecondsDateConverter))]
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;

    /// The rig's own characters by read command — see ProfileItem.
    [JsonPropertyName("values")]
    public required Dictionary<string, string> Values { get; init; }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        // Menu texts and names stay readable in the file.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static RadioProfile Decode(string json)
    {
        var profile = JsonSerializer.Deserialize<RadioProfile>(json, Options)
            ?? throw new JsonException("empty profile file");
        if (profile.Format > CurrentFormat || profile.Name is null || profile.Values is null)
        {
            throw new JsonException("newer or damaged profile file");
        }
        return profile;
    }

    public string Encoded() => JsonSerializer.Serialize(this, Options);

    private sealed class SecondsDateConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            DateTimeOffset.Parse(reader.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
    }
}

/// The saved profiles, one file each, and the settings as they were before
/// the last apply.
public sealed class ProfileStore
{
    private const string BackupName = "before-last-apply.json";

    private readonly string _directory;
    private readonly List<RadioProfile> _profiles = [];

    public ProfileStore(string? directory = null)
    {
        _directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FTX1RemoteWindows",
            "profiles");
        Reload();
    }

    /// Sorted by name.
    public IReadOnlyList<RadioProfile> Profiles => _profiles;

    public RadioProfile? Backup { get; private set; }

    private void Reload()
    {
        if (!Directory.Exists(_directory))
        {
            return;
        }
        foreach (var file in Directory.EnumerateFiles(_directory, "*.json"))
        {
            RadioProfile profile;
            try
            {
                profile = RadioProfile.Decode(File.ReadAllText(file));
            }
            catch (Exception ex) when (ex is JsonException or IOException or FormatException or UnauthorizedAccessException)
            {
                continue;
            }
            if (Path.GetFileName(file) == BackupName)
            {
                Backup = profile;
            }
            else
            {
                _profiles.Add(profile);
            }
        }
        Sort();
    }

    private void Sort() =>
        _profiles.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

    private string FileFor(Guid id) => Path.Combine(_directory, id.ToString("D").ToUpperInvariant() + ".json");

    private void Write(string path, RadioProfile profile)
    {
        Directory.CreateDirectory(_directory);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, profile.Encoded());
        File.Move(temporary, path, overwrite: true);
    }

    /// Adds the profile, or replaces the one with its id.
    public void Save(RadioProfile profile)
    {
        Write(FileFor(profile.Id), profile);
        _profiles.RemoveAll(p => p.Id == profile.Id);
        _profiles.Add(profile);
        Sort();
    }

    public void Delete(RadioProfile profile)
    {
        File.Delete(FileFor(profile.Id));
        _profiles.RemoveAll(p => p.Id == profile.Id);
    }

    public void SaveBackup(RadioProfile profile)
    {
        Write(Path.Combine(_directory, BackupName), profile);
        Backup = profile;
    }

    /// Adds a profile from an exported file, under a new id so it never
    /// replaces one already here.
    public void Import(string path) =>
        Save(RadioProfile.Decode(File.ReadAllText(path)) with { Id = Guid.NewGuid() });
}
