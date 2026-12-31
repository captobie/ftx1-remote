using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

internal sealed record HotspotLogin(string Host, string User, string Password);

/// The WPSD Control Panel, the Windows app's: the C4FM hotspot's reflector link, last
/// heard list and system actions, over Core's WpsdControlClient. By itself it only reads:
/// the list every 3 s, the reflector page on opening and after a link.
internal sealed class WpsdWindow : Window
{
    private const string ParrotId = "YSF00001";
    private static readonly FontFamily Mono = new("monospace");

    private readonly Func<HotspotLogin> _login;
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    /// Ends the requests to a hotspot that is no longer the one, or of a closed window.
    private CancellationTokenSource _cts = new();
    private IReadOnlyList<WpsdLastHeardEntry> _heard = [];
    private IReadOnlyList<WpsdReflector> _reflectors = [];
    private string? _currentId;
    private HotspotLogin? _shownLogin;
    private bool _busy, _loading, _polling;

    internal TextBlock HostText { get; } = new() { FontFamily = Mono, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    internal TextBlock Status { get; } = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 2, VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock CurrentLink { get; } = new() { Text = "—", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    internal TextBlock ReflectorError { get; } = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.IndianRed, IsVisible = false };
    internal Button ReflectorSettings { get; } = new() { Content = Loc.S("integrated.openSettings"), IsVisible = false };
    internal Button RefreshButton { get; } = new() { Content = Loc.S("common.refresh") };
    internal TextBox Search { get; } = new() { PlaceholderText = Loc.S("wpsd.searchReflectors") };
    internal ListBox Reflectors { get; } = new();
    internal Button Link { get; } = new() { Content = Loc.S("wpsd.link"), Classes = { "accent" } };
    internal Button Unlink { get; } = new() { Content = Loc.S("wpsd.unlink") };
    internal Button Parrot { get; } = new() { Content = Loc.S("wpsd.parrot") };
    internal TextBlock HeardError { get; } = new() { FontSize = 12, Foreground = Brushes.IndianRed, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    internal StackPanel Heard { get; } = new();
    internal Dictionary<WpsdSystemAction, Button> Actions { get; } = [];
    internal Control NoHost { get; }
    internal AskWindow? Question { get; private set; }
    private readonly Control _panel;

    /// A link or unlink was sent: read the boxes' reflector again.
    public event Action? LinkChanged;
    public event Action? SettingsRequested;

    /// <paramref name="login"/> is asked before every request.
    public WpsdWindow(Func<HotspotLogin> login)
    {
        _login = login;
        Title = Loc.S("wpsd.windowTitle");
        (Width, Height, MinWidth, MinHeight) = (1000, 620, 780, 400);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormPanel.FitScreen(this);

        var settings = new Button { Content = Loc.S("integrated.openSettings"), HorizontalAlignment = HorizontalAlignment.Center };
        settings.Click += (_, _) => SettingsRequested?.Invoke();
        NoHost = new StackPanel
        {
            Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = Loc.S("desktopWpsd.noHost"), FontSize = 16, TextWrapping = TextWrapping.Wrap }, settings },
        };
        _panel = Panel();
        Content = new Panel { Children = { _panel, NoHost } };

        _pollTimer.Tick += async (_, _) => await ReadHeardAsync();
        Closed += (_, _) =>
        {
            _pollTimer.Stop();
            _cts.Cancel();
        };
        Reload();
        _pollTimer.Start();
    }

    internal string? SelectedId => (Reflectors.SelectedItem as WpsdReflector)?.Id;
    private string Host => _login().Host;

    /// From the start: on opening, and when the address or the login has changed.
    public void Reload()
    {
        var login = _login();
        if (login == _shownLogin)
        {
            return;
        }
        _shownLogin = login;
        _cts.Cancel();
        _cts = new();
        _busy = _loading = _polling = false;
        (_heard, _reflectors, _currentId) = ([], [], null);
        Say("", failure: false);
        CurrentLink.Text = "—";
        HeardError.Text = "";
        var host = login.Host;
        HostText.Text = host;
        _panel.IsVisible = host.Length > 0;
        NoHost.IsVisible = host.Length == 0;
        ShowHeard();
        ShowReflectors();
        ShowReflectorError(null);
        _ = ReadHeardAsync();
        _ = ReadReflectorsAsync();
    }

    // Layout

    private Grid Panel()
    {
        var top = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 12, MinHeight = 20, Children = { HostText, Status } };
        Grid.SetColumn(Status, 1);
        var body = new Grid { ColumnDefinitions = new("5*,9*"), ColumnSpacing = 16, Children = { ReflectorPane() } };
        var heard = HeardPane();
        Grid.SetColumn(heard, 1);
        body.Children.Add(heard);
        var system = new WrapPanel
        {
            ItemSpacing = 8, LineSpacing = 6,
            Children = { new TextBlock { Text = Loc.S("wpsd.system"), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center } },
        };
        foreach (var action in Enum.GetValues<WpsdSystemAction>())
        {
            var button = Actions[action] = new Button { Content = WpsdText.ActionTitle(action) };
            button.Click += async (_, _) => await AskAndRunAsync(action);
            system.Children.Add(button);
        }
        return Rows("Auto,*,Auto", 12, top, body, system, margin: 12);
    }

    private Grid ReflectorPane()
    {
        RefreshButton.Click += async (_, _) => await ReadReflectorsAsync();
        ReflectorSettings.Click += (_, _) => SettingsRequested?.Invoke();
        Search.TextChanged += (_, _) => ShowReflectors();
        AutomationProperties.SetName(Search, Loc.S("wpsd.searchReflectors"));
        AutomationProperties.SetName(Reflectors, Loc.S("wpsd.reflector"));
        Reflectors.ItemTemplate = new FuncDataTemplate<WpsdReflector>((reflector, _) => reflector is null ? null : ReflectorRow(reflector));
        Reflectors.SelectionChanged += (_, _) => ShowButtons();
        Reflectors.DoubleTapped += async (_, e) =>
        {
            // On a row, not on the scroll bar.
            if (e.Source is Visual at && at.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null && SelectedId is { } id)
            {
                await LinkAsync(id);
            }
        };
        Link.Click += async (_, _) =>
        {
            if (SelectedId is { } id)
            {
                await LinkAsync(id);
            }
        };
        Unlink.Click += async (_, _) => await LinkAsync(null);
        Parrot.Click += async (_, _) => await LinkAsync(ParrotId);
        ToolTip.SetTip(Parrot, Loc.S("wpsd.parrotHelp"));

        var header = new Grid { ColumnDefinitions = new("*,Auto"), Children = { Heading("wpsd.reflector"), RefreshButton } };
        Grid.SetColumn(RefreshButton, 1);
        var current = new StackPanel { Spacing = 2, Children = { FormPanel.Secondary(Loc.S("wpsd.currentLink")), CurrentLink } };
        var error = new StackPanel { Spacing = 6, Children = { ReflectorError, ReflectorSettings } };
        var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { Link, Unlink, Parrot } };
        return Rows("Auto,Auto,Auto,Auto,*,Auto", 8, header, current, error, Search, Reflectors, buttons);
    }

    private Grid ReflectorRow(WpsdReflector reflector)
    {
        var linked = reflector.Id == _currentId;
        var id = new TextBlock { Text = reflector.Id, FontFamily = Mono, Opacity = 0.7 };
        var name = new TextBlock { Text = reflector.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = linked ? FontWeight.Bold : FontWeight.Normal };
        var row = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 8, Children = { id, name } };
        Grid.SetColumn(name, 1);
        ToolTip.SetTip(name, reflector.Name);
        if (linked)
        {
            var mark = new TextBlock { Text = "✓", FontWeight = FontWeight.Bold };
            ToolTip.SetTip(mark, Loc.S("wpsd.currentLink"));
            Grid.SetColumn(mark, 2);
            row.Children.Add(mark);
        }
        return row;
    }

    private Grid HeardPane()
    {
        Grid.SetColumn(HeardError, 1);
        var header = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 12, Children = { Heading("common.lastHeard"), HeardError } };
        var columns = HeardRow([Loc.S("wpsd.col.time"), Loc.S("common.callsign"), Loc.S("common.mode"), Loc.S("wpsd.col.target"),
            Loc.S("common.source"), Loc.S("wpsd.col.duration"), Loc.S("wpsd.col.loss")], header: true, live: false);
        // The scroll bar is always there, so it doesn't lie on the last column.
        return Rows("Auto,Auto,*", 6, header, columns, new ScrollViewer { Content = Heard, AllowAutoHide = false });
    }

    private static Grid HeardRow(string[] cells, bool header, bool live)
    {
        var row = new Grid { ColumnDefinitions = new("72,94,44,*,46,54,46"), ColumnSpacing = 6, Margin = new Thickness(0, 3, 20, 3) };
        for (var i = 0; i < cells.Length; i++)
        {
            var text = new TextBlock
            {
                Text = cells[i], TextTrimming = TextTrimming.CharacterEllipsis, FontSize = header ? 12 : 13,
                FontWeight = header || (live && i is 1 or 5) ? FontWeight.SemiBold : FontWeight.Normal, Opacity = header ? 0.7 : 1,
            };
            ToolTip.SetTip(text, cells[i].Length > 0 ? cells[i] : null);   // it may be cut off
            if (live && i == 5)
            {
                text.Foreground = Brushes.Red;
            }
            Grid.SetColumn(text, i);
            row.Children.Add(text);
        }
        return row;
    }

    private static TextBlock Heading(string key) =>
        new() { Text = Loc.S(key), FontWeight = FontWeight.SemiBold, FontSize = 16, VerticalAlignment = VerticalAlignment.Center };

    private static Grid Rows(string heights, double spacing, Control a, Control b, Control c, double margin) =>
        Rows(heights, spacing, [a, b, c], margin);

    private static Grid Rows(string heights, double spacing, params Control[] rows) => Rows(heights, spacing, rows, 0);

    private static Grid Rows(string heights, double spacing, Control[] rows, double margin)
    {
        var grid = new Grid { RowDefinitions = new(heights), RowSpacing = spacing, Margin = new Thickness(margin) };
        foreach (var (i, row) in rows.Index())
        {
            Grid.SetRow(row, i);
            grid.Children.Add(row);
        }
        return grid;
    }

    // Showing

    private void ShowHeard()
    {
        Heard.Children.Clear();
        foreach (var row in _heard)
        {
            var duration = row.IsLive ? "TX"
                : row.DurationSeconds is { } seconds ? seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s" : "";
            Heard.Children.Add(HeardRow([row.TimeUtc.Split(' ').Last(), row.Suffix.Length == 0 ? row.Callsign : $"{row.Callsign}-{row.Suffix}",
                row.Mode, row.Target, row.Source, duration, row.Loss], header: false, row.IsLive));
        }
    }

    /// Keeps the picked one, else picks the linked one.
    private void ShowReflectors()
    {
        var keep = SelectedId ?? _currentId;
        var query = (Search.Text ?? "").Trim();
        var shown = _reflectors.Where(r => r.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
            || r.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        Reflectors.ItemsSource = shown;
        Reflectors.SelectedItem = shown.FirstOrDefault(r => r.Id == keep);
        if (Reflectors.SelectedItem is { } picked)
        {
            Reflectors.ScrollIntoView(picked);
        }
        ShowButtons();
    }

    private void ShowReflectorError(WpsdControlException? error)
    {
        ReflectorError.Text = error is null ? "" : ErrorText(error);
        ReflectorError.IsVisible = error is not null;
        ReflectorSettings.IsVisible = error?.Kind is WpsdControlErrorKind.NoPassword or WpsdControlErrorKind.Unauthorized;
    }

    private void ShowButtons()
    {
        Link.IsEnabled = !_busy && SelectedId is not null;
        Unlink.IsEnabled = !_busy && _reflectors.Count > 0;
        Parrot.IsEnabled = !_busy && _reflectors.Any(r => r.Id == ParrotId);
        RefreshButton.IsEnabled = !_loading;
        foreach (var button in Actions.Values)
        {
            button.IsEnabled = !_busy;
        }
    }

    private void Say(string text, bool failure)
    {
        Status.Text = text;
        Status.Foreground = failure ? Brushes.IndianRed : Foreground;
    }

    private static string ErrorText(WpsdControlException error) => error.Kind switch
    {
        // Core's words name a page of the Windows app's Settings.
        WpsdControlErrorKind.NoHost => Loc.S("desktopWpsd.noHost"),
        WpsdControlErrorKind.NoPassword => Loc.S("desktopWpsd.noPassword"),
        WpsdControlErrorKind.Unauthorized => Loc.S("desktopWpsd.unauthorized"),
        _ => WpsdText.ErrorText(error),
    };

    // The hotspot

    private WpsdControlClient Client()
    {
        var login = _login();
        return new WpsdControlClient(login.Host, login.User, login.Password);
    }

    private async Task ReadHeardAsync()
    {
        if (_polling || Host.Length == 0)
        {
            return;
        }
        _polling = true;
        var token = _cts.Token;
        try
        {
            using var client = Client();
            var rows = await client.LastHeardAsync(token: token);
            token.ThrowIfCancellationRequested();
            HeardError.Text = "";
            if (!rows.SequenceEqual(_heard))
            {
                _heard = rows;
                ShowHeard();
            }
        }
        catch (WpsdControlException e) when (!token.IsCancellationRequested)
        {
            HeardError.Text = ErrorText(e);
        }
        catch (Exception e) when (token.IsCancellationRequested && e is WpsdControlException or OperationCanceledException)
        {
            return;   // Reload has started anew
        }
        _polling = false;
    }

    private async Task ReadReflectorsAsync()
    {
        if (_loading || Host.Length == 0)
        {
            return;
        }
        _loading = true;
        ShowButtons();
        var token = _cts.Token;
        try
        {
            using var client = Client();
            var page = await client.ReflectorPageAsync(token);
            token.ThrowIfCancellationRequested();
            (_reflectors, _currentId) = (page.Reflectors, page.CurrentReflectorId);
            CurrentLink.Text = page.CurrentLink ?? "—";
            ShowReflectorError(null);
            ShowReflectors();
        }
        catch (WpsdControlException e) when (!token.IsCancellationRequested)
        {
            ShowReflectorError(e);
        }
        catch (Exception e) when (token.IsCancellationRequested && e is WpsdControlException or OperationCanceledException)
        {
            return;
        }
        _loading = false;
        ShowButtons();
    }

    /// null unlinks.
    private Task LinkAsync(string? id) => CommandAsync(async (client, token) =>
    {
        await client.LinkAsync(id, token);
        token.ThrowIfCancellationRequested();
        Say(id is null ? Loc.S("wpsd.status.unlinkSent") : Loc.F("wpsd.status.linkSent", id), failure: false);
        _ = FollowLinkAsync(token);
    });

    /// The hotspot takes a few seconds to link.
    private async Task FollowLinkAsync(CancellationToken token)
    {
        foreach (var seconds in new[] { 3, 5 })
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await ReadReflectorsAsync();
            LinkChanged?.Invoke();
        }
    }

    private async Task AskAndRunAsync(WpsdSystemAction action)
    {
        if (_busy || Question is not null)
        {
            return;
        }
        var title = WpsdText.ActionTitle(action);
        var asked = _cts.Token;
        Question = new AskWindow(title, AskWindow.Paragraph(WpsdText.ActionConfirmation(action)), title, risky: true);
        var yes = await Question.ShowDialog<bool>(this);
        Question = null;
        // Not to another hotspot than the one it was asked for.
        if (!yes || asked.IsCancellationRequested)
        {
            return;
        }
        await CommandAsync(async (client, token) =>
        {
            var result = await client.RunAsync(action, token);
            token.ThrowIfCancellationRequested();
            Say(result switch
            {
                WpsdSystemActionResult.Succeeded => Loc.F("wpsd.status.actionDone", title),
                WpsdSystemActionResult.Failed failed => Loc.F("wpsd.status.actionFailed", title, failed.ExitStatus),
                _ => Loc.F("wpsd.status.actionNoReply", title),
            }, result is WpsdSystemActionResult.Failed);
            if (result is WpsdSystemActionResult.Succeeded && !action.MayDropConnection())
            {
                _ = ReadReflectorsAsync();
            }
        });
    }

    private async Task CommandAsync(Func<WpsdControlClient, CancellationToken, Task> command)
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        Say(Loc.S("wpsd.working"), failure: false);
        ShowButtons();
        var token = _cts.Token;
        try
        {
            using var client = Client();
            await command(client, token);
        }
        catch (WpsdControlException e) when (!token.IsCancellationRequested)
        {
            Say(ErrorText(e), failure: true);
        }
        catch (Exception e) when (token.IsCancellationRequested && e is WpsdControlException or OperationCanceledException)
        {
            return;
        }
        _busy = false;
        ShowButtons();
    }
}
