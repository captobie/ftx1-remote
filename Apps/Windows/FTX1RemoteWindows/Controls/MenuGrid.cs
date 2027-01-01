using System.Diagnostics;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Settings;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace FTX1RemoteWindows.Controls;

/// The MENU grid (the Mac's MenuPageView): draws Core's MenuCells, the table the Linux
/// app draws too. What a button is, sends and shows is there; this is only its looks.
/// PLAY/RECORD, S.LIST/M.LIST, HOME and the page 3 bottom row are the window's
/// (MenuHost).
///
/// Ranges open a flyout stepper that sends on every step; RF POWER's flyout is a slider
/// that sends on release, like the main window's power slider.
public sealed class MenuGrid : UserControl
{
    private const int PageColumns = MenuCells.Columns;
    private const int Rows = MenuCells.Rows;
    private const int TransmitColumns = 3;
    /// 7 on the MENU pages, 3 in the Integrated View's transmit settings.
    private readonly int _columns;
    /// The Integrated View's compact transmit settings (no page bar, smaller cells).
    private readonly bool _transmitSettings;
    /// The mode the rig transmits in, for TransmitSettings (C4FM flagged
    /// apart, since RigMode has none). Read each time the page is rebuilt.
    public Func<(RigMode? Mode, bool IsC4fm)>? TransmitMode { get; set; }

    /// Shared by every value line, so Settings → Appearance recolors them
    /// all by changing its Color (see ValueColor). Orange by default, like
    /// the rig's own MENU display.
    private readonly SolidColorBrush _valueBrush = new(AppSettings.ButtonValueColor.Color());
    private static readonly FontFamily ValueFont = new("Consolas");

    /// What the buttons send and where their values are read.
    public RigMenuControls Controls { get; }
    private readonly RigState _state;
    private readonly MenuCells _cells;
    private readonly Grid _grid = new() { ColumnSpacing = 6, RowSpacing = 6 };
    /// Re-renders every cell's value line (and open flyouts) from _state.
    private readonly List<Action> _refreshers = [];

    private readonly SelectorBar _pageBar = new();
    /// The value lines' color (Settings → Appearance → Button Value Color).
    public Windows.UI.Color ValueColor
    {
        get => _valueBrush.Color;
        set => _valueBrush.Color = value;
    }

    /// HOME wants the Main VFO tuned here. MainWindow owns frequency sets,
    /// since each one also has to reset VFO swap tracking.
    public event Action<long>? FrequencyRequested;

    /// S.LIST/M.LIST: MainWindow owns the APRS store and the list windows.
    public event Action<AprsListKind>? AprsListRequested;

    /// CW page PLAY / RECORD: MainWindow owns the recorder and the
    /// Recordings window.
    public event Action? RecordingsRequested;
    public event Action? RecordToggleRequested;

    /// Set by MainWindow: RECORD's ON/OFF, and whether there's audio to
    /// record (RECORD is disabled without it — the audio switch is off, or
    /// the source couldn't start).
    private bool _isRecording;
    private bool _canRecord;
    public void SetRecordingState(bool isRecording, bool canRecord)
    {
        _isRecording = isRecording;
        _canRecord = canRecord;
        RefreshLabels();
    }

    public MenuGrid(RigMenuControls controls) : this(controls, transmitSettings: false)
    {
    }

    /// The Integrated View's Transmit settings: the transmit-side items for
    /// the transmitting mode (TransmitMode), three to a row, smaller. Call
    /// RefreshTransmitMode when the mode may have changed.
    public static MenuGrid TransmitSettings(RigMenuControls controls, Func<(RigMode? Mode, bool IsC4fm)> transmitMode) =>
        new(controls, transmitSettings: true, transmitMode);

    private MenuGrid(RigMenuControls controls, bool transmitSettings, Func<(RigMode? Mode, bool IsC4fm)>? transmitMode = null)
    {
        Controls = controls;
        _state = controls.State;
        _cells = new MenuCells(controls, new MenuHost
        {
            TuneHome = band => FrequencyRequested?.Invoke(AppSettings.HomeFrequencyHz(band)),
            ShowAprsList = kind => AprsListRequested?.Invoke(kind),
            ShowRecordings = () => RecordingsRequested?.Invoke(),
            ToggleRecording = () => RecordToggleRequested?.Invoke(),
            Recording = () => (_isRecording, _canRecord),
            ShowDeepSettings = ShowDeepSettings,
        });
        _cells.PageRequested += ShowPage;
        controls.Changed += RefreshLabels;
        controls.ClientChanged += OnClientChanged;
        IsEnabled = controls.IsUsable;
        _transmitSettings = transmitSettings;
        _columns = transmitSettings ? TransmitColumns : PageColumns;
        TransmitMode = transmitMode;
        if (transmitSettings)
        {
            Controls.Page = MenuPage.Transmit;
            _grid.ColumnSpacing = 4;
            _grid.RowSpacing = 4;
        }
        for (var c = 0; c < _columns; c++)
        {
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        for (var r = 0; r < (transmitSettings ? 5 : Rows); r++)
        {
            _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        if (transmitSettings)
        {
            Content = _grid;
            BuildPage();
            return;
        }
        // The Mac's segmented page picker.
        foreach (var (page, name) in new[] { (MenuPage.Ssb, "SSB"), (MenuPage.Cw, "CW"), (MenuPage.Fm, "FM/C4FM") })
        {
            _pageBar.Items.Add(new SelectorBarItem { Text = name, Tag = page });
        }
        _pageBar.SelectedItem = _pageBar.Items[0];
        _pageBar.SelectionChanged += (_, _) =>
        {
            if (_pageBar.SelectedItem is { Tag: MenuPage page })
            {
                ShowPage(page);
            }
        };
        Content = new StackPanel { Spacing = 8, Children = { _pageBar, _grid } };
        BuildPage();
    }

    /// Rebuilds the cells for <paramref name="page"/> and reads its
    /// settings now rather than waiting for the next slow tier. Reached
    /// from both the page bar and the ◀/▶ buttons, which keep each other
    /// in step.
    private void ShowPage(MenuPage page)
    {
        if (page == Controls.Page)
        {
            return;
        }
        Controls.Page = page;
        if (_pageBar.Items.FirstOrDefault(i => i.Tag is MenuPage p && p == page) is { } item
            && !ReferenceEquals(_pageBar.SelectedItem, item))
        {
            _pageBar.SelectedItem = item;
        }
        BuildPage();
        if (Controls.Client is { } client)
        {
            _ = Controls.RefreshFromRigAsync(client);
        }
    }

    private void BuildPage()
    {
        _grid.Children.Clear();
        _refreshers.Clear();
        if (Controls.Page == MenuPage.Transmit)
        {
            Controls.TransmitMode = TransmitMode?.Invoke() ?? (null, false);
        }
        foreach (var cell in _cells.Page(Controls.Page))
        {
            AddCell(cell);
        }
        RefreshLabels();
    }

    /// TransmitSettings: rebuilds the cells when the transmitting mode
    /// changed (they differ by mode), else only the values.
    public void RefreshTransmitMode()
    {
        if (_transmitSettings && (TransmitMode?.Invoke() ?? (null, false)) != Controls.TransmitMode)
        {
            BuildPage();
        }
        else
        {
            RefreshLabels();
        }
    }

    /// The grid is disabled while there's no radio.
    private void OnClientChanged()
    {
        IsEnabled = Controls.IsUsable;
        if (!Controls.IsUsable)
        {
            _deepSettings?.Hide();
        }
    }

    public void RefreshLabels()
    {
        foreach (var refresh in _refreshers)
        {
            refresh();
        }
        Refreshed?.Invoke();
    }

    /// The labels were redrawn from the state — a read or a command landed.
    public event Action? Refreshed;

    private void AddCell(MenuCell cell)
    {
        var isWords = cell.Look == MenuCellLook.Pair;
        var topText = new TextBlock { Text = cell.Top, FontSize = _transmitSettings ? 10 : 11, HorizontalAlignment = HorizontalAlignment.Center };
        var bottomText = new TextBlock
        {
            FontFamily = isWords ? FontFamily.XamlAutoFontFamily : ValueFont,
            FontSize = isWords ? 11 : _transmitSettings ? 13 : 15,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        if (cell.Look == MenuCellLook.Value)
        {
            bottomText.Foreground = _valueBrush;
        }
        var button = new Button
        {
            Content = new StackPanel { Spacing = 2, Children = { topText, bottomText } },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            // Compact in the transmit settings, like the Mac's compactMenuItems.
            Padding = _transmitSettings ? new Thickness(2, 4, 2, 4) : new Thickness(4, 8, 4, 8),
        };
        Grid.SetRow(button, (cell.Index - 1) / _columns);
        Grid.SetColumn(button, (cell.Index - 1) % _columns);
        _grid.Children.Add(button);
        _refreshers.Add(() => bottomText.Text = cell.Bottom());
        if (cell.Press is { } press)
        {
            button.Click += (_, _) => press();
        }
        if (cell.Stepper is { } stepper)
        {
            button.Flyout = StepperFlyout(stepper);
        }
        if (cell.IsPower)
        {
            button.Flyout = PowerFlyout();
        }
        if (cell.Status is { } status)
        {
            _refreshers.Add(() =>
            {
                var (enabled, tip) = status();
                button.IsEnabled = enabled;
                ToolTipService.SetToolTip(button, tip);
            });
        }
    }

    /// The Mac's popover Stepper: − value + in a flyout. Holding a button repeats.
    private Flyout StepperFlyout(MenuStepper stepper)
    {
        var valueText = new TextBlock
        {
            FontFamily = ValueFont,
            MinWidth = 90,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var minus = new RepeatButton { Content = "−", Width = 40, Delay = 400, Interval = 120 };
        var plus = new RepeatButton { Content = "+", Width = 40, Delay = 400, Interval = 120 };

        void Update()
        {
            var value = stepper.Current();
            valueText.Text = stepper.Label(value);
            minus.IsEnabled = value > stepper.Min;
            plus.IsEnabled = value < stepper.Max;
        }

        void Move(int steps)
        {
            stepper.Move(steps);
            Update();
        }

        minus.Click += (_, _) => Move(-1);
        plus.Click += (_, _) => Move(1);
        var flyout = new Flyout
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { minus, valueText, plus } },
        };
        flyout.Opening += (_, _) => Update();
        _refreshers.Add(Update);
        return flyout;
    }

    /// RF POWER: a slider, as on the Mac. Sends once on release (or per key press), not
    /// per drag tick.
    private Flyout PowerFlyout()
    {
        var valueText = new TextBlock { FontFamily = ValueFont, HorizontalAlignment = HorizontalAlignment.Center };
        var slider = new Slider { Minimum = RigState.MinimumPowerLevel * 100, Maximum = 100, Width = 200 };
        var dragging = false;
        var suppress = false;

        void SendLevel() => _ = Controls.SetPowerLevelAsync(slider.Value / 100.0);

        slider.ValueChanged += (_, e) =>
        {
            valueText.Text = MenuCells.RfPowerLabel(e.NewValue / 100.0);
            if (!suppress && !dragging)
            {
                SendLevel();
            }
        };
        // The Thumb marks its own pointer events handled, hence
        // handledEventsToo — same as MainWindow's PowerSlider.
        slider.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => dragging = true), true);
        void Done(object sender, PointerRoutedEventArgs e)
        {
            if (!dragging)
            {
                return;
            }
            dragging = false;
            if (_state.PowerLevel is { } rig && Math.Abs(rig * 100 - slider.Value) < 0.05)
            {
                return;
            }
            SendLevel();
        }
        slider.AddHandler(PointerReleasedEvent, new PointerEventHandler(Done), true);
        slider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(Done), true);

        // ◀/▶ fine-step by one whole watt (1%); the slider's ValueChanged
        // sends it, as for a key press, and quick clicks add up.
        Button StepButton(int step, string glyph, string tip)
        {
            var b = new Button
            {
                Content = new FontIcon { Glyph = glyph, FontSize = 10 },
                Padding = new Thickness(6, 4, 6, 4),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTipService.SetToolTip(b, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, tip);
            b.Click += (_, _) => slider.Value = Math.Clamp(Math.Round(slider.Value) + step, RigState.MinimumPowerLevel * 100, 100);
            return b;
        }
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Children =
            {
                StepButton(-1, "\uE76B", Loc.S("menuGrid.decreaseRfPowerBy")),
                slider,
                StepButton(1, "\uE76C", Loc.S("menuGrid.increaseRfPowerBy")),
            },
        };

        var flyout = new Flyout
        {
            Content = new StackPanel { Spacing = 4, Children = { valueText, row } },
        };
        flyout.Opening += (_, _) =>
        {
            suppress = true;
            slider.Value = (_state.PowerLevel ?? RigState.MinimumPowerLevel) * 100;
            suppress = false;
            valueText.Text = MenuCells.RfPowerLabel(slider.Value / 100.0);
        };
        return flyout;
    }

    /// The Deep Settings screen that's open, so a disconnect can close it.
    private DeepSettingsDialog? _deepSettings;

    /// Deep Settings' reads and writes (RigSession's, for either kind of link).
    public DeepSettingsAccess? DeepSettings { get; set; }

    private async void ShowDeepSettings(string title, int[] p1s)
    {
        if (!Controls.IsUsable || DeepSettings is not { } access || _deepSettings is not null)
        {
            return;
        }
        _deepSettings = new DeepSettingsDialog(XamlRoot, ActualTheme, title, p1s, access);
        try
        {
            await _deepSettings.ShowAsync();
        }
        catch (Exception ex)
        {
            // Only one ContentDialog can be open per window.
            Controls.Report($"Deep Settings: {ex.Message}");
        }
        finally
        {
            _deepSettings = null;
        }
    }
}
