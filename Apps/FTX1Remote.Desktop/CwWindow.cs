using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using Avalonia.VisualTree;
using Avalonia.Interactivity;

namespace FTX1Remote.Desktop;

/// Decoded CW from MAIN or SUB, or from a recording, with sending and the log below it:
/// the Windows app's CwWindow. Decodes only while open; the text is the receiver's, so
/// it is still there when the window is opened again. A click on a callsign in it makes
/// it Their call.
public sealed class CwWindow : Window
{
    private static readonly IBrush Unlit = new SolidColorBrush(Color.FromArgb(0x40, 128, 128, 128));
    private static readonly FontFamily Mono = new("DejaVu Sans Mono, Liberation Mono, monospace");

    private readonly CwReceiver _receiver;
    private readonly Func<bool?> _singleReceive;
    private readonly DesktopSettings _settings;
    private readonly WorkedStationsStore _worked;
    /// Fast enough for the lamp to follow the dits.
    private readonly DispatcherTimer _meterTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    /// Set while code, not the user, moves a control.
    private bool _updating;
    private CwMeters? _shownMeters;

    internal ToggleButton Main { get; } = new() { Content = "MAIN" };
    internal ToggleButton Sub { get; } = new() { Content = "SUB" };
    internal ToggleButton Sdr { get; } = new() { Content = "SDR" };
    internal ToggleButton Neural { get; } = new() { Content = Loc.S("cwWindow.neural") };
    internal ToggleButton Classic { get; } = new() { Content = Loc.S("cwWindow.classic") };
    internal Button Open { get; } = new() { Content = Loc.S("cwWindow.openAudioFile") };
    internal Button Copy { get; } = new() { Content = Loc.S("cwWindow.copy") };
    internal Button Clear { get; } = new() { Content = Loc.S("common.clear") };
    internal ToggleButton ShowsSend { get; } = new() { Content = Loc.S("cwSendPane.send") };
    internal ToggleButton ShowsLog { get; } = new() { Content = Loc.S("cwLogPane.logQSO") };
    internal CwSendPane SendPane { get; }
    internal QsoLogPane LogPane { get; }
    private readonly CwSender _sender;
    private readonly ScrollViewer _lower;
    private readonly Border _textArea;
    private readonly Grid _root;

    private readonly Ellipse _keyLamp = new() { Width = 12, Height = 12, Fill = Unlit, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressBar _level = new() { MinWidth = 80, Width = 120, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _pending = new() { FontFamily = Mono, FontSize = 20, Width = 110, VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock Readouts { get; } = new() { Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock Note { get; } = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed };

    private readonly DecodedTextView _text;
    internal StackPanel Decoded => _text.Blocks;
    internal WrapPanel Legend => _text.Legend;

    internal CheckBox AutoTune { get; } = new() { Content = Loc.S("cwWindow.autoTune"), MinWidth = 0 };
    internal Slider Tone { get; } = new()
    {
        Minimum = FrequencyTracker.SearchMin, Maximum = FrequencyTracker.SearchMax, TickFrequency = 10, IsSnapToTickEnabled = true,
        SmallChange = 10, LargeChange = 50, Width = 180, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _toneValue = new() { Width = 64, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    internal Button RigPitch { get; } = new() { Content = Loc.S("cwWindow.rigPitch") };
    internal Slider Squelch { get; } = new()
    {
        Minimum = 3, Maximum = 30, TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 3, Width = 140,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _squelchValue = new() { Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _squelchRow = new() { Orientation = Orientation.Horizontal, Spacing = 8, Background = Brushes.Transparent };

    /// The file to decode; the tests put their own here.
    internal Func<Task<string?>> PickFile { get; set; }

    /// <paramref name="singleReceive"/>: whether the radio shows MAIN alone; null while unknown.
    public CwWindow(CwReceiver receiver, Func<bool?> singleReceive, CwSender sender, Logbook logbook, DesktopSettings settings, CwSendLink link)
    {
        (_receiver, _singleReceive, _sender, _settings) = (receiver, singleReceive, sender, settings);
        _worked = new WorkedStationsStore(() => logbook.Worked);
        SendPane = new CwSendPane(sender, link, settings.CwSend, settings.Save);
        LogPane = new QsoLogPane(sender, link.Transmitter, _worked, logbook, settings);
        _lower = new ScrollViewer { Content = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 14, 0), Children = { SendPane, LogPane } }, AllowAutoHide = false };
        Title = "CW";
        (Width, Height, MinWidth, MinHeight) = (820, 760, 640, 440);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormPanel.FitScreen(this);
        _text = new DecodedTextView(Loc.S("cwWindow.decodedCWFromThe"), () => settings.Callsign, _worked);
        _text.CallClicked += call => sender.TheirCall = call;
        PickFile = () => FormPanel.PickRecordingAsync(this);

        _textArea = new Border { Child = _text, BorderThickness = new Thickness(0, 1), BorderBrush = Unlit };
        _root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto,Auto,Auto"), RowSpacing = 8, Margin = new Thickness(12) };
        foreach (var (row, control) in new Control[] { Header(), Status(), Note, _textArea, Legend, Tuning(), _lower }.Index())
        {
            Grid.SetRow(control, row);
            _root.Children.Add(control);
        }
        Content = _root;

        InitLower();
        SizeChanged += (_, _) => ArrangeLower();
        _root.LayoutUpdated += (_, _) => ArrangeLower();
        _worked.Changed += _text.ShowWorked;
        _bandTimer.Tick += (_, _) => _worked.SetBand(link.Transmitter() is { FrequencyHz: > 0 } tx ? BandPlan.BandContaining(tx.FrequencyHz)?.Name : null);
        _bandTimer.Start();

        _receiver.Changed += Refresh;
        _receiver.Error += ShowError;
        _meterTimer.Tick += (_, _) => ShowMeters();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Closed += (_, _) =>
        {
            _meterTimer.Stop();
            _bandTimer.Stop();
            _worked.Dispose();
            _receiver.Changed -= Refresh;
            _receiver.Error -= ShowError;
            _receiver.Stop();
        };
        _receiver.Start();
        _meterTimer.Start();
        Refresh();
        ShowMeters();
    }

    private WrapPanel Header()
    {
        foreach (var (button, channel) in new[] { (Main, CwAudioChannel.Main), (Sub, CwAudioChannel.Sub), (Sdr, CwAudioChannel.WebSdr) })
        {
            button.Click += (_, _) =>
            {
                _receiver.Channel = channel;
                Refresh();   // the pressed one stays down
            };
        }
        foreach (var (button, kind) in new[] { (Neural, CwDecoderKind.Neural), (Classic, CwDecoderKind.Classic) })
        {
            button.Click += (_, _) =>
            {
                _receiver.Decoder = kind;
                Refresh();
            };
            ToolTip.SetShowOnDisabled(button, true);
        }
        ToolTip.SetTip(Main, Loc.S("cwWindow.decodeTheRigsMAIN"));
        ToolTip.SetShowOnDisabled(Sub, true);
        ToolTip.SetTip(Open, Loc.S("cwWindow.decodeARecordingThe"));
        ToolTip.SetTip(Copy, Loc.S("cwWindow.copyTheDecodedText"));
        ToolTip.SetTip(Clear, Loc.S("cwWindow.clearTheDecodedText"));
        Open.Click += async (_, _) => await OpenFileAsync();
        Copy.Click += async (_, _) => await CopyAsync();
        Clear.Click += (_, _) => _receiver.ClearText();
        return new WrapPanel { ItemSpacing = 16, LineSpacing = 6, Children = { Group(4, Main, Sub, Sdr), Group(4, Neural, Classic), Group(6, Open, Copy, Clear), Group(4, ShowsSend, ShowsLog) } };
    }

    private Grid Status()
    {
        ToolTip.SetTip(_keyLamp, Loc.S("cwWindow.keyDown"));
        ToolTip.SetTip(_level, Loc.S("cwWindow.toneLevelBetweenThe"));
        ToolTip.SetTip(_pending, Loc.S("cwWindow.elementsOfTheCharacter"));
        AutomationProperties.SetName(_level, Loc.S("cwWindow.toneLevelBetweenThe"));
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), ColumnSpacing = 14, Height = 26 };
        foreach (var (column, control) in new Control[] { _keyLamp, _level, _pending, Readouts }.Index())
        {
            Grid.SetColumn(control, column);
            bar.Children.Add(control);
        }
        _pending.HorizontalAlignment = HorizontalAlignment.Left;
        return bar;
    }

    private WrapPanel Tuning()
    {
        ToolTip.SetTip(AutoTune, Loc.F("cwWindow.followTheStrongestTone", FrequencyTracker.SearchMin, FrequencyTracker.SearchMax));
        ToolTip.SetShowOnDisabled(RigPitch, true);
        AutomationProperties.SetName(Tone, Loc.S("common.tone"));
        AutomationProperties.SetName(Squelch, Loc.S("cwWindow.squelch"));
        AutoTune.IsCheckedChanged += (_, _) =>
        {
            if (!_updating)
            {
                _receiver.AutoTune = AutoTune.IsChecked == true;
            }
        };
        Tone.ValueChanged += (_, e) =>
        {
            if (!_updating && !_receiver.AutoTune)
            {
                _receiver.ToneFrequency = e.NewValue;
            }
        };
        RigPitch.Click += (_, _) => _receiver.UseRigPitch();
        Squelch.ValueChanged += (_, e) =>
        {
            if (!_updating)
            {
                _receiver.SquelchDb = e.NewValue;
            }
        };
        _squelchRow.Children.AddRange([Label("cwWindow.squelch"), Squelch, _squelchValue]);
        return new WrapPanel
        {
            ItemSpacing = 20, LineSpacing = 6,
            Children = { AutoTune, Group(8, Label("common.tone"), Tone, _toneValue, RigPitch), _squelchRow },
        };

        static TextBlock Label(string key) => new() { Text = Loc.S(key), VerticalAlignment = VerticalAlignment.Center };
    }

    private static StackPanel Group(double spacing, params Control[] controls)
    {
        var group = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        group.Children.AddRange(controls);
        return group;
    }

    /// Text, settings and notes: on every change of the receiver's.
    private void Refresh()
    {
        _updating = true;
        try
        {
            _text.Show([(_receiver.DecodedText, false)], _receiver.TentativeText);
            var neural = _receiver.EffectiveDecoder == CwDecoderKind.Neural;
            Main.IsChecked = _receiver.Channel == CwAudioChannel.Main;
            Sub.IsChecked = _receiver.Channel == CwAudioChannel.Sub;
            Sdr.IsChecked = _receiver.Channel == CwAudioChannel.WebSdr;
            Neural.IsChecked = neural;
            Classic.IsChecked = !neural;
            Neural.IsEnabled = _receiver.NeuralUnavailableReason is null;
            ToolTip.SetTip(Neural, _receiver.NeuralUnavailableReason ?? Loc.S("cwWindow.neuralAModelTrained"));
            ToolTip.SetTip(Classic, Loc.S("cwWindow.neuralAModelTrained"));
            Open.IsEnabled = !_receiver.IsDecodingFile;
            Copy.IsEnabled = Clear.IsEnabled = _receiver.HasText;

            Squelch.IsEnabled = !neural;
            _squelchRow.Opacity = neural ? 0.5 : 1;
            ToolTip.SetTip(_squelchRow, Loc.S(neural ? "cwWindow.theNeuralDecoderDoesnt" : "cwWindow.minimumSignalToNoise"));
            Squelch.Value = _receiver.SquelchDb;
            _squelchValue.Text = $"{_receiver.SquelchDb:0} dB";
            AutoTune.IsChecked = _receiver.AutoTune;
            Tone.IsEnabled = !_receiver.AutoTune;
            if (!_receiver.AutoTune)
            {
                Tone.Value = _receiver.ToneFrequency;
                _toneValue.Text = $"{_receiver.ToneFrequency:0} Hz";
            }
            RigPitch.IsEnabled = _receiver.RigPitchHz is not null;
            ToolTip.SetTip(RigPitch, _receiver.RigPitchHz is { } pitch ? Loc.F("cwWindow.turnOffAutoTune", pitch) : Loc.S("cwWindow.theRigsCWPitch"));

            var note = _receiver.IsDecodingFile ? Loc.S("cwWindow.decodingFile")
                : _receiver.IsPausedForTransmit ? Loc.S("cwWindow.pausedWhileTransmitting")
                : _receiver.Channel == CwAudioChannel.WebSdr && SdrTexts.SourceProblem(_receiver.LocalSdr) is { } problem ? problem
                : _receiver.SourceModeIfNotCw is { } mode ? Loc.F("cwWindow.xIsInX", _receiver.Channel.Title(), mode.DisplayName())
                : null;
            if (note is not null)
            {
                _error = null;
            }
            Note.Text = note ?? _error ?? "";
        }
        finally
        {
            _updating = false;
        }
        ShowSub();
    }

    /// Stays until there is something else to say.
    private string? _error;

    private void ShowError(string why)
    {
        _error = why;
        Refresh();
    }

    // Sending and the log

    private readonly DispatcherTimer _bandTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    private void InitLower()
    {
        ShowsSend.IsChecked = SendPane.IsVisible = _settings.ShowsCwSend;
        ShowsLog.IsChecked = LogPane.IsVisible = _settings.ShowsCwLog;
        ShowsSend.IsCheckedChanged += (_, _) => Take();
        ShowsLog.IsCheckedChanged += (_, _) => Take();

        void Take()
        {
            _settings.ShowsCwSend = SendPane.IsVisible = ShowsSend.IsChecked == true;
            _settings.ShowsCwLog = LogPane.IsVisible = ShowsLog.IsChecked == true;
            _settings.Save();
        }
    }

    /// The decoded text keeps some room; in a low window the rest scrolls.
    private void ArrangeLower()
    {
        SendPane.LogHeight = Math.Clamp(Height * 0.15, 56, 260);
        var others = _root.Children.Where(c => c != _lower && c != _textArea && c.IsVisible).Sum(c => c.DesiredSize.Height + _root.RowSpacing);
        var room = Math.Max(80, Height - others - _root.RowSpacing * 4 - _root.Margin.Top * 2 - 76);
        if (Math.Abs(_lower.MaxHeight - room) > 1)
        {
            _lower.MaxHeight = room;
        }
    }

    /// Without SUB's audio, or with MAIN alone on the radio, there is nothing to choose.
    /// One that is chosen already stays.
    private void ShowSub()
    {
        var reason = !_receiver.IsSubAudioAvailable ? Loc.S("cwWindow.noSUBAudioThe")
            : _singleReceive() == true ? Loc.S("cwWindow.sUBIsOffThe") : null;
        Sub.IsEnabled = reason is null || _receiver.Channel == CwAudioChannel.Sub;
        ToolTip.SetTip(Sub, reason ?? Loc.S("cwWindow.decodeTheRigsSUB"));
    }

    private void ShowMeters()
    {
        ShowSub();
        var meters = _receiver.Meters;
        if (ReferenceEquals(meters, _shownMeters))
        {
            return;
        }
        _shownMeters = meters;
        _keyLamp.Fill = meters.KeyDown ? Brushes.LimeGreen : Unlit;
        _level.Value = Math.Clamp(meters.SignalLevel, 0, 1);
        _pending.Text = meters.PendingSymbols.Replace('.', '·').Replace('-', '–');
        var speed = meters.Wpm > 0 ? $"{meters.Wpm:0}" : "–";
        Readouts.Text = $"{meters.ToneFrequency:0} Hz    SNR {meters.SnrDb:0} dB    {speed} WPM";
        if (_receiver.AutoTune)
        {
            _updating = true;
            Tone.Value = meters.ToneFrequency;
            _toneValue.Text = $"{meters.ToneFrequency:0} Hz";
            _updating = false;
        }
    }

    private async void OnKey(object? sender, KeyEventArgs e)
    {
        // The digits by where they are: with Shift on some keyboards.
        if (e.KeyModifiers == KeyModifiers.Control && e.PhysicalKey is >= PhysicalKey.Digit1 and <= PhysicalKey.Digit9)
        {
            e.Handled = true;
            SendPane.Insert(e.PhysicalKey - PhysicalKey.Digit1);
            return;
        }
        switch (e.Key, e.KeyModifiers)
        {
            case (Key.Escape, KeyModifiers.None) when _sender.IsSending:
                e.Handled = true;
                _sender.Stop();
                break;
            case (Key.L, KeyModifiers.Control):
                e.Handled = true;
                await LogPane.LogAsync();
                break;
            case (Key.O, KeyModifiers.Control) when Open.IsEnabled:
                e.Handled = true;
                await OpenFileAsync();
                break;
            case (Key.C, KeyModifiers.Control | KeyModifiers.Shift):
                e.Handled = true;
                await CopyAsync();
                break;
            case (Key.K, KeyModifiers.Control):
                e.Handled = true;
                _receiver.ClearText();
                break;
        }
    }

    private async Task CopyAsync()
    {
        if (Clipboard is { } clipboard && _receiver.HasText)
        {
            await clipboard.SetTextAsync(_receiver.DecodedText);
        }
    }

    private async Task OpenFileAsync()
    {
        if (await PickFile() is { } path)
        {
            _error = null;
            _receiver.DecodeFile(path);
        }
    }
}
