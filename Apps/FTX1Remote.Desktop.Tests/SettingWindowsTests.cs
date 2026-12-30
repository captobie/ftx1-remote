using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// Deep Settings and Profiles, against the fake radio.
public sealed class SettingWindowsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private Task RunAsync(Func<MainWindow, FakeRigctld, Task> test) => Ui.RunAsync(async () =>
    {
        using var radio = new FakeRigctld();
        var settings = DesktopSettings.Load(Path.Combine(_folder, "settings.json"));
        (settings.Host, settings.ShowsMenu) = ("127.0.0.1", true);
        var window = new MainWindow(settings, radio.Port, TimeSpan.FromMilliseconds(100), new FakeOutput(), audioPort: 9, dataFolder: _folder);
        window.Session.Options.PollIntervalMs = () => 50;
        window.Session.Options.SlowPollEvery = () => 2;
        window.Height = 1100;
        window.Show();
        try
        {
            window.Click(window.Find<Button>("ConnectButton"));
            await Ui.UntilAsync(() => window.Session.State is { SubVfoMemoryRaw: not null, VfoMemoryRaw: not null }, "the first polls");
            await test(window, radio);
        }
        finally
        {
            window.Close();
            await Ui.UntilAsync(() => !window.IsVisible, "the window to close");
            Assert.True(window.DeepSettings is null && window.Profiles is null);
        }
    });

    // Deep Settings

    private static async Task<DeepSettingsWindow> OpenDeepAsync(MainWindow window, string button)
    {
        while (window.Session.Menu.Page != MenuPage.Fm)
        {
            window.Click(window.Menu.Buttons.Single(b => b.Cell.Top == "▶").Button);
            await Task.Delay(50);
        }
        window.Click(window.Menu.Buttons.Single(b => b.Cell.Bottom() == "SETTING" && b.Cell.Top == button).Button);
        await ReadAsync(window.DeepSettings!);
        return window.DeepSettings!;
    }

    private static Task ReadAsync(DeepSettingsWindow deep) => Ui.UntilAsync(() => !deep.IsReading, "the tab");

    private static DeepSettingItem Item(int p1, int p2, int p3) => DeepSettingsCatalog.Items.Single(i => (i.P1, i.P2, i.P3) == (p1, p2, p3));

    private static T Editor<T>(DeepSettingsWindow deep, DeepSettingItem item) where T : Control =>
        deep.Editor(item) as T ?? deep.Editor(item)!.GetVisualDescendants().OfType<T>().First();

    private static List<string> Sent(FakeRigctld radio) =>
        radio.Since(0).Where(l => l.StartsWith("w EX") || (l.StartsWith("W EX") && l.EndsWith(" 0"))).ToList();

    [Fact]
    public Task EachKindOfSettingIsSent() => RunAsync(async (window, radio) =>
    {
        var deep = await OpenDeepAsync(window, "RADIO");
        deep.Picture("deep-radio");
        var items = DeepSettingsCatalog.ItemsForTab(1, 1).ToList();
        Assert.All(items.Where(i => i.ValueType is not DeepSettingValueType.Momentary), i => Assert.NotNull(deep.Editor(i)));
        Assert.Empty(Sent(radio));   // reading sends nothing

        var choice = items.First(i => i.ValueType is DeepSettingValueType.Enumeration);
        Editor<ComboBox>(deep, choice).SelectedIndex = 1;
        var cases = ((DeepSettingValueType.Enumeration)choice.ValueType).Cases;
        string Line(DeepSettingItem i, object value) => $"W EX{i.P1:00}{i.P2:00}{i.P3:00}{i.Encode(value)}; 0";
        await Ui.UntilAsync(() => Sent(radio).SequenceEqual([Line(choice, cases[1].Index)]), "the choice");

        // Typed: once, when it is done; beyond the range: its end.
        var number = items.First(i => i.ValueType is DeepSettingValueType.IntRange { Max: >= 1000, Step: 20 });
        var box = Editor<NumericUpDown>(deep, number);
        box.BringIntoView();
        await Task.Delay(50);
        var text = box.GetVisualDescendants().OfType<TextBox>().First();
        // Below its range; passing through the field leaves it so.
        Assert.Equal(0, box.Value);
        text.Focus();
        deep.Tabs.Focus();
        await Task.Delay(100);
        Assert.Equal(0, box.Value);
        Assert.Single(Sent(radio));
        foreach (var (typed, sent) in new[] { ("507", 500), ("99999", 4000) })
        {
            text.Focus();
            text.SelectAll();
            deep.KeyTextInput(typed);
            await Task.Delay(50);
            var before = Sent(radio).Count;
            deep.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Ui.UntilAsync(() => Sent(radio).Count > before, typed);
            Assert.Equal(Line(number, sent), Sent(radio).Last());
        }
        Assert.Equal(3, Sent(radio).Count);
        // The arrow keys and buttons: each step.
        deep.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        await Ui.UntilAsync(() => Sent(radio).Last() == Line(number, 3980), "a step down");

        // The wheel scrolls, whatever has the focus.
        var at = box.TranslatePoint(new Point(20, 10), deep)!.Value;
        deep.MouseWheel(at, new Vector(0, 1));
        await Task.Delay(100);
        Assert.Equal(4, Sent(radio).Count);
    });

    [Fact]
    public Task TextsAndActions() => RunAsync(async (window, radio) =>
    {
        var deep = await OpenDeepAsync(window, "APRS");
        var tabs = DeepSettingsCatalog.Tabs([6, 7, 8]);
        deep.Tabs.SelectedIndex = tabs.FindIndex(t => t.Name == "BEACON TEXT");
        await ReadAsync(deep);
        var item = Item(7, 4, 4);
        var box = Editor<TextBox>(deep, item);
        box.BringIntoView();
        box.Focus();
        box.SelectAll();
        deep.KeyTextInput("QRV on 2 m; hi");
        Assert.Empty(Sent(radio));
        deep.Picture("deep-aprs");
        deep.Click(deep.RefreshButton);   // leaving the field sends it
        await Ui.UntilAsync(() => Sent(radio).SequenceEqual(["w EX070404QRV on 2 m hi;"]), "the text");
        await Ui.UntilAsync(() => !deep.IsReading && Editor<TextBox>(deep, item).Text == "QRV on 2 m hi", "reading it back");

        // Closing sends what is typed too.
        Editor<TextBox>(deep, item).Focus();
        Editor<TextBox>(deep, item).SelectAll();
        deep.KeyTextInput("73");
        deep.Close();
        await Ui.UntilAsync(() => Sent(radio).Last() == "W EX07040473; 0", "the last text");

        // Resets and the like are only listed.
        deep = await OpenDeepAsync(window, "EXTENSION");
        deep.Picture("deep-extension");
        var actions = DeepSettingsCatalog.Items.Where(i => i.ValueType is DeepSettingValueType.Momentary).ToList();
        Assert.NotEmpty(actions);
        for (var tab = 0; tab < deep.Tabs.ItemCount; tab++)
        {
            deep.Tabs.SelectedIndex = tab;
            await ReadAsync(deep);
            Assert.All(actions, i => Assert.True(deep.Editor(i) is null or TextBlock));
        }
        Assert.DoesNotContain(radio.Since(0), l => actions.Any(i => l.Contains($"EX{i.P1:00}{i.P2:00}{i.P3:00}")));
        Assert.Equal(2, Sent(radio).Count);
    });

    [Fact]
    public Task ItReadsAgainOnceTheRadioIsBack() => RunAsync(async (window, radio) =>
    {
        var deep = await OpenDeepAsync(window, "CW");
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => !deep.RefreshButton.IsEnabled, "the disconnect");
        Assert.Equal(Loc.S("common.notConnected"), deep.Status.Text);
        await Ui.UntilAsync(() => window.Find<Button>("ConnectButton").IsEnabled, "the button");
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => deep.RefreshButton.IsEnabled && !deep.IsReading, "the new reading");
        Assert.Contains(deep.GetVisualDescendants(), c => c is ToggleSwitch or ComboBox);
    });

    // Profiles

    private static ProfilesWindow OpenProfiles(MainWindow window)
    {
        window.Click(window.Find<Button>("ProfilesButton"));
        return window.Profiles!;
    }

    private static async Task<AskWindow> AskedAsync(ProfilesWindow profiles)
    {
        await Ui.UntilAsync(() => profiles.Question is { IsVisible: true }, "the question; " + profiles.Message.Text);
        await Task.Delay(30);
        return profiles.Question!;
    }

    private static async Task<RadioProfile> SnapshotAsync(ProfilesWindow profiles, string name)
    {
        profiles.Click(profiles.New);
        var ask = await AskedAsync(profiles);
        Assert.False(ask.Action.IsEnabled);
        ask.KeyTextInput(name);
        ask.Click(ask.Action);
        await Ui.UntilAsync(() => (profiles.List.SelectedItem as RadioProfile)?.Name == name && !profiles.IsBusy, "the snapshot");
        return (RadioProfile)profiles.List.SelectedItem!;
    }

    [Fact]
    public Task SnapshotApplyAndUndo() => RunAsync(async (window, radio) =>
    {
        var profiles = OpenProfiles(window);
        profiles.Picture("profiles-empty");
        Assert.False(profiles.Apply.IsEnabled || profiles.Undo.IsEnabled || profiles.Export.IsEnabled);
        var profile = await SnapshotAsync(profiles, "Portable");
        Assert.True(profile.Values.Count > 300, $"{profile.Values.Count} settings");
        Assert.DoesNotContain(radio.Since(0), l => l.StartsWith("W ") && l.EndsWith(" 0") && l != "W ST0; 0");

        profiles.Click(profiles.Apply);
        var ask = await AskedAsync(profiles);
        Assert.False(ask.Action.IsVisible);   // nothing to do
        ask.Click(ask.Cancel);
        await Ui.UntilAsync(() => profiles.Question is null, "the answer");

        await window.Session.Client!.SetMenuItemAsync(2, 2, 6, "1");
        await window.Session.Client.SendRawFireAndForgetAsync("RA01");
        var from = radio.Count;
        profiles.Click(profiles.Apply);
        ask = await AskedAsync(profiles);
        ask.Picture("profiles-review");
        var checks = ask.GetVisualDescendants().OfType<CheckBox>().ToList();
        Assert.Equal(2, checks.Count);
        checks.ForEach(c => c.IsChecked = false);
        Assert.False(ask.Action.IsEnabled);
        checks[0].IsChecked = true;   // the function settings: ATT
        ask.Click(ask.Action);
        await Ui.UntilAsync(() => profiles.Question is null && !profiles.IsBusy && profiles.Undo.IsEnabled, "the apply");
        Assert.Equal(["W RA00; 0"], radio.Since(from).Where(l => l.StartsWith("W ") && l.EndsWith(" 0")));
        Assert.Equal(Loc.F("profiles.written", 1), profiles.Message.Text);
        profiles.Picture("profiles-applied");

        from = radio.Count;
        profiles.Click(profiles.Undo);
        ask = await AskedAsync(profiles);
        ask.Click(ask.Action);
        await Ui.UntilAsync(() => radio.Since(from).Contains("W RA01; 0") && !profiles.IsBusy, "the undo");
        Assert.False(window.Session.ProfileBusy);
    });

    [Fact]
    public Task NamesFilesAndDelete() => RunAsync(async (window, radio) =>
    {
        var profiles = OpenProfiles(window);
        var profile = await SnapshotAsync(profiles, "A/B");
        var file = Path.Combine(_folder, "out.json");
        string? suggested = null;
        profiles.PickExport = name => Task.FromResult<string?>((suggested = name) is null ? null : file);
        profiles.PickImport = () => Task.FromResult<string?>(file);
        profiles.Click(profiles.Export);
        await Ui.UntilAsync(() => suggested is not null && File.Exists(file), "the file");
        Assert.Equal("A-B.json", suggested);

        profiles.Click(profiles.Rename);
        var ask = await AskedAsync(profiles);
        ask.KeyTextInput("Home");
        ask.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Ui.UntilAsync(() => (profiles.List.SelectedItem as RadioProfile)?.Name == "Home", "the name");
        profiles.Click(profiles.Import);
        await Ui.UntilAsync(() => profiles.List.ItemCount == 2, "the import");

        profiles.Click(profiles.Delete);
        ask = await AskedAsync(profiles);
        ask.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await Ui.UntilAsync(() => profiles.Question is null, "Escape");
        Assert.Equal(2, profiles.List.ItemCount);
        profiles.Click(profiles.Delete);
        ask = await AskedAsync(profiles);
        ask.Click(ask.Action);
        await Ui.UntilAsync(() => profiles.List.ItemCount == 1, "the delete");
        Assert.Equal("A/B", profiles.List.Items.OfType<RadioProfile>().Single().Name);
        await File.WriteAllTextAsync(file, "no profile");
        profiles.Click(profiles.Import);
        await Ui.UntilAsync(() => profiles.Message.Text?.Length > 0, "the refusal");
        Assert.Equal(1, profiles.List.ItemCount);
        Assert.Equal(profile.Values.Count, profiles.List.Items.OfType<RadioProfile>().Single().Values.Count);
    });

    [Fact]
    public Task NotWhileTransmittingAndNothingIsWrittenOnceItDoes() => RunAsync(async (window, radio) =>
    {
        var profiles = OpenProfiles(window);
        await SnapshotAsync(profiles, "One");
        foreach (var slot in Enumerable.Range(6, 5))
        {
            await window.Session.Client!.SetMenuItemAsync(2, 2, slot, "1");
        }
        profiles.Click(profiles.Apply);
        var ask = await AskedAsync(profiles);
        radio.Rig.FrontPanel("key");
        await Ui.UntilAsync(() => window.Session.State.Ptt, "the key");
        var from = radio.Count;
        ask.Click(ask.Action);
        await Ui.UntilAsync(() => profiles.Message.Text == Loc.S("profiles.notWhileTransmitting"), "the refusal");
        Assert.DoesNotContain(radio.Since(from), l => l.StartsWith("W EX") && l.EndsWith(" 0"));
        Assert.False(profiles.Undo.IsEnabled);
    });

    [Fact]
    public Task ASilentRadioLeavesAProfileAsItWas() => RunAsync(async (window, radio) =>
    {
        var profiles = OpenProfiles(window);
        var profile = await SnapshotAsync(profiles, "Good");
        radio.SlowCommand = "W EX010101; ;";
        profiles.Click(profiles.Update);
        var ask = await AskedAsync(profiles);
        ask.Click(ask.Action);
        await Ui.UntilAsync(() => profiles.IsBusy, "the reading");
        radio.RigSilent = true;
        for (var i = 0; profiles.IsBusy; i++)
        {
            Assert.True(i < 400, "waited 40 s for its end");
            await Task.Delay(100);
        }
        Assert.Equal(Loc.F("profiles.failed", Loc.S("profiles.radioSilent")), profiles.Message.Text);
        Assert.Equal(profile.Values.Count, new ProfileStore(Path.Combine(_folder, "profiles")).Profiles.Single().Values.Count);
    });

    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("es"), InlineData("it"), InlineData("fr")]
    public async Task TheyFitInEveryLanguage(string language)
    {
        var before = CultureInfo.DefaultThreadCurrentUICulture;
        try
        {
            await RunAsync(async (window, radio) =>
            {
                CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo(language);
                var profiles = OpenProfiles(window);
                var deep = await OpenDeepAsync(window, "OPERATION");
                foreach (var (shown, name) in new (Window, string)[] { (profiles, "profiles"), (deep, "deep") })
                {
                    (shown.Width, shown.Height) = (shown.MinWidth, shown.MinHeight);
                    await Task.Delay(50);
                    shown.Picture($"{name}-{language}");
                    foreach (var control in shown.GetVisualDescendants().OfType<Control>().Where(c => c is Button or TextBlock or ComboBox && c.IsEffectivelyVisible))
                    {
                        var right = control.TranslatePoint(new(control.Bounds.Width, 0), shown)!.Value.X;
                        Assert.True(right <= shown.Width + 0.5, $"{control.GetType().Name} {(control as TextBlock)?.Text} reaches {right}");
                    }
                }
            });
        }
        finally
        {
            CultureInfo.DefaultThreadCurrentUICulture = before;
        }
    }
}
