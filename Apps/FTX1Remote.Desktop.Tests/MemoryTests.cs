using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// The memory list window and the scan buttons, against the fake radio's six channels.
public sealed class MemoryTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private Task RunAsync(Func<MainWindow, FakeRigctld, Task> test, bool connect = true) => Ui.RunAsync(async () =>
    {
        using var radio = new FakeRigctld();
        var settings = DesktopSettings.Load(Path.Combine(_folder, "settings.json"));
        settings.Host = "127.0.0.1";
        var window = new MainWindow(settings, radio.Port, TimeSpan.FromMilliseconds(100), new FakeOutput(), audioPort: 9, dataFolder: _folder);
        window.Session.Options.PollIntervalMs = () => 50;
        window.Session.Options.SlowPollEvery = () => 2;
        window.Show();
        try
        {
            if (connect)
            {
                window.Click(window.Find<Button>("ConnectButton"));
                await Ui.UntilAsync(() => window.Session.State is { SubVfoMemoryRaw: not null, VfoMemoryRaw: not null }, "the first polls");
            }
            await test(window, radio);
        }
        finally
        {
            window.Close();
            await Ui.UntilAsync(() => !window.IsVisible, "the window to close");
            Assert.Null(window.MemoryWindow);
        }
    });

    private static MemoryListWindow Open(MainWindow window)
    {
        window.Click(window.Find<Button>("MemoryListButton"));
        return window.MemoryWindow!;
    }

    private static async Task<MemoryListWindow> OpenFilledAsync(MainWindow window)
    {
        var list = Open(window);
        await Ui.UntilAsync(() => Recalls(list).Count == 12 && !list.IsReading, "the six channels");
        return list;
    }

    private static List<Button> Recalls(MemoryListWindow list) =>
        list.GetVisualDescendants().OfType<Button>().Where(b => b.Content is "MAIN" or "SUB" && b.IsEffectivelyVisible).ToList();

    private static Button Recall(MemoryListWindow list, int channel, string side) =>
        Recalls(list).Single(b => AutomationProperties.GetName(b) == Loc.F("memoryListWindow.recallChannelXOn", channel, side));

    private static int Reads(FakeRigctld radio) => radio.Since(0).Count(l => l.StartsWith("W MR", StringComparison.Ordinal));

    [Fact]
    public async Task ItReadsTheChannelsOnceAndKeepsThem()
    {
        await RunAsync(async (window, radio) =>
        {
            var list = await OpenFilledAsync(window);
            list.Picture("memory-list");
            // To 100 blank ones after the last.
            Assert.Equal(112, Reads(radio));
            list.Close();
            Open(window);
            await Task.Delay(100);
            Assert.Equal(112, Reads(radio));
        });
        // Also without the radio, but nothing can be recalled.
        await RunAsync((window, radio) =>
        {
            var list = Open(window);
            Assert.Equal(12, Recalls(list).Count);
            Assert.All(Recalls(list), button => Assert.False(button.IsEnabled));
            Assert.False(list.RefreshButton.IsEnabled);
            return Task.CompletedTask;
        }, connect: false);
    }

    [Fact]
    public Task ItSearchesAndRecalls() => RunAsync(async (window, radio) =>
    {
        var list = await OpenFilledAsync(window);
        foreach (var (text, count) in new[] { ("beacon", 1), ("12", 1), ("144.390", 1), ("fm", 4), ("nothing", 0), ("", 6) })
        {
            list.Search.Text = text;
            await Task.Delay(30);
            Assert.True(Recalls(list).Count == count * 2, $"'{text}' shows {Recalls(list).Count / 2}");
        }
        list.Click(Recall(list, 12, "MAIN"));
        await Ui.UntilAsync(() => window.Session.State is { VfoMemoryRaw: 11, MemoryChannel: 12, FrequencyHz: 7_200_000 }, "MAIN's channel");
        list.Click(Recall(list, 2, "SUB"));
        await Ui.UntilAsync(() => window.Session.State is { SubVfoMemoryRaw: 11, SubMemoryChannel: 2, SecondaryFrequencyHz: 146_940_000 }, "SUB's channel");
        await Ui.UntilAsync(() => Recalls(list).Count(b => b.Classes.Contains("accent")) == 2, "the lit buttons");
        Assert.Contains("accent", Recall(list, 12, "MAIN").Classes);
        Assert.Contains("accent", Recall(list, 2, "SUB").Classes);
        list.Picture("memory-recalled");
        window.Picture("memory-main-window");
    });

    [Fact]
    public Task TheMainWindowScansSkipsAndStops() => RunAsync(async (window, radio) =>
    {
        Button scan = window.Find<Button>("ScanButton"), skip = window.Find<Button>("SkipButton");
        Assert.False(scan.IsEnabled);
        radio.Rig.FrontPanel("sub memory");
        await Ui.UntilAsync(() => scan.IsEnabled, "Memory mode");
        var items = window.ScanMenu().Items.OfType<MenuItem>().ToList();
        Assert.Equal([true, false], items.Select(i => i.IsEnabled));
        await window.Session.StartMemoryScanAsync(sub: true, up: true);
        Assert.Contains("W SC11; 0", radio.Since(0));
        Assert.Equal(Loc.F("mainWindow.stopX", "SUB"), scan.Content);
        Assert.False(skip.IsEnabled);
        window.Picture("memory-scanning");
        radio.Rig.FrontPanel("scan pauses");
        await Ui.UntilAsync(() => skip.IsEnabled, "the pause");
        var from = radio.Count;
        window.Click(skip);
        await Ui.UntilAsync(() => radio.Since(from).Contains("W SC11; 0"), "Skip");
        window.Click(scan);
        await Ui.UntilAsync(() => radio.Since(from).Contains("W SC10; 0") && radio.Since(from).Contains("W FT0; 0"), "the stop");
        await Ui.UntilAsync(() => scan.Content as string == Loc.S("mainWindow.scan"), "the button");
    });

    [Fact]
    public Task TheListScansTheChosenSide() => RunAsync(async (window, radio) =>
    {
        var list = await OpenFilledAsync(window);
        Assert.False(list.ScanDown.IsEnabled);
        Assert.Contains("MAIN", (string)ToolTip.GetTip(list.ScanDown)!);
        radio.Rig.FrontPanel("main memory");
        await Ui.UntilAsync(() => list.ScanDown.IsEnabled, "Memory mode");
        list.ScanSide.SelectedIndex = 1;
        Assert.False(list.ScanDown.IsEnabled);
        list.ScanSide.SelectedIndex = 0;
        list.Click(list.ScanDown);
        await Ui.UntilAsync(() => list.StopScan.IsVisible, "the scan");
        Assert.Contains("W SC02; 0", radio.Since(0));
        Assert.False(list.ScanDown.IsVisible || list.Skip.IsVisible);
        Assert.Equal(Loc.F("memoryListWindow.xMemoryScanRunning", "MAIN"), list.Status.Text);
        radio.Rig.FrontPanel("scan pauses");
        await Ui.UntilAsync(() => list.Skip.IsVisible, "the pause");
        list.Picture("memory-paused");
        list.Click(list.StopScan);
        await Ui.UntilAsync(() => radio.Since(0).Contains("W SC00; 0") && list.ScanDown.IsVisible, "the stop");
    });

    /// Reading on would find every channel blank and throw the list away.
    [Theory]
    [InlineData(false), InlineData(true)]
    public Task ALostOrSilentRadioKeepsTheList(bool silent) => RunAsync(async (window, radio) =>
    {
        var list = await OpenFilledAsync(window);
        radio.SlowCommand = "W MR00050; ;";   // else it may be done before the click returns
        list.Click(list.RefreshButton);
        await Ui.UntilAsync(() => Reads(radio) == 112 + 50, "the slow channel");
        Assert.True(list.IsReading);
        if (silent)
        {
            radio.RigSilent = true;
        }
        else
        {
            window.Click(window.Find<Button>("ConnectButton"));
        }
        // Three polls without an answer, each waiting for its reads.
        for (var i = 0; list.IsReading; i++)
        {
            Assert.True(i < 400, "waited 40 s for its end");
            await Task.Delay(100);
        }
        await Task.Delay(400);
        Assert.Equal(12, Recalls(list).Count);
        Assert.False(list.RefreshButton.IsEnabled);
    });

    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("es"), InlineData("it"), InlineData("fr")]
    public async Task ItFitsInEveryLanguage(string language)
    {
        var before = CultureInfo.DefaultThreadCurrentUICulture;
        try
        {
            await RunAsync(async (window, radio) =>
            {
                CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo(language);
                window.Session.Options.PollIntervalMs = () => 50;
                var list = await OpenFilledAsync(window);
                list.Width = list.MinWidth;
                await Task.Delay(50);
                list.Picture($"memory-{language}");
                var tone = list.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == Loc.S("common.tone"));
                Assert.True(tone.Bounds.Width >= 65, $"the tone column is {tone.Bounds.Width} wide");
                foreach (var control in list.GetVisualDescendants().OfType<Control>().Where(c => c is Button or TextBlock or ComboBox && c.IsEffectivelyVisible))
                {
                    var right = control.TranslatePoint(new(control.Bounds.Width, 0), list)!.Value.X;
                    Assert.True(right <= list.Width + 0.5, $"{control.GetType().Name} {(control as TextBlock)?.Text} reaches {right}");
                }
            });
        }
        finally
        {
            CultureInfo.DefaultThreadCurrentUICulture = before;
        }
    }
}
