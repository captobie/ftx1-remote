using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using FTX1Remote.Desktop.Audio;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using NAudio.Wave;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// The SCOPE section, the spectrum in the filter display, and the recordings, on the
/// fake stream's 1 kHz tone. Nothing here makes a sound.
public sealed class ScopeTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;
    private readonly FakeAudioStream _stream = new();
    private readonly FakeOutput _output = new();

    public void Dispose()
    {
        _stream.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private Task RunAsync(Func<MainWindow, FakeRigctld, Task> test, Action<DesktopSettings>? prepare = null) => Ui.RunAsync(async () =>
    {
        using var radio = new FakeRigctld();
        radio.Rig.FrontPanel("main usb");
        var settings = DesktopSettings.Load(Path.Combine(_folder, "settings.json"));
        settings.Host = "127.0.0.1";
        settings.MainAudio.Muted = settings.SubAudio.Muted = true;   // only a recording is heard
        prepare?.Invoke(settings);
        var window = new MainWindow(settings, radio.Port, TimeSpan.FromMilliseconds(100), _output, _stream.Port, dataFolder: _folder);
        window.Session.Options.PollIntervalMs = () => 50;
        window.Height = 1000;
        window.Show();
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => window.Audio.IsStreaming && window.Session.State.Mode is not null, "the audio");
        try
        {
            await test(window, radio);
        }
        finally
        {
            window.Close();
            await Ui.UntilAsync(() => !window.IsVisible, "the window to close");
        }
    });

    private static int BrightestColumn(MainWindow window)
    {
        var row = window.Scope.Display.Pixels.Take(ScopeProcessor.BinCount).ToList();
        return Enumerable.Range(0, row.Count).MaxBy(x => (row[x] >> 16 & 255) + (row[x] >> 8 & 255));
    }

    private static bool IsBlank(MainWindow window) => window.Scope.Display.Pixels.All(p => p == unchecked((int)0xFF000000));

    [Fact]
    public Task TheSectionShowsTheAudioAndCostsNothingClosed() => RunAsync(async (window, radio) =>
    {
        Assert.False(window.Find<Panel>("ScopeSection").IsVisible);
        Assert.False(window.ScopeProcessor.DisplayEnabled);
        window.Click(window.Find<ToggleButton>("ScopeButton"));
        var scope = window.Scope;
        await Ui.UntilAsync(() => !IsBlank(window) && scope.Display.LastTrace is not null, "the waterfall");
        Assert.InRange(BrightestColumn(window), 61, 67);   // 1 kHz of 4
        Assert.Equal(1, scope.Display.Opacity);
        await Ui.UntilAsync(() => scope.Display.Pixels[ScopeProcessor.BinCount * 30 + BrightestColumn(window)] != unchecked((int)0xFF000000), "some rows");
        window.Picture("scope-waterfall");

        window.Click(scope.ZoomIn);
        Assert.Equal(1.25f, window.ScopeProcessor.WaterfallZoom);
        window.Click(scope.Oscilloscope);
        Assert.Equal("1.0x", scope.Zoom.Text);
        window.Click(scope.ZoomOut);
        Assert.Equal((1.25f, 0.8f), (window.ScopeProcessor.WaterfallZoom, window.ScopeProcessor.OscilloscopeZoom));
        await Task.Delay(100);
        window.Picture("scope-trace");

        window.Click(window.Find<ToggleButton>("ScopeButton"));
        Assert.False(window.ScopeProcessor.DisplayEnabled);
        Assert.True(IsBlank(window));
        var saved = DesktopSettings.Load(Path.Combine(_folder, "settings.json"));
        Assert.Equal((false, ScopeDisplayMode.Oscilloscope), (saved.ShowsScope, saved.ScopeMode));

        window.Click(window.Find<ToggleButton>("ScopeButton"));
        await Ui.UntilAsync(() => !IsBlank(window), "the waterfall again");
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => !window.Audio.IsRunning, "the end of the audio");
        await Ui.UntilAsync(() => IsBlank(window), "a clear scope");
        await Ui.UntilAsync(() => scope.Display.Opacity < 1, "a dim scope");
    });

    [Fact]
    public Task TheWaterfallStandsStillWhileTheRadioTransmits() => RunAsync(async (window, radio) =>
    {
        window.Click(window.Find<ToggleButton>("ScopeButton"));
        await Ui.UntilAsync(() => !IsBlank(window), "the waterfall");
        radio.Rig.FrontPanel("key");
        await Ui.UntilAsync(() => window.Session.State.Ptt, "the transmission");
        await Task.Delay(200);
        var trace = window.Scope.Display.LastTrace;
        var rows = window.Scope.Display.Pixels.ToArray();
        await Task.Delay(300);
        Assert.Equal(rows, window.Scope.Display.Pixels);
        Assert.NotSame(trace, window.Scope.Display.LastTrace);

        var pause = window.OpenSettings().PauseWaterfall;
        Assert.True(pause.IsChecked);
        pause.IsChecked = false;
        await Ui.UntilAsync(() => !rows.SequenceEqual(window.Scope.Display.Pixels), "new rows");
        Assert.False(DesktopSettings.Load(Path.Combine(_folder, "settings.json")).PausesWaterfallOnTransmit);
        radio.Rig.FrontPanel("unkey");
    });

    [Fact]
    public Task TheFilterDisplayShowsItsSidesSpectrum() => RunAsync(async (window, radio) =>
    {
        // The scope stays closed: the filter section is enough.
        window.Click(window.Find<ToggleButton>("FilterButton"));
        var display = window.Filter.GetVisualDescendants().OfType<FTX1Remote.Desktop.Controls.FilterDisplay>().Single();
        await Ui.UntilAsync(() => display.Spectrum.Length > 0, "MAIN's spectrum");
        Assert.InRange(Array.IndexOf(display.Spectrum, display.Spectrum.Max()) * 4000 / display.Spectrum.Length, 950, 1050);
        window.Picture("filter-spectrum");

        window.Click(window.Filter.GetVisualDescendants().OfType<ToggleButton>().Single(b => AutomationProperties.GetName(b) == Loc.F("filterPanel.filterX", "SUB")));
        await Ui.UntilAsync(() => window.Session.State.FilterSide == FilterSide.Sub && window.ScopeProcessor.SubSpectrumEnabled && display.Spectrum.Length > 0, "SUB's spectrum");
        window.Click(window.Find<ToggleButton>("FilterButton"));
        Assert.Empty(display.Spectrum);
        Assert.False(window.ScopeProcessor.DisplayEnabled);
    });

    [Fact]
    public Task RecordPlayRenameExportAndDelete() => RunAsync(async (window, radio) =>
    {
        window.Click(window.Find<ToggleButton>("MenuButton"));
        Button Cell(string top) => window.Menu.Buttons.Single(b => b.Cell.Top == top).Button;
        while (window.Menu.Buttons.All(b => b.Cell.Top != "RECORD"))
        {
            window.Click(Cell("▶"));
        }
        await Ui.UntilAsync(() => Cell("RECORD").IsEffectivelyEnabled, "RECORD");
        window.Click(window.Menu.Buttons.Single(b => b.Cell.Bottom() == "PLAY").Button);
        var list = window.RecordingsWindow!;
        list.Picture("recordings-empty");
        Assert.Empty(list.Shown);
        window.Click(Cell("RECORD"));
        await Ui.UntilAsync(() => list.Shown.Count == 1, "the row of the new recording");
        await RowAsync(list, Loc.S("recordingsWindow.play"), enabled: false);
        Assert.False(list.DeleteAll.IsEnabled);
        await Task.Delay(1200);
        window.Click(Cell("RECORD"));
        await Ui.UntilAsync(() => list.Shown is [{ Duration.TotalSeconds: > 0.8 }], "the finished recording");
        var recording = list.Shown[0];
        Assert.Contains($"{Recordings.Label(window.Session.State.FrequencyHz, "USB")}", recording.Name);
        Assert.StartsWith(Path.Combine(_folder, "recordings"), recording.Path);
        using (var file = new WaveFileReader(recording.Path))
        {
            Assert.Equal(44_100, file.WaveFormat.SampleRate);
        }

        // Over the radio's audio, which goes on, muted.
        list.Click(await RowAsync(list, Loc.S("recordingsWindow.play")));
        await Ui.UntilAsync(() => _output.Level > 0.35, "the recording");
        list.Picture("recordings");
        await Ui.UntilAsync(() => window.Audio.PlayingPath is null, "its end");
        await Ui.UntilAsync(() => _output.Level < 0.01, "quiet");
        Assert.True(window.Audio.IsRunning);
        list.Click(await RowAsync(list, Loc.S("recordingsWindow.play")));
        list.Click(await RowAsync(list, Loc.S("common.stop")));
        Assert.Null(window.Audio.PlayingPath);

        list.Click(await RowAsync(list, Loc.S("recordingsWindow.rename")));
        await Ui.UntilAsync(() => list.Question is not null, "the question");
        ((TextBox)((Grid)list.Question!.Content!).Children[0]).Text = "net";
        list.Question.Click(list.Question.Action);
        await Ui.UntilAsync(() => list.Shown is [{ Name: "net" }], "the new name");

        var folder = Directory.CreateDirectory(Path.Combine(_folder, "export")).FullName;
        list.PickFolder = () => Task.FromResult<string?>(folder);
        await RowAsync(list, Loc.S("recordingsWindow.play"));
        list.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
        await Task.Delay(50);
        list.Click(list.ExportSelected);
        await Ui.UntilAsync(() => list.Question is not null, "the result");
        Assert.True(File.Exists(Path.Combine(folder, "net.wav")));
        list.Question!.Click(list.Question.Cancel);

        await Ui.UntilAsync(() => list.Question is null, "it to close");
        list.Click(list.DeleteSelected);
        await Ui.UntilAsync(() => list.Question is not null, "the question");
        list.Question!.Click(list.Question.Action);
        await Ui.UntilAsync(() => list.Shown.Count == 0, "an empty list");
        Assert.True(File.Exists(Path.Combine(folder, "net.wav")));
    });

    [Fact]
    public Task ARecordingPlaysWithoutARadioAndSaysWhyNot() => RunAsync(async (window, radio) =>
    {
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => !window.Audio.IsRunning && !_output.IsRunning, "the end of the audio");
        var recorder = new AudioRecorder();
        recorder.Start("test");
        for (var i = 0; i < 20; i++)
        {
            recorder.Ingest([.. Enumerable.Repeat(0.5f, 4410)], 44_100);
        }
        var path = recorder.Stop()!;
        Assert.Null(window.Audio.Play(path));
        await Ui.UntilAsync(() => _output.Level > 0.4, "the recording");
        await Ui.UntilAsync(() => !_output.IsRunning && window.Audio.PlayingPath is null, "its end, and the output's");

        // The system default could be the radio's own card: that would transmit it.
        string? said = null;
        window.Audio.PlayingChanged += why => said ??= why;
        _output.Radio = true;
        window.Audio.Play(path);
        Assert.Equal(Loc.S("desktopAudio.chooseAnOutput"), said);
        Assert.Null(window.Audio.PlayingPath);
        Assert.False(_output.IsRunning);

        _output.Radio = false;
        _output.Refuses = "Device or resource busy";
        said = null;
        window.Audio.Play(path);
        await Ui.UntilAsync(() => said is not null, "why not");
        Assert.Equal("Device or resource busy", said);
        await File.WriteAllTextAsync(path, "no sound at all");
        Assert.NotNull(window.Audio.Play(path));
    });

    /// The one recording's button. The rows are made at the window's next layout.
    private static async Task<Button> RowAsync(Window list, string what, bool enabled = true)
    {
        Button? found = null;
        await Ui.UntilAsync(() => (found = list.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(b => AutomationProperties.GetName(b)?.StartsWith(what + ": ", StringComparison.Ordinal) == true))?.IsEnabled == enabled
            && found.Bounds.Width > 0, what);
        return found!;
    }
}
