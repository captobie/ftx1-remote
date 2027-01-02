using System.Net;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using FTX1Remote.Desktop.Audio;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// Enable Transmit, the license and PTT through the window. Only the fake radio is
/// keyed.
public sealed class TransmitTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;
    private readonly FakeTxAudio _audio = new();
    private readonly FakeMicrophone _microphone = new();

    public void Dispose()
    {
        _audio.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    internal sealed class FakeMicrophone : IMicrophone, IMicrophoneList
    {
        private Timer? _timer;
        public bool IsRunning => _timer is not null;
        public IReadOnlyList<AudioDevice> Devices() => [new("plughw:CARD=Headset,DEV=0", "Headset")];

        public void Start(Action<float[], int> onSamples, Action<string> onFailed)
        {
            var oneAtATime = new object();   // as from a real one's single thread
            _timer = new Timer(_ =>
            {
                lock (oneAtATime)
                {
                    onSamples(Enumerable.Repeat(0.5f, 960).ToArray(), 48_000);
                }
            }, null, 0, 20);
        }

        public void Stop()
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    internal sealed class FakeTxAudio : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        public volatile bool HearsVoice;
        public int Ended;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public FakeTxAudio()
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        using var client = await _listener.AcceptTcpClientAsync();
                        var buffer = new byte[4096];
                        while (await client.GetStream().ReadAsync(buffer) is > 0 and var read)
                        {
                            HearsVoice |= buffer.AsSpan(0, read).ContainsAnyExcept((byte)0);
                        }
                        Interlocked.Increment(ref Ended);
                    }
                }
                catch (Exception ex) when (ex is ObjectDisposedException or SocketException or IOException)
                {
                }
            });
        }

        public void Dispose() => _listener.Dispose();
    }

    private Task RunAsync(Func<MainWindow, FakeRigctld, Task> test, bool closes = true) => Ui.RunAsync(async () =>
    {
        using var server = new FakeRigctld();
        var settings = DesktopSettings.Load(Path.Combine(_folder, "settings.json"));
        settings.Host = "127.0.0.1";
        var window = new MainWindow(settings, server.Port, TimeSpan.FromMilliseconds(100), new FakeOutput(), audioPort: 9, _microphone, _audio.Port);
        window.Session.Options.PollIntervalMs = () => 50;
        window.Session.Options.SlowPollEvery = () => 2;
        window.Show();
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => window.Session.State.SubMode is not null && window.Find<Slider>("PowerSlider").IsEnabled, "the first polls");
        await window.Session.SetMainFrequencyAsync(14_250_000);
        await Ui.UntilAsync(() => window.Session.State.FrequencyHz == 14_250_000, "the frequency");
        await test(window, server);
        if (closes)
        {
            await CloseAsync(window);
        }
        Assert.False(_microphone.IsRunning);
    });

    private static async Task CloseAsync(Window window)
    {
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Close();
        await Ui.UntilAsync(() => closed, "the window to close");
    }

    private static Border Ptt(Window window) => window.Find<Border>("PttButton");
    private static Point Middle(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static void Press(Window window)
    {
        window.MouseMove(Middle(window, Ptt(window)));
        window.MouseDown(Middle(window, Ptt(window)), MouseButton.Left);
    }

    private static int Sent(FakeRigctld server, string line) => server.Since(0).Count(l => l == line);
    private const string Key = "T currVFO 1", Unkey = "T currVFO 0";

    [Fact]
    public Task ItStartsLockedAndSaysSo() => RunAsync(async (window, server) =>
    {
        Assert.False(window.Find<ToggleButton>("TransmitButton").IsChecked);
        Assert.Equal(0.4, Ptt(window).Opacity);
        Assert.Equal(Loc.S("transmitGate.transmitDisabled"), ToolTip.GetTip(Ptt(window)));
        Press(window);
        window.MouseUp(Middle(window, Ptt(window)), MouseButton.Left);
        await Ui.UntilAsync(() => Sent(server, Unkey) > 0, "the release");
        Assert.Equal(0, Sent(server, Key));
        Assert.False(_audio.HearsVoice);
        window.Picture("transmit-locked");
    });

    [Fact]
    public Task HeldItSendsTheMicrophoneAndSilencesTheRadio() => RunAsync(async (window, server) =>
    {
        window.Click(window.Find<ToggleButton>("TransmitButton"));
        Assert.Equal(1, Ptt(window).Opacity);
        Press(window);
        await Ui.UntilAsync(() => _audio.HearsVoice && window.Session.State.Ptt, "the voice");
        Assert.Equal(Brushes.Red, Ptt(window).Background);
        Assert.Equal("TRANSMITTING", window.Find<TextBlock>("PttText").Text);
        Assert.True(window.Audio.Main.IsSilenced && window.Audio.Sub.IsSilenced);
        window.Picture("transmit");
        // Let go outside the button.
        window.MouseMove(new Point(5, 5));
        window.MouseUp(new Point(5, 5), MouseButton.Left);
        await Ui.UntilAsync(() => Sent(server, Unkey) > 0 && !window.Session.State.Ptt, "the unkey");
        Assert.False(window.Audio.Main.IsSilenced);
        Assert.Equal("PTT", window.Find<TextBlock>("PttText").Text);
        await Ui.UntilAsync(() => _audio.Ended == 1, "the end of the audio");
    });

    [Fact]
    public Task TheLockUnkeysAtOnce() => RunAsync(async (window, server) =>
    {
        window.Click(window.Find<ToggleButton>("TransmitButton"));
        Press(window);
        await Ui.UntilAsync(() => _audio.HearsVoice, "the voice");
        window.Find<ToggleButton>("TransmitButton").IsChecked = false;
        await Ui.UntilAsync(() => !_microphone.IsRunning && Sent(server, Unkey) > 0, "the unkey");
        window.MouseUp(Middle(window, Ptt(window)), MouseButton.Left);
    });

    [Fact]
    public Task ClosingTheWindowUnkeys() => RunAsync(async (window, server) =>
    {
        window.Click(window.Find<ToggleButton>("TransmitButton"));
        Press(window);
        await Ui.UntilAsync(() => _audio.HearsVoice, "the voice");
        await CloseAsync(window);
        Assert.True(Sent(server, Unkey) > 0);
        await Ui.UntilAsync(() => _audio.Ended == 1, "the end of the audio");
    }, closes: false);

    [Fact]
    public Task TuneCountsDownAndASecondPressEndsIt() => RunAsync(async (window, server) =>
    {
        var tune = window.Find<Button>("TuneButton");
        Assert.False(tune.IsEnabled);
        window.Click(window.Find<ToggleButton>("TransmitButton"));
        Assert.True(tune.IsEnabled);
        window.Click(tune);
        await Ui.UntilAsync(() => window.Session.State.Ptt && tune.Content is "TUNE 19", "the countdown");
        Assert.Contains("tuning", tune.Classes);
        window.Picture("tune");
        window.Click(tune);
        await Ui.UntilAsync(() => !window.Session.State.Ptt && _audio.Ended == 1, "the end");
        Assert.Equal("TUNE", tune.Content);
        Assert.False(_audio.HearsVoice);
    });

    [Fact]
    public Task TheLicenseIsKeptAndApplied() => RunAsync(async (window, server) =>
    {
        window.Click(window.Find<ToggleButton>("TransmitButton"));
        await window.Session.SetMainFrequencyAsync(14_160_000);
        await window.Session.SetMainModeAsync(FTX1RemoteWindows.Models.RigMode.Usb);
        await Ui.UntilAsync(() => window.Session.State is { FrequencyHz: 14_160_000, Mode: FTX1RemoteWindows.Models.RigMode.Usb } && Ptt(window).Opacity == 1, "the frequency");
        var box = window.OpenSettings().License.Choice;
        box.SelectedItem = Loc.S("privilegePresets.uSGeneral");
        Assert.Equal(0.4, Ptt(window).Opacity);
        Assert.Equal("us.general", DesktopSettings.Load(Path.Combine(_folder, "settings.json")).License);
        Press(window);
        await Task.Delay(200);
        window.MouseUp(Middle(window, Ptt(window)), MouseButton.Left);
        await Ui.UntilAsync(() => Sent(server, Unkey) > 0, "the release");
        Assert.Equal(0, Sent(server, Key));
    });

    [Fact]
    public Task TheMicrophoneChoiceIsKept() => RunAsync((window, _) =>
    {
        window.OpenSettings().MicrophoneBox.SelectedIndex = 1;
        Assert.Equal("plughw:CARD=Headset,DEV=0", DesktopSettings.Load(Path.Combine(_folder, "settings.json")).MicrophoneDevice);
        return Task.CompletedTask;
    });

    /// ALSA's own "null" device records silence, so this needs the library but no
    /// microphone.
    [Fact]
    public async Task AlsaDeliversAndReportsAMissingMicrophone()
    {
        var device = "null";
        var microphone = new AlsaMicrophone(() => device);
        long samples = 0;
        string? why = null;
        microphone.Start((s, rate) => { Assert.Equal(48_000, rate); Interlocked.Add(ref samples, s.Length); }, reason => why = reason);
        await Ui.UntilAsync(() => Interlocked.Read(ref samples) > 9_600, "ALSA to deliver");
        microphone.Stop();
        var after = Interlocked.Read(ref samples);
        await Task.Delay(50);
        Assert.Equal(after, Interlocked.Read(ref samples));
        Assert.Null(why);
        device = "plughw:CARD=NoSuchCard,DEV=0";
        microphone.Start((_, _) => { }, reason => why = reason);
        await Ui.UntilAsync(() => why is not null, "the missing card to be reported");
        microphone.Stop();
        microphone.Devices();
    }
}
