using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services.Digi;

namespace FTX1Remote.Desktop;

/// Typing that goes out as RTTY or PSK while it is typed: the Windows app's RTTY/PSK send
/// pane. TX keys the radio, RX sends what is left and unkeys, Stop unkeys at once. What
/// sends is <see cref="DigiSender"/>.
public sealed class DigiSendPane : UserControl
{
    private static readonly FontFamily Mono = new("DejaVu Sans Mono, Liberation Mono, monospace");
    /// Of the sent text above the box; all of it is in the decoded text.
    private const int SentShown = 200;

    private readonly DigiSender _sender;
    private readonly DigiRigLink _rig;
    private readonly DigiSettings _settings;
    private readonly Action _save;
    private List<DigiMacro> _macros;
    private bool _updating;
    private string? _modSourceWarning;
    private object? _modSourceFor;

    private readonly Border _badge = new() { CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3), VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock State { get; } = new() { FontFamily = Mono, FontWeight = FontWeight.Bold };
    internal Button Tx { get; } = new() { Content = "TX", MinWidth = 52 };
    internal Button Rx { get; } = new() { Content = "RX", MinWidth = 52 };
    internal Button Stop { get; } = new() { Content = Loc.S("common.stop") };
    internal Slider Level { get; } = new()
    {
        Minimum = DigiSender.MinLevelDb, Maximum = DigiSender.MaxLevelDb, TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 3,
        Width = 120, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _levelValue = new() { Width = 50, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    internal Button EditMacros { get; } = new() { Content = Loc.S("cwSendPane.macros") };
    internal WrapPanel Macros { get; } = new() { ItemSpacing = 6, LineSpacing = 6 };
    internal TextBlock Sent { get; } = new() { FontFamily = Mono, TextWrapping = TextWrapping.Wrap, Opacity = 0.55, IsVisible = false };
    /// What hasn't gone out yet. Without undo, which would bring back what has.
    internal TextBox Box { get; } = new()
    {
        AcceptsReturn = true, NewLine = "\n", TextWrapping = TextWrapping.Wrap, FontFamily = Mono, MinHeight = 56, IsUndoEnabled = false,
        PlaceholderText = Loc.S("digiSendPane.typeHere"),
    };
    private readonly ScrollViewer _scroller;
    internal TextBlock Status { get; } = new() { TextWrapping = TextWrapping.Wrap };
    internal MacrosPanel? Editor { get; private set; }
    internal AskWindow? EditorWindow { get; private set; }

    public DigiSendPane(DigiSender sender, DigiRigLink rig, DigiSettings settings, Action save)
    {
        (_sender, _rig, _settings, _save) = (sender, rig, settings, save);
        _macros = settings.Macros ?? DigiMacro.Defaults();
        _badge.Child = State;

        ToolTip.SetTip(Tx, Loc.S("digiSendPane.txHelp"));
        ToolTip.SetTip(Rx, Loc.S("digiSendPane.rxHelp"));
        ToolTip.SetTip(Stop, Loc.S("digiSendPane.stopHelp"));
        Tx.Click += (_, _) => Transmit();
        Rx.Click += (_, _) => Receive();
        Stop.Click += (_, _) => _sender.Stop();
        Level.ValueChanged += (_, e) =>
        {
            if (!_updating)
            {
                _sender.LevelDb = e.NewValue;
                _settings.TxLevelDb = _sender.LevelDb;
                _save();
            }
        };
        AutomationProperties.SetName(Level, Loc.S("digiSendPane.level"));
        var level = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, Background = Brushes.Transparent,
            Children = { new TextBlock { Text = Loc.S("digiSendPane.level"), VerticalAlignment = VerticalAlignment.Center }, Level, _levelValue },
        };
        ToolTip.SetTip(level, Loc.S("digiSendPane.levelHelp"));
        ToolTip.SetTip(EditMacros, Loc.S("cwSendPane.editTheMacroButtons"));
        EditMacros.Click += async (_, _) => await EditMacrosAsync();
        var header = new WrapPanel { ItemSpacing = 10, LineSpacing = 6, Children = { _badge, Tx, Rx, Stop, level, EditMacros } };

        AutomationProperties.SetName(Box, Loc.S("digiSendPane.typeHere"));
        Box.TextChanged += (_, _) =>
        {
            if (!_updating)
            {
                _sender.Edit(_sender.Text[.._sender.SentCount] + (Box.Text ?? "").ReplaceLineEndings("\n"));
            }
        };
        _scroller = new ScrollViewer { Content = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 14, 0), Children = { Sent, Box } }, AllowAutoHide = false, MaxHeight = 150 };
        Content = new StackPanel { Spacing = 8, Children = { header, Macros, _scroller, Status } };
        ShowMacros();
        Refresh();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _sender.Changed += Refresh;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _sender.Changed -= Refresh;
    }

    /// The keyboard goes to the box: Enter or space on a button would press it again.
    public void Transmit()
    {
        Box.Focus();
        _sender.Transmit();
    }

    public void Receive()
    {
        Box.Focus();
        _sender.Finish();
    }

    /// The buttons, and Ctrl+1…9.
    public void Run(int index)
    {
        if (index < _macros.Count)
        {
            Box.Focus();
            _sender.Run(_macros[index]);
        }
    }

    private void Refresh()
    {
        _updating = true;
        try
        {
            var (text, sent) = (_sender.Text, _sender.SentCount);
            Sent.Text = text[Math.Max(0, sent - SentShown)..sent];
            Sent.IsVisible = sent > 0;
            ShowUnsent(text[sent..]);
            var transmitting = _sender.State == DigiSender.SenderState.Transmitting;
            Tx.IsEnabled = !transmitting;
            Rx.IsEnabled = transmitting;
            Stop.IsEnabled = _sender.IsTransmitting;
            Level.IsEnabled = !_sender.IsTransmitting;
            Level.Value = _sender.LevelDb;
            _levelValue.Text = $"{_sender.LevelDb:0} dB";
        }
        finally
        {
            _updating = false;
        }
        ShowLive();
    }

    /// What has gone out leaves the box at its front; the cursor stays where it was in
    /// the rest.
    private void ShowUnsent(string unsent)
    {
        var shown = Box.Text ?? "";
        if (shown == unsent)
        {
            return;
        }
        var fromEnd = Box.CaretIndex >= shown.Length ? 0 : shown.Length - Box.CaretIndex;
        Box.Text = unsent;
        Box.CaretIndex = Math.Clamp(unsent.Length - fromEnd, 0, unsent.Length);
        Dispatcher.UIThread.Post(_scroller.ScrollToEnd, DispatcherPriority.Background);
    }

    /// The badge with the time, and the status line. Also from the window's timer: the
    /// radio's state changes without the sender saying so.
    public void ShowLive()
    {
        if (_sender.TransmitStartedAt is { } start)
        {
            var elapsed = Math.Max(0, (int)(_sender.Now - start));
            var limit = (int)DigiSender.TransmitLimit;
            State.Text = $"TX {elapsed / 60}:{elapsed % 60:00} / {limit / 60}:{limit % 60:00}";
            State.Foreground = Brushes.White;
            _badge.Background = Brushes.Red;
        }
        else
        {
            State.Text = "RX";
            State.ClearValue(TextBlock.ForegroundProperty);
            _badge.Background = null;
        }
        var problem = _sender.Message ?? (_sender.IsTransmitting ? null : _sender.BlockReason) ?? _modSourceWarning;
        Status.Text = problem ?? (_sender.IsTransmitting ? Loc.P("digiSendPane.queued", _sender.UnsentCount) : Loc.S("digiSendPane.ready"));
        if (problem is not null)
        {
            Status.Foreground = Brushes.OrangeRed;
        }
        else
        {
            Status.ClearValue(TextBlock.ForegroundProperty);
        }
        if (!Equals(_modSourceFor, _rig.TransmitMode))
        {
            _ = CheckModSourceAsync();
        }
    }

    /// When the transmitting mode changes, and when the window is come back to: it may
    /// have been set right meanwhile.
    public async Task CheckModSourceAsync()
    {
        _modSourceFor = _rig.TransmitMode;
        _modSourceWarning = await _rig.ModSourceWarningAsync();
    }

    private void ShowMacros()
    {
        Macros.Children.Clear();
        foreach (var (i, macro) in _macros.Index())
        {
            var button = new Button { Content = macro.Label.Length > 0 ? macro.Label : "—" };
            button.Click += (_, _) => Run(i);
            ToolTip.SetTip(button, macro.Text + (i < 9 ? $"\n(Ctrl+{i + 1})" : ""));
            Macros.Children.Add(button);
        }
    }

    private async Task EditMacrosAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || EditorWindow is not null)
        {
            return;
        }
        Editor = new MacrosPanel(Edited(_macros), () => Edited(DigiMacro.Defaults()), Loc.S("digiSendPane.macrosHelp"), "{TX}\n\n{RX}", severalLines: true);
        EditorWindow = new AskWindow(Loc.S("digiSendPane.macrosTitle"), Editor, Loc.S("cwSendPane.save"), risky: true) { Width = 680 };
        var editor = Editor;
        var saved = await EditorWindow.ShowDialog<bool>(owner);
        (Editor, EditorWindow) = (null, null);
        if (saved)
        {
            _settings.Macros = _macros = [.. editor.Macros.Select(m => new DigiMacro(m.Label, m.Text.ReplaceLineEndings("\n")))];
            _save();
            ShowMacros();
        }

        static IEnumerable<EditedMacro> Edited(IEnumerable<DigiMacro> macros) => macros.Select(m => new EditedMacro(m.Label, m.Text));
    }
}
