using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FTX1Remote.Desktop.Audio;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The operator's own KiwiSDR: waterfall, sound, tuning and the link to the radio, over
/// Core's LocalSdrModel. Nothing connects by itself; closing the window disconnects.
public sealed class SdrWindow : Window
{
    private static readonly int[] Steps = [100, 1_000, 5_000];
    private static readonly FontFamily Mono = new("DejaVu Sans Mono, Liberation Mono, monospace");

    private readonly LocalSdrModel _model;
    private readonly LocalSdrData _settings;
    private readonly RigAudio _audio;
    /// Set while code, not the user, moves a control.
    private bool _updating;

    internal Button Connect { get; } = new() { MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
    internal TextBlock Status { get; } = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 2, VerticalAlignment = VerticalAlignment.Center };
    internal Button OpenSettings { get; } = new() { Content = Loc.S("integrated.openSettings") };
    internal KiwiWaterfall Waterfall { get; }
    internal Button ZoomOut { get; } = Small("−", Loc.S("localSdr.zoomOut"));
    internal Button ZoomIn { get; } = Small("+", Loc.S("localSdr.zoomIn"));
    internal TextBlock Span { get; } = Reading();
    internal TextBlock Passband { get; } = Reading();
    internal Button ResetPassband { get; } = new() { Content = Loc.S("localSdr.passband.reset") };
    internal ToggleButton Mute { get; } = new() { Content = Loc.S("localSdr.mute") };
    internal Slider Volume { get; } = new() { Maximum = 1, SmallChange = 0.01, LargeChange = 0.05, Width = 130, VerticalAlignment = VerticalAlignment.Center };
    internal SMeter Meter { get; } = new("SDR") { Width = 170, VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock SUnits { get; } = new() { FontFamily = Mono, FontSize = 18, FontWeight = FontWeight.Bold };
    internal TextBlock Dbm { get; } = new() { FontFamily = Mono };
    private readonly TextBlock _overload = new() { Foreground = Brushes.OrangeRed, FontSize = 12 };
    internal FrequencyDisplay Frequency { get; } = new(28) { VerticalAlignment = VerticalAlignment.Center };
    internal TextBox KHz { get; } = new() { Width = 120, VerticalAlignment = VerticalAlignment.Center };
    internal Dictionary<KiwiSdrMode, ToggleButton> Modes { get; } = [];
    internal CheckBox FollowRig { get; } = Box("localSdr.followRig", "localSdr.followRigHelp");
    internal CheckBox FollowWidth { get; } = Box("localSdr.followRigWidth", "localSdr.followRigWidthHelp");
    internal CheckBox TuneRig { get; } = Box("localSdr.tuneRig", "localSdr.tuneRigHelp");
    internal CheckBox MuteOnTransmit { get; } = Box("localSdr.muteOnTx", "localSdr.muteOnTxHelp");
    internal ComboBox FollowSide { get; } = new() { ItemsSource = new[] { Loc.S("localSdr.followSide.auto"), "MAIN", "SUB" }, VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock FollowedSide { get; } = new() { VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock Note { get; } = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };

    public event Action? SettingsRequested;

    public SdrWindow(LocalSdrModel model, LocalSdrData settings, RigAudio audio)
    {
        (_model, _settings, _audio) = (model, settings, audio);
        Title = "SDR";
        (Width, Height, MinWidth, MinHeight) = (1000, 680, 720, 420);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormPanel.FitScreen(this);
        Waterfall = new KiwiWaterfall(model, Placeholder) { MinHeight = 100 };

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
        Add(top, 1, Status);
        Add(top, 2, OpenSettings);
        top.Children.Add(Connect);

        var view = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        view.Children.Add(Line(ZoomOut, ZoomIn, Span, Passband, ResetPassband));
        Add(view, 1, new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top,
            Children = { new TextBlock { Text = "VOL", FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, Volume, Mute },
        });

        // Light digits on black, as in the main window's boxes.
        var digits = new Border { Background = Brushes.Black, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 0), Child = Frequency };
        var tuning = Line(digits, KHz);
        foreach (var step in Steps)
        {
            var text = step >= 1000 ? $"{step / 1000} kHz" : $"{step} Hz";
            var (down, up) = (Small("−", "−" + text), Small("+", "+" + text));
            down.Click += (_, _) => _model.Step(-step);
            up.Click += (_, _) => _model.Step(step);
            tuning.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 4,
                Children = { down, new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, up },
            });
        }
        var modes = new WrapPanel { ItemSpacing = 4, LineSpacing = 4 };
        foreach (var mode in KiwiSdrModeExtensions.Modes(wideFm: false))
        {
            var button = Modes[mode] = new ToggleButton { Content = mode.Label(), MinWidth = 56, HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Click += (_, _) =>
            {
                _model.SelectMode(mode);
                Refresh();   // the pressed one stays down
            };
            modes.Children.Add(button);
        }
        var radio = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = 12 };
        radio.Children.Add(Meter);
        Add(radio, 1, new StackPanel { Width = 84, VerticalAlignment = VerticalAlignment.Center, Children = { SUnits, Dbm, _overload } });
        Add(radio, 2, new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { tuning, modes } });
        _overload.TextWrapping = TextWrapping.Wrap;

        ToolTip.SetTip(FollowSide, Loc.S("localSdr.followSideHelp"));
        AutomationProperties.SetName(FollowSide, Loc.S("localSdr.followSide"));
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto,Auto,Auto"), RowSpacing = 8, Margin = new Thickness(12) };
        foreach (var (row, control) in new Control[] { top, Waterfall, view, radio, Line(FollowRig, FollowSide, FollowedSide, FollowWidth, TuneRig, MuteOnTransmit), Note }.Index())
        {
            Grid.SetRow(control, row);
            root.Children.Add(control);
        }
        Content = root;
        Wire();
        Refresh();
        ShowMeter();

        _model.Changed += Refresh;
        _model.MeterChanged += ShowMeter;
        _audio.Changed += ShowNote;
        Closed += (_, _) =>
        {
            _model.Changed -= Refresh;
            _model.MeterChanged -= ShowMeter;
            _audio.Changed -= ShowNote;
        };
    }

    private void Wire()
    {
        Connect.Click += (_, _) =>
        {
            if (_model.IsConnected || _model.IsLoadingPassword)
            {
                _model.Disconnect();
            }
            else
            {
                _model.Connect();
            }
        };
        OpenSettings.Click += (_, _) => SettingsRequested?.Invoke();
        ZoomOut.Click += (_, _) => _model.Zoom(-1);
        ZoomIn.Click += (_, _) => _model.Zoom(1);
        ToolTip.SetTip(Passband, Loc.S("localSdr.passband.readoutHelp"));
        ToolTip.SetTip(ResetPassband, Loc.S("localSdr.passband.resetHelp"));
        ResetPassband.Click += (_, _) => _model.ResetPassband();
        AutomationProperties.SetName(Volume, Loc.S("localSdr.volume"));
        Volume.ValueChanged += (_, e) => ByHand(() => _model.Volume = e.NewValue);
        Mute.Click += (_, _) => _model.ToggleMuted();

        Frequency.Stepped += hz => _model.Step((int)hz);
        Frequency.Clicked += () =>
        {
            KHz.Focus();
            KHz.SelectAll();
        };
        ToolTip.SetTip(KHz, Loc.S("localSdr.frequencyHelp"));
        AutomationProperties.SetName(KHz, "kHz");
        KHz.InnerRightContent = new TextBlock { Text = "kHz", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        KHz.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
            {
                return;
            }
            e.Handled = true;
            if (SdrTexts.ParseKHz(KHz.Text) is { } hz)
            {
                _model.SetFrequency(hz);
            }
            KHz.Text = SdrTexts.KHz(_model.FrequencyHz);
            KHz.SelectAll();
        };
        // What was typed without Enter isn't taken.
        KHz.LostFocus += (_, _) => KHz.Text = SdrTexts.KHz(_model.FrequencyHz);

        FollowRig.IsCheckedChanged += (_, _) => ByHand(() => _model.FollowRig = FollowRig.IsChecked == true);
        FollowWidth.IsCheckedChanged += (_, _) => ByHand(() => _model.SetFollowRigWidth(FollowWidth.IsChecked == true));
        TuneRig.IsCheckedChanged += (_, _) => ByHand(() => _model.TuneRig = TuneRig.IsChecked == true);
        MuteOnTransmit.IsCheckedChanged += (_, _) => ByHand(() => _model.MuteOnTransmit = MuteOnTransmit.IsChecked == true);
        FollowSide.SelectionChanged += (_, _) => ByHand(() => _model.FollowSide = (SdrFollowSide)Math.Max(0, FollowSide.SelectedIndex));
    }

    private void ByHand(Action take)
    {
        if (!_updating)
        {
            take();
        }
    }

    /// The model or the settings changed.
    internal void Refresh()
    {
        _updating = true;
        var active = _model.IsConnected || _model.IsLoadingPassword;
        Connect.Content = Loc.S(active ? "common.disconnect" : "common.connect");
        Connect.Classes.Set("accent", !active);
        Connect.IsEnabled = active || _settings.SavedHostPort.Length > 0;
        Status.Text = StatusText();
        Status.ClearValue(TextBlock.ForegroundProperty);
        if (_model.State == LocalSdrModel.ConnectionState.Failed)
        {
            Status.Foreground = Brushes.OrangeRed;
        }

        (ZoomOut.IsEnabled, ZoomIn.IsEnabled) = (_model.CanZoomOut, _model.CanZoomIn);
        Span.Text = _model.View is { } view ? SdrTexts.Span(_model.Geometry.SpanHz(view.Zoom)) : "";
        Passband.Text = $"{_model.Passband.RangeText(_model.Mode)} · {_model.Passband.Width} Hz";
        ResetPassband.IsEnabled = !_model.IsPassbandDefault;
        Volume.Value = _model.Volume;
        Mute.IsChecked = _model.IsMuted;

        Frequency.Show(_model.FrequencyHz, canTune: true);
        if (!KHz.IsFocused)
        {
            KHz.Text = SdrTexts.KHz(_model.FrequencyHz);
        }
        foreach (var (mode, button) in Modes)
        {
            button.IsChecked = mode == _model.Mode;
        }

        FollowRig.IsChecked = _model.FollowRig;
        FollowWidth.IsChecked = _model.FollowRigWidth;
        FollowWidth.IsEnabled = _model.FollowRig;
        TuneRig.IsChecked = _model.TuneRig;
        MuteOnTransmit.IsChecked = _model.MuteOnTransmit;
        FollowSide.SelectedIndex = (int)_model.FollowSide;
        FollowedSide.Text = _model is { FollowSide: SdrFollowSide.Auto, IsConnected: true, FollowedSide: { } side } ? "→ " + SideName(side) : "";
        _updating = false;
        ShowNote();
        Waterfall.InvalidateVisual();
    }

    private static string SideName(FilterSide side) => side == FilterSide.Main ? "MAIN" : "SUB";

    private string StatusText() => _model.State switch
    {
        LocalSdrModel.ConnectionState.Connecting => Loc.F("localSdr.status.connecting", _model.ConnectedHostPort),
        LocalSdrModel.ConnectionState.Connected => Loc.F("localSdr.status.connected", _model.ConnectedHostPort,
            _model.SampleRate.ToString("F1", CultureInfo.InvariantCulture)),
        LocalSdrModel.ConnectionState.Failed => Message(_model.Error),
        _ => _settings.SavedHostPort.Length == 0 ? Loc.S("desktopSdr.noHost")
            : _model.IsLoadingPassword ? Loc.S("localSdr.status.readingPassword")
            : Loc.S("localSdr.status.disconnected"),
    };

    /// Core's, but this app's settings have another name for the place.
    private static string Message(KiwiSdrError? error) => error?.Kind switch
    {
        KiwiErrorKind.InvalidHost => Loc.S("desktopSdr.noHost"),
        KiwiErrorKind.BadPassword => Loc.S("desktopSdr.badPassword"),
        _ => SdrTexts.Message(error),
    };

    private string Placeholder() => _model.Waterfall switch
    {
        LocalSdrModel.WaterfallState.Failed => Loc.F("localSdr.waterfall.failed", Message(_model.WaterfallError)),
        LocalSdrModel.WaterfallState.Connecting or LocalSdrModel.WaterfallState.Running => Loc.S("localSdr.waterfall.waiting"),
        _ => Loc.S("localSdr.waterfall.idle"),
    };

    /// A tune the radio didn't get, no sound, or why the radio is quiet: the worst first.
    private void ShowNote()
    {
        var connected = _model.State == LocalSdrModel.ConnectionState.Connected;
        var problem = _model.RigLinkNote
            ?? (connected && _audio.OutputProblem is { } output ? NoOutput(output) : null);
        Note.Text = problem ?? (connected && !_model.IsMuted && _audio.IsRunning
            ? Loc.F("desktopSdr.radioQuiet", SideName(_model.FollowedSide ?? FilterSide.Main)) : "");
        Note.Foreground = problem is null ? Brushes.Gray : Brushes.OrangeRed;
    }

    /// Written to follow other words.
    private static string NoOutput(string why)
    {
        var text = Loc.F("mainWindow.noAudioOutputX", why).TrimStart(' ', '·');
        return char.ToUpper(text[0], CultureInfo.CurrentUICulture) + text[1..];
    }

    private void ShowMeter()
    {
        var dbm = _model.MeterDbm;
        // The face counts from S9, −73 dBm.
        Meter.Update(dbm + 73, new MeterReadings(null, null, null), false);
        SUnits.Text = dbm is { } level ? SdrTexts.SUnits(level) : "S–";
        Dbm.Text = dbm is { } strength ? $"{strength:0} dBm" : "— dBm";
        _overload.Text = _model.MeterOverload ? Loc.S("localSdr.adcOverload") : "";
    }

    // Parts

    private static void Add(Grid grid, int column, Control control)
    {
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }

    private static WrapPanel Line(params Control[] controls)
    {
        var line = new WrapPanel { ItemSpacing = 10, LineSpacing = 4 };
        line.Children.AddRange(controls);
        return line;
    }

    private static TextBlock Reading() => new() { FontFamily = Mono, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };

    private static Button Small(string text, string name)
    {
        var button = new Button { Content = text, Width = 34, HorizontalContentAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }

    private static CheckBox Box(string key, string help)
    {
        var box = new CheckBox { Content = Loc.S(key), MinWidth = 0 };
        ToolTip.SetTip(box, Loc.S(help));
        return box;
    }
}
