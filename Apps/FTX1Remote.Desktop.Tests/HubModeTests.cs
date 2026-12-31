using System.Net;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// The window connected to a hub: the real one, on the fake radio and a fake sound stream.
public sealed class HubModeTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-hub-mode").FullName;
    private readonly FakeRigctld _radio = new();
    private readonly FakeAudioStream _sound = new();
    private readonly FakeOutput _speakers = new();
    private readonly int _port;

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
        Directory.Delete(_folder, recursive: true);
    }

    private HubRunner NewHub() => new(
        new HubSettings { RigHost = "127.0.0.1", License = "off", Port = _port, PollIntervalMs = 100, SlowPollEvery = 2 },
        Path.Combine(_folder, "hub"),
        new HubRunnerOptions { RigctldPort = _radio.Port, AudioPort = _sound.Port, LoopbackOnly = true, OpenTransmitSink = () => null });

    private DesktopSettings Settings()
    {
        var settings = DesktopSettings.Load(Path.Combine(_folder, "settings.json"));
        settings.Host = "127.0.0.1";
        settings.Connection = RadioConnection.Hub;
        return settings;
    }

    private Task RunAsync(Func<MainWindow, Task> test, HubRunner? hub = null) => Ui.RunAsync(async () =>
    {
        var window = new MainWindow(Settings(), 9, TimeSpan.FromMilliseconds(200), _speakers, audioPort: 9, dataFolder: _folder) { HubPort = _port };
        window.Show();
        Assert.True(window.Find<TextBox>("HostBox").IsVisible);
        window.Click(window.Find<Button>("ConnectButton"));
        await test(window);
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Close();
        await Ui.UntilAsync(() => closed, "the window to close");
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

        // Nothing here transmits.
        Assert.False(window.Find<ToggleButton>("TransmitButton").IsEnabled);
        Assert.False(window.Find<Button>("TuneButton").IsEnabled);
        window.Click(window.Find<Border>("PttButton"));
        await Task.Delay(300);
        Assert.Equal("This app can't transmit through a hub yet.", window.Find<TextBlock>("MessageText").Text);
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
