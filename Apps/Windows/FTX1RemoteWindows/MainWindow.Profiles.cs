using FTX1RemoteWindows.Controls;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using Microsoft.UI.Xaml;

namespace FTX1RemoteWindows;

/// Profiles (Controls/ProfilesWindow.cs): saved snapshots of the rig's
/// settings — the Mac's Tools → Profiles, and HubService's Profiles section.
public sealed partial class MainWindow
{
    private ProfilesWindow? _profilesWindow;
    private void ProfilesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_profilesWindow is null)
        {
            _profilesWindow = new ProfilesWindow(new ProfileRigHost(
                ProfileBlockReason,
                () => _client is { } client ? new RigctldProfileRig(client) : null,
                busy => _session.ProfileBusy = busy,
                _session.ProfileDidApply));
            _profilesWindow.Closed += (_, _) => _profilesWindow = null;
        }
        _profilesWindow.Activate();
    }

    /// Why a profile can't be read or written now; null when it can. Asked
    /// again before every write, so keying the rig stops an apply.
    private string? ProfileBlockReason()
    {
        if (!IsConnected)
        {
            return Loc.S("profiles.connectFirst");
        }
        if (_session.Hub is not null)
        {
            return Loc.S("hubClient.noProfiles");
        }
        if (_pttHeld || _lastState.Ptt || _lastState.MoxEnabled == true || _tuning || _digiSender.IsTransmitting
            || _aprsTransmitter.IsTransmitting || _freeDvSender.IsActive || _hub.IsKeyed)
        {
            return Loc.S("profiles.notWhileTransmitting");
        }
        if (_lastState.MemoryScan is MemoryScanState.Scanning or MemoryScanState.Paused)
        {
            return Loc.S("profiles.stopTheScanFirst");
        }
        return null;
    }
}
