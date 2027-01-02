using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The public KiwiSDRs, as a list or on a map. Choosing one only fills the SDR window's
/// address: it never connects. Beside them websdr.org, the WebSDRs' own directory, as the web page it is. The list is fetched when this window opens, if the kept one
/// is older than half an hour, or with Refresh.
public sealed class SdrStationsWindow : Window
{
    private const string Columns = "34,2.4*,1.6*,80,64,60,110,1.8*";
    private static readonly IBrush Gold = new SolidColorBrush(Color.FromRgb(0xe0, 0xa0, 0x00));
    private static readonly IBrush Free = new SolidColorBrush(Color.FromRgb(0x2e, 0x8b, 0x3d)), Full = new SolidColorBrush(Color.FromRgb(0xd0, 0x2c, 0x2c)),
        Uncounted = new SolidColorBrush(Color.FromRgb(0x70, 0x70, 0x70));

    private readonly DesktopSettings _settings;
    private readonly SdrPages _pages;
    private readonly SdrFavorites _favorites;
    private readonly KiwiSdrDirectory _directory;
    private readonly Func<long?> _radioHz;
    private readonly IMapTiles _tiles;
    private readonly Dictionary<KiwiStationColumn, Button> _headings = [];
    private readonly Grid _header = new() { ColumnDefinitions = new ColumnDefinitions(Columns), ColumnSpacing = 10, Margin = new Thickness(8, 0, 20, 0) };
    private readonly StackPanel _empty = new() { Spacing = 6, MaxWidth = 440, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Panel _mapPanel = new() { ClipToBounds = true };
    private readonly DispatcherTimer _fit = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private KiwiStationColumn _sort;
    private bool _descending;
    private bool _filling;
    private string? _fitted;

    internal TextBox Search { get; } = new() { PlaceholderText = Loc.S("webSdrStationsWindow.searchNameLocationGrid"), Width = 290 };
    internal CheckBox Covers { get; } = new() { MinWidth = 0 };
    internal CheckBox HideFull { get; } = new() { Content = Loc.S("webSdrStationsWindow.hideFull"), MinWidth = 0 };
    internal CheckBox FavoritesOnly { get; } = new() { Content = Loc.S("webSdrStationsWindow.favoritesOnly"), MinWidth = 0 };
    internal ToggleButton AsList { get; } = new() { Content = Loc.S("webSdrStationsWindow.layoutList") };
    internal ToggleButton AsMap { get; } = new() { Content = Loc.S("webSdrStationsWindow.layoutMap") };
    internal TextBlock GridHint { get; } = new() { Text = Loc.S("webSdrStationsWindow.setYourGridSquare"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    internal ListBox List { get; } = new() { Padding = default };
    internal TextBlock EmptyTitle { get; } = new() { FontSize = 18, FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    internal TextBlock EmptyHint { get; } = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Opacity = 0.7 };
    internal TextBlock Summary { get; } = new() { FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    internal TextBlock Failure { get; } = new() { FontSize = 12, Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
    internal Button RefreshList { get; } = new() { Content = Loc.S("common.refresh"), VerticalAlignment = VerticalAlignment.Center };
    internal Button Use { get; } = new() { Content = Loc.S("webSdrStationsWindow.useStation"), Classes = { "accent" }, VerticalAlignment = VerticalAlignment.Center };
    internal MapView? Map { get; private set; }
    internal Border? Card { get; private set; }
    private TextBlock? _cardText, _mapProblem;
    internal Button? CardStar { get; private set; }
    internal IReadOnlyList<KiwiStationRow> Rows { get; private set; } = [];

    internal ToggleButton KiwiTab { get; } = new() { Content = "KiwiSDR" };
    internal ToggleButton WebSdrTab { get; } = new() { Content = "WebSDR" };
    internal ISdrPage? OrgPage { get; private set; }
    internal TextBlock OrgProblem { get; } = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    internal Button Reload { get; } = new() { Content = Loc.S("webSdrStationsWindow.reload"), VerticalAlignment = VerticalAlignment.Center };
    private readonly Panel _orgArea = new() { ClipToBounds = true };
    private readonly Grid _org, _kiwi;

    public event Action<KiwiSdrStation>? Chosen;
    /// A WebSDR's host:port.
    public event Action<string>? WebSdrChosen;

    public SdrStationsWindow(DesktopSettings settings, SdrPages pages, SdrFavorites favorites, KiwiSdrDirectory directory, Func<long?> radioHz, IMapTiles tiles)
    {
        _pages = pages;
        (_settings, _favorites, _directory, _radioHz, _tiles) = (settings, favorites, directory, radioHz, tiles);
        Title = Loc.S("desktopSdr.stationsTitle");
        (Width, Height, MinWidth, MinHeight) = (1060, 620, 720, 380);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormPanel.FitScreen(this);
        _sort = Home is null ? KiwiStationColumn.Name : KiwiStationColumn.Distance;

        var filters = new WrapPanel { ItemSpacing = 14, LineSpacing = 4, Children = { Search, Covers, HideFull, FavoritesOnly } };
        var layout = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Top, Children = { AsList, AsMap } };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12, Children = { filters, layout } };
        Grid.SetColumn(layout, 1);
        BuildHeader();
        List.ItemTemplate = new FuncDataTemplate<KiwiStationRow>((row, _) => row is null ? null : new StationLine(row, this));
        // The scroll bar is always there, so it doesn't lie on the last column.
        ScrollViewer.SetAllowAutoHide(List, false);
        ScrollViewer.SetHorizontalScrollBarVisibility(List, ScrollBarVisibility.Disabled);
        _empty.Children.AddRange([EmptyTitle, EmptyHint]);
        var cancel = new Button { Content = Loc.S("common.cancel"), VerticalAlignment = VerticalAlignment.Center, IsCancel = true };
        cancel.Click += (_, _) => Close();
        var footer = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), ColumnSpacing = 8,
            Children = { new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Summary, Failure } }, RefreshList, cancel, Use },
        };
        foreach (var (column, button) in new[] { RefreshList, cancel, Use }.Index())
        {
            Grid.SetColumn(button, column + 1);
        }
        var body = new Panel { Children = { List, _mapPanel, _empty } };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto"), RowSpacing = 6 };
        foreach (var (row, control) in new Control[] { top, GridHint, _header, body, footer }.Index())
        {
            Grid.SetRow(control, row);
            root.Children.Add(control);
        }
        _kiwi = root;
        var close = new Button { Content = Loc.S("common.cancel"), VerticalAlignment = VerticalAlignment.Center };
        close.Click += (_, _) => Close();
        _orgArea.Children.Add(OrgProblem);
        var orgFooter = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8,
            Children = { new TextBlock { Text = Loc.S("webSdrStationsWindow.clickAStationTo"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }, Reload, close },
        };
        (_org = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 6, Children = { _orgArea, orgFooter } }).IsVisible = false;
        Grid.SetRow(orgFooter, 1);
        Grid.SetColumn(Reload, 1);
        Grid.SetColumn(close, 2);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { KiwiTab, WebSdrTab } };
        var both = new Panel { Children = { _kiwi, _org } };
        Grid.SetRow(both, 1);
        Content = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 8, Margin = new Thickness(12), Children = { tabs, both } };
        KiwiTab.Click += (_, _) => ShowTab(webSdr: false);
        WebSdrTab.Click += (_, _) => ShowTab(webSdr: true);
        Reload.Click += (_, _) => LoadOrg();

        Search.TextChanged += (_, _) => Refresh();
        foreach (var box in new[] { Covers, HideFull, FavoritesOnly })
        {
            box.IsCheckedChanged += (_, _) => Refresh();
        }
        AsList.Click += (_, _) => ShowLayout(map: false);
        AsMap.Click += (_, _) => ShowLayout(map: true);
        List.SelectionChanged += (_, _) =>
        {
            if (!_filling)
            {
                ShowSelection();
            }
        };
        List.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual and not Button)
            {
                Choose();
            }
        };
        List.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Choose();
            }
        };
        RefreshList.Click += (_, _) => _directory.Refresh();
        Use.Click += (_, _) => Choose();
        _fit.Tick += (_, _) =>
        {
            _fit.Stop();
            _fitted = FitKey;
            Map?.Fit();
        };
        _directory.Changed += Refresh;
        _favorites.Changed += Refresh;
        Closed += (_, _) =>
        {
            _directory.Changed -= Refresh;
            _favorites.Changed -= Refresh;
            _fit.Stop();
            Map?.Stop();
        };
        ShowRadio();
        ShowLayout(_settings.ShowsSdrStationsOnMap);
        ShowTab(_settings.ShowsWebSdrStations);
    }

    private void ShowTab(bool webSdr)
    {
        if (_settings.ShowsWebSdrStations != webSdr)
        {
            _settings.ShowsWebSdrStations = webSdr;
            _settings.Save();
        }
        (KiwiTab.IsChecked, WebSdrTab.IsChecked, _kiwi.IsVisible, _org.IsVisible) = (!webSdr, webSdr, !webSdr, webSdr);
        if (!webSdr)
        {
            _directory.LoadIfNeeded();
        }
        else if (OrgPage is null)
        {
            LoadOrg();
        }
    }

    /// The site, never its list: see Core's WebSdrOrg.
    private void LoadOrg()
    {
        Reload.IsEnabled = _pages.Available;
        if (!_pages.Available)
        {
            OrgProblem.Text = Loc.F("desktopSdr.pagesNeed", SdrPages.Package);
            return;
        }
        if (OrgPage is null)
        {
            OrgPage = _pages.Create();
            OrgPage.Leaving = LeavesForStation;
            OrgPage.Failed += why =>
            {
                OrgProblem.Text = Loc.F("webSdrStationsWindow.couldntLoadWebsdrOrg", why);
                OrgPage.View.IsVisible = false;
            };
            _orgArea.Children.Add(OrgPage.View);
        }
        OrgPage.View.IsVisible = true;
        OrgPage.Show(WebSdrOrg.HomeUrl);
    }

    private bool LeavesForStation(Uri url)
    {
        if (url.Scheme == "mailto")
        {
            _pages.OpenOutside(url);
            return true;
        }
        if (url.Scheme is not ("http" or "https") || WebSdrOrg.IsDirectoryPage(url))
        {
            return false;
        }
        // Not from inside the page's own question: this closes its window.
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible)
            {
                WebSdrChosen?.Invoke(WebSdrFavorite.HostPortFromUrl(url.AbsoluteUri));
                Close();
            }
        });
        return true;
    }

    private (double Latitude, double Longitude)? Home => Maidenhead.Coordinates(_settings.GridSquare);

    private KiwiStationRow? Selected => List.SelectedItem as KiwiStationRow;

    /// The radio's frequency may have changed.
    internal void ShowRadio()
    {
        var hz = _radioHz();
        Covers.Content = hz is { } f ? Loc.F("webSdrStationsWindow.coversXMHz", f / 1_000_000.0) : Loc.S("webSdrStationsWindow.coversRigFrequency");
        Covers.IsEnabled = hz is not null;
        ToolTip.SetTip(Covers, Loc.S(hz is null ? "webSdrStationsWindow.availableOnceTheRigs" : "webSdrStationsWindow.onlyStationsWhoseReceive"));
        ToolTip.SetShowOnDisabled(Covers, true);
    }

    private void BuildHeader()
    {
        foreach (var (column, title) in new[]
        {
            (KiwiStationColumn.Name, Loc.S("common.name")), (KiwiStationColumn.Location, Loc.S("webSdrStationsWindow.location")),
            (KiwiStationColumn.Distance, Loc.S("webSdrStationsWindow.distance")), (KiwiStationColumn.Users, Loc.S("webSdrStationsWindow.users")),
            (KiwiStationColumn.Snr, "SNR"), (KiwiStationColumn.Range, Loc.S("webSdrStationsWindow.range")), (KiwiStationColumn.Antenna, Loc.S("webSdrStationsWindow.antenna")),
        })
        {
            var button = _headings[column] = new Button
            {
                Content = title, Tag = title, Padding = new Thickness(0, 2), Background = Brushes.Transparent, FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            button.Click += (_, _) =>
            {
                (_sort, _descending) = (column, _sort == column && !_descending);
                Refresh();
            };
            Grid.SetColumn(button, (int)column);
            _header.Children.Add(button);
        }
    }

    internal Button Heading(KiwiStationColumn column) => _headings[column];

    private void ShowLayout(bool map)
    {
        if (_settings.ShowsSdrStationsOnMap != map)
        {
            _settings.ShowsSdrStationsOnMap = map;
            _settings.Save();
        }
        (AsList.IsChecked, AsMap.IsChecked) = (!map, map);
        (List.IsVisible, _header.IsVisible, _mapPanel.IsVisible) = (!map, !map, map);
        if (map && Map is null)
        {
            BuildMap();
        }
        Refresh();
    }

    private void Refresh()
    {
        var home = Home;
        GridHint.IsVisible = home is null;
        var filter = new KiwiStationFilter(Search.Text ?? "", Covers.IsChecked == true ? _radioHz() : null, HideFull.IsChecked == true,
            FavoritesOnly.IsChecked == true ? IsFavorite : null,
            // One behind a converter is only for its web page.
            _pages.Available ? null : LocalSdrModel.FrequencyRange.Max);
        var selected = Selected?.Station.Id;
        Rows = KiwiStationList.Rows(_directory.Stations, filter, home, _sort, _descending);
        _filling = true;
        List.ItemsSource = Rows;
        List.SelectedItem = selected is null ? null : Rows.FirstOrDefault(r => r.Station.Id == selected);
        _filling = false;
        foreach (var (column, button) in _headings)
        {
            button.Content = (string)button.Tag! + (column == _sort ? _descending ? " ▼" : " ▲" : "");
        }

        var (failed, loading, none) = (_directory.State == KiwiSdrDirectory.LoadState.Failed, _directory.State == KiwiSdrDirectory.LoadState.Loading, _directory.Stations.Count == 0);
        _empty.IsVisible = Rows.Count == 0 && (none || !_settings.ShowsSdrStationsOnMap);
        EmptyTitle.Text = Loc.S(!none ? "webSdrStationsWindow.noResults" : failed ? "webSdrStationsWindow.stationListUnavailable" : "webSdrStationsWindow.loadingKiwiSDRList");
        EmptyHint.Text = !none ? Loc.S("webSdrStationsWindow.checkTheSpellingOr") : failed ? _directory.FailureMessage : "";
        Summary.Text = KiwiStationList.Summary(Rows.Count, _directory.Stations.Count, _directory.FetchedAt, _settings.ShowsSdrStationsOnMap);
        Failure.Text = failed && !none ? _directory.FailureMessage : "";
        Failure.IsVisible = Failure.Text is { Length: > 0 };
        RefreshList.IsEnabled = !loading;
        ShowOnMap();
        ShowSelection();
    }

    private bool IsFavorite(KiwiSdrStation station) => _favorites.Contains(station.HostPort);

    private void ShowSelection()
    {
        Use.IsEnabled = Selected is not null;
        if (Map is not null)
        {
            Map.Selected = Selected?.Station.Id;
            ShowCard();
        }
    }

    private void Choose()
    {
        if (Selected is { } row)
        {
            Chosen?.Invoke(row.Station);
            Close();
        }
    }

    // The map

    private string FitKey => $"{Search.Text?.Trim()}|{Covers.IsChecked}|{HideFull.IsChecked}|{FavoritesOnly.IsChecked}|{_directory.Stations.Count == 0}";

    private void BuildMap()
    {
        Map = new MapView(_tiles) { Groups = true };
        AutomationProperties.SetName(Map, Title);
        _cardText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        CardStar = new Button();
        CardStar.Click += (_, _) => Toggle(Selected);
        var use = new Button { Content = Use.Content };
        use.Click += (_, _) => Choose();
        // Its buttons too are on white in every theme.
        Card = MapParts.Plate(new ThemeVariantScope
        {
            RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light,
            Child = new StackPanel { Spacing = 8, Children = { _cardText, new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Children = { CardStar, use } } } },
        }, HorizontalAlignment.Right, VerticalAlignment.Top);
        Card.MaxWidth = 320;
        _mapProblem = new TextBlock { Foreground = Brushes.OrangeRed, Text = Loc.S("desktopAprs.noMapPictures"), IsVisible = false, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center };
        _mapPanel.Children.AddRange([Map, MapParts.ZoomButtons(Map), MapParts.Credit(), Card, _mapProblem]);
        Map.TilesChanged += () => _mapProblem.IsVisible = Map.HasNoTiles;
        Map.SelectionChanged += () =>
        {
            if (!_filling && Map.Selected != Selected?.Station.Id)
            {
                List.SelectedItem = Rows.FirstOrDefault(r => r.Station.Id == Map.Selected);
            }
        };
    }

    private void ShowOnMap()
    {
        if (Map is null || !_settings.ShowsSdrStationsOnMap)
        {
            return;
        }
        Map.Home = Home;
        _filling = true;   // one that is gone isn't picked any more
        Map.Show([.. Rows.Where(r => r.Station is { Latitude: not null, Longitude: not null }).Select(r => new MapMarker(r.Station.Id, r.Station.Latitude!.Value, r.Station.Longitude!.Value, false,
            r.Station.Name.Length > 30 ? r.Station.Name[..29].TrimEnd() + "…" : r.Station.Name,
            r.Station.IsFull ? Full : r.Station.UsersMax > 0 ? Free : Uncounted, IsFavorite(r.Station)))]);
        _filling = false;
        if (FitKey != _fitted)
        {
            _fit.Stop();
            if (_fitted is null)
            {
                _fitted = FitKey;
                Map.Fit();
            }
            else
            {
                _fit.Start();   // once typing pauses
            }
        }
    }

    private void ShowCard()
    {
        Card!.IsVisible = Selected is not null;
        if (Selected is { } row)
        {
            var station = row.Station;
            _cardText!.Text = string.Join('\n', new[]
            {
                station.Name, station.Location,
                string.Join(" · ", new[] { row.DistanceKm is null ? "" : row.Distance, $"{Loc.S("webSdrStationsWindow.users")} {row.Users}", station.Snr is null ? "" : $"SNR {row.Snr}", station.BandsDescription }.Where(p => p.Length > 0)),
                station.Antenna,
            }.Where(line => line.Length > 0));
            CardStar!.Content = Loc.S(IsFavorite(station) ? "common.removeFromFavorites" : "common.addToFavorites");
        }
    }

    private void Toggle(KiwiStationRow? row)
    {
        if (row is not null)
        {
            _favorites.Toggle(row.Station);
        }
    }

    internal sealed class StationLine : Grid
    {
        internal Button Star { get; }

        public StationLine(KiwiStationRow row, SdrStationsWindow window)
        {
            ColumnDefinitions = new ColumnDefinitions(Columns);
            ColumnSpacing = 10;
            var station = row.Station;
            var starred = window.IsFavorite(station);
            Star = StarButton(starred);
            Star.Click += (_, e) =>
            {
                e.Handled = true;
                window.Toggle(row);
            };
            Children.Add(Star);
            Cell(1, station.Name, tip: true);
            Cell(2, station.Location, tip: true);
            Cell(3, row.Distance);
            var users = Cell(4, row.Users);
            if (station.IsFull)
            {
                users.Foreground = Brushes.OrangeRed;
            }
            Cell(5, row.Snr);
            Cell(6, station.BandsDescription, tip: true);
            Cell(7, station.Antenna, tip: true);
        }

        private TextBlock Cell(int column, string text, bool tip = false)
        {
            var cell = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            if (tip && text.Length > 0)
            {
                ToolTip.SetTip(cell, text);
            }
            SetColumn(cell, column);
            Children.Add(cell);
            return cell;
        }
    }

    internal static Button StarButton(bool starred)
    {
        var button = new Button { Padding = new Thickness(4, 0), Background = Brushes.Transparent, FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
        ShowStar(button, starred);
        return button;
    }

    internal static void ShowStar(Button button, bool starred)
    {
        button.Content = starred ? "★" : "☆";
        button.Foreground = starred ? Gold : Brushes.Gray;
        var name = Loc.S(starred ? "common.removeFromFavorites" : "common.addToFavorites");
        ToolTip.SetTip(button, name);
        AutomationProperties.SetName(button, name);
    }
}
