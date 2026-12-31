using Avalonia.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The Modes menu: the windows that decode and send a mode as sound. Each decodes only
/// while it is open.
public partial class MainWindow
{
    private CwReceiver _cw = null!;
    private CwSender _cwSender = null!;
    private CwWindow? _cwWindow;

    internal CwReceiver Cw => _cw;
    internal CwSender CwSender => _cwSender;
    internal CwWindow? CwWindow => _cwWindow;

    private void InitModes()
    {
        _cw = new CwReceiver(new CwReceiverOptions { Settings = _settings.Cw, SaveSettings = _settings.Save });
        _cwSender = new CwSender(new CwRigLink
        {
            Client = () => _session.IsConnected ? _session.Client : null,
            BlockReason = _session.CwSendBlockReason,
            SpeedWpm = () => _session.IsConnected ? _session.State.CwSpeedWpm : null,
            Ptt = () => _session.State.Ptt,
            PitchHz = () => _session.State.CwPitchHz,
            BeforeKeyAsync = _session.StopMemoryScanBeforeTransmitAsync,
            Station = () => (_settings.Callsign, _settings.GridSquare),
            Settings = _settings.CwSend,
            SaveSettings = _settings.Save,
        });
        _cwSender.ActiveChanged += _cw.SetSenderActive;
        _cwSender.Changed += CwSenderChanged;
        _cwSender.Keying += chunk =>
        {
            if (chunk is null || _settings.CwSend.Monitor)
            {
                _audio.PlayKeying(chunk);
            }
        };
        _session.StopSenders += (_, _) => _cwSender.Stop();
        _session.Options.SenderTransmits = () => _cwSender.IsKeying;
        _session.Options.KeyerReadsWanted = () => _cwWindow is not null || _cwKeyWindow is not null || _cwSender.IsSending;
        _session.Changed += change =>
        {
            if (change == RigChange.PollDone)
            {
                _cwSender.OnPtt(_session.State.Ptt);
            }
            PushRigToModes();
        };
        ModesButton.Flyout = ModesMenu();
    }

    internal MenuFlyout ModesMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.Bottom };
        foreach (var (name, show) in new (string, Action)[] { ("CW", ShowCw) })
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => show();
            menu.Items.Add(item);
        }
        return menu;
    }

    private void PushRigToModes()
    {
        var state = _session.State;
        _cw.RigInfoChanged(_session.IsConnected
            ? new CwRigInfo(_session.PttHeld || state.Ptt, state.CwPitchHz,
                state.MainIsC4fm == true ? null : state.Mode, state.SubIsC4fm == true ? null : state.SubMode)
            : default);
    }

    private bool _cwWasKeying;

    private void CwSenderChanged()
    {
        if (_cwSender.IsKeying != _cwWasKeying)
        {
            _cwWasKeying = _cwSender.IsKeying;
            TellGuard();
            ShowTune();
        }
    }

    /// Nothing waits for the radio to come back: it would start sending by itself.
    private void StopSendingUnlessConnected()
    {
        if (_connection.State != RigConnectionState.Connected)
        {
            _cwSender.Stop();
            _cwSender.OnConnected();
        }
    }

    private void ShowCw()
    {
        if (_cwWindow is null)
        {
            PushRigToModes();
            _cwWindow = new CwWindow(_cw, () => _session.IsConnected ? _session.SingleReceive : null, _cwSender, _logbook, _settings, new CwSendLink
            {
                BreakIn = () => _session.IsConnected ? _session.State.BreakIn : null,
                SetBreakIn = _session.Menu.SetBreakIn,
                SetSpeed = _session.Menu.SetCwSpeed,
                StopMonitor = () => _audio.PlayKeying(null),
                Transmitter = () => _session.LogTransmitter,
            });
            _cwWindow.Closed += (_, _) => _cwWindow = null;
            _cwWindow.Show(this);
            // The pitch now rather than at the next slow poll.
            if (_session.Client is { } client)
            {
                _ = _session.Menu.RefreshKeyerAsync(client);
            }
        }
        _cwWindow.Activate();
    }

    private void StopModes()
    {
        _cwSender.Stop();   // the stop goes out before the link closes
        _cwWindow?.Close();
        _cw.Dispose();
    }
}
