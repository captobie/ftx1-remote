using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1Remote.Desktop.Audio;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.DxCluster;

namespace FTX1Remote.Desktop;

/// This app's own view of a KiwiSDR or RTL-SDR, over Core's LocalSdrModel: the pictures, the sound, the
/// tuning and the receiver's controls. For the SDR window and the Integrated View; choosing and connecting
/// the receiver is theirs.
public sealed class SdrPanel : Grid
{
    private const double MinPictures = 100, Gap = 8;
    private static readonly int[] Steps = [100, 1_000, 5_000];
    private static readonly FontFamily Mono = new("DejaVu Sans Mono, Liberation Mono, monospace");

    private readonly LocalSdrModel _model;
    private readonly DesktopSettings _app;
    private readonly LocalSdrData _settings;
    private readonly RigAudio _audio;
    private readonly Func<KiwiSdrError?, string> _message;
    private readonly Func<bool> _isRtl;
    /// Set while code, not the user, moves a control.
    private bool _updating;

    internal SdrView View { get; }
    internal KiwiWaterfall Waterfall => View.Waterfall;
    internal Button ZoomOut { get; } = Small("−", Loc.S("localSdr.zoomOut"));
    internal Button ZoomIn { get; } = Small("+", Loc.S("localSdr.zoomIn"));
    internal SdrDisplayPanel Display { get; }
    internal TextBlock Span { get; } = Reading();
    internal TextBlock Passband { get; } = Reading();
    internal Button ResetPassband { get; } = new() { Content = Loc.S("localSdr.passband.reset") };
    internal ToggleButton Mute { get; } = new() { Content = Loc.S("localSdr.mute") };
    internal Slider Volume { get; } = new() { Maximum = 1, SmallChange = 0.01, LargeChange = 0.05, Width = 130, Margin = new(0, -7), VerticalAlignment = VerticalAlignment.Center };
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
    internal CheckBox PauseWaterfall { get; } = Box("localSdr.pauseWaterfallOnTx", "localSdr.pauseWaterfallOnTxHelp");
    internal Button ReceiverButton { get; } = new() { Content = Loc.S("localSdr.receiver") };
    internal SdrReceiverPanel ReceiverPanel { get; }
    internal Button Record { get; } = new() { MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
    internal Button ShowRecordings { get; } = new() { Content = Loc.S("common.recordings") };
    internal CheckBox DxLabels { get; } = Box("localSdr.dxLabels.toggle", "localSdr.dxLabels.toggleHelp");
    internal CheckBox ShowsSpots { get; } = Box("localSdr.spots.toggle", "localSdr.spots.toggleHelp");
    internal TextBlock SpotsText { get; } = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    internal DxSpotStore Spots { get; }
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private int _ticks;
    private readonly ScrollViewer _lower;
    internal TextBlock Note { get; } = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };

    public event Action? RecordingsRequested;
    /// Pause waterfall on TX, which is in the settings too.
    public event Action? PauseChanged;

    /// <paramref name="isRtl"/>: the receiver chosen is an RTL-SDR, also before it is connected.
    /// <paramref name="first"/> and <paramref name="last"/> go over and under this panel's own controls.
    public SdrPanel(LocalSdrModel model, DesktopSettings settings, RigAudio audio, Func<KiwiSdrError?, string> message, Func<bool> isRtl,
        Control? first = null, Control? last = null)
    {
        (_model, _app, _settings, _audio, _message, _isRtl) = (model, settings, settings.Sdr, audio, message, isRtl);
        Spots = new DxSpotStore(() => _settings.DxClusterHost, () => _app.Callsign, work => Dispatcher.UIThread.Post(work), log: AppLog.Write);
        View = new SdrView(model, _settings, _app.Save, Spots, Placeholder, () => KiwiBandBarLayout.ShowsTechnician(_app.License));
        View.Pictures.MinHeight = MinPictures;
        Display = new SdrDisplayPanel(_settings);
        ReceiverPanel = new SdrReceiverPanel(model);

        var view = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        view.Children.Add(Line(ZoomOut, ZoomIn, Display, Span, Passband, ResetPassband));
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
        foreach (var mode in KiwiSdrModeExtensions.Modes(wideFm: true))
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
        var lower = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                view, radio, Line(ReceiverButton, Record, ShowRecordings, DxLabels, ShowsSpots, SpotsText),
                Line(FollowRig, FollowSide, FollowedSide, FollowWidth, TuneRig, MuteOnTransmit, PauseWaterfall),
            },
        };
        if (first is not null)
        {
            lower.Children.Insert(0, first);
        }
        if (last is not null)
        {
            lower.Children.Add(last);
        }
        // A locked link keeps these itself.
        FollowRig.IsVisible = TuneRig.IsVisible = FollowSide.IsVisible = FollowedSide.IsVisible = !model.LockedRigLink;
        // In a low window the waterfall keeps some height and the rest scrolls.
        _lower = new ScrollViewer { Content = lower, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, AllowAutoHide = false };
        RowDefinitions = new RowDefinitions("*,Auto,Auto");
        RowSpacing = Gap;
        foreach (var (row, control) in new Control[] { View, _lower, Note }.Index())
        {
            SetRow(control, row);
            Children.Add(control);
        }
        LayoutUpdated += (_, _) => ArrangeLower();
        Wire();
        Refresh();
        ShowMeter();

        _model.MeterChanged += ShowMeter;
        _audio.Changed += ShowNote;
        Spots.Changed += ShowSpots;
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    /// Its window closed.
    public void Close()
    {
        _model.MeterChanged -= ShowMeter;
        _audio.Changed -= ShowNote;
        _timer.Stop();
        Spots.Dispose();
    }

    private void ArrangeLower()
    {
        var room = Math.Max(60, Bounds.Height - Note.DesiredSize.Height - 2 * Gap - View.StripsHeight - MinPictures);
        if (Math.Abs(_lower.MaxHeight - room) > 1)
        {
            _lower.MaxHeight = room;
        }
    }

    private void Wire()
    {
        Display.Changed += () =>
        {
            _app.Save();
            View.ShowPictures();
        };
        ReceiverButton.Flyout = new Flyout
        {
            Placement = PlacementMode.Top,
            Content = new ScrollViewer { MaxHeight = 380, Content = ReceiverPanel, Padding = new Thickness(0, 0, 14, 0) },
        };
        Record.Click += (_, _) => _model.ToggleRecording();
        ShowRecordings.Click += (_, _) => RecordingsRequested?.Invoke();
        DxLabels.IsCheckedChanged += (_, _) => ByHand(() =>
        {
            _model.DxLabels.SetEnabled(DxLabels.IsChecked == true);
            View.Refresh();
        });
        ShowsSpots.IsCheckedChanged += (_, _) => Spots.SetEnabled(ShowsSpots.IsChecked == true);
        PauseWaterfall.IsCheckedChanged += (_, _) => ByHand(() =>
        {
            _app.PausesWaterfallOnTransmit = PauseWaterfall.IsChecked == true;
            _app.Save();
            PauseChanged?.Invoke();
        });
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
    public void Refresh()
    {
        _updating = true;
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
            button.IsVisible = _model.AvailableModes.Contains(mode);
        }

        FollowRig.IsChecked = _model.FollowRig;
        FollowWidth.IsChecked = _model.FollowRigWidth;
        FollowWidth.IsEnabled = _model.FollowRig;
        TuneRig.IsChecked = _model.TuneRig;
        MuteOnTransmit.IsChecked = _model.MuteOnTransmit;
        FollowSide.SelectedIndex = (int)_model.FollowSide;
        FollowedSide.Text = _model is { FollowSide: SdrFollowSide.Auto, IsConnected: true, FollowedSide: { } side } ? "→ " + SideName(side) : "";
        PauseWaterfall.IsChecked = _app.PausesWaterfallOnTransmit;
        DxLabels.IsChecked = _model.DxLabels.Enabled;
        DxLabels.IsEnabled = !_isRtl();
        ReceiverPanel.Refresh(_isRtl());
        _updating = false;
        ShowRecord();
        ShowNote();
        View.Refresh();
        View.Redraw();
    }

    private void Tick()
    {
        ShowRecord();
        if (!Spots.Enabled)
        {
            return;
        }
        Spots.Tick();
        // They fade.
        if (++_ticks % 60 == 0)
        {
            View.RefreshSpots();
        }
    }

    private void ShowRecord()
    {
        var ready = _model.State == LocalSdrModel.ConnectionState.Connected;
        Record.IsEnabled = ready || _model.IsRecording;
        if (_model.IsRecording)
        {
            var elapsed = _model.SegmentStartedAt is { } started ? DateTime.Now - started : TimeSpan.Zero;
            Record.Content = $"{Loc.S("common.stop")} {(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
            Record.Foreground = Brushes.OrangeRed;
        }
        else
        {
            Record.Content = Loc.S("localSdr.record");
            Record.ClearValue(Button.ForegroundProperty);
        }
        ToolTip.SetTip(Record, Loc.S(_model.IsRecording ? "localSdr.stopRecordingHelp" : ready ? "localSdr.recordHelp" : "localSdr.recordNeedsConnection"));
    }

    private void ShowSpots()
    {
        SpotsText.Text = SdrTexts.Spots(Spots);
        ToolTip.SetTip(SpotsText, SpotsText.Text);
        SpotsText.Foreground = Spots.Status is DxSpotStore.State.NeedsCallsign or DxSpotStore.State.BadHost or DxSpotStore.State.Failed
            ? Brushes.OrangeRed : Brushes.Gray;
    }

    /// The cluster's address or the callsign changed.
    internal void ClusterChanged()
    {
        if (Spots.Enabled)
        {
            Spots.SetEnabled(false);
            Spots.SetEnabled(true);
        }
    }

    private static string SideName(FilterSide side) => side == FilterSide.Main ? "MAIN" : "SUB";

    private string Placeholder() => _model.Waterfall switch
    {
        LocalSdrModel.WaterfallState.Failed => Loc.F("localSdr.waterfall.failed", _message(_model.WaterfallError)),
        LocalSdrModel.WaterfallState.Connecting or LocalSdrModel.WaterfallState.Running => Loc.S("localSdr.waterfall.waiting"),
        _ => Loc.S("localSdr.waterfall.idle"),
    };

    /// A tune the radio didn't get, no sound, or why the radio is quiet: the worst first.
    private void ShowNote()
    {
        var connected = _model.State == LocalSdrModel.ConnectionState.Connected;
        var problem = _model.RigLinkNote
            ?? (connected && _audio.OutputProblem is { } output ? NoOutput(output) : null);
        var quiet = connected && !_model.IsMuted && _audio.IsRunning
            ? Loc.F("desktopSdr.radioQuiet", SideName(_model.FollowedSide ?? FilterSide.Main)) : null;
        Note.Text = problem ?? string.Join(" · ", new[] { _model.RecordingNote, quiet }.OfType<string>());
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
        SetColumn(control, column);
        grid.Children.Add(control);
    }

    internal static WrapPanel Line(params Control[] controls)
    {
        var line = new WrapPanel { ItemSpacing = 10, LineSpacing = 4 };
        line.Children.AddRange(controls);
        return line;
    }

    private static TextBlock Reading() => new() { FontFamily = Mono, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };

    internal static Button Small(string text, string name)
    {
        var button = new Button { Content = text, Width = 34, HorizontalContentAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }

    internal static CheckBox Box(string key, string help)
    {
        var box = new CheckBox { Content = Loc.S(key), MinWidth = 0 };
        ToolTip.SetTip(box, Loc.S(help));
        return box;
    }
}
