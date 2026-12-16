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
    /// While a profile reads or writes the rig, the slow tier stands aside,
    /// or each of its ~400 reads would wait behind the slow tier's. The fast
    /// tier goes on, so PTT and the meters stay live.
    private bool _profileBusy;
    /// Run the slow tier on the next poll, not on its own count.
    private bool _slowPollRequested;

    private void ProfilesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_profilesWindow is null)
        {
            _profilesWindow = new ProfilesWindow(new ProfileRigHost(
                ProfileBlockReason,
                () => _client is { } client ? new RigctldProfileRig(client) : null,
                busy => _profileBusy = busy,
                ProfileDidApply));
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
        if (_pttHeld || _lastState.Ptt || _lastState.MoxEnabled == true || _tuning || _digiSender.IsTransmitting
            || _aprsTransmitter.IsTransmitting || _freeDvSender.IsActive || _hubTx?.KeyedBy is not null)
        {
            return Loc.S("profiles.notWhileTransmitting");
        }
        if (_lastState.MemoryScan is MemoryScanState.Scanning or MemoryScanState.Paused)
        {
            return Loc.S("profiles.stopTheScanFirst");
        }
        return null;
    }

    /// After a profile was written: everything remembered from before may be
    /// wrong, and most of what changed is only read by the slow tier.
    private void ProfileDidApply()
    {
        _commandGeneration++;
        // Frequencies changing places here isn't a front-panel swap, and the
        // remembered VFO and pre-scan TX side are the old setup's.
        _swapTracker.ResetBaseline();
        _lastVfoState = null;
        _txSideBeforeScanSub = null;
        _slowPollRequested = true;
    }
}
