using System.Net;
using System.Net.Sockets;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

public sealed class MainWindowTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;

    private string SettingsPath => Path.Combine(_folder, "config", "settings.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private MainWindow Open(int port, string host = "127.0.0.1")
    {
        var settings = DesktopSettings.Load(SettingsPath);
        settings.Host = host;
        var window = new MainWindow(settings, port, TimeSpan.FromMilliseconds(100), new FakeOutput(), audioPort: 9);
        window.Show();
        return window;
    }

    private static async Task CloseAsync(Window window)
    {
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Close();
        await Ui.UntilAsync(() => closed, "the window to close");
    }

    [Fact]
    public Task ConnectsShowsItAndDisconnects() => Ui.RunAsync(async () =>
    {
        using var server = new FakeRigctld();
        var window = Open(server.Port);
        var button = window.Find<Button>("ConnectButton");
        var state = window.Find<TextBlock>("StateText");
        Assert.Equal(("Connect", "Disconnected"), (button.Content, state.Text));
        window.Picture("disconnected");

        window.Click(button);
        await Ui.UntilAsync(() => window.Session.State.FrequencyHz > 0, "the frequency");
        Assert.Equal(("Disconnect", "Connected to 127.0.0.1"), (button.Content, state.Text));
        Assert.False(window.Find<TextBox>("HostBox").IsEnabled);
        Assert.False(window.Find<TextBlock>("ProblemText").IsVisible);
        window.Picture("connected");

        window.Click(button);
        await Ui.UntilAsync(() => state.Text == "Disconnected" && button.IsEnabled, "disconnecting");
        Assert.False(window.Session.IsConnected);
        await CloseAsync(window);
    });

    [Fact]
    public Task SaysWhatIsWrongWhileItTries() => Ui.RunAsync(async () =>
    {
        int port;
        using (var free = new TcpListener(IPAddress.Loopback, 0))
        {
            free.Start();
            port = ((IPEndPoint)free.LocalEndpoint).Port;
        }
        var window = Open(port);
        window.Click(window.Find<Button>("ConnectButton"));
        var problem = window.Find<TextBlock>("ProblemText");
        await Ui.UntilAsync(() => problem.IsVisible, "the problem");
        Assert.Equal("127.0.0.1 is up, but rigctld can't be reached on it.", problem.Text);
        Assert.Contains("4532", window.Find<TextBlock>("AdviceText").Text);
        Assert.Equal("Disconnect", window.Find<Button>("ConnectButton").Content);
        window.Picture("no-rigctld");
        using var server = new FakeRigctld(port: port);
        await Ui.UntilAsync(() => window.Connection.State == RigConnectionState.Connected, "the connection");
        Assert.False(problem.IsVisible);
        await CloseAsync(window);
    });

    [Fact]
    public Task ARadioSwitchedOffIsSaidToBe() => Ui.RunAsync(async () =>
    {
        using var server = new FakeRigctld();
        var window = Open(server.Port);
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => window.Session.State.FrequencyHz > 0, "the frequency");
        server.RigSilent = true;
        var problem = window.Find<TextBlock>("ProblemText");
        await Ui.UntilAsync(() => problem.IsVisible, "the problem");
        Assert.Equal("rigctld on 127.0.0.1 is running, but the radio isn't answering.", problem.Text);
        window.Picture("radio-off");
        server.RigSilent = false;
        await Ui.UntilAsync(() => !problem.IsVisible, "the radio again");
        await CloseAsync(window);
    });

    [Theory]
    [InlineData("", "Enter the name or address of the radio's computer first.")]
    [InlineData("ftx1pi:4532", "\"ftx1pi:4532\" isn't a host name or address.")]
    public Task AHostThatCantBeOneIsRefused(string host, string message) => Ui.RunAsync(async () =>
    {
        var window = Open(1, host);
        window.Click(window.Find<Button>("ConnectButton"));
        Assert.Equal(message, window.Find<TextBlock>("ProblemText").Text);
        Assert.Equal(RigConnectionState.Disconnected, window.Connection.State);
        await CloseAsync(window);
    });

    [Fact]
    public Task ATypedHostIsKeptAndEnterConnects() => Ui.RunAsync(async () =>
    {
        using var server = new FakeRigctld();
        var window = Open(server.Port, "");
        window.Find<TextBox>("HostBox").Focus();
        window.KeyTextInput(" 127.0.0.1 ");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await Ui.UntilAsync(() => window.Connection.State == RigConnectionState.Connected, "the connection");
        Assert.Equal("127.0.0.1", DesktopSettings.Load(SettingsPath).Host);
        await CloseAsync(window);
    });

    [Fact]
    public Task ClosingLetsGoOfTheRadioAndKeepsTheSize() => Ui.RunAsync(async () =>
    {
        using var server = new FakeRigctld();
        var window = Open(server.Port);
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => window.Session.State.FrequencyHz > 0, "the frequency");
        (window.Width, window.Height) = (820, 610);
        await CloseAsync(window);
        Assert.False(window.Session.IsConnected);
        await Ui.UntilAsync(() => server.Quiet > TimeSpan.FromMilliseconds(700), "the polling to end");
        var saved = DesktopSettings.Load(SettingsPath);
        Assert.Equal((820, 610), (saved.WindowWidth, saved.WindowHeight));
    });

    [Fact]
    public void ABrokenSettingsFileIsSetAside()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, "{ \"Host\": ");
        Assert.Equal("", DesktopSettings.Load(SettingsPath).Host);
        Assert.True(File.Exists(SettingsPath + ".bad"));
    }

    [Fact]
    public void ANewerVersionsSettingsSurvive()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, """{ "Host": "a", "Later": 3 }""");
        var settings = DesktopSettings.Load(SettingsPath);
        settings.Host = "b";
        settings.Save();
        Assert.Contains("\"Later\": 3", File.ReadAllText(SettingsPath));
        Assert.Equal("b", DesktopSettings.Load(SettingsPath).Host);
    }
}
