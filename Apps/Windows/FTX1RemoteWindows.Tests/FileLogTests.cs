using System.Text.RegularExpressions;
using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The Windows app's app.log writer (FTX1Remote.Core's FileLog.cs).
public sealed class FileLogTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ftx1-filelog-" + Guid.NewGuid().ToString("N"));

    private string LogPath => Path.Combine(_folder, "sub", "app.log");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void AppendsTimestampedLinesAndCreatesTheFolder()
    {
        var log = new FileLog(LogPath);
        log.Write("poll: one");
        log.Write("poll: two");
        var lines = File.ReadAllLines(LogPath);
        Assert.Equal(2, lines.Length);
        Assert.Matches(new Regex(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} \[\d+\] poll: one$"), lines[0]);
        Assert.EndsWith("poll: two", lines[1]);
    }

    [Fact]
    public void StartsAFreshFilePastTheLimit()
    {
        var log = new FileLog(LogPath, maxBytes: 10);
        log.Write("first");
        log.Write("second");
        log.Write("third");
        Assert.EndsWith("third", Assert.Single(File.ReadAllLines(LogPath)));
        Assert.EndsWith("second", Assert.Single(File.ReadAllLines(LogPath + ".1")));
    }

    [Fact]
    public void AFailedWriteIsDropped()
    {
        // The log's path is a folder, so every write fails.
        Directory.CreateDirectory(LogPath);
        new FileLog(LogPath).Write("lost");
    }
}
