using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using FTX1RemoteWindows.Services;

namespace FTX1RemoteWindows.Tests;

/// Keeps AppLog's lines in memory, so the tests can read them and don't write
/// to the user's app.log.
internal static class TestAppLog
{
    public static ConcurrentQueue<string> Lines { get; } = new();

    [ModuleInitializer]
    internal static void Install() => AppLog.SetDestination(Lines.Enqueue);
}
