using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests;
using FTX1RemoteWindows.Tests.RigRecording;
using NAudio.Wave;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// The CW window on synthesized CW from the fake audio stream and from a file.
public sealed partial class CwTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;
    private readonly FakeAudioStream _stream = new();
    private readonly FakeOutput _output = new();

    public void Dispose()
    {
        _stream.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private DesktopSettings Saved() => DesktopSettings.Load(Path.Combine(_folder, "settings.json"));

    private Task RunAsync(Func<MainWindow, FakeRigctld, Task> test, bool connect = true, Action<DesktopSettings>? prepare = null) => Ui.RunAsync(async () =>
    {
        using var radio = new FakeRigctld();
        radio.Rig.FrontPanel("main cw");
        var settings = Saved();
        settings.Host = "127.0.0.1";
        prepare?.Invoke(settings);
        var window = new MainWindow(settings, radio.Port, TimeSpan.FromMilliseconds(100), _output, _stream.Port, dataFolder: _folder);
        window.Session.Options.PollIntervalMs = () => 50;
        window.Show();
        if (connect)
        {
            window.Click(window.Find<Button>("ConnectButton"));
            await Ui.UntilAsync(() => window.Audio.IsStreaming && window.Session.State.Mode is not null, "the audio");
        }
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

    private static CwWindow Open(MainWindow window)
    {
        window.ModesMenu().Items.OfType<MenuItem>().Single(i => (string?)i.Header == "CW").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return window.CwWindow!;
    }

    private static string Text(CwWindow window) => string.Join(" ",
        window.Decoded.Children.OfType<SelectableTextBlock>().Select(b => string.Concat(b.Inlines!.OfType<Run>().Select(r => r.Text))));

    [Fact]
    public Task DecodesTheRadiosSound() => RunAsync(async (window, radio) =>
    {
        window.Click(window.Find<Button>("ModesButton"));
        Assert.True(window.Find<Button>("ModesButton").Flyout!.IsOpen);
        window.Find<Button>("ModesButton").Flyout!.Hide();
        var cw = Open(window);
        cw.Picture("cw-empty");
        Assert.True(cw.Neural.IsChecked);
        Assert.False(cw.Squelch.IsEnabled);
        await Ui.UntilAsync(() => cw.RigPitch.IsEnabled && cw.Sub.IsEnabled, "the pitch and SUB");
        cw.Click(cw.Classic);
        Assert.True(cw.Classic.IsChecked == true && cw.Neural.IsChecked == false && cw.Squelch.IsEnabled);
        window.Cw.ClearText();
        _stream.Signal = CwSignal.Make("CQ TEST");
        await Ui.UntilAsync(() => cw.Readouts.Text!.Contains("WPM") && Text(cw).Contains("CQ TEST"), "the text");
        cw.Picture("cw-classic");

        // Not while the radio transmits.
        radio.Rig.FrontPanel("key");
        await Ui.UntilAsync(() => cw.Note.Text == Loc.S("cwWindow.pausedWhileTransmitting"), "the pause");
        radio.Rig.FrontPanel("unkey");
        await Ui.UntilAsync(() => cw.Note.Text == "", "its end");
        radio.Rig.FrontPanel("main usb");
        await Ui.UntilAsync(() => cw.Note.Text == Loc.F("cwWindow.xIsInX", "MAIN", "USB"), "the mode");
        cw.Click(cw.Sub);
        Assert.True(cw.Sub.IsChecked == true && cw.Main.IsChecked == false);

        // Closed, it decodes nothing, and the text waits.
        cw.Close();
        Assert.False(window.Cw.IsRunning);
        cw = Open(window);
        Assert.Contains("CQ TEST", Text(cw));
        cw.Click(cw.Clear);
        Assert.Equal("", Text(cw));
        Assert.Equal((CwAudioChannel.Sub, CwDecoderKind.Classic), (Saved().Cw.Channel, Saved().Cw.Decoder));
    });

    [Fact]
    public Task DecodesARecordingWithoutARadio() => RunAsync(async (window, _) =>
    {
        var path = Path.Combine(_folder, "net.wav");
        using (var file = new WaveFileWriter(path, new WaveFormat(44_100, 16, 1)))
        {
            foreach (var sample in CwSignal.Make("CQ CQ DE TE5T TE5T K"))
            {
                file.WriteSample(sample);
            }
        }
        var cw = Open(window);
        Assert.False(cw.Sub.IsEnabled);
        cw.PickFile = () => Task.FromResult<string?>(path);
        cw.Click(cw.Open);
        Assert.Equal(Loc.S("cwWindow.decodingFile"), cw.Note.Text);
        await Ui.UntilAsync(() => !window.Cw.IsDecodingFile, "the file");
        Assert.Equal("— net.wav —\nCQ CQ DE TE5T TE5T K", Text(cw).Trim());
        cw.Picture("cw-file");

        cw.PickFile = () => Task.FromResult<string?>(Path.Combine(_folder, "settings.json"));
        window.OpenSettings().Close();   // there is a settings.json now
        File.WriteAllText(Path.Combine(_folder, "settings.json"), "{}");
        cw.Click(cw.Open);
        await Ui.UntilAsync(() => cw.Note.Text!.Contains("settings.json"), "the refusal");

        cw.AutoTune.IsChecked = false;
        cw.Tone.Value = 800;
        cw.Squelch.Value = 15;
        Assert.Equal((800, false, 15), (Saved().Cw.ToneFrequency, Saved().Cw.AutoTune, Saved().Cw.SquelchDb));
    }, connect: false);

    [Fact]
    public Task TheTextFollowsUnlessScrolledBack() => RunAsync(async (window, _) =>
    {
        var cw = Open(window);
        cw.Height = cw.MinHeight;
        var path = Path.Combine(_folder, "short.wav");
        using (var file = new WaveFileWriter(path, new WaveFormat(8_000, 16, 1)))
        {
            foreach (var sample in CwSignal.Make("CQ", 8_000))
            {
                file.WriteSample(sample);
            }
        }
        var scroller = cw.Decoded.FindAncestorOfType<ScrollViewer>()!;
        bool AtEnd() => scroller.Offset.Y >= scroller.Extent.Height - scroller.Viewport.Height - 4;
        for (var i = 0; i < 6; i++)
        {
            window.Cw.DecodeFile(path);
            await Ui.UntilAsync(() => !window.Cw.IsDecodingFile, "the file");
        }
        await Ui.UntilAsync(() => scroller.Extent.Height > scroller.Viewport.Height + 20 && AtEnd(), "the end of the text");
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
        scroller.Offset = default;
        window.Cw.DecodeFile(path);
        await Ui.UntilAsync(() => !window.Cw.IsDecodingFile, "the file");
        await Task.Delay(100);
        Assert.Equal(0, scroller.Offset.Y);
        Assert.Equal(window.Cw.DecodedText, Text(cw));

        // A long session, in blocks: nothing lost, and an update stays quick.
        path = Path.Combine(_folder, string.Concat(Enumerable.Repeat("long name ", 20)).Trim() + ".wav");
        File.WriteAllText(path, "");
        for (var i = 0; i < 100; i++)
        {
            window.Cw.DecodeFile(path);
            await Ui.UntilAsync(() => !window.Cw.IsDecodingFile, "the file");
        }
        Assert.True(cw.Decoded.Children.Count > 20);
        Assert.Equal(window.Cw.DecodedText.Replace('\n', ' '), Text(cw).Replace('\n', ' '));
        cw.UpdateLayout();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        window.Cw.DecodeFile(path);
        cw.UpdateLayout();
        AppLog.Write($"test: an update took {clock.ElapsedMilliseconds} ms");
        Assert.True(clock.ElapsedMilliseconds < 500, $"an update took {clock.ElapsedMilliseconds} ms");
        cw.Click(cw.Clear);
        Assert.Equal("", Text(cw));
    }, connect: false);

    [Fact]
    public Task TheStationIsSavedAndChecked() => RunAsync((window, _) =>
    {
        var settings = window.OpenSettings();
        settings.Callsign.Text = " te5t ";
        settings.GridSquare.Text = "nowhere";
        settings.Callsign.Focus();
        settings.GridSquare.Focus();
        settings.Callsign.Focus();
        Assert.True(settings.StationError.IsVisible);
        Assert.Equal(("TE5T", ""), (Saved().Callsign, Saved().GridSquare));
        settings.GridSquare.Text = "FN31pr";
        settings.Close();
        Assert.Equal("FN31pr", Saved().GridSquare);
        return Task.CompletedTask;
    }, connect: false);

    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("es"), InlineData("it"), InlineData("fr")]
    public Task FitsAtItsSmallest(string language) => RunAsync(async (window, _) =>
    {
        var before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo(language);
        try
        {
            var cw = Open(window);
            (cw.Width, cw.Height) = (cw.MinWidth, cw.MinHeight);
            await Task.Delay(50);
            cw.UpdateLayout();
            foreach (var control in cw.GetVisualDescendants().OfType<Control>().Where(c => c is Button or ToggleButton or Slider or CheckBox && c.TemplatedParent is null))
            {
                var right = control.TranslatePoint(new(control.Bounds.Width, control.Bounds.Height), cw)!.Value;
                // Sending and the log scroll in a low window.
                Assert.True(right.X <= cw.Width && (right.Y <= cw.Height || cw.SendPane.IsVisualAncestorOf(control) || cw.LogPane.IsVisualAncestorOf(control)),
                    $"{language}: {control} ends at {right}");
            }
            double Room() => cw.Decoded.FindAncestorOfType<ScrollViewer>()!.Bounds.Height;
            cw.Picture("cw-small-" + language);
            Assert.True(Room() > 30, $"room for the text: {Room()}");
            cw.ShowsSend.IsChecked = cw.ShowsLog.IsChecked = false;
            await Task.Delay(50);
            cw.UpdateLayout();
            Assert.True(Room() > 100, $"room for the text alone: {Room()}");
            cw.ShowsSend.IsChecked = cw.ShowsLog.IsChecked = true;
            cw.Height = 700;
            await Task.Delay(50);
            cw.Picture("cw-narrow-" + language);
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }, connect: false);
}
