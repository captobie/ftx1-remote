using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop.Controls;

/// MAIN's or SUB's box. What it shows is Core's VfoBox.
public partial class VfoBoxView : UserControl
{
    private const int MinChannel = 1, MaxChannel = 999;
    private static readonly (string Label, int Hz)[] Steps =
        [("10 Hz", 10), ("100 Hz", 100), ("1 kHz", 1_000), ("10 kHz", 10_000)];
    private static readonly IBrush Green = new SolidColorBrush(Color.FromArgb(0xB3, 0, 255, 0));

    private readonly RigSession _session;
    private readonly DesktopSettings _settings;
    private readonly Action<string> _say;
    private readonly bool _sub;
    private readonly FrequencyDisplay _frequency = new(34);

    /// For the XAML previewer.
    public VfoBoxView() : this(new RigSession(new RigSessionOptions()), new DesktopSettings(), false, _ => { }) { }

    public VfoBoxView(RigSession session, DesktopSettings settings, bool sub, Action<string> say)
    {
        (_session, _settings, _sub, _say) = (session, settings, sub, say);
        InitializeComponent();
        FrequencyHost.Children.Add(_frequency);
        AutomationProperties.SetName(_frequency, RigSession.SideName(sub));
        ToolTip.SetTip(_frequency, Loc.S("vfoBox.frequencyHelp"));
        // Not in the way of someone tuning.
        ToolTip.SetShowDelay(_frequency, 1500);
        AutomationProperties.SetName(ModeButton, $"{RigSession.SideName(sub)} {Loc.S("mainWindow.mode")}");
        _frequency.Stepped += async hz => await _session.StepFrequencyAsync(_sub, hz);
        _frequency.Clicked += OpenEntry;
        ModeButton.Click += (_, _) => OpenModeMenu();
        Refresh();
    }

    /// Who was just decoded on the APRS frequency.
    public Func<FTX1RemoteWindows.Services.Hub.HubAprsTags> Aprs { get; set; } = () => default;

    internal FrequencyDisplay Frequency => _frequency;

    public void Refresh()
    {
        var box = VfoBox.For(_session, _sub, Aprs());
        var connected = _session.IsConnected;
        SideText.Text = box.Label;
        TxRxTag.Background = box.TxRx == "RX" ? Brushes.Green : Brushes.Red;
        TxRxTag.IsVisible = connected;
        TxRxText.Text = box.TxRx;
        HighSwrTag.IsVisible = connected && box.HighSwr;
        Show(MemoryText, box.Memory);
        Show(SquelchText, connected ? box.Squelch : null);
        ModeText.Text = connected ? box.Mode : "";
        ModeChevron.IsVisible = ModeButton.IsEnabled = VfoBox.CanChooseMode(_session, _sub);
        ScanText.Text = box.Scan;
        Show(ScanText, box.Scan);
        Show(RxClarifierText, connected ? box.RxClarifier : null);
        Show(TxClarifierText, connected ? box.TxClarifier : null);
        Show(CallerText, connected ? box.Caller : null);
        Show(ReflectorText, connected ? box.Reflector : null);
        ToolTip.SetTip(ReflectorText, box.Reflector);   // it may be cut off
        _frequency.Show(_session.State.MemoryScanOn(_sub) == MemoryScanState.Scanning ? null : _session.ShownFrequencyHz(_sub),
            VfoBox.CanTune(_session, _sub));
        // The last values stay while the link or the radio is gone, dimmed.
        Frame.Opacity = connected && !_session.LinkLost && !_session.RigSilent ? 1 : 0.45;
        Frame.BorderBrush = connected && !box.Hidden ? Green : Brushes.Gray;
    }

    private static void Show(TextBlock text, string? value)
    {
        text.Text = value ?? "";
        text.IsVisible = value is not null;
    }

    private void OpenModeMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.Bottom };
        foreach (var choice in VfoBox.ModeChoices(_session, _sub))
        {
            var item = new MenuItem { Header = choice.Name, ToggleType = MenuItemToggleType.Radio, IsChecked = choice.Current };
            item.Click += async (_, _) => await choice.Select();
            menu.Items.Add(item);
        }
        menu.ShowAt(ModeButton);
    }

    private void OpenEntry()
    {
        if (BuildEntry() is { } flyout)
        {
            flyout.ShowAt(_frequency);
        }
    }

    /// A frequency in VFO mode, a channel in Memory mode, nothing in the radio's
    /// other modes.
    internal Flyout? BuildEntry()
    {
        var flyout = new Flyout { Placement = PlacementMode.Bottom };
        if (VfoBox.CanTune(_session, _sub) && _session.ShownFrequencyHz(_sub) is { } hz)
        {
            flyout.Content = FrequencyEntry(flyout, hz);
            return flyout;
        }
        if (VfoBox.InMemoryMode(_session, _sub) && !_session.State.MemoryScanActive)
        {
            flyout.Content = ChannelEntry(flyout);
            return flyout;
        }
        return null;
    }

    private StackPanel FrequencyEntry(Flyout flyout, long hz)
    {
        var box = new TextBox { Width = 150, PlaceholderText = "MHz", Text = FrequencyText.MHz(hz) };
        async Task SetAsync()
        {
            if (FrequencyText.Parse(box.Text ?? "") is not { } typed)
            {
                _say(Loc.S("vfoEntryFlyout.enterAFrequencyIn"));
                return;
            }
            flyout.Hide();
            await RunAsync(() => _sub ? _session.SetSubFrequencyAsync(typed) : _session.SetMainFrequencyAsync(typed),
                "vfoEntryFlyout.setFrequencyFailed");
        }
        var step = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = Steps.Select(s => s.Label).ToArray(),
            SelectedIndex = Math.Max(0, Array.FindIndex(Steps, s => s.Hz == _settings.FrequencyStepHz)),
        };
        step.SelectionChanged += (_, _) =>
        {
            _settings.FrequencyStepHz = Steps[Math.Max(0, step.SelectedIndex)].Hz;
            _settings.Save();
        };
        async Task StepAsync(int direction)
        {
            var landed = _session.StepFrequencyAsync(_sub, direction * _settings.FrequencyStepHz);
            box.Text = _session.ShownFrequencyHz(_sub) is { } now ? FrequencyText.MHz(now) : box.Text;
            await landed;
        }
        var modes = new ButtonGrid(3, 84);
        foreach (var choice in VfoBox.ModeChoices(_session, _sub))
        {
            Button button = null!;
            // Stays open, so a frequency can be entered after a mode.
            button = modes.Add(choice.Name, choice.Current, async () =>
            {
                modes.Mark(button);
                await RunAsync(choice.Select, "vfoEntryFlyout.setModeFailed");
            });
        }
        return Entry(box, SetAsync,
        [
            step,
            Arrows(() => StepAsync(-1), () => StepAsync(1), "vfoEntryFlyout.stepDown", "vfoEntryFlyout.stepUp"),
            modes,
        ]);
    }

    private StackPanel ChannelEntry(Flyout flyout)
    {
        var channel = _sub ? _session.State.SubMemoryChannel : _session.State.MemoryChannel;
        var box = new TextBox { Width = 110, PlaceholderText = $"Ch {MinChannel}-{MaxChannel}", Text = channel?.ToString() ?? "" };
        async Task SetAsync()
        {
            if (!int.TryParse((box.Text ?? "").Trim(), out var typed) || typed is < MinChannel or > MaxChannel)
            {
                _say(Loc.F("vfoEntryFlyout.enterAMemoryChannel", MinChannel, MaxChannel));
                return;
            }
            flyout.Hide();
            await RunAsync(() => _session.SetMemoryChannelAsync(_sub, typed), "vfoEntryFlyout.setMemoryChannelFailed");
        }
        // The radio decides what up and down mean, so the box shows the result.
        Task StepAsync(bool up) => RunAsync(() => _session.StepMemoryChannelAsync(_sub, up), "vfoEntryFlyout.memoryChannelStepFailed");
        return Entry(box, SetAsync,
            [Arrows(() => StepAsync(false), () => StepAsync(true), "vfoEntryFlyout.previousChannel", "vfoEntryFlyout.nextChannel")]);
    }

    private static StackPanel Entry(TextBox box, Func<Task> set, Control[] rest)
    {
        box.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await set();
            }
        };
        box.AttachedToVisualTree += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        var button = new Button { Content = Loc.S("vfoEntryFlyout.set") };
        button.Click += async (_, _) => await set();
        var panel = new StackPanel
        {
            Spacing = 12,
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { box, button } } },
        };
        panel.Children.AddRange(rest);
        return panel;
    }

    private static StackPanel Arrows(Func<Task> down, Func<Task> up, string downKey, string upKey)
    {
        RepeatButton Arrow(string data, string key, Func<Task> action)
        {
            var button = new RepeatButton
            {
                Width = 52,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Content = new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse(data),
                    [!Avalonia.Controls.Shapes.Shape.StrokeProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ButtonForeground"),
                    StrokeThickness = 1.5,
                },
            };
            AutomationProperties.SetName(button, Loc.S(key));
            ToolTip.SetTip(button, Loc.S(key));
            button.Click += async (_, _) => await action();
            return button;
        }
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 20,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { Arrow("M 0,0 L 6,6 L 12,0", downKey, down), Arrow("M 0,6 L 6,0 L 12,6", upKey, up) },
        };
    }

    private async Task RunAsync(Func<Task> action, string failedKey)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            _say($"{Loc.S(failedKey)}: {ex.Message}");
        }
    }
}
