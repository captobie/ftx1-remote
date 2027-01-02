using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using FTX1Remote.Desktop.CwKeying;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.CwKey;
using FTX1RemoteWindows.Services.Digi;
using FTX1RemoteWindows.Services.FreeDv;
using FTX1RemoteWindows.Services.Hub;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// Transmitting from the window through the real hub. Only the fake radio is keyed.
public sealed partial class HubModeTests
{
    private const string Key = "T currVFO 1", Unkey = "T currVFO 0";

    private readonly Heard _heard = new();
    private readonly TransmitTests.FakeMicrophone _microphone = new();
    private readonly CwKeyTests.FakeKeyingService _keyingService = new();
    private readonly CwKeyTests.FakeMidi _midi = new();

    /// What reaches the radio's sound card.
    private sealed class Heard : ITxAudioSink
    {
        public volatile int Bytes, Loud, Ended;

        public void Send(byte[] pcm)
        {
            Bytes += pcm.Length;
            Loud += pcm.Count(b => b != 0);
        }

        public void Finish() => Ended++;
    }

    private string[] Keyed() => [.. _radio.Since(0).Where(line => line is Key or Unkey)];

    private Task TransmittingAsync(Func<MainWindow, HubRunner, Task> test) => WithHubAsync(async (window, hub) =>
    {
        // Connecting moves the button; a click before the window is drawn again misses it.
        var transmit = window.Find<ToggleButton>("TransmitButton");
        Point? at = null;
        for (var settled = 0; settled < 10; settled++)
        {
            await Task.Delay(20);
            if (transmit.TranslatePoint(default, window) is var now && now != at)
            {
                (at, settled) = (now, 0);
            }
        }
        window.Click(transmit);
        Assert.True(transmit.IsChecked);
        await Ui.UntilAsync(() => window.Session.TransmitBlockReason(TransmitAction.PttOn) is null, "the gate");
        var enabled = false;
        for (var i = 0; !enabled; i++)
        {
            Assert.True(i < 200, "Enable Transmit at the hub");
            await Task.Delay(20);
            await hub.DoAsync((session, _) =>
            {
                enabled = session.Options.TransmitEnabled();
                return Task.CompletedTask;
            });
        }
        await test(window, hub);
    });

    [Fact]
    public Task PttSendsTheMicrophoneAndTheLockIsTheHubs() => TransmittingAsync(async (window, hub) =>
    {
        var transmit = window.Find<ToggleButton>("TransmitButton");
        Assert.True(transmit.IsChecked);
        var ptt = window.Find<Border>("PttButton");
        var middle = ptt.TranslatePoint(new Point(ptt.Bounds.Width / 2, ptt.Bounds.Height / 2), window)!.Value;
        window.MouseMove(middle);
        window.MouseDown(middle, MouseButton.Left);
        await Ui.UntilAsync(() => Keyed() is [Key] && _heard.Loud > 2000, "the voice");
        Assert.Equal("TRANSMITTING", window.Find<TextBlock>("PttText").Text);
        await Task.Delay(2500);   // the key is no longer just assumed
        Assert.Equal([Key], Keyed());
        Assert.True(window.Voice.IsActive);
        window.Picture("hub-transmitting");
        window.MouseUp(middle, MouseButton.Left);
        await Ui.UntilAsync(() => Keyed() is [Key, Unkey] && _heard.Ended > 0 && window.Find<TextBlock>("PttText").Text == "PTT", "the unkey");
        Assert.False(_microphone.IsRunning);

        // Someone else locks it while this one talks.
        window.MouseDown(middle, MouseButton.Left);
        await Ui.UntilAsync(() => Keyed().Length == 3 && window.Voice.IsActive, "the second key");
        await hub.DoAsync((_, host) => host.Options.SetTransmitEnabledAsync(false));
        await Ui.UntilAsync(() => Keyed()[^1] == Unkey && !window.Voice.IsActive && transmit.IsChecked == false, "the lock");
        window.MouseUp(middle, MouseButton.Left);
        await Task.Delay(300);
        Assert.Equal(3, Keyed().Count(line => line == Key) + 1);

        // The button is this app's own again without the hub, and off.
        window.Click(transmit);
        await Ui.UntilAsync(() => window.Session.TransmitEnabled, "the hub's again");
        Press(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => !window.Session.IsConnected, "Disconnect");
        Assert.False(transmit.IsChecked);
        Assert.False(window.Session.Options.TransmitEnabled());
    });

    [Fact]
    public async Task TheIntegratedViewWorksThroughTheHub()
    {
        await using var kiwi = await FTX1RemoteWindows.Tests.StandInKiwi.StartAsync();
        _kiwi = kiwi.Host;
        await TransmittingAsync(async (window, _) =>
        {
            window.Click(window.Find<Button>("IntegratedButton"));
            var view = window.Integrated!;
            Assert.True(view.Enable.IsChecked);
            view.Click(view.Connect);
            await Ui.UntilAsync(() => view.Panel.Waterfall.HasPicture && view.Model.Sdr.FrequencyHz == 14_047_500, "the SDR; " + view.Status.Text);
            view.Model.Sdr.SetFrequency(14_050_000);
            await Ui.UntilAsync(() => _radio.Since(0).Contains("F Main 14050000"), "the hub's radio");
            view.Ptt.Focus();
            view.KeyPress(Avalonia.Input.Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            await Ui.UntilAsync(() => Keyed() is [Key] && _heard.Loud > 2000 && view.PttText.Text == "TRANSMITTING", "the voice");
            view.KeyRelease(Avalonia.Input.Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            await Ui.UntilAsync(() => Keyed() is [Key, Unkey], "the unkey");
            view.Click(view.Enable);
            await Ui.UntilAsync(() => view.Blocked.IsVisible && window.Find<ToggleButton>("TransmitButton").IsChecked == false, "the hub's lock");
        });
        Assert.Equal(0, kiwi.Open);
    }

    [Fact]
    public Task TuneAndMoxThenDisconnect() => TransmittingAsync(async (window, _) =>
    {
        (window.Width, window.Height) = (1500, 1000);
        var tune = window.Find<Button>("TuneButton");
        window.Click(tune);
        await Ui.UntilAsync(() => Keyed() is [Key], "the carrier");
        await Task.Delay(6000);   // longer than the hub goes without sound
        Assert.True(window.Session.IsTuning);
        Assert.Equal([Key], Keyed());
        Assert.Equal(0, _heard.Loud);
        window.Click(tune);
        await Ui.UntilAsync(() => Keyed() is [Key, Unkey] && !window.Session.State.Ptt, "its end");

        window.Find<ToggleButton>("MenuButton").IsChecked = true;
        await Task.Delay(100);
        Press(window.Menu.Buttons.Single(b => b.Cell.Top == "MOX").Button);
        await Ui.UntilAsync(() => _radio.Since(0).Contains("W MX1; 0"), "MOX");
        await Ui.UntilAsync(() => window.Session.State.MoxEnabled == true, "its lamp");
        Assert.False(tune.IsEnabled);
        Press(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => _radio.Since(0).Contains("W MX0; 0"), "MOX off");
    });

    [Theory]
    [InlineData("tune"), InlineData("ptt")]
    public Task ClosingTheWindowUnkeys(string what) => TransmittingAsync(async (window, _) =>
    {
        if (what == "tune")
        {
            window.Click(window.Find<Button>("TuneButton"));
        }
        else
        {
            await window.Voice.PressAsync();
        }
        await Ui.UntilAsync(() => Keyed() is [Key], "the key");
        window.Close();
        await Ui.UntilAsync(() => Keyed() is [Key, Unkey], "the unkey");
    });

    [Fact]
    public Task RttyAndFreeDvGoOutThroughIt() => TransmittingAsync(async (window, _) =>
    {
        await window.Session.SetMainFrequencyAsync(14_080_000);
        await window.Session.SetMainModeAsync(RigMode.DataUsb);
        await Ui.UntilAsync(() => window.DigiSender.BlockReason is null && window.Session.State.Mode == RigMode.DataUsb, "DATA-U");
        window.DigiSender.Transmit();
        await Ui.UntilAsync(() => Keyed() is [Key] && _heard.Loud > 4000, "RTTY");
        window.DigiSender.Stop();
        await Ui.UntilAsync(() => Keyed() is [Key, Unkey] && !window.Session.State.Ptt, "RTTY's end");
        _heard.Loud = 0;
        window.FreeDvSender.Start(FreeDvSender.Trigger.Toggle);
        await Ui.UntilAsync(() => Keyed().Length == 3 && _heard.Loud > 4000, "FreeDV");
        window.FreeDvSender.Stop("the test");
        await Ui.UntilAsync(() => Keyed() is [Key, Unkey, Key, Unkey], "FreeDV's end");
    });

    [Fact]
    public Task CwGoesOutThroughTheRadiosKeyerAndTheKeyThroughTheHub() => TransmittingAsync(async (window, _) =>
    {
        window.ModesMenu().Items.OfType<MenuItem>().Single(i => (string?)i.Header == "CW").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Ui.UntilAsync(() => window.CwSender is { BlockReason: null, SpeedWpm: not null }, "the keyer's settings");
        Assert.Null(window.CwSender.Enqueue("e"));
        await Ui.UntilAsync(() => _radio.Since(0).Any(line => line.StartsWith("W KY01")) && !window.CwSender.IsSending, "the line");
        Assert.Equal(CwSendState.Sent, window.CwSender.Items.Single().State);
        window.CwWindow!.Close();

        _midi.Present = ["HaliKey MIDI"];
        window.Click(window.Find<Button>("CwKeyButton"));
        var key = window.CwKeyWindow!;
        await Ui.UntilAsync(() => window.CwKey.Snapshot.Link.IsConnected && window.CwKey.BlockReason is null, "the key");
        key.Armed.IsChecked = true;
        await Ui.UntilAsync(() => window.CwKey.Snapshot is { Armed: true, Cutoff: null }, "the keying service");
        foreach (var language in new[] { "en", "de", "es", "it", "fr" })
        {
            await InAsync(language, async () =>
            {
                var shown = new CwKeyWindow(window.CwKey);
                shown.Show();
                await Task.Delay(50);
                shown.Picture($"hub-cw-key-{language}");
                shown.Close();
            });
        }
        _midi.Note(CwMidiKeySource.TipNote, true);
        await Task.Delay(20);
        _midi.Note(CwMidiKeySource.TipNote, false);
        await Ui.UntilAsync(() => _keyingService.Keys is { Length: >= 2 } keys && keys[^1] == "up", "the dit");
        window.Click(window.Find<ToggleButton>("TransmitButton"));
        await Ui.UntilAsync(() => _keyingService.Byes == 1, "the lock");
        key.Close();
    });

    private static async Task InAsync(string language, Func<Task> work)
    {
        var before = (System.Globalization.CultureInfo.CurrentUICulture, System.Globalization.CultureInfo.DefaultThreadCurrentUICulture);
        System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = new(language);
        try
        {
            await work();
        }
        finally
        {
            (System.Globalization.CultureInfo.CurrentUICulture, System.Globalization.CultureInfo.DefaultThreadCurrentUICulture) = before;
        }
    }
}
