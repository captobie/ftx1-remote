using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The log, and Wavelog following the rig and tuning it, whether or not a window that
/// logs is open.
public partial class MainWindow
{
    private Logbook _logbook = null!;

    internal Logbook Logbook => _logbook;

    private void InitLogbook(string folder)
    {
        _logbook = new Logbook(_settings, folder, async request =>
            await Dispatcher.UIThread.InvokeAsync(() => _closing ? Loc.S("mainWindow.theAppIsClosing") : _session.TuneFromWavelog(request)));
        _session.Changed += _ => PushRigToWavelog();
        _logbook.Start();
    }

    private void PushRigToWavelog() => _logbook.Reporter.Update(_session.WavelogStatus);

    private void StopLogbook() => _logbook.Stop();
}
