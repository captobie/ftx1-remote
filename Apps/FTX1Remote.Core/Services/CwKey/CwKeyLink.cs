using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace FTX1RemoteWindows.Services.CwKey;

/// How <see cref="CwRemoteKeyingDriver"/>'s messages travel; one connection each.
internal interface ICwKeyLink : IDisposable
{
    Task ConnectAsync(CancellationToken cancellationToken);
    /// One JSON message. Throws if the connection is gone.
    void Send(string message);
    /// The last message, then the end of the connection.
    void Finish(string message);
    /// Null once the other end has closed it.
    Task<string?> ReadAsync();
}

/// The hub doesn't take a CW key: an older one, or a Mac.
internal sealed class CwKeyNotSupportedException() : Exception(Loc.S("cwRemoteKeyingDriver.hubTooOld"));

/// To the keying service next to the radio (ftx1-cwkey.py): a line of JSON each.
internal sealed class CwKeyTcpLink(string host, int port) : ICwKeyLink
{
    private readonly TcpClient _client = new() { NoDelay = true, SendTimeout = 1000 };
    private readonly List<byte> _pending = [];
    private NetworkStream? _stream;

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        await _client.ConnectAsync(host, port, cancellationToken);
        _stream = _client.GetStream();
    }

    public void Send(string message) => _stream!.Write(Encoding.UTF8.GetBytes(message + "\n"));

    public void Finish(string message)
    {
        Send(message);
        _client.Client.Shutdown(SocketShutdown.Send);
    }

    public async Task<string?> ReadAsync()
    {
        var buffer = new byte[4096];
        while (true)
        {
            if (_pending.IndexOf((byte)'\n') is >= 0 and var newline)
            {
                var line = Encoding.UTF8.GetString(_pending.GetRange(0, newline).ToArray());
                _pending.RemoveRange(0, newline + 1);
                return line;
            }
            if (_pending.Count > 4096)
            {
                _pending.Clear();
            }
            var count = await _stream!.ReadAsync(buffer);
            if (count == 0)
            {
                return null;
            }
            _pending.AddRange(buffer.AsSpan(0, count));
        }
    }

    public void Dispose() => _client.Dispose();
}

/// To a hub (HubCwKeyRelay): a WebSocket of its own, a message each.
internal sealed class CwKeyHubLink(string host, int port) : ICwKeyLink
{
    /// A hub answers the first message at once; a Mac, which has no such path, never does.
    private static readonly TimeSpan AnswerLimit = TimeSpan.FromSeconds(5);
    /// Each message on its own takes a few ms; the hub's keying service unkeys long
    /// before a connection this stuck is given up.
    private static readonly TimeSpan FinishLimit = TimeSpan.FromMilliseconds(500);

    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _closed = new();
    private readonly Channel<byte[]> _outbox = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private Task _sending = Task.CompletedTask;
    private bool _answered;

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        _socket.Options.Proxy = null;
        _socket.Options.CollectHttpResponseDetails = true;
        try
        {
            await _socket.ConnectAsync(new UriBuilder("ws", host, port, Hub.HubCwKeyRelay.Path).Uri, cancellationToken);
        }
        catch (WebSocketException) when (_socket.HttpStatusCode is not (0 or HttpStatusCode.Forbidden))
        {
            throw new CwKeyNotSupportedException();
        }
        _sending = SendLoopAsync();
    }

    public void Send(string message)
    {
        if (!_outbox.Writer.TryWrite(Encoding.UTF8.GetBytes(message)))
        {
            throw new IOException(Loc.S("cwRemoteKeyingDriver.hubClosedThe"));
        }
    }

    public void Finish(string message)
    {
        _outbox.Writer.TryWrite(Encoding.UTF8.GetBytes(message));
        _outbox.Writer.TryComplete();
        _sending.Wait(FinishLimit);
    }

    private async Task SendLoopAsync()
    {
        try
        {
            await foreach (var message in _outbox.Reader.ReadAllAsync(_closed.Token).ConfigureAwait(false))
            {
                await _socket.SendAsync(message, WebSocketMessageType.Text, true, _closed.Token).ConfigureAwait(false);
            }
            await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, _closed.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            _outbox.Writer.TryComplete();
            _socket.Abort();   // the reader says so
        }
    }

    public async Task<string?> ReadAsync()
    {
        var buffer = new byte[4096];
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        if (!_answered)
        {
            limit.CancelAfter(AnswerLimit);
        }
        var length = 0;
        ValueWebSocketReceiveResult part;
        try
        {
            do
            {
                if (length == buffer.Length)
                {
                    throw new CwKeyNotSupportedException();
                }
                part = await _socket.ReceiveAsync(buffer.AsMemory(length), limit.Token);
                length += part.Count;
            }
            while (!part.EndOfMessage);
        }
        catch (OperationCanceledException) when (!_closed.IsCancellationRequested)
        {
            throw new CwKeyNotSupportedException();
        }
        if (part.MessageType == WebSocketMessageType.Close)
        {
            return null;
        }
        var text = Encoding.UTF8.GetString(buffer, 0, length);
        if (!_answered && CwKeyWire.ParseStatus(text) is null)
        {
            throw new CwKeyNotSupportedException();   // state or sound: it took this for an iPad
        }
        _answered = true;
        return text;
    }

    public void Dispose()
    {
        _closed.Cancel();
        _outbox.Writer.TryComplete();
        _socket.Dispose();
    }
}
