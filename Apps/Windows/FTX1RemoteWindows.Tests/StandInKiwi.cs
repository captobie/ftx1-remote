using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FTX1RemoteWindows.Tests;

/// A KiwiSDR for the tests, which never take a channel of a real one: its two WebSocket
/// streams on the loopback, a steady tone as sound and rows with one carrier in noise.
internal sealed class StandInKiwi : IAsyncDisposable
{
    public const double Rate = 11998.9;
    private const int BandwidthHz = 30_000_000, Bins = 1024, ZoomMax = 14;

    private readonly WebApplication _app;
    private readonly List<string> _sound = [], _view = [];
    private readonly List<WebSocket> _open = [];

    /// Of the tone, 0…1.
    public volatile float Level = 0.3f;
    /// Sent once in place of the tone, at Rate, then a little noise.
    public volatile float[]? Signal = null;
    /// Its station labels, as its "mkr" list goes on after the head.
    public volatile string Labels = "";
    public string Password = "";
    public volatile bool Full = false;
    /// Where the rows have their carrier.
    public volatile int CarrierHz = 14_075_000;
    /// As the meter counts: dBm + 127, in tenths.
    public volatile int Smeter = 1270 - 670;   // −67 dBm
    public int SoundStreams;
    public string Host { get; private set; } = "";

    private StandInKiwi(WebApplication app) => _app = app;

    /// What was asked of the sound stream, and of the waterfall's.
    public List<string> Sound { get { lock (_sound) return [.. _sound]; } }
    public List<string> View { get { lock (_view) return [.. _view]; } }
    /// The last "SET mod=…".
    public string? Tuned => Sound.LastOrDefault(command => command.StartsWith("SET mod=", StringComparison.Ordinal));
    /// Streams still open.
    public int Open { get { lock (_open) return _open.Count; } }

    public static async Task<StandInKiwi> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        var kiwi = new StandInKiwi(app);
        app.UseWebSockets();
        app.Run(async context =>
        {
            if (context.Request.Path == "/status")
            {
                await context.Response.WriteAsync($"users={(kiwi.Full ? 4 : 0)}\nusers_max=4\n");
                return;
            }
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            lock (kiwi._open)
            {
                kiwi._open.Add(socket);
            }
            try
            {
                await kiwi.ServeAsync(socket, context.Request.Path.Value!.EndsWith("/SND", StringComparison.Ordinal), context.RequestAborted);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException)
            {
                // The client went away.
            }
            lock (kiwi._open)
            {
                kiwi._open.Remove(socket);
            }
        });
        await app.StartAsync();
        kiwi.Host = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()["http://".Length..];
        return kiwi;
    }

    private async Task ServeAsync(WebSocket socket, bool sound, CancellationToken stop)
    {
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var sending = Task.CompletedTask;
        var commands = sound ? _sound : _view;
        var buffer = new byte[4096];
        var (zoom, start) = (0, 0);
        using var turn = new SemaphoreSlim(1);
        try
        {
            while (await socket.ReceiveAsync(buffer, stop) is { MessageType: not WebSocketMessageType.Close } received)
            {
                var command = Encoding.UTF8.GetString(buffer, 0, received.Count);
                lock (commands)
                {
                    commands.Add(command);
                }
                if (command.StartsWith("SET auth", StringComparison.Ordinal))
                {
                    var allowed = command == "SET auth t=kiwi p=" + Password && !Full;
                    await SayAsync($"badp={(allowed ? 0 : 1)}");
                    if (!allowed)
                    {
                        break;
                    }
                    if (sound)
                    {
                        Interlocked.Increment(ref SoundStreams);
                        await SayAsync("audio_rate=12000");
                        await SayAsync("sample_rate=" + Rate.ToString(CultureInfo.InvariantCulture));
                        sending = SendSoundAsync();
                    }
                    else
                    {
                        await SayAsync($"bandwidth={BandwidthHz} wf_fft_size={Bins} zoom_max={ZoomMax} wf_cal=-13 wf_setup");
                        sending = SendRowsAsync();
                    }
                }
                else if (command.StartsWith("SET zoom=", StringComparison.Ordinal))
                {
                    var values = command.Split(' ').Skip(1).Select(pair => int.Parse(pair.Split('=')[1], CultureInfo.InvariantCulture)).ToArray();
                    (zoom, start) = (values[0], values[1]);
                }
                else if (command.StartsWith("SET MARKER", StringComparison.Ordinal))
                {
                    await SayAsync("""mkr=[{"t":4}""" + Labels + "]");
                }
            }
        }
        finally
        {
            ended.Cancel();
            try
            {
                await sending;
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException)
            {
            }
        }
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);

        Task SayAsync(string text) => SendAsync(Encoding.UTF8.GetBytes("MSG " + text));
        async Task SendAsync(byte[] frame)
        {
            // One at a time: the labels are asked for while rows go out.
            await turn.WaitAsync(ended.Token);
            try
            {
                await socket.SendAsync(frame, WebSocketMessageType.Binary, true, ended.Token);
            }
            finally
            {
                turn.Release();
            }
        }

        async Task SendSoundAsync()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var noise = new Random(1);
            float[]? playing = null;
            var at = 0;
            for (uint number = 0; ; number++)
            {
                if (Signal is { } signal && signal != playing)
                {
                    (playing, at) = (signal, 0);
                }
                var frame = new byte[10 + 512 * 2];
                "SND"u8.CopyTo(frame);
                BitConverter.TryWriteBytes(frame.AsSpan(4), number);
                (frame[8], frame[9]) = ((byte)(Smeter >> 8), (byte)Smeter);
                for (var i = 0; i < 512; i++)
                {
                    var wave = playing is null ? Level * Math.Sin(2 * Math.PI * 1000 * (number * 512.0 + i) / Rate)
                        : at < playing.Length ? playing[at++] : 0;
                    if (wave == 0)
                    {
                        // No receiver is ever quite silent, and a CW decoder takes its floor from that.
                        wave = 0.04 * noise.NextDouble() - 0.02;
                    }
                    var sample = (short)(wave * 32767);
                    (frame[10 + 2 * i], frame[11 + 2 * i]) = ((byte)(sample >> 8), (byte)sample);
                }
                await SendAsync(frame);
                var ahead = (number + 1) * 512 / Rate * 1000 - clock.ElapsedMilliseconds;
                if (ahead > 0)
                {
                    await Task.Delay((int)ahead, ended.Token);
                }
            }
        }

        async Task SendRowsAsync()
        {
            var noise = new Random(1);
            for (uint number = 0; ; number++)
            {
                var frame = new byte[16 + Bins];
                "W/F"u8.CopyTo(frame);
                var (rowZoom, rowStart) = (zoom, start);
                BitConverter.TryWriteBytes(frame.AsSpan(4), rowStart);
                BitConverter.TryWriteBytes(frame.AsSpan(8), rowZoom);
                BitConverter.TryWriteBytes(frame.AsSpan(12), number);
                for (var i = 0; i < Bins; i++)
                {
                    frame[16 + i] = (byte)(140 + noise.Next(12));
                }
                var carrier = ((double)CarrierHz / BandwidthHz * (Bins << ZoomMax) - rowStart) / (1 << (ZoomMax - rowZoom));
                for (var i = Math.Max(0, (int)carrier - 1); i <= carrier + 1 && i < Bins; i++)
                {
                    frame[16 + i] = 200;
                }
                await SendAsync(frame);
                await Task.Delay(50, ended.Token);
            }
        }
    }

    /// As when its power goes.
    public void Drop()
    {
        lock (_open)
        {
            _open.ForEach(socket => socket.Abort());
        }
    }

    public async ValueTask DisposeAsync()
    {
        Drop();
        await _app.DisposeAsync();
    }
}
