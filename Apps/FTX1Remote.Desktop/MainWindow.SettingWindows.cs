using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;

namespace FTX1Remote.Desktop;

/// The radio's own settings: the SET-mode window behind the FM page's bottom row, and
/// the profiles.
public partial class MainWindow
{
    private DeepSettingsWindow? _deepSettings;
    private ProfilesWindow? _profiles;

    internal DeepSettingsWindow? DeepSettings => _deepSettings;
    internal ProfilesWindow? Profiles => _profiles;

    private void InitProfiles(string dataFolder) => ProfilesButton.Click += (_, _) =>
    {
        if (_profiles is null)
        {
            _profiles = new ProfilesWindow(_session, () => MemoryClient, ProfileBlockReason, Path.Combine(dataFolder, "profiles"));
            _profiles.Closed += (_, _) => _profiles = null;
            _profiles.Show(this);
        }
        _profiles.Activate();
    };

    /// One at a time: another button's settings take the window's place.
    private void ShowDeepSettings(string title, int[] p1s)
    {
        if (_deepSettings?.Title != title)
        {
            _deepSettings?.Close();
            var window = new DeepSettingsWindow(title, p1s, _session, () => RadioUsable);
            _deepSettings = window;
            window.Closed += (_, _) => _deepSettings = _deepSettings == window ? null : _deepSettings;
            window.Show(this);
        }
        _deepSettings!.Activate();
    }

    private string? ProfileBlockReason()
    {
        var state = _session.State;
        return _session.Hub is not null ? Loc.S("hubClient.noProfiles")
            : MemoryClient is null ? Loc.S(_session.IsConnected && _session.RigSilent ? "profiles.radioSilent" : "profiles.connectFirst")
            : _session.PttHeld || state.Ptt || state.MoxEnabled == true || _session.IsTuning || _voice.IsActive ? Loc.S("profiles.notWhileTransmitting")
            : state.MemoryScan is MemoryScanState.Scanning or MemoryScanState.Paused ? Loc.S("profiles.stopTheScanFirst")
            : null;
    }

    private void StopSettingWindows()
    {
        _deepSettings?.Close();
        _profiles?.Close();
    }
}
