using System.Globalization;
using System.Runtime.InteropServices;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;
using FTX1RemoteWindows.Settings;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace FTX1RemoteWindows.Controls;

/// What the Integrated View needs from the main window (MainWindow.Integrated.cs).
public interface IIntegratedRigHost
{
    RigState State { get; }
    bool IsConnected { get; }
    RigctldClient? Client { get; }
    /// Set in Hub mode, in place of the client (RigMenuControls.HubSend).
    Action<RigCommand, Action>? HubSend { get; }
    MenuGrid MainGrid { get; }
    MeterReadings MeterReadings { get; }
    bool SplitOn { get; }
    /// TX:SUB without split.
    bool TransmitsOnSub { get; }
    bool TransmitEnabled { get; }
    bool IsTuning { get; }
    int TuneSecondsLeft { get; }
    bool IsTransmittingFromThisPc { get; }
    TransmitSignal Transmitter { get; }
    string? PttBlockReason { get; }
    string? TuneBlockReason { get; }
    Task SetTransmitEnabledAsync(bool enabled);
    Task ToggleTuneAsync();
    Task SetBandAsync(Band band);
    Task SetMainModeAsync(RigMode mode);
    /// The transmitting VFO: MAIN, or SUB/split's TX VFO.
    Task SetTransmitFrequencyAsync(long hz);
    void KeepFilterOnMain();
    Task PressPttAsync();
    Task ReleasePttAsync();
}

/// How the Integrated View's receive (Kiwi) and transmit (rig) frequencies
/// move — the Mac's IntegratedLinkMode. Saved as AppSettings.Integrated.LinkMode.
public enum IntegratedLinkMode { Locked, Offset, Free }

/// The Integrated View — the Mac's Tools → Integrated View (IntegratedView.swift):
/// one transceiver made of two radios, the operator's own SDR (Settings →
/// Devices) receiving and the FTX-1 transmitting. The receiver is the KiwiSDR
/// or the RTL-SDR (SdrReceiverChoice: by default the Kiwi up to 30 MHz, the
/// RTL-SDR above, by the rig's MAIN frequency); one LocalSdrModel drives
/// either, and after Connect a band change moves the session to the other.
/// "Kiwi" below means whichever is receiving. The Kiwi's dial is the
/// receive frequency, the rig's transmitting VFO the transmit frequency, a red
/// marker on the waterfall. Locked and Offset run the Kiwi model's own rig link
/// (Follow + Tune rig, never saved — LocalSdrModel.LockedRigLink — with
/// RigOffsetHz for Offset); Free turns the link off, and Alt-click or dragging
/// the TX marker moves TX. Entering a linked mode keeps TX and moves RX to it.
///
/// Windows layout: the SDR window's native panel (waterfall, meter, audio,
/// spots, receiver) in the middle with the link strip and the rig's MAIN
/// filter block under it, and the Transmit column on the right (TX meter, band,
/// mode, hold-to-talk PTT, TUNE, RF POWER, Enable Transmit, and the transmit
/// settings for the transmitting mode). The space bar is PTT while the window
/// has the keyboard (not while typing in a field). Its own SDR session, never
/// at the same time as the SDR window's (LocalSdrModel.TakenOver). Connects only
/// on Connect; closing the window disconnects.
public sealed class IntegratedWindow : Window
{
    public const int MaxOffsetHz = 100_000;

    private readonly IIntegratedRigHost _host;
    public LocalSdrModel Model { get; }
    private readonly LocalSdrPanel _panel;
    private readonly FilterPanel _filter;
    private readonly MenuGrid _transmitGrid;
    private readonly Grid _root = new();

    // Top bar
    private readonly Ellipse _rigDot = new() { Width = 8, Height = 8 };
    private readonly Ellipse _kiwiDot = new() { Width = 8, Height = 8 };
    private readonly Ellipse _rtlDot = new() { Width = 8, Height = 8 };
    private FrameworkElement? _kiwiPill;
    private FrameworkElement? _rtlPill;
    private readonly SelectorBar _receiverBar = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _connectButton = new();
    private readonly TextBlock _kiwiStatusText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private string? _takeoverNote;

    // Receiver
    private SdrReceiverChoice _receiverChoice;
    /// The rig's MAIN frequency is above the KiwiSDR's range; null until read.
    private bool? _rigAboveKiwi;
    /// Connect was pressed (and not Disconnect since): a band change may move
    /// the session to the other receiver.
    private bool _sessionWanted;
    /// The address last connected to.
    private string _targetHost = "";
    private string _scheduledHost = "";
    private readonly DispatcherQueueTimer _switchTimer;

    // Link strip
    private readonly TextBlock _txText = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, TextAlignment = TextAlignment.Right };
    private readonly Border _txBorder = new() { Width = 210, Height = 50, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.5), Padding = new Thickness(10, 0, 10, 0) };
    private VfoDigits? _txDigits;
    private readonly TextBlock _txLabel = new() { Text = "TX", FontWeight = FontWeights.Bold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly SelectorBar _linkBar = new();
    private readonly StackPanel _offsetControls = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _offsetBox = new() { Width = 80, FontFamily = new FontFamily("Consolas"), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _txToRxButton = new() { Content = Loc.S("integrated.txToRx"), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _linkNoteText = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private bool _offsetFocused;

    // Transmit column
    private readonly SMeter _meter = new(isSub: false) { Width = 266 };
    private readonly ComboBox _bandBox = new() { MinWidth = 100 };
    private readonly ComboBox _modeBox = new() { MinWidth = 100 };
    private readonly Border _pttButton = new() { Height = 56, CornerRadius = new CornerRadius(10) };
    private readonly TextBlock _pttText = new() { Text = "PTT", FontSize = 18, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _tuneButton = new() { Content = "TUNE", MinWidth = 80 };
    private readonly TextBlock _txSideText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _powerText = new() { FontFamily = new FontFamily("Consolas"), HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Slider _powerSlider = new() { Minimum = RigState.MinimumPowerLevel * 100, Maximum = 100, StepFrequency = 1 };
    private readonly Button _powerDown = new() { Content = new FontIcon { Glyph = "", FontSize = 12 } };
    private readonly Button _powerUp = new() { Content = new FontIcon { Glyph = "", FontSize = 12 } };
    private readonly ToggleSwitch _transmitSwitch = new() { OnContent = Loc.S("mainWindow.enableTransmit"), OffContent = Loc.S("mainWindow.enableTransmit") };
    private readonly TextBlock _blockText = new() { FontSize = 12, Foreground = new SolidColorBrush(Colors.Orange), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _txModeText = new() { FontFamily = new FontFamily("Consolas"), FontSize = 12, Foreground = new SolidColorBrush(Colors.Gray) };
    private readonly TextBlock _statusText = new() { FontSize = 12, Foreground = new SolidColorBrush(Colors.Gray), TextWrapping = TextWrapping.Wrap };

    private IntegratedLinkMode _linkMode;
    private int _offsetHz;
    private bool _suppress;
    private bool _powerDragging;
    private bool _pttPointerDown;
    private bool _spaceDown;
    private RigctldClient? _client;
    private Action<RigCommand, Action>? _hubSend;
    private readonly DispatcherQueueTimer _readTimer;
    private readonly DispatcherQueueTimer _txThrottle;
    private long? _queuedTx;
    private long _lastTxSendMs;

    public IntegratedWindow(IIntegratedRigHost host, LocalSdrModel model)
    {
        _host = host;
        Model = model;
        Title = Loc.S("integrated.title");
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(1420 * scale), (int)(960 * scale)));

        _receiverChoice = SdrReceiverChoiceExtensions.FromRawValue(AppSettings.Integrated.Receiver);
        // Settled for a second, so a memory scan hopping between bands doesn't
        // reconnect at each hop.
        _switchTimer = DispatcherQueue.CreateTimer();
        _switchTimer.Interval = TimeSpan.FromSeconds(1);
        _switchTimer.IsRepeating = false;
        _switchTimer.Tick += (_, _) => SwitchReceiver();
        _panel = new LocalSdrPanel(model, () => Loc.F("integrated.receiverAt", ReceiverName, ReceiverHost),
                                   () => ReceiverName);
        _filter = new FilterPanel(new RigFilterControls(host.State) { IsTransmitting = () => host.IsTransmittingFromThisPc });
        _filter.Controls.StatusMessage += message => _statusText.Text = message;
        _transmitGrid = MenuGrid.TransmitSettings(new RigMenuControls(host.State), () => (host.Transmitter.Mode, host.Transmitter.IsC4fm));
        _transmitGrid.Controls.GateReason = action => host.MainGrid.Controls.GateReason?.Invoke(action) ?? Loc.S("transmitGate.transmitDisabled");
        _transmitGrid.Controls.BeforeTransmitAsync = host.MainGrid.Controls.BeforeTransmitAsync;
        _transmitGrid.Controls.StatusMessage += message => _statusText.Text = message;
        _transmitGrid.ValueColor = host.MainGrid.ValueColor;

        var saved = AppSettings.Integrated;
        _linkMode = saved.LinkMode switch { "offset" => IntegratedLinkMode.Offset, "free" => IntegratedLinkMode.Free, _ => IntegratedLinkMode.Locked };
        _offsetHz = Math.Clamp(saved.OffsetHz, -MaxOffsetHz, MaxOffsetHz);

        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.Children.Add(BuildTopBar());
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(310) });
        body.Children.Add(BuildCenter());
        var transmit = BuildTransmitColumn();
        Grid.SetColumn(transmit, 1);
        body.Children.Add(transmit);
        Grid.SetRow(body, 1);
        _root.Children.Add(body);
        Content = _root;

        _readTimer = DispatcherQueue.CreateTimer();
        _readTimer.Interval = TimeSpan.FromSeconds(10);
        _readTimer.Tick += (_, _) =>
        {
            if (_client is { } client)
            {
                _ = _transmitGrid.Controls.RefreshFromRigAsync(client);
            }
        };
        _readTimer.Start();
        _txThrottle = DispatcherQueue.CreateTimer();
        _txThrottle.Interval = TimeSpan.FromMilliseconds(100);
        _txThrottle.IsRepeating = false;
        _txThrottle.Tick += (_, _) => SendQueuedTx();

        // Space bar = PTT (handled events too, so a focused button doesn't eat it).
        _root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown), true);
        _root.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler(OnKeyUp), true);
        Activated += (_, e) =>
        {
            // A key-up can't arrive once another window has the keyboard.
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                ReleasePtt();
            }
        };
        Closed += (_, _) =>
        {
            ReleasePtt();
            _readTimer.Stop();
            _txThrottle.Stop();
            _switchTimer.Stop();
            _sessionWanted = false;
            Model.Changed -= OnModelChanged;
            Model.TakenOver -= OnTakenOver;
            _panel.Shutdown();
            Model.Disconnect();
        };

        Model.Changed += OnModelChanged;
        Model.TakenOver += OnTakenOver;
        ApplyTheme();
        ApplyLink();
        host.KeepFilterOnMain();
        OnRigState();
        UpdateReceiver();
        OnModelChanged();
    }

    public void ApplyTheme()
    {
        ThemeEngine.ApplyTo(_root);
        _root.Background = ThemeEngine.WindowBackground;
        _panel.ApplyTheme();
        _meter.ApplyStyle();
        var (vfo, font) = VfoDigits.Effective();
        _txBorder.Background = ThemeEngine.ToBrush(vfo.Background);
        _txDigits?.Apply(vfo, font);
        _transmitGrid.ValueColor = _host.MainGrid.ValueColor;
        UpdateTxBorder();
    }

    public void SetFilterSpectrum(float[] spectrum) => _filter.SetSpectrum(spectrum);

    // MARK: Layout

    private FrameworkElement BuildTopBar()
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Padding = new Thickness(14, 8, 14, 8) };
        bar.Children.Add(Pill("FTX-1", _rigDot));
        _kiwiPill = Pill("KiwiSDR", _kiwiDot);
        _rtlPill = Pill("RTL-SDR", _rtlDot);
        bar.Children.Add(_kiwiPill);
        bar.Children.Add(_rtlPill);
        foreach (var (choice, title) in new[]
                 {
                     (SdrReceiverChoice.Auto, Loc.S("integrated.receiver.auto")),
                     (SdrReceiverChoice.KiwiSdr, "KiwiSDR"),
                     (SdrReceiverChoice.RtlSdr, "RTL-SDR"),
                 })
        {
            var item = new SelectorBarItem { Text = title, Tag = choice };
            _receiverBar.Items.Add(item);
            if (choice == _receiverChoice)
            {
                _receiverBar.SelectedItem = item;
            }
        }
        AutomationProperties.SetName(_receiverBar, Loc.S("integrated.receiver"));
        ToolTipService.SetToolTip(_receiverBar, Loc.S("integrated.receiverHelp"));
        _receiverBar.SelectionChanged += (_, _) =>
        {
            if (_receiverBar.SelectedItem is { Tag: SdrReceiverChoice choice } && choice != _receiverChoice)
            {
                _receiverChoice = choice;
                AppSettings.Integrated.Receiver = choice.RawValue();
                AppSettings.SaveIntegrated();
                UpdateReceiver();
            }
        };
        bar.Children.Add(_receiverBar);
        ToolTipService.SetToolTip(_connectButton, Loc.S("integrated.connectHelp"));
        _connectButton.Click += (_, _) =>
        {
            if (Model.IsConnected || Model.IsLoadingPassword)
            {
                Disconnect();
            }
            else
            {
                _takeoverNote = null;
                _sessionWanted = true;
                StartSession(ReceiverHost);
            }
        };
        bar.Children.Add(_connectButton);
        bar.Children.Add(_kiwiStatusText);
        return bar;
    }

    private static FrameworkElement Pill(string title, Ellipse dot)
    {
        dot.VerticalAlignment = VerticalAlignment.Center;
        return new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 3, 8, 3),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(40, 128, 128, 128)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children = { dot, new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.Bold } },
            },
        };
    }

    private FrameworkElement BuildCenter()
    {
        var center = new Grid { RowSpacing = 6 };
        center.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        center.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        center.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        center.Children.Add(_panel);
        var strip = BuildLinkStrip();
        Grid.SetRow(strip, 1);
        center.Children.Add(strip);
        var filter = new StackPanel { Spacing = 6, Padding = new Thickness(14, 0, 14, 12) };
        filter.Children.Add(new TextBlock { Text = Loc.S("integrated.filter"), FontSize = 12, FontWeight = FontWeights.SemiBold });
        filter.Children.Add(_filter);
        Grid.SetRow(filter, 2);
        center.Children.Add(filter);
        return center;
    }

    private FrameworkElement BuildLinkStrip()
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Padding = new Thickness(14, 0, 14, 0) };
        var digits = new Grid();
        digits.Children.Add(_txText);
        var box = new Grid { ColumnSpacing = 8 };
        box.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        box.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        box.Children.Add(_txLabel);
        // Nine digits (V/UHF) shrink to fit the box.
        var fit = new Viewbox { Child = digits, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(fit, 1);
        box.Children.Add(fit);
        _txBorder.Child = box;
        _txDigits = new VfoDigits(_txText, digits);
        strip.Children.Add(_txBorder);

        foreach (var (mode, key) in new[]
                 {
                     (IntegratedLinkMode.Locked, "integrated.link.locked"),
                     (IntegratedLinkMode.Offset, "integrated.link.offset"),
                     (IntegratedLinkMode.Free, "integrated.link.free"),
                 })
        {
            var item = new SelectorBarItem { Text = Loc.S(key), Tag = mode };
            _linkBar.Items.Add(item);
            if (mode == _linkMode)
            {
                _linkBar.SelectedItem = item;
            }
        }
        AutomationProperties.SetName(_linkBar, Loc.S("integrated.link"));
        _linkBar.SelectionChanged += (_, _) =>
        {
            if (!_suppress && _linkBar.SelectedItem is { Tag: IntegratedLinkMode mode } && mode != _linkMode)
            {
                _linkMode = mode;
                AppSettings.Integrated.LinkMode = mode.ToString().ToLowerInvariant();
                AppSettings.SaveIntegrated();
                ApplyLink();
            }
        };
        _linkBar.VerticalAlignment = VerticalAlignment.Center;
        strip.Children.Add(_linkBar);

        var minus = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, VerticalAlignment = VerticalAlignment.Center };
        var plus = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(minus, "−1 kHz");
        AutomationProperties.SetName(plus, "+1 kHz");
        minus.Click += (_, _) => SetOffset(_offsetHz - 1_000);
        plus.Click += (_, _) => SetOffset(_offsetHz + 1_000);
        ToolTipService.SetToolTip(_offsetBox, Loc.S("integrated.offsetFieldHelp"));
        AutomationProperties.SetName(_offsetBox, Loc.S("integrated.offsetKHz"));
        _offsetBox.GotFocus += (_, _) => _offsetFocused = true;
        _offsetBox.LostFocus += (_, _) =>
        {
            _offsetFocused = false;
            _offsetBox.Text = OffsetText(_offsetHz);
        };
        _offsetBox.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                var text = _offsetBox.Text.Trim().Replace(',', '.');
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var kHz))
                {
                    SetOffset((int)Math.Round(kHz * 1000));
                }
                _offsetBox.Text = OffsetText(_offsetHz);
                e.Handled = true;
            }
        };
        _offsetControls.Children.Add(minus);
        _offsetControls.Children.Add(_offsetBox);
        _offsetControls.Children.Add(new TextBlock { Text = "kHz", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        _offsetControls.Children.Add(plus);
        strip.Children.Add(_offsetControls);

        ToolTipService.SetToolTip(_txToRxButton, Loc.S("integrated.txToRxHelp"));
        _txToRxButton.Click += (_, _) => MoveTransmit(Model.FrequencyHz);
        strip.Children.Add(_txToRxButton);
        _linkNoteText.MaxWidth = 420;
        strip.Children.Add(_linkNoteText);
        _offsetBox.Text = OffsetText(_offsetHz);
        return strip;
    }

    private FrameworkElement BuildTransmitColumn()
    {
        var column = new StackPanel { Spacing = 10, Padding = new Thickness(12) };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        header.Children.Add(new TextBlock { Text = Loc.S("integrated.transmit"), FontSize = 16, FontWeight = FontWeights.SemiBold });
        header.Children.Add(new TextBlock { Text = "FTX-1", FontSize = 12, Foreground = new SolidColorBrush(Colors.Gray), VerticalAlignment = VerticalAlignment.Bottom });
        column.Children.Add(header);
        column.Children.Add(_meter);

        foreach (var band in BandPlan.All)
        {
            _bandBox.Items.Add(new ComboBoxItem { Content = band.Name, Tag = band });
        }
        foreach (var mode in Enum.GetValues<RigMode>())
        {
            _modeBox.Items.Add(new ComboBoxItem { Content = mode.DisplayName(), Tag = mode });
        }
        AutomationProperties.SetName(_bandBox, Loc.S("common.band"));
        AutomationProperties.SetName(_modeBox, Loc.S("common.mode"));
        _bandBox.SelectionChanged += (_, _) =>
        {
            if (!_suppress && _bandBox.SelectedItem is ComboBoxItem { Tag: Band band })
            {
                _ = _host.SetBandAsync(band);
            }
        };
        _modeBox.SelectionChanged += (_, _) =>
        {
            if (!_suppress && _modeBox.SelectedItem is ComboBoxItem { Tag: RigMode mode })
            {
                _ = _host.SetMainModeAsync(mode);
                // Linked, the Kiwi follows the rig; Free, it's told too.
                if (_linkMode == IntegratedLinkMode.Free && KiwiSdrModeExtensions.FromRigMode(mode) is { } kiwiMode)
                {
                    Model.SelectMode(kiwiMode);
                }
            }
        };
        column.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _bandBox, _modeBox } });

        _pttButton.Child = _pttText;
        ToolTipService.SetToolTip(_pttButton, Loc.S("integrated.pttHelp"));
        AutomationProperties.SetName(_pttButton, "PTT");
        _pttButton.PointerPressed += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse
                && !e.GetCurrentPoint(_pttButton).Properties.IsLeftButtonPressed)
            {
                return;
            }
            _pttButton.CapturePointer(e.Pointer);
            _pttPointerDown = true;
            e.Handled = true;
            PressPtt();
        };
        void Release()
        {
            if (_pttPointerDown)
            {
                _pttPointerDown = false;
                _pttButton.ReleasePointerCaptures();
                ReleasePtt();
            }
        }
        _pttButton.PointerReleased += (_, _) => Release();
        _pttButton.PointerCanceled += (_, _) => Release();
        _pttButton.PointerCaptureLost += (_, _) => Release();
        column.Children.Add(_pttButton);

        _tuneButton.Click += (_, _) => _ = _host.ToggleTuneAsync();
        column.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _tuneButton, _txSideText } });

        var powerHeader = new Grid();
        powerHeader.Children.Add(new TextBlock { Text = "RF POWER", FontSize = 12, FontWeight = FontWeights.Bold });
        powerHeader.Children.Add(_powerText);
        column.Children.Add(powerHeader);
        var powerRow = new Grid { ColumnSpacing = 6 };
        powerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        powerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        powerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        AutomationProperties.SetName(_powerSlider, "RF POWER");
        AutomationProperties.SetName(_powerDown, "−1 W");
        AutomationProperties.SetName(_powerUp, "+1 W");
        _powerDown.Click += (_, _) => StepPower(-1);
        _powerUp.Click += (_, _) => StepPower(1);
        // Sent on release (or a key press), never per pixel of drag.
        _powerSlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => _powerDragging = true), true);
        _powerSlider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
        {
            _powerDragging = false;
            SendPower();
        }), true);
        _powerSlider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) =>
        {
            if (_powerDragging)
            {
                _powerDragging = false;
                SendPower();
            }
        }), true);
        _powerSlider.ValueChanged += (_, e) =>
        {
            _powerText.Text = $"{e.NewValue:0} W";
            if (!_suppress && !_powerDragging)
            {
                SendPower();
            }
        };
        powerRow.Children.Add(_powerDown);
        Grid.SetColumn(_powerSlider, 1);
        powerRow.Children.Add(_powerSlider);
        Grid.SetColumn(_powerUp, 2);
        powerRow.Children.Add(_powerUp);
        column.Children.Add(powerRow);

        _transmitSwitch.Toggled += (_, _) =>
        {
            if (!_suppress)
            {
                _ = _host.SetTransmitEnabledAsync(_transmitSwitch.IsOn);
            }
        };
        column.Children.Add(_transmitSwitch);
        column.Children.Add(_blockText);
        column.Children.Add(new Rectangle { Height = 1, Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(60, 128, 128, 128)) });
        column.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new TextBlock { Text = Loc.S("integrated.txSettings"), FontSize = 12, FontWeight = FontWeights.SemiBold }, _txModeText },
        });
        column.Children.Add(_transmitGrid);
        column.Children.Add(_statusText);
        return new ScrollViewer { Content = column };
    }

    // MARK: Receiver

    /// The receiver to use now.
    private SdrReceiver Receiver => _receiverChoice.Receiver(
        _rigAboveKiwi is { } above ? (above ? SdrReceiverChoiceExtensions.KiwiTopHz + 1 : 1) : 0,
        AppSettings.LocalSdr.HasOwnKiwi, AppSettings.LocalSdr.HasOwnRtl,
        _targetHost.Length == 0 ? null : LocalSdrModel.IsRtlHost(_targetHost) ? SdrReceiver.RtlSdr : SdrReceiver.KiwiSdr)
        ?? SdrReceiver.KiwiSdr;

    private string ReceiverName => Receiver == SdrReceiver.RtlSdr ? "RTL-SDR" : "KiwiSDR";

    private string ReceiverHost =>
        Receiver == SdrReceiver.RtlSdr ? AppSettings.LocalSdr.SavedRtlHostPort : AppSettings.LocalSdr.SavedHostPort;

    /// After a change of choice, band or Settings: the lights, the picker, the
    /// names, and (settled for a second) the session.
    private void UpdateReceiver()
    {
        var hasKiwi = AppSettings.LocalSdr.HasOwnKiwi;
        var hasRtl = AppSettings.LocalSdr.HasOwnRtl;
        _kiwiPill!.Visibility = hasKiwi ? Visibility.Visible : Visibility.Collapsed;
        _rtlPill!.Visibility = hasRtl ? Visibility.Visible : Visibility.Collapsed;
        _receiverBar.Visibility = hasKiwi && hasRtl ? Visibility.Visible : Visibility.Collapsed;
        _panel.RefreshNames();
        _kiwiStatusText.Text = KiwiStatus();
        if (ReceiverHost != _scheduledHost)
        {
            _scheduledHost = ReceiverHost;
            _switchTimer.Stop();
            _switchTimer.Start();
        }
    }

    /// A band change (or another receiver picked) while a session is wanted.
    private void SwitchReceiver()
    {
        if (!_sessionWanted || ReceiverHost == _targetHost)
        {
            return;
        }
        // The SDR window connected meanwhile: it keeps the receiver.
        if (Model.AnotherSessionIsActive)
        {
            _sessionWanted = false;
            return;
        }
        StartSession(ReceiverHost);
    }

    private void StartSession(string hostPort)
    {
        // Connect ignores a call while a password read is under way.
        if (Model.IsLoadingPassword)
        {
            Model.Disconnect();
        }
        _targetHost = hostPort;
        _scheduledHost = hostPort;
        Model.Connect(hostPort);
        // Linked, the new session follows the rig; Free, start it there too.
        if (_linkMode == IntegratedLinkMode.Free && _host.IsConnected && _host.State.FrequencyHz > 0)
        {
            Model.SetFrequency((int)Math.Min(_host.State.FrequencyHz, int.MaxValue));
        }
        _panel.RefreshNames();
    }

    private void Disconnect()
    {
        _sessionWanted = false;
        Model.Disconnect();
    }

    /// Settings saved: a session to an address that's gone or changed ends.
    public void OnSettingsChanged()
    {
        if ((Model.IsConnected || Model.IsLoadingPassword)
            && !(AppSettings.LocalSdr.HasOwnKiwi && _targetHost == AppSettings.LocalSdr.SavedHostPort)
            && !(AppSettings.LocalSdr.HasOwnRtl && _targetHost == AppSettings.LocalSdr.SavedRtlHostPort))
        {
            Disconnect();
        }
        UpdateReceiver();
    }

    // MARK: Link

    /// Puts the Kiwi model's rig link and the marker's handler in step with
    /// the link mode. The link is turned off first and Follow back on, so TX
    /// stays where it is and RX moves to it (− the offset).
    private void ApplyLink()
    {
        Model.TuneRig = false;
        Model.FollowRig = false;
        switch (_linkMode)
        {
            case IntegratedLinkMode.Locked:
                Model.SetRigOffset(0);
                Model.FollowRig = true;
                Model.TuneRig = true;
                _panel.Waterfall.TransmitMoved = null;
                break;
            case IntegratedLinkMode.Offset:
                Model.SetRigOffset(_offsetHz);
                Model.FollowRig = true;
                Model.TuneRig = true;
                _panel.Waterfall.TransmitMoved = tx => SetOffset((int)(tx - Model.FrequencyHz));
                break;
            case IntegratedLinkMode.Free:
                Model.SetRigOffset(0);
                _panel.Waterfall.TransmitMoved = MoveTransmit;
                break;
        }
        _offsetControls.Visibility = _linkMode == IntegratedLinkMode.Offset ? Visibility.Visible : Visibility.Collapsed;
        _txToRxButton.Visibility = _linkMode == IntegratedLinkMode.Free ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(_linkBar, Loc.S(_linkMode switch
        {
            IntegratedLinkMode.Locked => "integrated.linkedHelp",
            IntegratedLinkMode.Offset => "integrated.offsetHelp",
            _ => "integrated.freeHelp",
        }));
        UpdateLinkNote();
    }

    private void SetOffset(int hz)
    {
        hz = Math.Clamp(hz, -MaxOffsetHz, MaxOffsetHz);
        if (hz == _offsetHz)
        {
            return;
        }
        _offsetHz = hz;
        AppSettings.Integrated.OffsetHz = hz;
        AppSettings.SaveIntegrated();
        if (!_offsetFocused)
        {
            _offsetBox.Text = OffsetText(hz);
        }
        if (_linkMode == IntegratedLinkMode.Offset)
        {
            Model.SetRigOffset(hz);
        }
    }

    /// Signed kHz, "." always (frequencies don't follow the locale).
    private static string OffsetText(int hz) => (hz < 0 ? "-" : "+") + SdrTexts.KHz(Math.Abs(hz));

    /// Why TX can't be moved now (Free), null if it can.
    private string? TransmitRefusal()
    {
        var state = _host.State;
        if (!_host.IsConnected)
        {
            return Loc.S("integrated.txRefused.disconnected");
        }
        if (state.Ptt)
        {
            return Loc.S("integrated.txRefused.transmitting");
        }
        if (_host.TransmitsOnSub ? state.SubVfoMemoryRaw == 11 : !_host.SplitOn && state.VfoMemoryRaw == 11)
        {
            return Loc.S("integrated.txRefused.memory");
        }
        return null;
    }

    /// Free mode: the transmitting VFO to hz, at most every 100 ms (the last
    /// always goes out).
    private void MoveTransmit(long hz)
    {
        if (hz <= 0)
        {
            return;
        }
        _queuedTx = hz;
        var elapsed = Environment.TickCount64 - _lastTxSendMs;
        if (elapsed >= 100)
        {
            _txThrottle.Stop();
            SendQueuedTx();
        }
        else if (!_txThrottle.IsRunning)
        {
            _txThrottle.Interval = TimeSpan.FromMilliseconds(100 - elapsed);
            _txThrottle.Start();
        }
    }

    private void SendQueuedTx()
    {
        if (_queuedTx is not { } hz)
        {
            return;
        }
        _queuedTx = null;
        if (TransmitRefusal() is not null)
        {
            UpdateLinkNote();
            return;
        }
        _lastTxSendMs = Environment.TickCount64;
        _ = _host.SetTransmitFrequencyAsync(hz);
    }

    private void UpdateLinkNote()
    {
        string text;
        var warn = false;
        if (_linkMode != IntegratedLinkMode.Free && Model.RigLinkNote is { } note)
        {
            text = note;
            warn = true;
        }
        else if (_linkMode != IntegratedLinkMode.Free && (_host.TransmitsOnSub || _host.SplitOn))
        {
            text = Loc.S("integrated.link.mainOnly");
            warn = true;
        }
        else
        {
            text = _linkMode switch
            {
                IntegratedLinkMode.Locked => Loc.S("integrated.link.lockedDetail"),
                IntegratedLinkMode.Offset => Loc.S("integrated.link.offsetDetail"),
                _ => TransmitRefusal() ?? Loc.S("integrated.link.freeDetail"),
            };
        }
        _linkNoteText.Text = text;
        _linkNoteText.Foreground = new SolidColorBrush(warn ? Colors.Orange : Colors.Gray);
    }

    // MARK: PTT

    private void PressPtt()
    {
        if (_host.PttBlockReason is { } reason)
        {
            _statusText.Text = reason;
            return;
        }
        _ = _host.PressPttAsync();
    }

    private void ReleasePtt() => _ = _host.ReleasePttAsync();

    private static bool IsTextInput(object? source) => source is TextBox or PasswordBox or NumberBox or AutoSuggestBox;

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Space || IsTextInput(e.OriginalSource))
        {
            return;
        }
        e.Handled = true;
        if (!_spaceDown)
        {
            _spaceDown = true;
            PressPtt();
        }
    }

    private void OnKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Space || !_spaceDown)
        {
            return;
        }
        e.Handled = true;
        _spaceDown = false;
        ReleasePtt();
    }

    // MARK: Power

    private void SendPower()
    {
        if (_host.State.PowerLevel is not { } current || Math.Abs(current * 100 - _powerSlider.Value) < 0.5)
        {
            return;
        }
        _ = _host.MainGrid.Controls.SetPowerLevelAsync(_powerSlider.Value / 100.0);
    }

    private void StepPower(int watts)
    {
        if (_host.State.PowerLevel is not { } current)
        {
            return;
        }
        _ = _host.MainGrid.Controls.SetPowerLevelAsync(Math.Clamp(Math.Round(current * 100) + watts, RigState.MinimumPowerLevel * 100, 100) / 100);
    }

    // MARK: Refresh

    private void OnTakenOver()
    {
        _sessionWanted = false;
        _takeoverNote = Loc.S("integrated.takenOver");
        OnModelChanged();
    }

    private void OnModelChanged()
    {
        var connected = Model.State == LocalSdrModel.ConnectionState.Connected;
        // One session at a time, so at most one of these is lit.
        _kiwiDot.Fill = new SolidColorBrush(connected && !Model.IsRtl ? Colors.LimeGreen : Colors.Red);
        _rtlDot.Fill = new SolidColorBrush(connected && Model.IsRtl ? Colors.LimeGreen : Colors.Red);
        var busy = Model.IsConnected || Model.IsLoadingPassword;
        _connectButton.Content = Loc.S(busy ? "common.disconnect" : "common.connect");
        _kiwiStatusText.Text = KiwiStatus();
        UpdateLinkNote();
    }

    private string KiwiStatus()
    {
        if (_takeoverNote is { } note && !Model.IsConnected)
        {
            return note;
        }
        if (Model.RecordingNote is { } recording)
        {
            return recording;
        }
        return Model.State switch
        {
            LocalSdrModel.ConnectionState.Disconnected => Model.IsLoadingPassword
                ? Loc.S("localSdr.status.readingPassword")
                : Loc.F("integrated.receiverAt", ReceiverName, ReceiverHost),
            LocalSdrModel.ConnectionState.Connecting => Loc.F("localSdr.status.connecting", Model.ConnectedHostPort),
            LocalSdrModel.ConnectionState.Connected => Loc.F("localSdr.status.connected", Model.ConnectedHostPort,
                Model.SampleRate.ToString("F1", CultureInfo.InvariantCulture)),
            _ => SdrTexts.Message(Model.Error),
        };
    }

    /// After every poll, PTT change and disconnect (MainWindow).
    public void OnRigState()
    {
        var state = _host.State;
        var connected = _host.IsConnected;
        if (!ReferenceEquals(_host.Client, _client))
        {
            _client = _host.Client;
            _filter.Controls.Client = _client;
            _transmitGrid.Controls.Client = _client;
            if (_client is { } client)
            {
                _ = _transmitGrid.Controls.RefreshFromRigAsync(client);
            }
        }
        if (_host.HubSend != _hubSend)
        {
            _hubSend = _host.HubSend;
            _filter.Controls.HubSend = _hubSend;
            _transmitGrid.Controls.HubSend = _hubSend;
        }
        if (_hubSend is not null)
        {
            _transmitGrid.RefreshLabels();   // nothing is read there: the hub's state just comes
        }
        if (connected && state.FrequencyHz > 0 && state.FrequencyHz > SdrReceiverChoiceExtensions.KiwiTopHz != _rigAboveKiwi)
        {
            _rigAboveKiwi = state.FrequencyHz > SdrReceiverChoiceExtensions.KiwiTopHz;
            UpdateReceiver();
        }
        _host.KeepFilterOnMain();
        _filter.RefreshUI();
        _transmitGrid.RefreshTransmitMode();
        _rigDot.Fill = new SolidColorBrush(connected ? Colors.LimeGreen : Colors.Red);

        var tx = _host.Transmitter;
        var txHz = connected && tx.FrequencyHz > 0 ? tx.FrequencyHz : (long?)null;
        _txText.Text = txHz is { } hz ? LocalSdrPanel.DottedHz((int)hz) : "--.---.---";
        _panel.Waterfall.SetTransmitMarker(txHz, state.Ptt);
        UpdateTxBorder();

        _meter.Update(_host.TransmitsOnSub ? state.SubSmeterDb : state.SmeterDb, _host.MeterReadings, state.Ptt);

        _suppress = true;
        try
        {
            SelectTag(_bandBox, state.Band is { } name ? BandPlan.BandNamed(name) : null);
            SelectTag(_modeBox, state.Mode);
            if (!_powerDragging && state.PowerLevel is { } level)
            {
                _powerSlider.Value = Math.Round(level * 100);
            }
            _transmitSwitch.IsOn = _host.TransmitEnabled;
        }
        finally
        {
            _suppress = false;
        }
        _powerText.Text = state.PowerLevel is { } watts ? $"{Math.Round(watts * 100):0} W" : "—";
        var hasPower = connected && state.PowerLevel is not null;
        _powerSlider.IsEnabled = hasPower;
        _powerDown.IsEnabled = hasPower;
        _powerUp.IsEnabled = hasPower;
        _bandBox.IsEnabled = connected;
        _modeBox.IsEnabled = connected;

        var keyed = state.Ptt || _pttPointerDown || _spaceDown;
        var reason = _host.PttBlockReason;
        _pttButton.Background = new SolidColorBrush(keyed ? Colors.Red : Windows.UI.Color.FromArgb(64, 128, 128, 128));
        _pttText.Text = keyed ? "TRANSMITTING" : "PTT";
        _pttText.Foreground = keyed ? new SolidColorBrush(Colors.White) : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        _pttButton.Opacity = reason is null || keyed ? 1 : 0.4;
        ToolTipService.SetToolTip(_pttButton, reason ?? Loc.S("integrated.pttHelp"));
        _blockText.Text = reason ?? "";
        _blockText.Visibility = reason is null ? Visibility.Collapsed : Visibility.Visible;

        var tuneReason = _host.TuneBlockReason;
        _tuneButton.Content = _host.IsTuning ? $"TUNE {_host.TuneSecondsLeft}" : "TUNE";
        _tuneButton.IsEnabled = _host.IsTuning || tuneReason is null;
        if (_host.IsTuning)
        {
            _tuneButton.Background = new SolidColorBrush(Colors.Red);
            _tuneButton.Foreground = new SolidColorBrush(Colors.White);
        }
        else
        {
            _tuneButton.ClearValue(Control.BackgroundProperty);
            _tuneButton.ClearValue(Control.ForegroundProperty);
        }
        ToolTipService.SetToolTip(_tuneButton, _host.IsTuning ? Loc.S("tune.helpStop") : tuneReason ?? Loc.F("tune.help", 20));
        _txSideText.Text = Loc.S(_host.SplitOn ? "integrated.txSplit" : _host.TransmitsOnSub ? "integrated.txSub" : "integrated.txMain");
        _txModeText.Text = tx.IsC4fm ? "C4FM" : tx.Mode?.DisplayName() ?? "—";
        UpdateLinkNote();
    }

    private void UpdateTxBorder()
    {
        var (vfo, _) = VfoDigits.Effective();
        var keyed = _host.State.Ptt;
        _txBorder.BorderBrush = keyed ? new SolidColorBrush(Colors.Red) : ThemeEngine.ToBrush(vfo.Border);
        _txLabel.Foreground = new SolidColorBrush(keyed ? Colors.Red : Colors.Gray);
    }

    private static void SelectTag<T>(ComboBox box, T? value)
    {
        var item = value is null ? null : box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, value));
        if (!ReferenceEquals(box.SelectedItem, item))
        {
            box.SelectedItem = item;
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
