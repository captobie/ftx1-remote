using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// Where QSOs go: the app's own ADIF file always, and Wavelog when it is switched on.
/// Also Wavelog's other two parts, following the rig and tuning it.
public sealed class Logbook
{
    private readonly DesktopSettings _settings;

    /// <paramref name="tune"/> tunes the rig, or returns why not; from any thread.
    public Logbook(DesktopSettings settings, string folder, Func<WavelogTuneRequest, Task<string?>> tune)
    {
        _settings = settings;
        File = new AdifLog(Path.Combine(folder, "log.adi"));
        Reporter = new WavelogRadioReporter(() => settings.Wavelog, () => settings.WavelogToken.Read());
        Tuner = new WavelogTuneListener(tune, () => settings.Wavelog.Url);
    }

    public AdifLog File { get; }
    public WavelogRadioReporter Reporter { get; }
    public WavelogTuneListener Tuner { get; }
    /// The file has them, Wavelog doesn't; until sent again or let go.
    public List<LoggedQso> NotInWavelog { get; } = [];
    public string FileName => Path.GetFileName(File.Path);

    /// For the log pane: "log.adi + Wavelog".
    public string Destinations => _settings.Wavelog.Enabled ? FileName + " + Wavelog" : FileName;

    public WorkedLog Worked => new(() => File.Path, () => "", _ => File.Read());

    public async Task<QsoLogOutcomes> LogAsync(LoggedQso qso)
    {
        var file = Task.Run<QsoLogOutcome>(() =>
        {
            try
            {
                File.Append(qso);
                AppLog.Write($"Logbook: logged {qso.Call} to {File.Path}");
                return new QsoLogOutcome.Logged();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Write($"Logbook: logging {qso.Call} to {File.Path} failed: {ex.Message}");
                return new QsoLogOutcome.Failed(ex.Message);
            }
        });
        return new(await file, _settings.Wavelog.Enabled ? await LogToWavelogAsync(qso) : null);
    }

    public Task<QsoLogOutcome> LogToWavelogAsync(LoggedQso qso) =>
        QsoLogging.LogToWavelogAsync(qso, _settings.Wavelog, _settings.WavelogToken.Read());

    public void Start()
    {
        Reporter.Start();
        Tuner.Apply(_settings.Wavelog.TuneEnabled, _settings.Wavelog.TunePort);
    }

    /// Something of Wavelog's changed in the settings.
    public void Apply()
    {
        Tuner.Apply(_settings.Wavelog.TuneEnabled, _settings.Wavelog.TunePort);
        Reporter.Resend();
    }

    public void Stop()
    {
        Reporter.Stop();
        Tuner.Stop();
    }
}
