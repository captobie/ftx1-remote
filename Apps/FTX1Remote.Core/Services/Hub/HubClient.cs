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
    /// An older hub never answers.
    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(10);
    /// Writing a keyer memory takes the radio up to 3 s.
    private static readonly TimeSpan KeyerLimit = TimeSpan.FromSeconds(15);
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
    /// On the creating context only.
    private readonly Dictionary<(int, int, int), TaskCompletionSource<string?>> _reads = [];
    private readonly Dictionary<int, TaskCompletionSource<CwKeyerReplyWire>> _keyerAsks = [];
    private int _keyerAsk;

    public string Host => host;

    /// The hub's state; one that the next overtook on the way isn't reported.
    public event Action<RigStateWire>? StateReceived;

    /// A try to connect failed, or the connection was lost. It is tried again.
    public event Action<Exception>? Failed;

    /// Receive audio of MAIN or SUB (true): 8 kHz mono Int16LE. On the network's thread;
    /// the memory is only valid during the call.
    public event Action<bool, ReadOnlyMemory<byte>>? AudioReceived;

    /// The hub's memory list and its APRS history, each whole.
    public event Action<MemoryListPushWire>? MemoryListReceived;
    public event Action<AprsListPushWire>? AprsListReceived;

    /// The hub didn't carry a command out. Only ftx1-hub and the Windows app say so.
    public event Action<CommandRefusedWire>? Refused;

    public void Start() => _running = Task.Run(RunAsync);

    /// False while there is no connection to send it on.
    public bool Send(RigCommand command) => Write(RigCommandWire.Serialize(command));

    private bool Write(string json) => _outbox?.Writer.TryWrite(Encoding.UTF8.GetBytes(json)) == true;

    /// Transmit audio, 8 kHz mono Int16LE, in order with the commands. From any thread.
    /// The hub takes it only from the client that keyed the radio.
    public bool SendAudio(ReadOnlySpan<byte> pcm)
    {
        if (_outbox is not { } outbox)
        {
            return false;
        }
        // Behind a stuck network it would only be heard late.
        if (Volatile.Read(ref _waitingAudio) >= MaxWaitingAudio)
        {
            return false;
        }
        var frame = new byte[pcm.Length + 1];
        frame[0] = RigCommandWire.TxAudioTag;
        pcm.CopyTo(frame.AsSpan(1));
        Interlocked.Increment(ref _waitingAudio);
        if (outbox.Writer.TryWrite(frame))
        {
            return true;
        }
        Interlocked.Decrement(ref _waitingAudio);
        return false;
    }

    private const int MaxWaitingAudio = 50;
    private int _waitingAudio;

    /// Asks the hub's CW keyer. Throws with a readable reason when it refuses, never
    /// answers, or the connection drops.
    public async Task<CwKeyerReplyWire> AskKeyerAsync(CwKeyerRequestWire request)
    {
        request.Id = ++_keyerAsk;
        var answer = new TaskCompletionSource<CwKeyerReplyWire>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Write(HubWire.Serialize(request)))
        {
            throw new IOException(Loc.S("connection.connectionLost"));
        }
        _keyerAsks[request.Id] = answer;
        try
        {
            var reply = await answer.Task.WaitAsync(KeyerLimit);
            return reply.Error is null && reply.ErrorCode is null ? reply : throw new InvalidOperationException(reply.ErrorCode switch
            {
                CwKeyerReplyWire.NotConnectedCode => Loc.S("hubClient.hubHasNoRadio"),
                CwKeyerReplyWire.NotHolderCode => Loc.F("hubClient.refused", KeyerHolder(reply)),
                _ => Loc.F("hubClient.refused", reply.Error ?? reply.ErrorCode),
            });
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException(Loc.S("hubClient.noAnswer"));
        }
        finally
        {
            _keyerAsks.Remove(request.Id);
        }
    }

    /// Gives the keyer back; the answer says nothing.
    public void ReleaseKeyer() => Write(HubWire.Serialize(new CwKeyerRequestWire { Id = ++_keyerAsk, Action = CwKeyerRequestWire.ReleaseAction }));

    /// Who has the keyer, for "Waiting: …".
    public static string KeyerHolder(CwKeyerReplyWire reply) => reply.BusyCode switch
    {
        CwKeyerReplyWire.MacWindowCode => Loc.S("hubClient.keyerMacWindow"),
        null when reply.Busy is { } text => text,
        _ => Loc.S("hubClient.keyerOtherDevice"),
    };

    /// A Deep Settings item's raw value from the hub's radio; null if that doesn't answer
    /// with one. Throws without a connection, when it drops, or when the hub never answers.
    public async Task<string?> ReadMenuItemAsync(int p1, int p2, int p3)
    {
        // The answer names the item, not the question: two for one item share it.
        if (!_reads.TryGetValue((p1, p2, p3), out var read))
        {
            read = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!Write(HubWire.Serialize(new MenuItemReadRequestWire { P1 = p1, P2 = p2, P3 = p3 })))
            {
                throw new IOException("Not connected to the hub.");
            }
            _reads[(p1, p2, p3)] = read;
        }
        try
        {
            return await read.Task.WaitAsync(ReadLimit);
        }
        finally
        {
            if (_reads.TryGetValue((p1, p2, p3), out var waiting) && waiting == read)
            {
                _reads.Remove((p1, p2, p3));
            }
        }
    }

    private void EndReads()
    {
        foreach (var read in _reads.Values.ToList())
        {
            read.TrySetException(new IOException("The connection to the hub was lost."));
        }
        _reads.Clear();
        foreach (var ask in _keyerAsks.Values.ToList())
        {
            ask.TrySetException(new IOException(Loc.S("connection.connectionLost")));
        }
        _keyerAsks.Clear();
    }

    /// Sends what is still waiting, then disconnects.
    public async Task StopAsync()
    {
        _stopped = true;
        EndReads();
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
            Report(() =>
            {
                EndReads();
                Failed?.Invoke(why);
            });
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
        Volatile.Write(ref _waitingAudio, 0);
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
                if (message[0] == RigCommandWire.TxAudioTag)
                {
                    Interlocked.Decrement(ref _waitingAudio);
                }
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

    private void Tell<T>(JsonElement message, Action<T>? received)
    {
        if (message.Deserialize<T>(HubWire.JsonOptions) is { } content)
        {
            Report(() => received?.Invoke(content));
        }
    }

    /// One JSON message; true for a state. Kinds it doesn't know are left alone.
    private bool Read(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var message = JsonDocument.Parse(json);
            var root = message.RootElement;
            switch (root.TryGetProperty("type", out var type) ? type.GetString() : null)
            {
                case "state":
                    break;
                case "memory_list":
                    Tell(root, MemoryListReceived);
                    return false;
                case "aprs_list":
                    Tell(root, AprsListReceived);
                    return false;
                case CommandRefusedWire.TypeName:
                    Tell(root, Refused);
                    return false;
                case "cw_keyer_reply":
                    Tell<CwKeyerReplyWire>(root, reply => _keyerAsks.GetValueOrDefault(reply.Id)?.TrySetResult(reply));
                    return false;
                case "menu_item":
                    Tell<MenuItemPushWire>(root, item => _reads.GetValueOrDefault((item.P1, item.P2, item.P3))?.TrySetResult(item.Value));
                    return false;
                default:
                    return false;
            }
            if (root.GetProperty("state").Deserialize<RigStateWire>(HubWire.JsonOptions) is not { } state)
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
