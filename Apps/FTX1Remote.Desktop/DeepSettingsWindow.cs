using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using static FTX1RemoteWindows.Models.DeepSettingValueType;

namespace FTX1Remote.Desktop;

/// One of the radio's SET-mode screens, from the FM page's bottom row: the Windows
/// app's DeepSettingsDialog, drawn from the same DeepSettingsCatalog. Only the tab shown
/// is read, in order; a change is sent at once, a typed one on Enter or on leaving the
/// field. Resets, card and calibration items are listed, never read or sent.
public sealed class DeepSettingsWindow : Window
{
    private readonly RigSession _session;
    private readonly Func<bool> _canRead;
    private readonly List<(int P1, int P2, string Name)> _tabs;
    private readonly StackPanel _rows = new() { Spacing = 2, Margin = new Thickness(0, 0, 20, 0) };
    private readonly ScrollViewer _scroll;
    private readonly ProgressBar _progress = new() { MinHeight = 3, Height = 3 };
    private readonly Dictionary<string, Border> _slots = [];
    /// The latest value of each item still to be sent: a held spin button changes one
    /// faster than the radio takes them.
    private readonly Dictionary<string, (DeepSettingItem Item, string Raw)> _outgoing = [];
    private bool _sending;
    private bool _usable;
    /// Sends what is typed in the field being edited.
    private Action? _commit;
    /// Counts up with every reading, so that an older one stops.
    private int _reading;

    internal ListBox Tabs { get; } = new();
    internal Button RefreshButton { get; } = new() { Content = Loc.S("common.refresh") };
    internal TextBlock Status { get; } = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
    internal bool IsReading => _progress.Opacity > 0;

    /// <paramref name="canRead"/>: false while the radio can't be read.
    public DeepSettingsWindow(string title, int[] p1s, RigSession session, Func<bool> canRead)
    {
        (_session, _canRead) = (session, canRead);
        _tabs = DeepSettingsCatalog.Tabs(p1s);
        Title = title;
        (Width, Height, MinWidth, MinHeight) = (780, 560, 620, 300);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormPanel.FitScreen(this);

        _scroll = new ScrollViewer { Content = _rows, AllowAutoHide = false };
        // Scrolling past a field that was just used must not turn its value.
        _rows.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!_slots.Values.Any(slot => slot.Child is ComboBox { IsDropDownOpen: true }))
            {
                e.Handled = true;
                _scroll.Offset = _scroll.Offset.WithY(_scroll.Offset.Y - e.Delta.Y * 50);
            }
        }, RoutingStrategies.Tunnel);
        var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        bottom.Children.Add(Status);
        Grid.SetColumn(RefreshButton, 1);
        bottom.Children.Add(RefreshButton);
        var root = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("180,*"), RowDefinitions = new RowDefinitions("*,Auto,Auto"),
            ColumnSpacing = 16, RowSpacing = 8, Margin = new Thickness(12),
        };
        Grid.SetColumn(_scroll, 1);
        Grid.SetRow(_progress, 1);
        Grid.SetColumnSpan(_progress, 2);
        Grid.SetRow(bottom, 2);
        Grid.SetColumnSpan(bottom, 2);
        root.Children.AddRange([Tabs, _scroll, _progress, bottom]);
        Content = root;

        Tabs.ItemsSource = _tabs.Select(tab => tab.Name).ToList();
        AutomationProperties.SetName(Tabs, title);
        RefreshButton.Click += (_, _) => ShowTab();
        Closing += (_, _) => _commit?.Invoke();
        Closed += (_, _) => _reading++;
        _usable = _canRead();
        Tabs.SelectedIndex = 0;
        Tabs.SelectionChanged += (_, _) => ShowTab();
        ShowTab();
    }

    /// From the radio's state: read again once it can be.
    public void Refresh()
    {
        var usable = _canRead();
        if (usable != _usable)
        {
            _usable = usable;
            ShowTab();
        }
    }

    internal Control? Editor(DeepSettingItem item) => _slots.GetValueOrDefault(item.Id)?.Child;

    private void ShowTab()
    {
        _reading++;
        _commit = null;
        _rows.Children.Clear();
        _slots.Clear();
        _scroll.Offset = default;
        _progress.Opacity = 0;
        RefreshButton.IsEnabled = _usable;
        Status.Text = _usable ? "" : Loc.S("common.notConnected");
        if (Tabs.SelectedIndex is not (>= 0 and var index))
        {
            return;
        }
        var items = DeepSettingsCatalog.ItemsForTab(_tabs[index].P1, _tabs[index].P2).ToList();
        foreach (var item in items)
        {
            _rows.Children.Add(Row(item));
        }
        if (_usable)
        {
            _ = ReadAsync(items.Where(item => item.ValueType is not Momentary).ToList(), _reading);
        }
    }

    private Grid Row(DeepSettingItem item)
    {
        var row = new Grid { MinHeight = 40, ColumnDefinitions = new ColumnDefinitions("*,240"), ColumnSpacing = 12 };
        row.Children.Add(new TextBlock { Text = item.Label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        var slot = new Border { VerticalAlignment = VerticalAlignment.Center, Child = Plain("—"), Background = Brushes.Transparent };
        if (item.ValueType is Momentary)
        {
            ToolTip.SetTip(slot, Loc.S("deepSettingsDialog.momentaryOrIrreversibleNot"));
        }
        Grid.SetColumn(slot, 1);
        row.Children.Add(slot);
        _slots[item.Id] = slot;
        return row;
    }

    private async Task ReadAsync(List<DeepSettingItem> items, int reading)
    {
        (_progress.Value, _progress.Maximum, _progress.Opacity) = (0, Math.Max(items.Count, 1), 1);
        var unanswered = 0;
        foreach (var item in items)
        {
            string? raw = null;
            try
            {
                if (_canRead())
                {
                    raw = await _session.ReadMenuItemAsync(item.P1, item.P2, item.P3);
                }
            }
            catch (Exception ex)
            {
                AppLog.Write($"deep settings: read EX{item.P1:00}{item.P2:00}{item.P3:00} failed: {ex.Message}");
            }
            if (reading != _reading)
            {
                return;
            }
            _progress.Value++;
            if (raw is null)
            {
                unanswered++;
                continue;
            }
            var editor = Editor(item, raw);
            AutomationProperties.SetName(editor, item.Label);
            _slots[item.Id].Child = editor;
        }
        _progress.Opacity = 0;
        if (unanswered > 0)
        {
            Status.Text = unanswered == 1 ? Loc.S("deepSettingsDialog.1ItemDidntAnswer") : Loc.F("deepSettingsDialog.xItemsDidntAnswer", unanswered);
        }
    }

    /// A value that doesn't decode, or a read-only item, is shown as it is.
    private Control Editor(DeepSettingItem item, string raw)
    {
        switch (item.ValueType, item.Decode(raw))
        {
            case (Toggle t, bool on):
                var toggle = new ToggleSwitch { IsChecked = on, OnContent = t.OnLabel, OffContent = t.OffLabel };
                toggle.IsCheckedChanged += (_, _) => Send(item, toggle.IsChecked == true);
                return toggle;
            case (Enumeration e, int value):
                var combo = new ComboBox
                {
                    ItemsSource = e.Cases.Select(c => c.Label).ToList(), SelectedIndex = e.Cases.ToList().FindIndex(c => c.Index == value),
                    PlaceholderText = $"({raw})",   // one the catalog doesn't know
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedIndex >= 0)
                    {
                        Send(item, e.Cases[combo.SelectedIndex].Index);
                    }
                };
                return combo;
            case (IntRange r, int value):
                return Number(item, value, r.Min, r.Max, r.Step, r.Unit);
            case (SignedRange r, int value):
                return Number(item, value, r.Min, r.Max, r.Step, r.Unit);
            case (Text t, string text):
                var box = new TextBox { Text = text, MaxLength = t.MaxLength };
                Commits(box, () =>
                {
                    // Would end the command.
                    var typed = (box.Text ?? "").Replace(";", "");
                    box.Text = typed;
                    if (typed != text)
                    {
                        text = typed;
                        Send(item, typed);
                    }
                });
                return box;
            default:
                return Plain(raw.Length > 0 ? raw : "—");
        }
    }

    private Control Number(DeepSettingItem item, int value, int minimum, int maximum, int step, string? unit)
    {
        // A value from outside the range is shown as it is, and stays until it is changed.
        var box = FormPanel.Number(Math.Min(minimum, value), Math.Max(maximum, value), step);
        box.ClipValueToMinMax = true;
        box.Value = value;
        void Commit()
        {
            if (box.Value == value)
            {
                return;
            }
            // Empty: as it was. Else to the item's steps.
            var number = box.Value is { } typed
                ? Math.Clamp(minimum + (int)Math.Round((typed - minimum) / step) * step, minimum, maximum) : value;
            box.Value = number;
            if (number != value)
            {
                value = number;
                Send(item, number);
            }
        }
        Commits(box, Commit);
        // Comes before the change. Typing changes the value with every digit, so only this is taken at once.
        box.Spinned += (_, _) => Dispatcher.UIThread.Post(Commit);
        if (unit is null)
        {
            return box;
        }
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,52"), ColumnSpacing = 8, Children = { box } };
        var after = new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
        Grid.SetColumn(after, 1);
        row.Children.Add(after);
        return row;
    }

    private void Commits(Control box, Action commit)
    {
        box.GotFocus += (_, _) => _commit = commit;
        box.LostFocus += (_, _) => commit();
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                commit();
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private async void Send(DeepSettingItem item, object value)
    {
        if (item.Encode(value) is not { } raw)
        {
            return;
        }
        _outgoing[item.Id] = (item, raw);
        if (_sending)
        {
            return;
        }
        _sending = true;
        while (_outgoing.Count > 0)
        {
            var (id, (next, text)) = _outgoing.First();
            _outgoing.Remove(id);
            try
            {
                if (!_canRead())
                {
                    throw new InvalidOperationException(Loc.S("common.notConnected"));
                }
                await _session.WriteMenuItemAsync(next.P1, next.P2, next.P3, text);
                AppLog.Write($"deep settings: EX{next.P1:00}{next.P2:00}{next.P3:00}{text} ({next.Label})");
                Status.Text = "";
            }
            catch (Exception ex)
            {
                Status.Text = Loc.F("deepSettingsDialog.xNotSentX", next.Label, ex.Message);
            }
        }
        _sending = false;
    }

    private static TextBlock Plain(string text) => new() { Text = text, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };
}
