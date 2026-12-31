using FTX1RemoteWindows.Controls;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Digi;
using FTX1RemoteWindows.Settings;
using Microsoft.UI.Xaml;

namespace FTX1RemoteWindows;

/// Tools → RTTY/PSK (Controls/DigiWindow.cs, decoding in
/// Services/Digi/DigiReceiver.cs, sending in Services/Digi/DigiSender.cs):
/// the Mac's HubService+DigiTransmitLink.swift plus the window's wiring.
/// Keying goes through the same transmit gate as the PTT button
/// (DigiRigLink); the sender's audio goes where the iPad's microphone audio
/// goes — the Pi's ftx1-txaudio.py in Remote mode, Settings → Audio →
/// Transmit audio output in Local mode.
public sealed partial class MainWindow
{
    private DigiWindow? _digiWindow;
    private readonly DigiReceiver _digiReceiver;
    private readonly DigiSender _digiSender;
    private readonly DigiRigLink _digiLink;

    private DigiRigLink CreateDigiLink() => new(_session, OpenTxSink)
    {
        OthersTransmit = () => _cwSender.IsKeying || _aprsTransmitter.IsTransmitting || _freeDvSender.IsActive,
        // Local mode sends the audio to the chosen device, never the default one.
        AudioProblem = () => _connectedMode == ConnectionMode.Local && string.IsNullOrEmpty(AppSettings.TxAudioOutputDeviceId)
            ? Loc.S("digiLink.noTransmitAudioOutput") : null,
    };

    private void DigiButton_Click(object sender, RoutedEventArgs e)
    {
        if (_digiWindow is null)
        {
            _digiWindow = new DigiWindow(_digiReceiver, _digiSender, new DigiWindowLink
            {
                SingleReceive = () => IsConnected ? _singleReceive : null,
                IsConnected = () => IsConnected,
                ReadMenuItemAsync = _digiLink.ReadMenuItemAsync,
                ModSourceWarningAsync = _digiLink.ModSourceWarningAsync,
            });
            _digiWindow.Closed += (_, _) => _digiWindow = null;
            PushRigStateToDigi();
        }
        _digiWindow.Activate();
    }

    /// Modes only while connected (the last session's would otherwise linger
    /// in _lastState); null in C4FM, which has no RigMode here.
    private void PushRigStateToDigi() => _digiReceiver.RigInfoChanged(IsConnected
        ? new DigiRigInfo(
            _lastState.Ptt || _pttHeld,
            _lastState.MainIsC4fm == true ? null : _lastState.Mode,
            _lastState.SubIsC4fm == true ? null : _lastState.SubMode)
        : default);
}
