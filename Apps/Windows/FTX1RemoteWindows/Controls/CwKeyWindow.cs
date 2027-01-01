using System.Runtime.InteropServices;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.CwKey;
using FTX1RemoteWindows.Settings;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace FTX1RemoteWindows.Controls;

/// Tools → CW Key (the Mac's StraightKeyView): the key interface's link, its
/// paddle keyer's settings, the Armed switch, key/line indicators, and the
/// keying port settings. See CwKeyController.
public sealed class CwKeyWindow : Window
{
    private readonly CwKeyController _key;
    private readonly ScrollViewer _root = new();
    private readonly StackPanel _panel = new() { Padding = new Thickness(16), Spacing = 8 };

    private readonly ComboBox _inputKind = new();
    private readonly StackPanel _serialRows = new() { Spacing = 8 };
    private readonly StackPanel _midiRows = new() { Spacing = 8 };
    private readonly ComboBox _interfacePort = new();
    private readonly ComboBox _midiDevice = new();
    private readonly ComboBox _keyType = new();
    private readonly TextBlock _linkText = Wrapping();
    private readonly TextBlock _deviceText = Wrapping();
    private readonly Ellipse _keyLamp = Lamp();
    private readonly Ellipse _lineLamp = Lamp();

    private readonly CheckBox _follow = new() { Content = Loc.S("straightKey.followTheRigsKeyer") };
    private readonly TextBlock _rigSpeed = Wrapping();
    private readonly NumberBox _speed = Number(5, 50, 1);
    private readonly ComboBox _iambic = new();
    private readonly CheckBox _reverse = new() { Content = Loc.S("straightKey.reversePaddleDitDah") };
    private readonly CheckBox _sidetone = new();
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 100, Width = 260 };
    private FrameworkElement _speedRow = null!;
    private FrameworkElement _volumeRow = null!;
    private readonly TextBlock _keyerFooter = Secondary("");

    private readonly ToggleSwitch _armed = new();
    private readonly TextBlock _refusal = Wrapping();
    private readonly TextBlock _keyerError = Wrapping();
    private readonly TextBlock _cutoff = Wrapping();
    private readonly TextBlock _modeWarning = Wrapping();

    private readonly ComboBox _keyingPort = new();
    private readonly TextBlock _piAddress = Wrapping();
    private FrameworkElement _keyingPortRow = null!;
    private FrameworkElement _piRow = null!;
    private readonly ComboBox _line = new();
    private readonly CheckBox _inverted = new() { Content = Loc.S("straightKey.invertedPolarityLineCleared") };
    private readonly TextBlock _invertedWarning = Wrapping();
    private readonly TextBlock _portFooter = Secondary("");

    private readonly NumberBox _delay = Number(20, 1000, 10);
    private readonly NumberBox _maxKeyDown = Number(1, 60, 1);
    private readonly NumberBox _heartbeat = Number(300, 5000, 100);
    private FrameworkElement _heartbeatRow = null!;

    /// True while Refresh writes the controls, so their handlers don't write
    /// the value straight back.
    private bool _updating = true;

    private CwKeySettings Settings => _key.Settings;

    public CwKeyWindow(CwKeyController key)
    {
        _key = key;
        Title = "CW Key";
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(520 * scale), (int)(940 * scale)));
        Build();
        FillChoices();
        RefreshPorts();
        RefreshMidiDevices();
        LoadSettings();
        _root.Content = _panel;
        Content = _root;
        ApplyTheme();
        _key.Changed += Refresh;
        Closed += (_, _) => _key.Changed -= Refresh;
        _updating = false;
        Refresh();
    }

    public void ApplyTheme()
    {
        ThemeEngine.ApplyTo(_root);
        _root.Background = ThemeEngine.WindowBackground;
    }

    // MARK: Layout

    private void Build()
    {
        Header("straightKey.keyInterface");
        _panel.Children.Add(Row("straightKey.interfaceType", _inputKind));
        _serialRows.Children.Add(Row("common.port", WithRefresh(_interfacePort, "straightKey.refreshThePortList", RefreshPorts)));
        _midiRows.Children.Add(Row("straightKey.midiDevice", WithRefresh(_midiDevice, "straightKey.refreshTheMidiList", RefreshMidiDevices)));
        _midiRows.Children.Add(Row("straightKey.keyType", _keyType));
        _panel.Children.Add(_serialRows);
        _panel.Children.Add(_midiRows);
        _panel.Children.Add(Row("straightKey.link", _linkText));
        _panel.Children.Add(Row("straightKey.device", _deviceText));
        var lamps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 };
        lamps.Children.Add(Indicator(_keyLamp, "straightKey.key"));
        lamps.Children.Add(Indicator(_lineLamp, "straightKey.line"));
        _panel.Children.Add(lamps);

        Header("straightKey.paddleKeyer");
        _panel.Children.Add(_follow);
        _panel.Children.Add(_rigSpeed);
        _speedRow = Row("straightKey.speed", _speed);
        _panel.Children.Add(_speedRow);
        _panel.Children.Add(Row("straightKey.iambicMode", _iambic));
        _panel.Children.Add(_reverse);
        _panel.Children.Add(_sidetone);
        _volumeRow = Row("straightKey.sidetoneVolume", _volume);
        AutomationProperties.SetName(_volume, Loc.S("straightKey.sidetoneVolume"));
        _panel.Children.Add(_volumeRow);
        _panel.Children.Add(_keyerFooter);
        _panel.Children.Add(Secondary(Loc.S("straightKey.radioMonitorLags")));

        Header("straightKey.keying");
        _armed.Header = Loc.S("straightKey.armed");
        _armed.OnContent = _armed.OffContent = null;
        _panel.Children.Add(_armed);
        foreach (var text in new[] { _refusal, _keyerError, _cutoff, _modeWarning })
        {
            _panel.Children.Add(text);
        }

        Header("straightKey.keyingPort");
        _piRow = Row("straightKey.piKeyer", _piAddress);
        _panel.Children.Add(_piRow);
        _keyingPortRow = Row("straightKey.rigKeyingPort", WithRefresh(_keyingPort, "straightKey.refreshThePortList", RefreshPorts));
        _panel.Children.Add(_keyingPortRow);
        _panel.Children.Add(Row("straightKey.line", _line));
        _panel.Children.Add(_inverted);
        _invertedWarning.Text = Loc.S("straightKey.invertedUnpluggingOrThe");
        _invertedWarning.Foreground = new SolidColorBrush(Colors.Red);
        _panel.Children.Add(_invertedWarning);
        _panel.Children.Add(_portFooter);

        Header("straightKey.timing");
        _panel.Children.Add(Row("straightKey.playoutDelay", _delay, "ms"));
        _panel.Children.Add(Row("straightKey.maxKeyDown", _maxKeyDown, "s"));
        _heartbeatRow = Row("straightKey.piKeysUpAfter", _heartbeat, "ms");
        _panel.Children.Add(_heartbeatRow);

        _inputKind.SelectionChanged += (_, _) => Apply(() => _key.SetUseMidi(_inputKind.SelectedIndex == 1));
        _interfacePort.SelectionChanged += (_, _) => Apply(() => _key.SetInterfacePort(SelectedName(_interfacePort)));
        _midiDevice.SelectionChanged += (_, _) => Apply(() => _key.SetMidiDevice(SelectedName(_midiDevice)));
        _keyType.SelectionChanged += (_, _) => Apply(() =>
            _key.SetKeyType(_keyType.SelectedIndex == 1 ? CwKeyType.Straight : CwKeyType.Paddle));
        _follow.Click += (_, _) => Apply(() => _key.SetKeyer(d => d.KeyerFollowsRig = _follow.IsChecked == true));
        _speed.ValueChanged += (_, e) => Apply(() => SetNumber(e, value => _key.SetKeyer(d => d.KeyerWpm = value)));
        _iambic.SelectionChanged += (_, _) => Apply(() => _key.SetKeyer(d => d.IambicModeB = _iambic.SelectedIndex == 1));
        _reverse.Click += (_, _) => Apply(() => _key.SetKeyer(d => d.PaddleReversed = _reverse.IsChecked == true));
        _sidetone.Click += (_, _) => Apply(() => _key.SetKeyer(d => d.SidetoneOn = _sidetone.IsChecked == true));
        _volume.ValueChanged += (_, e) => Apply(() => _key.SetSidetoneLevel(e.NewValue / 100));
        _armed.Toggled += (_, _) => Apply(() => _key.SetArmed(_armed.IsOn));
        _keyingPort.SelectionChanged += (_, _) => Apply(() =>
            _key.SetKeying(d => d.KeyingPort = SelectedName(_keyingPort)));
        _line.SelectionChanged += (_, _) => Apply(() =>
            _key.SetKeying(d => d.KeyingLine = _line.SelectedIndex == 1 ? CwKeyingLine.Dtr : CwKeyingLine.Rts));
        _inverted.Click += (_, _) => Apply(() => _key.SetKeying(d => d.InvertedPolarity = _inverted.IsChecked == true));
        _delay.ValueChanged += (_, e) => Apply(() => SetNumber(e, value => _key.SetTiming(d =>
        {
            if (_key.IsRemote) d.RemotePlayoutDelayMs = value;
            else d.PlayoutDelayMs = value;
        })));
        _maxKeyDown.ValueChanged += (_, e) => Apply(() => SetNumber(e, value => _key.SetTiming(d => d.MaxKeyDownSeconds = value)));
        _heartbeat.ValueChanged += (_, e) => Apply(() => SetNumber(e, value => _key.SetTiming(d => d.RemoteHeartbeatTimeoutMs = value)));
    }

    private void FillChoices()
    {
        _inputKind.Items.Add(Loc.S("straightKey.interfaceSerial"));
        _inputKind.Items.Add(Loc.S("straightKey.interfaceMidi"));
        _keyType.Items.Add(Loc.S("straightKey.keyTypePaddle"));
        _keyType.Items.Add(Loc.S("straightKey.keyTypeStraight"));
        _iambic.Items.Add("A");
        _iambic.Items.Add("B");
        _line.Items.Add("RTS");
        _line.Items.Add("DTR");
    }

    private void LoadSettings()
    {
        _inputKind.SelectedIndex = Settings.UseMidi ? 1 : 0;
        _keyType.SelectedIndex = Settings.KeyType == CwKeyType.Straight ? 1 : 0;
        _follow.IsChecked = Settings.KeyerFollowsRig;
        _speed.Value = Settings.KeyerWpm;
        _iambic.SelectedIndex = Settings.IambicModeB ? 1 : 0;
        _reverse.IsChecked = Settings.PaddleReversed;
        _sidetone.IsChecked = Settings.SidetoneOn;
        _volume.Value = Settings.SidetoneLevel * 100;
        _line.SelectedIndex = Settings.KeyingLine == CwKeyingLine.Dtr ? 1 : 0;
        _inverted.IsChecked = Settings.InvertedPolarity;
        _delay.Value = _key.IsRemote ? Settings.RemotePlayoutDelayMs : Settings.PlayoutDelayMs;
        _maxKeyDown.Value = Settings.MaxKeyDownSeconds;
        _heartbeat.Value = Settings.RemoteHeartbeatTimeoutMs;
    }

    private void RefreshPorts()
    {
        var ports = CwSerialPort.AvailablePorts();
        var wasUpdating = _updating;
        _updating = true;
        FillNames(_interfacePort, Loc.S("common.none"), ports, Settings.InterfacePort);
        FillNames(_keyingPort, Loc.S("common.none"), ports, Settings.KeyingPort);
        _updating = wasUpdating;
    }

    private void RefreshMidiDevices()
    {
        var wasUpdating = _updating;
        _updating = true;
        FillNames(_midiDevice, Loc.S("straightKey.midiAutomatic"), [.. _key.MidiDevices()], Settings.MidiDevice);
        _updating = wasUpdating;
    }

    /// A picker of names with a first "" entry; a saved name stays listed
    /// while its device is unplugged.
    private static void FillNames(ComboBox box, string emptyLabel, List<string> names, string saved)
    {
        box.Items.Clear();
        box.Items.Add(new ComboBoxItem { Content = emptyLabel, Tag = "" });
        if (saved.Length > 0 && !names.Contains(saved))
        {
            names = [.. names, saved];
        }
        foreach (var name in names)
        {
            box.Items.Add(new ComboBoxItem { Content = name, Tag = name });
        }
        box.SelectedIndex = saved.Length == 0 ? 0 : names.IndexOf(saved) + 1;
    }

    private static string SelectedName(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private void Apply(Action change)
    {
        if (!_updating)
        {
            change();
            Refresh();
        }
    }

    private static void SetNumber(NumberBoxValueChangedEventArgs e, Action<int> set)
    {
        if (!double.IsNaN(e.NewValue))
        {
            set((int)Math.Round(e.NewValue));
        }
    }

    // MARK: State

    private void Refresh()
    {
        var wasUpdating = _updating;
        _updating = true;
        var snapshot = _key.Snapshot;
        var midi = Settings.UseMidi;
        var remote = _key.IsRemote;

        Show(_serialRows, !midi);
        Show(_midiRows, midi);
        _linkText.Text = LinkText(snapshot.Link);
        SetBrush(_linkText, snapshot.Link.IsConnected ? null : Colors.Orange);
        _deviceText.Text = snapshot.DeviceStatus is { } status ? DeviceStatusText(status) : "—";
        _keyLamp.Fill = new SolidColorBrush(snapshot.OperatorKeyDown ? Colors.LimeGreen : Color(0x40));
        _lineLamp.Fill = new SolidColorBrush(snapshot.Keyed ? Colors.Red : Color(0x40));

        Show(_rigSpeed, Settings.KeyerFollowsRig);
        Show(_speedRow, !Settings.KeyerFollowsRig);
        _rigSpeed.Text = _key.RigKeyerWpm is { } rigWpm
            ? Loc.F("straightKey.wpmRig", _key.EffectiveKeyerWpm, rigWpm)
            : Loc.S("straightKey.waitingForTheRigs");
        _sidetone.Content = Loc.S(midi ? "straightKey.sidetoneOnThisPc" : "straightKey.sidetoneOnTheInterface");
        Show(_volumeRow, midi && Settings.SidetoneOn);
        _keyerFooter.Text = Loc.S(midi ? "straightKey.theKeyerRunsOnThisPc" : "straightKey.theKeyerRunsIn");

        if (_armed.IsOn != snapshot.Armed)
        {
            _armed.IsOn = snapshot.Armed;
        }
        Message(_refusal, _key.ArmRefusal, Colors.Orange);
        Message(_keyerError, snapshot.KeyerError, Colors.Red);
        if (snapshot.Latch is { } latch)
        {
            Message(_cutoff, Loc.F("straightKey.holdingTheLineUp", latch.Description), Colors.Red);
        }
        else if (snapshot.Armed && snapshot.Cutoff is { } cutoff)
        {
            Message(_cutoff, Loc.F("straightKey.wontKey", cutoff.Description), Colors.Orange);
        }
        else
        {
            Message(_cutoff, _key.BlockReason is { } reason ? Loc.F("straightKey.wontKey", reason) : null, Colors.Gray);
        }
        Message(_modeWarning, _key.ModeWarning, Colors.Orange);

        Show(_piRow, remote);
        Show(_keyingPortRow, !remote);
        _piAddress.Text = _key.PiKeyerAddress;
        Show(_invertedWarning, Settings.InvertedPolarity);
        ((TextBlock)((Panel)_piRow).Children[0]).Text = _key.IsThroughHub ? "Hub" : Loc.S("straightKey.piKeyer");
        _portFooter.Text = Loc.F(_key.IsThroughHub ? "straightKey.hubModeTheHub" : remote ? "straightKey.remoteModeThePis" : "straightKey.theRigsSecondUsb",
            Settings.KeyingLine.WireName());

        Show(_heartbeatRow, remote);
        var delay = remote ? Settings.RemotePlayoutDelayMs : Settings.PlayoutDelayMs;
        if (_delay.Value != delay)
        {
            _delay.Value = delay;
        }
        _updating = wasUpdating;
    }

    private string LinkText(CwKeyLinkState link) => link.Phase switch
    {
        CwKeyLinkPhase.Closed => !Settings.UseMidi && Settings.InterfacePort.Length == 0
            ? Loc.S("straightKey.noPortSelected") : Loc.S("straightKey.closed"),
        CwKeyLinkPhase.Opening => Loc.S("straightKey.waitingForTheKey"),
        CwKeyLinkPhase.Connected => Settings.UseMidi ? Loc.F("straightKey.connectedTo", link.DeviceId)
            : link.DeviceId == "?" ? Loc.S("common.connected")
            : Loc.F("straightKey.connectedV", link.DeviceId, link.Version),
        _ => link.Message,
    };

    /// The interface's "S" line, one whole sentence per combination.
    private static string DeviceStatusText(CwKeyDeviceStatus status) => Loc.F(
        (status.PaddleReversed, status.SidetoneOn) switch
        {
            (false, true) => "straightKey.deviceStatusSidetoneOn",
            (false, false) => "straightKey.deviceStatusSidetoneOff",
            (true, true) => "straightKey.deviceStatusReversedSidetoneOn",
            _ => "straightKey.deviceStatusReversedSidetoneOff",
        }, status.Wpm, status.IambicModeB ? "B" : "A");

    // MARK: Pieces

    private void Header(string key) => _panel.Children.Add(new TextBlock
    {
        Text = Loc.S(key), FontWeight = FontWeights.SemiBold, FontSize = 16,
        Margin = new Thickness(0, _panel.Children.Count == 0 ? 0 : 14, 0, 0),
    });

    private static FrameworkElement Row(string labelKey, FrameworkElement control, string? unit = null)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = Loc.S(labelKey), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1);
        control.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(control);
        if (unit is not null)
        {
            var text = new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(text, 2);
            row.Children.Add(text);
        }
        if (control is ComboBox box)
        {
            box.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        if (control is ComboBox or NumberBox)
        {
            AutomationProperties.SetName(control, Loc.S(labelKey));
        }
        return row;
    }

    private static FrameworkElement WithRefresh(ComboBox box, string helpKey, Action refresh)
    {
        var grid = new Grid { ColumnSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        box.HorizontalAlignment = HorizontalAlignment.Stretch;
        grid.Children.Add(box);
        var button = new Button { Content = new FontIcon { Glyph = "\uE72C", FontSize = 14 } };
        ToolTipService.SetToolTip(button, Loc.S(helpKey));
        AutomationProperties.SetName(button, Loc.S(helpKey));
        button.Click += (_, _) => refresh();
        Grid.SetColumn(button, 1);
        grid.Children.Add(button);
        return grid;
    }

    private static FrameworkElement Indicator(Ellipse lamp, string key)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(lamp);
        panel.Children.Add(new TextBlock { Text = Loc.S(key), VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private static Ellipse Lamp() => new() { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };

    private static TextBlock Wrapping() => new() { TextWrapping = TextWrapping.Wrap };

    private static TextBlock Secondary(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = new SolidColorBrush(Colors.Gray),
    };

    private static NumberBox Number(int minimum, int maximum, int step) => new()
    {
        Minimum = minimum, Maximum = maximum, SmallChange = step,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
    };

    private static void Show(FrameworkElement element, bool visible) =>
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private static void Message(TextBlock block, string? text, Windows.UI.Color color)
    {
        block.Text = text ?? "";
        Show(block, text is not null);
        SetBrush(block, color);
    }

    private static void SetBrush(TextBlock block, Windows.UI.Color? color)
    {
        if (color is { } value)
        {
            block.Foreground = new SolidColorBrush(value);
        }
        else
        {
            block.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    /// Mid gray at the given alpha, for an unlit lamp on either theme.
    private static Windows.UI.Color Color(byte alpha) => Windows.UI.Color.FromArgb(alpha, 128, 128, 128);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
