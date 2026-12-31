using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services;

/// The log "worked before" is read from. Called off the UI thread.
public sealed record WorkedLog(Func<string?> Path, Func<string> MissingReason, Func<string, List<WorkedStations.Qso>> Read);

/// "Worked before?" for the CW window — the Mac's WorkedStationsStore: the
/// logbook read once into a WorkedStations index (read-only, off the UI
/// thread), plus the band the rig transmits on, which decides "this band"
/// vs "other band".
///
/// Runs until disposed, on the SynchronizationContext it was made on: the log's files are
/// checked every few seconds and the index rebuilt when they changed. HRD
/// writes in WAL mode, so the -wal file's date and size count as well as
/// the main file's (Log4OM uses a rollback journal: the main file changes).
/// A change of logbook in Settings changes the path, so it's picked up too.
public sealed class WorkedStationsStore : IDisposable
{
    public WorkedStations Worked { get; private set; } = WorkedStations.Empty;
    /// The transmitting side's band ("40m"), null outside the amateur bands
    /// or while the frequency is unknown.
    public string? Band { get; private set; }
    /// Why there's no index, for the Log pane; null when it loaded.
    public string? Problem { get; private set; } = Loc.S("workedStationsStore.notReadYet");

    /// The index, band or problem changed — on the UI thread.
    public event Action? Changed;

    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(5);

    private readonly SynchronizationContext _context = SynchronizationContext.Current ?? throw new InvalidOperationException("needs the UI thread");
    private readonly Func<WorkedLog?> _log;
    private readonly RigPollTimer _timer;
    /// Path and file stamps of what Worked was built from.
    private string? _loadedStamp;
    private bool _isLoading;
    private bool _disposed;

    /// <paramref name="log"/>: null while no logbook is selected.
    public WorkedStationsStore(Func<WorkedLog?> log)
    {
        _log = log;
        _timer = new RigPollTimer(() =>
        {
            ReloadIfChanged();
            return Task.CompletedTask;
        }) { Interval = CheckInterval };
        _timer.Start();
        ReloadIfChanged();
    }

    public void SetBand(string? band)
    {
        if (band == Band)
        {
            return;
        }
        Band = band;
        Changed?.Invoke();
    }

    /// Re-reads the log now, e.g. right after logging a QSO.
    public void Reload()
    {
        _loadedStamp = null;
        ReloadIfChanged();
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
    }

    private void ReloadIfChanged()
    {
        if (_log() is not { } log)
        {
            Show(WorkedStations.Empty, Loc.S("workedStationsStore.noLogbookSelected"), null);
            return;
        }
        if (_isLoading)
        {
            return;
        }
        _isLoading = true;
        var loaded = _loadedStamp;
        // Everything that touches the program's settings or log runs off the
        // UI thread: the log can be large and lives in (OneDrive) Documents.
        Task.Run(() => Load(log, loaded)).ContinueWith(task => _context.Post(_ =>
        {
            _isLoading = false;
            if (_disposed)
            {
                return;
            }
            var result = task.IsCompletedSuccessfully
                ? task.Result
                : new LoadResult(null, null, task.Exception?.InnerException?.Message ?? Loc.S("workedStationsStore.theLogCouldntBe"));
            if (result.Problem is { } problem)
            {
                // _loadedStamp is cleared, so the next check tries again;
                // logged once, not every check.
                if (problem != Problem)
                {
                    AppLog.Write($"Worked-before index: {problem}");
                }
                Show(WorkedStations.Empty, problem, null);
            }
            else if (result.Qsos is { } qsos)
            {
                var worked = new WorkedStations(qsos);
                AppLog.Write($"Worked-before index: {qsos.Count} QSOs, {worked.StationCount} stations");
                Show(worked, null, result.Stamp);
            }
        }, null));
    }

    /// Stamp, then QSOs (null when the files haven't changed since
    /// `loaded`), or why the log can't be read.
    private sealed record LoadResult(string? Stamp, List<WorkedStations.Qso>? Qsos, string? Problem);

    private static LoadResult Load(WorkedLog log, string? loaded)
    {
        if (log.Path() is not { } path)
        {
            return new LoadResult(null, null, log.MissingReason());
        }
        var stamp = Stamp(path);
        if (stamp == loaded)
        {
            return new LoadResult(stamp, null, null);
        }
        try
        {
            return new LoadResult(stamp, log.Read(path), null);
        }
        catch (Exception e)
        {
            return new LoadResult(stamp, null, e.Message);
        }
    }

    private void Show(WorkedStations worked, string? problem, string? stamp)
    {
        _loadedStamp = stamp;
        if (ReferenceEquals(worked, Worked) && problem == Problem)
        {
            return;
        }
        Worked = worked;
        Problem = problem;
        Changed?.Invoke();
    }

    private static string Stamp(string path)
    {
        static string Of(string file)
        {
            var info = new FileInfo(file);
            return info.Exists ? $"{info.LastWriteTimeUtc.Ticks}/{info.Length}" : "-";
        }
        return $"{path}|{Of(path)}|{Of(path + "-wal")}";
    }
}
