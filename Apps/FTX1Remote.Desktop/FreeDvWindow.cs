using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.FreeDv;

namespace FTX1Remote.Desktop;

/// What the FreeDV window needs of the main one.
public sealed class FreeDvWindowLink
{
    /// The radio shows MAIN alone; null while unknown.
    public required Func<bool?> SingleReceive { get; init; }
    /// Why it can't transmit now; null when it can.
    public required Func<string?> BlockReason { get; init; }
    public required Func<Task<string?>> ModSourceWarningAsync { get; init; }
    public required Func<RigMode?> TransmitMode { get; init; }
    public required Action ShowRecordings { get; init; }
    public required LocalSdrAudioSource LocalSdr { get; init; }
    /// Returns why it didn't.
    public required Func<long, string?> TuneMain { get; init; }
}

/// FreeDV (RADE V1) from MAIN, SUB or a recording, played as speech, with the callsigns
/// heard; sending from the PTT's microphone; and FreeDV Reporter: the Windows app's
/// FreeDvWindow. Decodes only while open. Closing it ends an over like RX.
public sealed class FreeDvWindow : Window
{
    private static readonly FontFamily Mono = new("DejaVu Sans Mono, Liberation Mono, monospace");
    private const string HeardColumns = "90,120,80,140,*";
    private const string StationColumns = "88,62,100,96,130,*,48";

    private readonly FreeDvReceiver _receiver;
    private readonly FreeDvSender _sender;
    private readonly FreeDvReporter _reporter;
    private readonly DesktopSettings _settings;
    private readonly FreeDvWindowLink _link;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    /// Set while code, not the user, moves a control.
    private bool _updating;
    /// What went wrong last; until the next thing is done.
    private string? _error;
    /// Held down: its repeats mustn't start another over.
    private bool _spaceDown;
    private string? _modSourceWarning;
    private object? _modSourceFor;

    internal ToggleButton Main { get; } = new() { Content = "MAIN" };
    internal ToggleButton Sub { get; } = new() { Content = "SUB" };
    internal ToggleButton Sdr { get; } = new() { Content = "SDR" };
    internal ToggleButton Mute { get; } = new() { Content = Loc.S("mainWindow.mute") };
    internal Slider Volume { get; } = new() { Maximum = 1, SmallChange = 0.01, LargeChange = 0.1, Width = 110, VerticalAlignment = VerticalAlignment.Center };
    internal Button Open { get; } = new() { Content = Loc.S("cwWindow.openAudioFile") };
    internal Button Clear { get; } = new() { Content = Loc.S("common.clear") };

    internal Button Transmit { get; } = new() { MinWidth = 60, HorizontalContentAlignment = HorizontalAlignment.Center };
    internal TextBlock Elapsed { get; } = new() { FontFamily = Mono, FontWeight = FontWeight.Bold, Foreground = Brushes.Red, VerticalAlignment = VerticalAlignment.Center };
    internal ProgressBar MicMeter { get; } = new() { MinWidth = 60, Width = 90, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _holdSpace = new() { Text = Loc.S("freeDvWindow.holdSpace"), Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
    internal Slider Level { get; } = new()
    {
        Minimum = FreeDvSender.MinLevelDb, Maximum = FreeDvSender.MaxLevelDb, TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 3,
        Width = 110, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _levelValue = new() { Width = 50, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock TransmitStatus { get; } = new() { TextWrapping = TextWrapping.Wrap };

    internal CheckBox Report { get; } = new() { Content = Loc.S("freeDvWindow.reportToFreeDVReporter"), MinWidth = 0 };
    private readonly Ellipse _reporterDot = Dot();
    internal TextBlock ReporterStatus { get; } = new() { Opacity = 0.7, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    internal TextBox StatusMessage { get; } = new() { Width = 220, PlaceholderText = Loc.S("freeDvWindow.message") };

    private readonly Ellipse _syncDot = Dot();
    internal TextBlock Sync { get; } = new() { MinWidth = 150, VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock Snr { get; } = new() { FontFamily = Mono, MinWidth = 100, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _offset = new() { FontFamily = Mono, VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock Notes { get; } = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed };

    internal ToggleButton HeardTab { get; } = new();
    internal ToggleButton StationsTab { get; } = new();
    private readonly StackPanel _tabs;
    internal AvaloniaList<FreeDvHeardStation> Heard { get; } = [];
    private readonly Control _heardList;
    private readonly TextBlock _heardEmpty = Empty(Loc.S("freeDvWindow.placeholder"));
    /// Changed in place, so that a row being clicked stays.
    internal StackPanel Stations { get; } = new();
    private readonly Dictionary<string, StationRow> _stationRows = [];
    private readonly Control _stationList;
    private readonly TextBlock _stationsEmpty = Empty("");

    internal TextBlock FileText { get; } = new() { Opacity = 0.7, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    internal Button ShowRecordings { get; } = new() { Content = Loc.S("freeDvWindow.showRecordings") };
    private readonly Grid _fileLine;

    /// The file to decode; the tests put their own here.
    internal Func<Task<string?>> PickFile { get; set; }

    public FreeDvWindow(FreeDvReceiver receiver, FreeDvSender sender, FreeDvReporter reporter, DesktopSettings settings, FreeDvWindowLink link)
    {
        (_receiver, _sender, _reporter, _settings, _link) = (receiver, sender, reporter, settings, link);
        PickFile = () => FormPanel.PickRecordingAsync(this);
        Title = "FreeDV";
        (Width, Height, MinWidth, MinHeight) = (880, 620, 720, 440);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Focusable = true;   // so that the message box can give the keyboard back
        FormPanel.FitScreen(this);

        _tabs = Group(4, HeardTab, StationsTab);
        _tabs.HorizontalAlignment = HorizontalAlignment.Center;
        _heardList = List(new Row(HeardColumns, header: true,
                Loc.S("freeDvWindow.timeUTC"), Loc.S("freeDvWindow.callsign"), "SNR", Loc.S("freeDvWindow.frequency"), Loc.S("freeDvWindow.source")),
            new ItemsControl
            {
                ItemsSource = Heard,
                ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
                ItemTemplate = new FuncDataTemplate<FreeDvHeardStation>((station, _) => station is null ? null : HeardRow(station)),
            }, _heardEmpty);
        _stationList = List(new Row(StationColumns, header: true,
                Loc.S("freeDvWindow.callsign"), Loc.S("freeDvWindow.grid"), Loc.S("freeDvWindow.frequency"), Loc.S("freeDvWindow.mode"),
                Loc.S("freeDvWindow.lastHeard"), Loc.S("freeDvWindow.statusMessage"), Loc.S("freeDvWindow.updated")),
            Stations, _stationsEmpty);
        _fileLine = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10, Children = { FileText, ShowRecordings } };
        Grid.SetColumn(ShowRecordings, 1);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto,Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(12) };
        foreach (var (row, control) in new Control[]
        {
            Header(), TransmitRow(), TransmitStatus, ReporterRow(), StatusLine(), Notes, _tabs, new Panel { Children = { _heardList, _stationList } }, _fileLine,
        }.Index())
        {
            Grid.SetRow(control, row);
            root.Children.Add(control);
        }
        Content = root;

        HeardTab.Click += (_, _) => ShowList(stations: false);
        StationsTab.Click += (_, _) => ShowList(stations: true);
        ShowRecordings.Click += (_, _) => _link.ShowRecordings();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => ReleaseSpace();
        Activated += (_, _) => _ = CheckModSourceAsync();

        _receiver.Changed += Refresh;
        _receiver.Error += ShowError;
        _sender.Changed += Refresh;
        _reporter.Changed += Refresh;
        _reporter.StationsChanged += ShowStations;
        _timer.Tick += (_, _) => ShowLive();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _receiver.Changed -= Refresh;
            _receiver.Error -= ShowError;
            _sender.Changed -= Refresh;
            _reporter.Changed -= Refresh;
            _reporter.StationsChanged -= ShowStations;
            TakeMessage();
        };
        _timer.Start();
        ShowStations();
    }

    // Layout

    private static Ellipse Dot() => new() { Width = 10, Height = 10, Fill = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center };

    private static TextBlock Empty(string text) => new()
    {
        Text = text, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 460,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
    };

    private static StackPanel Group(double spacing, params Control[] controls)
    {
        var group = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing, Background = Brushes.Transparent };
        group.Children.AddRange(controls);
        return group;
    }

    /// The scroll bar is always there, so it doesn't lie on the last column.
    private static Grid List(Control header, Control rows, TextBlock empty)
    {
        var scroller = new ScrollViewer { Content = rows, AllowAutoHide = false };
        var list = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { header, scroller, empty } };
        Grid.SetRow(scroller, 1);
        Grid.SetRow(empty, 1);
        return list;
    }

    private WrapPanel Header()
    {
        foreach (var (button, channel) in new[] { (Main, CwAudioChannel.Main), (Sub, CwAudioChannel.Sub), (Sdr, CwAudioChannel.WebSdr) })
        {
            button.Click += (_, _) =>
            {
                _error = null;
                _receiver.Channel = channel;
                Refresh();   // the pressed one stays down
            };
        }
        ToolTip.SetTip(Main, Loc.S("cwWindow.decodeTheRigsMAIN"));
        ToolTip.SetTip(Sdr, Loc.S("cwWindow.connectTheWebSDRWindow"));
        ToolTip.SetShowOnDisabled(Sub, true);
        Mute.IsCheckedChanged += (_, _) => Take(() => _receiver.IsMuted = Mute.IsChecked == true);
        Volume.ValueChanged += (_, e) => Take(() => _receiver.Volume = e.NewValue);
        ToolTip.SetTip(Volume, Loc.S("freeDvWindow.volume"));
        AutomationProperties.SetName(Volume, Loc.S("freeDvWindow.volume"));
        ToolTip.SetTip(Open, Loc.S("freeDvWindow.decodeARecording"));
        Open.Click += async (_, _) => await OpenFileAsync();
        ToolTip.SetTip(Clear, Loc.S("freeDvWindow.clearTheList"));
        Clear.Click += (_, _) => _receiver.ClearHeard();
        return new WrapPanel { ItemSpacing = 16, LineSpacing = 6, Children = { Group(4, Main, Sub, Sdr), Group(8, Mute, Volume), Group(6, Open, Clear) } };
    }

    private WrapPanel TransmitRow()
    {
        ToolTip.SetTip(Transmit, Loc.S("freeDvWindow.transmitHelp"));
        Transmit.Click += (_, _) => ToggleTransmit();
        ToolTip.SetTip(MicMeter, Loc.S("freeDvWindow.micLevelHelp"));
        AutomationProperties.SetName(MicMeter, Loc.S("freeDvWindow.micLevelHelp"));
        AutomationProperties.SetName(Level, Loc.S("freeDvWindow.level"));
        Level.ValueChanged += (_, e) => Take(() =>
        {
            _sender.LevelDb = e.NewValue;
            _settings.FreeDv.TxLevelDb = _sender.LevelDb;
            _settings.Save();
            ShowLevel();
        });
        var level = Group(6, new TextBlock { Text = Loc.S("freeDvWindow.level"), VerticalAlignment = VerticalAlignment.Center }, Level, _levelValue);
        ToolTip.SetTip(level, Loc.S("freeDvWindow.levelHelp"));
        return new WrapPanel { ItemSpacing = 14, LineSpacing = 6, Children = { Transmit, Elapsed, MicMeter, _holdSpace, level } };
    }

    private WrapPanel ReporterRow()
    {
        ToolTip.SetTip(Report, Loc.S("freeDvWindow.reportHelp"));
        Report.IsCheckedChanged += (_, _) => Take(() => _reporter.Enabled = Report.IsChecked == true);
        ToolTip.SetTip(StatusMessage, Loc.S("freeDvWindow.messageHelp"));
        AutomationProperties.SetName(StatusMessage, Loc.S("freeDvWindow.message"));
        StatusMessage.Text = _reporter.Message;
        // Sent when it is done, not with each key.
        StatusMessage.LostFocus += (_, _) => TakeMessage();
        StatusMessage.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                TakeMessage();
                Focus();   // space talks again
            }
        };
        return new WrapPanel { ItemSpacing = 10, LineSpacing = 6, Children = { Report, StatusMessage, Group(8, _reporterDot, ReporterStatus) } };
    }

    private StackPanel StatusLine()
    {
        ToolTip.SetTip(_offset, Loc.S("freeDvWindow.offsetHelp"));
        return Group(16, Group(6, _syncDot, Sync), Snr, _offset);
    }

    // What the user does

    private void Take(Action change)
    {
        if (!_updating)
        {
            change();
        }
    }

    private void TakeMessage() => _reporter.Message = StatusMessage.Text ?? "";

    private void ShowList(bool stations)
    {
        _settings.FreeDv.ShowReporterList = stations;
        _settings.Save();
        Refresh();
    }

    private void ToggleTransmit()
    {
        if (_sender.State == FreeDvSender.SenderState.Idle)
        {
            _sender.Start(FreeDvSender.Trigger.Toggle);
        }
        else
        {
            _sender.Finish();
        }
    }

    private async void OnKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key, e.KeyModifiers)
        {
            // Taken before the focused button would be pressed by it. In a text box it is a space.
            case (Key.Space, KeyModifiers.None) when e.Source is not TextBox:
                e.Handled = true;
                if (!_spaceDown)
                {
                    _spaceDown = true;
                    _sender.Start(FreeDvSender.Trigger.Momentary);
                }
                break;
            case (Key.Escape, KeyModifiers.None) when _sender.IsActive:
                e.Handled = true;
                _sender.Stop();
                break;
            case (Key.T, KeyModifiers.Control):
                e.Handled = true;
                ToggleTransmit();
                break;
            case (Key.O, KeyModifiers.Control) when Open.IsEnabled:
                e.Handled = true;
                await OpenFileAsync();
                break;
            case (Key.K, KeyModifiers.Control):
                e.Handled = true;
                _receiver.ClearHeard();
                break;
        }
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && _spaceDown)
        {
            e.Handled = true;
            ReleaseSpace();
        }
    }

    /// Also when another window gets the keyboard: the release would go there.
    private void ReleaseSpace()
    {
        _spaceDown = false;
        _sender.ReleaseMomentary();
    }

    private async Task OpenFileAsync()
    {
        if (await PickFile() is { } path)
        {
            _error = null;
            _receiver.DecodeFile(path);
        }
    }

    private void Tune(string id)
    {
        if (_reporter.Stations.FirstOrDefault(s => s.Id == id)?.FrequencyHz is { } hz)
        {
            _error = _link.TuneMain(hz);
            ShowLive();
        }
    }

    // What it shows

    private void ShowError(string why)
    {
        _error = why;
        Refresh();
    }

    /// On every change that is announced.
    private void Refresh()
    {
        _updating = true;
        try
        {
            Main.IsChecked = _receiver.Channel == CwAudioChannel.Main;
            Sub.IsChecked = _receiver.Channel == CwAudioChannel.Sub;
            Sdr.IsChecked = _receiver.Channel == CwAudioChannel.WebSdr;
            Mute.IsChecked = _receiver.IsMuted;
            ToolTip.SetTip(Mute, Loc.S(_receiver.IsMuted ? "freeDvWindow.unmuteHelp" : "freeDvWindow.muteHelp"));
            Volume.Value = _receiver.Volume;
            Volume.IsEnabled = !_receiver.IsMuted;
            Level.Value = _sender.LevelDb;
            Report.IsChecked = _reporter.Enabled;
        }
        finally
        {
            _updating = false;
        }
        ShowLevel();
        Open.IsEnabled = !_receiver.IsDecodingFile;
        Clear.IsEnabled = _receiver.Heard.Count > 0;
        ShowHeard();
        ShowReporter();
        ShowFile();
        ShowLive();
    }

    private void ShowLevel() => _levelValue.Text = $"{_sender.LevelDb:0} dB";

    private void ShowHeard()
    {
        var heard = _receiver.Heard;
        if (Heard.Count != heard.Count || (heard.Count > 0 && !ReferenceEquals(Heard[0], heard[0])))
        {
            Heard.Clear();
            Heard.AddRange(heard);
        }
        _heardEmpty.IsVisible = heard.Count == 0;
    }

    private void ShowReporter()
    {
        var (enabled, count) = (_reporter.Enabled, _reporter.Stations.Count);
        var stations = enabled && _settings.FreeDv.ShowReporterList;
        (HeardTab.IsChecked, StationsTab.IsChecked) = (!stations, stations);
        HeardTab.Content = Loc.F("freeDvWindow.heardTab", _receiver.Heard.Count);
        StationsTab.Content = Loc.F("freeDvWindow.reporterTab", count);
        _tabs.IsVisible = StatusMessage.IsVisible = _reporterDot.IsVisible = ReporterStatus.IsVisible = enabled;
        (_heardList.IsVisible, _stationList.IsVisible) = (!stations, stations);
        var status = _reporter.Status;
        (_reporterDot.Fill, ReporterStatus.Text) = status switch
        {
            FreeDvReporter.ConnectionStatus.Connected => (Brushes.LimeGreen, Loc.F("freeDvWindow.reporterConnected", count)),
            FreeDvReporter.ConnectionStatus.Connecting => (Brushes.Gold, Loc.S("freeDvWindow.reporterConnecting")),
            FreeDvReporter.ConnectionStatus.Retrying => (Brushes.DarkOrange, Loc.F("freeDvWindow.reporterRetrying", _reporter.RetryReason)),
            FreeDvReporter.ConnectionStatus.NeedsStation => (Brushes.DarkOrange, Loc.S("freeDvWindow.reporterNeedsStation")),
            _ => (Brushes.Gray, ""),
        };
        _stationsEmpty.Text = Loc.S(status == FreeDvReporter.ConnectionStatus.Connected ? "freeDvWindow.reporterEmpty" : "freeDvWindow.reporterNotConnected");
        _stationsEmpty.IsVisible = count == 0;
    }

    private void ShowStations()
    {
        var stations = _reporter.Stations;
        foreach (var gone in _stationRows.Keys.Except(stations.Select(s => s.Id)).ToList())
        {
            Stations.Children.Remove(_stationRows[gone]);
            _stationRows.Remove(gone);
        }
        foreach (var (i, station) in stations.Index())
        {
            if (!_stationRows.TryGetValue(station.Id, out var row))
            {
                row = _stationRows[station.Id] = new StationRow(() => Tune(station.Id));
                Stations.Children.Insert(i, row);
            }
            else if (Stations.Children.IndexOf(row) is var at && at != i)
            {
                Stations.Children.Move(at, i);
            }
            row.Show(station);
        }
        Refresh();
    }

    private void ShowFile()
    {
        var saved = _receiver.LastDecodedFile;
        _fileLine.IsVisible = _receiver.IsDecodingFile || saved is not null;
        FileText.Text = _receiver.IsDecodingFile ? Loc.S("freeDvWindow.decodingFile")
            : saved is null ? "" : Loc.F("freeDvWindow.savedDecodedSpeech", System.IO.Path.GetFileName(saved));
        ShowRecordings.IsVisible = saved is not null && !_receiver.IsDecodingFile;
    }

    /// Ten times a second: readings, and what changes without being announced.
    private void ShowLive()
    {
        ShowTransmit();
        var status = _receiver.Status;
        _syncDot.Fill = status.Sync ? Brushes.LimeGreen : Brushes.Gray;
        Sync.Text = Loc.S(status.Sync ? "freeDvWindow.receiving" : "freeDvWindow.noSignal");
        Snr.Text = Loc.F("freeDvWindow.snr", (int)Math.Round(status.SnrDb));
        _offset.Text = Loc.F("freeDvWindow.offset", Math.Round(status.FrequencyOffsetHz).ToString("+0;-0;0", CultureInfo.InvariantCulture));
        Snr.Opacity = _offset.Opacity = status.Sync ? 1 : 0.5;

        var noSub = !_receiver.IsSubAudioAvailable ? Loc.S("cwWindow.noSUBAudioThe")
            : _link.SingleReceive() == true ? Loc.S("cwWindow.sUBIsOffThe") : null;
        Sub.IsEnabled = noSub is null || _receiver.Channel == CwAudioChannel.Sub;
        ToolTip.SetTip(Sub, noSub ?? Loc.S("cwWindow.decodeTheRigsSUB"));
        Notes.Text = string.Join("\n", ShownNotes(noSub));
        Notes.IsVisible = Notes.Text.Length > 0;
    }

    private IEnumerable<string> ShownNotes(string? noSub)
    {
        var side = _receiver.Channel.Title();
        if (_error is { } error)
        {
            yield return error;
        }
        if (_receiver.DecoderProblem is { } decoder)
        {
            yield return decoder;
        }
        if (_receiver.IsPausedForTransmit)
        {
            yield return Loc.S("cwWindow.pausedWhileTransmitting");
        }
        if (_receiver.ModeHint is { } hint)
        {
            yield return Loc.F(hint.Expected switch
            {
                FreeDvSideband.Lower => "freeDvWindow.useLSB",
                FreeDvSideband.Upper => "freeDvWindow.useUSB",
                _ => "freeDvWindow.useSSB",
            }, side, hint.Mode);
        }
        if (_receiver.OutputProblem is { } output && !_receiver.IsMuted)
        {
            yield return Loc.F("freeDvWindow.noSpeechOutput", output);
        }
        if (_receiver.Channel == CwAudioChannel.WebSdr)
        {
            yield return SdrTexts.SourceProblem(_link.LocalSdr) ?? Loc.S("freeDvWindow.kiwiStillPlays");
        }
        else if (_receiver.IsReceivingVoice)
        {
            yield return Loc.F("freeDvWindow.rigAudioMuted", side);
        }
        if (_receiver.Channel == CwAudioChannel.Sub && noSub is not null)
        {
            yield return noSub;
        }
    }

    private void ShowTransmit()
    {
        var idle = _sender.State == FreeDvSender.SenderState.Idle;
        Transmit.Content = Loc.S(idle ? "freeDvWindow.transmit" : "freeDvWindow.receive");
        Transmit.IsEnabled = _sender.State != FreeDvSender.SenderState.Finishing;
        Elapsed.IsVisible = MicMeter.IsVisible = !idle;
        _holdSpace.IsVisible = idle;
        if (_sender.TransmitStartedAt is { } start)
        {
            var elapsed = Math.Max(0, (int)(_sender.Now - start));
            const int limit = (int)FreeDvSender.MaxTransmitSeconds;
            Elapsed.Text = $"TX {elapsed / 60}:{elapsed % 60:00} / {limit / 60}:{limit % 60:00}";
            var peak = _sender.MicPeakDb;
            MicMeter.Value = Math.Clamp(1 - peak / FreeDvSender.MicFloorDb, 0, 1);
            MicMeter.Foreground = peak > -3 ? Brushes.Red : peak > -12 ? Brushes.Gold : Brushes.LimeGreen;
        }

        var problem = _sender.Message ?? (idle ? _link.BlockReason() : null) ?? _modSourceWarning;
        TransmitStatus.Text = problem ?? (_settings.Callsign.Length == 0 ? Loc.S("freeDvWindow.noCallsign") : Loc.F("freeDvWindow.sendsCallsign", _settings.Callsign));
        TransmitStatus.Opacity = problem is null ? 0.7 : 1;
        if (problem is not null)
        {
            TransmitStatus.Foreground = Brushes.OrangeRed;
        }
        else
        {
            TransmitStatus.ClearValue(TextBlock.ForegroundProperty);
        }
        if (!Equals(_modSourceFor, _link.TransmitMode()))
        {
            _ = CheckModSourceAsync();
        }
    }

    /// When the transmitting mode changes, and when the window is come back to: it may
    /// have been set right meanwhile.
    internal async Task CheckModSourceAsync()
    {
        _modSourceFor = _link.TransmitMode();
        _modSourceWarning = await _link.ModSourceWarningAsync();
    }

    // Rows

    private static Row HeardRow(FreeDvHeardStation station)
    {
        var row = new Row(HeardColumns, header: false,
            station.TimeUtc.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            station.Callsign,
            station.SnrDb is { } snr ? $"{Math.Round(snr):0} dB" : "—",
            station.FrequencyHz is { } hz ? Recordings.Label(hz, "") : "—",
            station.FromFile ? Loc.S("freeDvWindow.fromFile") : station.Channel.Title());
        row.Cell(1).FontWeight = FontWeight.SemiBold;
        return row;
    }

    private class Row : Grid
    {
        public Row(string columns, bool header, params string[] cells)
        {
            ColumnDefinitions = new ColumnDefinitions(columns);
            ColumnSpacing = 8;
            Height = 26;
            Margin = new Thickness(0, 0, 20, 0);
            Background = Brushes.Transparent;
            foreach (var (column, cell) in cells.Index())
            {
                var text = new TextBlock
                {
                    Text = cell, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                    FontWeight = header ? FontWeight.SemiBold : FontWeight.Normal,
                };
                SetColumn(text, column);
                Children.Add(text);
            }
        }

        public TextBlock Cell(int column) => (TextBlock)Children[column];
    }

    /// A station of FreeDV Reporter's; a double click or its menu tunes MAIN there.
    private sealed class StationRow : Row
    {
        private readonly MenuItem _tune = new();
        private FreeDvReporterStation? _shown;

        public StationRow(Action tune) : base(StationColumns, header: false, "", "", "", "", "", "", "")
        {
            Cell(0).FontWeight = FontWeight.SemiBold;
            DoubleTapped += (_, _) => tune();
            _tune.Click += (_, _) => tune();
            ContextMenu = new ContextMenu { Items = { _tune } };
        }

        public void Show(FreeDvReporterStation station)
        {
            if (station == _shown)
            {
                return;
            }
            _shown = station;
            var mode = station.Mode ?? (station.ReceiveOnly ? "RX" : "—");
            var hz = station.FrequencyHz is { } value ? Recordings.Label(value, "") : null;
            foreach (var (column, text) in new[]
            {
                station.Callsign, station.GridSquare, hz ?? "—", station.Transmitting ? $"{mode}  TX" : mode,
                station.LastHeardCallsign is { } call ? station.LastHeardSnr is { } snr ? $"{call} {Math.Round(snr):0} dB" : call : "",
                station.Message, station.LastUpdateUtc?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "",
            }.Index())
            {
                Cell(column).Text = text;
            }
            if (station.Transmitting)
            {
                Cell(3).Foreground = Brushes.Red;
            }
            else
            {
                Cell(3).ClearValue(TextBlock.ForegroundProperty);
            }
            Cell(3).FontWeight = station.Transmitting ? FontWeight.Bold : FontWeight.Normal;
            _tune.IsEnabled = hz is not null;
            _tune.Header = hz is null ? "—" : Loc.F("freeDvWindow.tuneMain", hz);
            var tip = string.Join("\n", new[] { station.Message, hz is null ? "" : (string)_tune.Header }.Where(t => t.Length > 0));
            ToolTip.SetTip(this, tip.Length == 0 ? null : tip);
        }
    }
}
