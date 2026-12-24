using System.Globalization;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.DxCluster;
using FTX1RemoteWindows.Settings;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace FTX1RemoteWindows.Controls;

/// The SDR window's native Kiwi view — the Mac's LocalSDRPanel: native audio
/// and a waterfall from any KiwiSDR (the operator's own from Settings →
/// Devices, or a public one), in place of the station's web page. All the
/// logic is in Services/LocalSdrModel.cs; this is the waterfall, the station
/// row (name and Record), the tuning row, the meter, the rig-link toggles,
/// the spots, the Receiver section and the status line. Built in code, like
/// the SDR window. Until 2026-12 this was the MyKiwiSDR window.
///
/// The SDR window connects and disconnects the model; call Shutdown when the
/// window closes (timers, spots).
public sealed class LocalSdrPanel : UserControl
{
    public LocalSdrModel Model { get; }

    /// The Integrated View draws its TX marker on it.
    public KiwiWaterfallView Waterfall => _waterfall;

    private static readonly int[] Steps = [100, 1_000, 5_000];

    private readonly Grid _root = new() { RowSpacing = 10, Padding = new Thickness(14) };
    private readonly KiwiWaterfallView _waterfall;
    private readonly TextBlock _zoomSpanText = new() { FontFamily = new FontFamily("Consolas"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _passbandText = new() { FontFamily = new FontFamily("Consolas"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly Button _zoomOutButton = new();
    private readonly Button _zoomInButton = new();
    private readonly Button _resetPassbandButton = new();
    private readonly TextBlock _hostText = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 };
    /// The station's name, from the SDR window's model.
    private readonly Func<string> _stationName;
    /// The receiver's name by the meter (the Integrated View, which switches
    /// between two); null in the SDR window.
    private readonly Func<string>? _meterName;
    private readonly TextBlock _meterNameText = new() { FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Bold };
    /// The readout's source TextBlock; VfoDigits draws it in the theme's font.
    private readonly TextBlock _frequencyText = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, TextAlignment = TextAlignment.Right };
    private readonly Border _frequencyBorder = new() { Width = MeterWidth, Height = 50, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.5), Padding = new Thickness(10, 0, 10, 0) };
    private VfoDigits? _frequencyDigits;
    private readonly TextBox _frequencyBox = new() { Width = 120, FontFamily = new FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Center, PlaceholderText = "kHz" };
    private readonly List<(KiwiSdrMode Mode, ToggleButton Button)> _modeButtons = [];
    /// The main window's meter size (280:120), on the analog face.
    private const double MeterWidth = 190;
    private readonly SMeter _meter = new(isSub: false, receiveOnly: true, label: "SDR") { Width = MeterWidth };
    private readonly TextBlock _sUnitsText = new() { FontFamily = new FontFamily("Consolas"), FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.Bold };
    private readonly TextBlock _dbmText = new() { FontFamily = new FontFamily("Consolas"), FontSize = 14 };
    private readonly TextBlock _overloadText = new() { Foreground = new SolidColorBrush(Colors.OrangeRed), VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _volumeSlider = new() { Minimum = 0, Maximum = 1, StepFrequency = 0.01, Width = 140, VerticalAlignment = VerticalAlignment.Center };
    private readonly ToggleButton _muteButton = new();
    private readonly ToggleSwitch _followSwitch = new() { OnContent = Loc.S("localSdr.followRig"), OffContent = Loc.S("localSdr.followRig"), MinWidth = 0 };
    private readonly ToggleSwitch _followWidthSwitch = new() { OnContent = Loc.S("localSdr.followRigWidth"), OffContent = Loc.S("localSdr.followRigWidth"), MinWidth = 0 };
    private readonly ToggleSwitch _tuneSwitch = new() { OnContent = Loc.S("localSdr.tuneRig"), OffContent = Loc.S("localSdr.tuneRig"), MinWidth = 0 };
    private readonly ToggleSwitch _muteTxSwitch = new() { OnContent = Loc.S("localSdr.muteOnTx"), OffContent = Loc.S("localSdr.muteOnTx"), MinWidth = 0 };
    private readonly ToggleSwitch _pauseWaterfallSwitch = new() { OnContent = Loc.S("localSdr.pauseWaterfallOnTx"), OffContent = Loc.S("localSdr.pauseWaterfallOnTx"), MinWidth = 0 };
    private readonly TextBlock _rigLinkText = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _followSideBox = new() { MinWidth = 90, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _followedSideText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    /// The Kiwi's receiver rows and the RTL-SDR's, shown by session kind.
    private readonly List<FrameworkElement> _kiwiRows = [];
    private readonly List<FrameworkElement> _rtlRows = [];
    private readonly TextBlock _statusText = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly Expander _receiverExpander = new() { Header = Loc.S("localSdr.receiver"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
    private readonly StackPanel _receiverPanel = new() { Spacing = 8 };

    private readonly Button _recordButton = new();
    private readonly DispatcherQueueTimer _elapsedTimer;

    // DX cluster spots on the waterfall: off whenever the window opens.
    private readonly DxSpotStore _spots;
    private readonly ToggleSwitch _dxLabelsSwitch = new() { OnContent = Loc.S("localSdr.dxLabels.toggle"), OffContent = Loc.S("localSdr.dxLabels.toggle"), MinWidth = 0 };
    private readonly ToggleSwitch _spotsSwitch = new() { OnContent = Loc.S("localSdr.spots.toggle"), OffContent = Loc.S("localSdr.spots.toggle"), MinWidth = 0 };
    private readonly TextBlock _spotsText = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly DispatcherQueueTimer _spotsTimer;
    private int _spotsTicks;

    private bool _suppress;
    private bool _frequencyFocused;

    public LocalSdrPanel(LocalSdrModel model, Func<string> stationName, Func<string>? meterName = null)
    {
        Model = model;
        _stationName = stationName;
        _meterName = meterName;
        _waterfall = new KiwiWaterfallView(Model) { MinHeight = 240 };
        for (var i = 0; i < 9; i++)
        {
            _root.RowDefinitions.Add(new RowDefinition { Height = i == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        }
        AddRow(0, _waterfall);
        AddRow(1, BuildZoomRow());
        AddRow(2, BuildConnectionRow());
        AddRow(3, BuildTuningRow());
        AddRow(4, BuildMeterRow());
        AddRow(5, BuildRigLinkRow());
        _spots = new DxSpotStore(() => AppSettings.LocalSdr.DxClusterHost, () => AppSettings.Callsign,
            action => DispatcherQueue.TryEnqueue(() => action()), log: AppLog.Write);
        AddRow(6, BuildSpotsRow());
        BuildReceiverSection();
        AddRow(7, _receiverExpander);
        _statusText.Foreground = new SolidColorBrush(Colors.Gray);
        AddRow(8, _statusText);
        _waterfall.AttachSpots(_spots);
        _spotsTimer = DispatcherQueue.CreateTimer();
        _spotsTimer.Interval = TimeSpan.FromSeconds(0.5);
        _spotsTimer.Tick += (_, _) =>
        {
            _spots.Tick();
            // Old tags fade: redraw now and then even with no new spot.
            if (++_spotsTicks % 60 == 0)
            {
                _waterfall.RefreshSpots();
            }
        };
        _spots.Changed += RefreshSpotsText;

        _elapsedTimer = DispatcherQueue.CreateTimer();
        _elapsedTimer.Interval = TimeSpan.FromSeconds(1);
        _elapsedTimer.Tick += (_, _) => UpdateRecordButton();

        Content = _root;
        ApplyTheme();
        Model.Changed += Refresh;
        Model.MeterChanged += RefreshMeter;
        Refresh();
        RefreshMeter();
    }

    /// The SDR window closed: stop the timers and the spots (off whenever the
    /// window opens again). The window ends the session itself.
    public void Shutdown()
    {
        Model.Changed -= Refresh;
        Model.MeterChanged -= RefreshMeter;
        _elapsedTimer.Stop();
        _spotsTimer.Stop();
        _spots.Changed -= RefreshSpotsText;
        _spots.SetEnabled(false);
    }

    private void AddRow(int row, FrameworkElement element)
    {
        Grid.SetRow(element, row);
        _root.Children.Add(element);
    }

    /// Follows Settings → Appearance, like the main window.
    public void ApplyTheme()
    {
        ThemeEngine.ApplyTo(_root);
        _meter.ApplyStyle();
        _root.Background = ThemeEngine.WindowBackground;
        var (vfo, font) = VfoDigits.Effective();
        _frequencyBorder.Background = ThemeEngine.ToBrush(vfo.Background);
        _frequencyBorder.BorderBrush = ThemeEngine.ToBrush(vfo.Border);
        _frequencyDigits?.Apply(vfo, font);
    }

    // MARK: Rows

    private FrameworkElement BuildZoomRow()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _zoomOutButton.Content = new FontIcon { Glyph = "", FontSize = 14 };
        _zoomInButton.Content = new FontIcon { Glyph = "", FontSize = 14 };
        ToolTipService.SetToolTip(_zoomOutButton, Loc.S("localSdr.zoomOut"));
        ToolTipService.SetToolTip(_zoomInButton, Loc.S("localSdr.zoomIn"));
        AutomationProperties_Name(_zoomOutButton, Loc.S("localSdr.zoomOut"));
        AutomationProperties_Name(_zoomInButton, Loc.S("localSdr.zoomIn"));
        _zoomOutButton.Click += (_, _) => Model.Zoom(-1);
        _zoomInButton.Click += (_, _) => Model.Zoom(1);
        ToolTipService.SetToolTip(_passbandText, Loc.S("localSdr.passband.readoutHelp"));
        _resetPassbandButton.Content = Loc.S("localSdr.passband.reset");
        ToolTipService.SetToolTip(_resetPassbandButton, Loc.S("localSdr.passband.resetHelp"));
        _resetPassbandButton.Click += (_, _) => Model.ResetPassband();
        row.Children.Add(_zoomOutButton);
        row.Children.Add(_zoomInButton);
        row.Children.Add(_zoomSpanText);
        row.Children.Add(_passbandText);
        row.Children.Add(_resetPassbandButton);
        var display = new KiwiDisplayControls(_waterfall) { Margin = new Thickness(12, 0, 0, 0) };
        row.Children.Add(display);
        return row;
    }

    /// The station's name and Record (Connect and Recordings are in the SDR
    /// window's toolbar).
    private FrameworkElement BuildConnectionRow()
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(_hostText);
        _recordButton.Click += (_, _) => Model.ToggleRecording();
        Grid.SetColumn(_recordButton, 1);
        row.Children.Add(_recordButton);
        return row;
    }

    private FrameworkElement BuildTuningRow()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        // In a box like the meter's under it, same width, in the VFO boxes'
        // themed digits.
        var frequencyGrid = new Grid();
        frequencyGrid.Children.Add(_frequencyText);
        // Nine digits (an RTL-SDR above 100 MHz) shrink to fit the box.
        _frequencyBorder.Child = new Viewbox { Child = frequencyGrid, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Right };
        _frequencyDigits = new VfoDigits(_frequencyText, frequencyGrid);
        row.Children.Add(_frequencyBorder);
        ToolTipService.SetToolTip(_frequencyBox, Loc.S("localSdr.frequencyHelp"));
        _frequencyBox.GotFocus += (_, _) => _frequencyFocused = true;
        _frequencyBox.LostFocus += (_, _) =>
        {
            _frequencyFocused = false;
            _frequencyBox.Text = KHzText(Model.FrequencyHz);
        };
        _frequencyBox.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                CommitFrequency();
                e.Handled = true;
            }
        };
        row.Children.Add(_frequencyBox);
        foreach (var step in Steps)
        {
            var group = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var down = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 } };
            var up = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 } };
            down.Click += (_, _) => Model.Step(-step);
            up.Click += (_, _) => Model.Step(step);
            group.Children.Add(down);
            group.Children.Add(new TextBlock
            {
                Text = step >= 1000 ? $"{step / 1000} kHz" : $"{step} Hz",
                FontSize = 12,
                MinWidth = 40,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
            group.Children.Add(up);
            row.Children.Add(group);
        }
        var modes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        // Every mode's button; WFM shows only for an RTL-SDR (Refresh).
        foreach (var mode in Enum.GetValues<KiwiSdrMode>())
        {
            var button = new ToggleButton { Content = mode.Label(), MinWidth = 52 };
            button.Click += (_, _) => Model.SelectMode(mode);
            _modeButtons.Add((mode, button));
            modes.Children.Add(button);
        }
        row.Children.Add(modes);
        return row;
    }

    private FrameworkElement BuildMeterRow()
    {
        var row = new Grid { ColumnSpacing = 16 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var meter = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        meter.Children.Add(_meter);
        var readout = new StackPanel { Spacing = 4, MinWidth = 90, VerticalAlignment = VerticalAlignment.Center };
        if (_meterName is not null)
        {
            readout.Children.Add(_meterNameText);
        }
        readout.Children.Add(_sUnitsText);
        readout.Children.Add(_dbmText);
        readout.Children.Add(_overloadText);
        meter.Children.Add(readout);
        row.Children.Add(meter);

        var audio = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        audio.Children.Add(new FontIcon { Glyph = "", FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        ToolTipService.SetToolTip(_volumeSlider, Loc.S("localSdr.volume"));
        _volumeSlider.ValueChanged += (_, e) =>
        {
            if (!_suppress)
            {
                Model.Volume = e.NewValue;
            }
        };
        audio.Children.Add(_volumeSlider);
        _muteButton.Click += (_, _) => Model.ToggleMuted();
        audio.Children.Add(_muteButton);
        Grid.SetColumn(audio, 1);
        row.Children.Add(audio);
        return row;
    }

    private FrameworkElement BuildSpotsRow()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        ToolTipService.SetToolTip(_dxLabelsSwitch, Loc.S("localSdr.dxLabels.toggleHelp"));
        _dxLabelsSwitch.IsOn = Model.DxLabels.Enabled;
        _dxLabelsSwitch.Toggled += (_, _) => Model.DxLabels.SetEnabled(_dxLabelsSwitch.IsOn);
        row.Children.Add(_dxLabelsSwitch);
        ToolTipService.SetToolTip(_spotsSwitch, Loc.S("localSdr.spots.toggleHelp"));
        _spotsSwitch.Toggled += (_, _) =>
        {
            _spots.SetEnabled(_spotsSwitch.IsOn);
            if (_spotsSwitch.IsOn) { _spotsTimer.Start(); } else { _spotsTimer.Stop(); }
        };
        row.Children.Add(_spotsSwitch);
        row.Children.Add(_spotsText);
        RefreshSpotsText();
        return row;
    }

    private void RefreshSpotsText()
    {
        var problem = _spots.Status is DxSpotStore.State.NeedsCallsign or DxSpotStore.State.BadHost or DxSpotStore.State.Failed;
        _spotsText.Foreground = new SolidColorBrush(problem ? Colors.Orange : Colors.Gray);
        _spotsText.Text = SpotsStatusText(_spots);
    }

    internal static string SpotsStatusText(DxSpotStore spots)
    {
        var host = spots.HostShown;
        return spots.Status switch
        {
            DxSpotStore.State.Off => "",
            DxSpotStore.State.NeedsCallsign => Loc.S("localSdr.spots.needsCallsign"),
            DxSpotStore.State.BadHost => Loc.F("localSdr.spots.badHost", host),
            DxSpotStore.State.Connecting or DxSpotStore.State.LoggingIn => Loc.F("localSdr.spots.connecting", host),
            DxSpotStore.State.Connected => Loc.F("localSdr.spots.connected", host, spots.Spots.Count),
            _ => spots.Retrying ? Loc.F("localSdr.spots.retrying", Reason(spots, host)) : Reason(spots, host),
        };
    }

    private static string Reason(DxSpotStore spots, string host) => spots.Problem switch
    {
        DxClusterProblem.HostNotFound => Loc.F("localSdr.spots.problem.hostNotFound", host),
        DxClusterProblem.Refused => Loc.F("localSdr.spots.problem.refused", host),
        DxClusterProblem.TimedOut => Loc.F("localSdr.spots.problem.timedOut", host),
        DxClusterProblem.PasswordRequired => Loc.F("localSdr.spots.problem.password", host),
        DxClusterProblem.Other when spots.ProblemDetail.Length > 0 => spots.ProblemDetail,
        _ => Loc.F("localSdr.spots.problem.closed", host),
    };

    private FrameworkElement BuildRigLinkRow()
    {
        var row = new Grid { ColumnSpacing = 14 };
        for (var i = 0; i < 7; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 6 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        }
        // Which receiver Follow/Tune rig use: Auto / MAIN / SUB.
        var sideRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        _followSideBox.Items.Add(new ComboBoxItem { Content = Loc.S("localSdr.followSide.auto"), Tag = SdrFollowSide.Auto });
        _followSideBox.Items.Add(new ComboBoxItem { Content = "MAIN", Tag = SdrFollowSide.Main });
        _followSideBox.Items.Add(new ComboBoxItem { Content = "SUB", Tag = SdrFollowSide.Sub });
        ToolTipService.SetToolTip(_followSideBox, Loc.S("localSdr.followSideHelp"));
        AutomationProperties.SetName(_followSideBox, Loc.S("localSdr.followSide"));
        _followSideBox.SelectionChanged += (_, _) =>
        {
            if (!_suppress && _followSideBox.SelectedItem is ComboBoxItem { Tag: SdrFollowSide side })
            {
                Model.FollowSide = side;
            }
        };
        sideRow.Children.Add(_followSideBox);
        sideRow.Children.Add(_followedSideText);
        sideRow.Visibility = Model.LockedRigLink ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(sideRow, 5);
        row.Children.Add(sideRow);
        ToolTipService.SetToolTip(_followWidthSwitch, Loc.S("localSdr.followRigWidthHelp"));
        _followWidthSwitch.Toggled += (_, _) => { if (!_suppress) { Model.SetFollowRigWidth(_followWidthSwitch.IsOn); } };
        ToolTipService.SetToolTip(_followSwitch, Loc.S("localSdr.followRigHelp"));
        ToolTipService.SetToolTip(_tuneSwitch, Loc.S("localSdr.tuneRigHelp"));
        ToolTipService.SetToolTip(_muteTxSwitch, Loc.S("localSdr.muteOnTxHelp"));
        _followSwitch.Toggled += (_, _) => { if (!_suppress) { Model.FollowRig = _followSwitch.IsOn; } };
        _tuneSwitch.Toggled += (_, _) => { if (!_suppress) { Model.TuneRig = _tuneSwitch.IsOn; } };
        _muteTxSwitch.Toggled += (_, _) => { if (!_suppress) { Model.MuteOnTransmit = _muteTxSwitch.IsOn; } };
        // A locked link (the Integrated View) keeps Follow and Tune rig on itself.
        if (Model.LockedRigLink)
        {
            _followSwitch.Visibility = Visibility.Collapsed;
            _tuneSwitch.Visibility = Visibility.Collapsed;
        }
        row.Children.Add(_followSwitch);
        Grid.SetColumn(_followWidthSwitch, 1);
        row.Children.Add(_followWidthSwitch);
        Grid.SetColumn(_tuneSwitch, 2);
        row.Children.Add(_tuneSwitch);
        Grid.SetColumn(_muteTxSwitch, 3);
        row.Children.Add(_muteTxSwitch);
        ToolTipService.SetToolTip(_pauseWaterfallSwitch, Loc.S("localSdr.pauseWaterfallOnTxHelp"));
        _pauseWaterfallSwitch.Toggled += (_, _) => { if (!_suppress) { AppSettings.PauseWaterfallOnTransmit = _pauseWaterfallSwitch.IsOn; } };
        Grid.SetColumn(_pauseWaterfallSwitch, 4);
        row.Children.Add(_pauseWaterfallSwitch);
        Grid.SetColumn(_rigLinkText, 6);
        row.Children.Add(_rigLinkText);
        return row;
    }

    // MARK: Receiver section

    private readonly List<Action> _receiverRefreshers = [];

    private void BuildReceiverSection()
    {
        _receiverExpander.Content = _receiverPanel;

        // AGC: threshold + decay while on, manual gain while off.
        var agc = Row();
        var agcSwitch = new ToggleSwitch { OnContent = "AGC", OffContent = "AGC", MinWidth = 0 };
        ToolTipService.SetToolTip(agcSwitch, Loc.S("localSdr.receiver.agcHelp"));
        agcSwitch.Toggled += (_, _) => { if (!_suppress) { Model.UpdateReceiver(r => r with { Agc = agcSwitch.IsOn }); } };
        agc.Children.Add(agcSwitch);
        var threshold = Knob(agc, "localSdr.receiver.threshold", KiwiReceiverSettings.ThresholdMin, KiwiReceiverSettings.ThresholdMax, 1,
                             v => Model.UpdateReceiver(r => r with { Threshold = (int)v }), r => r.Threshold, v => $"{v:0} dB");
        var decay = Knob(agc, "localSdr.receiver.decay", KiwiReceiverSettings.DecayMin, KiwiReceiverSettings.DecayMax, KiwiReceiverSettings.DecayStep,
                         v => Model.UpdateReceiver(r => r with { Decay = (int)v }), r => r.Decay, v => $"{v:0} ms");
        var gain = Knob(agc, "localSdr.receiver.manualGain", KiwiReceiverSettings.ManualGainMin, KiwiReceiverSettings.ManualGainMax, 1,
                        v => Model.UpdateReceiver(r => r with { ManualGain = (int)v }), r => r.ManualGain, v => $"{v:0} dB");
        _receiverRefreshers.Add(() =>
        {
            var on = Model.Receiver.Agc;
            agcSwitch.IsOn = on;
            threshold.Visibility = decay.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            gain.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        });
        _receiverPanel.Children.Add(agc);
        _kiwiRows.Add(agc);

        // Noise blanker.
        var nb = Row();
        nb.Children.Add(Label("NB"));
        var nbBox = new ComboBox { MinWidth = 120 };
        nbBox.Items.Add(new ComboBoxItem { Content = Loc.S("localSdr.receiver.off"), Tag = KiwiNoiseBlanker.Off });
        nbBox.Items.Add(new ComboBoxItem { Content = Loc.S("localSdr.receiver.standard"), Tag = KiwiNoiseBlanker.Standard });
        nbBox.Items.Add(new ComboBoxItem { Content = "Wild", Tag = KiwiNoiseBlanker.Wild });
        ToolTipService.SetToolTip(nbBox, Loc.S("localSdr.receiver.noiseBlankerHelp"));
        nbBox.SelectionChanged += (_, _) =>
        {
            if (!_suppress && nbBox.SelectedItem is ComboBoxItem { Tag: KiwiNoiseBlanker kind })
            {
                Model.UpdateReceiver(r => r with { NoiseBlanker = kind });
            }
        };
        nb.Children.Add(nbBox);
        var gate = Knob(nb, "localSdr.receiver.gate", KiwiReceiverSettings.GateMin, KiwiReceiverSettings.GateMax, KiwiReceiverSettings.GateStep,
                        v => Model.UpdateReceiver(r => r with { Gate = (int)v }), r => r.Gate, v => $"{v:0}");
        var blankerThreshold = Knob(nb, "localSdr.receiver.threshold", KiwiReceiverSettings.BlankerThresholdMin, KiwiReceiverSettings.BlankerThresholdMax, 1,
                                    v => Model.UpdateReceiver(r => r with { BlankerThreshold = (int)v }), r => r.BlankerThreshold, v => $"{v:0}");
        var wild = Knob(nb, "localSdr.receiver.threshold", KiwiReceiverSettings.WildThresholdMin, KiwiReceiverSettings.WildThresholdMax, KiwiReceiverSettings.WildThresholdStep,
                        v => Model.UpdateReceiver(r => r with { WildThreshold = Math.Round(v, 2) }), r => r.WildThreshold, v => v.ToString("0.00", CultureInfo.InvariantCulture));
        _receiverRefreshers.Add(() =>
        {
            foreach (var item in nbBox.Items.OfType<ComboBoxItem>().Where(i => (KiwiNoiseBlanker)i.Tag == Model.Receiver.NoiseBlanker))
            {
                nbBox.SelectedItem = item;
            }
            gate.Visibility = blankerThreshold.Visibility = Model.Receiver.NoiseBlanker == KiwiNoiseBlanker.Standard ? Visibility.Visible : Visibility.Collapsed;
            wild.Visibility = Model.Receiver.NoiseBlanker == KiwiNoiseBlanker.Wild ? Visibility.Visible : Visibility.Collapsed;
        });
        _receiverPanel.Children.Add(nb);
        _kiwiRows.Add(nb);

        // Noise filter.
        var nr = Row();
        nr.Children.Add(Label("NR"));
        var nrBox = new ComboBox { MinWidth = 120 };
        nrBox.Items.Add(new ComboBoxItem { Content = Loc.S("localSdr.receiver.off"), Tag = KiwiNoiseFilter.Off });
        nrBox.Items.Add(new ComboBoxItem { Content = "WDSP", Tag = KiwiNoiseFilter.Wdsp });
        nrBox.Items.Add(new ComboBoxItem { Content = "LMS", Tag = KiwiNoiseFilter.Lms });
        nrBox.Items.Add(new ComboBoxItem { Content = "Spectral", Tag = KiwiNoiseFilter.Spectral });
        ToolTipService.SetToolTip(nrBox, Loc.S("localSdr.receiver.noiseFilterHelp"));
        nrBox.SelectionChanged += (_, _) =>
        {
            if (!_suppress && nrBox.SelectedItem is ComboBoxItem { Tag: KiwiNoiseFilter filter })
            {
                Model.UpdateReceiver(r => r.WithNoiseFilter(filter));
            }
        };
        nr.Children.Add(nrBox);
        var denoise = new CheckBox { Content = Loc.S("localSdr.receiver.denoise"), MinWidth = 0 };
        var autonotch = new CheckBox { Content = Loc.S("localSdr.receiver.autonotch"), MinWidth = 0 };
        denoise.Click += (_, _) => Model.UpdateReceiver(r => r with { Denoise = denoise.IsChecked == true });
        autonotch.Click += (_, _) => Model.UpdateReceiver(r => r with { Autonotch = autonotch.IsChecked == true });
        nr.Children.Add(denoise);
        nr.Children.Add(autonotch);
        _receiverRefreshers.Add(() =>
        {
            foreach (var item in nrBox.Items.OfType<ComboBoxItem>().Where(i => (KiwiNoiseFilter)i.Tag == Model.Receiver.NoiseFilter))
            {
                nrBox.SelectedItem = item;
            }
            var separate = Model.Receiver.NoiseFilter is KiwiNoiseFilter.Wdsp or KiwiNoiseFilter.Lms;
            denoise.Visibility = autonotch.Visibility = separate ? Visibility.Visible : Visibility.Collapsed;
            denoise.IsChecked = Model.Receiver.Denoise;
            autonotch.IsChecked = Model.Receiver.Autonotch;
        });
        _receiverPanel.Children.Add(nr);
        _kiwiRows.Add(nr);
        BuildRtlRows();
    }

    /// An RTL-SDR's controls: tuner gain (auto or one of the R820T's steps),
    /// frequency correction and the FM/WFM noise squelch.
    private void BuildRtlRows()
    {
        var gains = RtlTcpProtocol.R820tGains;
        var gainRow = Row();
        var autoGain = new ToggleSwitch { OnContent = Loc.S("localSdr.receiver.rtlAutoGain"), OffContent = Loc.S("localSdr.receiver.rtlAutoGain"), MinWidth = 0 };
        ToolTipService.SetToolTip(autoGain, Loc.S("localSdr.receiver.rtlAutoGainHelp"));
        var gainBox = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        gainBox.Children.Add(new TextBlock { Text = Loc.S("localSdr.receiver.rtlGain"), VerticalAlignment = VerticalAlignment.Center });
        var gainSlider = new Slider { Minimum = 0, Maximum = gains.Length - 1, StepFrequency = 1, Width = 180, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(gainSlider, Loc.S("localSdr.receiver.rtlGain"));
        var gainText = new TextBlock { FontFamily = new FontFamily("Consolas"), MinWidth = 64, VerticalAlignment = VerticalAlignment.Center };
        gainBox.Children.Add(gainSlider);
        gainBox.Children.Add(gainText);
        autoGain.Toggled += (_, _) =>
        {
            if (!_suppress)
            {
                Model.SetRtlGain(autoGain.IsOn ? null : AppSettings.LocalSdr.RtlGainTenthsDb is >= 0 and var saved ? saved : 297);
            }
        };
        gainSlider.ValueChanged += (_, e) =>
        {
            var tenths = gains[Math.Clamp((int)Math.Round(e.NewValue), 0, gains.Length - 1)];
            gainText.Text = (tenths / 10.0).ToString("0.0", CultureInfo.InvariantCulture) + " dB";
            if (!_suppress)
            {
                Model.SetRtlGain(tenths);
            }
        };
        gainRow.Children.Add(autoGain);
        gainRow.Children.Add(gainBox);
        _receiverRefreshers.Add(() =>
        {
            autoGain.IsOn = Model.RtlGainTenthsDb is null;
            gainBox.Visibility = Model.RtlGainTenthsDb is null ? Visibility.Collapsed : Visibility.Visible;
            if (Model.RtlGainTenthsDb is { } tenths)
            {
                var index = 0;
                for (var i = 0; i < gains.Length; i++)
                {
                    if (Math.Abs(gains[i] - tenths) < Math.Abs(gains[index] - tenths))
                    {
                        index = i;
                    }
                }
                gainSlider.Value = index;
                gainText.Text = (gains[index] / 10.0).ToString("0.0", CultureInfo.InvariantCulture) + " dB";
            }
        });
        _receiverPanel.Children.Add(gainRow);
        _rtlRows.Add(gainRow);

        var ppmRow = Row();
        ppmRow.Children.Add(new TextBlock { Text = Loc.S("localSdr.receiver.rtlPPM"), VerticalAlignment = VerticalAlignment.Center });
        var ppmBox = new NumberBox
        {
            Minimum = LocalSdrModel.RtlPpmRange.Min,
            Maximum = LocalSdrModel.RtlPpmRange.Max,
            SmallChange = 1,
            LargeChange = 10,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Width = 130,
        };
        ToolTipService.SetToolTip(ppmBox, Loc.S("localSdr.receiver.rtlPPMHelp"));
        AutomationProperties.SetName(ppmBox, Loc.S("localSdr.receiver.rtlPPM"));
        ppmBox.ValueChanged += (_, e) =>
        {
            if (!_suppress && !double.IsNaN(e.NewValue))
            {
                Model.RtlPpm = (int)Math.Round(e.NewValue);
            }
        };
        ppmRow.Children.Add(ppmBox);
        ppmRow.Children.Add(new TextBlock { Text = "ppm", VerticalAlignment = VerticalAlignment.Center });
        _receiverRefreshers.Add(() => ppmBox.Value = Model.RtlPpm);
        _receiverPanel.Children.Add(ppmRow);
        _rtlRows.Add(ppmRow);

        var squelchRow = Row();
        squelchRow.Children.Add(new TextBlock { Text = Loc.S("localSdr.receiver.fmSquelch"), VerticalAlignment = VerticalAlignment.Center });
        var squelch = new Slider { Minimum = 0, Maximum = 1, StepFrequency = 0.01, Width = 180, VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(squelch, Loc.S("localSdr.receiver.fmSquelchHelp"));
        AutomationProperties.SetName(squelch, Loc.S("localSdr.receiver.fmSquelch"));
        var squelchText = new TextBlock { FontFamily = new FontFamily("Consolas"), MinWidth = 48, VerticalAlignment = VerticalAlignment.Center };
        squelch.ValueChanged += (_, e) =>
        {
            squelchText.Text = e.NewValue <= 0 ? Loc.S("localSdr.receiver.squelchOff") : $"{e.NewValue * 100:0}%";
            if (!_suppress)
            {
                Model.FmSquelch = e.NewValue;
            }
        };
        squelchRow.Children.Add(squelch);
        squelchRow.Children.Add(squelchText);
        _receiverRefreshers.Add(() =>
        {
            squelch.Value = Model.FmSquelch;
            squelchText.Text = Model.FmSquelch <= 0 ? Loc.S("localSdr.receiver.squelchOff") : $"{Model.FmSquelch * 100:0}%";
        });
        _receiverPanel.Children.Add(squelchRow);
        _rtlRows.Add(squelchRow);

        _receiverRefreshers.Add(() =>
        {
            foreach (var row in _kiwiRows)
            {
                row.Visibility = Model.IsRtl ? Visibility.Collapsed : Visibility.Visible;
            }
            foreach (var row in _rtlRows)
            {
                row.Visibility = Model.IsRtl ? Visibility.Visible : Visibility.Collapsed;
            }
        });
    }

    private static StackPanel Row() => new() { Orientation = Orientation.Horizontal, Spacing = 14 };

    private static TextBlock Label(string text) => new() { Text = text, Width = 34, VerticalAlignment = VerticalAlignment.Center };

    /// A labelled slider with a readout, added to "row"; commits on every
    /// change (the model throttles what goes out).
    private FrameworkElement Knob(Panel row, string labelKey, double min, double max, double step,
                                  Action<double> set, Func<KiwiReceiverSettings, double> get, Func<double, string> format)
    {
        var box = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        box.Children.Add(new TextBlock { Text = Loc.S(labelKey), VerticalAlignment = VerticalAlignment.Center });
        var slider = new Slider { Minimum = min, Maximum = max, StepFrequency = step, Width = 150, VerticalAlignment = VerticalAlignment.Center };
        var readout = new TextBlock { FontFamily = new FontFamily("Consolas"), MinWidth = 56, VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += (_, e) =>
        {
            readout.Text = format(e.NewValue);
            if (!_suppress)
            {
                set(e.NewValue);
            }
        };
        box.Children.Add(slider);
        box.Children.Add(readout);
        row.Children.Add(box);
        _receiverRefreshers.Add(() => slider.Value = get(Model.Receiver));
        return box;
    }

    // MARK: Refresh

    /// The station's and meter's names changed without the model changing.
    public void RefreshNames()
    {
        _hostText.Text = _stationName();
        if (_meterName is not null)
        {
            _meterNameText.Text = _meterName();
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_meter, _meterName());
        }
    }

    private void Refresh()
    {
        _suppress = true;
        try
        {
            _dxLabelsSwitch.IsEnabled = !Model.IsRtl;
            RefreshNames();

            _frequencyText.Text = DottedHz(Model.FrequencyHz);
            if (!_frequencyFocused)
            {
                _frequencyBox.Text = KHzText(Model.FrequencyHz);
            }
            var available = Model.AvailableModes;
            foreach (var (mode, button) in _modeButtons)
            {
                button.IsChecked = mode == Model.Mode;
                button.Visibility = available.Contains(mode) ? Visibility.Visible : Visibility.Collapsed;
            }

            _zoomOutButton.IsEnabled = Model.CanZoomOut;
            _zoomInButton.IsEnabled = Model.CanZoomIn;
            _zoomSpanText.Text = Model.View is { } view ? SpanText(Model.Geometry.SpanHz(view.Zoom)) : "";
            _passbandText.Text = $"{Model.Passband.RangeText(Model.Mode)} · {Model.Passband.Width} Hz";
            _resetPassbandButton.IsEnabled = !Model.IsPassbandDefault;

            _volumeSlider.Value = Model.Volume;
            _muteButton.IsChecked = Model.IsMuted;
            _muteButton.Content = Model.IsMuted ? Loc.S("localSdr.muted") : Loc.S("localSdr.mute");
            _muteButton.Foreground = Model.IsMuted ? new SolidColorBrush(Colors.IndianRed) : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];

            _followSwitch.IsOn = Model.FollowRig;
            _followWidthSwitch.IsOn = Model.FollowRigWidth;
            _followWidthSwitch.IsEnabled = Model.FollowRig;
            _tuneSwitch.IsOn = Model.TuneRig;
            _muteTxSwitch.IsOn = Model.MuteOnTransmit;
            _pauseWaterfallSwitch.IsOn = AppSettings.PauseWaterfallOnTransmit;
            foreach (var item in _followSideBox.Items.OfType<ComboBoxItem>().Where(i => (SdrFollowSide)i.Tag == Model.FollowSide))
            {
                _followSideBox.SelectedItem = item;
            }
            _followedSideText.Text = Model.FollowSide == SdrFollowSide.Auto && Model.IsConnected && Model.FollowedSide is { } followed
                ? "→ " + (followed == Models.FilterSide.Main ? "MAIN" : "SUB")
                : "";
            _rigLinkText.Text = RigLinkText();
            _rigLinkText.Foreground = Model.RigLinkNote is null
                ? new SolidColorBrush(Colors.Gray)
                : new SolidColorBrush(Colors.Orange);

            foreach (var refresh in _receiverRefreshers)
            {
                refresh();
            }
            _statusText.Text = Model.RecordingNote is { } note ? $"{StatusText()} · {note}" : StatusText();
            UpdateRecordButton();
        }
        finally
        {
            _suppress = false;
        }
        _waterfall.Refresh();
    }

    private void UpdateRecordButton()
    {
        if (Model.IsRecording)
        {
            var elapsed = Model.SegmentStartedAt is { } started
                ? " " + (DateTime.Now - started).ToString(@"m\:ss")
                : "";
            _recordButton.Content = Loc.S("common.stop") + elapsed;
            _recordButton.Foreground = new SolidColorBrush(Colors.Red);
            _recordButton.IsEnabled = true;
            ToolTipService.SetToolTip(_recordButton, Loc.S("localSdr.stopRecordingHelp"));
            if (!_elapsedTimer.IsRunning)
            {
                _elapsedTimer.Start();
            }
        }
        else
        {
            var ready = Model.State == LocalSdrModel.ConnectionState.Connected;
            _recordButton.Content = Loc.S("localSdr.record");
            _recordButton.ClearValue(Control.ForegroundProperty);
            _recordButton.IsEnabled = ready;
            ToolTipService.SetToolTip(_recordButton, Loc.S(ready ? "localSdr.recordHelp" : "localSdr.recordNeedsConnection"));
            _elapsedTimer.Stop();
        }
    }

    private void RefreshMeter()
    {
        if (Model.MeterDbm is { } dbm)
        {
            // The face's dB-over-S9 is dBm + 73.
            _meter.Update(dbm + 73, new MeterReadings(null, null, null), false);
            _sUnitsText.Text = SUnits(dbm);
            _dbmText.Text = $"{dbm:0} dBm";
        }
        else
        {
            _meter.Reset();
            _sUnitsText.Text = "S–";
            _dbmText.Text = "— dBm";
        }
        _overloadText.Text = Model.MeterOverload ? Loc.S("localSdr.adcOverload") : "";
    }

    /// S-units with S9 = −73 dBm and 6 dB a unit, then dB over S9.
    private static string SUnits(double dbm)
    {
        if (dbm >= -73)
        {
            var over = (int)Math.Round(dbm + 73);
            return over <= 0 ? "S9" : $"S9+{over}";
        }
        return $"S{Math.Max(0, (int)Math.Round((dbm + 127) / 6))}";
    }

    /// Only a warning (out of range, a refused tune); nothing when all is well.
    private string RigLinkText() => Model.RigLinkNote ?? "";

    private string StatusText() => Model.State switch
    {
        LocalSdrModel.ConnectionState.Disconnected => Model.IsLoadingPassword
            ? Loc.S("localSdr.status.readingPassword")
            : Loc.S("localSdr.status.disconnected"),
        LocalSdrModel.ConnectionState.Connecting => Loc.F("localSdr.status.connecting", Model.ConnectedHostPort),
        LocalSdrModel.ConnectionState.Connected => Loc.F("localSdr.status.connected", Model.ConnectedHostPort,
                                                         Model.SampleRate.ToString("F1", CultureInfo.InvariantCulture)),
        _ => Message(Model.Error),
    };

    public static string Message(KiwiSdrError? error) => error?.Kind switch
    {
        KiwiErrorKind.InvalidHost => Loc.S("localSdr.error.invalidHost"),
        KiwiErrorKind.BadPassword => Loc.S("localSdr.error.badPassword"),
        KiwiErrorKind.Busy => Loc.S("localSdr.error.busy"),
        KiwiErrorKind.Down => Loc.S("localSdr.error.down"),
        KiwiErrorKind.Redirect => Loc.F("localSdr.error.redirect", error.Detail),
        KiwiErrorKind.Refused => Loc.F("localSdr.error.refused", error.Code),
        KiwiErrorKind.Unreachable => Loc.F("localSdr.error.unreachable", error.Detail),
        KiwiErrorKind.NoResponse => Loc.S("localSdr.error.noResponse"),
        _ => "",
    };

    // MARK: Helpers

    private void CommitFrequency()
    {
        var text = _frequencyBox.Text.Trim().Replace(',', '.');
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var kHz) && kHz > 0)
        {
            Model.SetFrequency((int)Math.Round(kHz * 1000, MidpointRounding.AwayFromZero));
        }
        _frequencyBox.Text = KHzText(Model.FrequencyHz);
    }

    internal static string KHzText(int hz)
    {
        var text = (hz / 1000.0).ToString("F3", CultureInfo.InvariantCulture).TrimEnd('0');
        return text.EndsWith('.') ? text[..^1] : text;
    }

    /// "14.074.000" — frequencies never follow the locale.
    internal static string DottedHz(int hz) => hz.ToString("N0", CultureInfo.InvariantCulture).Replace(',', '.');

    private static string SpanText(double hz) => hz >= 1_000_000
        ? $"{(hz / 1e6).ToString(hz >= 10_000_000 ? "F0" : "F1", CultureInfo.InvariantCulture)} MHz"
        : $"{(hz / 1000).ToString("F1", CultureInfo.InvariantCulture)} kHz";

    private static void AutomationProperties_Name(DependencyObject element, string name) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);
}
