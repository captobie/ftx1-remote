namespace FTX1RemoteWindows.Services;

/// Where this program keeps its settings, log, histories and caches:
/// %LOCALAPPDATA%\FTX1RemoteWindows (on Linux ~/.local/share/FTX1RemoteWindows).
public static class AppFolder
{
    /// Debug builds: another folder, so a test run (RigRecorder) can't touch
    /// the operator's own settings and histories.
    public const string DebugOverrideVariable = "FTX1REMOTE_DATA_FOLDER";

    public static readonly string Path = Locate();

    public static string File(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    private static string Locate()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable(DebugOverrideVariable) is { Length: > 0 } folder)
        {
            return folder;
        }
#endif
        return System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FTX1RemoteWindows");
    }
}
