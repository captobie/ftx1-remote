using Avalonia.Controls;
using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1Remote.Desktop;

/// APRS: decoded in the background once Settings → APRS says so, whatever is open; its
/// lists, its map, and beacons and messages.
public partial class MainWindow
{
    private AprsStore _aprsStore = null!;
    private AprsReceiver _aprs = null!;
    private AprsTransmitter _aprsTransmitter = null!;
    private AprsMessaging _aprsMessaging = null!;
    private readonly Dictionary<AprsListKind, AprsListWindow> _aprsLists = [];
    private AprsMapWindow? _aprsMap;
    private HubAprsTags _shownAprs;
    private bool _aprsWasSending;
    /// Someone pressed Beacon Now, and hasn't been told yet what became of it.
    private bool _tellsBeacon;
    private readonly DispatcherTimer _aprsTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    internal AprsStore AprsStore => _aprsStore;
    internal AprsReceiver Aprs => _aprs;
    internal AprsTransmitter AprsTransmitter => _aprsTransmitter;
    internal AprsMessaging AprsMessaging => _aprsMessaging;
    internal AprsMapWindow? AprsMap => _aprsMap;
    internal AprsListWindow? AprsList(AprsListKind kind) => _aprsLists.GetValueOrDefault(kind);
    /// The map's pictures; the tests bring their own.
    internal IMapTiles MapTiles { get; set; } = null!;

    private void InitAprs(string dataFolder)
    {
        var aprs = _settings.Aprs;
        AprsTransmitSettings.Config = new AprsConfig(_settings);
        MapTiles = new OsmTiles(DesktopFolders.Tiles);
        _aprsStore = new AprsStore(Path.Combine(dataFolder, "aprs-history.json"), () => aprs.MaxStations, () => aprs.MaxMessages);
        _aprs = new AprsReceiver(_session, _aprsStore, aprs.IsActive);
        var link = new AprsRigLink(_session, _aprs, () => (OpenTransmitAudio(), null), () => (aprs.FrequencyHz, aprs.ToleranceHz))
        {
            OthersTransmit = () => _cwSender.IsKeying || _digiSender.IsTransmitting || _freeDvSender.IsActive || _voice.IsActive,
        };
        _aprsTransmitter = new AprsTransmitter(link, AppLog.Write);
        _aprsMessaging = new AprsMessaging(_aprsStore, _aprsTransmitter, AppLog.Write);
        _aprs.HandleMessage = _aprsMessaging.Received;
        _aprs.StationHeard += ShowAprsTags;
        _session.HubListsChanged += () => _aprsStore.ShowHubs(_session.HubAprsList);
        _aprsTransmitter.Changed += () =>
        {
            if (_aprsTransmitter.IsTransmitting != _aprsWasSending)
            {
                _aprsWasSending = _aprsTransmitter.IsTransmitting;
                TellGuard();
                ShowTune();
            }
        };
        _aprsMessaging.Changed += () =>
        {
            if (_tellsBeacon)
            {
                Say(_aprsMessaging.BeaconStatus ?? "");
                _tellsBeacon = _aprsTransmitter.IsQueued(AprsPacketKind.Beacon);
            }
        };
        _aprsMessaging.SettingsChanged();
        _aprsTimer.Tick += (_, _) =>
        {
            _aprsMessaging.Tick();
            ShowAprsTags();   // a callsign goes after 5 s
        };
        _aprsTimer.Start();
        _mainBox.Aprs = _subBox.Aprs = () => _aprs.Tags;
    }

    private void ShowAprsTags()
    {
        if (_aprs.Tags is var tags && tags != _shownAprs)
        {
            _shownAprs = tags;
            _mainBox.Refresh();
            _subBox.Refresh();
        }
    }

    private MenuItem AprsMenu()
    {
        var menu = new MenuItem { Header = "APRS" };
        foreach (var (key, show) in new (string, Action)[]
        {
            ("mainWindow.stationsSLIST", () => ShowAprsList(AprsListKind.Stations)), ("mainWindow.messagesMLIST", () => ShowAprsList(AprsListKind.Messages)),
            ("mainWindow.map", ShowAprsMap), ("", () => { }), ("aprsTransmit.beaconNow", BeaconNow),
        })
        {
            if (key.Length == 0)
            {
                menu.Items.Add(new Separator());
                continue;
            }
            var item = new MenuItem { Header = Loc.S(key) };
            item.Click += (_, _) => show();
            menu.Items.Add(item);
        }
        return menu;
    }

    private void BeaconNow()
    {
        _tellsBeacon = true;
        _aprsMessaging.BeaconNow();
    }

    private void ShowAprsList(AprsListKind kind)
    {
        if (!_aprsLists.TryGetValue(kind, out var window))
        {
            window = _aprsLists[kind] = new AprsListWindow(kind, _aprsStore, _aprsMessaging, _aprsTransmitter, _settings.Aprs, () => _session.Hub is not null);
            window.SettingsRequested += ShowAprsSettings;
            window.Closed += (_, _) => _aprsLists.Remove(kind);
            window.Show(this);
        }
        window.Activate();
    }

    private void ShowAprsMap()
    {
        if (_aprsMap is null)
        {
            _aprsMap = new AprsMapWindow(_aprsStore, _settings.Aprs, MapTiles, () => _session.Hub is not null);
            _aprsMap.Closed += (_, _) => _aprsMap = null;
            _aprsMap.Show(this);
        }
        _aprsMap.Activate();
    }

    private void ShowAprsSettings()
    {
        ShowSettings();
        _settingsWindow!.ShowAprs();
    }

    private void AprsChanged()
    {
        _aprsStore.ApplyLimits();
        _aprsMessaging.SettingsChanged();
        ShowAprs();
    }

    private void ShowAprs()
    {
        ShowAprsTags();
        foreach (var window in _aprsLists.Values)
        {
            window.Refresh();
        }
        _aprsMap?.Refresh();
    }

    private async Task ClearAprsHistoryAsync()
    {
        var ask = new AskWindow(Loc.S("settings.clearHistory").TrimEnd('…'), AskWindow.Paragraph(Loc.S("desktopAprs.clearHistoryAsk")), Loc.S("desktopAprs.clear"), risky: true);
        if (await ask.ShowDialog<bool>(_settingsWindow!))
        {
            AppLog.Write("aprs-store: history cleared");
            _aprsStore.ClearHistory();
        }
    }

    private void StopAprs()
    {
        _aprsTimer.Stop();
        _aprsTransmitter.StopAll(Loc.S("digiLink.notConnected"));
        foreach (var window in _aprsLists.Values.ToList())
        {
            window.Close();
        }
        _aprsMap?.Close();
        _aprs.Dispose();
        MapTiles.Dispose();
    }
}
