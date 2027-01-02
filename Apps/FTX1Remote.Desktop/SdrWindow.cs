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
    private static readonly int[] Steps = [100, 1_000, 5_000];
    private static readonly FontFamily Mono = new("DejaVu Sans Mono, Liberation Mono, monospace");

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
    internal CheckBox PageFollowsRig { get; } = Box("webSdrWindow.followRig", "webSdrWindow.retuneTheWebSDRWhen");
    internal CheckBox PageTunesRig { get; } = Box("webSdrWindow.tuneRig", "webSdrWindow.tuneTheRigsMain");
    internal CheckBox PageMutesOnTransmit { get; } = Box("webSdrWindow.muteOnTX", "webSdrWindow.muteTheWebSDRWhile");
    internal ToggleButton PageMute { get; } = new() { Content = Loc.S("webSdrWindow.mute") };
    internal SdrView View { get; }
    internal KiwiWaterfall Waterfall => View.Waterfall;
    internal Button ZoomOut { get; } = Small("−", Loc.S("localSdr.zoomOut"));
    internal Button ZoomIn { get; } = Small("+", Loc.S("localSdr.zoomIn"));
    internal SdrDisplayPanel Display { get; }
    internal TextBlock Span { get; } = Reading();
    internal TextBlock Passband { get; } = Reading();
    internal Button ResetPassband { get; } = new() { Content = Loc.S("localSdr.passband.reset") };
    internal ToggleButton Mute { get; } = new() { Content = Loc.S("localSdr.mute") };
    internal Slider Volume { get; } = new() { Maximum = 1, SmallChange = 0.01, LargeChange = 0.05, Width = 130, Margin = new(0, -7), VerticalAlignment = VerticalAlignment.Center };
    internal SMeter Meter { get; } = new("SDR") { Width = 170, VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock SUnits { get; } = new() { FontFamily = Mono, FontSize = 18, FontWeight = FontWeight.Bold };
    internal TextBlock Dbm { get; } = new() { FontFamily = Mono };
    private readonly TextBlock _overload = new() { Foreground = Brushes.OrangeRed, FontSize = 12 };
    internal FrequencyDisplay Frequency { get; } = new(28) { VerticalAlignment = VerticalAlignment.Center };
    internal TextBox KHz { get; } = new() { Width = 120, VerticalAlignment = VerticalAlignment.Center };
    internal Dictionary<KiwiSdrMode, ToggleButton> Modes { get; } = [];
    internal CheckBox FollowRig { get; } = Box("localSdr.followRig", "localSdr.followRigHelp");
    internal CheckBox FollowWidth { get; } = Box("localSdr.followRigWidth", "localSdr.followRigWidthHelp");
    internal CheckBox TuneRig { get; } = Box("localSdr.tuneRig", "localSdr.tuneRigHelp");
    internal CheckBox MuteOnTransmit { get; } = Box("localSdr.muteOnTx", "localSdr.muteOnTxHelp");
    internal ComboBox FollowSide { get; } = new() { ItemsSource = new[] { Loc.S("localSdr.followSide.auto"), "MAIN", "SUB" }, VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock FollowedSide { get; } = new() { VerticalAlignment = VerticalAlignment.Center };
    internal CheckBox PauseWaterfall { get; } = Box("localSdr.pauseWaterfallOnTx", "localSdr.pauseWaterfallOnTxHelp");
    internal Button ReceiverButton { get; } = new() { Content = Loc.S("localSdr.receiver") };
    internal SdrReceiverPanel ReceiverPanel { get; }
    internal Button Record { get; } = new() { MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
    internal Button ShowRecordings { get; } = new() { Content = Loc.S("common.recordings") };
    internal CheckBox DxLabels { get; } = Box("localSdr.dxLabels.toggle", "localSdr.dxLabels.toggleHelp");
    internal CheckBox ShowsSpots { get; } = Box("localSdr.spots.toggle", "localSdr.spots.toggleHelp");
    internal TextBlock SpotsText { get; } = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    internal DxSpotStore Spots { get; }
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private int _ticks;
    private readonly Grid _root;
    private readonly ScrollViewer _lower;
    internal TextBlock Note { get; } = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };

    public event Action? SettingsRequested;
    public event Action? RecordingsRequested;
    /// Pause waterfall on TX, which is in the settings too.
    public event Action? PauseChanged;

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
        Spots = new DxSpotStore(() => _settings.DxClusterHost, () => _app.Callsign, work => Dispatcher.UIThread.Post(work), log: AppLog.Write);
        View = new SdrView(model, _settings, _app.Save, Spots, Placeholder, () => KiwiBandBarLayout.ShowsTechnician(_app.License));
        View.Pictures.MinHeight = MinPictures;
        Display = new SdrDisplayPanel(_settings);
        ReceiverPanel = new SdrReceiverPanel(model);

        // The address is a public one's, mostly long.
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,1.2*,Auto,Auto,2*,Auto"), ColumnSpacing = 8 };
        foreach (var (column, control) in new Control[] { Connect, FavoritesButton, Stations, Host, Star, ViewChoice, Status, OpenSettings }.Index())
        {
            Add(top, column, control);
        }

        var view = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        view.Children.Add(Line(ZoomOut, ZoomIn, Display, Span, Passband, ResetPassband));
        Add(view, 1, new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top,
            Children = { new TextBlock { Text = "VOL", FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, Volume, Mute },
        });

        // Light digits on black, as in the main window's boxes.
        var digits = new Border { Background = Brushes.Black, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 0), Child = Frequency };
        var tuning = Line(digits, KHz);
        foreach (var step in Steps)
        {
            var text = step >= 1000 ? $"{step / 1000} kHz" : $"{step} Hz";
            var (down, up) = (Small("−", "−" + text), Small("+", "+" + text));
            down.Click += (_, _) => _model.Step(-step);
            up.Click += (_, _) => _model.Step(step);
            tuning.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 4,
                Children = { down, new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, up },
            });
        }
        var modes = new WrapPanel { ItemSpacing = 4, LineSpacing = 4 };
        foreach (var mode in KiwiSdrModeExtensions.Modes(wideFm: true))
        {
            var button = Modes[mode] = new ToggleButton { Content = mode.Label(), MinWidth = 56, HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Click += (_, _) =>
            {
                _model.SelectMode(mode);
                Refresh();   // the pressed one stays down
            };
            modes.Children.Add(button);
        }
        var radio = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = 12 };
        radio.Children.Add(Meter);
        Add(radio, 1, new StackPanel { Width = 84, VerticalAlignment = VerticalAlignment.Center, Children = { SUnits, Dbm, _overload } });
        Add(radio, 2, new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { tuning, modes } });
        _overload.TextWrapping = TextWrapping.Wrap;

        ToolTip.SetTip(FollowSide, Loc.S("localSdr.followSideHelp"));
        AutomationProperties.SetName(FollowSide, Loc.S("localSdr.followSide"));
        var lower = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                view, radio, Line(ReceiverButton, Record, ShowRecordings, DxLabels, ShowsSpots, SpotsText),
                Line(FollowRig, FollowSide, FollowedSide, FollowWidth, TuneRig, MuteOnTransmit, PauseWaterfall),
            },
        };
        // In a low window the waterfall keeps some height and the rest scrolls.
        _lower = new ScrollViewer { Content = lower, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, AllowAutoHide = false };
        _root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"), RowSpacing = 8, Margin = new Thickness(12) };
        _pageLine = Line(PageMute, PageFollowsRig, PageTunesRig, PageMutesOnTransmit);
        _pageArea.Children.Add(PageHint);
        Grid.SetRow(_pageArea, 1);
        Grid.SetRow(_pageLine, 2);
        _root.Children.AddRange([_pageArea, _pageLine]);
        foreach (var (row, control) in new Control[] { top, View, _lower, Note }.Index())
        {
            Grid.SetRow(control, row);
            _root.Children.Add(control);
        }
        Content = _root;
        _root.LayoutUpdated += (_, _) => ArrangeLower();
        Wire();
        Refresh();
        ShowMeter();

        _station.Changed += Refresh;
        _model.Changed += Refresh;
        _model.MeterChanged += ShowMeter;
        _audio.Changed += ShowNote;
        Spots.Changed += ShowSpots;
        _favorites.Changed += Refresh;
        _directory.Changed += FillIn;
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Closed += (_, _) =>
        {
            _station.Changed -= Refresh;
            _model.Changed -= Refresh;
            _station.Bridge.Script = null;
            _model.MeterChanged -= ShowMeter;
            _audio.Changed -= ShowNote;
            _favorites.Changed -= Refresh;
            _directory.Changed -= FillIn;
            _timer.Stop();
            Spots.Dispose();
        };
    }

    private const double MinPictures = 100;

    private void ArrangeLower()
    {
        var others = _root.Children.Where(c => c != _lower && c != View && c != _pageArea && c.IsVisible).Sum(c => c.DesiredSize.Height + _root.RowSpacing);
        var room = Math.Max(60, ClientSize.Height - others - _root.RowSpacing - _root.Margin.Top * 2 - View.StripsHeight - MinPictures);
        if (Math.Abs(_lower.MaxHeight - room) > 1)
        {
            _lower.MaxHeight = room;
        }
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
        Display.Changed += () =>
        {
            _app.Save();
            View.ShowPictures();
        };
        ReceiverButton.Flyout = new Flyout
        {
            Placement = PlacementMode.Top,
            Content = new ScrollViewer { MaxHeight = 380, Content = ReceiverPanel, Padding = new Thickness(0, 0, 14, 0) },
        };
        Record.Click += (_, _) => _model.ToggleRecording();
        ShowRecordings.Click += (_, _) => RecordingsRequested?.Invoke();
        DxLabels.IsCheckedChanged += (_, _) => ByHand(() =>
        {
            _model.DxLabels.SetEnabled(DxLabels.IsChecked == true);
            View.Refresh();
        });
        ShowsSpots.IsCheckedChanged += (_, _) => Spots.SetEnabled(ShowsSpots.IsChecked == true);
        PauseWaterfall.IsCheckedChanged += (_, _) => ByHand(() =>
        {
            _app.PausesWaterfallOnTransmit = PauseWaterfall.IsChecked == true;
            _app.Save();
            PauseChanged?.Invoke();
        });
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
        ZoomOut.Click += (_, _) => _model.Zoom(-1);
        ZoomIn.Click += (_, _) => _model.Zoom(1);
        ToolTip.SetTip(Passband, Loc.S("localSdr.passband.readoutHelp"));
        ToolTip.SetTip(ResetPassband, Loc.S("localSdr.passband.resetHelp"));
        ResetPassband.Click += (_, _) => _model.ResetPassband();
        AutomationProperties.SetName(Volume, Loc.S("localSdr.volume"));
        Volume.ValueChanged += (_, e) => ByHand(() => _model.Volume = e.NewValue);
        Mute.Click += (_, _) => _model.ToggleMuted();

        Frequency.Stepped += hz => _model.Step((int)hz);
        Frequency.Clicked += () =>
        {
            KHz.Focus();
            KHz.SelectAll();
        };
        ToolTip.SetTip(KHz, Loc.S("localSdr.frequencyHelp"));
        AutomationProperties.SetName(KHz, "kHz");
        KHz.InnerRightContent = new TextBlock { Text = "kHz", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        KHz.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
            {
                return;
            }
            e.Handled = true;
            if (SdrTexts.ParseKHz(KHz.Text) is { } hz)
            {
                _model.SetFrequency(hz);
            }
            KHz.Text = SdrTexts.KHz(_model.FrequencyHz);
            KHz.SelectAll();
        };
        // What was typed without Enter isn't taken.
        KHz.LostFocus += (_, _) => KHz.Text = SdrTexts.KHz(_model.FrequencyHz);

        FollowRig.IsCheckedChanged += (_, _) => ByHand(() => _model.FollowRig = FollowRig.IsChecked == true);
        FollowWidth.IsCheckedChanged += (_, _) => ByHand(() => _model.SetFollowRigWidth(FollowWidth.IsChecked == true));
        TuneRig.IsCheckedChanged += (_, _) => ByHand(() => _model.TuneRig = TuneRig.IsChecked == true);
        MuteOnTransmit.IsCheckedChanged += (_, _) => ByHand(() => _model.MuteOnTransmit = MuteOnTransmit.IsChecked == true);
        FollowSide.SelectionChanged += (_, _) => ByHand(() => _model.FollowSide = (SdrFollowSide)Math.Max(0, FollowSide.SelectedIndex));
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
        (View.IsVisible, _lower.IsVisible, _pageArea.IsVisible, _pageLine.IsVisible) = (!page, !page, page, page);
        PageMute.IsChecked = _station.IsMuted;
        ToolTip.SetTip(PageMute, Loc.S(_station.IsMuted ? "webSdrWindow.unmuteTheWebSDRMutes" : "webSdrWindow.muteTheWebSDRAnd"));
        (PageFollowsRig.IsChecked, PageTunesRig.IsChecked, PageMutesOnTransmit.IsChecked) = (_station.FollowRig, _station.TuneRig, _station.MuteOnTransmit);
        PageHint.Text = !_station.HasPages ? Loc.F("desktopSdr.pagesNeed", SdrPages.Package)
            : Loc.S(_soundAtRadio is null ? "webSdrWindow.pickAStationOr" : "desktopSdr.pageSoundAtRadio");
        ApplyPage();

        (ZoomOut.IsEnabled, ZoomIn.IsEnabled) = (_model.CanZoomOut, _model.CanZoomIn);
        Span.Text = _model.View is { } view ? SdrTexts.Span(_model.Geometry.SpanHz(view.Zoom)) : "";
        Passband.Text = $"{_model.Passband.RangeText(_model.Mode)} · {_model.Passband.Width} Hz";
        ResetPassband.IsEnabled = !_model.IsPassbandDefault;
        Volume.Value = _model.Volume;
        Mute.IsChecked = _model.IsMuted;

        Frequency.Show(_model.FrequencyHz, canTune: true);
        if (!KHz.IsFocused)
        {
            KHz.Text = SdrTexts.KHz(_model.FrequencyHz);
        }
        foreach (var (mode, button) in Modes)
        {
            button.IsChecked = mode == _model.Mode;
            button.IsVisible = _model.AvailableModes.Contains(mode);
        }

        FollowRig.IsChecked = _model.FollowRig;
        FollowWidth.IsChecked = _model.FollowRigWidth;
        FollowWidth.IsEnabled = _model.FollowRig;
        TuneRig.IsChecked = _model.TuneRig;
        MuteOnTransmit.IsChecked = _model.MuteOnTransmit;
        FollowSide.SelectedIndex = (int)_model.FollowSide;
        FollowedSide.Text = _model is { FollowSide: SdrFollowSide.Auto, IsConnected: true, FollowedSide: { } side } ? "→ " + SideName(side) : "";
        PauseWaterfall.IsChecked = _app.PausesWaterfallOnTransmit;
        DxLabels.IsChecked = _model.DxLabels.Enabled;
        DxLabels.IsEnabled = !IsRtl;
        ReceiverPanel.Refresh(IsRtl);
        _updating = false;
        ShowRecord();
        ShowNote();
        View.Refresh();
        View.Redraw();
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
                _station.Disconnect();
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

    private void Tick()
    {
        StationsWindow?.ShowRadio();
        ShowRecord();
        if (!Spots.Enabled)
        {
            return;
        }
        Spots.Tick();
        // They fade.
        if (++_ticks % 60 == 0)
        {
            View.RefreshSpots();
        }
    }

    private void ShowRecord()
    {
        var ready = _model.State == LocalSdrModel.ConnectionState.Connected;
        Record.IsEnabled = ready || _model.IsRecording;
        if (_model.IsRecording)
        {
            var elapsed = _model.SegmentStartedAt is { } started ? DateTime.Now - started : TimeSpan.Zero;
            Record.Content = $"{Loc.S("common.stop")} {(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
            Record.Foreground = Brushes.OrangeRed;
        }
        else
        {
            Record.Content = Loc.S("localSdr.record");
            Record.ClearValue(ForegroundProperty);
        }
        ToolTip.SetTip(Record, Loc.S(_model.IsRecording ? "localSdr.stopRecordingHelp" : ready ? "localSdr.recordHelp" : "localSdr.recordNeedsConnection"));
    }

    private void ShowSpots()
    {
        SpotsText.Text = SdrTexts.Spots(Spots);
        ToolTip.SetTip(SpotsText, SpotsText.Text);
        SpotsText.Foreground = Spots.Status is DxSpotStore.State.NeedsCallsign or DxSpotStore.State.BadHost or DxSpotStore.State.Failed
            ? Brushes.OrangeRed : Brushes.Gray;
    }

    /// The cluster's address or the callsign changed.
    internal void ClusterChanged()
    {
        if (Spots.Enabled)
        {
            Spots.SetEnabled(false);
            Spots.SetEnabled(true);
        }
    }

    private static string SideName(FilterSide side) => side == FilterSide.Main ? "MAIN" : "SUB";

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

    private string Placeholder() => _model.Waterfall switch
    {
        LocalSdrModel.WaterfallState.Failed => Loc.F("localSdr.waterfall.failed", Message(_model.WaterfallError)),
        LocalSdrModel.WaterfallState.Connecting or LocalSdrModel.WaterfallState.Running => Loc.S("localSdr.waterfall.waiting"),
        _ => Loc.S("localSdr.waterfall.idle"),
    };

    /// A tune the radio didn't get, no sound, or why the radio is quiet: the worst first.
    private void ShowNote()
    {
        if (ShowsPage)
        {
            // It plays by itself on the computer's default output, not through this app.
            Note.Text = _station is { IsConnected: true, IsMuted: false } && _audio.IsRunning ? Loc.F("desktopSdr.radioQuiet", "MAIN") : "";
            Note.Foreground = Brushes.Gray;
            return;
        }
        var connected = _model.State == LocalSdrModel.ConnectionState.Connected;
        var problem = _model.RigLinkNote
            ?? (connected && _audio.OutputProblem is { } output ? NoOutput(output) : null);
        var quiet = connected && !_model.IsMuted && _audio.IsRunning
            ? Loc.F("desktopSdr.radioQuiet", SideName(_model.FollowedSide ?? FilterSide.Main)) : null;
        Note.Text = problem ?? string.Join(" · ", new[] { _model.RecordingNote, quiet }.OfType<string>());
        Note.Foreground = problem is null ? Brushes.Gray : Brushes.OrangeRed;
    }

    /// Written to follow other words.
    private static string NoOutput(string why)
    {
        var text = Loc.F("mainWindow.noAudioOutputX", why).TrimStart(' ', '·');
        return char.ToUpper(text[0], CultureInfo.CurrentUICulture) + text[1..];
    }

    private void ShowMeter()
    {
        var dbm = _model.MeterDbm;
        // The face counts from S9, −73 dBm.
        Meter.Update(dbm + 73, new MeterReadings(null, null, null), false);
        SUnits.Text = dbm is { } level ? SdrTexts.SUnits(level) : "S–";
        Dbm.Text = dbm is { } strength ? $"{strength:0} dBm" : "— dBm";
        _overload.Text = _model.MeterOverload ? Loc.S("localSdr.adcOverload") : "";
    }

    // Parts

    private static void Add(Grid grid, int column, Control control)
    {
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }

    private static WrapPanel Line(params Control[] controls)
    {
        var line = new WrapPanel { ItemSpacing = 10, LineSpacing = 4 };
        line.Children.AddRange(controls);
        return line;
    }

    private static TextBlock Reading() => new() { FontFamily = Mono, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };

    private static Button Small(string text, string name)
    {
        var button = new Button { Content = text, Width = 34, HorizontalContentAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }

    private static CheckBox Box(string key, string help)
    {
        var box = new CheckBox { Content = Loc.S(key), MinWidth = 0 };
        ToolTip.SetTip(box, Loc.S(help));
        return box;
    }
}
