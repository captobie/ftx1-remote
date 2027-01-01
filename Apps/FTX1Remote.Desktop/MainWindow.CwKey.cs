using Avalonia.Threading;
using FTX1Remote.Desktop.CwKeying;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.CwKey;

namespace FTX1Remote.Desktop;

/// A CW key at this computer keys the radio through the keying service (port 8534)
/// on the radio's, by way of the hub with one, or directly when the radio is on this one. It runs whether or not its window is open.
public partial class MainWindow
{
    private CwKeyController _cwKey = null!;
    private KeySidetone _keySidetone = null!;
    private CwKeyWindow? _cwKeyWindow;
    private int _cwKeyPort;

    internal CwKeyController CwKey => _cwKey;
    internal CwKeyWindow? CwKeyWindow => _cwKeyWindow;

    private void InitCwKey(CwKeyParts parts)
    {
        _cwKeyPort = parts.Port;
        _keySidetone = new KeySidetone(parts.Sidetone, () => _settings.OutputDevice);
        _cwKey = new CwKeyController(new CwKeyControllerOptions
        {
            Settings = _settings.CwKey,
            SaveSettings = _settings.Save,
            Post = action => Dispatcher.UIThread.Post(action),
            Midi = parts.Midi,
            MakeSerialPort = parts.MakeSerialPort,
            Sidetone = _keySidetone,
            MakeKeyer = parts.MakeKeyer,
            KeyingPort = () => RadioPorts.KeyingFor(_local.Rigctld.Device),
            CatPort = () => _local.Rigctld.Device,
        });
        CwKeyButton.Click += (_, _) => ShowCwKeyWindow();
        _session.Changed += _ => PushRigToCwKey();
    }

    private void StartCwKey()
    {
        _connection.Changed += PushRigToCwKey;
        PushRigToCwKey();
        _cwKey.Start();
    }

    private void StopCwKey()
    {
        _cwKeyWindow?.Close();
        _cwKey.Shutdown();
        _keySidetone.Dispose();
    }

    private void PushRigToCwKey()
    {
        if (_closing)
        {
            return;
        }
        var host = _connection.Host.Length > 0 ? _connection.Host : _settings.Host;
        var local = _connection.State == RigConnectionState.Disconnected ? _settings.Connection == RadioConnection.Local : _isLocal;
        var hub = _connection.State == RigConnectionState.Disconnected ? _settings.Connection == RadioConnection.Hub : _isHub;
        _cwKey.Configure(remote: !local, host, hub ? HubPort : _cwKeyPort, throughHub: hub);
        var state = _session.State;
        if (!_session.IsConnected || _session.RigSilent || (hub && _session.LinkLost))
        {
            _cwKey.RigChanged(Loc.S("straightKeyController.rigNotConnected"), null, state.CwPitchHz, null);
            return;
        }
        // Whose mode the radio transmits in: SUB's only with TX:SUB (split follows MAIN's).
        var sub = _session.SplitOn != true && _session.TxSideSub == true;
        _cwKey.RigChanged(_session.TransmitBlockReason(TransmitAction.PttOn),
            _session.TransmitsCw ? null : Loc.F("straightKeyController.transmittingIsInNot", sub ? "SUB" : "MAIN", _session.Transmitter.ModeDisplayName),
            state.CwPitchHz, state.CwSpeedWpm);
    }

    private void ShowCwKeyWindow()
    {
        if (_cwKeyWindow is null)
        {
            _cwKeyWindow = new CwKeyWindow(_cwKey);
            _cwKeyWindow.Closed += (_, _) => _cwKeyWindow = null;
            _cwKeyWindow.Show(this);
            // Speed and pitch now rather than at the next slow poll.
            if (_session.Client is { } client)
            {
                _ = _session.Menu.RefreshKeyerAsync(client);
            }
        }
        _cwKeyWindow.Activate();
    }
}
