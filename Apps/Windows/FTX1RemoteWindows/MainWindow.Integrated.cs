using FTX1RemoteWindows.Controls;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Settings;
using Microsoft.UI.Xaml;

namespace FTX1RemoteWindows;

/// The Integrated View (Controls/IntegratedWindow.cs) and the WPSD Control
/// Panel (Controls/WpsdControlWindow.cs) — the Mac's Tools → Integrated View
/// and Tools → WPSD Control Panel. The Integrated View's button shows only
/// while Settings → Devices has a KiwiSDR or an RTL-SDR (that view's receiver).
public sealed partial class MainWindow : IIntegratedRigHost
{
    private IntegratedWindow? _integratedWindow;
    private WpsdControlWindow? _wpsdControlWindow;
    /// The Integrated View's SDR is audible: MAIN's playback is muted.
    private bool _integratedHoldsMain;
    /// The Integrated View's own key (button or space bar), so only it is released there.
    private bool _integratedKeying;

    /// The Integrated View's button: only with an SDR in Settings → Devices.
    /// An open window hears about changed addresses.
    private void UpdateIntegratedButton()
    {
        var hasReceiver = LocalSdrModel.HasOwnKiwi || LocalSdrModel.HasOwnRtl;
        IntegratedButton.Visibility = hasReceiver ? Visibility.Visible : Visibility.Collapsed;
        if (!hasReceiver)
        {
            _integratedWindow?.Close();
        }
        else
        {
            _integratedWindow?.OnSettingsChanged();
        }
    }

    private void IntegratedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_integratedWindow is null)
        {
            var rig = MakeLocalSdrRigLink();
            var link = new LocalSdrRigLink
            {
                Current = rig.Current,
                Connected = rig.Connected,
                Tune = rig.Tune,
                SetAudioActive = (active, _) =>
                {
                    // Locked to MAIN.
                    _integratedHoldsMain = active;
                    ApplyMainAudioOverride(MainAudioHeld);
                },
                Source = rig.Source,
                RigFilter = rig.RigFilter,
            };
            _integratedWindow = new IntegratedWindow(this, new LocalSdrModel(link, lockedRigLink: true));
            _integratedWindow.Closed += (_, _) =>
            {
                _integratedWindow = null;
                _integratedHoldsMain = false;
                ApplyMainAudioOverride(MainAudioHeld);
            };
        }
        _integratedWindow.Activate();
    }

    private void WpsdControlButton_Click(object sender, RoutedEventArgs e)
    {
        if (_wpsdControlWindow is null)
        {
            _wpsdControlWindow = new WpsdControlWindow();
            _wpsdControlWindow.Closed += (_, _) => _wpsdControlWindow = null;
            _wpsdControlWindow.LinkChanged += () => _wpsdMonitor.RefreshReflector();
            _wpsdControlWindow.SettingsRequested += () => SettingsButton_Click(this, new RoutedEventArgs());
        }
        _wpsdControlWindow.Activate();
    }

    /// After every poll, PTT change and disconnect.
    private void PushRigStateToIntegrated() => _integratedWindow?.OnRigState();

    // IIntegratedRigHost

    RigState IIntegratedRigHost.State => _lastState;
    bool IIntegratedRigHost.IsConnected => IsConnected;
    RigctldClient? IIntegratedRigHost.Client => _client;
    MenuGrid IIntegratedRigHost.MainGrid => _menuGrid;
    MeterReadings IIntegratedRigHost.MeterReadings => _session.MeterReadings;
    bool IIntegratedRigHost.SplitOn => _splitOn == true;
    bool IIntegratedRigHost.TransmitsOnSub => _splitOn != true && _txSideSub == true;
    bool IIntegratedRigHost.TransmitEnabled => AppSettings.TransmitEnabled;
    bool IIntegratedRigHost.IsTuning => _tuning;
    int IIntegratedRigHost.TuneSecondsLeft => _tuneSecondsLeft;
    bool IIntegratedRigHost.IsTransmittingFromThisPc =>
        _pttHeld || _digiSender.IsTransmitting || _aprsTransmitter.IsTransmitting || _freeDvSender.IsActive || _hubTx?.KeyedBy is not null;

    TransmitSignal IIntegratedRigHost.Transmitter => TransmitterNow();

    string? IIntegratedRigHost.PttBlockReason => TransmitBlockReason(TransmitAction.PttOn);

    string? IIntegratedRigHost.TuneBlockReason => TuneBlockReason();

    Task IIntegratedRigHost.SetTransmitEnabledAsync(bool enabled) => SetTransmitEnabledAsync(enabled);

    async Task IIntegratedRigHost.ToggleTuneAsync()
    {
        if (_tuning)
        {
            await StopTuneAsync(null);
        }
        else
        {
            await StartTuneAsync();
        }
    }

    Task IIntegratedRigHost.SetBandAsync(Band band) => _session.SetBandAsync(band);

    Task IIntegratedRigHost.SetMainModeAsync(RigMode mode) => _session.SetMainModeAsync(mode);

    async Task IIntegratedRigHost.SetTransmitFrequencyAsync(long hz)
    {
        if (_splitOn == true || _txSideSub == true)
        {
            await _session.SetSubFrequencyAsync(hz);
        }
        else
        {
            await _session.SetMainFrequencyAsync(hz);
        }
    }

    void IIntegratedRigHost.KeepFilterOnMain()
    {
        if (_lastState.FilterSide != FilterSide.Main)
        {
            _filter.SelectSide(FilterSide.Main);
        }
    }

    /// The Integrated View's PTT (button or space bar): the main PTT
    /// button's press, through the same gate and scan stop.
    async Task IIntegratedRigHost.PressPttAsync()
    {
        if (_integratedKeying || _pttHeld || _client is not { } client)
        {
            return;
        }
        if (TransmitBlockReason(TransmitAction.PttOn) is { } reason)
        {
            AppLog.Write($"transmit-gate: blocked PTT on from the Integrated View ({reason})");
            return;
        }
        _integratedKeying = true;
        _pttHeld = true;
        UpdateTransmitControls();
        await _session.StopMemoryScanBeforeTransmitAsync();
        if (!_pttHeld)
        {
            return;
        }
        try
        {
            await client.SetPttAsync(true);
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.F("mainWindow.setPTTFailedX", ex.Message);
        }
    }

    /// Unkeys only what the Integrated View keyed.
    async Task IIntegratedRigHost.ReleasePttAsync()
    {
        if (!_integratedKeying)
        {
            return;
        }
        _integratedKeying = false;
        _pttHeld = false;
        UpdateTransmitControls();
        await SendPttOffAsync();
    }
}
