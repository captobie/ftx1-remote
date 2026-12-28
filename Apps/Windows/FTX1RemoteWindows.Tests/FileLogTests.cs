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
        // On Windows something else (a virus scanner) can hold a new file for
        // a moment; the move then waits for a later line, and none is lost.
        for (var i = 0; i < 100 && File.ReadAllLines(LogPath).Length > 1; i++)
        {
            Thread.Sleep(20);
            log.Write("third");
        }
        Assert.EndsWith("third", Assert.Single(File.ReadAllLines(LogPath)));
        Assert.Contains("second", string.Concat(File.ReadAllLines(LogPath + ".1")));
    }

    [Fact]
    public void KeepsWritingWhenTheFullFileCantBeMoved()
    {
        // A folder in the way, as a virus scanner holding the file would be.
        Directory.CreateDirectory(LogPath + ".1");
        var log = new FileLog(LogPath, maxBytes: 10);
        log.Write("first");
        log.Write("second");
        Assert.Equal(["first", "second"], File.ReadAllLines(LogPath).Select(l => l.Split(' ')[^1]));
        Directory.Delete(LogPath + ".1");
        log.Write("third");
        Assert.EndsWith("third", Assert.Single(File.ReadAllLines(LogPath)));
    }

    [Fact]
    public void AFailedWriteIsDropped()
    {
        // The log's path is a folder, so every write fails.
        Directory.CreateDirectory(LogPath);
        new FileLog(LogPath).Write("lost");
    }
}
