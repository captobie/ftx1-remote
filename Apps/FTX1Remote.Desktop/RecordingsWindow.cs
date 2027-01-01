using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FTX1Remote.Desktop.Audio;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The recordings, newest first: the Windows app's RecordingsWindow. Played on the
/// receive audio's output, over the radio's audio. Needs no radio.
public sealed class RecordingsWindow : Window
{
    private readonly RigAudio _audio;
    private readonly Func<string, bool> _isBeingRecorded;
    private readonly FileSystemWatcher? _watcher;
    private readonly DispatcherTimer _reloadTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly HashSet<string> _checked = [];
    private IReadOnlyList<Recording> _recordings = [];
    private string _playingName = "";

    private readonly ItemsControl _list = new() { ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()) };
    private readonly StackPanel _empty = new() { Spacing = 6, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock Count { get; } = new() { Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock Message { get; } = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.IndianRed };
    internal Button ExportSelected { get; } = new();
    internal Button DeleteSelected { get; } = new();
    internal Button DeleteAll { get; } = new() { Content = Loc.S("recordingsWindow.deleteAll") };
    internal Button RefreshButton { get; } = new() { Content = Loc.S("common.refresh") };
    internal Button OpenFolder { get; } = new() { Content = Loc.S("recordingsWindow.openFolder") };
    internal AskWindow? Question { get; private set; }
    /// The folder to export to; the tests put their own here.
    internal Func<Task<string?>> PickFolder { get; set; }
    internal IReadOnlyList<Recording> Shown => _recordings;

    /// <paramref name="isBeingRecorded"/>: of a file, which then can't be played or deleted.
    public RecordingsWindow(RigAudio audio, Func<string, bool> isBeingRecorded)
    {
        (_audio, _isBeingRecorded) = (audio, isBeingRecorded);
        Title = Loc.S("common.recordings");
        (Width, Height, MinWidth, MinHeight) = (760, 480, 560, 300);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormPanel.FitScreen(this);

        PickFolder = async () =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Loc.S("recordingsWindow.exportSelected") });
            return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        };
        ExportSelected.Click += async (_, _) => await ExportAsync();
        DeleteSelected.Click += async (_, _) => await DeleteSelectedAsync();
        DeleteAll.Click += async (_, _) => await DeleteAllAsync();
        RefreshButton.Click += (_, _) => Reload();
        OpenFolder.Click += (_, _) => ShowFolder();
        ToolTip.SetTip(OpenFolder, Loc.S("desktopRecordings.showFolder"));

        _empty.Children.Add(new TextBlock
        {
            Text = Loc.S("recordingsWindow.noRecordingsYet"), FontSize = 18, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
        });
        _empty.Children.Add(new TextBlock { Text = Loc.S("desktopRecordings.empty"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Opacity = 0.7 });
        _list.ItemTemplate = new FuncDataTemplate<Recording>((recording, _) => recording is null ? null : Row(recording));

        var toolbar = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        toolbar.Children.AddRange([Count, ExportSelected, DeleteSelected, DeleteAll, RefreshButton, OpenFolder]);
        var list = new Panel { Children = { new ScrollViewer { Content = _list, AllowAutoHide = false }, _empty } };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(12) };
        foreach (var (row, control) in new Control[] { toolbar, list, Message }.Index())
        {
            Grid.SetRow(control, row);
            root.Children.Add(control);
        }
        Content = root;

        _reloadTimer.Tick += (_, _) => Reload();
        _audio.PlayingChanged += PlayingChanged;
        try
        {
            _watcher = new FileSystemWatcher(Recordings.Directory, "*.wav") { NotifyFilter = NotifyFilters.FileName };
            // On a thread of the watcher's.
            void Changed(object sender, FileSystemEventArgs e) => Dispatcher.UIThread.Post(_reloadTimer.Start);
            _watcher.Created += Changed;
            _watcher.Deleted += Changed;
            _watcher.Renamed += Changed;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Refresh still works.
            AppLog.Write($"recordings: can't watch the folder: {ex.Message}");
        }
        Closed += (_, _) =>
        {
            _watcher?.Dispose();
            _reloadTimer.Stop();
            _audio.PlayingChanged -= PlayingChanged;
            _audio.StopPlaying();
        };
        Reload();
    }

    /// Reads the folder again; also when a recording starts or stops.
    public void Reload()
    {
        _reloadTimer.Stop();
        try
        {
            _recordings = Recordings.List();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message.Text = ex.Message;
        }
        _checked.IntersectWith(_recordings.Select(r => r.Path));
        ShowRows();
    }

    private void ShowRows()
    {
        _list.ItemsSource = _recordings.ToList();
        _empty.IsVisible = _recordings.Count == 0;
        Count.IsVisible = _recordings.Count > 0;
        Count.Text = Loc.P("recordingsWindow.recordingCount", _recordings.Count);
        DeleteAll.IsEnabled = _recordings.Any(r => !_isBeingRecorded(r.Path));
        ShowChecked();
    }

    private void ShowChecked()
    {
        ExportSelected.IsVisible = DeleteSelected.IsVisible = _checked.Count > 0;
        ExportSelected.Content = Loc.F("recordingsWindow.exportSelectedX", _checked.Count);
        DeleteSelected.Content = Loc.F("recordingsWindow.deleteSelectedX", _checked.Count);
    }

    private Grid Row(Recording recording)
    {
        var isRecording = _isBeingRecorded(recording.Path);
        var isPlaying = recording.Path == _audio.PlayingPath;

        var check = new CheckBox { IsChecked = _checked.Contains(recording.Path), IsEnabled = !isRecording, MinWidth = 0 };
        AutomationProperties.SetName(check, Loc.F("recordingsWindow.selectX", recording.Name));
        check.IsCheckedChanged += (_, _) =>
        {
            _ = check.IsChecked == true ? _checked.Add(recording.Path) : _checked.Remove(recording.Path);
            ShowChecked();
        };
        var play = RowButton(isPlaying ? "common.stop" : "recordingsWindow.play", recording);
        play.Click += (_, _) => Play(recording);
        var name = new TextBlock { Text = recording.Name, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(name, recording.Name);
        var detail = new TextBlock
        {
            FontSize = 12, Opacity = 0.7,
            Text = isRecording ? Loc.S("recordingsWindow.recording")
                : $"{recording.Date.ToString("g", Loc.OsCulture)} · {(int)recording.Duration.TotalMinutes}:{recording.Duration.Seconds:00}",
        };
        var rename = RowButton("recordingsWindow.rename", recording);
        rename.Click += async (_, _) => await RenameAsync(recording);
        var delete = RowButton("recordingsWindow.delete", recording);
        delete.Click += (_, _) =>
        {
            Delete([recording]);
            Reload();
        };
        play.IsEnabled = rename.IsEnabled = delete.IsEnabled = !isRecording;

        // Room at the end for the scroll bar.
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"), ColumnSpacing = 8, Margin = new Thickness(0, 4, 18, 4) };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, detail } };
        foreach (var (column, control) in new Control[] { check, play, text, rename, delete }.Index())
        {
            Grid.SetColumn(control, column);
            row.Children.Add(control);
        }
        return row;
    }

    private static Button RowButton(string key, Recording recording)
    {
        var button = new Button { Content = Loc.S(key), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(button, $"{Loc.S(key)}: {recording.Name}");
        return button;
    }

    // Playing

    private void Play(Recording recording)
    {
        Message.Text = "";
        if (_audio.PlayingPath == recording.Path)
        {
            _audio.StopPlaying();
            return;
        }
        _playingName = recording.Name;
        if (_audio.Play(recording.Path) is { } why)
        {
            CantPlay(why);
        }
    }

    private void PlayingChanged(string? why)
    {
        if (why is not null)
        {
            CantPlay(why);
        }
        ShowRows();
    }

    private void CantPlay(string why) => Message.Text = Loc.F("recordingPlayer.couldntPlayXX", _playingName, why);

    // Files

    private void Delete(IEnumerable<Recording> recordings)
    {
        foreach (var recording in recordings.Where(r => !_isBeingRecorded(r.Path)).ToList())
        {
            if (recording.Path == _audio.PlayingPath)
            {
                _audio.StopPlaying();
            }
            Recordings.Delete(recording);
        }
    }

    private async Task DeleteSelectedAsync()
    {
        var picked = _recordings.Where(r => _checked.Contains(r.Path)).ToList();
        if (picked.Count > 0 && await AskAsync(new AskWindow(Loc.S("recordingsWindow.deleteSelected"),
            AskWindow.Paragraph(Loc.P("recordingsWindow.deleteSelectedConfirm", picked.Count)), Loc.S("recordingsWindow.delete"), risky: true)))
        {
            Delete(picked);
            Reload();
        }
    }

    private async Task DeleteAllAsync()
    {
        // Only those the question counted: one recorded meanwhile stays.
        var all = _recordings.Where(r => !_isBeingRecorded(r.Path)).ToList();
        if (all.Count > 0 && await AskAsync(new AskWindow(Loc.S("recordingsWindow.deleteAll"),
            AskWindow.Paragraph(Loc.F("recordingsWindow.deleteAllXRecordings", all.Count)), Loc.S("recordingsWindow.deleteAll"), risky: true)))
        {
            Delete(all);
            Reload();
        }
    }

    private async Task RenameAsync(Recording recording)
    {
        var box = new TextBox { Text = recording.Name };
        box.AttachedToVisualTree += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        if (!await AskAsync(new AskWindow(Loc.S("recordingsWindow.renameRecording"), box, Loc.S("recordingsWindow.rename"))))
        {
            return;
        }
        if (recording.Path == _audio.PlayingPath)
        {
            _audio.StopPlaying();
        }
        Message.Text = Recordings.Rename(recording, box.Text ?? "") ?? "";
        Reload();
    }

    private async Task ExportAsync()
    {
        var picked = _recordings.Where(r => _checked.Contains(r.Path)).ToList();
        if (picked.Count == 0 || await PickFolder() is not { } folder)
        {
            return;
        }
        var copied = await Task.Run(() => Recordings.Export(picked, folder));
        var name = Path.GetFileName(folder.TrimEnd('/'));
        await AskAsync(new AskWindow(Loc.S("recordingsWindow.exportComplete"),
            AskWindow.Paragraph(Loc.P("recordingsWindow.exportedXOfY", picked.Count, copied, name.Length > 0 ? name : folder)), action: null));
    }

    private void ShowFolder()
    {
        try
        {
            var open = new ProcessStartInfo("xdg-open") { ArgumentList = { Recordings.Directory } };
            Process.Start(open)?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            // No desktop tools: the folder's place is as good.
            Message.Text = Recordings.Directory;
            AppLog.Write($"recordings: couldn't open the folder: {ex.Message}");
        }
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
            return await question.ShowDialog<bool?>(this) == true;
        }
        finally
        {
            Question = null;
        }
    }
}
