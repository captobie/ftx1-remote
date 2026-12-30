using System.Diagnostics;

namespace FTX1RemoteWindows.Services;

/// The program's diagnostic log, called from any thread. Every line goes to
/// the debugger's output and to the destination the program chose at startup:
/// a <see cref="FileLog"/> in the Windows app, standard output (the systemd
/// journal) in the Linux hub, memory in the tests. Until one is set, lines
/// reach only the debugger. Lines keep the Mac's os.Logger "category:
/// message" shape (e.g. "audio-routing: ...", "poll: ...").
///
/// Logging never throws: a destination's failure is dropped.
public static class AppLog
{
    private static volatile Action<string>? _destination;

    /// Call once, before anything logs. It must be safe to call from any thread.
    public static void SetDestination(Action<string> write) => _destination = write;

    public static void Write(string message)
    {
        Debug.WriteLine(message);
        try
        {
            _destination?.Invoke(message);
        }
        catch
        {
            // Best-effort.
        }
    }
}
