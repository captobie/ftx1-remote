using System.Text.Json;
using System.Text.Json.Serialization;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// This app's settings, ~/.config/ftx1-remote/settings.json. Saved whenever one
/// changes.
public sealed class DesktopSettings
{
    /// The computer the radio is connected to: a name or an address.
    public string Host { get; set; } = "";
    public double WindowWidth { get; set; } = 1000;
    public double WindowHeight { get; set; } = 700;

    /// A newer version's settings survive being saved by this one.
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; set; }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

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
