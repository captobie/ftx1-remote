using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Settings;

namespace FTX1RemoteWindows;

/// Wavelog CAT, both ways (Settings → Logbook → Wavelog) — the Mac's
/// HubService.wavelogRadio/wavelogTuner: the rig's state reported to
/// Wavelog after every poll (WavelogRadioReporter), and spots clicked in
/// Wavelog tuning MAIN (WavelogTuneListener). Both run from window open to
/// close, whether or not the rig is connected.
public sealed partial class MainWindow
{
    private WavelogRadioReporter _wavelogReporter = null!;
    private WavelogTuneListener _wavelogTuner = null!;

    private void InitWavelog()
    {
        _wavelogReporter = new WavelogRadioReporter(() => AppSettings.Wavelog, WavelogToken.Read);
        _wavelogReporter.Start();
        _wavelogTuner = new WavelogTuneListener(TuneFromWavelogOnUiThreadAsync, () => AppSettings.WavelogUrl);
        ApplyWavelogSettings(resend: false);
        PushRigStateToWavelog();
    }

    private void StopWavelog()
    {
        _wavelogReporter.Stop();
        _wavelogTuner.Stop();
    }

    /// After Settings → Save: the listener follows its switch and port, and
    /// the reporter sends again with whatever changed.
    private void ApplyWavelogSettings(bool resend = true)
    {
        _wavelogTuner.Apply(AppSettings.WavelogTuneEnabled, AppSettings.WavelogTunePort);
        if (resend)
        {
            _wavelogReporter.Resend();
        }
    }

    /// After every poll and on disconnect, like the WebSDR window's push.
    private void PushRigStateToWavelog() => _wavelogReporter.Update(_session.WavelogStatus);

    /// The listener's callback, from the thread pool.
    private Task<string?> TuneFromWavelogOnUiThreadAsync(WavelogTuneRequest request)
    {
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(() => result.TrySetResult(_session.TuneFromWavelog(request))))
        {
            result.TrySetResult(Loc.S("mainWindow.theAppIsClosing"));
        }
        return result.Task;
    }
}
