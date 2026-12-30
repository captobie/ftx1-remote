using FTX1RemoteWindows.Services;
using NAudio.Wave;
using Xunit;

namespace FTX1RemoteWindows.Tests;

public sealed class RecordingsTests : IDisposable
{
    private readonly string _before = Recordings.Directory;
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-recordings-test").FullName;

    public RecordingsTests() => Recordings.Directory = Path.Combine(_folder, "own");

    public void Dispose()
    {
        Recordings.Directory = _before;
        Directory.Delete(_folder, recursive: true);
    }

    private static string Record(string label, int blocks = 10)
    {
        var recorder = new AudioRecorder();
        recorder.Start(label);
        for (var i = 0; i < blocks; i++)
        {
            recorder.Ingest([.. Enumerable.Repeat(0.5f, 4410)], 44_100);
        }
        return recorder.Stop()!;
    }

    [Fact]
    public void WhatIsRecordedCanBeReadBack()
    {
        var path = Record(Recordings.Label(14_074_000, "USB"));
        Assert.EndsWith(" 14.074.000 USB.wav", path);
        using (var file = new WaveFileReader(path))
        {
            Assert.Equal((44_100, 1, 16), (file.WaveFormat.SampleRate, file.WaveFormat.Channels, file.WaveFormat.BitsPerSample));
            Assert.Equal(1, file.TotalTime.TotalSeconds, 3);
            Assert.Equal(0.5f, file.ReadNextSampleFrame()[0], 3);
        }
        var recording = Assert.Single(Recordings.List());
        Assert.Equal(1, recording.Duration.TotalSeconds, 3);
    }

    [Fact]
    public void WithoutAudioNothingIsLeft()
    {
        var recorder = new AudioRecorder();
        recorder.Start("");
        Assert.True(recorder.IsRecording);
        Assert.Null(recorder.Stop());
        Assert.False(recorder.IsRecording);
        Assert.Empty(Recordings.List());
    }

    [Fact]
    public void RenameAndExportNeverReplaceAFile()
    {
        Record("a");
        Record("b");
        var (b, a) = (Recordings.List().Single(r => r.Name.EndsWith(" b")), Recordings.List().Single(r => r.Name.EndsWith(" a")));
        Assert.NotNull(Recordings.Rename(a, b.Name));
        Assert.NotNull(Recordings.Rename(a, "  "));
        Assert.Null(Recordings.Rename(a, "40/m net.wav"));
        Assert.Contains(Recordings.List(), r => r.Name == "40-m net");

        var folder = Directory.CreateDirectory(Path.Combine(_folder, "export")).FullName;
        Assert.Equal(1, Recordings.Export([b], folder));
        Assert.Equal(1, Recordings.Export([b], folder));
        Assert.Equal(2, Directory.GetFiles(folder).Length);
        Assert.True(Recordings.Delete(b));
        Assert.Single(Recordings.List());
    }
}
