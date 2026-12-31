using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Settings;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace FTX1RemoteWindows;

/// APRS transmit — beacons, messages and acks as Bell 202 audio through the
/// same TX audio path as the RTTY/PSK window (the Pi's ftx1-txaudio.py in
/// Remote mode, Settings → Audio → Transmit audio output in Local mode).
/// Core's AprsRigLink, AprsTransmitter and AprsMessaging do the work.
public sealed partial class MainWindow
{
    private AprsTransmitter _aprsTransmitter = null!;
    private AprsMessaging _aprsMessaging = null!;
    private DispatcherQueueTimer _aprsTimer = null!;

    private void InitAprsTransmit()
    {
        AprsTransmitSettings.Config = new AppAprsTransmitConfig();
        var link = new AprsRigLink(_session, _aprsReceiver, OpenTxSink, () => (AppSettings.AprsFrequencyHz, AppSettings.AprsToleranceHz))
        {
            OthersTransmit = () => _cwSender.IsKeying || _digiSender.IsTransmitting || _freeDvSender.IsActive || _voicePtt.IsActive,
            AudioProblem = () => _connectedMode == ConnectionMode.Local && string.IsNullOrEmpty(AppSettings.TxAudioOutputDeviceId)
                ? Loc.S("digiLink.noTransmitAudioOutput") : null,
        };
        _aprsTransmitter = new AprsTransmitter(link, AppLog.Write);
        _aprsMessaging = new AprsMessaging(_aprsStore, _aprsTransmitter, AppLog.Write);
        _aprsReceiver.HandleMessage = _aprsMessaging.Received;
        _aprsMessaging.SettingsChanged();
        _aprsTimer = DispatcherQueue.CreateTimer();
        _aprsTimer.Interval = TimeSpan.FromSeconds(1);
        _aprsTimer.Tick += (_, _) => _aprsMessaging.Tick();
        _aprsTimer.Start();
    }

    private void StopAprsTransmit()
    {
        _aprsTimer.Stop();
        _aprsTransmitter.StopAll("app quitting");
    }

    private void AprsBeaconNowMenuItem_Click(object sender, RoutedEventArgs e) => _aprsMessaging.BeaconNow();
}
