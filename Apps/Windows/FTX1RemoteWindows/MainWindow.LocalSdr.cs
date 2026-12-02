using FTX1RemoteWindows.Controls;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1RemoteWindows;

/// The SDR window's native Kiwi view (Controls/LocalSdrPanel.cs over
/// Services/LocalSdrModel.cs) — the old MyKiwiSDR window, merged into the SDR
/// window in 2026-12 as on the Mac. Its model follows the rig and tunes it
/// through the same paths as the page's.
public sealed partial class MainWindow
{
    /// The decoders' SDR source while the SDR window runs a native Kiwi
    /// session, shared by the CW, RTTY/PSK, FT8/FT4 and FreeDV receivers.
    private readonly LocalSdrAudioSource _localSdrSource = new();
    private bool _webSdrHoldsMain;
    private bool _kiwiHoldsMain;
    /// Whether anything is holding MAIN's playback muted.
    private bool MainAudioHeld => _webSdrHoldsMain || _kiwiHoldsMain || _freeDvHoldsMain;

    /// The native session's way back into this window.
    private LocalSdrRigLink MakeLocalSdrRigLink() => new()
    {
        Current = CurrentRigSnapshot,
        Connected = () => IsConnected,
        Tune = (hz, mode) => _ = TuneFromWebSdrAsync(hz, mode),
        SetAudioActive = SetKiwiAudioActive,
        Source = _localSdrSource,
        RigFilter = () => IsConnected ? KiwiPassband.FromRigFilter(_lastState) : null,
    };

    /// After every poll and on disconnect — the Mac's model subscribes to
    /// hub.$rigState instead.
    private void PushRigStateToLocalSdr() => _webSdrWindow?.Model.Native?.OnRigState();

    private void SetKiwiAudioActive(bool active)
    {
        _kiwiHoldsMain = active;
        ApplyMainAudioOverride(MainAudioHeld);
    }
}
