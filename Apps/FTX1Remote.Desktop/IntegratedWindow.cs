using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FTX1Remote.Desktop.Audio;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// What the Integrated View asks the main window for.
public sealed record IntegratedActions
{
    public required Action Press { get; init; }
    public required Action Release { get; init; }
    public required Action<bool> SetTransmitEnabled { get; init; }
    public required Action ShowSettings { get; init; }
    public required Action ShowRecordings { get; init; }
    public required Action PauseChanged { get; init; }
}

/// One transceiver made of two: the operator's own SDR receives, the radio transmits. The SDR
/// window's view with the link between the two and the radio's filter under it, and the radio's
/// transmit side on the right. What it does is Core's IntegratedModel; keying, the gate and the
/// microphone are the main window's. The space bar is PTT too, except in a text box.
public sealed class IntegratedWindow : Window
{
    private readonly RigSession _session;
    private readonly IntegratedActions _actions;
    private bool _updating;
    private bool _spaceDown;

    public IntegratedModel Model { get; }

    internal Button Connect { get; } = new() { MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
    internal ComboBox Receiver { get; } = new() { ItemsSource = new[] { Loc.S("integrated.receiver.auto"), "KiwiSDR", "RTL-SDR" }, VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock Status { get; } = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 2, VerticalAlignment = VerticalAlignment.Center };
    internal Button OpenSettings { get; } = new() { Content = Loc.S("integrated.openSettings") };
    private readonly Light _radio = new("FTX-1");
    internal Light Kiwi { get; } = new("KiwiSDR");
    internal Light Rtl { get; } = new("RTL-SDR");
    internal SdrPanel Panel { get; }

    // The link
    internal FrequencyDisplay Transmits { get; } = new(28) { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _transmitsName = new() { Text = "TX", FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
    internal Dictionary<IntegratedLinkMode, ToggleButton> Links { get; } = [];
    internal TextBox Offset { get; } = new() { Width = 110, VerticalAlignment = VerticalAlignment.Center };
    internal Button OffsetDown { get; } = SdrPanel.Small("−", "−1 kHz");
    internal Button OffsetUp { get; } = SdrPanel.Small("+", "+1 kHz");
    private readonly StackPanel _offset;
    internal Button TransmitHere { get; } = new() { Content = Loc.S("integrated.txToRx") };
    internal TextBlock LinkNote { get; } = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    internal FilterView Filter { get; }

    // The transmit side
    internal SMeter Meter { get; }
    internal ComboBox BandBox { get; } = new() { ItemsSource = BandPlan.All.Select(band => band.Name).ToArray(), HorizontalAlignment = HorizontalAlignment.Stretch };
    internal ComboBox ModeBox { get; } = new() { ItemsSource = Enum.GetValues<RigMode>().Select(mode => mode.DisplayName()).ToArray(), HorizontalAlignment = HorizontalAlignment.Stretch };
    internal Button Tune { get; } = new() { Content = "TUNE", MinWidth = 82, HorizontalContentAlignment = HorizontalAlignment.Center };
    internal TextBlock Side { get; } = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly CommitSlider _power;
    internal Slider Power => _power.Slider;
    internal TextBlock PowerText { get; } = new() { HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Button _powerDown = SdrPanel.Small("−", Loc.S("mainWindow.decreaseRFPowerBy")), _powerUp = SdrPanel.Small("+", Loc.S("mainWindow.increaseRFPowerBy"));
    private readonly TextBlock _mode = new() { Opacity = 0.7, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    internal MenuGridView Settings { get; }
    internal ToggleButton Enable { get; } = new() { Content = Loc.S("mainWindow.enableTransmit"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
    internal Border Ptt { get; } = new() { Padding = new Thickness(16, 12), CornerRadius = new CornerRadius(6) };
    internal TextBlock PttText { get; } = new() { FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    internal TextBlock Blocked { get; } = new() { FontSize = 12, Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
    internal TextBlock Message { get; } = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };

    public IntegratedWindow(IntegratedModel model, RigSession session, DesktopSettings settings, RigAudio audio, MenuHost menu, IntegratedActions actions)
    {
        (Model, _session, _actions) = (model, session, actions);
        Title = Loc.S("integrated.title");
        (Width, Height, MinWidth, MinHeight) = (1280, 860, 940, 460);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormPanel.FitScreen(this);

        Meter = new SMeter(sub: false, settings.IntegratedMeter, selection =>
        {
            settings.IntegratedMeter = selection;
            settings.Save();
        }) { MaxWidth = 270 };
        _power = new CommitSlider((int)(RigState.MinimumPowerLevel * 100), 100, 1, double.NaN, "RF POWER",
            () => session.State.PowerLevel is { } level ? (int)Math.Round(level * 100) : null,
            watts => PowerText.Text = $"{watts} W", watts => _ = session.SetPowerLevelAsync(watts / 100.0));
        Filter = new FilterView(session.Filter, mainOnly: true);
        Settings = new MenuGridView(session.Menu, menu, () => (session.Transmitter.Mode, session.Transmitter.IsC4fm));

        _offset = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { OffsetDown, Offset, OffsetUp } };
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var (mode, text) in new[]
        {
            (IntegratedLinkMode.Locked, Loc.S("integrated.link.locked")), (IntegratedLinkMode.Offset, Loc.S("integrated.link.offset")),
            (IntegratedLinkMode.Free, Loc.S("integrated.link.free")),
        })
        {
            var button = Links[mode] = new ToggleButton { Content = text };
            button.Click += (_, _) =>
            {
                Model.LinkMode = mode;
                Refresh();   // the pressed one stays down
            };
            links.Children.Add(button);
        }
        var digits = new Border
        {
            Background = Brushes.Black, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _transmitsName, Transmits } },
        };
        Panel = new SdrPanel(model.Sdr, settings, audio, Describe, () => Model.Receiver == SdrReceiver.RtlSdr,
            first: SdrPanel.Line(digits, links, _offset, TransmitHere, LinkNote),
            last: new StackPanel { Spacing = 6, Children = { Heading("integrated.filter"), Filter } });
        Panel.RecordingsRequested += actions.ShowRecordings;
        Panel.PauseChanged += actions.PauseChanged;

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,Auto,*,Auto"), ColumnSpacing = 10 };
        Add(top, [Connect, _radio, Kiwi, Rtl, Receiver, Status, OpenSettings], Grid.SetColumn);
        var transmit = TransmitSide();
        Grid.SetColumn(transmit, 1);
        var middle = new Grid { ColumnDefinitions = new ColumnDefinitions("*,290"), ColumnSpacing = 12, Children = { Panel, transmit } };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 8, Margin = new Thickness(12) };
        Add(root, [top, middle], Grid.SetRow);
        Content = root;

        Wire();
        Refresh();
        ShowRig();
        Model.Changed += Refresh;
        _session.Changed += OnRigChanged;
        Closed += (_, _) =>
        {
            Model.Changed -= Refresh;
            _session.Changed -= OnRigChanged;
            Panel.Close();
            Model.Close();   // gives the receiver back
        };
    }

    /// PTT, its lock and why it is refused stay in view; the rest scrolls.
    private Grid TransmitSide()
    {
        var band = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 8 };
        Add(band, [BandBox, ModeBox], Grid.SetColumn);
        var name = new TextBlock { Text = "RF POWER", FontSize = 12, FontWeight = FontWeight.SemiBold };
        var power = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
        Add(power, [_powerDown, Power, _powerUp], Grid.SetColumn);
        var scrolls = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Heading("integrated.transmit"), Meter, band, SdrPanel.Line(Tune, Side),
                new Panel { Children = { name, PowerText } }, power,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Heading("integrated.txSettings"), _mode } }, Settings,
            },
        };
        Ptt.Child = PttText;
        var side = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 8 };
        Add(side,
        [
            new ScrollViewer { Content = scrolls, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, AllowAutoHide = false, Padding = new Thickness(0, 0, 14, 0) },
            new StackPanel { Spacing = 6, Children = { Message, Blocked, Enable, Ptt } },
        ], Grid.SetRow);
        return side;
    }

    private void Wire()
    {
        ToolTip.SetTip(Connect, Loc.S("integrated.connectHelp"));
        Connect.Click += (_, _) =>
        {
            if (Model.IsLive)
            {
                Model.Disconnect();
            }
            else
            {
                Model.Connect();
            }
        };
        ToolTip.SetTip(Receiver, Loc.S("integrated.receiverHelp"));
        AutomationProperties.SetName(Receiver, Loc.S("integrated.receiver"));
        Receiver.SelectionChanged += (_, _) => ByHand(() => Model.Choice = (SdrReceiverChoice)Math.Max(0, Receiver.SelectedIndex));
        OpenSettings.Click += (_, _) => _actions.ShowSettings();

        ToolTip.SetTip(Offset, Loc.S("integrated.offsetFieldHelp"));
        AutomationProperties.SetName(Offset, Loc.S("integrated.offsetKHz"));
        Offset.InnerRightContent = new TextBlock { Text = "kHz", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        Offset.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Model.SetOffset(Offset.Text);
                Offset.Text = Model.OffsetText;
                Offset.SelectAll();
            }
        };
        Offset.LostFocus += (_, _) => Offset.Text = Model.OffsetText;
        OffsetDown.Click += (_, _) => Model.SetOffset(Model.OffsetHz - 1_000);
        OffsetUp.Click += (_, _) => Model.SetOffset(Model.OffsetHz + 1_000);
        ToolTip.SetTip(TransmitHere, Loc.S("integrated.txToRxHelp"));
        TransmitHere.Click += (_, _) => Model.TransmitOnReceive();

        AutomationProperties.SetName(BandBox, Loc.S("common.band"));
        AutomationProperties.SetName(ModeBox, Loc.S("common.mode"));
        BandBox.SelectionChanged += (_, _) => ByHand(() =>
        {
            if (BandBox.SelectedItem is string name && BandPlan.BandNamed(name) is { } band)
            {
                _ = _session.SetBandAsync(band);
            }
        });
        ModeBox.SelectionChanged += (_, _) => ByHand(() =>
        {
            if (ModeBox.SelectedIndex >= 0)
            {
                Model.SelectMode(Enum.GetValues<RigMode>()[ModeBox.SelectedIndex]);
            }
        });
        Tune.Click += async (_, _) => await _session.ToggleTuneAsync();
        ToolTip.SetShowOnDisabled(Tune, true);
        _powerDown.Click += (_, _) => Power.Value--;
        _powerUp.Click += (_, _) => Power.Value++;
        Enable.IsCheckedChanged += (_, _) => ByHand(() =>
        {
            _actions.SetTransmitEnabled(Enable.IsChecked == true);
            ShowTransmit();   // as it is, if it couldn't be changed
        });

        AutomationProperties.SetName(Ptt, Loc.S("mainWindow.pushToTalk"));
        Ptt.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(Ptt).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                // The release comes here even if it happens outside the window.
                e.Pointer.Capture(Ptt);
                _actions.Press();
            }
        };
        Ptt.PointerReleased += (_, _) => _actions.Release();
        Ptt.PointerCaptureLost += (_, _) => _actions.Release();
        // Taken before the focused button would be pressed by it.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        // The key's or the button's release may go to another window.
        Deactivated += (_, _) => LetGo();
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        // Not in an open menu or list, which are windows of their own.
        if (e is { Key: Key.Space, KeyModifiers: KeyModifiers.None } && e.Source is not TextBox && e.Source is Visual source && GetTopLevel(source) == this)
        {
            e.Handled = true;
            if (!_spaceDown)
            {
                _spaceDown = true;
                _actions.Press();
            }
        }
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && _spaceDown)
        {
            e.Handled = true;
            LetGo();
        }
    }

    private void LetGo()
    {
        _spaceDown = false;
        _actions.Release();
    }

    private void ByHand(Action take)
    {
        if (!_updating)
        {
            take();
        }
    }

    // What it shows

    /// The SDR or the link between the two changed.
    internal void Refresh()
    {
        _updating = true;
        var connected = Model.Sdr.State == LocalSdrModel.ConnectionState.Connected;
        Connect.Content = Loc.S(Model.IsLive ? "common.disconnect" : "common.connect");
        Connect.Classes.Set("accent", !Model.IsLive);
        (Kiwi.IsVisible, Rtl.IsVisible) = (Model.HasKiwi, Model.HasRtl);
        // One at a time.
        Kiwi.Show(connected && !Model.Sdr.IsRtl);
        Rtl.Show(connected && Model.Sdr.IsRtl);
        Receiver.IsVisible = Model is { HasKiwi: true, HasRtl: true };
        Receiver.SelectedIndex = (int)Model.Choice;
        var failed = Model.Sdr.State == LocalSdrModel.ConnectionState.Failed;
        Status.Text = StatusText();
        ToolTip.SetTip(Status, Status.Text);
        if (failed || Model.WasTakenOver)
        {
            Status.Foreground = Brushes.OrangeRed;
        }
        else
        {
            Status.ClearValue(TextBlock.ForegroundProperty);
        }
        OpenSettings.IsVisible = failed;

        foreach (var (mode, button) in Links)
        {
            button.IsChecked = mode == Model.LinkMode;
            ToolTip.SetTip(button, Loc.S(mode switch
            {
                IntegratedLinkMode.Locked => "integrated.linkedHelp",
                IntegratedLinkMode.Offset => "desktopIntegrated.offsetHelp",
                _ => "desktopIntegrated.freeHelp",
            }));
        }
        _offset.IsVisible = Model.LinkMode == IntegratedLinkMode.Offset;
        TransmitHere.IsVisible = Model.LinkMode == IntegratedLinkMode.Free;
        if (!Offset.IsFocused)
        {
            Offset.Text = Model.OffsetText;
        }
        _updating = false;
        ShowLink();
        Panel.Refresh();
    }

    private string StatusText() => Model.Sdr.State switch
    {
        LocalSdrModel.ConnectionState.Connecting => Loc.F("localSdr.status.connecting", Model.ReceiverName),
        LocalSdrModel.ConnectionState.Connected => Loc.F("localSdr.status.connected", Model.Sdr.ConnectedHostPort,
            Model.Sdr.SampleRate.ToString("F1", CultureInfo.InvariantCulture)),
        LocalSdrModel.ConnectionState.Failed => Describe(Model.Sdr.Error),
        _ => Model.Sdr.IsLoadingPassword ? Loc.S("localSdr.status.readingPassword")
            : Model.WasTakenOver ? Loc.S("integrated.takenOver")
            : Loc.F("integrated.receiverAt", Model.ReceiverName, Model.ReceiverHost),
    };

    private static string Describe(KiwiSdrError? error) => error?.Kind switch
    {
        KiwiErrorKind.InvalidHost => Loc.S("desktopSdr.noHost"),
        KiwiErrorKind.BadPassword => Loc.S("desktopSdr.badPassword"),
        _ => SdrTexts.Message(error),
    };

    private void OnRigChanged(RigChange change)
    {
        switch (change)
        {
            case RigChange.PowerMeter or RigChange.Filter:
                break;
            case RigChange.Meters:
                ShowMeter();
                break;
            case RigChange.PollDone:
                Filter.Refresh();
                break;
            default:
                ShowRig();
                break;
        }
    }

    private void ShowRig()
    {
        Model.OnRigState();
        var state = _session.State;
        var usable = _session.IsConnected && !_session.LinkLost && !_session.RigSilent;
        _radio.Show(usable);
        ShowLink();
        ShowMeter();
        ShowTransmit();
        Filter.Refresh();

        _updating = true;
        BandBox.SelectedItem = _session.ShownFrequencyHz(sub: false) is { } hz ? BandPlan.BandContaining(hz)?.Name : null;
        ModeBox.SelectedIndex = _session.IsConnected && state.MainIsC4fm != true && state.Mode is { } mode ? Array.IndexOf(Enum.GetValues<RigMode>(), mode) : -1;
        BandBox.IsEnabled = VfoBox.CanTune(_session, sub: false);
        ModeBox.IsEnabled = usable;
        var level = _session.IsConnected ? state.PowerLevel : null;
        _power.SetFromRig(level is { } known ? (int)Math.Round(known * 100) : null, idle: 5);
        if (!_power.IsDragging)
        {
            PowerText.Text = level is null ? "—" : $"{Power.Value:0} W";
        }
        Power.IsEnabled = _powerDown.IsEnabled = _powerUp.IsEnabled = usable && level is not null;
        _updating = false;
        Side.Text = Loc.S(_session.SplitOn == true ? "integrated.txSplit" : _session.TxSideSub == true ? "integrated.txSub" : "integrated.txMain");
        var transmitter = _session.Transmitter;
        _mode.Text = transmitter.IsC4fm ? "C4FM" : transmitter.Mode?.DisplayName() ?? "—";
        Settings.Refresh();
    }

    private void ShowLink()
    {
        var hz = Model.TransmitHz;
        Transmits.Show(hz, canTune: false);
        _transmitsName.Foreground = Model.IsKeyed ? Brushes.Red : Brushes.Gray;
        Panel.View.ShowTransmit(hz is { } known ? (known, Model.IsKeyed) : null, Model.TransmitMoved);
        var problem = Model.LinkProblem;
        LinkNote.Text = problem ?? Model.LinkMode switch
        {
            IntegratedLinkMode.Locked => Loc.S("integrated.link.lockedDetail"),
            IntegratedLinkMode.Offset => Loc.S("integrated.link.offsetDetail"),
            _ => Model.TransmitRefusal() ?? Loc.S("desktopIntegrated.freeDetail"),
        };
        LinkNote.Foreground = problem is null ? Brushes.Gray : Brushes.OrangeRed;
    }

    private void ShowMeter()
    {
        var state = _session.State;
        var onSub = _session.SplitOn != true && _session.TxSideSub == true;
        Meter.Update(!_session.IsConnected ? null : onSub ? state.SubSmeterDb : state.SmeterDb, _session.MeterReadings, _session.IsConnected && state.Ptt);
    }

    internal void ShowTransmit()
    {
        var reason = _session.IsConnected ? _session.TransmitBlockReason(TransmitAction.PttOn) : Loc.S("common.notConnected");
        MainWindow.ShowPtt(Ptt, PttText, Model.IsKeyed, reason, Loc.S("integrated.pttHelp"));
        MainWindow.ShowTune(Tune, _session);
        Blocked.Text = reason;
        Blocked.IsVisible = reason is not null && !Model.IsKeyed;
        _updating = true;
        Enable.IsChecked = _session.TransmitEnabled;
        _updating = false;
        ToolTip.SetTip(Enable, MainWindow.EnableTransmitHelp(_session));
    }

    /// The main window's line for what was refused or went wrong.
    internal void Say(string message)
    {
        Message.Text = message;
        Message.IsVisible = message.Length > 0;
    }

    // Parts

    private static void Add(Grid grid, Control[] controls, Action<Control, int> place)
    {
        foreach (var (at, control) in controls.Index())
        {
            place(control, at);
            grid.Children.Add(control);
        }
    }

    private static TextBlock Heading(string key) => new() { Text = Loc.S(key), FontWeight = FontWeight.SemiBold };

    /// Green while that radio is there.
    internal sealed class Light : StackPanel
    {
        private readonly Ellipse _dot = new() { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center };
        internal bool IsOn { get; private set; }

        public Light(string name)
        {
            (Orientation, Spacing) = (Orientation.Horizontal, 5);
            Children.AddRange([_dot, new TextBlock { Text = name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }]);
            Show(false);
        }

        public void Show(bool on)
        {
            IsOn = on;
            _dot.Fill = on ? Brushes.LimeGreen : Brushes.Red;
        }
    }
}
