using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace FTX1RemoteWindows.Services.Hub;

/// The other end of <see cref="HubServer"/>, or of the Mac's: what the iPad's
/// RigWebSocketClient is. Connects by itself and again after every drop, until stopped.
///
/// Commands go out in the order they were given. What a dropped connection hadn't sent
/// yet is forgotten: a key or a frequency from before a drop mustn't arrive after it.
///
/// Events come on the creating SynchronizationContext, but for <see cref="AudioReceived"/>.
public sealed class HubClient(string host, int port, TimeSpan retry) : IAsyncDisposable
{
    private static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(5);
    /// Every hub sends its state at once to whoever connects.
    private static readonly TimeSpan FirstStateLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(1);
    private const int MaxMessageBytes = 32 * 1024 * 1024;

    private readonly SynchronizationContext _context = SynchronizationContext.Current
        ?? throw new InvalidOperationException("A HubClient reports to a SynchronizationContext.");
    private readonly CancellationTokenSource _stop = new();
    private Task _running = Task.CompletedTask;
    private volatile bool _stopped;
    private volatile Channel<byte[]>? _outbox;
    /// The newest state not reported yet.
    private RigStateWire? _newest;
    private bool _badMessageLogged;

    public string Host => host;

    /// The hub's state; one that the next overtook on the way isn't reported.
    public event Action<RigStateWire>? StateReceived;

    /// A try to connect failed, or the connection was lost. It is tried again.
    public event Action<Exception>? Failed;

    /// Receive audio of MAIN or SUB (true): 8 kHz mono Int16LE. On the network's thread;
    /// the memory is only valid during the call.
    public event Action<bool, ReadOnlyMemory<byte>>? AudioReceived;

    public void Start() => _running = Task.Run(RunAsync);

    /// False while there is no connection to send it on.
    public bool Send(RigCommand command) =>
        _outbox?.Writer.TryWrite(Encoding.UTF8.GetBytes(RigCommandWire.Serialize(command))) == true;

    /// Sends what is still waiting, then disconnects.
    public async Task StopAsync()
    {
        _stopped = true;
        _outbox?.Writer.TryComplete();
        await Task.WhenAny(_running, Task.Delay(_outbox is null ? TimeSpan.Zero : StopLimit));
        _stop.Cancel();
        await _running;
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private async Task RunAsync()
    {
        while (!_stopped)
        {
            Exception why;
            try
            {
                await ServeAsync();
                why = new IOException("The hub closed the connection.");
            }
            catch (Exception ex)
            {
                why = ex;
            }
            if (_stopped)
            {
                return;
            }
            Report(() => Failed?.Invoke(why));
            await Task.Delay(retry, _stop.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private void Report(Action action) => _context.Post(_ =>
    {
        if (!_stopped)
        {
            action();
        }
    }, null);

    /// One connection, from its start to its end.
    private async Task ServeAsync()
    {
        using var socket = new ClientWebSocket();
        socket.Options.Proxy = null;
        socket.Options.CollectHttpResponseDetails = true;
        // A network that went away without a word is noticed by the missing answers.
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(5);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(10);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        limit.CancelAfter(ConnectLimit);
        try
        {
            await socket.ConnectAsync(new UriBuilder("ws", host, port, "/").Uri, limit.Token);
        }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
        {
            throw new HubTimeoutException();
        }
        catch (WebSocketException) when (socket.HttpStatusCode == HttpStatusCode.Forbidden)
        {
            throw new HubRefusedException();
        }
        catch (WebSocketException) when (socket.HttpStatusCode != 0)
        {
            throw new NoHubException();   // some other web server
        }

        var outbox = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
        _outbox = outbox;
        if (_stopped)
        {
            outbox.Writer.TryComplete();
        }
        var sending = SendLoopAsync(socket, outbox.Reader);
        limit.CancelAfter(FirstStateLimit);
        try
        {
            await ReceiveLoopAsync(socket, limit);
        }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
        {
            throw new NoHubException();
        }
        finally
        {
            _outbox = null;
            outbox.Writer.TryComplete();
            socket.Abort();
            await sending;
        }
    }

    private async Task SendLoopAsync(ClientWebSocket socket, ChannelReader<byte[]> outbox)
    {
        try
        {
            await foreach (var message in outbox.ReadAllAsync(_stop.Token))
            {
                // Binary, as the iPad sends its JSON.
                await socket.SendAsync(message, WebSocketMessageType.Binary, true, _stop.Token);
            }
            if (socket.State == WebSocketState.Open)
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, _stop.Token);
            }
        }
        catch (Exception ex)
        {
            // The receive loop has to notice too.
            if (!_stopped)
            {
                AppLog.Write($"hub-client: send failed: {ex.Message}");
            }
            socket.Abort();
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationTokenSource limit)
    {
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var length = 0;
            ValueWebSocketReceiveResult part;
            do
            {
                if (length == buffer.Length)
                {
                    if (length >= MaxMessageBytes)
                    {
                        throw new IOException("The hub sent too large a message.");
                    }
                    Array.Resize(ref buffer, length * 2);
                }
                part = await socket.ReceiveAsync(buffer.AsMemory(length), limit.Token);
                length += part.Count;
            }
            while (!part.EndOfMessage);
            if (part.MessageType == WebSocketMessageType.Close)
            {
                return;
            }
            if (length > 0 && buffer[0] is HubAudioTags.Main or HubAudioTags.Sub)
            {
                AudioReceived?.Invoke(buffer[0] == HubAudioTags.Sub, buffer.AsMemory(1, length - 1));
            }
            else if (length > 0 && Read(buffer.AsMemory(0, length)))
            {
                limit.CancelAfter(Timeout.InfiniteTimeSpan);
            }
        }
    }

    /// One JSON message; true for a state. Kinds it doesn't know are left alone.
    private bool Read(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var message = JsonDocument.Parse(json);
            if (!message.RootElement.TryGetProperty("type", out var type) || type.GetString() != "state"
                || message.RootElement.GetProperty("state").Deserialize<RigStateWire>(HubWire.JsonOptions) is not { } state)
            {
                return false;
            }
            if (Interlocked.Exchange(ref _newest, state) is null)
            {
                Report(() =>
                {
                    if (Interlocked.Exchange(ref _newest, null) is { } newest)
                    {
                        StateReceived?.Invoke(newest);
                    }
                });
            }
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            if (!_badMessageLogged)
            {
                _badMessageLogged = true;
                AppLog.Write($"hub-client: can't read a message: {ex.Message}");
            }
            return false;
        }
    }
}

/// Nothing answered in time.
public sealed class HubTimeoutException() : Exception("The computer doesn't answer.");
/// The hub doesn't take connections from this address.
public sealed class HubRefusedException() : Exception("The hub refused the connection.");
/// Something answers on the port, but it isn't a hub.
public sealed class NoHubException() : Exception("No hub on that port.");
