using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The SDR window: the operator's own KiwiSDR, following the radio and tuning it. It is
/// reached from this computer, also when the radio is a hub's.
public partial class MainWindow
{
    private LocalSdrModel _sdr = null!;
    private SdrWindow? _sdrWindow;

    internal LocalSdrModel Sdr => _sdr;
    internal SdrWindow? SdrWindow => _sdrWindow;

    private void InitSdr()
    {
        _sdr = new LocalSdrModel(new LocalSdrRigLink
        {
            Current = SdrSnapshot,
            Connected = () => _session.IsConnected,
            Tune = (side, hz, mode) => _ = TuneFromSdrAsync(side, hz, mode),
            SetAudioActive = (active, side) => _audio.SetSdrHeard(active, side == FilterSide.Sub),
            RigFilter = side => _session.IsConnected ? KiwiPassband.FromRigFilter(_session.State, side) : null,
            Source = new LocalSdrAudioSource(),
        }, new LocalSdrOptions
        {
            Settings = _settings.Sdr,
            // A turn of the wheel or a pull at a slider asks for many.
            Save = SaveSoon,
            StartPlayer = _audio.StartSdr,
            ReadPassword = _settings.KiwiPassword.Read,
            Callsign = () => _settings.Callsign,
            PausesWaterfallOnTransmit = () => _settings.PausesWaterfallOnTransmit,
        });
        _session.Changed += _ => _sdr.OnRigState();
        SdrButton.Click += (_, _) =>
        {
            if (_sdrWindow is null)
            {
                _sdrWindow = new SdrWindow(_sdr, _settings.Sdr, _audio);
                _sdrWindow.SettingsRequested += () =>
                {
                    ShowSettings();
                    _settingsWindow!.ShowSdr();
                };
                _sdrWindow.Closed += (_, _) =>
                {
                    _sdrWindow = null;
                    _sdr.Disconnect();   // gives its channel back
                };
                _sdrWindow.Show(this);
            }
            _sdrWindow.Activate();
        };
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

    private void StopSdr() => _sdrWindow?.Close();
}
