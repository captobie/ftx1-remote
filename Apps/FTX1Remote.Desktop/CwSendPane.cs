using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// What the CW window's send and log panes need from the radio.
public sealed class CwSendLink
{
    /// Null while it isn't known.
    public required Func<bool?> BreakIn { get; init; }
    public required Action<bool> SetBreakIn { get; init; }
    public required Action<int> SetSpeed { get; init; }
    public required Action StopMonitor { get; init; }
    /// The side the radio transmits on; null while disconnected.
    public required Func<CwTransmitter?> Transmitter { get; init; }
}

/// Typed lines and macros for the radio's own keyer: the Windows app's CwSendPane. A
/// macro fills the line rather than sending it. What sends is <see cref="CwSender"/>,
/// which goes on when the window is closed.
public sealed class CwSendPane : UserControl
{
    private static readonly FontFamily Mono = new("DejaVu Sans Mono, Liberation Mono, monospace");

    private readonly CwSender _sender;
    private readonly CwSendLink _link;
    private readonly CwSenderSettings _settings;
    private readonly DispatcherTimer _rigTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    /// Why the last line or macro wasn't taken; until the line changes.
    private string? _note;
    private bool _updating;

    internal TextBlock Speed { get; } = new() { MinWidth = 58, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    internal Button Slower { get; } = new() { Content = "−", MinWidth = 32 };
    internal Button Faster { get; } = new() { Content = "+", MinWidth = 32 };
    internal ToggleButton BreakIn { get; } = new() { Content = "BK-IN" };
    internal ComboBox Slot { get; } = new() { ItemsSource = Enumerable.Range(1, 5).Select(n => Loc.F("cwSendPane.memoryX", n)).ToArray() };
    internal CheckBox Monitor { get; } = new() { Content = Loc.S("cwSendPane.monitor"), MinWidth = 0 };
    internal Button EditMacros { get; } = new() { Content = Loc.S("cwSendPane.macros") };
    internal Button Clear { get; } = new() { Content = Loc.S("common.clear") };
    internal Button Stop { get; } = new() { Content = Loc.S("common.stop") };
    internal WrapPanel Macros { get; } = new() { ItemSpacing = 6, LineSpacing = 6 };
    internal StackPanel Log { get; } = new() { Spacing = 4 };
    private readonly ScrollViewer _logScroller;
    internal TextBlock Status { get; } = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    internal Button TurnOnBreakIn { get; } = new() { Content = Loc.S("cwSendPane.turnOnBKIN"), IsVisible = false };
    internal TextBox Line { get; } = new() { PlaceholderText = Loc.S("cwSendPane.typeALineAnd"), FontFamily = Mono };
    internal Button Send { get; } = new() { Content = Loc.S("cwSendPane.send") };
    internal MacrosPanel? Editor { get; private set; }
    internal AskWindow? EditorWindow { get; private set; }

    public CwSendPane(CwSender sender, CwSendLink link, CwSenderSettings settings, Action save)
    {
        (_sender, _link, _settings) = (sender, link, settings);
        _logScroller = new ScrollViewer { Content = Log, AllowAutoHide = false, Padding = new Thickness(8) };
        var log = new Border { Child = _logScroller, BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 128, 128, 128)) };
        var status = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { Status, TurnOnBreakIn } };
        Grid.SetColumn(TurnOnBreakIn, 1);
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { Line, Send } };
        Grid.SetColumn(Send, 1);
        Content = new StackPanel { Spacing = 8, Children = { Header(save), Macros, log, status, line } };

        TurnOnBreakIn.Click += (_, _) =>
        {
            _link.SetBreakIn(true);
            ShowRig();
        };
        AutomationProperties.SetName(Line, Loc.S("cwSendPane.sendLine"));
        UppercaseText.Follow(Line);
        Line.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Submit();
            }
        };
        Line.TextChanged += (_, _) =>
        {
            if (Line.Text is { Length: > 0 } && _note is not null)
            {
                _note = null;
                ShowStatus();
            }
            Send.IsEnabled = Line.Text?.Trim().Length > 0;
        };
        Send.IsEnabled = false;
        Send.Click += (_, _) => Submit();
        ShowMacros();
        Refresh();
        ShowRig();
    }

    /// The list's height, from the window's.
    public double LogHeight { set => _logScroller.Height = value; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _sender.Changed += Refresh;
        _rigTimer.Tick += OnTick;
        _rigTimer.Start();
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _rigTimer.Stop();
        _rigTimer.Tick -= OnTick;
        _sender.Changed -= Refresh;
    }

    private void OnTick(object? sender, EventArgs e) => ShowRig();

    private WrapPanel Header(Action save)
    {
        var speed = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Background = Brushes.Transparent, Children = { Speed, Slower, Faster } };
        ToolTip.SetTip(speed, Loc.S("cwSendPane.theRigsKeyerSpeed"));
        AutomationProperties.SetName(Slower, Loc.S("cwSendPane.slower"));
        AutomationProperties.SetName(Faster, Loc.S("cwSendPane.faster"));
        Slower.Click += (_, _) => StepSpeed(-1);
        Faster.Click += (_, _) => StepSpeed(+1);
        ToolTip.SetTip(BreakIn, Loc.S("cwSendPane.breakInTheRig"));
        BreakIn.Click += (_, _) =>
        {
            if (_link.BreakIn() is { } on)
            {
                _link.SetBreakIn(!on);
            }
            ShowRig();
        };
        ToolTip.SetTip(Slot, Loc.S("cwSendPane.theRigsCWTEXT"));
        AutomationProperties.SetName(Slot, Loc.S("cwSendPane.keyerMemory"));
        Slot.SelectionChanged += (_, _) =>
        {
            if (!_updating && Slot.SelectedIndex >= 0)
            {
                _sender.Slot = Slot.SelectedIndex + 1;
            }
        };
        ToolTip.SetTip(Monitor, Loc.S("cwSendPane.playASidetoneOn"));
        Monitor.IsChecked = _settings.Monitor;
        Monitor.IsCheckedChanged += (_, _) =>
        {
            _settings.Monitor = Monitor.IsChecked == true;
            save();
            if (!_settings.Monitor)
            {
                _link.StopMonitor();
            }
        };
        ToolTip.SetTip(EditMacros, Loc.S("cwSendPane.editTheMacroButtons"));
        EditMacros.Click += async (_, _) => await EditMacrosAsync();
        ToolTip.SetTip(Clear, Loc.S("cwSendPane.clearWhatsBeenSent"));
        Clear.Click += (_, _) => _sender.ClearLog();
        ToolTip.SetTip(Stop, Loc.S("cwSendPane.stopKeyingNowAnd"));
        Stop.Click += (_, _) => _sender.Stop();
        return new WrapPanel { ItemSpacing = 10, LineSpacing = 6, Children = { speed, BreakIn, Slot, Monitor, EditMacros, Clear, Stop } };
    }

    private void StepSpeed(int delta)
    {
        _link.SetSpeed(Math.Clamp((_sender.SpeedWpm ?? 20) + delta, 4, 60));
        ShowRig();
    }

    private void Submit()
    {
        if (Line.Text is not { } text || text.Trim().Length == 0)
        {
            return;
        }
        _note = _sender.Enqueue(text);
        if (_note is null)
        {
            Line.Text = "";
        }
        Line.Focus();
        ShowStatus();
    }

    /// Ctrl+1…9.
    public void Insert(int index)
    {
        if (index < _sender.Macros.Count)
        {
            Insert(_sender.Macros[index]);
        }
    }

    /// After what is typed already, with the cursor at the end.
    private void Insert(CwMacro macro)
    {
        var (text, problem) = _sender.TextFor(macro);
        _note = problem;
        if (text is not null)
        {
            var typed = (Line.Text ?? "").Trim();
            Line.Text = (typed.Length == 0 ? text : typed + " " + text).ToUpperInvariant();
            Line.Focus();
            Line.CaretIndex = Line.Text.Length;
        }
        ShowStatus();
    }

    private void ShowMacros()
    {
        Macros.Children.Clear();
        foreach (var (i, macro) in _sender.Macros.Index())
        {
            var button = new Button { Content = macro.Label.Length > 0 ? macro.Label : "—" };
            button.Click += (_, _) => Insert(macro);
            ToolTip.SetTip(button, Loc.F("cwSendPane.putXInThe", macro.Text) + (i < 9 ? $"  (Ctrl+{i + 1})" : ""));
            Macros.Children.Add(button);
        }
    }

    private void Refresh()
    {
        _updating = true;
        Slot.SelectedIndex = _sender.Slot - 1;
        _updating = false;
        Slot.IsEnabled = !_sender.IsSending;
        Clear.IsEnabled = _sender.HasFinished;
        Stop.IsEnabled = _sender.IsSending || _sender.HasWaiting;
        ShowLog();
        ShowStatus();
    }

    private void ShowRig()
    {
        var wpm = _sender.SpeedWpm;
        Speed.Text = wpm is { } known ? $"{known} WPM" : "– WPM";
        Slower.IsEnabled = Faster.IsEnabled = wpm is not null;
        var breakIn = _link.BreakIn();
        BreakIn.IsChecked = breakIn == true;
        BreakIn.IsEnabled = breakIn is not null;
        ShowStatus();
    }

    /// Why the last line wasn't taken, else what the radio is doing, else what is in the way.
    private void ShowStatus()
    {
        var block = _note is null && _sender.Activity is null ? _sender.BlockReason : null;
        Status.Text = _note ?? _sender.Activity
            ?? (block is not null ? Loc.F("cwSendPane.cantSendX", block.Message)
                : _sender.SpeedWpm is { } wpm ? Loc.F("cwSendPane.readyMemoryWpm", wpm, _sender.Slot)
                : Loc.F("cwSendPane.readyMemoryRigKeyer", _sender.Slot));
        if (_note is not null || block is not null)
        {
            Status.Foreground = Brushes.OrangeRed;
        }
        else
        {
            Status.ClearValue(TextBlock.ForegroundProperty);
        }
        TurnOnBreakIn.IsVisible = block?.Kind == CwSendBlockKind.BreakInOff;
    }

    /// Queued, keying and sent lines, the newest at the bottom.
    private void ShowLog()
    {
        var following = _logScroller.Offset.Y >= _logScroller.Extent.Height - _logScroller.Viewport.Height - 4;
        Log.Children.Clear();
        if (_sender.Items.Count == 0)
        {
            Log.Children.Add(FormPanel.Secondary(Loc.S("cwSendPane.linesYouSendAppear")));
        }
        foreach (var item in _sender.Items)
        {
            var (mark, color) = item.State switch
            {
                CwSendState.Queued => ("…", Brushes.Gray),
                CwSendState.Sending => ("▶", Brushes.Orange),
                CwSendState.Sent => ("✓", Brushes.LimeGreen),
                CwSendState.Stopped => ("■", Brushes.Gray),
                _ => ("✗", Brushes.OrangeRed),
            };
            var part = item.State == CwSendState.Sending && item.Chunks.Count > 1 ? $"  {item.SentChunks + 1}/{item.Chunks.Count}" : "";
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("20,*") };
            row.Children.Add(new TextBlock { Text = mark, Foreground = color });
            var text = new StackPanel
            {
                Children =
                {
                    new SelectableTextBlock
                    {
                        Text = item.Text + part, FontFamily = Mono, TextWrapping = TextWrapping.Wrap,
                        Opacity = item.State is CwSendState.Queued or CwSendState.Stopped ? 0.6 : 1,
                    },
                },
            };
            Grid.SetColumn(text, 1);
            if (item is { State: CwSendState.Failed, FailureReason: { } reason })
            {
                text.Children.Add(new TextBlock { Text = reason, FontSize = 12, Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap });
            }
            if (item.Dropped.Length > 0)
            {
                text.Children.Add(FormPanel.Secondary(Loc.F("cwSendPane.leftOutTheKeyer", item.Dropped)));
            }
            row.Children.Add(text);
            Log.Children.Add(row);
        }
        if (following)
        {
            Dispatcher.UIThread.Post(_logScroller.ScrollToEnd, DispatcherPriority.Background);
        }
    }

    private async Task EditMacrosAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || EditorWindow is not null)
        {
            return;
        }
        Editor = new MacrosPanel(_sender.Macros);
        EditorWindow = new AskWindow(Loc.S("cwSendPane.cWMacros"), Editor, Loc.S("cwSendPane.save")) { Width = 620 };
        var editor = Editor;
        var saved = await EditorWindow.ShowDialog<bool>(owner);
        (Editor, EditorWindow) = (null, null);
        if (saved)
        {
            _sender.SetMacros(editor.Macros);
            ShowMacros();
        }
    }
}

/// The macros being edited: label, text, order.
internal sealed class MacrosPanel : Grid
{
    private readonly StackPanel _rows = new() { Spacing = 6 };

    public List<CwMacro> Macros { get; private set; }
    internal Button Add { get; } = new() { Content = Loc.S("cwSendPane.add") };
    internal Button Restore { get; } = new() { Content = Loc.S("cwSendPane.restoreDefaults") };

    public MacrosPanel(IEnumerable<CwMacro> macros)
    {
        Macros = [.. macros.Select(m => new CwMacro { Label = m.Label, Text = m.Text })];
        RowDefinitions = new RowDefinitions("Auto,*,Auto");
        RowSpacing = 10;
        Add.Click += (_, _) =>
        {
            Macros.Add(new CwMacro { Label = Loc.S("common.new"), Text = "" });
            Show();
        };
        Restore.Click += (_, _) =>
        {
            Macros = CwMacro.Defaults();
            Show();
        };
        var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { Add, Restore } };
        var list = new ScrollViewer { Content = _rows, AllowAutoHide = false, MaxHeight = 330 };
        SetRow(list, 1);
        SetRow(buttons, 2);
        Children.AddRange([FormPanel.Secondary(Loc.S("cwSendPane.placeholdersMYCALLAndMYGRID")), list, buttons]);
        Show();
    }

    private void Show()
    {
        _rows.Children.Clear();
        foreach (var (i, macro) in Macros.Index())
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("90,*,Auto,Auto,Auto"), ColumnSpacing = 4, Margin = new Thickness(0, 0, 14, 0) };
            var label = new TextBox { Text = macro.Label, PlaceholderText = Loc.S("cwSendPane.label") };
            label.TextChanged += (_, _) => macro.Label = label.Text ?? "";
            AutomationProperties.SetName(label, Loc.F("cwSendPane.macroXLabel", i + 1));
            var text = new TextBox { Text = macro.Text, PlaceholderText = Loc.S("cwSendPane.text") };
            text.TextChanged += (_, _) => macro.Text = text.Text ?? "";
            AutomationProperties.SetName(text, Loc.F("cwSendPane.macroXText", i + 1));
            Control[] cells =
            [
                label, text,
                Act("↑", "common.moveUp", i > 0, () => (Macros[i - 1], Macros[i]) = (Macros[i], Macros[i - 1])),
                Act("↓", "common.moveDown", i < Macros.Count - 1, () => (Macros[i + 1], Macros[i]) = (Macros[i], Macros[i + 1])),
                Act("✕", "cwSendPane.remove", true, () => Macros.RemoveAt(i)),
            ];
            foreach (var (column, cell) in cells.Index())
            {
                SetColumn(cell, column);
                row.Children.Add(cell);
            }
            _rows.Children.Add(row);
        }

        Button Act(string mark, string key, bool enabled, Action act)
        {
            var button = new Button { Content = mark, IsEnabled = enabled };
            ToolTip.SetTip(button, Loc.S(key));
            AutomationProperties.SetName(button, Loc.S(key));
            button.Click += (_, _) =>
            {
                act();
                Show();
            };
            return button;
        }
    }
}

/// Capitals as they are typed, with the cursor where it was.
internal static class UppercaseText
{
    public static void Follow(TextBox box) => box.AddHandler(InputElement.TextInputEvent, (_, e) => e.Text = e.Text?.ToUpperInvariant(), RoutingStrategies.Tunnel);
}
