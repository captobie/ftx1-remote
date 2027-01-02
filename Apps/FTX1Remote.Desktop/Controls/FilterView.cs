using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop.Controls;

/// The FILTER section: width, shift, contour or APF, narrow and notch of the receiver
/// picked with MAIN/SUB, the Filter Function Display, and MAIN's clarifier (the radio
/// has none for SUB). What is sent and read is Core's RigFilterControls.
public sealed class FilterView : UserControl
{
    private readonly RigFilterControls _controls;
    private readonly RigState _state;

    private readonly ComboBox _width = new() { MinWidth = 120, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _narrower = new() { Content = "◀" }, _wider = new() { Content = "▶" };
    private readonly Control _widthGroup, _shiftGroup;
    /// The picker's entries and their "SH" index.
    private List<(int Index, string Text)> _widths = [];
    private bool _filling;

    private readonly CommitSlider _shift, _offset;
    private readonly TextBlock _shiftText = ValueText(68), _offsetText = ValueText(76);
    private readonly Button _center = new() { Content = Loc.S("filterPanel.center") };
    private readonly ToggleSlider _contour, _apf, _notch;
    private readonly ToggleButton _narrow = new() { Content = "N/W" };

    private readonly ToggleButton _main = new() { Content = "MAIN" }, _sub = new() { Content = "SUB" };
    private readonly FilterDisplay _display = new() { VerticalAlignment = VerticalAlignment.Center };

    private readonly TextBlock _clarifierSide = Caption("MAIN");
    private readonly ToggleButton _rx = new() { Content = "RX" }, _tx = new() { Content = "TX" };
    private readonly Button _clear = new() { Content = Loc.S("filterPanel.clarifierClear") };
    private readonly List<Button> _nudges = [];

    /// <paramref name="mainOnly"/>: something else keeps it on MAIN, so there is nothing to pick.
    public FilterView(RigFilterControls controls, bool mainOnly = false)
    {
        _controls = controls;
        _state = controls.State;

        AutomationProperties.SetName(_width, Loc.S("filterPanel.filterWidth"));
        _width.SelectionChanged += (_, _) =>
        {
            if (!_filling && _width.SelectedIndex >= 0 && _widths[_width.SelectedIndex].Index is var index
                && index != (_state.FilterWidthIndex ?? 0))
            {
                _ = _controls.SetWidthAsync(index);
            }
        };
        _narrower.Click += (_, _) => StepWidth(narrower: true);
        _wider.Click += (_, _) => StepWidth(narrower: false);
        Help(_narrower, "filterPanel.narrower");
        Help(_wider, "filterPanel.wider");
        _widthGroup = Group(Caption(Loc.S("filterPanel.width")), _width, _narrower, _wider);

        _shift = new CommitSlider(IFShift.Min, IFShift.Max, IFShift.StepHz, 170, Loc.S("filterPanel.iFShift"),
            () => _state.IfShiftHz is { } hz ? IFShift.Snapped(hz) : null,
            hz => _shiftText.Text = IFShift.Label(IFShift.Snapped(hz)), hz => _ = _controls.SetShiftAsync(hz));
        Help(_center, "filterPanel.center");
        _center.Click += (_, _) => _ = _controls.SetShiftAsync(0);
        _shiftGroup = Group(Caption(Loc.S("common.shift")), _shift.Slider, _shiftText, _center);

        _contour = new ToggleSlider("CONTOUR", "filterPanel.contourOnOff", IFContour.ContourMinHz, IFContour.ContourMaxHz, IFContour.StepHz, IFContour.ContourMinHz,
            () => _state.ContourEnabled, () => _state.ContourHz, IFContour.ContourLabel, IFContour.SnappedContourHz,
            on => _ = _controls.SetContourAsync(on),
            hz => _ = _controls.CommitToggleSliderAsync(IFContour.Face.Contour, () => _controls.SetContourFrequencyAsync(hz),
                () => _state.ContourEnabled, () => _controls.SetContourAsync(true)));
        _apf = new ToggleSlider("APF", "filterPanel.audioPeakFilterOn", IFContour.ApfMinHz, IFContour.ApfMaxHz, IFContour.StepHz, 0,
            () => _state.ApfEnabled, () => _state.ApfHz, IFContour.ApfLabel, IFContour.SnappedApfHz,
            on => _ = _controls.SetApfAsync(on),
            hz => _ = _controls.CommitToggleSliderAsync(IFContour.Face.Apf, () => _controls.SetApfOffsetAsync(hz),
                () => _state.ApfEnabled, () => _controls.SetApfAsync(true)));
        _notch = new ToggleSlider("NOTCH", "filterPanel.manualNotchOnOff", IFNotch.MinHz, IFNotch.MaxHz, IFNotch.StepHz, IFNotch.MinHz,
            () => _state.NotchEnabled, () => _state.NotchHz, IFNotch.Label, IFNotch.SnappedHz,
            on => _ = _controls.SetNotchAsync(on),
            hz => _ = _controls.CommitToggleSliderAsync(null, () => _controls.SetNotchFrequencyAsync(hz),
                () => _state.NotchEnabled, () => _controls.SetNotchAsync(true)));
        _narrow.Click += (_, _) => _ = _controls.SetNarrowAsync(_state.NarrowEnabled != true);
        Help(_narrow, "filterPanel.narrowFilterOnOff", name: "N/W");

        foreach (var (button, side) in new[] { (_main, FilterSide.Main), (_sub, FilterSide.Sub) })
        {
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.FontSize = 12;
            button.Padding = new Thickness(8, 4);
            AutomationProperties.SetName(button, Loc.F("filterPanel.filterX", side.DisplayName()));
            button.Click += (_, _) =>
            {
                _controls.SelectSide(side);
                Refresh();   // the click flipped it, also when nothing changed
            };
        }
        ToolTip.SetTip(_main, Loc.S("filterPanel.applyTheFilterControls"));
        ToolTip.SetShowOnDisabled(_sub, true);
        ToolTip.SetTip(_display, Loc.S("filterPanel.filterFunctionDisplayPassband"));
        AutomationProperties.SetName(_display, Loc.S("filterPanel.filterFunctionDisplay"));
        var sides = new StackPanel { Spacing = 4, Width = 62, IsVisible = !mainOnly, VerticalAlignment = VerticalAlignment.Center, Children = { _main, _sub } };

        _offset = new CommitSlider(-Clarifier.SliderMaxHz, Clarifier.SliderMaxHz, Clarifier.StepHz, 170, Loc.S("filterPanel.clarifierOffset"),
            () => Offset, hz => _offsetText.Text = Clarifier.Label(Clarifier.Clamped(hz)), SetOffset);
        _rx.Click += (_, _) => _ = _controls.SetClarifierRxAsync(Clarifier.Side, _state.ClarifierFor(Clarifier.Side)?.RxOn != true);
        _tx.Click += (_, _) => _ = _controls.SetClarifierTxAsync(Clarifier.Side, _state.ClarifierFor(Clarifier.Side)?.TxOn != true);
        _clear.Click += (_, _) => SetOffset(0);
        Help(_rx, "filterPanel.clarifierRxHelp", name: "RX CLAR");
        Help(_tx, "filterPanel.clarifierTxHelp", name: "TX CLAR");
        Help(_clear, "filterPanel.clarifierClearHelp");
        _clarifierSide.FontSize = 11;

        Content = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Line(Group(sides, _display), _widthGroup, _shiftGroup),
                Line(_contour.Group, _apf.Group, _narrow, _notch.Group),
                Line(Group(Caption("CLAR"), _clarifierSide, _rx, _tx),
                    Group(Nudge(-100), Nudge(-10), _offset.Slider, Nudge(10), Nudge(100), _offsetText, _clear)),
            },
        };
        Refresh();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _controls.Changed += Refresh;
        _controls.ClientChanged += Refresh;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _controls.Changed -= Refresh;
        _controls.ClientChanged -= Refresh;
    }

    private int? Offset => _state.ClarifierFor(Clarifier.Side)?.OffsetHz;

    private void SetOffset(int hz) => _ = _controls.SetClarifierOffsetAsync(Clarifier.Side, hz);

    private Button Nudge(int hz)
    {
        var button = new Button { Content = hz > 0 ? $"+{hz}" : $"−{-hz}", Padding = new Thickness(6, 5) };
        AutomationProperties.SetName(button, Loc.F("filterPanel.clarifierNudge", Clarifier.Label(hz)));
        button.Click += (_, _) => SetOffset((Offset ?? 0) + hz);
        _nudges.Add(button);
        return button;
    }

    private void StepWidth(bool narrower)
    {
        if (FilterWidthTable.NeighborIndex(_state.FilterWidthIndex ?? 0, _state.FilterMode, narrower) is { } index)
        {
            _ = _controls.SetWidthAsync(index);
        }
    }

    /// The selected side's audio, 0-1 across 0-4 kHz; empty for none.
    public void ShowSpectrum(float[] spectrum) => _display.ShowSpectrum(spectrum);

    /// Everything from the radio's state.
    public void Refresh()
    {
        IsEnabled = _controls.IsUsable;
        var mode = _state.FilterMode;
        ShowWidth(mode);

        // Snapped: in AM the radio answers values off the grid.
        _shiftGroup.IsVisible = mode is not null;
        var shift = _state.IfShiftHz is { } raw ? IFShift.Snapped(raw) : (int?)null;
        _shift.Slider.IsEnabled = IFShift.IsSupported(mode);
        _shift.SetFromRig(shift, idle: 0);
        if (!_shift.IsDragging)
        {
            _shiftText.Text = IFShift.Label(shift);
        }
        _center.IsEnabled = IFShift.IsSupported(mode) && shift is not (null or 0);

        var face = IFContour.FaceFor(mode);
        _contour.Show(face == IFContour.Face.Contour, IFContour.ContourSupported(mode));
        _apf.Show(face == IFContour.Face.Apf, IFContour.ApfSupported(mode));
        _notch.Show(mode is not null, IFNotch.IsSupported(mode));
        // In AM and FM too: there it is the only choice of width.
        _narrow.IsVisible = mode is not null;
        _narrow.IsChecked = _state.NarrowEnabled == true;
        _narrow.IsEnabled = _state.NarrowEnabled is not null;

        ShowClarifier();

        _main.IsChecked = _state.FilterSide == FilterSide.Main;
        _sub.IsChecked = _state.FilterSide == FilterSide.Sub;
        _sub.IsEnabled = _controls.SingleReceive != true;
        ToolTip.SetTip(_sub, Loc.S(_controls.SingleReceive == true ? "filterPanel.sUBReceiverIsntShown" : "filterPanel.applyTheFilterControls2"));
        _display.Show(new FilterPassbandModel(_state), IsEnabled);
    }

    private void ShowWidth(RigMode? mode)
    {
        var entries = FilterWidthTable.Entries(mode);
        _widthGroup.IsVisible = entries.Count > 0;
        var current = _state.FilterWidthIndex ?? 0;
        var widths = entries.Select(e => (e.Index, $"{e.Hz} Hz")).ToList();
        if (widths.All(w => w.Index != current))
        {
            // Right after a mode change, or not read yet.
            widths.Insert(0, (current, FilterWidthTable.Label(_state.FilterWidthIndex, mode)));
        }
        _filling = true;
        if (!widths.SequenceEqual(_widths))
        {
            _widths = widths;
            _width.ItemsSource = widths.Select(w => w.Item2).ToArray();
        }
        _width.SelectedIndex = widths.FindIndex(w => w.Index == current);
        _filling = false;
        var adjustable = FilterWidthTable.IsAdjustable(mode);
        _width.IsEnabled = adjustable;
        _narrower.IsEnabled = adjustable && FilterWidthTable.NeighborIndex(current, mode, narrower: true) is not null;
        _wider.IsEnabled = adjustable && FilterWidthTable.NeighborIndex(current, mode, narrower: false) is not null;
    }

    private void ShowClarifier()
    {
        var clarifier = _state.ClarifierFor(Clarifier.Side);
        // Moving the transmit frequency waits until the radio is unkeyed.
        var movable = clarifier is not null && !_controls.ClarifierLocked;
        _clarifierSide.IsVisible = _state.FilterSide != Clarifier.Side;
        _rx.IsChecked = clarifier?.RxOn == true;
        _rx.IsEnabled = clarifier is not null;
        _tx.IsChecked = clarifier?.TxOn == true;
        _tx.IsEnabled = _offset.Slider.IsEnabled = movable;
        _nudges.ForEach(nudge => nudge.IsEnabled = movable);
        _clear.IsEnabled = movable && clarifier!.OffsetHz != 0;
        _offset.SetFromRig(clarifier?.OffsetHz, idle: 0);
        if (!_offset.IsDragging)
        {
            _offsetText.Text = Clarifier.Label(clarifier?.OffsetHz);
        }
        if (clarifier is { ShiftsTransmit: true })
        {
            _offsetText.Foreground = Brushes.DarkOrange;
        }
        else
        {
            _offsetText.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    /// Groups wrap as a whole in a narrow window.
    private static WrapPanel Line(params Control[] groups)
    {
        var line = new WrapPanel { ItemSpacing = 20, LineSpacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        line.Children.AddRange(groups);
        return line;
    }

    private static StackPanel Group(params Control[] controls)
    {
        var group = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        group.Children.AddRange(controls);
        return group;
    }

    private static TextBlock Caption(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };

    private static TextBlock ValueText(double width) =>
        new() { Width = width, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Text = "—" };

    private static void Help(Control control, string key, string? name = null)
    {
        ToolTip.SetTip(control, Loc.S(key));
        AutomationProperties.SetName(control, name ?? Loc.S(key));
    }

    /// On/off and a frequency: CONTOUR, APF, NOTCH. Moving the slider also turns it on.
    private sealed class ToggleSlider
    {
        private readonly ToggleButton _toggle;
        private readonly CommitSlider _slider;
        private readonly TextBlock _text = ValueText(68);
        private readonly Func<bool?> _isOn;
        private readonly Func<int?> _hz;
        private readonly Func<int?, string> _label;
        private readonly int _idle;

        public StackPanel Group { get; }

        public ToggleSlider(string name, string help, int min, int max, int step, int idle, Func<bool?> isOn, Func<int?> hz,
            Func<int?, string> label, Func<int, int> snap, Action<bool> set, Action<int> commit)
        {
            (_isOn, _hz, _label, _idle) = (isOn, hz, label, idle);
            // One width, so CONTOUR and APF take the same place.
            _toggle = new ToggleButton { Content = name, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
            Help(_toggle, help, name);
            _toggle.Click += (_, _) => set(_isOn() != true);
            _slider = new CommitSlider(min, max, step, 150, $"{name} Hz", hz, value => _text.Text = label(snap(value)), value => commit(snap(value)));
            Group = FilterView.Group(_toggle, _slider.Slider, _text);
        }

        public void Show(bool visible, bool usable)
        {
            Group.IsVisible = visible;
            _toggle.IsChecked = _isOn() == true;
            _toggle.IsEnabled = usable && _isOn() is not null;
            _slider.Slider.IsEnabled = usable;
            _slider.SetFromRig(_hz(), _idle);
            if (!_slider.IsDragging)
            {
                _text.Text = _label(_hz());
            }
        }
    }
}
