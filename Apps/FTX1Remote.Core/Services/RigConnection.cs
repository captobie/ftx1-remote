using System.Net.Sockets;

namespace FTX1RemoteWindows.Services;

/// Why there is no radio, sorted by where the fault is, since each needs a
/// different fix. Port of the Mac's RigLinkProblem.
public enum RigLinkProblem
{
    /// The name doesn't resolve (with a MagicDNS name, usually Tailscale being
    /// off on this computer).
    HostNotFound,
    /// No answer from the host at all.
    HostUnreachable,
    /// The host answers, but refuses rigctld's port.
    RigctldNotRunning,
    /// That rigctld was started for another radio.
    WrongRadio,
    /// rigctld answers, the radio behind it doesn't.
    RigNotResponding,
    /// A connection that was up dropped, and is being reopened.
    ConnectionLost,
    Other,
}

public enum RigConnectionState
{
    Disconnected,
    /// Until the first connection, however long it takes.
    Connecting,
    /// Attached to the session. <see cref="RigConnection.Problem"/> says if the
    /// link or the radio has gone since.
    Connected,
}

/// Connects a <see cref="RigSession"/> to a rigctld on another computer and
/// keeps trying until told to stop. Runs on the session's thread.
public sealed class RigConnection
{
    /// Hamlib's number for the FTX-1.
    public const int RigModel = 1051;
    public const int DefaultPort = 4532;

    private readonly RigSession _session;
    private readonly TimeSpan _retry;
    private CancellationTokenSource? _stop;
    private Task _connecting = Task.CompletedTask;
    private RigLinkProblem? _connectProblem;

    public RigConnection(RigSession session, TimeSpan? retry = null)
    {
        _session = session;
        _retry = retry ?? TimeSpan.FromSeconds(3);
        _session.Changed += change =>
        {
            if (change is RigChange.Link or RigChange.RigSilent)
            {
                Changed?.Invoke();
            }
        };
    }

    public RigConnectionState State { get; private set; } = RigConnectionState.Disconnected;
    public string Host { get; private set; } = "";
    /// Null while all is well, and while the first try is still running.
    public RigLinkProblem? Problem => State switch
    {
        RigConnectionState.Connecting => _connectProblem,
        RigConnectionState.Connected when _session.LinkLost => RigLinkProblem.ConnectionLost,
        RigConnectionState.Connected when _session.RigSilent => RigLinkProblem.RigNotResponding,
        _ => null,
    };
    /// WrongRadio: the other radio. Other: the error's own text.
    public string Detail { get; private set; } = "";

    public event Action? Changed;

    /// Starts connecting; does nothing unless disconnected.
    public void Start(string host, int port = DefaultPort)
    {
        if (State != RigConnectionState.Disconnected || !_connecting.IsCompleted)
        {
            return;
        }
        Host = host;
        _connectProblem = null;
        Detail = "";
        State = RigConnectionState.Connecting;
        Changed?.Invoke();
        _stop = new CancellationTokenSource();
        _connecting = ConnectAsync(host, port, _stop.Token);
    }

    /// Stops trying, or unkeys and lets go of the radio.
    public async Task StopAsync()
    {
        if (State == RigConnectionState.Disconnected)
        {
            return;
        }
        AppLog.Write("connection: disconnecting");
        _stop?.Cancel();
        await _connecting;
        if (State == RigConnectionState.Disconnected)
        {
            return;   // a second call while the first was waiting
        }
        if (_session.IsConnected)
        {
            _session.StopPolling();
            _session.UnkeyBeforeDetach();
        }
        var client = _session.Detach();
        State = RigConnectionState.Disconnected;
        Changed?.Invoke();
        if (client is not null)
        {
            await client.DisposeAsync();
        }
    }

    private async Task ConnectAsync(string host, int port, CancellationToken token)
    {
        string? logged = null;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await ConnectOnceAsync(host, port, token);
                return;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                (_connectProblem, Detail) = Sort(ex);
                if (ex.Message != logged)
                {
                    logged = ex.Message;
                    AppLog.Write($"connection: {_connectProblem}: {ex.Message} — trying again every {_retry.TotalSeconds:0.#} s");
                }
                Changed?.Invoke();
            }
            catch (Exception)
            {
                return;   // stopped meanwhile
            }
            await Task.Delay(_retry, token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    private async Task ConnectOnceAsync(string host, int port, CancellationToken token)
    {
        await using (var probe = new RigctldClient(host, port))
        {
            await probe.ConnectAsync(cancellationToken: token);
            var model = await probe.ReadRigModelAsync(token);
            if (model?.Number != RigModel)
            {
                throw new WrongRadioException(model?.DisplayName ?? "?");
            }
        }
        var client = new RigctldClient(host, port);
        try
        {
            await client.ConnectAsync(cancellationToken: token);
            try
            {
                // rigctld answers all of the above without the radio.
                await client.GetMainFrequencyAsync(token);
            }
            catch (RigctldError ex)
            {
                throw new RigSilentException(ex.Message);
            }
            token.ThrowIfCancellationRequested();
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }
        // From here on the client reopens a dropped link itself.
        _session.Attach(client);
        AppLog.Write($"connection: connected to {host}:{port}");
        State = RigConnectionState.Connected;
        Changed?.Invoke();
        _session.StartPolling();
        _ = _session.PollOnceAsync();
    }

    private static (RigLinkProblem, string) Sort(Exception ex) => ex switch
    {
        WrongRadioException => (RigLinkProblem.WrongRadio, ex.Message),
        // It took the connection but never answered: a rigctld stuck on its radio.
        RigSilentException or OperationCanceledException => (RigLinkProblem.RigNotResponding, ""),
        RigctldError { InnerException: TimeoutException } => (RigLinkProblem.HostUnreachable, ""),
        RigctldError { InnerException: SocketException socket } => socket.SocketErrorCode switch
        {
            SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain or SocketError.NoRecovery => (RigLinkProblem.HostNotFound, ""),
            SocketError.ConnectionRefused => (RigLinkProblem.RigctldNotRunning, ""),
            SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.HostDown
                or SocketError.NetworkDown => (RigLinkProblem.HostUnreachable, ""),
            _ => (RigLinkProblem.Other, socket.Message),
        },
        _ => (RigLinkProblem.Other, ex.Message),
    };

    private sealed class WrongRadioException(string radio) : Exception(radio);
    private sealed class RigSilentException(string message) : Exception(message);
}
