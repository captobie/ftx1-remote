using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace FTX1RemoteWindows.Services.Hub;

/// A CW key on a client's computer, keying the rig through the hub
/// (docs/cw-protocol.md): a WebSocket of its own at <see cref="Path"/>, so its
/// messages never wait behind audio or state. They go on, device times
/// untouched, to the keying service next to the rig (Pi/ftx1-cwkey.py, TCP
/// 8534), which plays them out and has the last word on every key-up.
///
/// The hub adds its own gate: while <see cref="SetBlockReason"/> says why the
/// rig may not transmit, there is no connection to the keying service, so
/// nothing can be keyed, and the client is told why. One client at a time.
/// Thread-safe.
public sealed class HubCwKeyRelay
{
    public const string Path = "/cw-key";
    /// A client sends something every 250 ms. The keying service has keyed up
    /// long before this; it's when the key is free for another client.
    private static readonly TimeSpan ClientSilence = TimeSpan.FromSeconds(5);
    private const int MaxMessageBytes = 1024;

    private readonly Func<(string Host, int Port)?> _keyingService;
    private readonly TimeSpan _retry;
    private readonly object _gate = new();
    private Session? _session;
    private string? _blockReason = "The hub isn't ready yet";
    private bool _stopped;

    /// <param name="keyingService">Where the rig's keying service is, or null
    /// when this hub has none (the Windows app in Local mode).</param>
    public HubCwKeyRelay(Func<(string Host, int Port)?> keyingService, TimeSpan? retry = null)
    {
        _keyingService = keyingService;
        _retry = retry ?? TimeSpan.FromSeconds(2);
    }

    /// Why the rig may not be keyed now, or null. Takes effect at once: a key
    /// held down is released.
    public void SetBlockReason(string? reason)
    {
        Session? session;
        lock (_gate)
        {
            if (reason == _blockReason)
            {
                return;
            }
            _blockReason = reason;
            session = _session;
        }
        session?.BlockChanged(reason);
    }

    /// The hub starts or stops; stopping keys up and ends the client's connection.
    public void SetRunning(bool running)
    {
        Session? session;
        lock (_gate)
        {
            _stopped = !running;
            session = running ? null : _session;
        }
        session?.End("the hub is stopping");
    }

    /// Serves one client's connection until it ends.
    public async Task RunAsync(WebSocket socket, string address, CancellationToken aborted)
    {
        Session session;
        string? refusal;
        lock (_gate)
        {
            refusal = _stopped ? "The hub is stopping" : _session is null ? null : "Another client holds the key";
            session = new Session(this, socket, address, _blockReason);
            if (refusal is null)
            {
                _session = session;
            }
        }
        if (refusal is not null)
        {
            AppLog.Write($"hub: cw key: refused {address}: {refusal}");
            await session.RefuseAsync(refusal, aborted);
            return;
        }
        AppLog.Write($"hub: cw key: {address} connected");
        var why = "disconnected";
        try
        {
            why = await session.RunAsync(aborted);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
        finally
        {
            lock (_gate)
            {
                _session = null;
            }
            AppLog.Write($"hub: cw key: {address} ended: {why}");
        }
    }

    /// What a client is told, in the keying service's own form.
    internal static string Status(string? cutoff, string? error = null, bool armed = true, bool holder = true) =>
        new JsonObject
        {
            ["type"] = "cw_status", ["armed"] = armed, ["keyed"] = false, ["holder"] = holder,
            ["cutoff"] = cutoff, ["latched"] = null, ["error"] = error, ["playoutDelayMs"] = null,
        }.ToJsonString();

    private abstract record Event;
    private sealed record FromClient(string Text) : Event;
    private sealed record Blocked(string? Reason) : Event;
    private sealed record ServiceConnected(Service Service) : Event;
    private sealed record ServiceSaid(Service Service, string Line) : Event;
    /// Service null: it couldn't be reached.
    private sealed record ServiceGone(Service? Service, string Why) : Event;
    private sealed record Retry : Event;
    private sealed record Ended(string Why) : Event;

    private sealed class Service(TcpClient tcp)
    {
        public TcpClient Tcp { get; } = tcp;

        /// A few bytes into the socket's own buffer; gives up rather than hang.
        public bool Send(string line)
        {
            try
            {
                Tcp.GetStream().Write(Encoding.UTF8.GetBytes(line + "\n"));
                return true;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                return false;
            }
        }
    }

    /// One client. Everything that happens is an event, handled one at a time.
    private sealed class Session(HubCwKeyRelay relay, WebSocket socket, string address, string? blockReason)
    {
        private readonly Channel<Event> _events = Channel.CreateUnbounded<Event>(new UnboundedChannelOptions { SingleReader = true });
        private readonly Channel<string> _statuses = Channel.CreateBounded<string>(
            new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        private readonly CancellationTokenSource _done = new();
        private string? _blockReason = blockReason;
        private JsonObject? _hello;
        private uint _seq;
        private Service? _service;
        private bool _connecting;
        private bool _retryPending;
        private bool _refusedByService;
        private string? _lastError;

        public void BlockChanged(string? reason) => _events.Writer.TryWrite(new Blocked(reason));

        public void End(string why) => _events.Writer.TryWrite(new Ended(why));

        public async Task RefuseAsync(string reason, CancellationToken aborted)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(aborted);
            limit.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                await socket.SendAsync(Encoding.UTF8.GetBytes(Status(reason, armed: false, holder: false)), WebSocketMessageType.Text, true, limit.Token);
                await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, reason, limit.Token);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
            {
            }
        }

        /// Returns why it ended.
        public async Task<string> RunAsync(CancellationToken aborted)
        {
            using var abort = aborted.Register(() => End("disconnected"));
            var receiving = ReceiveAsync();
            var sending = SendStatusesAsync();
            try
            {
                await foreach (var item in _events.Reader.ReadAllAsync(CancellationToken.None))
                {
                    if (Handle(item) is { } why)
                    {
                        return why;
                    }
                }
                return "ended";
            }
            finally
            {
                // The key first, then the client.
                CloseService();
                _statuses.Writer.TryComplete();
                await Task.WhenAny(sending, Task.Delay(500));
                _done.Cancel();
                socket.Abort();
                await Task.WhenAll(receiving, sending);
                _events.Writer.TryComplete();
                // A connection that came up meanwhile.
                while (_events.Reader.TryRead(out var late))
                {
                    if (late is ServiceConnected { Service: var service })
                    {
                        service.Tcp.Dispose();
                    }
                }
            }
        }

        private string? Handle(Event item)
        {
            switch (item)
            {
                case Ended ended:
                    return ended.Why;
                case FromClient message:
                    return HandleClient(message.Text);
                case Blocked blocked:
                    if (blocked.Reason is { } reason)
                    {
                        _blockReason = reason;
                        AppLog.Write($"hub: cw key: stopped ({reason})");
                        CloseService();
                        Tell(Status(reason));
                    }
                    else
                    {
                        _blockReason = null;
                        ConnectService();
                    }
                    break;
                case Retry:
                    _retryPending = false;
                    ConnectService();
                    break;
                case ServiceConnected connected:
                    _connecting = false;
                    if (_blockReason is not null || _hello is null)
                    {
                        connected.Service.Tcp.Dispose();
                        break;
                    }
                    _service = connected.Service;
                    _lastError = null;
                    _refusedByService = false;
                    _ = ReadServiceAsync(connected.Service);
                    SendHello();
                    break;
                case ServiceSaid said when said.Service == _service:
                    if (Parse(said.Line) is { } status)
                    {
                        _refusedByService = status["holder"] is JsonValue holder && holder.TryGetValue(out bool holds) && !holds;
                        Tell(said.Line);
                    }
                    break;
                case ServiceGone gone when gone.Service == _service || gone.Service is null:
                    _connecting = false;
                    CloseService();
                    if (_blockReason is null)
                    {
                        ServiceFailed(gone.Why);
                    }
                    break;
            }
            return null;
        }

        private string? HandleClient(string text)
        {
            var message = Parse(text);
            // Only what the service knows goes on, written anew: nothing a
            // client puts in a message can become a second one.
            var type = Text(message?["type"]);
            if (message is null || Number(message["seq"]) is not { } seq || type is not ("cw_hello" or "cw" or "cw_hb" or "cw_bye"))
            {
                AppLog.Write("hub: cw key: a message ignored");
                return null;
            }
            _seq = seq;
            switch (type)
            {
                case "cw_bye":
                    return "bye";
                case "cw_hello":
                    _hello = message;
                    if (_blockReason is { } reason)
                    {
                        Tell(Status(reason));
                    }
                    else if (_service is not null)
                    {
                        SendHello();
                    }
                    else
                    {
                        ConnectService();
                    }
                    return null;
                default:
                    // Dropped without a service: a key held while it connects
                    // never keys, the service waits for a fresh press.
                    if (_service is { } service && !service.Send(message.ToJsonString()))
                    {
                        CloseService();
                        ServiceFailed("the connection broke");
                    }
                    return null;
            }
        }

        private static JsonObject? Parse(string text)
        {
            try
            {
                return JsonNode.Parse(text) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
        private static uint? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue(out uint number) ? number : null;

        /// Again after every (re)connect, with the client's own count, which the
        /// service follows from there.
        private void SendHello()
        {
            var hello = (JsonObject)_hello!.DeepClone();
            hello["seq"] = _seq;
            hello["id"] = $"{Text(hello["id"]) ?? "?"} through the hub ({address})";
            _service!.Send(hello.ToJsonString());
        }

        private void ConnectService()
        {
            if (_hello is null || _blockReason is not null || _service is not null || _connecting || _retryPending)
            {
                return;
            }
            if (relay._keyingService() is not { } target)
            {
                Tell(Status("This hub can't key CW: its radio isn't on a computer with the keying service"));
                return;
            }
            _connecting = true;
            _ = ConnectAsync(target.Host, target.Port);
        }

        private async Task ConnectAsync(string host, int port)
        {
            var tcp = new TcpClient { NoDelay = true, SendTimeout = 500 };
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_done.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(5));
                await tcp.ConnectAsync(host, port, limit.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                tcp.Dispose();
                _events.Writer.TryWrite(new ServiceGone(null, ex is SocketException ? ex.Message : "no answer"));
                return;
            }
            if (!_events.Writer.TryWrite(new ServiceConnected(new Service(tcp))))
            {
                tcp.Dispose();
            }
        }

        private void ServiceFailed(string why)
        {
            if (!_refusedByService)
            {
                // Its own refusal says more than the closed connection after it.
                var error = $"The hub can't reach the radio's keying service: {why}";
                if (error != _lastError)
                {
                    _lastError = error;
                    AppLog.Write($"hub: cw key: {error}");
                }
                Tell(Status(error, error));
            }
            if (!_retryPending)
            {
                _retryPending = true;
                _ = Task.Delay(relay._retry, _done.Token).ContinueWith(_ => _events.Writer.TryWrite(new Retry()), TaskContinuationOptions.OnlyOnRanToCompletion);
            }
        }

        /// cw_bye and the closed connection each key up at once.
        private void CloseService()
        {
            if (_service is not { } service)
            {
                return;
            }
            _service = null;
            service.Send(new JsonObject { ["type"] = "cw_bye", ["seq"] = _seq }.ToJsonString());
            service.Tcp.Dispose();
        }

        private void Tell(string status) => _statuses.Writer.TryWrite(status);

        private async Task ReadServiceAsync(Service service)
        {
            var why = "it closed the connection";
            try
            {
                using var reader = new StreamReader(service.Tcp.GetStream(), Encoding.UTF8);
                while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    _events.Writer.TryWrite(new ServiceSaid(service, line));
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                why = ex.Message;
            }
            _events.Writer.TryWrite(new ServiceGone(service, why));
        }

        private async Task ReceiveAsync()
        {
            var buffer = new byte[MaxMessageBytes];
            var why = "disconnected";
            try
            {
                while (true)
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(_done.Token);
                    limit.CancelAfter(ClientSilence);
                    var count = 0;
                    ValueWebSocketReceiveResult result;
                    do
                    {
                        if (count == buffer.Length)
                        {
                            why = "a message was too long";
                            return;
                        }
                        result = await socket.ReceiveAsync(buffer.AsMemory(count), limit.Token).ConfigureAwait(false);
                        count += result.Count;
                    }
                    while (!result.EndOfMessage);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }
                    _events.Writer.TryWrite(new FromClient(Encoding.UTF8.GetString(buffer, 0, count)));
                }
            }
            catch (OperationCanceledException)
            {
                why = "nothing from the client";
            }
            catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException)
            {
            }
            finally
            {
                End(why);
            }
        }

        private async Task SendStatusesAsync()
        {
            try
            {
                await foreach (var status in _statuses.Reader.ReadAllAsync(_done.Token).ConfigureAwait(false))
                {
                    await socket.SendAsync(Encoding.UTF8.GetBytes(status), WebSocketMessageType.Text, true, _done.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }
    }
}
