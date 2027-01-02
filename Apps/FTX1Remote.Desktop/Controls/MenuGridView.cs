using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop.Controls;

/// The radio's MENU pages, or the Integrated View's settings for the mode it transmits in.
/// Draws Core's MenuCells, as the Windows app does.
public sealed class MenuGridView : UserControl
{
    private static readonly (MenuPage Page, string Name)[] Pages = [(MenuPage.Ssb, "SSB"), (MenuPage.Cw, "CW"), (MenuPage.Fm, "FM/C4FM")];
    /// The rig's own value colour; darker on a light window, to be readable.
    private static readonly IBrush OnDark = new SolidColorBrush(Color.FromRgb(255, 159, 10)), OnLight = new SolidColorBrush(Color.FromRgb(176, 84, 0));

    private readonly RigMenuControls _controls;
    private readonly MenuCells _cells;
    private readonly Grid _grid = new() { ColumnSpacing = 6, RowSpacing = 6 };
    private readonly TabStrip _pages = new()
    {
        ItemsSource = Pages.Select(p => new TabStripItem { Content = p.Name, FontSize = 16, MinHeight = 36 }).ToArray(),
        SelectedIndex = 0,
    };
    /// Writes the values into the buttons and an open stepper.
    private readonly List<Action> _refreshers = [];
    private readonly List<TextBlock> _values = [];

    private readonly Func<(RigMode? Mode, bool IsC4fm)>? _transmits;
    private readonly int _columns = MenuCells.Columns;

    /// <paramref name="transmits"/>: the mode transmitted in, for the transmit settings alone.
    public MenuGridView(RigMenuControls controls, MenuHost host, Func<(RigMode? Mode, bool IsC4fm)>? transmits = null)
    {
        _controls = controls;
        if (transmits is not null)
        {
            _transmits = transmits;
            _columns = 3;
            _controls.TransmitMode = transmits();
        }
        _cells = new MenuCells(controls, host);
        _cells.PageRequested += page => _pages.SelectedIndex = Array.FindIndex(Pages, p => p.Page == page);
        for (var column = 0; column < _columns; column++)
        {
            _grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        }
        for (var row = 0; row < (transmits is null ? MenuCells.Rows : 5); row++)
        {
            _grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }
        _pages.SelectionChanged += (_, _) => ShowPage(Pages[Math.Max(0, _pages.SelectedIndex)].Page);
        Content = transmits is null ? new StackPanel { Spacing = 8, Children = { _pages, _grid } } : _grid;
        ActualThemeVariantChanged += (_, _) => Colour();
        AttachedToVisualTree += (_, _) => Colour();
        Build();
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

    internal IReadOnlyList<(MenuCell Cell, Button Button)> Buttons => _buttons;
    private readonly List<(MenuCell, Button)> _buttons = [];

    private void ShowPage(MenuPage page)
    {
        if (page == _controls.Page)
        {
            return;
        }
        _controls.Page = page;
        Build();
        // Now, not at the next slow poll.
        if (_controls.Client is { } client)
        {
            _ = _controls.RefreshFromRigAsync(client);
        }
    }

    private void Build()
    {
        _grid.Children.Clear();
        _refreshers.Clear();
        _values.Clear();
        _buttons.Clear();
        foreach (var cell in _cells.Page(_transmits is null ? _controls.Page : MenuPage.Transmit))
        {
            Add(cell);
        }
        Colour();
        Refresh();
    }

    public void Refresh()
    {
        if (_transmits?.Invoke() is { } mode && mode != _controls.TransmitMode)
        {
            _controls.TransmitMode = mode;
            Build();   // comes back here
            return;
        }
        _grid.IsEnabled = _controls.IsUsable;
        foreach (var refresh in _refreshers)
        {
            refresh();
        }
    }

    private void Colour()
    {
        var brush = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? OnDark : OnLight;
        foreach (var value in _values)
        {
            value.Foreground = brush;
        }
    }

    private void Add(MenuCell cell)
    {
        var top = new TextBlock { Text = cell.Top, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
        var bottom = new TextBlock { FontSize = cell.Look == MenuCellLook.Pair ? 11 : 15, HorizontalAlignment = HorizontalAlignment.Center };
        if (cell.Look == MenuCellLook.Value)
        {
            _values.Add(bottom);
        }
        var button = new Button
        {
            Content = new StackPanel { Spacing = 2, Children = { top, bottom } },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(2, 7),
        };
        ToolTip.SetShowOnDisabled(button, true);
        Grid.SetRow(button, (cell.Index - 1) / _columns);
        Grid.SetColumn(button, (cell.Index - 1) % _columns);
        _grid.Children.Add(button);
        _buttons.Add((cell, button));
        _refreshers.Add(() =>
        {
            bottom.Text = cell.Bottom();
            bottom.Opacity = cell.Status?.Invoke().Enabled == false ? 0.45 : 1;
            AutomationProperties.SetName(button, $"{cell.Top} {bottom.Text}".Trim());
        });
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
                ToolTip.SetTip(button, tip);
            });
        }
    }

    /// − value +, each step sent at once; holding a button repeats.
    private Flyout StepperFlyout(MenuStepper stepper)
    {
        var value = new TextBlock { MinWidth = 90, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var down = new RepeatButton { Content = "−", Width = 40, Delay = 400, Interval = 120, HorizontalContentAlignment = HorizontalAlignment.Center };
        var up = new RepeatButton { Content = "+", Width = 40, Delay = 400, Interval = 120, HorizontalContentAlignment = HorizontalAlignment.Center };
        void Update()
        {
            var current = stepper.Current();
            value.Text = stepper.Label(current);
            down.IsEnabled = current > stepper.Min;
            up.IsEnabled = current < stepper.Max;
        }
        void Move(int steps)
        {
            stepper.Move(steps);
            Update();
        }
        down.Click += (_, _) => Move(-1);
        up.Click += (_, _) => Move(1);
        var flyout = new Flyout
        {
            Placement = PlacementMode.Bottom,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { down, value, up } },
        };
        flyout.Opening += (_, _) => Update();
        _refreshers.Add(Update);
        return flyout;
    }

    /// RF POWER: sent once the slider has been let go, like the main window's.
    private Flyout PowerFlyout()
    {
        var value = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center };
        var slider = new Slider
        {
            Minimum = RigState.MinimumPowerLevel * 100, Maximum = 100, Width = 220, SmallChange = 1, LargeChange = 5,
            TickFrequency = 1, IsSnapToTickEnabled = true,
        };
        AutomationProperties.SetName(slider, "RF POWER");
        var filling = false;
        var pressed = false;
        var rested = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        rested.Tick += (_, _) =>
        {
            if (!pressed)
            {
                rested.Stop();
                _ = _controls.SetPowerLevelAsync(slider.Value / 100);
            }
        };
        slider.ValueChanged += (_, _) =>
        {
            value.Text = MenuCells.RfPowerLabel(slider.Value / 100);
            if (!filling)
            {
                rested.Stop();
                rested.Start();
            }
        };
        slider.AddHandler(PointerPressedEvent, (_, _) => pressed = true, RoutingStrategies.Tunnel);
        slider.AddHandler(PointerReleasedEvent, (_, _) => pressed = false, RoutingStrategies.Tunnel, handledEventsToo: true);
        slider.AddHandler(PointerCaptureLostEvent, (_, _) => pressed = false, handledEventsToo: true);
        var flyout = new Flyout { Placement = PlacementMode.Bottom, Content = new StackPanel { Spacing = 4, Children = { value, slider } } };
        flyout.Opening += (_, _) =>
        {
            filling = true;
            slider.Value = (_controls.State.PowerLevel ?? RigState.MinimumPowerLevel) * 100;
            value.Text = MenuCells.RfPowerLabel(slider.Value / 100);
            filling = false;
        };
        return flyout;
    }
}
