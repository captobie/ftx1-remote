using FTX1RemoteWindows.Controls;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Settings;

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
    private bool _kiwiHoldsSub;
    /// Whether anything is holding MAIN's playback muted.
    private bool MainAudioHeld => _webSdrHoldsMain || _kiwiHoldsMain || _integratedHoldsMain || _freeDvHoldsMain;
    /// Whether anything is holding SUB's playback muted.
    private bool SubAudioHeld => _kiwiHoldsSub || _freeDvHoldsSub;

    /// The native session's way back into this window.
    private LocalSdrRigLink MakeLocalSdrRigLink() => new()
    {
        Current = CurrentRigSnapshot,
        Connected = () => IsConnected,
        Tune = (side, hz, mode) => _ = TuneReceiverFromSdrAsync(side, hz, mode),
        SetAudioActive = SetKiwiAudioActive,
        Source = _localSdrSource,
        RigFilter = side => IsConnected ? KiwiPassband.FromRigFilter(_lastState, side) : null,
    };

    /// What the model takes from this app; for the Integrated View's too.
    internal static LocalSdrOptions MakeLocalSdrOptions() => new()
    {
        Settings = AppSettings.LocalSdr,
        Save = AppSettings.SaveLocalSdr,
        StartPlayer = sampleRate =>
        {
            var player = new KiwiAudioPlayer(sampleRate);
            if (player.Start(AudioPlayback.ResolveOutputId(AppSettings.AudioOutputDeviceId)) is { } error)
            {
                AppLog.Write($"kiwisdr: no audio output: {error}");
            }
            return player;
        },
        ReadPassword = LocalSdrPassword.Read,
        Callsign = () => AppSettings.Callsign,
        TransmitHoldSeconds = () => AppSettings.TransmitHoldSeconds,
        PausesWaterfallOnTransmit = () => AppSettings.PauseWaterfallOnTransmit,
    };

    /// An SDR's tune to the receiver it follows: MAIN through the WebSDR
    /// page's path, SUB through the SUB box's.
    private async Task TuneReceiverFromSdrAsync(FilterSide side, long? hz, RigMode? mode)
    {
        if (side == FilterSide.Main)
        {
            await TuneFromWebSdrAsync(hz, mode);
            return;
        }
        if (hz is { } frequency)
        {
            await _session.SetSubFrequencyAsync(frequency);
        }
        if (mode is { } newMode)
        {
            await _session.SetSubModeAsync(newMode, false);
        }
    }

    /// After every poll and on disconnect — the Mac's model subscribes to
    /// hub.$rigState instead.
    private void PushRigStateToLocalSdr()
    {
        _webSdrWindow?.Model.Native?.OnRigState();
        _integratedWindow?.Model.OnRigState();
        PushRigStateToIntegrated();
    }

    private void SetKiwiAudioActive(bool active, FilterSide side)
    {
        if (side == FilterSide.Main)
        {
            _kiwiHoldsMain = active;
            ApplyMainAudioOverride(MainAudioHeld);
        }
        else
        {
            _kiwiHoldsSub = active;
            ApplySubAudioOverride(SubAudioHeld);
        }
    }
}
