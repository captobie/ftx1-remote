using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The radio's programmed memory channels, to search and recall on MAIN or SUB, and
/// the radio's own memory scan: the Windows app's MemoryListWindow. The channels are
/// read once and kept (MemoryListStore); Refresh reads them again.
public sealed class MemoryListWindow : Window
{
    private readonly RigSession _session;
    private readonly MemoryListStore _store;
    private readonly Func<bool> _usable;
    private readonly Action _read;
    /// A hub was asked for its first list, and hasn't sent it yet.
    private bool _asked;

    internal TextBox Search { get; } = new() { PlaceholderText = Loc.S("memoryListWindow.nameChannelFrequency"), Width = 230 };
    internal ComboBox ScanSide { get; } = new() { ItemsSource = new[] { "MAIN", "SUB" }, SelectedIndex = 0 };
    internal Button ScanDown { get; } = new() { Content = Loc.S("memoryListWindow.scanDown") };
    internal Button ScanUp { get; } = new() { Content = Loc.S("memoryListWindow.scanUp") };
    internal Button Skip { get; } = new() { Content = Loc.S("memoryListWindow.skip") };
    internal Button StopScan { get; } = new() { Content = Loc.S("memoryListWindow.stopScan") };
    internal Button RefreshButton { get; } = new();
    internal TextBlock Status { get; } = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };
    private readonly ItemsControl _list = new()
    {
        ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
    };
    private readonly StackPanel _empty = new() { Spacing = 6, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _emptyHint = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Opacity = 0.7 };
    /// The first reading adds a channel at a time.
    private readonly DispatcherTimer _fillTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    /// <paramref name="usable"/>: false while the radio can't be read; <paramref
    /// name="read"/> starts reading its channels again.
    public MemoryListWindow(RigSession session, MemoryListStore store, Func<bool> usable, Action read)
    {
        (_session, _store, _usable, _read) = (session, store, usable, read);
        Title = Loc.S("memoryListWindow.memoryChannels");
        (Width, Height, MinWidth, MinHeight) = (800, 560, 740, 300);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormPanel.FitScreen(this);

        Search.TextChanged += (_, _) => ShowEntries();
        ToolTip.SetTip(ScanSide, Loc.S("memoryListWindow.whichReceiverToScan"));
        AutomationProperties.SetName(ScanSide, Loc.S("memoryListWindow.whichReceiverToScan"));
        ScanSide.SelectionChanged += (_, _) => Refresh();
        ScanDown.Click += async (_, _) => await _session.StartMemoryScanAsync(PickedSub, up: false);
        ScanUp.Click += async (_, _) => await _session.StartMemoryScanAsync(PickedSub, up: true);
        Skip.Click += async (_, _) => await _session.SkipMemoryScanChannelAsync();
        StopScan.Click += async (_, _) => await _session.StopMemoryScanFromButtonAsync();
        ToolTip.SetTip(Skip, Loc.S("memoryListWindow.resumeTheScanPast"));
        ToolTip.SetShowOnDisabled(ScanDown, true);
        ToolTip.SetShowOnDisabled(ScanUp, true);
        RefreshButton.Click += (_, _) =>
        {
            if (_store.IsScanning)
            {
                _store.Cancel();
            }
            else
            {
                _read();
            }
        };

        var toolbar = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        toolbar.Children.AddRange([Search, RefreshButton, ScanSide, ScanDown, ScanUp, Skip, StopScan]);
        _empty.Children.Add(new TextBlock
        {
            Text = Loc.S("memoryListWindow.noChannels"), FontSize = 18, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
        });
        _empty.Children.Add(_emptyHint);
        _list.ItemTemplate = new FuncDataTemplate<MemoryChannelEntry>((entry, _) => entry is null ? null : new ChannelRow(entry, this));
        var header = new Row(["CH", Loc.S("common.name"), "", Loc.S("memoryListWindow.frequency"), Loc.S("memoryListWindow.mode"), Loc.S("common.shift"), Loc.S("common.tone")], FontWeight.SemiBold);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*"), RowSpacing = 8, Margin = new Thickness(12) };
        foreach (var (row, control) in new Control[] { toolbar, Status, header }.Index())
        {
            Grid.SetRow(control, row);
            root.Children.Add(control);
        }
        // The scroll bar is always there, so it doesn't lie on the last column.
        var list = new Panel { Children = { new ScrollViewer { Content = _list, AllowAutoHide = false }, _empty } };
        Grid.SetRow(list, 3);
        root.Children.Add(list);
        Content = root;

        _fillTimer.Tick += (_, _) =>
        {
            _fillTimer.Stop();
            ShowEntries();
        };
        _store.EntriesChanged += _fillTimer.Start;
        _store.StatusChanged += Refresh;
        Closed += (_, _) =>
        {
            _fillTimer.Stop();
            _store.EntriesChanged -= _fillTimer.Start;
            _store.StatusChanged -= Refresh;
        };
        ShowEntries();
    }

    internal bool IsReading => _store.IsScanning;
    private bool PickedSub => ScanSide.SelectedIndex == 1;

    private void ShowEntries()
    {
        var query = (Search.Text ?? "").Trim();
        _list.ItemsSource = _store.Entries.Where(entry => Matches(entry, query)).ToList();
        Refresh();
    }

    /// From the radio's state and the store; the rows only in what they highlight.
    public void Refresh()
    {
        var connected = _usable();
        // A hub sends the list it has with its first state.
        if (connected && !_asked && _store.LastScanned is null && _store.ScanningChannel is null && _store.ScanError is null
            && (_session.Hub is null || _session.HubMemoryList is not null))
        {
            // Never read: the one time it does so by itself. Comes back here.
            _asked = true;
            _read();
            return;
        }
        RefreshButton.Content = Loc.S(_store.IsScanning ? "common.stop" : "common.refresh");
        RefreshButton.IsEnabled = _store.IsScanning || (connected && _store.ScanningChannel is null);   // a hub's reading can't be stopped

        var state = _session.State;
        var active = connected && state.MemoryScanActive;
        var side = RigSession.SideName(PickedSub);
        var canStart = connected && _session.CanStartMemoryScan(PickedSub);
        ScanSide.IsVisible = ScanDown.IsVisible = ScanUp.IsVisible = !active;
        ScanDown.IsEnabled = ScanUp.IsEnabled = canStart;
        var hint = canStart || !connected ? "" : Loc.F("memoryListWindow.putXInMemory", side);
        ToolTip.SetTip(ScanDown, Loc.F("memoryListWindow.scanXSMemory2", side, hint));
        ToolTip.SetTip(ScanUp, Loc.F("memoryListWindow.scanXSMemory", side, hint));
        Skip.IsVisible = active && state.MemoryScan == MemoryScanState.Paused;
        StopScan.IsVisible = active;
        var scanSide = RigSession.SideName(state.MemoryScanSub);
        ToolTip.SetTip(StopScan, Loc.F("memoryListWindow.stopTheXMemory", scanSide));

        var paused = state.MemoryScanSub ? state.SubMemoryChannel : state.MemoryChannel;
        Status.Text = _store.ScanningChannel is { } reading ? Loc.F("memoryListWindow.readingChannelX", reading)
            : active && state.MemoryScan == MemoryScanState.Scanning ? Loc.F("memoryListWindow.xMemoryScanRunning", scanSide)
            : active ? Loc.F("memoryListWindow.xMemoryScanPaused", scanSide, paused is { } c ? $"CH {c}" : Loc.S("memoryListWindow.aBusyChannel"))
            : _store.ScanError is { } error ? error
            : _store.LastScanned is { } read ? Loc.F("memoryListWindow.xChannelsReadX", _store.Entries.Count, read.ToLocalTime())
            : "";

        _empty.IsVisible = _list.ItemCount == 0 && _store.ScanningChannel is null && !_fillTimer.IsEnabled;
        _emptyHint.Text = Loc.S(_store.Entries.Count > 0 ? "memoryListWindow.noChannelMatchesThe"
            : connected ? "memoryListWindow.clickRefreshToRead" : "memoryListWindow.connectToTheRig");
        foreach (var row in _list.GetVisualDescendants().OfType<ChannelRow>())
        {
            row.Refresh();
        }
    }

    private static bool Matches(MemoryChannelEntry entry, string query) =>
        query.Length == 0
        || entry.Channel.ToString() == query
        || (entry.Tag?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
        || FormatHz(entry.FrequencyHz).Contains(query, StringComparison.Ordinal)
        || entry.ModeName.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// As in the VFO boxes: 431.075.000.
    private static string FormatHz(long hz) => $"{hz / 1_000_000}.{hz / 1_000 % 1_000:000}.{hz % 1_000:000}";

    private class Row : Grid
    {
        public Row(string[] cells, FontWeight weight)
        {
            ColumnDefinitions = new ColumnDefinitions("40,130,130,110,90,60,*");
            ColumnSpacing = 10;
            Margin = new Thickness(0, 0, 20, 0);
            for (var i = 0; i < cells.Length; i++)
            {
                var text = new TextBlock
                {
                    Text = cells[i], FontWeight = weight, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = i is 0 or 3 ? TextAlignment.Right : TextAlignment.Left,
                };
                SetColumn(text, i);
                Children.Add(text);
            }
        }
    }

    private sealed class ChannelRow : Row
    {
        private readonly MemoryListWindow _window;
        private readonly int _channel;
        private readonly Button _main;
        private readonly Button _sub;

        public ChannelRow(MemoryChannelEntry entry, MemoryListWindow window) : base(
            [entry.Channel.ToString(), entry.Tag ?? "", "", FormatHz(entry.FrequencyHz), entry.ModeName, entry.ShiftName, entry.ToneName], FontWeight.Normal)
        {
            (_window, _channel) = (window, entry.Channel);
            Height = 32;
            (_main, _sub) = (Recall(sub: false), Recall(sub: true));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { _main, _sub } };
            SetColumn(buttons, 2);
            Children.Add(buttons);
            Refresh();
        }

        private Button Recall(bool sub)
        {
            var name = RigSession.SideName(sub);
            var button = new Button { Content = name, Width = 60, FontSize = 12, Padding = new Thickness(4, 3), HorizontalContentAlignment = HorizontalAlignment.Center };
            var help = Loc.F("memoryListWindow.recallChannelXOn", _channel, name);
            ToolTip.SetTip(button, help);
            AutomationProperties.SetName(button, help);
            button.Click += async (_, _) => await _window._session.RecallMemoryChannelAsync(_channel, sub);
            return button;
        }

        /// The button of the receiver that is on this channel is lit.
        public void Refresh()
        {
            var state = _window._session.State;
            var connected = _window._usable();
            _main.IsEnabled = _sub.IsEnabled = connected;
            _main.Classes.Set("accent", connected && state.VfoMemoryRaw == 11 && state.MemoryChannel == _channel);
            _sub.Classes.Set("accent", connected && state.SubVfoMemoryRaw == 11 && state.SubMemoryChannel == _channel);
        }
    }
}
