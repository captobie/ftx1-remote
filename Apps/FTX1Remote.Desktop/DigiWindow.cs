using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Digi;

namespace FTX1Remote.Desktop;

/// RTTY, BPSK31 and BPSK63 from MAIN or SUB, or from a recording, with sending and the log
/// below: the Windows app's DigiWindow. A click on the strip picks the signal, and sending
/// goes out on it. Decodes only while open; the text is the receiver's. Closing the window
/// is RX: what is typed still goes out, then the radio is unkeyed.
public sealed class DigiWindow : Window
{
    private static readonly FontFamily Mono = new("DejaVu Sans Mono, Liberation Mono, monospace");
    private static readonly IBrush Line = new SolidColorBrush(Color.FromArgb(0x40, 128, 128, 128));

    private readonly DigiReceiver _receiver;
    private readonly DigiSender _sender;
    private readonly DigiRigLink _rig;
    private readonly Func<bool?> _singleReceive;
    private readonly DesktopSettings _settings;
    private readonly WorkedStationsStore _worked;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly DispatcherTimer _bandTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    /// Set while code, not the user, moves a control.
    private bool _updating;
    private int _shownRow;
    /// What went wrong last; until the next thing is done.
    private string? _error;

    internal Dictionary<DigiMode, ToggleButton> Modes { get; } = Enum.GetValues<DigiMode>().ToDictionary(m => m, m => new ToggleButton { Content = m.Title() });
    internal ToggleButton Main { get; } = new() { Content = "MAIN" };
    internal ToggleButton Sub { get; } = new() { Content = "SUB" };
    internal ToggleButton Sdr { get; } = new() { Content = "SDR" };
    internal Button Open { get; } = new() { Content = Loc.S("cwWindow.openAudioFile") };
    internal Button Copy { get; } = new() { Content = Loc.S("cwWindow.copy") };
    internal Button Clear { get; } = new() { Content = Loc.S("common.clear") };
    internal ToggleButton ShowsSend { get; } = new() { Content = Loc.S("cwSendPane.send") };
    internal ToggleButton ShowsLog { get; } = new() { Content = Loc.S("cwLogPane.logQSO") };

    internal ComboBox Shift { get; } = new() { ItemsSource = RttySettings.Shifts.Select(s => $"{s:0} Hz").ToArray() };
    internal ComboBox Baud { get; } = new() { ItemsSource = RttySettings.Bauds.Select(b => b == 45.45 ? "45.45" : $"{b:0}").ToArray() };
    internal CheckBox Reverse { get; } = new() { Content = Loc.S("digiWindow.reverse"), MinWidth = 0 };
    internal CheckBox Usos { get; } = new() { Content = "USOS", MinWidth = 0 };
    internal CheckBox Afc { get; } = new() { Content = "AFC", MinWidth = 0 };
    internal Slider Squelch { get; } = new() { Maximum = 0.9, SmallChange = 0.01, LargeChange = 0.1, Width = 110, VerticalAlignment = VerticalAlignment.Center };
    internal Button RigTones { get; } = new() { Content = Loc.S("digiWindow.rigTones") };
    private readonly Control[] _rttyOnly;

    internal DigiStrip Strip { get; } = new();
    internal TextBlock Tracked { get; } = new() { FontFamily = Mono, MinWidth = 70, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressBar _quality = new() { MinWidth = 60, Width = 90, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock Note { get; } = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed, VerticalAlignment = VerticalAlignment.Center };

    internal DecodedTextView Text { get; }
    internal DigiSendPane SendPane { get; }
    internal QsoLogPane LogPane { get; }
    private readonly ScrollViewer _lower;
    private readonly Border _textArea;
    private readonly Grid _root;

    /// The file to decode; the tests put their own here.
    internal Func<Task<string?>> PickFile { get; set; }

    /// <paramref name="singleReceive"/>: whether the radio shows MAIN alone; null while unknown.
    public DigiWindow(DigiReceiver receiver, DigiSender sender, DigiRigLink rig, Func<bool?> singleReceive, Func<CwTransmitter?> transmitter,
        Logbook logbook, DesktopSettings settings)
    {
        (_receiver, _sender, _rig, _singleReceive, _settings) = (receiver, sender, rig, singleReceive, settings);
        _worked = new WorkedStationsStore(() => logbook.Worked);
        Text = new DecodedTextView(Loc.S("digiWindow.placeholder"), () => settings.Callsign, _worked);
        Text.CallClicked += call => sender.TheirCall = call;
        SendPane = new DigiSendPane(sender, rig, settings.Digi, settings.Save);
        LogPane = new QsoLogPane(sender,
            () => transmitter()?.WithSignal(receiver.Mode, receiver.TrackedHz > 0 ? receiver.TrackedHz : receiver.CenterHz), _worked, logbook, settings);
        PickFile = () => FormPanel.PickRecordingAsync(this);
        Title = "RTTY/PSK";
        (Width, Height, MinWidth, MinHeight) = (860, 860, 640, 440);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormPanel.FitScreen(this);

        _rttyOnly = [Labelled("digiWindow.shift", Shift), Labelled("digiWindow.baud", Baud), Reverse, Usos];
        _lower = new ScrollViewer { Content = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 14, 0), Children = { SendPane, LogPane } }, AllowAutoHide = false };
        _textArea = new Border { Child = Text, BorderThickness = new Thickness(0, 1), BorderBrush = Line };
        _root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*,Auto,Auto"), RowSpacing = 8, Margin = new Thickness(12) };
        foreach (var (row, control) in new Control[] { Header(), Settings(), Strip, StatusLine(), _textArea, Text.Legend, _lower }.Index())
        {
            Grid.SetRow(control, row);
            _root.Children.Add(control);
        }
        Content = _root;
        InitLower();
        SizeChanged += (_, _) => ArrangeLower();
        _root.LayoutUpdated += (_, _) => ArrangeLower();

        ToolTip.SetTip(Strip, Loc.S("digiWindow.clickToTune"));
        Strip.Clicked += hz =>
        {
            _error = null;
            _receiver.TuneTo(hz);
        };
        _worked.Changed += Text.ShowWorked;
        _bandTimer.Tick += (_, _) => _worked.SetBand(transmitter() is { FrequencyHz: > 0 } tx ? BandPlan.BandContaining(tx.FrequencyHz)?.Name : null);
        _bandTimer.Start();
        _receiver.Changed += Refresh;
        _receiver.Error += ShowError;
        _timer.Tick += (_, _) => ShowMeters();
        Activated += (_, _) => _ = SendPane.CheckModSourceAsync();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Closed += (_, _) =>
        {
            _timer.Stop();
            _bandTimer.Stop();
            _worked.Dispose();
            _receiver.Changed -= Refresh;
            _receiver.Error -= ShowError;
            _sender.Finish();
            _receiver.Stop();
        };
        _shownRow = _receiver.Meters.RowSerial;
        _receiver.Start();
        _timer.Start();
        Refresh();
        ShowMeters();
    }

    private WrapPanel Header()
    {
        foreach (var (mode, button) in Modes)
        {
            button.Click += (_, _) => Choose(() => _receiver.Mode = mode);
        }
        Main.Click += (_, _) => Choose(() => _receiver.Channel = CwAudioChannel.Main);
        Sub.Click += (_, _) => Choose(() => _receiver.Channel = CwAudioChannel.Sub);
        Sdr.Click += (_, _) => Choose(() => _receiver.Channel = CwAudioChannel.WebSdr);
        ToolTip.SetTip(Sdr, Loc.S("cwWindow.connectTheWebSDRWindow"));
        ToolTip.SetTip(Main, Loc.S("cwWindow.decodeTheRigsMAIN"));
        ToolTip.SetShowOnDisabled(Sub, true);
        ToolTip.SetTip(Open, Loc.S("digiWindow.decodeARecording"));
        ToolTip.SetTip(Copy, Loc.S("digiWindow.copyTheText"));
        ToolTip.SetTip(Clear, Loc.S("digiWindow.clearTheText"));
        Open.Click += async (_, _) => await OpenFileAsync();
        Copy.Click += async (_, _) => await CopyAsync();
        Clear.Click += (_, _) => _receiver.ClearText();
        return new WrapPanel
        {
            ItemSpacing = 16, LineSpacing = 6,
            Children = { Group(4, [.. Modes.Values]), Group(4, Main, Sub, Sdr), Group(6, Open, Copy, Clear), Group(4, ShowsSend, ShowsLog) },
        };

        void Choose(Action choice)
        {
            _error = null;
            choice();
            Refresh();   // the pressed one stays down
        }
    }

    private WrapPanel Settings()
    {
        AutomationProperties.SetName(Shift, Loc.S("digiWindow.shift"));
        AutomationProperties.SetName(Baud, Loc.S("digiWindow.baud"));
        AutomationProperties.SetName(Squelch, Loc.S("digiWindow.squelch"));
        ToolTip.SetTip(Reverse, Loc.S("digiWindow.reverseHelp"));
        ToolTip.SetTip(Usos, Loc.S("digiWindow.unshiftOnSpaceHelp"));
        ToolTip.SetTip(Afc, Loc.S("digiWindow.afcHelp"));
        ToolTip.SetTip(RigTones, Loc.S("digiWindow.rigTonesHelp"));
        ToolTip.SetShowOnDisabled(RigTones, true);
        Shift.SelectionChanged += (_, _) => Take(() => _receiver.RttyShiftHz = RttySettings.Shifts[Math.Max(0, Shift.SelectedIndex)]);
        Baud.SelectionChanged += (_, _) => Take(() => _receiver.RttyBaud = RttySettings.Bauds[Math.Max(0, Baud.SelectedIndex)]);
        Reverse.IsCheckedChanged += (_, _) => Take(() => _receiver.RttyReverse = Reverse.IsChecked == true);
        Usos.IsCheckedChanged += (_, _) => Take(() => _receiver.RttyUnshiftOnSpace = Usos.IsChecked == true);
        Afc.IsCheckedChanged += (_, _) => Take(() => _receiver.AfcEnabled = Afc.IsChecked == true);
        Squelch.ValueChanged += (_, e) => Take(() => _receiver.Squelch = e.NewValue);
        RigTones.Click += async (_, _) => await UseRigTonesAsync();
        Shift.VerticalAlignment = Baud.VerticalAlignment = VerticalAlignment.Center;
        var squelch = Labelled("digiWindow.squelch", Squelch);
        ToolTip.SetTip(squelch, Loc.S("digiWindow.squelchHelp"));
        var row = new WrapPanel { ItemSpacing = 14, LineSpacing = 6 };
        row.Children.AddRange([.. _rttyOnly, Afc, squelch, RigTones]);
        return row;

        void Take(Action change)
        {
            if (!_updating)
            {
                change();
            }
        }
    }

    private Grid StatusLine()
    {
        var quality = Labelled("digiWindow.quality", _quality);
        AutomationProperties.SetName(_quality, Loc.S("digiWindow.quality"));
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = 14, Children = { Tracked, quality, Note } };
        Grid.SetColumn(quality, 1);
        Grid.SetColumn(Note, 2);
        return line;
    }

    private static StackPanel Labelled(string key, Control control) =>
        Group(8, new TextBlock { Text = Loc.S(key), VerticalAlignment = VerticalAlignment.Center }, control);

    private static StackPanel Group(double spacing, params Control[] controls)
    {
        var group = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing, Background = Brushes.Transparent };
        group.Children.AddRange(controls);
        return group;
    }

    /// Text, settings and notes: on every change of the receiver's.
    private void Refresh()
    {
        _updating = true;
        try
        {
            Text.Show([.. _receiver.Runs.Select(r => (r.Text, r.IsTransmit))]);
            foreach (var (mode, button) in Modes)
            {
                button.IsChecked = _receiver.Mode == mode;
            }
            Main.IsChecked = _receiver.Channel == CwAudioChannel.Main;
            Sub.IsChecked = _receiver.Channel == CwAudioChannel.Sub;
            Sdr.IsChecked = _receiver.Channel == CwAudioChannel.WebSdr;
            foreach (var control in _rttyOnly)
            {
                control.IsVisible = !_receiver.Mode.IsPsk();
            }
            Shift.SelectedIndex = Array.IndexOf(RttySettings.Shifts, _receiver.RttyShiftHz);
            Baud.SelectedIndex = Array.IndexOf(RttySettings.Bauds, _receiver.RttyBaud);
            Reverse.IsChecked = _receiver.RttyReverse;
            Usos.IsChecked = _receiver.RttyUnshiftOnSpace;
            Afc.IsChecked = _receiver.AfcEnabled;
            Squelch.Value = _receiver.Squelch;
            Open.IsEnabled = !_receiver.IsDecodingFile;
            Copy.IsEnabled = Clear.IsEnabled = _receiver.HasText;
            Note.Text = _receiver.IsDecodingFile ? Loc.S("cwWindow.decodingFile")
                : _receiver.IsPausedForTransmit ? Loc.S("cwWindow.pausedWhileTransmitting")
                : _error ?? (_receiver.Channel == CwAudioChannel.WebSdr && SdrTexts.SourceProblem(_receiver.LocalSdr) is { } problem ? problem
                    : _receiver.UnsuitableSourceMode is { } source ? Loc.F("digiWindow.sourceIsIn", _receiver.Channel.Title(), source.DisplayName()) : "");
        }
        finally
        {
            _updating = false;
        }
        ShowSub();
    }

    private void ShowError(string why)
    {
        _error = why;
        Refresh();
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
        SendPane.ShowLive();
        RigTones.IsEnabled = !_readingTones && _rig.TransmitMode is not null;
        var meters = _receiver.Meters;
        if (meters.RowSerial != _shownRow)
        {
            _shownRow = meters.RowSerial;
            Strip.Add(meters.Row);
        }
        Strip.ShowSignal(meters.TrackedHz, _receiver.Mode.IsPsk() ? _receiver.Mode.BandwidthHz(_receiver.Rtty) : _receiver.RttyShiftHz, !_receiver.Mode.IsPsk());
        Tracked.Text = $"{meters.TrackedHz:0} Hz";
        _quality.Value = Math.Clamp(meters.Quality, 0, 1);
        _quality.Foreground = meters.Quality >= _receiver.Squelch ? Brushes.LimeGreen : Brushes.Gray;
    }

    private bool _readingTones;

    private async Task UseRigTonesAsync()
    {
        (_readingTones, _error) = (true, null);
        if (!await _receiver.UseRigTonesAsync(_rig.ReadMenuItemAsync))
        {
            ShowError(Loc.S("digiWindow.rigTonesFailed"));
        }
        _readingTones = false;
    }

    // Sending and the log

    private void InitLower()
    {
        ShowsSend.IsChecked = SendPane.IsVisible = _settings.ShowsDigiSend;
        ShowsLog.IsChecked = LogPane.IsVisible = _settings.ShowsDigiLog;
        ShowsSend.IsCheckedChanged += (_, _) => Take();
        ShowsLog.IsCheckedChanged += (_, _) => Take();

        void Take()
        {
            _settings.ShowsDigiSend = SendPane.IsVisible = ShowsSend.IsChecked == true;
            _settings.ShowsDigiLog = LogPane.IsVisible = ShowsLog.IsChecked == true;
            _settings.Save();
        }
    }

    /// The decoded text keeps some room; in a low window the rest scrolls.
    private void ArrangeLower()
    {
        Strip.Height = Height < 560 ? DigiStrip.LowHeight : DigiStrip.FullHeight;
        var others = _root.Children.Where(c => c != _lower && c != _textArea && c.IsVisible).Sum(c => c.DesiredSize.Height + _root.RowSpacing);
        var room = Math.Max(80, Height - others - _root.RowSpacing * 2 - _root.Margin.Top * 2 - 76);
        if (Math.Abs(_lower.MaxHeight - room) > 1)
        {
            _lower.MaxHeight = room;
        }
    }

    private async void OnKey(object? sender, KeyEventArgs e)
    {
        // The digits by where they are: with Shift on some keyboards.
        if (e.KeyModifiers == KeyModifiers.Control && e.PhysicalKey is >= PhysicalKey.Digit1 and <= PhysicalKey.Digit9)
        {
            e.Handled = true;
            SendPane.Run(e.PhysicalKey - PhysicalKey.Digit1);
            return;
        }
        switch (e.Key, e.KeyModifiers)
        {
            case (Key.Escape, KeyModifiers.None) when _sender.IsTransmitting:
                e.Handled = true;
                _sender.Stop();
                break;
            case (Key.T, KeyModifiers.Control):
                e.Handled = true;
                SendPane.Transmit();
                break;
            case (Key.R, KeyModifiers.Control):
                e.Handled = true;
                SendPane.Receive();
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
