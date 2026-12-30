using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FTX1RemoteWindows.Services;

// The WPSD Control Panel's link to the hotspot — a port of the Mac's
// WPSDControl.swift (the Swift file stays the source of truth). Everything
// talks to the dashboard's own endpoints, read from WPSD-WebCode's source:
//
// - /api/ — the documented, unauthenticated JSON last-heard list, the same
//   one WpsdCallsignMonitor reads.
// - /admin/?func=ysf_man — the admin page's YSF Manager: GET lists the
//   reflectors (a <select name="ysfLinkHost">) and shows the current link
//   (<span class="CheckLink">); a POST with ysfMgrSubmit, ysfLinkHost
//   (YSFnnnnn, FCSnnnnn or none) and Link (LINK/UNLINK) runs YSFGateway's
//   RemoteCommand. Needs YSF and YSFGateway's remote commands enabled.
// - /admin/system_api.php?action=…&format=json — WPSD's system API:
//   {"output": [...], "exit_status": n}.
//
// /admin/ is behind HTTP basic auth (user pi-star). The password goes over
// plain HTTP, as it does from a browser on the dashboard: fine over Tailscale
// or the home LAN. Every WPSD PHP request shares one session, so requests run
// one at a time on the hotspot: keep polling light.

/// One row of WPSD's /api/ last-heard list.
public sealed record WpsdLastHeardEntry(
    string TimeUtc, DateTime? Date, string Mode, string Callsign, string Suffix, string Target,
    string Source, double? DurationSeconds, bool IsLive, string Loss)
{
    /// time + callsign + mode: WPSD has no row id.
    public string Id => $"{TimeUtc}|{Callsign}|{Mode}";
}

/// A reflector in the hotspot's YSF Manager list ("YSF12345", "America-Link - USA").
public sealed record WpsdReflector(string Id, string Name);

/// The YSF Manager page: its reflector list and the current link (WPSD's own,
/// translated words), plus the YSF/FCS id in it when it names one.
public sealed record WpsdReflectorPage(IReadOnlyList<WpsdReflector> Reflectors, string? CurrentLink, string? CurrentReflectorId);

/// WPSD's system API actions offered in the panel.
public enum WpsdSystemAction
{
    RestartServices,
    UpdateHostFiles,
    Reboot,
    Shutdown,
}

public static class WpsdSystemActionExtensions
{
    public static string RawValue(this WpsdSystemAction action) => action switch
    {
        WpsdSystemAction.RestartServices => "restart_wpsd_services",
        WpsdSystemAction.UpdateHostFiles => "update_hostfiles",
        WpsdSystemAction.Reboot => "reboot",
        _ => "shutdown",
    };

    /// How long to wait for the reply: the action runs before PHP answers.
    public static TimeSpan Timeout(this WpsdSystemAction action) => TimeSpan.FromSeconds(action switch
    {
        WpsdSystemAction.RestartServices => 90,
        WpsdSystemAction.UpdateHostFiles => 180,
        _ => 20,
    });

    /// Reboot/shut down may take the web server down before it answers.
    public static bool MayDropConnection(this WpsdSystemAction action) =>
        action is WpsdSystemAction.Reboot or WpsdSystemAction.Shutdown;
}

public abstract record WpsdSystemActionResult
{
    public sealed record Succeeded(IReadOnlyList<string> Output) : WpsdSystemActionResult;
    public sealed record Failed(int ExitStatus, IReadOnlyList<string> Output) : WpsdSystemActionResult;
    /// The connection dropped or timed out, as it may for reboot/shut down:
    /// the command was most likely carried out.
    public sealed record SentNoReply : WpsdSystemActionResult;
}

public enum WpsdControlErrorKind
{
    NoHost,
    NoPassword,
    /// 401: wrong user or password.
    Unauthorized,
    /// The page wasn't there (an older WPSD, or not WPSD at all).
    NotFound,
    HttpStatus,
    Network,
    UnexpectedReply,
    /// The admin page has no YSF Manager: YSF or YSFGateway's remote commands
    /// are off on the hotspot.
    YsfManagerUnavailable,
    /// The manager answered with its error box; WPSD's own text in Detail.
    LinkRefused,
}

public sealed class WpsdControlException(WpsdControlErrorKind kind, string detail = "", int status = 0)
    : Exception(detail.Length > 0 ? detail : kind.ToString())
{
    public WpsdControlErrorKind Kind { get; } = kind;
    public string Detail { get; } = detail;
    public int Status { get; } = status;
}

/// Talks to one hotspot. Make a new one when the host or the login changes.
public sealed class WpsdControlClient : IDisposable
{
    public string Host { get; }
    private readonly string _user;
    private readonly string _password;
    private readonly HttpClient _http;

    public WpsdControlClient(string host, string user, string password)
    {
        Host = host.Trim();
        _user = user;
        _password = password;
        // The Pi Zero's PHP is slow and every request waits its turn on the
        // shared session; per-request timeouts below.
        _http = new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    }

    public void Dispose() => _http.Dispose();

    // Last heard (no login)

    public async Task<IReadOnlyList<WpsdLastHeardEntry>> LastHeardAsync(int limit = 30, CancellationToken token = default)
    {
        var data = await GetAsync($"/api/?limit={limit}&names=false&country=false", false, null, token).ConfigureAwait(false);
        return LastHeard(data) ?? throw new WpsdControlException(WpsdControlErrorKind.UnexpectedReply);
    }

    // Reflectors (login)

    public async Task<WpsdReflectorPage> ReflectorPageAsync(CancellationToken token = default)
    {
        var data = await GetAsync("/admin/?func=ysf_man", true, null, token).ConfigureAwait(false);
        return ReflectorPage(Encoding.UTF8.GetString(data))
            ?? throw new WpsdControlException(WpsdControlErrorKind.YsfManagerUnavailable);
    }

    /// Links to reflectorId ("YSF12345"/"FCS00290"), or unlinks with null.
    /// Returns WPSD's "Command Sent" text.
    public async Task<string> LinkAsync(string? reflectorId, CancellationToken token = default)
    {
        var target = reflectorId ?? "none";
        if (target != "none" && !IsReflectorId(target))
        {
            throw new WpsdControlException(WpsdControlErrorKind.UnexpectedReply);
        }
        (string, string)[] form =
        [
            ("func", "ysf_man"),
            ("ysfLinkHost", target),
            ("Link", reflectorId is null ? "UNLINK" : "LINK"),
            ("ysfMgrSubmit", "Execute Action"),
        ];
        var data = await PostAsync("/admin/?func=ysf_man", form, token).ConfigureAwait(false);
        return LinkOutcome(Encoding.UTF8.GetString(data)) switch
        {
            (true, var text) => text,
            (false, var text) => throw new WpsdControlException(WpsdControlErrorKind.LinkRefused, text),
            null => throw new WpsdControlException(WpsdControlErrorKind.YsfManagerUnavailable),
        };
    }

    // System API (login)

    public async Task<WpsdSystemActionResult> RunAsync(WpsdSystemAction action, CancellationToken token = default)
    {
        byte[] data;
        try
        {
            data = await GetAsync($"/admin/system_api.php?action={action.RawValue()}&format=json", true,
                                  action.Timeout(), token).ConfigureAwait(false);
        }
        catch (WpsdControlException e) when (e.Kind == WpsdControlErrorKind.Network && action.MayDropConnection())
        {
            return new WpsdSystemActionResult.SentNoReply();
        }
        if (data.Length == 0 && action.MayDropConnection())
        {
            return new WpsdSystemActionResult.SentNoReply();
        }
        return SystemActionResult(data) ?? throw new WpsdControlException(WpsdControlErrorKind.UnexpectedReply);
    }

    // HTTP

    private Uri Url(string path)
    {
        if (Host.Length == 0 || !Uri.TryCreate($"http://{Host}{path}", UriKind.Absolute, out var url))
        {
            throw new WpsdControlException(WpsdControlErrorKind.NoHost);
        }
        return url;
    }

    private void Authorize(HttpRequestMessage request)
    {
        if (_password.Length == 0)
        {
            throw new WpsdControlException(WpsdControlErrorKind.NoPassword);
        }
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_user}:{_password}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
    }

    private Task<byte[]> GetAsync(string path, bool authenticated, TimeSpan? timeout, CancellationToken token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Url(path));
        if (authenticated)
        {
            Authorize(request);
        }
        return SendAsync(request, timeout ?? TimeSpan.FromSeconds(15), token);
    }

    private Task<byte[]> PostAsync(string path, (string, string)[] form, CancellationToken token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Url(path));
        Authorize(request);
        request.Content = new StringContent(FormEncoded(form), Encoding.UTF8, "application/x-www-form-urlencoded");
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");
        return SendAsync(request, TimeSpan.FromSeconds(15), token);
    }

    private async Task<byte[]> SendAsync(HttpRequestMessage request, TimeSpan timeout, CancellationToken token)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(timeout);
        HttpResponseMessage response;
        byte[] data;
        try
        {
            response = await _http.SendAsync(request, cts.Token).ConfigureAwait(false);
            data = await response.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new WpsdControlException(WpsdControlErrorKind.Network, ex.Message);
        }
        using (response)
        {
            return response.StatusCode switch
            {
                HttpStatusCode.OK => data,
                HttpStatusCode.Unauthorized => throw new WpsdControlException(WpsdControlErrorKind.Unauthorized),
                HttpStatusCode.NotFound => throw new WpsdControlException(WpsdControlErrorKind.NotFound),
                _ => throw new WpsdControlException(WpsdControlErrorKind.HttpStatus, status: (int)response.StatusCode),
            };
        }
    }

    // Parsing (static, tested)

    public static string FormEncoded(IEnumerable<(string Key, string Value)> fields)
    {
        static string Encode(string s)
        {
            var builder = new StringBuilder();
            foreach (var b in Encoding.UTF8.GetBytes(s))
            {
                var c = (char)b;
                if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '.' or '_' or '*')
                {
                    builder.Append(c);
                }
                else if (c == ' ')
                {
                    builder.Append('+');
                }
                else
                {
                    builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
                }
            }
            return builder.ToString();
        }
        return string.Join("&", fields.Select(f => $"{Encode(f.Key)}={Encode(f.Value)}"));
    }

    /// Without a pasted "http://" and trailing "/": the URLs are built from it.
    public static string NormalizeHost(string text)
    {
        var host = text.Trim();
        if (host.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            host = host["http://".Length..];
        }
        return host.TrimEnd('/');
    }

    /// "YSF" or "FCS" followed by digits — what the manager accepts.
    public static bool IsReflectorId(string id) =>
        id.Length > 3 && (id.StartsWith("YSF", StringComparison.Ordinal) || id.StartsWith("FCS", StringComparison.Ordinal))
        && id[3..].All(char.IsAsciiDigit);

    /// null when data isn't the API's array of rows.
    public static IReadOnlyList<WpsdLastHeardEntry>? LastHeard(byte[] data)
    {
        try
        {
            using var document = JsonDocument.Parse(data);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }
            var rows = new List<WpsdLastHeardEntry>();
            foreach (var row in document.RootElement.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object
                    || Text(row, "time_utc") is not { } time || Text(row, "mode") is not { } mode
                    || Text(row, "callsign") is not { } callsign)
                {
                    return null;
                }
                var duration = (Text(row, "duration") ?? "").Trim();
                DateTime? date = DateTime.TryParseExact(time, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                                                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
                    ? parsed : null;
                rows.Add(new WpsdLastHeardEntry(
                    time, date, mode.Trim(), callsign.Trim(), (Text(row, "callsign_suffix") ?? "").Trim(),
                    (Text(row, "target") ?? "").Trim(), (Text(row, "src") ?? "").Trim(),
                    double.TryParse(duration, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ? seconds : null,
                    duration.Length == 0, (Text(row, "loss") ?? "").Trim()));
            }
            return rows;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// A string field (null when absent or JSON null; numbers as their text).
    private static string? Text(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            }
            : null;

    private static readonly Regex OptionPattern = new("<option\\s+value=\"([^\"]*)\"[^>]*>([^<]*)</option>", RegexOptions.Compiled);
    private static readonly Regex CheckLinkPattern = new("<span class=\"CheckLink\">([\\s\\S]*?)</span>", RegexOptions.Compiled);
    private static readonly Regex IdInParens = new("\\((YSF\\d+|FCS\\d+)\\)", RegexOptions.Compiled);

    /// null when the page has no YSF Manager reflector list.
    public static WpsdReflectorPage? ReflectorPage(string html)
    {
        var selectStart = html.IndexOf("name=\"ysfLinkHost\"", StringComparison.Ordinal);
        if (selectStart < 0)
        {
            return null;
        }
        var after = html[(selectStart + "name=\"ysfLinkHost\"".Length)..];
        var end = after.IndexOf("</select>", StringComparison.Ordinal);
        var selectBody = end >= 0 ? after[..end] : after;

        var reflectors = new List<WpsdReflector>();
        var seen = new HashSet<string>();
        foreach (Match match in OptionPattern.Matches(selectBody))
        {
            var value = match.Groups[1].Value;
            if (!IsReflectorId(value) || !seen.Add(value))
            {
                continue;
            }
            var text = DecodeEntities(match.Groups[2].Value).Trim();
            // "YSF12345 - Name - Description": drop the repeated id.
            if (text.StartsWith(value, StringComparison.Ordinal))
            {
                text = text[value.Length..].Trim();
                if (text.StartsWith('-'))
                {
                    text = text[1..].Trim();
                }
            }
            reflectors.Add(new WpsdReflector(value, text));
        }
        if (reflectors.Count == 0)
        {
            return null;
        }

        string? currentLink = null, currentId = null;
        if (CheckLinkPattern.Match(html) is { Success: true } span)
        {
            var text = CollapseWhitespace(DecodeEntities(StripTags(span.Groups[1].Value)));
            if (text.Length > 0)
            {
                currentLink = text;
                if (IdInParens.Match(text) is { Success: true } id)
                {
                    currentId = id.Groups[1].Value;
                }
            }
        }
        return new WpsdReflectorPage(reflectors, currentLink, currentId);
    }

    /// The manager's reply box: (true, text) for ysf-alert-success, (false,
    /// text) for ysf-alert-error, null if neither.
    public static (bool Sent, string Text)? LinkOutcome(string html)
    {
        string? BoxText(string cssClass)
        {
            var match = Regex.Match(html, $"<div class=\"ysf-alert {cssClass}\">([\\s\\S]*?)</div>");
            if (!match.Success)
            {
                return null;
            }
            // The box ends with "Page reloading..." after <br><br> (success)
            // or a single <br> (error); drop it, and the bold heading.
            var body = match.Groups[1].Value;
            var cut = body.IndexOf("<br><br>", StringComparison.Ordinal);
            if (cut < 0)
            {
                cut = body.LastIndexOf("<br>", StringComparison.Ordinal);
            }
            if (cut >= 0)
            {
                body = body[..cut];
            }
            var strongEnd = body.IndexOf("</strong>", StringComparison.Ordinal);
            if (strongEnd >= 0)
            {
                body = body[(strongEnd + "</strong>".Length)..];
            }
            return CollapseWhitespace(DecodeEntities(StripTags(body)));
        }
        if (BoxText("ysf-alert-success") is { } sent)
        {
            return (true, sent);
        }
        if (BoxText("ysf-alert-error") is { } refused)
        {
            return (false, refused);
        }
        return null;
    }

    public static WpsdSystemActionResult? SystemActionResult(byte[] data)
    {
        try
        {
            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _))
            {
                return null;
            }
            if (!root.TryGetProperty("exit_status", out var statusElement) || statusElement.ValueKind != JsonValueKind.Number)
            {
                return null;
            }
            var status = statusElement.GetInt32();
            var output = root.TryGetProperty("output", out var lines) && lines.ValueKind == JsonValueKind.Array
                ? lines.EnumerateArray().Select(l => l.ValueKind == JsonValueKind.String ? l.GetString() ?? "" : l.GetRawText()).ToList()
                : [];
            return status == 0
                ? new WpsdSystemActionResult.Succeeded(output)
                : new WpsdSystemActionResult.Failed(status, output);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string StripTags(string s) => Regex.Replace(s, "<[^>]*>", " ");

    public static string CollapseWhitespace(string s) =>
        string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static string DecodeEntities(string s)
    {
        if (!s.Contains('&'))
        {
            return s;
        }
        foreach (var (entity, c) in new[] { ("&quot;", "\""), ("&#039;", "'"), ("&#39;", "'"), ("&apos;", "'"),
                                             ("&lt;", "<"), ("&gt;", ">"), ("&nbsp;", " ") })
        {
            s = s.Replace(entity, c);
        }
        return s.Replace("&amp;", "&");
    }
}
