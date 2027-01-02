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
    Task PressPttAsync();
    Task ReleasePttAsync();
}

/// The Integrated View — the Mac's Tools → Integrated View (IntegratedView.swift):
/// one transceiver made of two radios, the operator's own SDR (Settings →
/// Devices) receiving and the FTX-1 transmitting. What it does is Core's
/// IntegratedModel, shared with the Linux app. The receiver is the KiwiSDR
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
    private readonly IIntegratedRigHost _host;
    private readonly IntegratedModel _integrated;
    public LocalSdrModel Model => _integrated.Sdr;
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

    private bool _suppress;
    private bool _powerDragging;
    private bool _pttPointerDown;
    private bool _spaceDown;
    private RigctldClient? _client;
    private Action<RigCommand, Action>? _hubSend;
    private readonly DispatcherQueueTimer _readTimer;

    public IntegratedWindow(IIntegratedRigHost host, IntegratedModel integrated)
    {
        _host = host;
        _integrated = integrated;
        Title = Loc.S("integrated.title");
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(1420 * scale), (int)(960 * scale)));

        _panel = new LocalSdrPanel(Model, () => Loc.F("integrated.receiverAt", _integrated.ReceiverName, _integrated.ReceiverHost),
                                   () => _integrated.ReceiverName);
        _filter = new FilterPanel(new RigFilterControls(host.State) { IsTransmitting = () => host.IsTransmittingFromThisPc });
        _filter.Controls.StatusMessage += message => _statusText.Text = message;
        _transmitGrid = MenuGrid.TransmitSettings(new RigMenuControls(host.State), () => (host.Transmitter.Mode, host.Transmitter.IsC4fm));
        _transmitGrid.Controls.GateReason = action => host.MainGrid.Controls.GateReason?.Invoke(action) ?? Loc.S("transmitGate.transmitDisabled");
        _transmitGrid.Controls.BeforeTransmitAsync = host.MainGrid.Controls.BeforeTransmitAsync;
        _transmitGrid.Controls.StatusMessage += message => _statusText.Text = message;
        _transmitGrid.ValueColor = host.MainGrid.ValueColor;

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
            _integrated.Changed -= OnModelChanged;
            _panel.Shutdown();
            _integrated.Close();
        };

        _integrated.Changed += OnModelChanged;
        ApplyTheme();
        OnRigState();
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
            if (choice == _integrated.Choice)
            {
                _receiverBar.SelectedItem = item;
            }
        }
        AutomationProperties.SetName(_receiverBar, Loc.S("integrated.receiver"));
        ToolTipService.SetToolTip(_receiverBar, Loc.S("integrated.receiverHelp"));
        _receiverBar.SelectionChanged += (_, _) =>
        {
            if (_receiverBar.SelectedItem is { Tag: SdrReceiverChoice choice })
            {
                _integrated.Choice = choice;
            }
        };
        bar.Children.Add(_receiverBar);
        ToolTipService.SetToolTip(_connectButton, Loc.S("integrated.connectHelp"));
        _connectButton.Click += (_, _) =>
        {
            if (_integrated.IsLive)
            {
                _integrated.Disconnect();
            }
            else
            {
                _integrated.Connect();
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
            if (mode == _integrated.LinkMode)
            {
                _linkBar.SelectedItem = item;
            }
        }
        AutomationProperties.SetName(_linkBar, Loc.S("integrated.link"));
        _linkBar.SelectionChanged += (_, _) =>
        {
            if (!_suppress && _linkBar.SelectedItem is { Tag: IntegratedLinkMode mode })
            {
                _integrated.LinkMode = mode;
            }
        };
        _linkBar.VerticalAlignment = VerticalAlignment.Center;
        strip.Children.Add(_linkBar);

        var minus = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, VerticalAlignment = VerticalAlignment.Center };
        var plus = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(minus, "−1 kHz");
        AutomationProperties.SetName(plus, "+1 kHz");
        minus.Click += (_, _) => _integrated.SetOffset(_integrated.OffsetHz - 1_000);
        plus.Click += (_, _) => _integrated.SetOffset(_integrated.OffsetHz + 1_000);
        ToolTipService.SetToolTip(_offsetBox, Loc.S("integrated.offsetFieldHelp"));
        AutomationProperties.SetName(_offsetBox, Loc.S("integrated.offsetKHz"));
        _offsetBox.GotFocus += (_, _) => _offsetFocused = true;
        _offsetBox.LostFocus += (_, _) =>
        {
            _offsetFocused = false;
            _offsetBox.Text = _integrated.OffsetText;
        };
        _offsetBox.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                _integrated.SetOffset(_offsetBox.Text);
                _offsetBox.Text = _integrated.OffsetText;
                e.Handled = true;
            }
        };
        _offsetControls.Children.Add(minus);
        _offsetControls.Children.Add(_offsetBox);
        _offsetControls.Children.Add(new TextBlock { Text = "kHz", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        _offsetControls.Children.Add(plus);
        strip.Children.Add(_offsetControls);

        ToolTipService.SetToolTip(_txToRxButton, Loc.S("integrated.txToRxHelp"));
        _txToRxButton.Click += (_, _) => _integrated.TransmitOnReceive();
        strip.Children.Add(_txToRxButton);
        _linkNoteText.MaxWidth = 420;
        strip.Children.Add(_linkNoteText);
        _offsetBox.Text = _integrated.OffsetText;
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
                _integrated.SelectMode(mode);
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

    /// The lights, the picker and the names.
    private void UpdateReceiver()
    {
        _kiwiPill!.Visibility = _integrated.HasKiwi ? Visibility.Visible : Visibility.Collapsed;
        _rtlPill!.Visibility = _integrated.HasRtl ? Visibility.Visible : Visibility.Collapsed;
        _receiverBar.Visibility = _integrated.HasKiwi && _integrated.HasRtl ? Visibility.Visible : Visibility.Collapsed;
        _panel.RefreshNames();
    }

    /// Settings saved.
    public void OnSettingsChanged() => _integrated.OnSettingsChanged();

    // MARK: Link

    private void UpdateLink()
    {
        var mode = _integrated.LinkMode;
        _panel.Waterfall.TransmitMoved = _integrated.TransmitMoved;
        _offsetControls.Visibility = mode == IntegratedLinkMode.Offset ? Visibility.Visible : Visibility.Collapsed;
        _txToRxButton.Visibility = mode == IntegratedLinkMode.Free ? Visibility.Visible : Visibility.Collapsed;
        if (!_offsetFocused)
        {
            _offsetBox.Text = _integrated.OffsetText;
        }
        ToolTipService.SetToolTip(_linkBar, Loc.S(mode switch
        {
            IntegratedLinkMode.Locked => "integrated.linkedHelp",
            IntegratedLinkMode.Offset => "integrated.offsetHelp",
            _ => "integrated.freeHelp",
        }));
        UpdateLinkNote();
    }

    private void UpdateLinkNote()
    {
        var problem = _integrated.LinkProblem;
        _linkNoteText.Text = problem ?? _integrated.LinkMode switch
        {
            IntegratedLinkMode.Locked => Loc.S("integrated.link.lockedDetail"),
            IntegratedLinkMode.Offset => Loc.S("integrated.link.offsetDetail"),
            _ => _integrated.TransmitRefusal() ?? Loc.S("integrated.link.freeDetail"),
        };
        _linkNoteText.Foreground = new SolidColorBrush(problem is not null ? Colors.Orange : Colors.Gray);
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

    private void OnModelChanged()
    {
        var connected = Model.State == LocalSdrModel.ConnectionState.Connected;
        // One session at a time, so at most one of these is lit.
        _kiwiDot.Fill = new SolidColorBrush(connected && !Model.IsRtl ? Colors.LimeGreen : Colors.Red);
        _rtlDot.Fill = new SolidColorBrush(connected && Model.IsRtl ? Colors.LimeGreen : Colors.Red);
        _connectButton.Content = Loc.S(_integrated.IsLive ? "common.disconnect" : "common.connect");
        _kiwiStatusText.Text = KiwiStatus();
        UpdateReceiver();
        UpdateLink();
    }

    private string KiwiStatus()
    {
        if (_integrated.WasTakenOver && !Model.IsConnected)
        {
            return Loc.S("integrated.takenOver");
        }
        if (Model.RecordingNote is { } recording)
        {
            return recording;
        }
        return Model.State switch
        {
            LocalSdrModel.ConnectionState.Disconnected => Model.IsLoadingPassword
                ? Loc.S("localSdr.status.readingPassword")
                : Loc.F("integrated.receiverAt", _integrated.ReceiverName, _integrated.ReceiverHost),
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
        _integrated.OnRigState();
        _filter.RefreshUI();
        _transmitGrid.RefreshTransmitMode();
        _rigDot.Fill = new SolidColorBrush(connected ? Colors.LimeGreen : Colors.Red);

        var tx = _host.Transmitter;
        var txHz = _integrated.TransmitHz;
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
