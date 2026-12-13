using FTX1RemoteWindows.Settings;

namespace FTX1RemoteWindows.Services;

/// Port of Apps/Mac/FTX1RemoteMac/WPSDCallsignMonitor.swift: polls a WPSD
/// (Pi-Star-family hotspot dashboard) for the callsign of whoever is
/// transmitting through it right now and the YSF reflector it's linked to,
/// on the assumption the hotspot is relaying that C4FM traffic to the rig
/// over local RF. No CAT or rigctld involved: the live caller comes from
/// WPSD's JSON last-heard API (`/api/`, since 2026-12-12; the HTML caller
/// table before, still the fallback for a WPSD without it), the reflector
/// from the HTML fragment WPSD's own dashboard polls — unauthenticated.
/// The parsers are in WpsdPages.cs.
///
/// Updates are raised on a thread-pool thread; the caller marshals them to
/// the UI. A failed or timed-out fetch raises nothing, so the displayed
/// callsign stays put instead of flickering (the hotspot's PHP backend
/// times out on a fair share of requests under sustained polling — see the
/// Mac's doc comment for the measurements).
public sealed class WpsdCallsignMonitor
{
    /// Settings → Polling, read before each wait so a change applies from
    /// the next fetch. Defaults 1 s / 30 s, the Mac's: the JSON API answers
    /// in ~0.23 s on the user's Pi Zero 2 W hotspot (the HTML caller table
    /// it replaced took ~1 s, so this was 3 s before 2026-12-12).
    private static TimeSpan CallerInterval => TimeSpan.FromSeconds(AppSettings.WpsdCallerSeconds);
    private static TimeSpan ReflectorInterval => TimeSpan.FromSeconds(AppSettings.WpsdReflectorSeconds);

    /// Null = a successful fetch found no live caller.
    public event Action<string?>? CallsignUpdated;
    /// Null = not linked (or no YSF section).
    public event Action<string?>? ReflectorUpdated;

    // The hotspot routinely takes 4-5 s to answer, so the Mac's 10 s
    // timeout. Each loop awaits its own request, so a slow one can't pile
    // up overlapping requests.
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private CancellationTokenSource? _cts;
    private string? _currentHost;
    /// Set once the hotspot answers `/api/` with 404 (a WPSD from before the
    /// API existed); from then on this host is read through the HTML table.
    private volatile bool _usesLegacyCallerPage;

    /// No-op if already running against this exact host.
    public void Start(string host)
    {
        if (host == _currentHost)
        {
            return;
        }
        Stop();
        _currentHost = host;
        _usesLegacyCallerPage = false;
        AppLog.Write($"wpsd: polling {host}");
        var cts = new CancellationTokenSource();
        _cts = cts;
        _ = RunLoopAsync(() => PollCallerAsync(host, cts.Token), () => CallerInterval, cts.Token);
        _ = RunLoopAsync(() => PollReflectorAsync(host, cts.Token), () => ReflectorInterval, cts.Token);
    }

    /// Reads the reflector once now (the WPSD Control Panel after a link or
    /// unlink), outside the 30 s cycle.
    public void RefreshReflector()
    {
        if (_currentHost is { } host && _cts is { } cts)
        {
            _ = PollReflectorAsync(host, cts.Token);
        }
    }

    public void Stop()
    {
        if (_cts is null)
        {
            return;
        }
        AppLog.Write($"wpsd: stopped polling {_currentHost}");
        _cts.Cancel();
        _cts.Dispose();
        _cts = null;
        _currentHost = null;
    }

    private static async Task RunLoopAsync(Func<Task> poll, Func<TimeSpan> interval, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await poll().ConfigureAwait(false);
            try
            {
                await Task.Delay(interval(), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task PollCallerAsync(string host, CancellationToken token)
    {
        if (!_usesLegacyCallerPage)
        {
            // names/country off: both make WPSD grep its lookup files per row.
            var (status, json) = await FetchAsync($"http://{host}/api/?limit=1&names=false&country=false", token, notFoundIsQuiet: true).ConfigureAwait(false);
            if (status == 404)
            {
                AppLog.Write($"wpsd: {host} has no /api/, reading the caller table instead");
                _usesLegacyCallerPage = true;
            }
            else
            {
                if (json is not null && !token.IsCancellationRequested && WpsdPages.LiveCallsignFromJson(json) is { } live)
                {
                    CallsignUpdated?.Invoke(live.Value);
                }
                return;
            }
        }
        if ((await FetchAsync($"http://{host}/mmdvmhost/caller_details_table.php", token).ConfigureAwait(false)).Body is { } html
            && !token.IsCancellationRequested)
        {
            CallsignUpdated?.Invoke(WpsdPages.LiveCallsignFromHtml(html));
        }
    }

    private async Task PollReflectorAsync(string host, CancellationToken token)
    {
        if ((await FetchAsync($"http://{host}/mmdvmhost/repeaterinfo.php", token).ConfigureAwait(false)).Body is { } html
            && !token.IsCancellationRequested)
        {
            ReflectorUpdated?.Invoke(WpsdPages.LinkedReflector(html));
        }
    }

    /// The HTTP status (null if no answer) and the body on a 200, null body
    /// on anything else. Failures are logged at most once per host until a
    /// fetch succeeds again, so an unreachable hotspot doesn't write a line
    /// every second; notFoundIsQuiet leaves a 404 to the caller.
    private bool _loggedFailure;

    private async Task<(int? Status, string? Body)> FetchAsync(string url, CancellationToken token, bool notFoundIsQuiet = false)
    {
        try
        {
            using var response = await _http.GetAsync(url, token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                if (!(notFoundIsQuiet && status == 404))
                {
                    LogFailure($"{url} answered {status}");
                }
                return (status, null);
            }
            _loggedFailure = false;
            return (status, await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or UriFormatException or InvalidOperationException)
        {
            if (!token.IsCancellationRequested)
            {
                LogFailure($"{url} failed: {ex.Message}");
            }
            return (null, null);
        }
    }

    private void LogFailure(string message)
    {
        if (!_loggedFailure)
        {
            _loggedFailure = true;
            AppLog.Write($"wpsd: {message}");
        }
    }
}
