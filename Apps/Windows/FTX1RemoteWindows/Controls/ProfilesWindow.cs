using System.Runtime.InteropServices;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Settings;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FTX1RemoteWindows.Controls;

/// What the Profiles window needs of the main window.
public sealed record ProfileRigHost(
    Func<string?> BlockReason,
    Func<IProfileRig?> Rig,
    Action<bool> SetBusy,
    Action DidApply);

/// Saved snapshots of the rig's settings — the Mac's Tools → Profiles
/// (ProfilesWindow.swift). Applying shows what would change first, by group,
/// each with a checkbox, and keeps the settings from before as an undo.
public sealed class ProfilesWindow : Window
{
    private readonly ProfileRigHost _host;
    private readonly ProfileStore _store = new();

    private readonly Grid _root = new() { Padding = new Thickness(12), RowSpacing = 10 };
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly TextBlock _emptyText = new()
    {
        Text = Loc.S("profiles.empty"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20),
    };
    private readonly StackPanel _busyPanel = new() { Spacing = 6, Visibility = Visibility.Collapsed };
    private readonly TextBlock _busyText = new();
    private readonly ProgressBar _progress = new() { Maximum = 1 };
    private readonly Button _cancelButton = new() { Content = Loc.S("common.cancel") };
    private readonly TextBlock _messageText = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, MaxLines = 6 };

    private readonly Button _newButton = new() { Content = Loc.S("profiles.new") };
    private readonly Button _applyButton = new() { Content = Loc.S("profiles.apply") };
    private readonly Button _updateButton = new() { Content = Loc.S("profiles.update") };
    private readonly Button _undoButton = new() { Content = Loc.S("profiles.undo") };
    private readonly Button _renameButton = new() { Content = Loc.S("profiles.rename") };
    private readonly Button _deleteButton = new() { Content = Loc.S("profiles.delete") };
    private readonly Button _importButton = new() { Content = Loc.S("profiles.import") };
    private readonly Button _exportButton = new() { Content = Loc.S("profiles.export") };

    private CancellationTokenSource? _work;
    /// A dialog or picker is open: WinUI allows only one dialog at a time.
    private bool _asking;

    public ProfilesWindow(ProfileRigHost host)
    {
        _host = host;
        Title = Loc.S("profiles.title");
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(720 * scale), (int)(560 * scale)));
        Build();
        Content = _root;
        ApplyTheme();
        Rebuild(null);
        Closed += (_, _) => _work?.Cancel();
    }

    public void ApplyTheme()
    {
        ThemeEngine.ApplyTo(_root);
        _root.Background = ThemeEngine.WindowBackground;
    }

    // MARK: Layout

    private void Build()
    {
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AutomationProperties.SetName(_list, Loc.S("profiles.title"));
        _list.SelectionChanged += (_, _) => UpdateButtons();
        _list.DoubleTapped += async (_, _) =>
        {
            if (Selected is { } profile)
            {
                await ReviewAsync(profile);
            }
        };
        _root.Children.Add(_list);
        _root.Children.Add(_emptyText);

        var status = new StackPanel { Spacing = 6 };
        var progressRow = new Grid { ColumnSpacing = 10 };
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var bar = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(_busyText);
        bar.Children.Add(_progress);
        progressRow.Children.Add(bar);
        _cancelButton.Click += (_, _) => _work?.Cancel();
        Grid.SetColumn(_cancelButton, 1);
        progressRow.Children.Add(_cancelButton);
        _busyPanel.Children.Add(progressRow);
        status.Children.Add(_busyPanel);
        status.Children.Add(_messageText);
        Grid.SetRow(status, 1);
        _root.Children.Add(status);

        _newButton.Click += async (_, _) =>
        {
            if (await AskNameAsync(Loc.S("profiles.newTitle"), "") is { } name)
            {
                await SnapshotAsync(name, null);
            }
        };
        _applyButton.Click += async (_, _) =>
        {
            if (Selected is { } profile)
            {
                await ReviewAsync(profile);
            }
        };
        _updateButton.Click += async (_, _) =>
        {
            if (Selected is { } profile
                && await ConfirmAsync(Loc.F("profiles.updateConfirm", profile.Name), Loc.S("profiles.update")))
            {
                await SnapshotAsync(profile.Name, profile);
            }
        };
        _undoButton.Click += async (_, _) =>
        {
            if (_store.Backup is { } backup)
            {
                await ReviewAsync(backup);
            }
        };
        _renameButton.Click += async (_, _) =>
        {
            if (Selected is { } profile && await AskNameAsync(Loc.S("profiles.renameTitle"), profile.Name) is { } name)
            {
                TryStore(() => _store.Save(profile with { Name = name }));
                Rebuild(profile.Id);
            }
        };
        _deleteButton.Click += async (_, _) =>
        {
            if (Selected is { } profile
                && await ConfirmAsync(Loc.F("profiles.deleteConfirm", profile.Name), Loc.S("profiles.delete")))
            {
                TryStore(() => _store.Delete(profile));
                Rebuild(null);
            }
        };
        _importButton.Click += async (_, _) => await ImportAsync();
        _exportButton.Click += async (_, _) => await ExportAsync();

        var buttons = new StackPanel { Spacing = 6 };
        buttons.Children.Add(ButtonRow([_newButton, _applyButton, _updateButton], [_undoButton]));
        buttons.Children.Add(ButtonRow([_renameButton, _deleteButton], [_importButton, _exportButton]));
        Grid.SetRow(buttons, 2);
        _root.Children.Add(buttons);
    }

    private static Grid ButtonRow(Button[] left, Button[] right)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var sides = new[] { left, right };
        for (var i = 0; i < sides.Length; i++)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var button in sides[i])
            {
                panel.Children.Add(button);
            }
            Grid.SetColumn(panel, i);
            row.Children.Add(panel);
        }
        return row;
    }

    private RadioProfile? Selected =>
        (_list.SelectedItem as ListViewItem)?.Tag is Guid id ? _store.Profiles.FirstOrDefault(p => p.Id == id) : null;

    private void Rebuild(Guid? select)
    {
        _list.Items.Clear();
        foreach (var profile in _store.Profiles)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = profile.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            var date = new TextBlock
            {
                Text = profile.Created.ToLocalTime().ToString("g", Loc.OsCulture),
                Foreground = new SolidColorBrush(Colors.Gray),
            };
            Grid.SetColumn(date, 1);
            row.Children.Add(date);
            var item = new ListViewItem { Content = row, Tag = profile.Id, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(item, profile.Name);
            _list.Items.Add(item);
            if (profile.Id == select)
            {
                _list.SelectedItem = item;
            }
        }
        _emptyText.Visibility = _store.Profiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var idle = _work is null;
        var selected = Selected is not null;
        _newButton.IsEnabled = idle;
        _importButton.IsEnabled = idle;
        _applyButton.IsEnabled = idle && selected;
        _updateButton.IsEnabled = idle && selected;
        _renameButton.IsEnabled = idle && selected;
        _deleteButton.IsEnabled = idle && selected;
        _exportButton.IsEnabled = idle && selected;
        _undoButton.IsEnabled = idle && _store.Backup is not null;
    }

    // MARK: Reading and writing the rig

    private async Task RunAsync(bool applying, Func<IProfileRig, CancellationToken, Task> work)
    {
        if (_work is not null)
        {
            return;
        }
        if (_host.BlockReason() is { } reason)
        {
            _messageText.Text = reason;
            return;
        }
        if (_host.Rig() is not { } rig)
        {
            return;
        }
        using var cancellation = new CancellationTokenSource();
        _work = cancellation;
        _host.SetBusy(true);
        _messageText.Text = "";
        _busyText.Text = Loc.S(applying ? "profiles.writing" : "profiles.reading");
        _progress.Value = 0;
        _busyPanel.Visibility = Visibility.Visible;
        UpdateButtons();
        try
        {
            await work(rig, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            _messageText.Text = Loc.S("profiles.cancelled");
        }
        catch (Exception ex)
        {
            AppLog.Write($"profiles: {ex.Message}");
            _messageText.Text = Loc.F("profiles.failed", ex.Message);
        }
        finally
        {
            _host.SetBusy(false);
            _work = null;
            _busyPanel.Visibility = Visibility.Collapsed;
            UpdateButtons();
        }
    }

    private void Progress(int done, int total)
    {
        _progress.Maximum = Math.Max(total, 1);
        _progress.Value = done;
    }

    /// A new profile, or replacing's settings taken again.
    private Task SnapshotAsync(string name, RadioProfile? replacing) => RunAsync(applying: false, async (rig, cancel) =>
    {
        var values = await new ProfileEngine(rig).CaptureAsync(Progress, cancel);
        var profile = new RadioProfile { Name = name, Values = values };
        if (replacing is not null)
        {
            profile = profile with { Id = replacing.Id };
        }
        _store.Save(profile);
        Rebuild(profile.Id);
        _messageText.Text = Loc.F("profiles.saved", name, values.Count, ProfileCatalog.Items.Length - values.Count);
    });

    /// Reads the rig, shows what applying would change, and writes it.
    private async Task ReviewAsync(RadioProfile profile)
    {
        Dictionary<string, string>? current = null;
        await RunAsync(applying: false, async (rig, cancel) =>
            current = await new ProfileEngine(rig).CaptureAsync(Progress, cancel));
        if (current is null)
        {
            return;
        }
        var changes = new ProfileEngine(EmptyRig.Instance).Differences(profile.Values, current);
        if (await ShowReviewAsync(profile, changes) is not { } groups)
        {
            return;
        }
        await RunAsync(applying: true, async (rig, cancel) =>
        {
            // Keeping what's there now, except while going back to it.
            if (profile.Id != _store.Backup?.Id)
            {
                _store.SaveBackup(new RadioProfile { Name = Loc.S("profiles.beforeLastApply"), Values = current });
            }
            ProfileApplyReport report;
            try
            {
                report = await new ProfileEngine(rig).ApplyAsync(
                    profile.Values, current, groups,
                    shouldStop: () => _host.BlockReason() is not null,
                    progress: Progress, cancellationToken: cancel);
            }
            finally
            {
                _host.DidApply();
            }
            var lines = new List<string> { Loc.F("profiles.written", report.Written) };
            if (report.Stopped)
            {
                lines.Add(Loc.S("profiles.stopped"));
            }
            if (report.Failed.Count > 0)
            {
                lines.Add(Loc.F("profiles.notTaken",
                    string.Join(", ", report.Failed.Select(id => ProfileCatalog.ById.TryGetValue(id, out var item) ? item.Label : id))));
            }
            _messageText.Text = string.Join("\n", lines);
        });
    }

    /// The groups to write, or null when cancelled.
    private async Task<HashSet<ProfileGroup>?> ShowReviewAsync(RadioProfile profile, List<ProfileChange> changes)
    {
        var content = new StackPanel { Spacing = 8, Width = 480 };
        var included = new Dictionary<ProfileGroup, CheckBox>();
        if (changes.Count == 0)
        {
            content.Children.Add(new TextBlock { Text = Loc.S("profiles.noDifferences"), TextWrapping = TextWrapping.Wrap });
        }
        foreach (var group in Enum.GetValues<ProfileGroup>())
        {
            var rows = new StackPanel { Spacing = 2, Margin = new Thickness(28, 0, 12, 4) };
            var count = 0;
            foreach (var change in changes)
            {
                if (!ProfileCatalog.ById.TryGetValue(change.Id, out var item) || item.Group != group)
                {
                    continue;
                }
                count++;
                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = item.Label, TextWrapping = TextWrapping.Wrap, FontSize = 13 });
                var values = new TextBlock
                {
                    Text = $"{item.DisplayValue(change.Current)} → {item.DisplayValue(change.Target)}",
                    TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Right, MaxWidth = 220, FontSize = 13,
                };
                Grid.SetColumn(values, 1);
                row.Children.Add(values);
                rows.Children.Add(row);
            }
            if (count == 0)
            {
                continue;
            }
            var title = ProfileCatalog.MenuName(group)
                ?? Loc.S(group == ProfileGroup.Operating ? "profiles.group.operating" : "profiles.group.functions");
            var check = new CheckBox
            {
                Content = new TextBlock { Text = $"{title} ({count})", FontWeight = FontWeights.SemiBold },
                IsChecked = true,
            };
            check.Checked += (_, _) => rows.Opacity = 1;
            check.Unchecked += (_, _) => rows.Opacity = 0.4;
            included[group] = check;
            content.Children.Add(check);
            content.Children.Add(rows);
        }

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new ScrollViewer { Content = content, MaxHeight = 320 });
        if (changes.Count > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = Loc.S("profiles.bandModeNote"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Width = 480,
                Foreground = new SolidColorBrush(Colors.Gray),
            });
        }
        var dialog = new ContentDialog
        {
            Title = profile.Name,
            Content = body,
            PrimaryButtonText = changes.Count > 0 ? Loc.S("profiles.applyNow") : "",
            CloseButtonText = Loc.S("common.cancel"),
            DefaultButton = changes.Count > 0 ? ContentDialogButton.Primary : ContentDialogButton.Close,
            XamlRoot = _root.XamlRoot,
            RequestedTheme = _root.RequestedTheme,
        };
        void UpdatePrimary() => dialog.IsPrimaryButtonEnabled = included.Values.Any(c => c.IsChecked == true);
        foreach (var check in included.Values)
        {
            check.Checked += (_, _) => UpdatePrimary();
            check.Unchecked += (_, _) => UpdatePrimary();
        }
        if (await ShowAsync(dialog) != ContentDialogResult.Primary)
        {
            return null;
        }
        return included.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key).ToHashSet();
    }

    // MARK: Dialogs and files

    private async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        if (_asking)
        {
            return ContentDialogResult.None;
        }
        _asking = true;
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            _asking = false;
        }
    }

    private async Task<bool> ConfirmAsync(string question, string action) =>
        await ShowAsync(new ContentDialog
        {
            Content = new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = action,
            CloseButtonText = Loc.S("common.cancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = _root.XamlRoot,
            RequestedTheme = _root.RequestedTheme,
        }) == ContentDialogResult.Primary;

    /// The trimmed name, or null when cancelled.
    private async Task<string?> AskNameAsync(string title, string initial)
    {
        var box = new TextBox { Text = initial, PlaceholderText = Loc.S("profiles.name") };
        AutomationProperties.SetName(box, Loc.S("profiles.name"));
        var dialog = new ContentDialog
        {
            Title = title,
            Content = box,
            PrimaryButtonText = Loc.S("common.ok"),
            CloseButtonText = Loc.S("common.cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = initial.Trim().Length > 0,
            XamlRoot = _root.XamlRoot,
            RequestedTheme = _root.RequestedTheme,
        };
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        return await ShowAsync(dialog) == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }

    private void TryStore(Action work)
    {
        try
        {
            work();
        }
        catch (Exception ex)
        {
            AppLog.Write($"profiles: {ex.Message}");
            _messageText.Text = Loc.F("profiles.failed", ex.Message);
        }
    }

    private async Task ImportAsync()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(AppWindow.Id);
        picker.FileTypeFilter.Add(".json");
        if (await picker.PickSingleFileAsync() is { } file)
        {
            TryStore(() => _store.Import(file.Path));
            Rebuild(Selected?.Id);
        }
    }

    private async Task ExportAsync()
    {
        if (Selected is not { } profile)
        {
            return;
        }
        var name = string.Join("-", profile.Name.Split(Path.GetInvalidFileNameChars()));
        var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = name };
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        picker.FileTypeChoices.Add("JSON", [".json"]);
        if (await picker.PickSaveFileAsync() is { } file)
        {
            TryStore(() => File.WriteAllText(file.Path, profile.Encoded()));
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// For Differences, which reads nothing.
    private sealed class EmptyRig : IProfileRig
    {
        public static readonly EmptyRig Instance = new();
        public Task<string?> ReadAsync(string command) => Task.FromResult<string?>(null);
        public Task WriteAsync(string command) => Task.CompletedTask;
        public Task WriteTextAsync(string command, string value) => Task.CompletedTask;
        public Task SetSubVfoMemoryModeAsync(bool memory) => Task.CompletedTask;
    }
}
