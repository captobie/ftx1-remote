namespace FTX1RemoteWindows.Services;

/// An <see cref="AppLog"/> destination that appends timestamped lines to a
/// file, so a problem seen without a debugger attached can be read
/// afterwards — the counterpart of the Mac's os.Logger lines in Console.app.
///
/// Past <paramref name="maxBytes"/> the file is moved to "<path>.1" (replacing
/// the previous one) and a fresh one started, so it can't grow without
/// bound. Safe to call from any thread. Never throws: a failed write is
/// dropped.
public sealed class FileLog(string path, long maxBytes = 2 * 1024 * 1024)
{
    private readonly object _gate = new();

    public void Write(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {message}{Environment.NewLine}";
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var info = new FileInfo(path);
                if (info.Exists && info.Length > maxBytes)
                {
                    try
                    {
                        File.Move(path, path + ".1", overwrite: true);
                    }
                    catch
                    {
                        // Held open by something else (a virus scanner):
                        // keep writing here, and move it at the next line.
                    }
                }
                File.AppendAllText(path, line);
            }
            catch
            {
                // Best-effort, like AppSettings.Save.
            }
        }
    }
}
