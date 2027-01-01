using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Digi;
using FTX1RemoteWindows.Services.Ft8;
using FTX1RemoteWindows.Tests.RigRecording;
using NAudio.Wave;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// The FT8 and FT4 windows. PSK Reporter is a receiver of the test's own.
public sealed class Ft8WindowTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;
    private readonly FakeAudioStream _stream = new() { Left = 0.001f };
    private readonly UdpClient _pskReporter = new(new IPEndPoint(IPAddress.Loopback, 0));

    public void Dispose()
    {
        _stream.Dispose();
        _pskReporter.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private DesktopSettings Saved() => DesktopSettings.Load(Path.Combine(_folder, "settings.json"));

    private Task RunAsync(Func<MainWindow, FakeRigctld, Task> test, bool connect = true, Action<DesktopSettings>? prepare = null) => Ui.RunAsync(async () =>
    {
        using var radio = new FakeRigctld();
        radio.Rig.FrontPanel("main usb");
        var settings = Saved();
        settings.Host = "127.0.0.1";
        prepare?.Invoke(settings);
        var window = new MainWindow(settings, radio.Port, TimeSpan.FromMilliseconds(100), new FakeOutput(), _stream.Port, dataFolder: _folder);
        window.PskReporterOptions.Host = "127.0.0.1";
        window.PskReporterOptions.Port = ((IPEndPoint)_pskReporter.Client.LocalEndPoint!).Port;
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

    private static Ft8Window Open(MainWindow window, Ft8Mode mode)
    {
        window.ModesMenu().Items.OfType<MenuItem>().Single(i => (string?)i.Header == mode.Name()).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return window.Ft8Window(mode)!;
    }

    private static Ft8Spot Spot(string text, int minute, int score = 20)
    {
        var words = text.Split(' ');
        var fields = words.Select((w, i) => new Ft8MessageField(
            w == "CQ" ? Ft8FieldKind.Token : i == words.Length - 1 && w.Length == 4 ? Ft8FieldKind.Grid : Ft8FieldKind.Call, w)).ToList();
        return new Ft8Spot(new Ft8CoordinatorSpot(new DateTimeOffset(2026, 12, 31, 12, minute, 0, TimeSpan.Zero), 14_074_000, CwAudioChannel.Main,
            new Ft8RawMessage(text, fields, 800 + minute, 0.2, score, 0)), "FT8");
    }

    /// A slot of FT4, at its time, through the whole app: the stream, the decoder, the
    /// table, and the report.
    [Fact]
    public Task DecodesTheRadiosSoundAndReportsIt() => RunAsync(async (window, _) =>
    {
        var ft8 = Open(window, Ft8Mode.Ft8);
        var ft4 = Open(window, Ft8Mode.Ft4);
        Assert.True(ft4.Upload.IsEnabled && ft4.Upload.IsChecked == false);
        ft4.Upload.IsChecked = true;
        await Ui.UntilAsync(() => ft4.Sub.IsEnabled && ft4.Status.Text == Loc.S("ft8List.receiving") && ft4.Note.Text == "", "SUB and the sound");
        Assert.True(ft8.Upload.IsChecked);   // one switch for both
        var signal = Recording();
        await Ui.UntilAsync(() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % 7500 < 100, "a slot to begin");
        _stream.Signal = signal;
        await Ui.UntilAsync(() => ft4.Rows.Count == 4, "the messages");
        Assert.Empty(ft8.Rows);
        var dial = window.Session.State.FrequencyHz;
        Assert.All(ft4.Rows, spot => Assert.Equal(dial, spot.DialFrequencyHz));
        ft4.Picture("ft4-decoded");
        Assert.True(window.PskReporter.PendingCount > 0);

        ft4.Close();
        Assert.Equal(0, _pskReporter.Available);   // the other one is still open
        ft8.Close();
        var report = Encoding.Latin1.GetString((await _pskReporter.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(15))).Buffer);
        Assert.Contains("TE5T", report);
        Assert.Contains("FTX1Remote Linux", report);
        Assert.Contains("FT4", report);
        Assert.True(Saved().Ft8.PskReporterEnabled);

        // What was decoded waits.
        Assert.Equal(4, Open(window, Ft8Mode.Ft4).Rows.Count);
    }, prepare: settings => (settings.Callsign, settings.GridSquare) = ("te5t", "FN31"));

    [Fact]
    public Task SaysWhyThereIsNothing() => RunAsync(async (window, radio) =>
    {
        var ft8 = Open(window, Ft8Mode.Ft8);
        await Ui.UntilAsync(() => ft8.Sub.IsEnabled && ft8.Note.Text == "", "the sound");
        ft8.Picture("ft8-empty");
        Assert.False(ft8.Upload.IsEnabled || ft8.Map.IsVisible);
        Assert.Equal(Loc.S("ft8List.setYourCallsignAnd"), ft8.UploadStatus.Text);
        radio.Rig.FrontPanel("main cw");
        await Ui.UntilAsync(() => ft8.Note.Text == Loc.F("desktopFt8.needsUsb", "MAIN", "CW", "FT8"), "the mode");
        ft8.Click(ft8.Sub);
        Assert.True(ft8.Sub.IsChecked == true && ft8.Main.IsChecked == false);
        Assert.Equal((CwAudioChannel.Sub, CwAudioChannel.Main), (Saved().Ft8.Ft8Channel, Saved().Ft8.Ft4Channel));
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => ft8.Note.Text == Loc.S("desktopFt8.noAudio") && ft8.Status.Text == Loc.S("ft8List.idle"), "the end of the sound");
    });

    [Fact]
    public Task KeepsTheNewestOnTopAndTheReadersPlace() => RunAsync(async (window, _) =>
    {
        var ft8 = Open(window, Ft8Mode.Ft8);
        ft8.Store.Record([Spot("CQ K1ABC FN42", 0), Spot("K1ABC W9XYZ EN37", 0, -20)]);
        ft8.Store.Record([Spot("W9XYZ K1ABC -11", 1)]);
        Assert.Equal(["W9XYZ K1ABC -11", "CQ K1ABC FN42", "K1ABC W9XYZ EN37"], ft8.Rows.Select(s => s.MessageText));
        Assert.Equal(["MAIN", "14.0748", "-10", "+0.2", "K1ABC W9XYZ EN37", "W9XYZ", "EN37"], Ft8Window.Cells(ft8.Rows[2])[1..]);
        (ft8.Width, ft8.Height) = (ft8.MinWidth, ft8.MinHeight);
        await Task.Delay(50);
        ft8.Picture("ft8-small");

        for (var i = 0; i < 60; i++)
        {
            ft8.Store.Record(Enumerable.Range(0, 20).Select(n => Spot($"CQ K{n % 10}AAA FN42", i)).ToList());
        }
        Assert.Equal(Ft8Window.MaxRows, ft8.Rows.Count);
        var scroller = ft8.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Content is ItemsControl);
        await Ui.UntilAsync(() => scroller.Extent.Height > 20_000, "the rows");
        Assert.Equal(0, scroller.Offset.Y);
        scroller.Offset = new Vector(0, 2600);
        await Task.Delay(50);
        ft8.Store.Record([Spot("CQ K1ABC FN42", 59), Spot("CQ K2ABC FN42", 59)]);
        await Ui.UntilAsync(() => Math.Abs(scroller.Offset.Y - 2652) < 1, "the reader's place");
        // Only what is seen is drawn.
        Assert.InRange(ft8.GetVisualDescendants().OfType<TextBlock>().Count(), 1, 400);
    }, connect: false);

    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("es"), InlineData("it"), InlineData("fr")]
    public Task FitsAtItsSmallest(string language) => RunAsync(async (window, _) =>
    {
        // Also for what the window does by itself.
        var before = (CultureInfo.DefaultThreadCurrentUICulture, CultureInfo.DefaultThreadCurrentCulture);
        CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo(language);
        CultureInfo.DefaultThreadCurrentCulture = new CultureInfo(language == "en" ? "en-US" : language);   // 12:00:00 PM
        try
        {
            var ft8 = Open(window, Ft8Mode.Ft8);
            ft8.Upload.IsChecked = true;
            ft8.Store.Record([Spot("CQ K1ABC FN42", 0), Spot("W9XYZ/P VE3ZZZ/P FN42", 1)]);
            (ft8.Width, ft8.Height) = (ft8.MinWidth, ft8.MinHeight);
            await Ui.UntilAsync(() => ft8.Next.Text != "" && ft8.Status.Text == Loc.S("ft8List.idle"), "the texts");
            await Task.Delay(1100);
            ft8.UpdateLayout();
            ft8.Picture("ft8-small-" + language);
            foreach (var text in ft8.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Bounds.Width > 0))
            {
                var right = text.TranslatePoint(new(text.Bounds.Width, 0), ft8)!.Value.X;
                Assert.True(right <= ft8.Width && !text.TextLayout.TextLines.Any(line => line.HasCollapsed), $"{language}: no room for \"{text.Text}\"");
            }
        }
        finally
        {
            (CultureInfo.DefaultThreadCurrentUICulture, CultureInfo.DefaultThreadCurrentCulture) = before;
        }
    }, connect: false, prepare: settings => (settings.Callsign, settings.GridSquare) = ("TE5T", "FN31"));

    internal static float[] Recording(int rate = 44_100)
    {
        using var reader = new WaveFileReader(Path.Combine(AppContext.BaseDirectory, "ft4_synthetic.wav"));
        var samples = new List<float>();
        while (reader.ReadNextSampleFrame() is { } frame)
        {
            samples.Add(frame[0]);
        }
        return new DigiResampler(rate).Convert([.. samples], reader.WaveFormat.SampleRate);
    }
}
