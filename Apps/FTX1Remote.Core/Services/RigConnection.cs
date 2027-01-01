using System.Net.Sockets;
using FTX1RemoteWindows.Services.Hub;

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
    /// The host answers, but there is no hub on its port.
    HubNotRunning,
    /// The hub doesn't take connections from this computer's address.
    HubRefused,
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

/// Provides the rigctld to connect to, for one this computer runs itself.
public interface IRigctldHost
{
    /// Before every try to connect, and every few seconds while a connected radio is
    /// lost: makes sure rigctld runs. Throws with a message for the window if it can't.
    Task PrepareAsync(CancellationToken cancellationToken);
    /// After disconnecting, the radio unkeyed.
    Task ReleaseAsync();
}

/// Connects a <see cref="RigSession"/> to a rigctld, or to a hub, and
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
    private IRigctldHost? _rigctld;
    private HubClient? _hub;
    private string? _logged;
    private Task _mending = Task.CompletedTask;

    public RigConnection(RigSession session, TimeSpan? retry = null)
    {
        _session = session;
        _retry = retry ?? TimeSpan.FromSeconds(3);
        _session.Changed += change =>
        {
            if (change is RigChange.Link or RigChange.RigSilent)
            {
                if (_mending.IsCompleted)
                {
                    _mending = MendAsync();
                }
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

    /// While <see cref="Problem"/>: why this computer's rigctld can't be started again.
    public string? MendProblem { get; private set; }

    public event Action? Changed;

    /// Starts connecting; does nothing unless disconnected.
    public void Start(string host, int port = DefaultPort, IRigctldHost? rigctld = null)
    {
        if (State != RigConnectionState.Disconnected || !_connecting.IsCompleted)
        {
            return;
        }
        Host = host;
        _rigctld = rigctld;
        _connectProblem = null;
        Detail = "";
        State = RigConnectionState.Connecting;
        Changed?.Invoke();
        _stop = new CancellationTokenSource();
        _connecting = ConnectAsync(host, port, _stop.Token);
    }

    /// The same for a hub in place of a rigctld.
    public void StartHub(string host, int port = HubServer.Port)
    {
        if (State != RigConnectionState.Disconnected || !_connecting.IsCompleted)
        {
            return;
        }
        Host = host;
        _connectProblem = null;
        _logged = null;
        Detail = "";
        State = RigConnectionState.Connecting;
        Changed?.Invoke();
        var hub = _hub = new HubClient(host, port, _retry);
        // Its first state tells that it is a hub.
        hub.StateReceived += state =>
        {
            if (_hub != hub)
            {
                return;
            }
            if (State == RigConnectionState.Connecting)
            {
                _session.AttachHub(hub, state);
                AppLog.Write($"connection: connected to the hub on {host}:{port}");
                State = RigConnectionState.Connected;
                Changed?.Invoke();
                return;
            }
            _session.ShowHubState(state);
            _session.HubLinkChanged(lost: false);
        };
        // A list may come before the first state: the session keeps it.
        hub.MemoryListReceived += push => IfCurrent(() => _session.ShowHubMemoryList(push.List));
        hub.AprsListReceived += push => IfCurrent(() => _session.ShowHubAprsList(push));
        hub.Refused += refusal => IfCurrent(() => _session.ShowHubRefusal(refusal));
        void IfCurrent(Action show)
        {
            if (_hub == hub)
            {
                show();
            }
        }
        hub.Failed += ex =>
        {
            if (_hub != hub)
            {
                return;
            }
            if (State == RigConnectionState.Connected)
            {
                _session.HubLinkChanged(lost: true);
                return;
            }
            (_connectProblem, Detail) = SortHub(ex);
            LogOnce(ex);
            Changed?.Invoke();
        };
        hub.Start();
    }

    /// Why it can't connect, unless it is the same as at the last try.
    private void LogOnce(Exception ex)
    {
        if (ex.Message != _logged)
        {
            _logged = ex.Message;
            AppLog.Write($"connection: {_connectProblem}: {ex.Message} — trying again every {_retry.TotalSeconds:0.#} s");
        }
    }

    /// Stops trying, or unkeys and lets go of the radio.
    public async Task StopAsync()
    {
        if (State == RigConnectionState.Disconnected)
        {
            return;
        }
        AppLog.Write("connection: disconnecting");
        if (_hub is { } hub)
        {
            _hub = null;
            _session.UnkeyBeforeDetach();   // sent before the connection closes
            _session.DetachHub();
            State = RigConnectionState.Disconnected;
            Changed?.Invoke();
            _connecting = hub.StopAsync();   // the next Start waits for it to be over
            await _connecting;
            return;
        }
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
        var rigctld = _rigctld;
        _rigctld = null;
        State = RigConnectionState.Disconnected;
        Changed?.Invoke();
        if (client is not null)
        {
            await client.DisposeAsync();
        }
        if (rigctld is not null)
        {
            await _mending;   // it may be starting one
            await rigctld.ReleaseAsync();
        }
    }

    /// The client reopens a dropped link by itself, but a rigctld of ours may have to
    /// be started again first.
    private async Task MendAsync()
    {
        if (_rigctld is not { } rigctld || _stop is not { } stop)
        {
            return;
        }
        while (State == RigConnectionState.Connected && Problem is not null && !stop.IsCancellationRequested)
        {
            try
            {
                await rigctld.PrepareAsync(stop.Token);
                MendProblem = null;
            }
            catch (Exception ex) when (!stop.IsCancellationRequested)
            {
                if (ex.Message != MendProblem)
                {
                    AppLog.Write($"connection: {ex.Message}");
                }
                MendProblem = ex.Message;
            }
            catch (Exception)
            {
                break;
            }
            Changed?.Invoke();
            await Task.Delay(_retry, stop.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
        MendProblem = null;
    }

    private async Task ConnectAsync(string host, int port, CancellationToken token)
    {
        _logged = null;
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (_rigctld is { } rigctld)
                {
                    await rigctld.PrepareAsync(token);
                }
                await ConnectOnceAsync(host, port, token);
                return;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                (_connectProblem, Detail) = Sort(ex);
                LogOnce(ex);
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
        RigctldError { InnerException: SocketException socket } => Sort(socket, RigLinkProblem.RigctldNotRunning),
        _ => (RigLinkProblem.Other, ex.Message),
    };

    private static (RigLinkProblem, string) Sort(SocketException socket, RigLinkProblem refused) => socket.SocketErrorCode switch
    {
        SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain or SocketError.NoRecovery => (RigLinkProblem.HostNotFound, ""),
        SocketError.ConnectionRefused => (refused, ""),
        SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.HostDown
            or SocketError.NetworkDown => (RigLinkProblem.HostUnreachable, ""),
        _ => (RigLinkProblem.Other, socket.Message),
    };

    private static (RigLinkProblem, string) SortHub(Exception ex)
    {
        for (var cause = ex; cause is not null; cause = cause.InnerException)
        {
            switch (cause)
            {
                case HubTimeoutException: return (RigLinkProblem.HostUnreachable, "");
                case HubRefusedException: return (RigLinkProblem.HubRefused, "");
                case NoHubException: return (RigLinkProblem.HubNotRunning, "");
                case SocketException socket: return Sort(socket, RigLinkProblem.HubNotRunning);
            }
        }
        return (RigLinkProblem.Other, ex.Message);
    }

    private sealed class WrongRadioException(string radio) : Exception(radio);
    private sealed class RigSilentException(string message) : Exception(message);
}
