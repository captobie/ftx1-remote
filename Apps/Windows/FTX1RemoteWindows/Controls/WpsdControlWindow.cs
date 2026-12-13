using System.Globalization;
using System.Runtime.InteropServices;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Settings;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FTX1RemoteWindows.Controls;

/// The WPSD Control Panel — the Mac's Tools → WPSD Control Panel
/// (WPSDControlPanel.swift): the C4FM hotspot's reflector link, last-heard
/// list and system actions, through WpsdControlClient. The address is Settings
/// → Devices' hotspot address, the admin login Settings → Devices too
/// (password in Credential Manager). After a link change it asks MainWindow to
/// re-read the reflector (LinkChanged) at 3 s and 8 s, so the VFO box follows.
/// Explicit actions only: on open it reads the last-heard list (every 3 s) and
/// the reflector page, nothing else.
public sealed class WpsdControlWindow : Window
{
    private const string ParrotId = "YSF00001";

    private readonly Grid _root = new();
    private readonly TextBlock _hostText = new() { FontFamily = new FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressRing _busyRing = new() { Width = 16, Height = 16, IsActive = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _statusText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, MaxLines = 2 };

    private readonly TextBlock _currentLinkText = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly TextBlock _reflectorErrorText = new() { Foreground = new SolidColorBrush(Colors.IndianRed), TextWrapping = TextWrapping.Wrap };
    private readonly Button _reflectorSettingsButton = new() { Content = Loc.S("integrated.openSettings") };
    private readonly ProgressRing _reflectorRing = new() { Width = 16, Height = 16, IsActive = false };
    private readonly Button _refreshButton = new();
    private readonly TextBox _searchBox = new() { PlaceholderText = Loc.S("wpsd.searchReflectors") };
    private readonly ListView _reflectorList = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly Button _linkButton = new() { Content = Loc.S("wpsd.link") };
    private readonly Button _unlinkButton = new() { Content = Loc.S("wpsd.unlink") };
    private readonly Button _parrotButton = new() { Content = Loc.S("wpsd.parrot") };

    private readonly TextBlock _lastHeardErrorText = new() { Foreground = new SolidColorBrush(Colors.IndianRed), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _lastHeardRows = new();
    private readonly List<Button> _systemButtons = [];
    private readonly StackPanel _noHostPanel = new() { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _panel = new();

    private readonly DispatcherQueueTimer _pollTimer;
    private readonly CancellationTokenSource _cts = new();
    private IReadOnlyList<WpsdLastHeardEntry> _lastHeard = [];
    private IReadOnlyList<WpsdReflector> _reflectors = [];
    private string? _currentReflectorId;
    private bool _loadingReflectors;
    private bool _busy;
    private bool _polling;
    private int _followUp;

    /// A link or unlink was sent: re-read the VFO box's reflector.
    public event Action? LinkChanged;
    /// "Settings…": MainWindow opens its Settings dialog.
    public event Action? SettingsRequested;

    private static string Host => AppSettings.WpsdHost.Trim();

    public WpsdControlWindow()
    {
        Title = Loc.S("wpsd.windowTitle");
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(1000 * scale), (int)(620 * scale)));

        BuildPanel();
        _noHostPanel.Children.Add(new TextBlock { Text = Loc.S("wpsd.noHost"), FontSize = 16, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
        var settings = new Button { Content = Loc.S("integrated.openSettings"), HorizontalAlignment = HorizontalAlignment.Center };
        settings.Click += (_, _) => SettingsRequested?.Invoke();
        _noHostPanel.Children.Add(settings);
        _root.Children.Add(_panel);
        _root.Children.Add(_noHostPanel);
        Content = _root;
        ApplyTheme();

        _pollTimer = DispatcherQueue.CreateTimer();
        _pollTimer.Interval = TimeSpan.FromSeconds(3);
        _pollTimer.Tick += async (_, _) => await RefreshLastHeardAsync();
        Activated += (_, _) => ApplyHost();
        Closed += (_, _) =>
        {
            _pollTimer.Stop();
            _cts.Cancel();
        };
        ApplyHost();
        _ = RefreshLastHeardAsync();
        _ = LoadReflectorsAsync();
        _pollTimer.Start();
    }

    public void ApplyTheme()
    {
        ThemeEngine.ApplyTo(_root);
        _root.Background = ThemeEngine.WindowBackground;
    }

    /// Shows the panel or the "no hotspot address" note (Settings may change
    /// while the window is open).
    private void ApplyHost()
    {
        var hasHost = Host.Length > 0;
        _panel.Visibility = hasHost ? Visibility.Visible : Visibility.Collapsed;
        _noHostPanel.Visibility = hasHost ? Visibility.Collapsed : Visibility.Visible;
        _hostText.Text = Host;
    }

    // MARK: Layout

    private void BuildPanel()
    {
        _panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Padding = new Thickness(12, 8, 12, 8) };
        status.Children.Add(new FontIcon { Glyph = "", FontSize = 14 });
        status.Children.Add(_hostText);
        status.Children.Add(_busyRing);
        status.Children.Add(_statusText);
        _panel.Children.Add(status);

        var body = new Grid { ColumnSpacing = 0 };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var reflectors = BuildReflectorPane();
        body.Children.Add(reflectors);
        var lastHeard = BuildLastHeardPane();
        Grid.SetColumn(lastHeard, 1);
        body.Children.Add(lastHeard);
        Grid.SetRow(body, 1);
        _panel.Children.Add(body);

        var system = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Padding = new Thickness(12, 10, 12, 10) };
        system.Children.Add(new TextBlock { Text = Loc.S("wpsd.system"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        foreach (var action in Enum.GetValues<WpsdSystemAction>())
        {
            var button = new Button { Content = ActionTitle(action) };
            button.Click += async (_, _) => await ConfirmAndRunAsync(action);
            _systemButtons.Add(button);
            system.Children.Add(button);
        }
        Grid.SetRow(system, 2);
        _panel.Children.Add(system);
    }

    private FrameworkElement BuildReflectorPane()
    {
        var pane = new Grid { Padding = new Thickness(12), RowSpacing = 8 };
        for (var i = 0; i < 6; i++)
        {
            pane.RowDefinitions.Add(new RowDefinition { Height = i == 4 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        }
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = Loc.S("wpsd.reflector"), FontWeight = FontWeights.SemiBold, FontSize = 16 });
        Grid.SetColumn(_reflectorRing, 1);
        header.Children.Add(_reflectorRing);
        _refreshButton.Content = new FontIcon { Glyph = "", FontSize = 14 };
        ToolTipService.SetToolTip(_refreshButton, Loc.S("common.refresh"));
        AutomationProperties.SetName(_refreshButton, Loc.S("common.refresh"));
        _refreshButton.Click += async (_, _) => await LoadReflectorsAsync();
        Grid.SetColumn(_refreshButton, 2);
        header.Children.Add(_refreshButton);
        pane.Children.Add(header);

        var current = new StackPanel { Spacing = 2 };
        current.Children.Add(new TextBlock { Text = Loc.S("wpsd.currentLink"), FontSize = 12, Foreground = new SolidColorBrush(Colors.Gray) });
        current.Children.Add(_currentLinkText);
        Grid.SetRow(current, 1);
        pane.Children.Add(current);

        var error = new StackPanel { Spacing = 6 };
        error.Children.Add(_reflectorErrorText);
        _reflectorSettingsButton.Click += (_, _) => SettingsRequested?.Invoke();
        error.Children.Add(_reflectorSettingsButton);
        Grid.SetRow(error, 2);
        pane.Children.Add(error);

        _searchBox.TextChanged += (_, _) => RebuildReflectors();
        AutomationProperties.SetName(_searchBox, Loc.S("wpsd.searchReflectors"));
        Grid.SetRow(_searchBox, 3);
        pane.Children.Add(_searchBox);

        _reflectorList.SelectionChanged += (_, _) => UpdateButtons();
        _reflectorList.DoubleTapped += async (_, _) =>
        {
            if (SelectedId is { } id && !_busy)
            {
                await LinkAsync(id);
            }
        };
        Grid.SetRow(_reflectorList, 4);
        pane.Children.Add(_reflectorList);

        var buttons = new Grid { ColumnSpacing = 8 };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _linkButton.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        _linkButton.Click += async (_, _) =>
        {
            if (SelectedId is { } id)
            {
                await LinkAsync(id);
            }
        };
        _unlinkButton.Click += async (_, _) => await LinkAsync(null);
        ToolTipService.SetToolTip(_parrotButton, Loc.S("wpsd.parrotHelp"));
        _parrotButton.Click += async (_, _) => await LinkAsync(ParrotId);
        buttons.Children.Add(_linkButton);
        Grid.SetColumn(_unlinkButton, 1);
        buttons.Children.Add(_unlinkButton);
        Grid.SetColumn(_parrotButton, 3);
        buttons.Children.Add(_parrotButton);
        Grid.SetRow(buttons, 5);
        pane.Children.Add(buttons);
        return pane;
    }

    private static readonly GridLength[] LastHeardColumns =
    [
        new(72), new(110), new(56), new(1, GridUnitType.Star), new(52), new(72), new(48),
    ];

    private static Grid LastHeardRow(IReadOnlyList<string> cells, bool header = false, bool live = false)
    {
        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(4, 3, 4, 3) };
        foreach (var width in LastHeardColumns)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }
        for (var i = 0; i < cells.Count; i++)
        {
            var text = new TextBlock
            {
                Text = cells[i],
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = header || (live && i == 1) ? FontWeights.SemiBold : FontWeights.Normal,
                FontSize = header ? 12 : 13,
            };
            if (header)
            {
                text.Foreground = new SolidColorBrush(Colors.Gray);
            }
            else if (i is 0 or 5 or 6)
            {
                text.FontFamily = new FontFamily("Consolas");
            }
            if (live && i == 5)
            {
                text.Foreground = new SolidColorBrush(Colors.Red);
                text.FontWeight = FontWeights.SemiBold;
            }
            Grid.SetColumn(text, i);
            grid.Children.Add(text);
        }
        return grid;
    }

    private FrameworkElement BuildLastHeardPane()
    {
        var pane = new Grid { Padding = new Thickness(12), RowSpacing = 8 };
        pane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        pane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        pane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.Children.Add(new TextBlock { Text = Loc.S("common.lastHeard"), FontWeight = FontWeights.SemiBold, FontSize = 16 });
        Grid.SetColumn(_lastHeardErrorText, 1);
        header.Children.Add(_lastHeardErrorText);
        pane.Children.Add(header);
        var columns = LastHeardRow(
        [
            Loc.S("wpsd.col.time"), Loc.S("common.callsign"), Loc.S("common.mode"), Loc.S("wpsd.col.target"),
            Loc.S("common.source"), Loc.S("wpsd.col.duration"), Loc.S("wpsd.col.loss"),
        ], header: true);
        Grid.SetRow(columns, 1);
        pane.Children.Add(columns);
        var scroll = new ScrollViewer { Content = _lastHeardRows };
        Grid.SetRow(scroll, 2);
        pane.Children.Add(scroll);
        return pane;
    }

    // MARK: Data

    private string? SelectedId => (_reflectorList.SelectedItem as ListViewItem)?.Tag as string;

    private async Task<WpsdControlClient> LoggedInClientAsync()
    {
        var password = await Task.Run(WpsdAdminPassword.Read);
        return new WpsdControlClient(Host, AppSettings.WpsdAdminUser, password);
    }

    private async Task RefreshLastHeardAsync()
    {
        if (Host.Length == 0 || _polling)
        {
            return;
        }
        _polling = true;
        try
        {
            // No login needed: the API is public.
            using var client = new WpsdControlClient(Host, "", "");
            var rows = await client.LastHeardAsync(30, _cts.Token);
            _lastHeardErrorText.Text = "";
            if (!rows.SequenceEqual(_lastHeard))
            {
                _lastHeard = rows;
                RebuildLastHeard();
            }
        }
        catch (WpsdControlException e)
        {
            _lastHeardErrorText.Text = ErrorText(e);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _polling = false;
        }
    }

    private void RebuildLastHeard()
    {
        _lastHeardRows.Children.Clear();
        foreach (var row in _lastHeard)
        {
            var time = row.TimeUtc.Split(' ').LastOrDefault() ?? row.TimeUtc;
            var call = row.Suffix.Length == 0 ? row.Callsign : $"{row.Callsign}-{row.Suffix}";
            var duration = row.IsLive ? "TX"
                : row.DurationSeconds is { } seconds ? seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s" : "";
            _lastHeardRows.Children.Add(LastHeardRow([time, call, row.Mode, row.Target, row.Source, duration, row.Loss], live: row.IsLive));
        }
    }

    private async Task LoadReflectorsAsync()
    {
        if (Host.Length == 0 || _loadingReflectors)
        {
            return;
        }
        _loadingReflectors = true;
        _reflectorRing.IsActive = true;
        UpdateButtons();
        try
        {
            using var client = await LoggedInClientAsync();
            var page = await client.ReflectorPageAsync(_cts.Token);
            _reflectors = page.Reflectors;
            _currentLinkText.Text = page.CurrentLink ?? "—";
            _currentReflectorId = page.CurrentReflectorId;
            ShowReflectorError(null);
            RebuildReflectors();
        }
        catch (WpsdControlException e)
        {
            ShowReflectorError(e);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _loadingReflectors = false;
            _reflectorRing.IsActive = false;
            UpdateButtons();
        }
    }

    private void ShowReflectorError(WpsdControlException? error)
    {
        _reflectorErrorText.Text = error is null ? "" : ErrorText(error);
        _reflectorErrorText.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        _reflectorSettingsButton.Visibility = error?.Kind is WpsdControlErrorKind.NoPassword or WpsdControlErrorKind.Unauthorized
            ? Visibility.Visible : Visibility.Collapsed;
        if (_currentLinkText.Text.Length == 0)
        {
            _currentLinkText.Text = "—";
        }
    }

    private void RebuildReflectors()
    {
        var keep = SelectedId ?? _currentReflectorId;
        var query = _searchBox.Text.Trim();
        var filtered = query.Length == 0
            ? _reflectors
            : _reflectors.Where(r => r.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                                     || r.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        _reflectorList.Items.Clear();
        foreach (var reflector in filtered)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock { Text = reflector.Id, FontFamily = new FontFamily("Consolas"), Foreground = new SolidColorBrush(Colors.Gray) });
            row.Children.Add(new TextBlock { Text = reflector.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            if (reflector.Id == _currentReflectorId)
            {
                var icon = new FontIcon { Glyph = "", FontSize = 12, Foreground = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] };
                ToolTipService.SetToolTip(icon, Loc.S("wpsd.currentLink"));
                row.Children.Add(icon);
            }
            var item = new ListViewItem { Content = row, Tag = reflector.Id };
            AutomationProperties.SetName(item, $"{reflector.Id} {reflector.Name}");
            _reflectorList.Items.Add(item);
            if (reflector.Id == keep)
            {
                _reflectorList.SelectedItem = item;
            }
        }
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        _busyRing.IsActive = _busy;
        _linkButton.IsEnabled = SelectedId is not null && !_busy;
        _unlinkButton.IsEnabled = !_busy && _reflectors.Count > 0;
        _parrotButton.IsEnabled = !_busy && _reflectors.Any(r => r.Id == ParrotId);
        _refreshButton.IsEnabled = !_loadingReflectors;
        foreach (var button in _systemButtons)
        {
            button.IsEnabled = !_busy;
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        if (busy)
        {
            _statusText.Text = Loc.S("wpsd.working");
            _statusText.Foreground = new SolidColorBrush(Colors.Gray);
        }
        UpdateButtons();
    }

    private void SetStatus(string text, bool failure)
    {
        _statusText.Text = text;
        _statusText.Foreground = new SolidColorBrush(failure ? Colors.IndianRed : Colors.Gray);
    }

    /// Links to reflectorId, or unlinks with null.
    private async Task LinkAsync(string? reflectorId)
    {
        if (_busy)
        {
            return;
        }
        SetBusy(true);
        try
        {
            using var client = await LoggedInClientAsync();
            await client.LinkAsync(reflectorId, _cts.Token);
            SetStatus(reflectorId is { } id ? Loc.F("wpsd.status.linkSent", id) : Loc.S("wpsd.status.unlinkSent"), false);
            ScheduleLinkFollowUp();
        }
        catch (WpsdControlException e)
        {
            SetStatus(ErrorText(e), true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            _busy = false;
            UpdateButtons();
        }
    }

    /// YSFGateway takes a few seconds to (un)link: read the page and the
    /// hub's reflector again after 3 s and 8 s.
    private async void ScheduleLinkFollowUp()
    {
        var run = ++_followUp;
        foreach (var delay in new[] { 3, 5 })
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delay), _cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (run != _followUp)
            {
                return;
            }
            await LoadReflectorsAsync();
            LinkChanged?.Invoke();
        }
    }

    private async Task ConfirmAndRunAsync(WpsdSystemAction action)
    {
        if (_busy)
        {
            return;
        }
        var dialog = new ContentDialog
        {
            Title = ActionTitle(action),
            Content = new TextBlock { Text = ActionConfirmation(action), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = ActionTitle(action),
            CloseButtonText = Loc.S("common.cancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = _root.XamlRoot,
        };
        ThemeEngine.ApplyTo(dialog);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }
        SetBusy(true);
        try
        {
            using var client = await LoggedInClientAsync();
            switch (await client.RunAsync(action, _cts.Token))
            {
                case WpsdSystemActionResult.Succeeded:
                    SetStatus(Loc.F("wpsd.status.actionDone", ActionTitle(action)), false);
                    if (action is WpsdSystemAction.RestartServices or WpsdSystemAction.UpdateHostFiles)
                    {
                        _busy = false;
                        await LoadReflectorsAsync();
                    }
                    break;
                case WpsdSystemActionResult.Failed failed:
                    SetStatus(Loc.F("wpsd.status.actionFailed", ActionTitle(action), failed.ExitStatus), true);
                    break;
                case WpsdSystemActionResult.SentNoReply:
                    SetStatus(Loc.F("wpsd.status.actionNoReply", ActionTitle(action)), false);
                    break;
            }
        }
        catch (WpsdControlException e)
        {
            SetStatus(ErrorText(e), true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            _busy = false;
            UpdateButtons();
        }
    }

    private static string ActionTitle(WpsdSystemAction action) => Loc.S(action switch
    {
        WpsdSystemAction.RestartServices => "wpsd.action.restartServices",
        WpsdSystemAction.UpdateHostFiles => "wpsd.action.updateHostFiles",
        WpsdSystemAction.Reboot => "wpsd.action.reboot",
        _ => "wpsd.action.shutdown",
    });

    private static string ActionConfirmation(WpsdSystemAction action) => Loc.S(action switch
    {
        WpsdSystemAction.RestartServices => "wpsd.confirm.restartServices",
        WpsdSystemAction.UpdateHostFiles => "wpsd.confirm.updateHostFiles",
        WpsdSystemAction.Reboot => "wpsd.confirm.reboot",
        _ => "wpsd.confirm.shutdown",
    });

    /// WpsdControlException in words (the Mac's WPSDErrorText).
    public static string ErrorText(WpsdControlException error) => error.Kind switch
    {
        WpsdControlErrorKind.NoHost => Loc.S("wpsd.noHost"),
        WpsdControlErrorKind.NoPassword => Loc.S("wpsd.error.noPassword"),
        WpsdControlErrorKind.Unauthorized => Loc.S("wpsd.error.unauthorized"),
        WpsdControlErrorKind.NotFound => Loc.S("wpsd.error.notFound"),
        WpsdControlErrorKind.HttpStatus => Loc.F("wpsd.error.httpStatus", error.Status),
        WpsdControlErrorKind.Network => Loc.F("wpsd.error.network", error.Detail),
        WpsdControlErrorKind.UnexpectedReply => Loc.S("wpsd.error.unexpectedReply"),
        WpsdControlErrorKind.YsfManagerUnavailable => Loc.S("wpsd.error.ysfManagerUnavailable"),
        _ => Loc.F("wpsd.error.linkRefused", error.Detail),
    };

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
