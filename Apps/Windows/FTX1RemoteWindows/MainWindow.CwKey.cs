using FTX1RemoteWindows.Controls;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.CwKey;
using FTX1RemoteWindows.Settings;
using Microsoft.UI.Xaml;

namespace FTX1RemoteWindows;

// Tools → CW Key: the key interface keys the rig over RTS/DTR (this PC in
// Local mode, the Pi in Remote mode, whatever the hub uses in Hub mode). The controller runs from launch whether
// or not the window is open (the indicator works while disarmed, for
// practice); this file feeds it the rig's state.
public sealed partial class MainWindow
{
    private readonly CwKeyController _cwKey;
    private CwKeyWindow? _cwKeyWindow;

    private CwKeyController CreateCwKeyController()
    {
        var controller = new CwKeyController(new CwKeyControllerOptions
        {
            Settings = AppSettings.CwKey,
            SaveSettings = AppSettings.SaveCwKey,
            Post = action => DispatcherQueue.TryEnqueue(() => action()),
            Midi = new WinMmMidiInput(),
            MakeSerialPort = path => new CwSerialPort(path),
            MakeKeyer = (port, line, inverted) => new ModemLineCwKeyer(port, line, inverted),
            CatPort = () => AppSettings.ComPort,
            Sidetone = new CwSidetone(() =>
            {
                var outputId = AudioPlayback.ResolveOutputId(AppSettings.AudioOutputDeviceId);
                // Never into the rig's own USB audio (its transmit input).
                var captureId = AppSettings.LocalAudioDeviceId;
                return outputId is null || (captureId.Length > 0 && LocalAudioCapture.IsSameAdapter(captureId, outputId))
                    ? null : outputId;
            }),
        });
        // Once the window is built (the settings the driver needs are read then).
        DispatcherQueue.TryEnqueue(() =>
        {
            PushRigStateToCwKey();
            controller.Start();
        });
        return controller;
    }

    /// From PushRigStateToCw (every poll, PTT change and disconnect).
    private void PushRigStateToCwKey()
    {
        if (_cwKey is null)
        {
            return;
        }
        var mode = IsConnected ? _connectedMode : AppSettings.ConnectionMode;
        if (mode == ConnectionMode.Hub)
        {
            _cwKey.Configure(remote: true, AppSettings.HubHost, HubClientPort, throughHub: true);
        }
        else
        {
            _cwKey.Configure(mode == ConnectionMode.Remote, AppSettings.PiHost);
        }
        if (!IsConnected || (_session.Hub is not null && (_session.LinkLost || _session.RigSilent)))
        {
            _cwKey.RigChanged(Loc.S("straightKeyController.rigNotConnected"), null,
                _lastState.CwPitchHz, null);
            return;
        }
        var reason = TransmitBlockReason(TransmitAction.PttOn);
        // Whose mode the rig transmits in: SUB's only with TX:SUB (split
        // follows MAIN's). C4FM has no RigMode here.
        var transmitsOnSub = _splitOn != true && _txSideSub == true;
        var isCw = TransmitterNow().Mode is RigMode.Cw
            && (transmitsOnSub ? _lastState.SubIsC4fm : _lastState.MainIsC4fm) != true;
        var warning = isCw ? null : Loc.F("straightKeyController.transmittingIsInNot",
            transmitsOnSub ? "SUB" : "MAIN", TransmitterNow().ModeDisplayName);
        _cwKey.RigChanged(reason, warning, _lastState.CwPitchHz, _lastState.CwSpeedWpm);
    }

    private void CwKeyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_cwKeyWindow is null)
        {
            _cwKeyWindow = new CwKeyWindow(_cwKey);
            _cwKeyWindow.Closed += (_, _) => _cwKeyWindow = null;
            // Speed/pitch now rather than at the next slow poll.
            if (_client is { } client)
            {
                _ = _menu.RefreshKeyerAsync(client);
            }
        }
        _cwKeyWindow.Activate();
    }
}
