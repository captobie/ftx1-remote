namespace FTX1Remote.Desktop;

/// Where this app keeps its files, by the XDG rules: XDG_CONFIG_HOME and
/// XDG_DATA_HOME, else ~/.config and ~/.local/share.
internal static class DesktopFolders
{
    private const string Name = "ftx1-remote";

    public static string Config => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), Name);

    public static string Data => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), Name);
}
