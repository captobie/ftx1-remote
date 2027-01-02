using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// RECORD and PLAY on the CW page: MAIN's audio as it comes from the radio, to a file.
public partial class MainWindow
{
    private readonly AudioRecorder _recorder = new();
    private RecordingsWindow? _recordings;

    internal RecordingsWindow? RecordingsWindow => _recordings;

    private static void InitRecorder(string dataFolder) => Recordings.Directory = Path.Combine(dataFolder, "recordings");

    private void ShowRecordings()
    {
        if (_recordings is null)
        {
            _recordings = new RecordingsWindow(_audio, path => path == _recorder.CurrentPath || path == _sdr.RecordingPath || path == _integrated?.Model.Sdr.RecordingPath);
            _recordings.Closed += (_, _) => _recordings = null;
            _recordings.Show(this);
        }
        _recordings.Activate();
    }

    private void ToggleRecording()
    {
        if (_recorder.IsRecording)
        {
            StopRecording();
            return;
        }
        if (!_audio.IsRunning)
        {
            return;
        }
        var state = _session.State;
        var mode = state.MainIsC4fm == true ? "C4FM" : state.Mode?.DisplayName() ?? "";
        try
        {
            _recorder.Start(state.FrequencyHz > 0 ? Recordings.Label(state.FrequencyHz, mode) : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say(ex.Message);
            return;
        }
        Say(Loc.S("mainWindow.recordingMainAudio"));
        ShowRecording();
    }

    private void StopRecording()
    {
        if (!_recorder.IsRecording)
        {
            return;
        }
        var path = _recorder.Stop();
        Say(path is null ? Loc.S("mainWindow.recordingStoppedNoAudio") : Loc.F("mainWindow.savedXToRecordings", Path.GetFileName(path)));
        ShowRecording();
    }

    private void ShowRecording()
    {
        _menu.Refresh();
        _recordings?.Reload();
    }

    private void StopRecorder()
    {
        StopRecording();
        _recordings?.Close();
    }
}
