using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The decoded stations that sent a position, on a map: the Windows app's AprsMapWindow,
/// drawn here instead of in a browser. It moves by itself only when it opens and when the
/// first stations come in.
public sealed class AprsMapWindow : Window
{
    private readonly AprsStore _store;
    private readonly AprsSettings _settings;
    private readonly Func<bool> _throughHub;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly StackPanel _empty = new() { Spacing = 6 };
    private readonly TextBlock _emptyTitle = new() { FontSize = 18, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly Border _emptyCard;
    private bool _fitted;

    internal MapView Map { get; }
    internal AprsSourceBar Source { get; } = new();
    internal TextBlock Count { get; } = new() { Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    internal Button FitAll { get; } = new() { Content = Loc.S("aprsMapWindow.fitAll") };
    internal Border Card { get; }
    internal TextBlock CardText { get; } = new() { TextWrapping = TextWrapping.Wrap };
    internal TextBlock EmptyHint { get; } = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    internal TextBlock Problem { get; } = new() { Foreground = Brushes.OrangeRed, Text = Loc.S("desktopAprs.noMapPictures"), IsVisible = false, TextWrapping = TextWrapping.Wrap };

    public AprsMapWindow(AprsStore store, AprsSettings settings, IMapTiles tiles, Func<bool> throughHub)
    {
        (_store, _settings, _throughHub) = (store, settings, throughHub);
        Title = Loc.S("aprsMapWindow.aPRSMap");
        (Width, Height, MinWidth, MinHeight) = (900, 620, 520, 340);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormPanel.FitScreen(this);
        Map = new MapView(tiles);
        AutomationProperties.SetName(Map, Title);
        ToolTip.SetTip(FitAll, Loc.S("aprsMapWindow.zoomToShowEvery"));

        Card = Plate(CardText, HorizontalAlignment.Right, VerticalAlignment.Top);
        Card.MaxWidth = 280;
        _empty.Children.AddRange([_emptyTitle, EmptyHint]);
        _emptyCard = Plate(_empty, HorizontalAlignment.Center, VerticalAlignment.Center);
        _emptyCard.MaxWidth = 420;
        _emptyCard.IsHitTestVisible = false;
        var zoom = new StackPanel
        {
            Spacing = 4, Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Children = { ZoomButton("+", 1, "desktopAprs.zoomIn"), ZoomButton("−", -1, "desktopAprs.zoomOut") },
        };
        // OpenStreetMap's licence asks for this in sight.
        var credit = new HyperlinkButton
        {
            Content = "© OpenStreetMap contributors", NavigateUri = new Uri("https://www.openstreetmap.org/copyright"), FontSize = 11, Padding = new Thickness(4, 1),
        };
        var creditPlate = new Border
        {
            Background = new SolidColorBrush(Colors.White, 0.85), Child = credit, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
        };

        var toolbar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12, Children = { Source, Count, FitAll } };
        Grid.SetColumn(Count, 1);
        Grid.SetColumn(FitAll, 2);
        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*"), RowSpacing = 8, Margin = new Thickness(12),
            Children = { toolbar, Problem, new Panel { ClipToBounds = true, Children = { Map, zoom, creditPlate, _emptyCard, Card } } },
        };
        Grid.SetRow(Problem, 1);
        Grid.SetRow(root.Children[2], 2);
        Content = root;

        FitAll.Click += (_, _) => Map.Fit();
        Source.Changed += Refresh;
        Map.SelectionChanged += ShowCard;
        Map.TilesChanged += ShowProblem;
        _store.Changed += Refresh;
        _timer.Tick += (_, _) =>
        {
            ShowCard();
            Map.Retry();
        };
        _timer.Start();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _store.Changed -= Refresh;
            Map.Stop();
        };
        Refresh();
    }

    public void Refresh()
    {
        var all = _store.Stations.Where(s => s is { Latitude: not null, Longitude: not null }).ToList();
        var shown = all.Where(s => Source.Shows(s.Source)).OrderByDescending(s => s.LastHeardAt).ToList();
        Map.Show([.. shown.Select(s => new MapMarker(s.Callsign, s.Latitude!.Value, s.Longitude!.Value, s.Source == AprsSource.Sub))]);
        if (!_fitted && shown.Count > 0)
        {
            _fitted = true;
            Map.Fit();
        }
        Count.Text = shown.Count == all.Count
            ? Loc.P("aprsMapWindow.stationsWithAPosition", all.Count) : Loc.F("aprsMapWindow.xOfXStations", shown.Count, all.Count);
        FitAll.IsEnabled = shown.Count > 0;
        _emptyCard.IsVisible = shown.Count == 0;
        _emptyTitle.Text = Loc.S(all.Count > 0 ? "aprsMapWindow.nothingFromThisReceiver" : "aprsMapWindow.noPositionsHeard");
        EmptyHint.Text = _throughHub() && all.Count == 0 ? Loc.S("hubClient.aprsFromHub")
            : !_throughHub() && !_settings.Decodes ? Loc.S("common.aPRSDecodingIsOff")
            : all.Count > 0 ? Loc.S("aprsMapWindow.noPositionReportsFrom")
            : Loc.F("aprsMapWindow.decodedAPRSPositionReports", _settings.FrequencyHz / 1_000_000.0);
        ShowCard();
    }

    private void ShowCard()
    {
        var station = Map.Selected is { } name ? _store.Stations.FirstOrDefault(s => s.Callsign == name) : null;
        Card.IsVisible = station is not null;
        if (station is not null)
        {
            var symbol = station.SymbolTable + station.SymbolCode;
            CardText.Text = string.Join('\n', new[]
            {
                station.Callsign,
                AprsTexts.Position(station) + (symbol.Length > 0 ? $"  ·  {Loc.S("aprsListWindow.symbol")} {symbol}" : ""),
                $"{AprsTexts.Source(station.Source)}  ·  {AprsTexts.Ago(DateTimeOffset.Now, station.LastHeardAt)}",
                station.Comment,
            }.Where(line => !string.IsNullOrEmpty(line)));
        }
    }

    private void ShowProblem() => Problem.IsVisible = Map.HasNoTiles;

    private Button ZoomButton(string sign, int step, string key)
    {
        var button = new Button
        {
            Content = sign, Width = 36, Height = 36, FontSize = 18, Padding = default, Foreground = Brushes.Black, Background = new SolidColorBrush(Colors.White, 0.9),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(button, Loc.S(key));
        AutomationProperties.SetName(button, Loc.S(key));
        button.Click += (_, _) => Map.ZoomBy(step);
        return button;
    }

    /// Black on white in every theme: the map is light too.
    private static Border Plate(Control content, HorizontalAlignment across, VerticalAlignment down)
    {
        var plate = new Border
        {
            Background = new SolidColorBrush(Colors.White, 0.94), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 8), Margin = new Thickness(8), Child = content, HorizontalAlignment = across, VerticalAlignment = down,
        };
        Avalonia.Controls.Documents.TextElement.SetForeground(plate, Brushes.Black);
        return plate;
    }
}
