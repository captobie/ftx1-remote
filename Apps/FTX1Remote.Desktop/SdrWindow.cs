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

/// The operator's own KiwiSDR or RTL-SDR, or a public KiwiSDR: waterfall, sound, tuning and the link to the radio, over
/// Core's LocalSdrModel; or the web page of a KiwiSDR, WebSDR or OpenWebRX. Core's WebSdrFollowModel knows the station and
/// which of the two it gets. Nothing connects by itself; closing the window disconnects.
public sealed class SdrWindow : Window
{
    private readonly LocalSdrModel _model;
    private readonly WebSdrFollowModel _station;
    private readonly SdrPages _pages;
    private readonly DesktopSettings _app;
    private readonly LocalSdrData _settings;
    private readonly RigAudio _audio;
    /// Set while code, not the user, moves a control.
    private bool _updating;

    internal Button Connect { get; } = new() { MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
    internal TextBlock Status { get; } = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 2, VerticalAlignment = VerticalAlignment.Center };
    internal Button OpenSettings { get; } = new() { Content = Loc.S("integrated.openSettings") };
    /// The operator's own receivers first, then the saved stations.
    internal Button FavoritesButton { get; } = new() { Content = Loc.S("common.favorites") + " ▾" };
    internal Button Stations { get; } = new() { Content = Loc.S("webSdrWindow.stations") };
    internal TextBox Host { get; } = new() { PlaceholderText = "host:port", VerticalAlignment = VerticalAlignment.Center };
    internal Button Star { get; } = SdrStationsWindow.StarButton(false);
    /// This app's own view of a KiwiSDR, or its web page.
    internal ComboBox ViewChoice { get; } = new() { ItemsSource = new[] { Loc.S("webSdrWindow.kiwiView.native"), Loc.S("webSdrWindow.kiwiView.page") }, VerticalAlignment = VerticalAlignment.Center };
    internal ISdrPage? Page { get; private set; }
    internal static TimeSpan SoundCheck { get; set; } = TimeSpan.FromSeconds(3);
    private WebSdrFollowModel.PageRequest? _shownPage;
    /// The address whose page would have played into the radio.
    private string? _soundAtRadio;
    private readonly Panel _pageArea = new() { ClipToBounds = true, Background = Brushes.Transparent };
    internal TextBlock PageHint { get; } = new()
    {
        TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 460, Opacity = 0.7,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly WrapPanel _pageLine;
    internal CheckBox PageFollowsRig { get; } = SdrPanel.Box("webSdrWindow.followRig", "webSdrWindow.retuneTheWebSDRWhen");
    internal CheckBox PageTunesRig { get; } = SdrPanel.Box("webSdrWindow.tuneRig", "webSdrWindow.tuneTheRigsMain");
    internal CheckBox PageMutesOnTransmit { get; } = SdrPanel.Box("webSdrWindow.muteOnTX", "webSdrWindow.muteTheWebSDRWhile");
    internal ToggleButton PageMute { get; } = new() { Content = Loc.S("webSdrWindow.mute") };
    /// This app's own view.
    internal SdrPanel Panel { get; }
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    /// Why the radio is quiet, for a page; the panel has its own.
    internal TextBlock PageNote { get; } = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brushes.Gray };

    public event Action? SettingsRequested;
    private readonly SdrFavorites _favorites;
    private readonly KiwiSdrDirectory _directory;
    private readonly Func<IMapTiles> _tiles;
    private readonly Func<long?> _radioHz;
    private IReadOnlyList<KiwiSdrStation>? _filledFrom;
    internal SdrStationsWindow? StationsWindow { get; private set; }

    /// <paramref name="radioHz"/>: MAIN's frequency, null while it isn't known.
    public SdrWindow(LocalSdrModel model, WebSdrFollowModel station, SdrPages pages, DesktopSettings settings, RigAudio audio, SdrFavorites favorites, KiwiSdrDirectory directory, Func<IMapTiles> tiles, Func<long?> radioHz)
    {
        (_station, _pages) = (station, pages);
        (_model, _app, _settings, _audio) = (model, settings, settings.Sdr, audio);
        (_favorites, _directory, _tiles, _radioHz) = (favorites, directory, tiles, radioHz);
        Title = "SDR";
        (Width, Height, MinWidth, MinHeight) = (1000, 740, 720, 420);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormPanel.FitScreen(this);
        Panel = new SdrPanel(model, settings, audio, Message, () => IsRtl);

        // The address is a public one's, mostly long.
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,1.2*,Auto,Auto,2*,Auto"), ColumnSpacing = 8 };
        foreach (var (column, control) in new Control[] { Connect, FavoritesButton, Stations, Host, Star, ViewChoice, Status, OpenSettings }.Index())
        {
            Add(top, column, control);
        }

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"), RowSpacing = 8, Margin = new Thickness(12) };
        _pageLine = SdrPanel.Line(PageMute, PageFollowsRig, PageTunesRig, PageMutesOnTransmit);
        _pageArea.Children.Add(PageHint);
        foreach (var (row, control) in new Control[] { top, _pageArea, _pageLine, PageNote }.Index())
        {
            Grid.SetRow(control, row);
            root.Children.Add(control);
        }
        Grid.SetRow(Panel, 1);
        Grid.SetRowSpan(Panel, 3);
        root.Children.Add(Panel);
        Content = root;
        Wire();
        Refresh();

        _station.Changed += Refresh;
        _model.Changed += Refresh;
        _audio.Changed += ShowNote;
        _favorites.Changed += Refresh;
        _directory.Changed += FillIn;
        _timer.Tick += (_, _) => StationsWindow?.ShowRadio();
        _timer.Start();
        Closed += (_, _) =>
        {
            _station.Changed -= Refresh;
            _model.Changed -= Refresh;
            _station.Bridge.Script = null;
            _audio.Changed -= ShowNote;
            _favorites.Changed -= Refresh;
            _directory.Changed -= FillIn;
            _timer.Stop();
            Panel.Close();
        };
    }

    /// The station this window is for: a chosen one, else the operator's own.
    internal string HostPort => _station.HostPort;

    /// Connected or about to be, in either view.
    private bool IsLive => _station.IsConnected && !_station.IsNativeSession || _model.IsConnected || _model.IsLoadingPassword;

    /// The web page's side of the window, for a session or before one.
    private bool ShowsPage => _station.IsConnected ? !_station.IsNativeSession : HostPort.Length > 0 && !_station.NativeApplies;

    private bool IsRtl => LocalSdrModel.IsRtlHost(HostPort);

    private WebSdrFavorite? Own(string host) => SdrFavorites.Own(_settings).FirstOrDefault(own => LocalSdrModel.IsSameHost(own.HostPort, host));

    /// Takes a station for the next Connect, and ends the connection to another one. Only from
    /// one own receiver to the other it goes over at once: there it takes nobody's place.
    private void Select(WebSdrFavorite station)
    {
        var toOther = !LocalSdrModel.IsSameHost(HostPort, station.HostPort);
        var goesOn = IsLive && toOther && Own(station.HostPort) is not null && Own(HostPort) is not null;
        if (toOther && IsLive)
        {
            _ = _station.Disconnect();
        }
        _station.Select(Own(station.HostPort) ?? station);
        if (goesOn)
        {
            _station.Connect();
        }
        Refresh();
    }

    /// What was typed: an address, or nothing for the operator's own.
    private void TakeHost()
    {
        var typed = (Host.Text ?? "").Trim();
        if (typed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            typed = WebSdrFavorite.HostPortFromUrl(typed);
        }
        if (typed.Length == 0 && _app.SdrStationHost.Length > 0)
        {
            if (IsLive)
            {
                _ = _station.Disconnect();
            }
            _station.HostPort = "";
        }
        else if (typed.Length > 0 && typed != HostPort && (LocalSdrModel.IsValidHost(typed) || WebSdrFollowModel.IsConnectable(typed)))
        {
            Select(_favorites.Known(typed) ?? WebSdrFavorite.Create(typed, typed));
        }
        Host.Text = HostPort;
    }

    private string StationName => Own(HostPort) is null && _favorites.Known(HostPort) is { } known ? known.Name : _model.ConnectedHostPort;

    /// The list has come: what it knows about saved stations that were typed in.
    private void FillIn()
    {
        if (!ReferenceEquals(_filledFrom, _directory.Stations))
        {
            _filledFrom = _directory.Stations;
            _favorites.FillIn(_directory.Stations);
        }
    }

    internal MenuFlyout FavoritesMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var all = _favorites.Menu(SdrFavorites.Own(_settings));
        foreach (var favorite in all)
        {
            var item = new MenuItem { Header = new TextBlock { Text = favorite.Name }, ToggleType = MenuItemToggleType.Radio, IsChecked = LocalSdrModel.IsSameHost(favorite.HostPort, HostPort) };
            item.Click += (_, _) => Select(favorite);
            menu.Items.Add(item);
        }
        if (all.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = Loc.S("webSdrWindow.noFavoritesYetStar"), IsEnabled = false });
        }
        menu.Items.Add(new Separator());
        var manage = new MenuItem { Header = Loc.S("webSdrWindow.manageFavorites"), IsEnabled = _favorites.Saved.Count > 0 };
        manage.Click += (_, _) => new SdrFavoritesWindow(_favorites).ShowDialog(this);
        menu.Items.Add(manage);
        var open = new MenuItem { Header = Loc.S("integrated.openSettings") };
        open.Click += (_, _) => SettingsRequested?.Invoke();
        menu.Items.Add(open);
        return menu;
    }

    private void ShowStations()
    {
        if (StationsWindow is null)
        {
            StationsWindow = new SdrStationsWindow(_app, _pages, _favorites, _directory, _radioHz, _tiles());
            StationsWindow.Chosen += station => Select(WebSdrFavorite.FromStation(station));
            StationsWindow.WebSdrChosen += host => Select((_favorites.Known(host) ?? WebSdrFavorite.Create(host, host)) with { Platform = SdrPlatform.WebSdr });
            StationsWindow.Closed += (_, _) => StationsWindow = null;
            StationsWindow.Show(this);
        }
        StationsWindow.Activate();
    }

    private void Wire()
    {
        ToolTip.SetTip(FavoritesButton, Loc.S("webSdrWindow.chooseASavedStation"));
        FavoritesButton.Click += (_, _) => FavoritesMenu().ShowAt(FavoritesButton);
        ToolTip.SetTip(Stations, Loc.S("webSdrWindow.chooseAPublicKiwiSDR"));
        Stations.Click += (_, _) => ShowStations();
        ToolTip.SetTip(Host, Loc.S("desktopSdr.hostHelp"));
        AutomationProperties.SetName(Host, Loc.S("desktopSdr.hostName"));
        Host.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                TakeHost();
            }
        };
        Host.LostFocus += (_, _) => TakeHost();
        Host.TextChanged += (_, _) => ShowConnect();
        Star.Click += (_, _) => _favorites.Toggle(HostPort, _directory.Stations);
        Connect.Click += (_, _) =>
        {
            if (IsLive)
            {
                _ = _station.Disconnect();
            }
            else
            {
                _station.Connect();
            }
        };
        ToolTip.SetTip(ViewChoice, Loc.S("webSdrWindow.kiwiViewHelp"));
        AutomationProperties.SetName(ViewChoice, Loc.S("desktopSdr.view"));
        ViewChoice.SelectionChanged += (_, _) => ByHand(() => _station.PrefersNativeKiwi = ViewChoice.SelectedIndex == 0);
        PageMute.Click += (_, _) => _station.ToggleMuted();
        PageFollowsRig.IsCheckedChanged += (_, _) => ByHand(() => _station.FollowRig = PageFollowsRig.IsChecked == true);
        PageTunesRig.IsCheckedChanged += (_, _) => ByHand(() => _station.TuneRig = PageTunesRig.IsChecked == true);
        PageMutesOnTransmit.IsCheckedChanged += (_, _) => ByHand(() => _station.MuteOnTransmit = PageMutesOnTransmit.IsChecked == true);
        OpenSettings.Click += (_, _) => SettingsRequested?.Invoke();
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
        var (active, page) = (IsLive, ShowsPage);
        Connect.Content = Loc.S(active ? "common.disconnect" : "common.connect");
        Connect.Classes.Set("accent", !active);
        ShowConnect();
        if (!Host.IsFocused)
        {
            Host.Text = HostPort;
        }
        var own = Own(HostPort) is not null;
        SdrStationsWindow.ShowStar(Star, own || _favorites.Contains(HostPort));
        Star.IsEnabled = HostPort.Length > 0 && !own;
        if (own)
        {
            ToolTip.SetTip(Star, Loc.S("desktopSdr.ownPinned"));
        }
        ToolTip.SetShowOnDisabled(Star, true);
        // It is in the Favorites menu too.
        OpenSettings.IsVisible = HostPort.Length == 0 || (own && !page && _model.State == LocalSdrModel.ConnectionState.Failed);
        if (active || HostPort != _soundAtRadio)
        {
            _soundAtRadio = null;
        }
        Status.Text = page ? _soundAtRadio is null ? _station.Status : Loc.S("desktopSdr.pageSoundAtRadio") : StatusText();
        ToolTip.SetTip(Status, Status.Text);
        Status.ClearValue(TextBlock.ForegroundProperty);
        if (page ? _soundAtRadio is not null : _model.State == LocalSdrModel.ConnectionState.Failed)
        {
            Status.Foreground = Brushes.OrangeRed;
        }

        ViewChoice.IsVisible = _station is { NativeAvailable: true, IsRtlHost: false, HasPages: true };
        ViewChoice.SelectedIndex = _station.PrefersNativeKiwi ? 0 : 1;
        (Panel.IsVisible, _pageArea.IsVisible, _pageLine.IsVisible, PageNote.IsVisible) = (!page, page, page, page);
        PageMute.IsChecked = _station.IsMuted;
        ToolTip.SetTip(PageMute, Loc.S(_station.IsMuted ? "webSdrWindow.unmuteTheWebSDRMutes" : "webSdrWindow.muteTheWebSDRAnd"));
        (PageFollowsRig.IsChecked, PageTunesRig.IsChecked, PageMutesOnTransmit.IsChecked) = (_station.FollowRig, _station.TuneRig, _station.MuteOnTransmit);
        PageHint.Text = !_station.HasPages ? Loc.F("desktopSdr.pagesNeed", SdrPages.Package)
            : Loc.S(_soundAtRadio is null ? "webSdrWindow.pickAStationOr" : "desktopSdr.pageSoundAtRadio");
        ApplyPage();

        _updating = false;
        Panel.Refresh();
        ShowNote();
    }

    /// Also for an address still being typed, which pressing Connect takes.
    private void ShowConnect() => Connect.IsEnabled = IsLive || (Host.IsFocused && Host.Text != HostPort ? Host.Text?.Trim().Length > 0
        : HostPort.Length > 0 && (!ShowsPage || _station.HasPages));

    /// The web page follows what the station model wants to see. The view, once made, stays: see WebKitPage.
    private void ApplyPage()
    {
        if (Page is not null)
        {
            Page.View.IsVisible = _station.Page is not null;
        }
        if (_shownPage == _station.Page)
        {
            return;
        }
        _shownPage = _station.Page;
        if (_shownPage is { } wanted)
        {
            ShowPage(wanted);
        }
        else
        {
            Page?.Show(null);
        }
    }

    /// Only while its sound doesn't go to the radio; the system's default output can change any time.
    private async void ShowPage(WebSdrFollowModel.PageRequest wanted)
    {
        for (var shown = false; ; await Task.Delay(SoundCheck))
        {
            if (_shownPage != wanted)
            {
                return;
            }
            var safe = await Task.Run(_pages.SoundStaysOffTheRadio);
            if (_shownPage != wanted)
            {
                return;
            }
            if (!safe)
            {
                AppLog.Write("web pages: the system's default output is the radio's USB audio, or isn't known");
                _ = _station.Disconnect();
                _soundAtRadio = HostPort;
                Refresh();
                return;
            }
            if (!shown)
            {
                MakePage();
                Page!.Show(wanted.Url);
                shown = true;
            }
        }
    }

    private void MakePage()
    {
        if (Page is null)
        {
            Page = _pages.Create();
            Page.Loaded += _station.PageDidLoad;
            Page.Failed += _station.ReportLoadFailure;
            _station.Bridge.Script = Page.RunAsync;
            _pageArea.Children.Add(Page.View);
        }
    }

    /// The cluster's address or the callsign changed.
    internal void ClusterChanged() => Panel.ClusterChanged();

    private string StatusText() => _model.State switch
    {
        LocalSdrModel.ConnectionState.Connecting => Loc.F("localSdr.status.connecting", StationName),
        LocalSdrModel.ConnectionState.Connected => Loc.F("localSdr.status.connected", StationName,
            _model.SampleRate.ToString("F1", CultureInfo.InvariantCulture)),
        LocalSdrModel.ConnectionState.Failed => Message(_model.Error),
        _ => HostPort.Length == 0 ? Loc.S("desktopSdr.noHost")
            : _model.IsLoadingPassword ? Loc.S("localSdr.status.readingPassword")
            : Loc.S("localSdr.status.disconnected"),
    };

    /// Core's, but this app's settings have another name for the place.
    private string Message(KiwiSdrError? error) => error?.Kind switch
    {
        KiwiErrorKind.InvalidHost => Loc.S("desktopSdr.noHost"),
        KiwiErrorKind.BadPassword => Loc.S(Own(HostPort) is null ? "desktopSdr.needsPassword" : "desktopSdr.badPassword"),
        _ => SdrTexts.Message(error),
    };

    /// A page plays by itself on the computer's default output, not through this app.
    private void ShowNote() =>
        PageNote.Text = _station is { IsConnected: true, IsMuted: false } && _audio.IsRunning ? Loc.F("desktopSdr.radioQuiet", "MAIN") : "";

    // Parts

    private static void Add(Grid grid, int column, Control control)
    {
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }
}
