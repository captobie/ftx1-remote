using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// The WPSD hotspot in the boxes, in Settings and in its control panel, against a
/// stand-in for it.
public sealed class HotspotTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;
    private string SettingsPath => Path.Combine(_folder, "settings.json");
    private string PasswordPath => Path.Combine(_folder, "wpsd-password");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private Task RunAsync(Func<MainWindow, FakeHotspot, FakeRigctld, Task> test, string? password = "secret", bool host = true) => Ui.RunAsync(async () =>
    {
        using var radio = new FakeRigctld();
        using var hotspot = new FakeHotspot();
        var settings = DesktopSettings.Load(SettingsPath);
        (settings.Host, settings.HotspotHost) = ("127.0.0.1", host ? hotspot.Host : "");
        settings.HotspotPassword.Write(password ?? "");
        var window = new MainWindow(settings, radio.Port, output: new FakeOutput(), audioPort: 9, dataFolder: _folder);
        window.Session.Options.PollIntervalMs = () => 50;
        window.Show();
        try
        {
            await test(window, hotspot, radio);
        }
        finally
        {
            window.Close();
            await Ui.UntilAsync(() => !window.IsVisible, "the window to close");
            Assert.Null(window.WpsdWindow);
        }
    });

    private static WpsdWindow OpenPanel(MainWindow window)
    {
        window.Click(window.Find<Button>("WpsdButton"));
        return window.WpsdWindow!;
    }

    private static async Task<WpsdWindow> OpenLoadedAsync(MainWindow window)
    {
        var panel = OpenPanel(window);
        await Ui.UntilAsync(() => panel.Reflectors.ItemCount > 0 && panel.Heard.Children.Count == 2, "the lists; " + panel.ReflectorError.Text);
        return panel;
    }

    private static VfoBoxView Box(MainWindow window, string host) => (VfoBoxView)window.Find<Panel>(host).Children[0];
    private static string? Text(VfoBoxView box, string name) => box.FindControl<TextBlock>(name)!.Text;

    [Fact]
    public Task TheBoxInC4fmShowsTheCaller() => RunAsync(async (window, hotspot, radio) =>
    {
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => window.Session.State.MainIsC4fm == false, "the first polls");
        var (main, sub) = (Box(window, "MainBoxHost"), Box(window, "SubBoxHost"));
        Assert.Equal(0, hotspot.Count(""));   // nobody listens to it
        await Task.Delay(100);   // laid out with the frequency read
        var before = main.Bounds.Size;
        var frequency = main.Frequency.TranslatePoint(default, main);
        radio.Rig.FrontPanel("main c4fm");
        await Ui.UntilAsync(() => Text(main, "CallerText") == "DO2EN" && Text(main, "ReflectorText") == "US-KCWide", "the caller");
        Assert.Equal("", Text(sub, "CallerText"));
        // Nothing moves when a caller comes up.
        await Task.Delay(50);
        Assert.Equal((before, frequency), (main.Bounds.Size, main.Frequency.TranslatePoint(default, main)));
        (window.Width, window.Height) = (700, 450);
        await Task.Delay(50);
        window.Picture("hotspot-box-700");
        (window.Width, window.Height) = (1000, 700);
        await Task.Delay(50);
        window.Picture("hotspot-box");

        hotspot.Caller = null;
        await Ui.UntilAsync(() => Text(main, "CallerText") == "", "the end of the call");
        Assert.Equal("US-KCWide", Text(main, "ReflectorText"));

        // Switched off in Settings, and on again.
        var settings = window.OpenSettings();
        settings.HotspotCaller.IsChecked = false;
        Assert.Equal("", Text(main, "ReflectorText"));
        settings.HotspotCaller.IsChecked = true;
        await Ui.UntilAsync(() => Text(main, "ReflectorText") == "US-KCWide", "the reflector again");
        radio.Rig.FrontPanel("main usb");
        await Ui.UntilAsync(() => Text(main, "ReflectorText") == "", "the end of C4FM");
    });

    [Fact]
    public Task SettingsKeepTheAddressAndThePasswordApart() => RunAsync(async (window, hotspot, radio) =>
    {
        var panel = OpenPanel(window);
        Assert.True(panel.NoHost.IsVisible);
        Assert.Equal(0, hotspot.Count(""));
        panel.Picture("hotspot-none");
        panel.Click(panel.NoHost.GetVisualDescendants().OfType<Button>().Single());
        var settings = window.SettingsWindow!;
        await Ui.UntilAsync(() => settings.HotspotHost.IsFocused, "the address field");
        settings.Picture("settings-hotspot");
        settings.KeyTextInput("not a host");
        settings.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.True(settings.HotspotError.IsVisible);
        Assert.Equal("", settings.HotspotHost.Text);

        settings.KeyTextInput($"http://{hotspot.Host}/");
        settings.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.False(settings.HotspotError.IsVisible);
        Assert.Equal(hotspot.Host, settings.HotspotHost.Text);
        // The open panel follows; without a password it reads what is public.
        await Ui.UntilAsync(() => panel.Heard.Children.Count == 2, "the last heard list");
        Assert.Equal(Loc.S("desktopWpsd.noPassword"), panel.ReflectorError.Text);
        Assert.Equal(0, hotspot.Count("/admin/"));
        Assert.True(panel.ReflectorSettings.IsVisible);

        settings.HotspotPassword.Focus();
        settings.KeyTextInput("wrong");
        settings.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Ui.UntilAsync(() => panel.ReflectorError.Text == Loc.S("desktopWpsd.unauthorized"), "the refusal");
        settings.HotspotPassword.SelectAll();
        settings.KeyTextInput("secret");
        settings.Close();   // takes what is typed
        await Ui.UntilAsync(() => panel.Reflectors.ItemCount == 1503, "the reflectors");
        Assert.False(panel.ReflectorError.IsVisible);

        Assert.Equal("secret", File.ReadAllText(PasswordPath));
        Assert.DoesNotContain("secret", File.ReadAllText(SettingsPath));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(PasswordPath));
        }
        settings = window.OpenSettings();
        Assert.Equal("secret", settings.HotspotPassword.Text);
        settings.HotspotPassword.Text = "";
        settings.Close();
        Assert.False(File.Exists(PasswordPath));
    }, password: null, host: false);

    [Fact]
    public Task LinksAndUnlinks() => RunAsync(async (window, hotspot, radio) =>
    {
        var panel = await OpenLoadedAsync(window);
        Assert.Equal("[In Room] Some Room (YSF00001)", panel.CurrentLink.Text);
        Assert.Equal("YSF00001", panel.SelectedId);
        Assert.Empty(hotspot.Commands);   // opening only reads
        panel.Picture("hotspot-panel");

        panel.Search.Focus();
        panel.KeyTextInput("america");
        Assert.Equal(1, panel.Reflectors.ItemCount);
        Assert.False(panel.Link.IsEnabled);
        panel.Reflectors.SelectedIndex = 0;
        panel.Click(panel.Link);
        panel.Click(panel.Link);   // once
        await Ui.UntilAsync(() => panel.Status.Text == Loc.F("wpsd.status.linkSent", "YSF12345"), "the link; " + panel.Status.Text);
        await Ui.UntilAsync(() => panel.CurrentLink.Text!.Contains("YSF12345"), "the new link");
        panel.Picture("hotspot-linked");

        panel.Search.Text = "";
        panel.Click(panel.Parrot);
        await Ui.UntilAsync(() => hotspot.Linked == "YSF00001" && panel.Unlink.IsEnabled, "the parrot");
        panel.Click(panel.Unlink);
        await Ui.UntilAsync(() => panel.Status.Text == Loc.S("wpsd.status.unlinkSent"), "the unlink");
        string Post(string id, string link) => $"POST /admin/?func=ysf_man func=ysf_man&ysfLinkHost={id}&Link={link}&ysfMgrSubmit=Execute+Action";
        Assert.Equal([Post("YSF12345", "LINK"), Post("YSF00001", "LINK"), Post("none", "UNLINK")], hotspot.Commands);
    });

    [Fact]
    public Task SystemActionsAskFirst() => RunAsync(async (window, hotspot, radio) =>
    {
        var panel = await OpenLoadedAsync(window);
        async Task<AskWindow> AskAsync(WpsdSystemAction action)
        {
            panel.Click(panel.Actions[action]);
            await Ui.UntilAsync(() => panel.Question is { IsVisible: true }, "the question");
            await Task.Delay(30);
            return panel.Question!;
        }
        // Neither Enter nor Escape does it.
        foreach (var key in new[] { Key.Enter, Key.Escape })
        {
            var asked = await AskAsync(WpsdSystemAction.Shutdown);
            asked.Picture("hotspot-ask");
            asked.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            if (key == Key.Enter && panel.Question is not null)
            {
                asked.Click(asked.Cancel);
            }
            await Ui.UntilAsync(() => panel.Question is null, "its end");
        }
        Assert.Empty(hotspot.Commands);

        var ask = await AskAsync(WpsdSystemAction.RestartServices);
        ask.Click(ask.Action);
        var title = WpsdText.ActionTitle(WpsdSystemAction.RestartServices);
        await Ui.UntilAsync(() => panel.Status.Text == Loc.F("wpsd.status.actionDone", title), "the restart");

        hotspot.Drops = true;
        ask = await AskAsync(WpsdSystemAction.Reboot);
        ask.Click(ask.Action);
        await Ui.UntilAsync(() => panel.Status.Text == Loc.F("wpsd.status.actionNoReply", WpsdText.ActionTitle(WpsdSystemAction.Reboot)), "the reboot");
        Assert.Equal(["GET /admin/system_api.php?action=restart_wpsd_services&format=json", "GET /admin/system_api.php?action=reboot&format=json"], hotspot.Commands);

        // One that is gone: said, and the list stays.
        hotspot.Dispose();
        await Ui.UntilAsync(() => panel.HeardError.Text?.Length > 0, "the failure");
        Assert.Equal(2, panel.Heard.Children.Count);
        Assert.True(panel.Link.IsEnabled);
    });

    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("es"), InlineData("it"), InlineData("fr")]
    public async Task ItFitsInEveryLanguage(string language)
    {
        var before = CultureInfo.DefaultThreadCurrentUICulture;
        try
        {
            await RunAsync(async (window, hotspot, radio) =>
            {
                CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo(language);
                var panel = await OpenLoadedAsync(window);
                (panel.Width, panel.Height) = (panel.MinWidth, panel.MinHeight);
                await Task.Delay(50);
                panel.Picture($"hotspot-{language}");
                Assert.True(panel.Reflectors.Bounds.Height > 60, $"the list is {panel.Reflectors.Bounds.Height} high");
                foreach (var control in panel.GetVisualDescendants().OfType<Control>().Where(c => c is Button or TextBlock && c.IsEffectivelyVisible))
                {
                    var end = control.TranslatePoint(new(control.Bounds.Width, 0), panel)!.Value.X;
                    Assert.True(end <= panel.Width + 0.5, $"{control.GetType().Name} {(control as TextBlock)?.Text} reaches {end}");
                }
            });
        }
        finally
        {
            CultureInfo.DefaultThreadCurrentUICulture = before;
        }
    }
}
