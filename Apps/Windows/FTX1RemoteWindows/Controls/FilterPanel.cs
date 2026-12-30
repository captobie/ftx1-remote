using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace FTX1RemoteWindows.Controls;

/// Port of the Mac's two Filter rows (Sources/FTX1Core/UI/
/// FilterWidthControl, IFShiftControl, ContourAPFControl, NarrowControl,
/// IFNotchControl, FilterSideSelector and FilterDisplayView), over
/// RigFilterControls (Core), which has the commands and reads:
///
///   WIDTH (picker + narrower/wider)   SHIFT (slider + center)   MAIN   ┌display┐
///   CONTOUR or APF   N/W   NOTCH                                 SUB    └───────┘
///
/// Every command carries the selected receiver as P1 ("SH0"/"SH1", "IS00"/
/// "IS10", "BP0x"/"BP1x", "CO0x"/"CO1x", "NA0"/"NA1"), and the filter fields
/// in RigState hold that receiver's values. Picking MAIN/SUB clears them
/// and reads the new side at once; the slow poll tier re-reads the selected
/// side. SUB is disabled in single-receive display (the Mac's UX choice —
/// the rig still answers), and the panel falls back to MAIN if the rig goes
/// single-receive while SUB is selected.
///
/// Sliders send once, on release (or at once for keyboard changes), like
/// the main window's power slider and the Mac's onEditingChanged — a drag
/// across SHIFT's range would otherwise queue ~120 writes. Placing the
/// notch or contour/APF while it's off also turns it on (frequency first).
///
/// The display overlays the live audio spectrum from ScopeProcessor (via
/// MainWindow's SetSpectrum) while the scope display is on, as on the Mac.
///
/// Built in code like MenuGrid.
public sealed class FilterPanel : UserControl
{
    /// What the controls send and where their values are read.
    public RigFilterControls Controls { get; }
    private readonly RigState _state;

    private bool _suppressWidthEvents;
    /// The width picker's items are rebuilt only when this changes.
    private string? _widthItemsKey;

    private readonly StackPanel _widthGroup = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly ComboBox _widthBox = new() { Width = 150, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _narrowerButton = IconButton("", Loc.S("filterPanel.narrower"));
    private readonly Button _widerButton = IconButton("", Loc.S("filterPanel.wider"));

    private readonly StackPanel _shiftGroup = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly CommitSlider _shiftSlider;
    private readonly TextBlock _shiftLabel = ValueLabel(64);
    private readonly Button _shiftCenterButton = IconButton("", Loc.S("filterPanel.center"));

    private readonly ToggleSliderRow _contourRow;
    private readonly ToggleSliderRow _apfRow;
    private readonly ToggleButton _narrowToggle = new() { Content = "N/W", VerticalAlignment = VerticalAlignment.Center };
    private readonly ToggleSliderRow _notchRow;

    // CLAR (row 3): MAIN's clarifier, whichever side the rest of the panel
    // addresses (the rig's CLAR works on MAIN only), the Mac's
    // ClarifierControl. _clarMainTag shows while the panel is on SUB.
    private readonly TextBlock _clarMainTag = new() { Text = "MAIN", FontSize = 11, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _clarifierGroup = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly ToggleButton _clarRxToggle = new() { Content = "RX", VerticalAlignment = VerticalAlignment.Center };
    private readonly ToggleButton _clarTxToggle = new() { Content = "TX", VerticalAlignment = VerticalAlignment.Center };
    private readonly CommitSlider _clarSlider;
    private readonly TextBlock _clarLabel = ValueLabel(72);
    private readonly Button _clarClearButton = new() { Content = Loc.S("filterPanel.clarifierClear"), VerticalAlignment = VerticalAlignment.Center };
    private readonly List<Button> _clarNudges = [];

    private readonly ToggleButton _mainSideButton = SideButton(FilterSide.Main);
    private readonly ToggleButton _subSideButton = SideButton(FilterSide.Sub);

    private readonly FilterDisplay _display = new();

    public FilterPanel(RigFilterControls controls)
    {
        Controls = controls;
        _state = controls.State;

        AutomationProperties.SetName(_widthBox, Loc.S("filterPanel.filterWidth"));
        _widthBox.SelectionChanged += (_, _) => OnWidthPicked();
        _narrowerButton.Click += (_, _) => StepWidth(narrower: true);
        _widerButton.Click += (_, _) => StepWidth(narrower: false);
        _widthGroup.Children.Add(Caption(Loc.S("filterPanel.width")));
        _widthGroup.Children.Add(_widthBox);
        _widthGroup.Children.Add(_narrowerButton);
        _widthGroup.Children.Add(_widerButton);

        _shiftSlider = new CommitSlider(IFShift.Min, IFShift.Max, IFShift.StepHz, 180, Loc.S("filterPanel.iFShift"),
            rigValue: () => _state.IfShiftHz is { } hz ? IFShift.Snapped(hz) : null,
            onChanging: hz => _shiftLabel.Text = IFShift.Label(IFShift.Snapped(hz)),
            onCommit: hz => _ = Controls.SetShiftAsync(hz));
        _shiftCenterButton.Click += (_, _) => _ = Controls.SetShiftAsync(0);
        _shiftGroup.Children.Add(Caption(Loc.S("common.shift")));
        _shiftGroup.Children.Add(_shiftSlider.Slider);
        _shiftGroup.Children.Add(_shiftLabel);
        _shiftGroup.Children.Add(_shiftCenterButton);

        _contourRow = new ToggleSliderRow("Contour", Loc.S("filterPanel.contourOnOff"), IFContour.ContourMinHz, IFContour.ContourMaxHz,
            IFContour.StepHz, idleHz: IFContour.ContourMinHz,
            isOn: () => _state.ContourEnabled,
            valueHz: () => _state.ContourHz,
            label: IFContour.ContourLabel,
            snap: IFContour.SnappedContourHz,
            onToggle: on => _ = Controls.SetContourAsync(on),
            onCommit: hz => _ = Controls.CommitToggleSliderAsync(IFContour.Face.Contour,
                () => Controls.SetContourFrequencyAsync(hz), () => _state.ContourEnabled, () => Controls.SetContourAsync(true)));
        _apfRow = new ToggleSliderRow("APF", Loc.S("filterPanel.audioPeakFilterOn"), IFContour.ApfMinHz, IFContour.ApfMaxHz,
            IFContour.StepHz, idleHz: 0,
            isOn: () => _state.ApfEnabled,
            valueHz: () => _state.ApfHz,
            label: IFContour.ApfLabel,
            snap: IFContour.SnappedApfHz,
            onToggle: on => _ = Controls.SetApfAsync(on),
            onCommit: hz => _ = Controls.CommitToggleSliderAsync(IFContour.Face.Apf,
                () => Controls.SetApfOffsetAsync(hz), () => _state.ApfEnabled, () => Controls.SetApfAsync(true)));
        _notchRow = new ToggleSliderRow("Notch", Loc.S("filterPanel.manualNotchOnOff"), IFNotch.MinHz, IFNotch.MaxHz,
            IFNotch.StepHz, idleHz: IFNotch.MinHz,
            isOn: () => _state.NotchEnabled,
            valueHz: () => _state.NotchHz,
            label: IFNotch.Label,
            snap: IFNotch.SnappedHz,
            onToggle: on => _ = Controls.SetNotchAsync(on),
            onCommit: hz => _ = Controls.CommitToggleSliderAsync(null,
                () => Controls.SetNotchFrequencyAsync(hz), () => _state.NotchEnabled, () => Controls.SetNotchAsync(true)));

        ToolTipService.SetToolTip(_narrowToggle, Loc.S("filterPanel.narrowFilterOnOff"));
        _narrowToggle.Click += (_, _) => _ = Controls.SetNarrowAsync(_state.NarrowEnabled != true);

        _clarSlider = new CommitSlider(-Clarifier.SliderMaxHz, Clarifier.SliderMaxHz, Clarifier.StepHz, 160, Loc.S("filterPanel.clarifierOffset"),
            rigValue: () => _state.ClarifierFor(Clarifier.Side)?.OffsetHz,
            onChanging: hz => _clarLabel.Text = Clarifier.Label(Clarifier.Clamped(hz)),
            onCommit: hz => _ = Controls.SetClarifierOffsetAsync(Clarifier.Side, hz));
        ToolTipService.SetToolTip(_clarRxToggle, Loc.S("filterPanel.clarifierRxHelp"));
        ToolTipService.SetToolTip(_clarTxToggle, Loc.S("filterPanel.clarifierTxHelp"));
        ToolTipService.SetToolTip(_clarClearButton, Loc.S("filterPanel.clarifierClearHelp"));
        _clarRxToggle.Click += (_, _) => _ = Controls.SetClarifierRxAsync(Clarifier.Side, _state.ClarifierFor(Clarifier.Side)?.RxOn != true);
        _clarTxToggle.Click += (_, _) => _ = Controls.SetClarifierTxAsync(Clarifier.Side, _state.ClarifierFor(Clarifier.Side)?.TxOn != true);
        _clarClearButton.Click += (_, _) => _ = Controls.SetClarifierOffsetAsync(Clarifier.Side, 0);
        _clarifierGroup.Children.Add(Caption("CLAR"));
        _clarifierGroup.Children.Add(_clarMainTag);
        _clarifierGroup.Children.Add(_clarRxToggle);
        _clarifierGroup.Children.Add(_clarTxToggle);
        foreach (var delta in new[] { -100, -10 })
        {
            _clarifierGroup.Children.Add(NudgeButton(delta));
        }
        _clarifierGroup.Children.Add(_clarSlider.Slider);
        foreach (var delta in new[] { 10, 100 })
        {
            _clarifierGroup.Children.Add(NudgeButton(delta));
        }
        _clarifierGroup.Children.Add(_clarLabel);
        _clarifierGroup.Children.Add(_clarClearButton);

        _mainSideButton.Click += (_, _) => Controls.SelectSide(FilterSide.Main);
        _subSideButton.Click += (_, _) => Controls.SelectSide(FilterSide.Sub);

        var row1 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20, Children = { _widthGroup, _shiftGroup } };
        var row2 = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 20,
            Children = { _contourRow.Panel, _apfRow.Panel, _narrowToggle, _notchRow.Panel },
        };
        var rows = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { row1, row2, _clarifierGroup } };
        var sides = new StackPanel
        {
            Spacing = 4,
            Width = 58,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _mainSideButton, _subSideButton },
        };

        var layout = new Grid { ColumnSpacing = 16 };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(sides, 1);
        Grid.SetColumn(_display, 2);
        layout.Children.Add(rows);
        layout.Children.Add(sides);
        layout.Children.Add(_display);
        Content = layout;

        controls.Changed += RefreshUI;
        controls.ClientChanged += OnClientChanged;
        OnClientChanged();
    }

    /// The panel is disabled while there's no client.
    private void OnClientChanged()
    {
        IsEnabled = Controls.Client is not null;
        RefreshUI();
    }

    private void OnWidthPicked()
    {
        if (_suppressWidthEvents || _widthBox.SelectedItem is not ComboBoxItem { Tag: int index })
        {
            return;
        }
        // Re-picking the current value or the stale-value fallback entry
        // sends nothing.
        var mode = _state.FilterMode;
        if (index == (_state.FilterWidthIndex ?? 0) || FilterWidthTable.Entries(mode).All(e => e.Index != index))
        {
            return;
        }
        _ = Controls.SetWidthAsync(index);
    }

    private void StepWidth(bool narrower)
    {
        if (FilterWidthTable.NeighborIndex(_state.FilterWidthIndex ?? 0, _state.FilterMode, narrower) is { } target)
        {
            _ = Controls.SetWidthAsync(target);
        }
    }

    private Button NudgeButton(int delta)
    {
        var button = new Button
        {
            Content = delta > 0 ? $"+{delta}" : $"−{-delta}",
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(button, Loc.F("filterPanel.clarifierNudge", Clarifier.Label(delta)));
        button.Click += (_, _) =>
            _ = Controls.SetClarifierOffsetAsync(Clarifier.Side, (_state.ClarifierFor(Clarifier.Side)?.OffsetHz ?? 0) + delta);
        _clarNudges.Add(button);
        return button;
    }

    // UI

    /// Re-renders every control and the display from RigState. Called after
    /// each poll, read and command.
    public void RefreshUI()
    {
        var mode = _state.FilterMode;
        var hasFilter = mode is not null;

        // WIDTH
        var entries = FilterWidthTable.Entries(mode);
        _widthGroup.Visibility = entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var current = _state.FilterWidthIndex ?? 0;
        var inColumn = entries.Any(e => e.Index == current);
        // Right after a mode change (or before any read) the value may not be
        // in this mode's column; it gets its own "—"/"Default" entry rather
        // than a blank picker.
        var key = $"{mode}|{(inColumn ? "" : FilterWidthTable.Label(_state.FilterWidthIndex, mode))}";
        _suppressWidthEvents = true;
        if (key != _widthItemsKey)
        {
            _widthItemsKey = key;
            _widthBox.Items.Clear();
            if (!inColumn)
            {
                _widthBox.Items.Add(new ComboBoxItem { Content = FilterWidthTable.Label(_state.FilterWidthIndex, mode), Tag = current });
            }
            foreach (var entry in entries)
            {
                _widthBox.Items.Add(new ComboBoxItem { Content = $"{entry.Hz} Hz", Tag = entry.Index });
            }
        }
        _widthBox.SelectedItem = _widthBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is int t && t == current);
        _suppressWidthEvents = false;
        var adjustable = FilterWidthTable.IsAdjustable(mode);
        _widthBox.IsEnabled = adjustable;
        _narrowerButton.IsEnabled = adjustable && FilterWidthTable.NeighborIndex(current, mode, narrower: true) is not null;
        _widerButton.IsEnabled = adjustable && FilterWidthTable.NeighborIndex(current, mode, narrower: false) is not null;

        // SHIFT. Snapped for display: in AM the rig answers an off-grid
        // "IS00-0001;" (Mac, 2026-09-13).
        _shiftGroup.Visibility = hasFilter ? Visibility.Visible : Visibility.Collapsed;
        var shiftSupported = IFShift.IsSupported(mode);
        _shiftSlider.Slider.IsEnabled = shiftSupported;
        var shift = _state.IfShiftHz is { } s ? IFShift.Snapped(s) : (int?)null;
        _shiftSlider.SetFromRig(shift, idle: 0);
        if (!_shiftSlider.IsDragging)
        {
            _shiftLabel.Text = IFShift.Label(shift);
        }
        _shiftCenterButton.IsEnabled = shiftSupported && shift is { } sh && sh != 0;

        // CONTOUR or APF
        var face = IFContour.FaceFor(mode);
        _contourRow.Update(visible: face == IFContour.Face.Contour, enabled: IFContour.ContourSupported(mode));
        _apfRow.Update(visible: face == IFContour.Face.Apf, enabled: IFContour.ApfSupported(mode));

        // N/W — enabled in AM/FM too: NARROW is the only width change there.
        _narrowToggle.Visibility = hasFilter ? Visibility.Visible : Visibility.Collapsed;
        _narrowToggle.IsChecked = _state.NarrowEnabled == true;
        _narrowToggle.IsEnabled = _state.NarrowEnabled is not null;

        // NOTCH
        _notchRow.Update(visible: hasFilter, enabled: IFNotch.IsSupported(mode));

        // CLAR, the selected side's.
        var clarifier = _state.ClarifierFor(Clarifier.Side);
        var clarLocked = Controls.ClarifierLocked;
        _clarMainTag.Visibility = _state.FilterSide == Clarifier.Side ? Visibility.Collapsed : Visibility.Visible;
        _clarRxToggle.IsChecked = clarifier?.RxOn == true;
        _clarRxToggle.IsEnabled = clarifier is not null;
        _clarTxToggle.IsChecked = clarifier?.TxOn == true;
        _clarTxToggle.IsEnabled = clarifier is not null && !clarLocked;
        _clarSlider.Slider.IsEnabled = clarifier is not null && !clarLocked;
        _clarSlider.SetFromRig(clarifier?.OffsetHz, idle: 0);
        foreach (var nudge in _clarNudges)
        {
            nudge.IsEnabled = clarifier is not null && !clarLocked;
        }
        if (!_clarSlider.IsDragging)
        {
            _clarLabel.Text = Clarifier.Label(clarifier?.OffsetHz);
        }
        if (clarifier is { ShiftsTransmit: true })
        {
            _clarLabel.Foreground = new SolidColorBrush(Colors.DarkOrange);
        }
        else
        {
            _clarLabel.ClearValue(TextBlock.ForegroundProperty);
        }
        _clarClearButton.IsEnabled = clarifier is { OffsetHz: not 0 } && !clarLocked;

        // MAIN / SUB
        _mainSideButton.IsChecked = _state.FilterSide == FilterSide.Main;
        _subSideButton.IsChecked = _state.FilterSide == FilterSide.Sub;
        _subSideButton.IsEnabled = Controls.SingleReceive != true;
        ToolTipService.SetToolTip(_subSideButton, Controls.SingleReceive == true
            ? Loc.S("filterPanel.sUBReceiverIsntShown")
            : Loc.S("filterPanel.applyTheFilterControls2"));

        _display.Update(new FilterPassbandModel(_state), isActive: Controls.Client is not null);
    }

    /// The live spectrum for the display (see FilterDisplay.UpdateSpectrum):
    /// Main's, or Sub's while SUB is selected — MainWindow picks.
    public void SetSpectrum(float[] spectrum) => _display.UpdateSpectrum(spectrum);

    private static TextBlock Caption(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };

    private static TextBlock ValueLabel(double minWidth) => new()
    {
        MinWidth = minWidth,
        TextAlignment = TextAlignment.Right,
        FontFamily = new FontFamily("Consolas"),
        VerticalAlignment = VerticalAlignment.Center,
        Text = "—",
    };

    private static Button IconButton(string glyph, string help)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 12 },
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(button, help);
        AutomationProperties.SetName(button, help);
        return button;
    }

    private static ToggleButton SideButton(FilterSide side)
    {
        var button = new ToggleButton
        {
            Content = new TextBlock { Text = side.DisplayName(), FontSize = 11, FontWeight = FontWeights.SemiBold },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        AutomationProperties.SetName(button, Loc.F("filterPanel.filterX", side.DisplayName()));
        if (side == FilterSide.Main)
        {
            ToolTipService.SetToolTip(button, Loc.S("filterPanel.applyTheFilterControls"));
        }
        return button;
    }

    /// A slider that reports a value once per drag (on release) or at once
    /// for keyboard changes, and that the poll leaves alone mid-drag. The
    /// Thumb marks its pointer events handled, hence handledEventsToo — the
    /// same approach as MainWindow's power slider.
    private sealed class CommitSlider
    {
        public Slider Slider { get; }
        public bool IsDragging { get; private set; }

        private readonly Func<int?> _rigValue;
        private readonly Action<int> _onChanging;
        private readonly Action<int> _onCommit;
        private bool _suppress;

        public CommitSlider(int min, int max, int step, double width, string name,
            Func<int?> rigValue, Action<int> onChanging, Action<int> onCommit)
        {
            _rigValue = rigValue;
            _onChanging = onChanging;
            _onCommit = onCommit;
            Slider = new Slider
            {
                Minimum = min,
                Maximum = max,
                StepFrequency = step,
                SmallChange = step,
                LargeChange = step * 10,
                Width = width,
                VerticalAlignment = VerticalAlignment.Center,
                IsThumbToolTipEnabled = false,
            };
            AutomationProperties.SetName(Slider, name);
            Slider.ValueChanged += (_, e) =>
            {
                if (_suppress)
                {
                    return;
                }
                _onChanging((int)e.NewValue);
                if (!IsDragging)
                {
                    _onCommit((int)e.NewValue);
                }
            };
            Slider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => IsDragging = true), true);
            Slider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => Done()), true);
            Slider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => Done()), true);
        }

        private void Done()
        {
            if (!IsDragging)
            {
                return;
            }
            IsDragging = false;
            var value = (int)Slider.Value;
            // A click that didn't move the thumb sends nothing.
            if (_rigValue() == value)
            {
                return;
            }
            _onCommit(value);
        }

        /// Moves the thumb to the rig's value (<paramref name="idle"/> before
        /// the first read) without sending it back; skipped mid-drag.
        public void SetFromRig(int? value, int idle)
        {
            if (IsDragging)
            {
                return;
            }
            _suppress = true;
            Slider.Value = value ?? idle;
            _suppress = false;
        }
    }

    /// Toggle button (checked = on) + slider + label for one on/off-plus-
    /// frequency function: CONTOUR, APF, NOTCH (the Mac's
    /// FilterToggleSlider/IFNotchControl). Before the first read the button
    /// is disabled, the slider parked at idleHz, the label "—".
    private sealed class ToggleSliderRow
    {
        public StackPanel Panel { get; } = new() { Orientation = Orientation.Horizontal, Spacing = 6 };

        private readonly ToggleButton _toggle;
        private readonly CommitSlider _slider;
        private readonly TextBlock _label = ValueLabel(58);
        private readonly Func<bool?> _isOn;
        private readonly Func<int?> _valueHz;
        private readonly Func<int?, string> _labelFor;
        private readonly int _idleHz;

        public ToggleSliderRow(string title, string help, int min, int max, int step, int idleHz,
            Func<bool?> isOn, Func<int?> valueHz, Func<int?, string> label, Func<int, int> snap,
            Action<bool> onToggle, Action<int> onCommit)
        {
            _isOn = isOn;
            _valueHz = valueHz;
            _labelFor = label;
            _idleHz = idleHz;
            // Fixed width so CONTOUR ↔ APF doesn't shift the rest of the row
            // (and the selector and display after it).
            _toggle = new ToggleButton { Content = title, MinWidth = 84, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(_toggle, help);
            _toggle.Click += (_, _) => onToggle(_isOn() != true);
            _slider = new CommitSlider(min, max, step, 160, $"{title} frequency",
                rigValue: valueHz,
                onChanging: hz => _label.Text = label(snap(hz)),
                onCommit: hz => onCommit(snap(hz)));
            Panel.Children.Add(_toggle);
            Panel.Children.Add(_slider.Slider);
            Panel.Children.Add(_label);
        }

        public void Update(bool visible, bool enabled)
        {
            Panel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            var on = _isOn();
            _toggle.IsChecked = on == true;
            _toggle.IsEnabled = enabled && on is not null;
            _slider.Slider.IsEnabled = enabled;
            _slider.SetFromRig(_valueHz(), _idleHz);
            if (!_slider.IsDragging)
            {
                _label.Text = _labelFor(_valueHz());
            }
            Panel.Opacity = on == true ? 1 : 0.7;
        }
    }
}

/// The Filter Function Display (the Mac's FilterDisplayView): passband
/// trapezoid (WIDTH/SHIFT), the notch as a narrow cut, contour as a rounded
/// dip, APF as a peak, the per-mode top markers (P / M S / C / the SSB
/// bandwidth dot) and mode/width captions, on a fixed 0-4000 Hz span, over
/// the live audio spectrum (dim everywhere, bright inside the passband)
/// while the scope display is on. Plain XAML shapes in the Mac's 240×64
/// box: the shape layer is redrawn from a FilterPassbandModel when the
/// state changes, the spectrum layer beneath it on every audio frame. The
/// bright part is clipped to the passband's flat top (a rectangle — WinUI
/// clips only to rectangles), so the skirts stay dim. Dims while
/// disconnected, like the Mac's isActive.
internal sealed class FilterDisplay : UserControl
{
    private const double W = 240;
    private const double H = 64;
    private const double Baseline = H - 14; // room for the captions
    private const double Top = 12;          // room for the top markers

    private static readonly Color Orange = Color.FromArgb(255, 255, 149, 0);
    private static readonly FontFamily CaptionFont = new("Consolas");

    private readonly Canvas _canvas = new() { Width = W, Height = H };
    private readonly Canvas _spectrumCanvas = new() { Width = W, Height = H };
    private readonly Polygon _spectrumDim = new() { Fill = Tint(Colors.LimeGreen, 0.22) };
    private readonly Polygon _spectrumBright = new() { Fill = Tint(Colors.LimeGreen, 0.7) };

    public FilterDisplay()
    {
        Content = new Border
        {
            Width = W,
            Height = H,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Colors.Black),
            BorderBrush = new SolidColorBrush(Color.FromArgb(102, 128, 128, 128)),
            BorderThickness = new Thickness(1.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Grid { Children = { _spectrumCanvas, _canvas } },
        };
        _canvas.Clip = new RectangleGeometry { Rect = new Rect(0, 0, W, H) };
        _spectrumCanvas.Clip = new RectangleGeometry { Rect = new Rect(0, 0, W, H) };
        _spectrumCanvas.Children.Add(_spectrumDim);
        _spectrumCanvas.Children.Add(_spectrumBright);
        _spectrumBright.Clip = new RectangleGeometry { Rect = new Rect(0, 0, 0, 0) };
        ToolTipService.SetToolTip(this, Loc.S("filterPanel.filterFunctionDisplayPassband"));
        AutomationProperties.SetName(this, Loc.S("filterPanel.filterFunctionDisplay"));
    }

    public void Update(FilterPassbandModel model, bool isActive)
    {
        Opacity = isActive ? 1 : 0.4;
        var children = _canvas.Children;
        children.Clear();

        _spectrumBright.Clip = new RectangleGeometry { Rect = new Rect(0, 0, 0, 0) };
        if (model.Passband is { } band)
        {
            var lo = FilterPassbandModel.X(band.Low, W);
            var hi = FilterPassbandModel.X(band.High, W);
            var skirt = W * 0.04;
            _spectrumBright.Clip = new RectangleGeometry { Rect = new Rect(lo, 0, hi - lo, H) };
            children.Add(new Polygon
            {
                Points =
                {
                    new Point(Math.Max(lo - skirt, 0), Baseline),
                    new Point(lo, Top),
                    new Point(hi, Top),
                    new Point(Math.Min(hi + skirt, W), Baseline),
                },
                Fill = Tint(Colors.White, 0.18),
                Stroke = Tint(Colors.White, 0.85),
                StrokeThickness = 1,
            });
        }

        if (model.ContourHz is { } contour)
        {
            var x = FilterPassbandModel.X(contour, W);
            const double halfWidth = 14;
            var depth = (Baseline - Top) * 0.45;
            children.Add(QuadPath(new Point(x - halfWidth, Top - 1), new Point(x, Top + depth * 2), new Point(x + halfWidth, Top - 1),
                closed: true, fill: Tint(Colors.Black, 1), stroke: null));
            children.Add(QuadPath(new Point(x - halfWidth, Top), new Point(x, Top + depth * 2), new Point(x + halfWidth, Top),
                closed: false, fill: null, stroke: Tint(Orange, 1)));
        }
        if (model.NotchHz is { } notch)
        {
            var x = FilterPassbandModel.X(notch, W);
            children.Add(new Polygon
            {
                Points = { new Point(x - 4, Top - 1), new Point(x + 4, Top - 1), new Point(x, Baseline) },
                Fill = Tint(Colors.Black, 1),
            });
            children.Add(new Line { X1 = x, Y1 = Top, X2 = x, Y2 = Baseline, Stroke = Tint(Colors.Red, 0.9), StrokeThickness = 1 });
        }
        if (model.ApfHz is { } apf)
        {
            var x = FilterPassbandModel.X(apf, W);
            children.Add(QuadPath(new Point(x - 5, Top), new Point(x, Top - 12), new Point(x + 5, Top),
                closed: true, fill: Tint(Orange, 0.7), stroke: Tint(Orange, 1)));
        }

        foreach (var marker in model.Markers)
        {
            var x = FilterPassbandModel.X(marker.Hz, W);
            if (marker.Label is { } label)
            {
                children.Add(new Line { X1 = x, Y1 = Top, X2 = x, Y2 = Baseline, Stroke = Tint(Colors.White, 0.5), StrokeThickness = 1 });
                var box = new Border
                {
                    Width = 10,
                    Height = 10,
                    CornerRadius = new CornerRadius(2),
                    Background = Tint(Colors.White, 0.85),
                    Child = new TextBlock
                    {
                        Text = label,
                        FontSize = 8,
                        FontWeight = FontWeights.Bold,
                        Foreground = Tint(Colors.Black, 1),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                };
                Canvas.SetLeft(box, x - 5);
                Canvas.SetTop(box, 1);
                children.Add(box);
            }
            else
            {
                var dot = new Ellipse { Width = 6, Height = 6, Fill = Tint(Colors.White, 0.9) };
                Canvas.SetLeft(dot, x - 3);
                Canvas.SetTop(dot, Top - 3);
                children.Add(dot);
            }
        }

        children.Add(Caption(model.ModeName, TextAlignment.Left));
        children.Add(Caption(model.WidthLabel, TextAlignment.Right));
    }

    /// Normalized 0-1 bins across the 0-4 kHz span; empty for none (scope
    /// Off, no audio, disconnected).
    public void UpdateSpectrum(float[] spectrum)
    {
        var points = new PointCollection();
        if (spectrum.Length > 1)
        {
            var usable = (Baseline - Top) * 0.75;
            var step = W / (spectrum.Length - 1);
            points.Add(new Point(0, Baseline));
            for (var i = 0; i < spectrum.Length; i++)
            {
                points.Add(new Point(i * step, Baseline - Math.Clamp(spectrum[i], 0, 1) * usable));
            }
            points.Add(new Point(W, Baseline));
        }
        _spectrumDim.Points = points;
        // A PointCollection can't be shared between two shapes.
        _spectrumBright.Points = new PointCollection();
        foreach (var p in points)
        {
            _spectrumBright.Points.Add(p);
        }
    }

    private static TextBlock Caption(string text, TextAlignment alignment)
    {
        var caption = new TextBlock
        {
            Text = text,
            Width = W - 12,
            TextAlignment = alignment,
            FontSize = 9,
            FontFamily = CaptionFont,
            FontWeight = FontWeights.Medium,
            Foreground = new SolidColorBrush(Colors.Gray),
        };
        Canvas.SetLeft(caption, 6);
        Canvas.SetTop(caption, H - 13);
        return caption;
    }

    private static Microsoft.UI.Xaml.Shapes.Path QuadPath(Point start, Point control, Point end, bool closed, Brush? fill, Brush? stroke)
    {
        var figure = new PathFigure { StartPoint = start, IsClosed = closed, IsFilled = fill is not null };
        figure.Segments.Add(new QuadraticBezierSegment { Point1 = control, Point2 = end });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Fill = fill, Stroke = stroke, StrokeThickness = 1 };
    }

    private static SolidColorBrush Tint(Color color, double opacity) =>
        new(Color.FromArgb((byte)Math.Round(opacity * 255), color.R, color.G, color.B));
}
