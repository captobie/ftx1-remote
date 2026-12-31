using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// Saved snapshots of the radio's settings: the Windows app's ProfilesWindow. Applying
/// one first shows what it would change, by group, and keeps the settings from before.
public sealed class ProfilesWindow : Window
{
    private static readonly FilePickerFileType Json = new("JSON") { Patterns = ["*.json"], MimeTypes = ["application/json"] };

    private readonly RigSession _session;
    private readonly Func<RigctldClient?> _client;
    private readonly Func<string?> _blockReason;
    private readonly ProfileStore _store;
    private readonly TextBlock _empty = new()
    {
        Text = Loc.S("profiles.empty"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Opacity = 0.7,
        MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Grid _busy = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12, IsVisible = false };
    private readonly TextBlock _busyText = new();
    private readonly ProgressBar _progress = new();
    private CancellationTokenSource? _work;

    internal ListBox List { get; } = new();
    internal Button New { get; } = new() { Content = Loc.S("profiles.new") };
    internal Button Apply { get; } = new() { Content = Loc.S("profiles.apply") };
    internal Button Update { get; } = new() { Content = Loc.S("profiles.update") };
    internal Button Undo { get; } = new() { Content = Loc.S("profiles.undo") };
    internal Button Rename { get; } = new() { Content = Loc.S("profiles.rename") };
    internal Button Delete { get; } = new() { Content = Loc.S("profiles.delete") };
    internal Button Import { get; } = new() { Content = Loc.S("profiles.import") };
    internal Button Export { get; } = new() { Content = Loc.S("profiles.export") };
    internal Button CancelButton { get; } = new() { Content = Loc.S("common.cancel") };
    internal SelectableTextBlock Message { get; } = new() { TextWrapping = TextWrapping.Wrap };
    internal AskWindow? Question { get; private set; }
    internal bool IsBusy => _work is not null;
    /// The system's file dialogs; the tests answer in their place.
    internal Func<Task<string?>> PickImport { get; set; }
    internal Func<string, Task<string?>> PickExport { get; set; }

    /// <paramref name="blockReason"/>: why the radio can't be read or written now. Asked
    /// again before every write, so keying the radio stops an apply.
    public ProfilesWindow(RigSession session, Func<RigctldClient?> client, Func<string?> blockReason, string folder)
    {
        (_session, _client, _blockReason, _store) = (session, client, blockReason, new ProfileStore(folder));
        Title = Loc.S("profiles.title");
        (Width, Height, MinWidth, MinHeight) = (720, 560, 520, 340);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormPanel.FitScreen(this);

        AutomationProperties.SetName(List, Title);
        List.ItemTemplate = new FuncDataTemplate<RadioProfile>((profile, _) => profile is null ? null : Row(profile));
        List.SelectionChanged += (_, _) => ShowButtons();
        List.DoubleTapped += async (_, _) => await ReviewAsync(Selected);

        var progress = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { _busyText, _progress } };
        Grid.SetColumn(CancelButton, 1);
        _busy.Children.AddRange([progress, CancelButton]);
        CancelButton.Click += (_, _) => _work?.Cancel();

        New.Click += async (_, _) =>
        {
            if (await AskNameAsync(Loc.S("profiles.newTitle"), "") is { } name)
            {
                await SnapshotAsync(name, null);
            }
        };
        Apply.Click += async (_, _) => await ReviewAsync(Selected);
        Undo.Click += async (_, _) => await ReviewAsync(_store.Backup);
        Update.Click += async (_, _) =>
        {
            if (Selected is { } profile && await ConfirmAsync(Loc.F("profiles.updateConfirm", profile.Name), Loc.S("profiles.update")))
            {
                await SnapshotAsync(profile.Name, profile);
            }
        };
        Rename.Click += async (_, _) =>
        {
            if (Selected is { } profile && await AskNameAsync(Loc.S("profiles.renameTitle"), profile.Name) is { } name)
            {
                Try(() => _store.Save(profile with { Name = name }));
                ShowProfiles(profile.Id);
            }
        };
        Delete.Click += async (_, _) =>
        {
            if (Selected is { } profile && await ConfirmAsync(Loc.F("profiles.deleteConfirm", profile.Name), Loc.S("profiles.delete")))
            {
                Try(() => _store.Delete(profile));
                ShowProfiles(null);
            }
        };
        PickImport = async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { FileTypeFilter = [Json] });
            return files.Count > 0 ? files[0].TryGetLocalPath() : null;
        };
        PickExport = async name => (await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = name, DefaultExtension = "json", FileTypeChoices = [Json],
        }))?.TryGetLocalPath();
        Import.Click += async (_, _) => await TryAsync(async () =>
        {
            if (await PickImport() is { } path)
            {
                _store.Import(path);
                ShowProfiles(Selected?.Id);
            }
        });
        Export.Click += async (_, _) => await TryAsync(async () =>
        {
            if (Selected is { } profile
                && await PickExport(string.Join("-", profile.Name.Split(Path.GetInvalidFileNameChars())) + ".json") is { } path)
            {
                await File.WriteAllTextAsync(path, profile.Encoded());
            }
        });

        var buttons = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        buttons.Children.AddRange([New, Apply, Update, Undo, Rename, Delete, Import, Export]);
        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto,Auto"), RowSpacing = 10, Margin = new Thickness(12) };
        root.Children.Add(new Panel { Children = { List, _empty } });
        foreach (var (row, control) in new Control[] { _busy, new ScrollViewer { Content = Message, MaxHeight = 110 }, buttons }.Index())
        {
            Grid.SetRow(control, row + 1);
            root.Children.Add(control);
        }
        Content = root;
        Closed += (_, _) => _work?.Cancel();
        ShowProfiles(null);
    }

    private RadioProfile? Selected => List.SelectedItem as RadioProfile;

    private static Grid Row(RadioProfile profile)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        var date = new TextBlock { Text = profile.Created.ToLocalTime().ToString("g", Loc.OsCulture), Opacity = 0.7 };
        Grid.SetColumn(date, 1);
        row.Children.AddRange([new TextBlock { Text = profile.Name, TextTrimming = TextTrimming.CharacterEllipsis }, date]);
        return row;
    }

    private void ShowProfiles(Guid? select)
    {
        List.ItemsSource = _store.Profiles.ToList();
        List.SelectedItem = _store.Profiles.FirstOrDefault(profile => profile.Id == select);
        _empty.IsVisible = _store.Profiles.Count == 0;
        ShowButtons();
    }

    private void ShowButtons()
    {
        List.IsEnabled = New.IsEnabled = Import.IsEnabled = !IsBusy;
        Apply.IsEnabled = Update.IsEnabled = Rename.IsEnabled = Delete.IsEnabled = Export.IsEnabled = !IsBusy && Selected is not null;
        Undo.IsEnabled = !IsBusy && _store.Backup is not null;
    }

    // Reading and writing the radio

    private async Task RunAsync(string what, Func<IProfileRig, CancellationToken, Task> work)
    {
        if (IsBusy)
        {
            return;
        }
        if (_blockReason() is { } reason)
        {
            Message.Text = reason;
            return;
        }
        if (_client() is not { } client)
        {
            return;
        }
        using var cancellation = new CancellationTokenSource();
        _work = cancellation;
        _session.ProfileBusy = true;   // the slow polls stand aside
        Message.Text = "";
        _busyText.Text = Loc.S(what);
        _progress.Value = 0;
        _busy.IsVisible = true;
        ShowButtons();
        try
        {
            await work(new RigctldProfileRig(client), cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            Message.Text = Loc.S("profiles.cancelled");
        }
        catch (Exception ex)
        {
            Failed(ex);
        }
        finally
        {
            _session.ProfileBusy = false;
            _work = null;
            _busy.IsVisible = false;
            ShowButtons();
        }
    }

    private void Progress(int done, int total) => (_progress.Maximum, _progress.Value) = (Math.Max(total, 1), done);

    /// A new profile, or the settings of <paramref name="replacing"/> taken again.
    private Task SnapshotAsync(string name, RadioProfile? replacing) => RunAsync("profiles.reading", async (rig, cancel) =>
    {
        var values = await new ProfileEngine(rig).CaptureAsync(Progress, cancel);
        var profile = new RadioProfile { Name = name, Values = values };
        if (replacing is not null)
        {
            profile = profile with { Id = replacing.Id };
        }
        _store.Save(profile);
        ShowProfiles(profile.Id);
        Message.Text = Loc.F("profiles.saved", name, values.Count, ProfileCatalog.Items.Length - values.Count);
    });

    /// Reads the radio, shows what applying would change, and writes it.
    private async Task ReviewAsync(RadioProfile? profile)
    {
        Dictionary<string, string>? current = null;
        List<ProfileChange> changes = [];
        if (profile is null || IsBusy || Question is not null)
        {
            return;
        }
        await RunAsync("profiles.reading", async (rig, cancel) =>
        {
            var engine = new ProfileEngine(rig);
            current = await engine.CaptureAsync(Progress, cancel);
            changes = engine.Differences(profile.Values, current);
        });
        if (current is null || await AskGroupsAsync(profile, changes) is not { } groups)
        {
            return;
        }
        await RunAsync("profiles.writing", async (rig, cancel) =>
        {
            // What is there now, except while going back to it.
            if (profile.Id != _store.Backup?.Id)
            {
                _store.SaveBackup(new RadioProfile { Name = Loc.S("profiles.beforeLastApply"), Values = current });
            }
            ProfileApplyReport report;
            try
            {
                report = await new ProfileEngine(rig).ApplyAsync(profile.Values, current, groups,
                    shouldStop: () => _blockReason() is not null, progress: Progress, cancellationToken: cancel);
            }
            finally
            {
                _session.ProfileDidApply();
            }
            var lines = new List<string> { Loc.F("profiles.written", report.Written) };
            if (report.Stopped)
            {
                lines.Add(Loc.S("profiles.stopped"));
            }
            if (report.Failed.Count > 0)
            {
                lines.Add(Loc.F("profiles.notTaken", string.Join(", ", report.Failed.Select(id => ProfileCatalog.ById[id].Label))));
            }
            Message.Text = string.Join("\n", lines);
        });
    }

    // Questions

    /// The groups to write; null when cancelled.
    private async Task<HashSet<ProfileGroup>?> AskGroupsAsync(RadioProfile profile, List<ProfileChange> changes)
    {
        if (changes.Count == 0)
        {
            await AskAsync(new AskWindow(profile.Name, AskWindow.Paragraph(Loc.S("profiles.noDifferences")), action: null));
            return null;
        }
        var list = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 20, 0) };
        var content = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 10 };
        var note = FormPanel.Secondary(Loc.S("profiles.bandModeNote"));
        Grid.SetRow(note, 1);
        content.Children.AddRange([new ScrollViewer { Content = list, AllowAutoHide = false }, note]);
        var question = new AskWindow(profile.Name, content, Loc.S("profiles.applyNow"));
        var checks = new Dictionary<ProfileGroup, CheckBox>();
        foreach (var group in changes.GroupBy(change => ProfileCatalog.ById[change.Id].Group).OrderBy(group => group.Key))
        {
            var rows = new StackPanel { Spacing = 2, Margin = new Thickness(28, 0, 0, 4) };
            foreach (var change in group)
            {
                var item = ProfileCatalog.ById[change.Id];
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 12 };
                var values = AskWindow.Paragraph($"{item.DisplayValue(change.Current)} → {item.DisplayValue(change.Target)}");
                values.TextAlignment = TextAlignment.Right;
                Grid.SetColumn(values, 1);
                row.Children.AddRange([AskWindow.Paragraph(item.Label), values]);
                rows.Children.Add(row);
            }
            var name = ProfileCatalog.MenuName(group.Key)
                ?? Loc.S(group.Key == ProfileGroup.Operating ? "profiles.group.operating" : "profiles.group.functions");
            var check = new CheckBox { Content = $"{name} ({group.Count()})", FontWeight = FontWeight.SemiBold, IsChecked = true };
            check.IsCheckedChanged += (_, _) =>
            {
                rows.Opacity = check.IsChecked == true ? 1 : 0.4;
                question.Action.IsEnabled = checks.Values.Any(c => c.IsChecked == true);
            };
            checks[group.Key] = check;
            list.Children.AddRange([check, rows]);
        }
        return await AskAsync(question) ? checks.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key).ToHashSet() : null;
    }

    private Task<bool> ConfirmAsync(string question, string action) =>
        AskAsync(new AskWindow(Title!, AskWindow.Paragraph(question), action, risky: true));

    /// Trimmed; null when cancelled.
    private async Task<string?> AskNameAsync(string title, string name)
    {
        var box = new TextBox { Text = name, PlaceholderText = Loc.S("profiles.name") };
        AutomationProperties.SetName(box, Loc.S("profiles.name"));
        var question = new AskWindow(title, box, Loc.S("common.ok"));
        void Check() => question.Action.IsEnabled = !string.IsNullOrWhiteSpace(box.Text);
        box.TextChanged += (_, _) => Check();
        Check();
        question.Opened += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        return await AskAsync(question) ? box.Text!.Trim() : null;
    }

    private async Task<bool> AskAsync(AskWindow question)
    {
        if (Question is not null || !IsVisible)
        {
            return false;
        }
        Question = question;
        try
        {
            return await question.ShowDialog<bool>(this);
        }
        finally
        {
            Question = null;
        }
    }

    // Files

    private void Failed(Exception ex)
    {
        AppLog.Write($"profiles: {ex.Message}");
        Message.Text = Loc.F("profiles.failed", ex.Message);
    }

    private void Try(Action work)
    {
        try
        {
            work();
        }
        catch (Exception ex)
        {
            Failed(ex);
        }
    }

    private async Task TryAsync(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            Failed(ex);
        }
    }
}
