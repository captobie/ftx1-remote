using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using FTX1Remote.Desktop.Audio;
using FTX1Remote.Desktop.CwKeying;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services.CwKey;

namespace FTX1Remote.Desktop;

/// The key interface's link, its paddle keyer's settings, the Armed switch and the
/// keying settings: the Windows app's CwKeyWindow, without its Local mode.
public sealed class CwKeyWindow : Window
{
    private static readonly IBrush Unlit = new SolidColorBrush(Color.FromArgb(0x40, 128, 128, 128));

    private readonly CwKeyController _key;
    private readonly StackPanel _panel = new() { Margin = new Thickness(16), Spacing = 8 };

    internal ComboBox InputKind { get; } = new() { ItemsSource = new[] { Loc.S("straightKey.interfaceSerial"), Loc.S("straightKey.interfaceMidi") } };
    internal ComboBox InterfacePort { get; } = Names();
    internal ComboBox MidiDevice { get; } = Names();
    internal ComboBox KeyType { get; } = new() { ItemsSource = new[] { Loc.S("straightKey.keyTypePaddle"), Loc.S("straightKey.keyTypeStraight") } };
    internal TextBlock LinkText { get; } = Wrapping();
    private readonly TextBlock _deviceText = Wrapping();
    private readonly Ellipse _keyLamp = Lamp();
    private readonly Ellipse _lineLamp = Lamp();

    internal CheckBox Follow { get; } = new() { Content = Loc.S("straightKey.followTheRigsKeyer") };
    private readonly TextBlock _rigSpeed = Wrapping();
    internal NumericUpDown Speed { get; } = Number(5, 50, 1);
    private readonly ComboBox _iambic = new() { ItemsSource = new[] { "A", "B" } };
    private readonly CheckBox _reverse = new() { Content = Loc.S("straightKey.reversePaddleDitDah") };
    private readonly CheckBox _sidetone = new();
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 100 };
    private readonly TextBlock _keyerFooter = Secondary("");

    internal ToggleSwitch Armed { get; } = new() { Content = Loc.S("straightKey.armed"), OnContent = null, OffContent = null };
    private readonly TextBlock _refusal = Wrapping();
    private readonly TextBlock _keyerError = Wrapping();
    internal TextBlock Cutoff { get; } = Wrapping();
    private readonly TextBlock _modeWarning = Wrapping();

    private readonly TextBlock _address = Wrapping();
    private readonly ComboBox _line = new() { ItemsSource = new[] { "RTS", "DTR" } };
    private readonly CheckBox _inverted = new() { Content = Loc.S("straightKey.invertedPolarityLineCleared") };
    private readonly TextBlock _invertedWarning = Wrapping();
    private readonly TextBlock _portFooter = Secondary("");

    private readonly NumericUpDown _delay = Number(20, 1000, 10);
    private readonly NumericUpDown _maxKeyDown = Number(1, 60, 1);
    private readonly NumericUpDown _heartbeat = Number(300, 5000, 100);

    private readonly Control _serialRow;
    private readonly Control _midiRow;
    private readonly Control _keyTypeRow;
    private readonly Control _speedRow;
    private readonly Control _volumeRow;

    /// True while the controls are filled in, so they don't write it back.
    private bool _updating = true;

    private CwKeySettings Settings => _key.Settings;

    public CwKeyWindow(CwKeyController key)
    {
        _key = key;
        Title = "CW Key";
        Width = 520;
        Height = 860;
        MinWidth = 420;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        Header("straightKey.keyInterface");
        Row("straightKey.interfaceType", InputKind);
        _serialRow = Row("common.port", InterfacePort);
        _midiRow = Row("straightKey.midiDevice", MidiDevice);
        _keyTypeRow = Row("straightKey.keyType", KeyType);
        Row("straightKey.link", LinkText);
        Row("straightKey.device", _deviceText);
        _panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 24,
            Children = { Indicator(_keyLamp, "straightKey.key"), Indicator(_lineLamp, "straightKey.line") },
        });

        Header("straightKey.paddleKeyer");
        _panel.Children.AddRange([Follow, _rigSpeed]);
        _speedRow = Row("straightKey.speed", Speed);
        Row("straightKey.iambicMode", _iambic);
        _panel.Children.AddRange([_reverse, _sidetone]);
        _volumeRow = Row("straightKey.sidetoneVolume", _volume);
        _panel.Children.AddRange([_keyerFooter, Secondary(Loc.S("straightKey.radioMonitorLags"))]);

        Header("straightKey.keying");
        _panel.Children.AddRange([Armed, _refusal, _keyerError, Cutoff, _modeWarning]);

        Header("straightKey.keyingPort");
        Row("straightKey.piKeyer", _address);
        Row("straightKey.line", _line);
        _invertedWarning.Text = Loc.S("straightKey.invertedUnpluggingOrThe");
        _invertedWarning.Foreground = Brushes.Red;
        _panel.Children.AddRange([_inverted, _invertedWarning, _portFooter]);

        Header("straightKey.timing");
        Row("straightKey.playoutDelay", _delay, "ms");
        Row("straightKey.maxKeyDown", _maxKeyDown, "s");
        Row("straightKey.piKeysUpAfter", _heartbeat, "ms");

        LoadSettings();
        ListPorts();
        ListMidiDevices();
        ListenToControls();
        Content = new ScrollViewer { Content = _panel };
        _key.Changed += Refresh;
        Closed += (_, _) => _key.Changed -= Refresh;
        _updating = false;
        Refresh();
    }

    private void LoadSettings()
    {
        InputKind.SelectedIndex = Settings.UseMidi ? 1 : 0;
        KeyType.SelectedIndex = Settings.KeyType == CwKeyType.Straight ? 1 : 0;
        Follow.IsChecked = Settings.KeyerFollowsRig;
        Speed.Value = Settings.KeyerWpm;
        _iambic.SelectedIndex = Settings.IambicModeB ? 1 : 0;
        _reverse.IsChecked = Settings.PaddleReversed;
        _sidetone.IsChecked = Settings.SidetoneOn;
        _volume.Value = Settings.SidetoneLevel * 100;
        _line.SelectedIndex = Settings.KeyingLine == CwKeyingLine.Dtr ? 1 : 0;
        _inverted.IsChecked = Settings.InvertedPolarity;
        _delay.Value = Settings.RemotePlayoutDelayMs;
        _maxKeyDown.Value = Settings.MaxKeyDownSeconds;
        _heartbeat.Value = Settings.RemoteHeartbeatTimeoutMs;
    }

    private void ListenToControls()
    {
        InputKind.SelectionChanged += (_, _) => Apply(() => _key.SetUseMidi(InputKind.SelectedIndex == 1));
        InterfacePort.DropDownOpened += (_, _) => ListPorts();
        InterfacePort.SelectionChanged += (_, _) => Apply(() => _key.SetInterfacePort(Selected(InterfacePort)));
        MidiDevice.DropDownOpened += (_, _) => ListMidiDevices();
        MidiDevice.SelectionChanged += (_, _) => Apply(() => _key.SetMidiDevice(Selected(MidiDevice)));
        KeyType.SelectionChanged += (_, _) => Apply(() => _key.SetKeyType(KeyType.SelectedIndex == 1 ? CwKeyType.Straight : CwKeyType.Paddle));

        Follow.IsCheckedChanged += (_, _) => Apply(() => _key.SetKeyer(d => d.KeyerFollowsRig = Follow.IsChecked == true));
        OnNumber(Speed, value => _key.SetKeyer(d => d.KeyerWpm = value));
        _iambic.SelectionChanged += (_, _) => Apply(() => _key.SetKeyer(d => d.IambicModeB = _iambic.SelectedIndex == 1));
        _reverse.IsCheckedChanged += (_, _) => Apply(() => _key.SetKeyer(d => d.PaddleReversed = _reverse.IsChecked == true));
        _sidetone.IsCheckedChanged += (_, _) => Apply(() => _key.SetKeyer(d => d.SidetoneOn = _sidetone.IsChecked == true));
        _volume.ValueChanged += (_, e) => Apply(() => _key.SetSidetoneLevel(e.NewValue / 100));

        Armed.IsCheckedChanged += (_, _) => Apply(() => _key.SetArmed(Armed.IsChecked == true));

        _line.SelectionChanged += (_, _) => Apply(() => _key.SetKeying(d => d.KeyingLine = _line.SelectedIndex == 1 ? CwKeyingLine.Dtr : CwKeyingLine.Rts));
        _inverted.IsCheckedChanged += (_, _) => Apply(() => _key.SetKeying(d => d.InvertedPolarity = _inverted.IsChecked == true));
        OnNumber(_delay, value => _key.SetTiming(d => d.RemotePlayoutDelayMs = value));
        OnNumber(_maxKeyDown, value => _key.SetTiming(d => d.MaxKeyDownSeconds = value));
        OnNumber(_heartbeat, value => _key.SetTiming(d => d.RemoteHeartbeatTimeoutMs = value));

        void OnNumber(NumericUpDown box, Action<int> set) => box.ValueChanged += (_, e) =>
        {
            if (e.NewValue is { } value)   // null while it is being typed
            {
                Apply(() => set((int)value));
            }
        };
    }

    private void Apply(Action change)
    {
        if (!_updating)
        {
            change();
            Refresh();
        }
    }

    private void ListPorts() => Fill(InterfacePort, Loc.S("common.none"),
        LinuxSerialPort.AvailablePorts().Select(port => new AudioDevice(port, System.IO.Path.GetFileName(port))), Settings.InterfacePort);

    private void ListMidiDevices() => Fill(MidiDevice, Loc.S("straightKey.midiAutomatic"),
        _key.MidiDevices().Select(name => new AudioDevice(name, name)), Settings.MidiDevice);

    /// "" first; the saved one stays listed while it is unplugged.
    private void Fill(ComboBox box, string emptyLabel, IEnumerable<AudioDevice> present, string saved)
    {
        List<AudioDevice> items = [new("", emptyLabel), .. present];
        if (items.All(item => item.Id != saved))
        {
            items.Add(new AudioDevice(saved, System.IO.Path.GetFileName(saved)));
        }
        var wasUpdating = _updating;
        _updating = true;
        box.ItemsSource = items;
        box.SelectedItem = items.First(item => item.Id == saved);
        _updating = wasUpdating;
    }

    private static string Selected(ComboBox box) => (box.SelectedItem as AudioDevice)?.Id ?? "";

    private void Refresh()
    {
        _updating = true;
        var snapshot = _key.Snapshot;
        var midi = Settings.UseMidi;

        _serialRow.IsVisible = !midi;
        _midiRow.IsVisible = _keyTypeRow.IsVisible = midi;
        LinkText.Text = Describe(snapshot.Link);
        Colour(LinkText, snapshot.Link.IsConnected ? null : Brushes.Orange);
        _deviceText.Text = snapshot.DeviceStatus is { } status ? Describe(status) : "—";
        _keyLamp.Fill = snapshot.OperatorKeyDown ? Brushes.LimeGreen : Unlit;
        _lineLamp.Fill = snapshot.Keyed ? Brushes.Red : Unlit;

        _rigSpeed.IsVisible = Settings.KeyerFollowsRig;
        _speedRow.IsVisible = !Settings.KeyerFollowsRig;
        _rigSpeed.Text = _key.RigKeyerWpm is { } rigWpm
            ? Loc.F("straightKey.wpmRig", _key.EffectiveKeyerWpm, rigWpm)
            : Loc.S("straightKey.waitingForTheRigs");
        _sidetone.Content = Loc.S(midi ? "straightKey.sidetoneOnThisPc" : "straightKey.sidetoneOnTheInterface");
        _volumeRow.IsVisible = midi && Settings.SidetoneOn;
        _keyerFooter.Text = Loc.S(midi ? "straightKey.theKeyerRunsOnThisPc" : "straightKey.theKeyerRunsIn");

        Armed.IsChecked = snapshot.Armed;
        Message(_refusal, _key.ArmRefusal, Brushes.Orange);
        Message(_keyerError, snapshot.KeyerError, Brushes.Red);
        if (snapshot.Latch is { } latch)
        {
            Message(Cutoff, Loc.F("straightKey.holdingTheLineUp", latch.Description), Brushes.Red);
        }
        else if (snapshot.Armed && snapshot.Cutoff is { } cutoff)
        {
            Message(Cutoff, Loc.F("straightKey.wontKey", cutoff.Description), Brushes.Orange);
        }
        else
        {
            Message(Cutoff, _key.BlockReason is { } reason ? Loc.F("straightKey.wontKey", reason) : null, Brushes.Gray);
        }
        Message(_modeWarning, _key.ModeWarning, Brushes.Orange);

        _address.Text = _key.PiKeyerAddress;
        _invertedWarning.IsVisible = Settings.InvertedPolarity;
        _portFooter.Text = Loc.F("straightKey.remoteModeThePis", Settings.KeyingLine.WireName());
        _updating = false;
    }

    private string Describe(CwKeyLinkState link) => link.Phase switch
    {
        CwKeyLinkPhase.Closed => !Settings.UseMidi && Settings.InterfacePort.Length == 0
            ? Loc.S("straightKey.noPortSelected") : Loc.S("straightKey.closed"),
        CwKeyLinkPhase.Opening => Loc.S("straightKey.waitingForTheKey"),
        CwKeyLinkPhase.Connected => Settings.UseMidi ? Loc.F("straightKey.connectedTo", link.DeviceId)
            : link.DeviceId == "?" ? Loc.S("common.connected")
            : Loc.F("straightKey.connectedV", link.DeviceId, link.Version),
        _ => link.Message,
    };

    private static string Describe(CwKeyDeviceStatus status) => Loc.F(
        (status.PaddleReversed, status.SidetoneOn) switch
        {
            (false, true) => "straightKey.deviceStatusSidetoneOn",
            (false, false) => "straightKey.deviceStatusSidetoneOff",
            (true, true) => "straightKey.deviceStatusReversedSidetoneOn",
            _ => "straightKey.deviceStatusReversedSidetoneOff",
        }, status.Wpm, status.IambicModeB ? "B" : "A");

    private void Header(string key) => _panel.Children.Add(new TextBlock
    {
        Text = Loc.S(key), FontWeight = FontWeight.SemiBold, FontSize = 16, Margin = new Thickness(0, _panel.Children.Count == 0 ? 0 : 14, 0, 0),
    });

    private Control Row(string labelKey, Control control, string? unit = null)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("170,*,Auto"), ColumnSpacing = 12 };
        row.Children.Add(new TextBlock { Text = Loc.S(labelKey), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(control, control is TextBlock ? null : Loc.S(labelKey));
        row.Children.Add(control);
        if (unit is not null)
        {
            var text = new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(text, 2);
            row.Children.Add(text);
        }
        _panel.Children.Add(row);
        return row;
    }

    private static ComboBox Names() => new() { DisplayMemberBinding = new Avalonia.Data.Binding(nameof(AudioDevice.Name)) };

    private static StackPanel Indicator(Ellipse lamp, string key) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 6,
        Children = { lamp, new TextBlock { Text = Loc.S(key), VerticalAlignment = VerticalAlignment.Center } },
    };

    private static Ellipse Lamp() => new() { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };

    private static TextBlock Wrapping() => new() { TextWrapping = TextWrapping.Wrap };

    private static TextBlock Secondary(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7 };

    private static NumericUpDown Number(int minimum, int maximum, int step) => new()
    {
        Minimum = minimum, Maximum = maximum, Increment = step, FormatString = "0", ParsingNumberStyle = System.Globalization.NumberStyles.Integer,
    };

    private static void Message(TextBlock block, string? text, IBrush brush)
    {
        block.Text = text ?? "";
        block.IsVisible = text is not null;
        Colour(block, brush);
    }

    private static void Colour(TextBlock block, IBrush? brush)
    {
        if (brush is null)
        {
            block.ClearValue(TextBlock.ForegroundProperty);
        }
        else
        {
            block.Foreground = brush;
        }
    }
}
