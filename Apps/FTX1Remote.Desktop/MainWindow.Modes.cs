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
    private CwWindow? _cwWindow;

    internal CwReceiver Cw => _cw;
    internal CwWindow? CwWindow => _cwWindow;

    private void InitModes()
    {
        _cw = new CwReceiver(new CwReceiverOptions { Settings = _settings.Cw, SaveSettings = _settings.Save });
        _session.Changed += _ => PushRigToModes();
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

    private void ShowCw()
    {
        if (_cwWindow is null)
        {
            PushRigToModes();
            _cwWindow = new CwWindow(_cw, () => _session.IsConnected ? _session.SingleReceive : null);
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
        _cwWindow?.Close();
        _cw.Dispose();
    }
}
