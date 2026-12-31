namespace FTX1Remote.Desktop;

/// Where this app keeps its files, by the XDG rules: XDG_CONFIG_HOME, XDG_DATA_HOME and
/// XDG_CACHE_HOME, else ~/.config, ~/.local/share and ~/.cache.
internal static class DesktopFolders
{
    private const string Name = "ftx1-remote";

    public static string Config => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), Name);

    public static string Data => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), Name);

    /// The map's pictures; they can be fetched again.
    public static string Tiles => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } cache && Path.IsPathRooted(cache)
            ? cache : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache"), Name, "tiles");
}
