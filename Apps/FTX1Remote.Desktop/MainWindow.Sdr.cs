using System.Net.Http.Headers;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The SDR window: the operator's own KiwiSDR or RTL-SDR, following the radio and tuning it. It is
/// reached from this computer, also when the radio is a hub's.
public partial class MainWindow
{
    private LocalSdrModel _sdr = null!;
    private SdrWindow? _sdrWindow;
    /// Which station and how: this app's view over _sdr, or a web page.
    private WebSdrFollowModel _sdrStation = null!;
    /// What it receives, for the windows of the Modes menu.
    private readonly LocalSdrAudioSource _sdrSource = new();

    private SdrFavorites _sdrFavorites = null!;
    /// The public KiwiSDRs; the tests bring their own.
    internal KiwiSdrDirectory KiwiDirectory { get; set; } = null!;

    /// The web pages; the tests bring their own.
    internal SdrPages SdrPages { get; set; } = new();

    internal LocalSdrModel Sdr => _sdr;
    internal SdrWindow? SdrWindow => _sdrWindow;
    internal WebSdrFollowModel SdrStation => _sdrStation;

    private void InitSdr()
    {
        KiwiDirectory = new KiwiSdrDirectory(DesktopFolders.Cache, new ProductInfoHeaderValue("FTX1Remote-Linux", typeof(MainWindow).Assembly.GetName().Version?.ToString(3)),
            () => _settings.SdrDirectoryETag, etag =>
            {
                _settings.SdrDirectoryETag = etag;
                _settings.Save();
            });
        _sdrFavorites = new SdrFavorites(_settings.SdrFavorites, _settings.SdrPicked, saved =>
        {
            _settings.SdrFavorites = saved;
            _settings.Save();
        }, picked =>
        {
            _settings.SdrPicked = picked;
            _settings.Save();
        });
        _sdr = MakeSdr("sdr");
        _sdrStation = new WebSdrFollowModel(new WebSdrRigLink
        {
            Current = SdrSnapshot,
            Tune = (hz, mode) => _ = TuneFromSdrAsync(FilterSide.Main, hz, mode),
            SetAudioActive = active => _audio.SetSdrHeard("sdr page", active, sub: false),
        }, new SdrPageSettings(_settings), _sdrFavorites, _sdr, startsSound: true);
        _session.Changed += _ =>
        {
            _sdr.OnRigState();
            _integrated?.Model.Sdr.OnRigState();
            if (_sdrWindow is not null)
            {
                _sdrStation.OnRigState(SdrSnapshot());
            }
        };
        SdrButton.Click += (_, _) =>
        {
            if (_sdrWindow is null)
            {
                _sdrStation.HasPages = SdrPages.Available;
                _sdrStation.OnRigState(SdrSnapshot());
                _sdrWindow = new SdrWindow(_sdr, _sdrStation, SdrPages, _settings, _audio, _sdrFavorites, KiwiDirectory, () => MapTiles,
                    () => _session.IsConnected && _session.State.FrequencyHz is > 0 and var hz ? hz : null);
                _sdrWindow.Panel.RecordingsRequested += ShowRecordings;
                _sdrWindow.Panel.PauseChanged += PauseChanged;
                _sdrWindow.SettingsRequested += ShowSdrSettings;
                _sdrWindow.Closed += (_, _) =>
                {
                    _sdrWindow = null;
                    _sdrStation.Disconnect();
                    _sdr.Disconnect();   // gives its channel back
                };
                _sdrWindow.Show(this);
            }
            _sdrWindow.Activate();
        };
    }

    /// The SDR's settings changed in the settings window.
    private void SdrChanged()
    {
        _sdr.ReloadSettings();
        _sdrWindow?.Refresh();
        IntegratedSettingsChanged();
    }

    private void ClusterChanged()
    {
        _sdrWindow?.ClusterChanged();
        _integrated?.Panel.ClusterChanged();
    }

    /// Pause waterfall on TX: every window with a waterfall has it.
    private void PauseChanged()
    {
        _settingsWindow?.ShowPause();
        _sdrWindow?.Panel.Refresh();
        _integrated?.Panel.Refresh();
    }

    private void ShowSdrSettings()
    {
        ShowSettings();
        _settingsWindow!.ShowSdr();
    }

    /// One window's receiver. Connecting one ends the other's session.
    private LocalSdrModel MakeSdr(string name, bool lockedRigLink = false)
    {
        var sdr = new LocalSdrModel(new LocalSdrRigLink
        {
            Current = SdrSnapshot,
            Connected = () => _session.IsConnected,
            Tune = (side, hz, mode) => _ = TuneFromSdrAsync(side, hz, mode),
            SetAudioActive = (active, side) => _audio.SetSdrHeard(name, active, side == FilterSide.Sub),
            RigFilter = side => _session.IsConnected ? KiwiPassband.FromRigFilter(_session.State, side) : null,
            Source = _sdrSource,
        }, new LocalSdrOptions
        {
            Settings = _settings.Sdr,
            // A turn of the wheel or a pull at a slider asks for many.
            Save = SaveSoon,
            StartPlayer = _audio.StartSdr,
            ReadPassword = _settings.KiwiPassword.Read,
            Callsign = () => _settings.Callsign,
            PausesWaterfallOnTransmit = () => _settings.PausesWaterfallOnTransmit,
        }, lockedRigLink);
        string? recording = null;
        sdr.Changed += () =>
        {
            if (recording != sdr.RecordingPath)
            {
                recording = sdr.RecordingPath;
                _recordings?.Reload();   // one being written can't be played or deleted
            }
            if (_freeDv.Channel == CwAudioChannel.WebSdr)
            {
                ReportFrequency();
            }
        };
        return sdr;
    }

    private RigSnapshot SdrSnapshot()
    {
        var state = _session.State;
        return _session.IsConnected
            ? new RigSnapshot(state.FrequencyHz, state.MainIsC4fm == true ? null : state.Mode, _session.PttHeld || state.Ptt, state.InMemoryMode,
                SubFrequencyHz: state.SecondaryFrequencyHz ?? 0,
                SubMode: state.SubIsC4fm == true ? null : state.SubMode,
                SubInMemoryMode: state.SubVfoMemoryRaw == 11,
                SingleReceive: _session.SingleReceive, SplitEnabled: _session.SplitOn, TransmitsCw: _session.TransmitsCw)
            : default;
    }

    private async Task TuneFromSdrAsync(FilterSide side, long? hz, RigMode? mode)
    {
        var sub = side == FilterSide.Sub;
        if (hz is { } frequency)
        {
            await (sub ? _session.SetSubFrequencyAsync(frequency) : _session.SetMainFrequencyAsync(frequency));
        }
        if (mode is { } chosen)
        {
            await (sub ? _session.SetSubModeAsync(chosen, false) : _session.SetMainModeAsync(chosen));
        }
    }

    private void StopSdr()
    {
        _sdrWindow?.Close();
        _integrated?.Close();
    }
}
