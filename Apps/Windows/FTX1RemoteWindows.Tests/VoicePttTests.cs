using System.Net;
using System.Net.Sockets;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// PTT with the computer's microphone, against the fake radio and a stand-in for the
/// transmit audio script.
public class VoicePttTests
{
    /// Speaks a steady level every 20 ms, on a thread of its own.
    private sealed class FakeMicrophone : IMicrophone
    {
        private Timer? _timer;
        private Action<string>? _onFailed;
        public string? Refuses;
        public volatile bool Mute;
        public int Starts;
        public bool IsRunning => _timer is not null;

        public void Start(Action<float[], int> onSamples, Action<string> onFailed)
        {
            Starts++;
            if (Refuses is not null)
            {
                throw new InvalidOperationException(Refuses);
            }
            _onFailed = onFailed;
            var oneAtATime = new object();
            _timer = new Timer(_ =>
            {
                // A real one delivers from a single thread; a timer doesn't wait for
                // its last callback on a busy computer.
                lock (oneAtATime)
                {
                    if (!Mute)
                    {
                        onSamples(Enumerable.Repeat(0.5f, 960).ToArray(), 48_000);
                    }
                }
            }, null, 0, 20);
        }

        public void Fail(string why) => _onFailed!(why);

        public void Stop()
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    /// Takes the audio in; says when a transmission is over.
    internal sealed class FakeTxAudio : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<byte> _received = [];
        private TcpClient? _client;
        public int Connections;
        public int Ended;

        public FakeTxAudio()
        {
            _listener.Start();
            _ = ServeAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public short[] Samples
        {
            get
            {
                lock (_received)
                {
                    var bytes = _received.ToArray();
                    return Enumerable.Range(0, bytes.Length / 2).Select(i => BitConverter.ToInt16(bytes, i * 2)).ToArray();
                }
            }
        }

        public bool HearsVoice => Samples.Any(s => s > 10_000);

        private async Task ServeAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    _client = client;
                    Interlocked.Increment(ref Connections);
                    var buffer = new byte[4096];
                    try
                    {
                        while (await client.GetStream().ReadAsync(buffer) is > 0 and var read)
                        {
                            lock (_received)
                            {
                                _received.AddRange(buffer.AsSpan(0, read));
                            }
                        }
                    }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                    {
                    }
                    Interlocked.Increment(ref Ended);
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException)
            {
            }
        }

        public void Drop() => _client!.Client.Close(0);

        public void Dispose() => _listener.Dispose();
    }

    private sealed class Bench
    {
        public required RigSession Session { get; init; }
        public required FakeRigctld Server { get; init; }
        public required FakeTxAudio Audio { get; init; }
        public required VoicePtt Ptt { get; init; }
        public required FakeMicrophone Microphone { get; init; }
        public bool Enabled = true;
        public bool UsesMicrophone = true;
        public List<string> Messages { get; } = [];
        public List<bool> Active { get; } = [];

        public async Task<bool> IsKeyedAsync() => await Session.Client!.GetPttAsync();
        public bool SaysPtt(bool on) => Server.Since(0).Contains($"T currVFO {(on ? 1 : 0)}");
    }

    private static async Task RunAsync(Func<Bench, Task> test, int? audioPort = null)
    {
        using var server = new FakeRigctld();
        using var audio = new FakeTxAudio();
        using var context = new SingleThreadContext("voice PTT test");
        await context.InvokeAsync(async () =>
        {
            using var session = new RigSession(new RigSessionOptions { SlowPollEvery = () => 1, PollIntervalMs = () => 50 });
            Bench? bench = null;
            var microphone = new FakeMicrophone();
            var ptt = new VoicePtt(session, microphone, () => bench!.UsesMicrophone, () =>
            {
                var link = new RemoteTxAudioClient("127.0.0.1", audioPort ?? audio.Port);
                link.Start();
                return (link, null);
            });
            bench = new Bench { Session = session, Server = server, Audio = audio, Ptt = ptt, Microphone = microphone };
            session.Options.TransmitEnabled = () => bench.Enabled;
            ptt.Message += bench.Messages.Add;
            ptt.ActiveChanged += () => bench.Active.Add(ptt.IsActive);
            var client = new RigctldClient("127.0.0.1", server.Port);
            await client.ConnectAsync();
            session.Attach(client);
            await session.PollOnceAsync();
            await session.SetMainFrequencyAsync(14_250_000);
            await client.SetModeAsync(RigMode.Usb);
            await session.PollOnceAsync();
            await client.SendRawFireAndForgetAsync("EX0101131");
            session.StartPolling();
            await test(bench);
            Assert.False(microphone.IsRunning);
            Assert.False(ptt.IsActive);
        }).WaitAsync(TimeSpan.FromSeconds(40));
    }

    private static async Task UntilAsync(Func<bool> done, string what)
    {
        for (var i = 0; !done(); i++)
        {
            Assert.True(i < 1000, "waited 10 s for " + what);
            await Task.Delay(10);
        }
    }

    [Fact]
    public Task KeysThenSendsTheMicrophoneThenUnkeys() => RunAsync(async b =>
    {
        await b.Ptt.PressAsync();
        Assert.True(await b.IsKeyedAsync());
        Assert.Equal([true], b.Active);
        await UntilAsync(() => b.Audio.HearsVoice, "the voice");
        await b.Ptt.ReleaseAsync();
        Assert.False(await b.IsKeyedAsync());
        Assert.Equal([true, false], b.Active);
        await UntilAsync(() => b.Audio.Ended == 1, "the end of the audio");
        Assert.Empty(b.Messages);
    });

    [Fact]
    public Task NothingIsKeyedBeforeTheMicrophoneDelivers() => RunAsync(async b =>
    {
        b.Microphone.Mute = true;
        var pressing = b.Ptt.PressAsync();
        await Task.Delay(300);
        Assert.False(b.SaysPtt(on: true));
        Assert.Equal(0, b.Audio.Connections);
        b.Microphone.Mute = false;
        await pressing;
        Assert.True(await b.IsKeyedAsync());
        await b.Ptt.ReleaseAsync();
    });

    [Fact]
    public Task LettingGoBeforeThatKeysNothing() => RunAsync(async b =>
    {
        b.Microphone.Mute = true;
        var pressing = b.Ptt.PressAsync();
        await b.Ptt.ReleaseAsync();
        b.Microphone.Mute = false;
        await pressing;
        Assert.False(b.SaysPtt(on: true));
        Assert.Equal(0, b.Audio.Connections);
    });

    [Fact]
    public Task AMicrophoneThatCantStartKeysNothingAndSaysWhy() => RunAsync(async b =>
    {
        b.Microphone.Refuses = "no microphone";
        await b.Ptt.PressAsync();
        Assert.Equal(["no microphone"], b.Messages);
        await b.Ptt.ReleaseAsync();
        Assert.False(b.SaysPtt(on: true));
    });

    [Fact]
    public async Task NoAudioServiceKeysNothingAndSaysWhy()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var free = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        await RunAsync(async b =>
        {
            await b.Ptt.PressAsync();
            Assert.Single(b.Messages);
            await b.Ptt.ReleaseAsync();
            Assert.False(b.SaysPtt(on: true));
        }, free);
    }

    [Fact]
    public Task ALockedTransmitterNeverStartsTheMicrophone() => RunAsync(async b =>
    {
        b.Enabled = false;
        await b.Ptt.PressAsync();
        await b.Ptt.ReleaseAsync();
        Assert.Equal(0, b.Microphone.Starts);
        Assert.False(b.SaysPtt(on: true));
    });

    [Fact]
    public Task WithTheRadiosOwnMicrophoneItOnlyKeys() => RunAsync(async b =>
    {
        b.UsesMicrophone = false;
        await b.Ptt.PressAsync();
        Assert.True(await b.IsKeyedAsync());
        await b.Ptt.ReleaseAsync();
        Assert.False(await b.IsKeyedAsync());
        Assert.Equal(0, b.Microphone.Starts);
    });

    [Theory]
    [InlineData("microphone fails")]
    [InlineData("microphone goes quiet")]
    [InlineData("audio link drops")]
    [InlineData("unkeyed at the radio")]
    [InlineData("locked")]
    public Task WhatEndsATransmissionUnkeysTheRadio(string cause) => RunAsync(async b =>
    {
        await b.Ptt.PressAsync();
        await UntilAsync(() => b.Audio.HearsVoice && b.Session.State.Ptt, "the voice");
        switch (cause)
        {
            case "microphone fails": b.Microphone.Fail("unplugged"); break;
            case "microphone goes quiet": b.Microphone.Mute = true; break;
            case "audio link drops": b.Audio.Drop(); break;
            case "unkeyed at the radio": await b.Session.Client!.SetPttAsync(false); break;
            case "locked":
                b.Enabled = false;
                await b.Session.TransmitEnabledChangedAsync(false);
                break;
        }
        await UntilAsync(() => !b.Ptt.IsActive && !b.Session.PttHeld, "the end");
        await UntilAsync(() => !b.Session.State.Ptt, "the radio to be unkeyed");
        Assert.False(await b.IsKeyedAsync());
        if (cause != "locked")
        {
            await UntilAsync(() => b.Messages.Count > 0, "the reason");
        }
        // Still held: it doesn't start again by itself.
        await Task.Delay(200);
        Assert.False(await b.IsKeyedAsync());
        await b.Ptt.ReleaseAsync();
    });

    [Fact]
    public Task PressedAgainDuringTheTailItStaysKeyed() => RunAsync(async b =>
    {
        await b.Ptt.PressAsync();
        await UntilAsync(() => b.Audio.HearsVoice, "the voice");
        var releasing = b.Ptt.ReleaseAsync();
        await b.Ptt.PressAsync();
        await releasing;
        await Task.Delay(500);
        Assert.True(await b.IsKeyedAsync());
        Assert.Equal(1, b.Microphone.Starts);
        // During the play-out: a new transmission, and the old release doesn't end it.
        releasing = b.Ptt.ReleaseAsync();
        await Task.Delay(200);
        await b.Ptt.PressAsync();
        await releasing;
        await Task.Delay(400);
        Assert.True(await b.IsKeyedAsync());
        Assert.Equal(2, b.Microphone.Starts);
        await b.Ptt.ReleaseAsync();
        Assert.False(await b.IsKeyedAsync());
    });

    [Fact]
    public Task SomeoneElsesTransmissionIsLeftAloneUntilTheRelease() => RunAsync(async b =>
    {
        await b.Session.Client!.SetPttAsync(true);
        await UntilAsync(() => b.Session.State.Ptt, "the poll");
        await b.Ptt.PressAsync();
        Assert.Equal(0, b.Microphone.Starts);
        Assert.Equal([Loc.S("digiLink.alreadyTransmitting")], b.Messages);
        await b.Ptt.ReleaseAsync();
        Assert.False(await b.IsKeyedAsync());
    });

    [Fact]
    public Task AnotherModSourceIsWarnedAbout() => RunAsync(async b =>
    {
        await b.Session.Client!.SendRawFireAndForgetAsync("EX0101130");
        await b.Ptt.PressAsync();
        Assert.Equal([Loc.F("voicePtt.modSourceWarning", "SSB", "MIC")], b.Messages);
        await b.Ptt.ReleaseAsync();
    });

    /// rigctld goes away while keyed: the unkey can't get through, and is sent as
    /// soon as it is back.
    [Fact]
    public Task AnUnkeyThatFailedIsSentOnceTheLinkIsBack() => RunAsync(async b =>
    {
        await b.Ptt.PressAsync();
        await UntilAsync(() => b.Session.State.Ptt, "the poll");
        b.Server.RigSilent = true;
        await b.Ptt.ReleaseAsync();
        b.Server.RigSilent = false;
        await UntilAsync(() => !b.Session.State.Ptt, "the unkey");
        Assert.False(await b.IsKeyedAsync());
    });
}
