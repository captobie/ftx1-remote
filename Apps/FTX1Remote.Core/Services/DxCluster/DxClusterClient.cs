using System.Net.Sockets;
using System.Text;

namespace FTX1RemoteWindows.Services.DxCluster;

/// Why the DX cluster link is down.
public enum DxClusterProblem
{
    HostNotFound,
    Refused,
    TimedOut,
    /// The node closed the connection.
    Closed,
    /// The node asked for a password (a registered callsign): not supported.
    PasswordRequired,
    Other,
}

/// A telnet link to a DX cluster node — the Mac's DXClusterClient
/// (Sources/FTX1Core/DXCluster/DXClusterClient.swift stays the source of
/// truth): logs in with the callsign when the node asks ("login:", "Please
/// enter your call:" — or after 5 s with no prompt), then reads lines and
/// hands out every "DX de" spot. Sends nothing else, so the node's own
/// filters apply. Telnet options are all refused. Reconnects after
/// 5/10/30/60 s until stopped; a password prompt stops it for good.
///
/// Events are raised on a thread-pool thread. WinUI-free (unit-tested).
public sealed class DxClusterClient : IDisposable
{
    public abstract record Event;
    public sealed record Connecting : Event;
    /// TCP is up; waiting for the login prompt.
    public sealed record LoggingIn : Event;
    /// The callsign was sent.
    public sealed record Connected : Event;
    public sealed record Spotted(DxSpot Spot) : Event;
    /// The link dropped; RetryIn is null when it won't retry.
    public sealed record Disconnected(DxClusterProblem Problem, string Detail, TimeSpan? RetryIn) : Event;

    public static readonly TimeSpan[] RetryDelays =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];
    internal static TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    internal static TimeSpan LoginFallback = TimeSpan.FromSeconds(5);

    public string Host { get; }
    public int Port { get; }
    public string Callsign { get; }

    private readonly Action<Event> _onEvent;
    private readonly Func<DateTime> _nowUtc;
    private readonly Action<string> _log;
    private CancellationTokenSource? _cts;

    public DxClusterClient(string host, int port, string callsign, Action<Event> onEvent,
        Func<DateTime>? nowUtc = null, Action<string>? log = null)
    {
        Host = host;
        Port = port;
        Callsign = callsign;
        _onEvent = onEvent;
        _nowUtc = nowUtc ?? (() => DateTime.UtcNow);
        _log = log ?? (_ => { });
    }

    public void Start()
    {
        if (_cts is not null)
        {
            return;
        }
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _ = Task.Run(() => RunAsync(token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose() => Stop();

    private async Task RunAsync(CancellationToken token)
    {
        var attempt = 0;
        while (!token.IsCancellationRequested)
        {
            var (problem, detail, loggedIn) = await SessionAsync(token).ConfigureAwait(false);
            if (token.IsCancellationRequested)
            {
                return;
            }
            if (loggedIn)
            {
                attempt = 0;
            }
            TimeSpan? retry = problem == DxClusterProblem.PasswordRequired
                ? null
                : RetryDelays[Math.Min(attempt, RetryDelays.Length - 1)];
            attempt++;
            _log($"DX cluster: disconnected ({problem} {detail}); retry in {retry?.TotalSeconds.ToString() ?? "never"}");
            _onEvent(new Disconnected(problem, detail, retry));
            if (retry is not { } delay)
            {
                return;
            }
            try
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<(DxClusterProblem, string, bool)> SessionAsync(CancellationToken token)
    {
        _onEvent(new Connecting());
        using var tcp = new TcpClient();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(ConnectTimeout);
            try
            {
                await tcp.ConnectAsync(Host, Port, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return (DxClusterProblem.TimedOut, "", false);
            }
        }
        catch (SocketException e)
        {
            return (e.SocketErrorCode switch
            {
                SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => DxClusterProblem.HostNotFound,
                SocketError.ConnectionRefused => DxClusterProblem.Refused,
                SocketError.TimedOut => DxClusterProblem.TimedOut,
                _ => DxClusterProblem.Other,
            }, e.Message, false);
        }
        catch (OperationCanceledException)
        {
            return (DxClusterProblem.Closed, "", false);
        }

        _onEvent(new LoggingIn());
        var stream = tcp.GetStream();
        var sentCall = false;
        var buffer = new List<byte>();
        var read = new byte[16_384];
        // No prompt within LoginFallback: send the callsign anyway.
        var fallback = Task.Delay(LoginFallback, token);

        async Task SendCallAsync()
        {
            sentCall = true;
            var bytes = Encoding.ASCII.GetBytes(Callsign + "\r\n");
            await stream.WriteAsync(bytes, token).ConfigureAwait(false);
            _log($"DX cluster: logged in as {Callsign}");
            _onEvent(new Connected());
        }

        try
        {
            while (!token.IsCancellationRequested)
            {
                var reading = stream.ReadAsync(read, token).AsTask();
                if (!sentCall && await Task.WhenAny(reading, fallback).ConfigureAwait(false) == fallback
                    && !reading.IsCompleted && !token.IsCancellationRequested)
                {
                    await SendCallAsync().ConfigureAwait(false);
                }
                var count = await reading.ConfigureAwait(false);
                if (count == 0)
                {
                    return (DxClusterProblem.Closed, "", sentCall);
                }
                var reply = new List<byte>();
                buffer.AddRange(StripTelnet(read, count, reply));
                if (reply.Count > 0)
                {
                    await stream.WriteAsync(reply.ToArray(), token).ConfigureAwait(false);
                }
                int newline;
                while ((newline = buffer.FindIndex(b => b is 0x0A or 0x0D)) >= 0)
                {
                    var line = Encoding.UTF8.GetString(buffer.GetRange(0, newline).ToArray());
                    buffer.RemoveRange(0, newline + 1);
                    if (line.Length == 0)
                    {
                        continue;
                    }
                    var lower = line.ToLowerInvariant();
                    if (sentCall && lower.Contains("password:"))
                    {
                        return (DxClusterProblem.PasswordRequired, "", true);
                    }
                    if (!sentCall && IsLoginPrompt(lower))
                    {
                        await SendCallAsync().ConfigureAwait(false);
                    }
                    if (DxSpot.Parse(line, _nowUtc()) is { } spot)
                    {
                        if (!sentCall)
                        {
                            await SendCallAsync().ConfigureAwait(false);
                        }
                        _onEvent(new Spotted(spot));
                    }
                }
                // A prompt has no line end.
                if (buffer.Count > 0)
                {
                    var partial = Encoding.UTF8.GetString(buffer.ToArray()).ToLowerInvariant();
                    if (sentCall && partial.Contains("password:"))
                    {
                        return (DxClusterProblem.PasswordRequired, "", true);
                    }
                    if (!sentCall && IsLoginPrompt(partial))
                    {
                        await SendCallAsync().ConfigureAwait(false);
                    }
                }
                if (buffer.Count > 4_096)
                {
                    buffer.Clear();
                }
            }
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
        {
            return (DxClusterProblem.Closed, e.Message, sentCall);
        }
        catch (OperationCanceledException)
        {
        }
        return (DxClusterProblem.Closed, "", sentCall);
    }

    internal static bool IsLoginPrompt(string lower) =>
        lower.Contains("login:") || lower.Contains("your call") || lower.Contains("callsign:") || lower.Contains("call:");

    /// The text without telnet commands; refusals for every option the node
    /// asks about (IAC DO x → WONT x, IAC WILL x → DONT x) in reply.
    internal static List<byte> StripTelnet(byte[] data, int count, List<byte> reply)
    {
        const byte iac = 255, will = 251, wont = 252, doCmd = 253, dont = 254, sb = 250, se = 240;
        var bytes = data.AsSpan(0, count);
        var output = new List<byte>(count);
        var i = 0;
        while (i < bytes.Length)
        {
            var b = bytes[i];
            if (b != iac || i + 1 >= bytes.Length)
            {
                if (b != iac)
                {
                    output.Add(b);
                }
                i++;
                continue;
            }
            var command = bytes[i + 1];
            switch (command)
            {
                case iac:
                    output.Add(iac);
                    i += 2;
                    break;
                case will or wont or doCmd or dont:
                    if (i + 2 < bytes.Length)
                    {
                        var option = bytes[i + 2];
                        if (command == doCmd) reply.AddRange([iac, wont, option]);
                        if (command == will) reply.AddRange([iac, dont, option]);
                    }
                    i += 3;
                    break;
                case sb:
                    var j = i + 2;
                    while (j + 1 < bytes.Length && !(bytes[j] == iac && bytes[j + 1] == se))
                    {
                        j++;
                    }
                    i = j + 2;
                    break;
                default:
                    i += 2;
                    break;
            }
        }
        return output;
    }
}
