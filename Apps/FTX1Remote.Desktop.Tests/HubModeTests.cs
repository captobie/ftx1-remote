using System.Net;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FTX1Remote.Desktop.Controls;
using FTX1Remote.Desktop.CwKeying;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// The window connected to a hub: the real one, on the fake radio and a fake sound stream.
public sealed partial class HubModeTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-hub-mode").FullName;
    private readonly FakeRigctld _radio = new();
    private readonly FakeAudioStream _sound = new();
    private readonly FakeOutput _speakers = new();
    private readonly int _port;
    private string _kiwi = "";

    public HubModeTests()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        _port = ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    public void Dispose()
    {
        _radio.Dispose();
        _sound.Dispose();
        _keyingService.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private HubRunner NewHub() => new(
        new HubSettings { RigHost = "127.0.0.1", License = "off", Port = _port, PollIntervalMs = 100, SlowPollEvery = 2 },
        Path.Combine(_folder, "hub"),
        new HubRunnerOptions { RigctldPort = _radio.Port, AudioPort = _sound.Port, LoopbackOnly = true, OpenTransmitSink = () => _heard, CwKeyPort = _keyingService.Port });

    private DesktopSettings Settings()
    {
        var settings = DesktopSettings.Load(Path.Combine(_folder, "settings.json"));
        settings.Host = "127.0.0.1";
        settings.Connection = RadioConnection.Hub;
        settings.Sdr.Host = _kiwi;
        return settings;
    }

    private Task RunAsync(Func<MainWindow, Task> test, HubRunner? hub = null) => Ui.RunAsync(async () =>
    {
        var window = new MainWindow(Settings(), 9, TimeSpan.FromMilliseconds(200), _speakers, audioPort: 9, _microphone, txAudioPort: 9,
            key: new CwKeyParts(_midi, path => new LinuxSerialPort(path), new FakeOutput(), 9), dataFolder: _folder) { HubPort = _port };
        window.Show();
        Assert.True(window.Find<TextBox>("HostBox").IsVisible);
        window.Click(window.Find<Button>("ConnectButton"));
        await test(window);
        window.Close();   // or already closed by the test
        await Ui.UntilAsync(() => !window.IsVisible, "the window to close");
    });

    private Task WithHubAsync(Func<MainWindow, HubRunner, Task> test) => RunAsync(async window =>
    {
        await using var hub = NewHub();
        await Task.Run(async () =>
        {
            await hub.StartAsync();
            await hub.Connected.WaitAsync(TimeSpan.FromSeconds(12));
        });
        await Ui.UntilAsync(() => window.Session.State.SubMode is not null && window.Find<Slider>("PowerSlider").IsEnabled, "the hub's state");
        await test(window, hub);
    });

    private static VfoBoxView Box(Window window, bool sub) =>
        (VfoBoxView)window.Find<Panel>(sub ? "SubBoxHost" : "MainBoxHost").Children[0];

    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public Task TheWindowShowsAndControlsTheHubsRadio() => WithHubAsync(async (window, _) =>
    {
        Assert.Equal("Connected to 127.0.0.1", window.Find<TextBlock>("StateText").Text);
        Assert.Equal("14.047.500", Box(window, sub: false).Frequency.Text);
        Assert.Equal("144.390.000", Box(window, sub: true).Frequency.Text);

        var row = (StackPanel)((StackPanel)Box(window, sub: false).BuildEntry()!.Content!).Children[0];
        ((TextBox)row.Children[0]).Text = "14.05";
        Press((Button)row.Children[1]);
        Assert.Equal("14.050.000", Box(window, sub: false).Frequency.Text);
        await Ui.UntilAsync(() => _radio.Since(0).Contains("F Main 14050000"), "the radio");

        window.Click(window.Find<ToggleButton>("SplitButton"));
        await Ui.UntilAsync(() => window.Session.SplitOn == true && window.Find<ToggleButton>("SplitButton").IsChecked == true, "SPLIT");
        window.Click(window.Find<ToggleButton>("SplitButton"));
        await Ui.UntilAsync(() => window.Find<ToggleButton>("SplitButton").IsChecked == false, "SPLIT off");
        window.Find<Slider>("PowerSlider").Value = 25;
        await Ui.UntilAsync(() => window.Session.State.PowerLevel == 0.25 && _radio.Since(0).Any(line => line.Contains("RFPOWER 0.25")), "the power");

        // The hub's Enable Transmit is off.
        Assert.False(window.Find<ToggleButton>("TransmitButton").IsChecked);
        Assert.False(window.Find<Button>("TuneButton").IsEnabled);
        window.Click(window.Find<Border>("PttButton"));
        await Task.Delay(300);
        Assert.NotEqual("", window.Find<TextBlock>("MessageText").Text);
        Assert.DoesNotContain(_radio.Since(0), line => line.StartsWith("T currVFO", StringComparison.Ordinal));
        window.Picture("hub");

        Press(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => window.Find<TextBlock>("StateText").Text == "Disconnected", "Disconnect");
        Assert.False(window.Session.IsConnected);
        Assert.False(window.Audio.IsRunning);
    });

    [Fact]
    public Task TheHubsSoundPlaysAndItsSwapButtonIsTheHubs() => WithHubAsync(async (window, hub) =>
    {
        await Ui.UntilAsync(() => window.Audio.IsStreaming && _speakers.Level > 0.02, "the sound");
        Assert.Equal("Streaming", window.Find<TextBlock>("AudioStateText").Text);
        var loud = new List<(float Main, float Sub)>();
        window.Audio.Received += (main, sub, rate) =>
        {
            Assert.Equal(44_100, rate);
            lock (loud)
            {
                loud.Add((main.Max(), sub.Max()));
            }
        };
        async Task<(float Main, float Sub)> NextAsync()
        {
            await Task.Delay(600);   // the old ones on their way
            lock (loud)
            {
                loud.Clear();
            }
            await Ui.UntilAsync(() => loud.Count > 8, "more sound");
            lock (loud)
            {
                return loud[^1];
            }
        }
        var (main, sub) = await NextAsync();
        Assert.InRange(main, 0.36f, 0.44f);
        Assert.InRange(sub, 0.08f, 0.12f);

        var button = window.Find<ToggleButton>("AudioSwapButton");
        window.Click(button);
        Assert.True(button.IsChecked);
        (main, sub) = await NextAsync();
        Assert.InRange(main, 0.08f, 0.12f);
        Assert.InRange(sub, 0.36f, 0.44f);
        Assert.True(button.IsChecked);
        Assert.False(window.Session.SwapTracker.Swapped);
        Assert.False(Settings().AudioChannelsSwapped);   // saved for this app's own link
        var there = false;
        await hub.DoAsync((session, _) =>
        {
            there = session.SwapTracker.Swapped;
            return Task.CompletedTask;
        });
        Assert.True(there);
    });

    private static T Editor<T>(DeepSettingsWindow deep, DeepSettingItem item) where T : Control =>
        deep.Editor(item) as T ?? deep.Editor(item)!.GetVisualDescendants().OfType<T>().First();

    [Fact]
    public Task TheGridTheFilterAndDeepSettingsAreTheHubsRadio() => WithHubAsync(async (window, _) =>
    {
        (window.Width, window.Height) = (1500, 1000);
        window.Find<ToggleButton>("MenuButton").IsChecked = window.Find<ToggleButton>("FilterButton").IsChecked = true;
        Button Cell(string top) => window.Menu.Buttons.Single(b => b.Cell.Top == top).Button;
        await Ui.UntilAsync(() => window.Session.State is { SquelchType: not null, CwSpeedWpm: not null, NotchHz: not null }, "every page");
        var att = window.Session.State.AttEnabled == true;
        Press(Cell("ATT"));
        Assert.Equal(!att, window.Session.State.AttEnabled);
        await Ui.UntilAsync(() => _radio.Since(0).Contains(att ? "W RA00; 0" : "W RA01; 0"), "ATT at the radio");
        await Task.Delay(1300);   // longer than a value is held here
        Assert.Equal(!att, window.Session.State.AttEnabled);
        Assert.False(Cell("ANT TUNE").IsEffectivelyEnabled && window.Session.TransmitBlockReason(TransmitAction.PttOn) is null);
        window.Picture("hub-menu");

        // Another page, which the hub reads although it has no window.
        while (window.Session.Menu.Page != MenuPage.Cw)
        {
            Press(Cell("▶"));
            await Task.Delay(50);
        }
        await Task.Delay(100);
        window.Picture("hub-menu-cw");
        while (window.Session.Menu.Page != MenuPage.Fm)
        {
            Press(Cell("▶"));
            await Task.Delay(50);
        }
        Press(window.Menu.Buttons.Single(b => b.Cell.Bottom() == "SETTING" && b.Cell.Top == "RADIO").Button);
        var deep = window.DeepSettings!;
        await Ui.UntilAsync(() => !deep.IsReading, "the tab");
        var items = DeepSettingsCatalog.ItemsForTab(1, 1).ToList();
        var choice = items.First(i => i.ValueType is DeepSettingValueType.Enumeration);
        Editor<ComboBox>(deep, choice).SelectedIndex = 1;
        var index = ((DeepSettingValueType.Enumeration)choice.ValueType).Cases[1].Index;
        await Ui.UntilAsync(() => _radio.Since(0).Contains($"W EX{choice.P1:00}{choice.P2:00}{choice.P3:00}{choice.Encode(index)}; 0"), "the setting at the radio");
        deep.Picture("hub-deep");
        deep.Close();
    });

    [Fact]
    public Task TheMemoryAndAprsListsAreTheHubsAndTheOwnStay()
    {
        // What each computer had before.
        Directory.CreateDirectory(Path.Combine(_folder, "hub"));
        new AprsStore(Path.Combine(_folder, "hub", "aprs-history.json"), () => 100, () => 100).RecordStation("HUB-1", 48.1, 11.5, "/", "-", "there", DateTimeOffset.Now, AprsSource.Main);
        new AprsStore(Path.Combine(_folder, "aprs-history.json"), () => 100, () => 100).RecordStation("OWN-1", 48.1, 11.5, "/", "-", "here", DateTimeOffset.Now, AprsSource.Main);
        return WithHubAsync(async (window, _) =>
        {
            Press(window.Find<Button>("MemoryListButton"));
            var memory = window.MemoryWindow!;
            // Never read there either: asked for once, by itself.
            await Ui.UntilAsync(() => window.Memories.LastScanned is not null && window.Memories.ScanningChannel is null, "the hub's channels");
            Assert.True(memory.RefreshButton.IsEnabled);
            Assert.False(memory.IsReading);
            await Task.Delay(400);
            memory.Picture("hub-memory");
            Assert.False(File.Exists(Path.Combine(_folder, "memory-channels.json")));

            var list = Open(AprsListKind.Stations);
            await Ui.UntilAsync(() => list.Items.OfType<AprsStation>().Any(s => s.Callsign == "HUB-1"), "the hub's stations");
            Assert.Single(list.Items);
            Assert.Equal((false, false), (list.Beacon.IsEnabled, list.Settings.IsVisible));
            Assert.Equal("APRS can't be sent through a hub.", list.Status.Text);
            list.Picture("hub-aprs");
            var messages = Open(AprsListKind.Messages);
            await Ui.UntilAsync(() => messages.EmptyHint.Text!.StartsWith("These are the hub's lists."), "the hint");
            Assert.False(messages.NewMessage.IsEnabled);
            messages.Picture("hub-aprs-empty");

            // Scanning, from the main window.
            await window.Session.SetVfoMemoryModeAsync(true);
            await Ui.UntilAsync(() => window.Session.State.MemoryChannel == 9 && memory.ScanUp.IsEnabled, "MEM");
            Press(memory.ScanUp);
            await Ui.UntilAsync(() => _radio.Since(0).Contains("W SC01; 0") && memory.StopScan.IsVisible, "the scan");
            Press(memory.StopScan);
            await Ui.UntilAsync(() => _radio.Since(0).Contains("W SC00; 0") && !memory.StopScan.IsVisible, "its stop");

            Press(window.Find<Button>("ConnectButton"));
            await Ui.UntilAsync(() => list.Items.OfType<AprsStation>().SingleOrDefault()?.Callsign == "OWN-1", "the own list");
            Assert.Empty(window.Memories.Entries);
            messages.Close();
            list.Close();
            memory.Close();

            AprsListWindow Open(AprsListKind kind)
            {
                var name = Loc.S(kind == AprsListKind.Stations ? "mainWindow.stationsSLIST" : "mainWindow.messagesMLIST");
                window.ModesMenu().Items.OfType<MenuItem>().Single(i => (string?)i.Header == "APRS").Items.OfType<MenuItem>()
                    .Single(i => (string?)i.Header == name).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                return window.AprsList(kind)!;
            }
        });
    }

    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("es"), InlineData("it"), InlineData("fr")]
    public Task ItSaysThatTheHubsRadioIsSilent(string language) => Ui.RunAsync(async () =>
    {
        var before = (System.Globalization.CultureInfo.CurrentUICulture, System.Globalization.CultureInfo.DefaultThreadCurrentUICulture);
        System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = new(language);
        try
        {
            await using var hub = NewHub();
            await Task.Run(hub.StartAsync);
            var window = new MainWindow(Settings(), 9, TimeSpan.FromMilliseconds(200), _speakers, audioPort: 9, dataFolder: _folder) { HubPort = _port };
            window.Show();
            window.Click(window.Find<Button>("ConnectButton"));
            await Ui.UntilAsync(() => window.Session.State.SubMode is not null, "the state");
            _radio.RigSilent = true;
            var problem = window.Find<TextBlock>("ProblemText");
            await Ui.UntilAsync(() => problem.IsVisible, "the silence");
            Assert.Equal(Loc.F("hubClient.rigNotRespondingX", "127.0.0.1"), problem.Text);
            Assert.False(window.Find<Button>("ScanButton").IsEnabled);
            await Task.Delay(50);
            window.Picture($"hub-silent-{language}");
            _radio.RigSilent = false;
            await Ui.UntilAsync(() => !problem.IsVisible, "the answer");
            var closed = false;
            window.Closed += (_, _) => closed = true;
            window.Close();
            await Ui.UntilAsync(() => closed, "the window to close");
        }
        finally
        {
            (System.Globalization.CultureInfo.CurrentUICulture, System.Globalization.CultureInfo.DefaultThreadCurrentUICulture) = before;
        }
    });

    [Fact]
    public Task WithNoHubThereItSaysSoAndGoesOnTrying() => RunAsync(async window =>
    {
        var problem = window.Find<TextBlock>("ProblemText");
        await Ui.UntilAsync(() => problem.Text == "127.0.0.1 answers, but there is no hub on it.", "the reason");
        window.Picture("hub-missing");
        await using var hub = NewHub();
        await Task.Run(hub.StartAsync);
        await Ui.UntilAsync(() => window.Session.IsConnected && !problem.IsVisible, "the hub");
        await Task.Run(() => hub.StopAsync("the test"));
        await Ui.UntilAsync(() => problem.IsVisible && window.Session.LinkLost, "the drop");
        Assert.Equal(Loc.S("connection.connectionLost"), problem.Text);
    });

    [Fact]
    public Task HubIsAChoiceInSettings() => Ui.RunAsync(async () =>
    {
        foreach (var language in new[] { "en", "de", "es", "it", "fr" })
        {
            var culture = System.Globalization.CultureInfo.GetCultureInfo(language);
            var before = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture;
            var here = System.Globalization.CultureInfo.CurrentUICulture;
            System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.CurrentUICulture = culture;
            try
            {
                var window = new MainWindow(Settings(), 9, TimeSpan.FromMilliseconds(200), new FakeOutput(), audioPort: 9, dataFolder: _folder) { HubPort = _port };
                window.Show();
                await Task.Delay(50);
                var settings = window.OpenSettings();
                Assert.Equal((int)RadioConnection.Hub, settings.ConnectionBox.SelectedIndex);
                Assert.Equal("Hub", settings.ConnectionBox.SelectedItem);
                Assert.False(settings.RadioPortBox.IsEffectivelyVisible);
                await Task.Delay(50);
                settings.Picture($"hub-settings-{language}");
                settings.Close();
                window.Click(window.Find<Button>("ConnectButton"));
                await Ui.UntilAsync(() => window.Find<TextBlock>("AdviceText").IsVisible, "the advice");
                await Task.Delay(50);
                window.Picture($"hub-missing-{language}");
                var closed = false;
                window.Closed += (_, _) => closed = true;
                window.Close();
                await Ui.UntilAsync(() => closed, "the window to close");
            }
            finally
            {
                System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = before;
                System.Globalization.CultureInfo.CurrentUICulture = here;
            }
        }
    });
}
