using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// A small secret in a file only this user can read.
public sealed class PrivateFile(string path)
{
    /// Empty when there is none.
    public string Read()
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write($"settings: can't read {path}: {ex.Message}");
            return "";
        }
    }

    /// Empty removes it. Throws IOException or UnauthorizedAccessException.
    public void Write(string text)
    {
        if (text.Length == 0)
        {
            File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".new";
        File.Delete(temporary);   // the mode is only used for a new file
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        using (var writer = new StreamWriter(temporary, options))
        {
            writer.Write(text);
        }
        File.Move(temporary, path, overwrite: true);
    }
}
