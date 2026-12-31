using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Digi;
using FTX1RemoteWindows.Tests;
using FTX1RemoteWindows.Tests.RigRecording;
using NAudio.Wave;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// The RTTY/PSK window. What it sends is decoded again from what the stand-in radio's
/// computer was given. Only the fake radio is keyed.
public sealed class DigiWindowTests : IDisposable
{
    private const string Key = "T currVFO 1", Unkey = "T currVFO 0";
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;
    private readonly FakeAudioStream _stream = new() { Left = 0.001f };
    private readonly Recorder _sent = new();

    public void Dispose()
    {
        _stream.Dispose();
        _sent.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    /// Port 8533's stand-in: keeps each transmission.
    private sealed class Recorder : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<MemoryStream> _transmissions = [];
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public int Ended;

        public Recorder()
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        using var client = await _listener.AcceptTcpClientAsync();
                        var pcm = new MemoryStream();
                        lock (_transmissions)
                        {
                            _transmissions.Add(pcm);
                        }
                        var buffer = new byte[4096];
                        while (await client.GetStream().ReadAsync(buffer) is > 0 and var read)
                        {
                            lock (_transmissions)
                            {
                                pcm.Write(buffer, 0, read);
                            }
                        }
                        Interlocked.Increment(ref Ended);
                    }
                }
                catch (Exception ex) when (ex is ObjectDisposedException or SocketException or IOException)
                {
                }
            });
        }

        public int Count
        {
            get
            {
                lock (_transmissions)
                {
                    return _transmissions.Count;
                }
            }
        }

        public float[] Audio(int transmission)
        {
            lock (_transmissions)
            {
                return DigiSignal.Samples(_transmissions[transmission].ToArray());
            }
        }

        public void Dispose() => _listener.Dispose();
    }

    private DesktopSettings Saved() => DesktopSettings.Load(Path.Combine(_folder, "settings.json"));

    private Task RunAsync(Func<MainWindow, FakeRigctld, Task> test, bool connect = true, Action<DesktopSettings>? prepare = null, int? txPort = null, bool closes = true) => Ui.RunAsync(async () =>
    {
        using var radio = new FakeRigctld();
        radio.Rig.FrontPanel("main usb");
        var settings = Saved();
        (settings.Host, settings.Callsign, settings.GridSquare) = ("127.0.0.1", "TE5T", "FN31pr");
        prepare?.Invoke(settings);
        var window = new MainWindow(settings, radio.Port, TimeSpan.FromMilliseconds(100), new FakeOutput(), _stream.Port, txAudioPort: txPort ?? _sent.Port, dataFolder: _folder);
        window.Session.Options.PollIntervalMs = () => 50;
        window.Show();
        if (connect)
        {
            window.Click(window.Find<Button>("ConnectButton"));
            await Ui.UntilAsync(() => window.Audio.IsStreaming && window.Session.State.Mode == RigMode.Usb, "the audio");
            await window.Session.SetMainFrequencyAsync(14_070_000);
            window.Find<ToggleButton>("TransmitButton").IsChecked = true;
            await Ui.UntilAsync(() => window.DigiSender.BlockReason is null, "the radio");
        }
        try
        {
            await test(window, radio);
        }
        finally
        {
            if (closes)
            {
                window.Close();
            }
            await Ui.UntilAsync(() => !window.IsVisible, "the window to close");
        }
        Assert.False(radio.Since(0).Contains(Key) && !radio.Since(0).Contains(Unkey), "left keyed");
    });

    private static DigiWindow Open(MainWindow window)
    {
        window.ModesMenu().Items.OfType<MenuItem>().Single(i => (string?)i.Header == "RTTY/PSK").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return window.DigiWindow!;
    }

    /// A window takes clicks only once it has been drawn, which nothing tells.
    private static async Task ClickTxAsync(MainWindow window)
    {
        for (var tries = 0; tries < 100 && !window.DigiSender.IsTransmitting && window.DigiSender.Message is null; tries++)
        {
            window.DigiWindow!.Click(window.DigiWindow!.SendPane.Tx);
            await Task.Delay(20);
        }
    }

    private static string Shown(DigiWindow window) => string.Join(" ",
        window.Text.Blocks.Children.OfType<SelectableTextBlock>().Select(b => string.Concat(b.Inlines!.OfType<Run>().Select(r => r.Text))));

    private static void Press(DigiWindow window, Key key, RawInputModifiers modifiers = RawInputModifiers.Control) =>
        window.KeyPress(key, modifiers, key switch { Avalonia.Input.Key.D1 => PhysicalKey.Digit1, Avalonia.Input.Key.D2 => PhysicalKey.Digit2, _ => PhysicalKey.None }, null);

    [Fact]
    public Task DecodesAndTakesACall() => RunAsync(async (window, radio) =>
    {
        var digi = Open(window);
        Assert.True(digi.Modes[DigiMode.Rtty].IsChecked);
        Assert.True(digi.Shift.IsEffectivelyVisible);
        await Ui.UntilAsync(() => digi.Sub.IsEnabled && digi.Strip.HasRows, "SUB and the strip");
        digi.Picture("digi-empty");
        // USB: the higher tone is the mark.
        _stream.Signal = DigiSignal.Make(DigiMode.Rtty, "CQ DE W1AW W1AW K", 2210).At(44_100);
        await Ui.UntilAsync(() => Shown(digi).Contains("DE W1AW W1AW K"), "RTTY");
        digi.Picture("digi-rtty");

        digi.Click(digi.Modes[DigiMode.Bpsk63]);
        await Task.Delay(50);
        Assert.False(digi.Shift.IsEffectivelyVisible);
        // Beside the default: a click on the strip finds it.
        _stream.Signal = DigiSignal.Make(DigiMode.Bpsk63, "cq cq cq cq de dl1abc dl1abc pse k", 1500).At(44_100);
        await Ui.UntilAsync(() => window.Digi.Meters.Row is { Length: > 0 } row && row[(int)(1500 / 3000.0 * row.Length)] > 0.5, "the signal on the strip");
        var at = digi.Strip.TranslatePoint(new Point(digi.Strip.XOf(1492), 20), digi)!.Value;
        digi.MouseDown(at, MouseButton.Left);
        digi.MouseUp(at, MouseButton.Left);
        Assert.InRange(window.Digi.CenterHz, 1485, 1515);   // AFC does the rest
        await Ui.UntilAsync(() => Shown(digi).Contains("de dl1abc dl1abc"), "PSK");
        digi.Picture("digi-psk");

        var block = digi.Text.Blocks.Children.OfType<SelectableTextBlock>().Last();
        var text = string.Concat(block.Inlines!.OfType<Run>().Select(r => r.Text));
        var box = block.TextLayout.HitTestTextPosition(text.IndexOf("dl1abc") + 2);
        at = block.TranslatePoint(box.Center, digi)!.Value;
        digi.MouseMove(at);
        digi.MouseDown(at, MouseButton.Left);
        digi.MouseUp(at, MouseButton.Left);
        Assert.Equal(("DL1ABC", "DL1ABC"), (window.DigiSender.TheirCall, digi.LogPane.TheirCall.Text));

        // The log gets the signal's frequency and mode.
        await Ui.UntilAsync(() => digi.LogPane.Rig.Text!.StartsWith("14.0715 MHz  BPSK63"), "the rig line");
        Press(digi, Avalonia.Input.Key.L);
        await Ui.UntilAsync(() => digi.LogPane.TheirCall.Text == "", "the log");
        var logged = Assert.Single(window.Logbook.File.Read());
        Assert.Equal("DL1ABC", logged.Call);
        var adif = File.ReadAllText(Path.Combine(_folder, "log.adi"));
        Assert.Contains("<submode:5>PSK63", adif, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("14.0715", adif);

        radio.Rig.FrontPanel("main cw");
        await Ui.UntilAsync(() => digi.Note.Text == Loc.F("digiWindow.sourceIsIn", "MAIN", "CW")
            && digi.SendPane.Status.Text == Loc.F("digiSender.wrongMode", "CW"), "the mode");
        Assert.Equal((DigiMode.Bpsk63, window.Digi.CenterHz), (Saved().Digi.Mode, Saved().Digi.PskCenterHz));
        digi.Close();
        Assert.False(window.Digi.IsRunning);
        Assert.Contains("dl1abc", Shown(Open(window)));
    });

    [Theory]
    [InlineData(DigiMode.Rtty, 2210, "DL1ABC DE TE5T K")]
    [InlineData(DigiMode.Bpsk63, 1000, "DL1ABC de TE5T k")]
    public Task WhatItSendsDecodes(DigiMode mode, double center, string text) => RunAsync(async (window, radio) =>
    {
        var digi = Open(window);
        window.DigiSender.TheirCall = "DL1ABC";
        Press(digi, Avalonia.Input.Key.D1);
        await Ui.UntilAsync(() => radio.Since(0).Contains(Key), "the key");
        Assert.True(digi.SendPane.Stop.IsEnabled && !digi.SendPane.Level.IsEnabled);
        await Ui.UntilAsync(() => window.DigiSender.SentCount > 5, "the text");
        Assert.StartsWith("TX 0:0", digi.SendPane.State.Text);
        Assert.Equal(Loc.S("cwWindow.pausedWhileTransmitting"), digi.Note.Text);
        digi.Picture("digi-sending-" + mode);

        // Nothing else transmits meanwhile.
        window.Click(window.Find<Border>("PttButton"));
        Assert.False(window.Session.PttHeld);
        Assert.False(window.Find<Button>("TuneButton").IsEnabled);
        Assert.Equal(CwSendBlockKind.Transmitting, window.CwSender.BlockReason?.Kind);

        await Ui.UntilAsync(() => !window.DigiSender.IsTransmitting && radio.Since(0).Contains(Unkey) && _sent.Ended == 1, "the end");
        Assert.Contains(text, DigiSignal.Decode(mode, _sent.Audio(0), center));
        Assert.InRange(_sent.Audio(0).Max(), 0.45, 0.52);   // -6 dB
        Assert.Contains(text, Shown(digi), StringComparison.OrdinalIgnoreCase);
        Assert.Null(window.DigiSender.Message);
        Assert.Equal(1, radio.Since(0).Count(l => l == Key));
    }, prepare: settings =>
    {
        settings.Digi.Mode = mode;
        settings.Digi.Macros = [new("Over", "{TX}{CALL} de {MYCALL} k\n{RX}")];
    });

    [Fact]
    public Task TypingGoesOutAsItIsTyped() => RunAsync(async (window, radio) =>
    {
        var digi = Open(window);
        var box = digi.SendPane.Box;
        box.Focus();
        digi.KeyTextInput("test one ");
        Assert.Equal("test one ", window.DigiSender.Text);
        Press(digi, Avalonia.Input.Key.T);
        await Ui.UntilAsync(() => window.DigiSender.SentCount >= 4, "the first word");
        Assert.True(box.IsFocused);
        digi.KeyTextInput("two");
        // What has gone out has left the box, and the cursor is at its end.
        Assert.EndsWith("two", box.Text);
        Assert.DoesNotContain("test", box.Text);
        Assert.Equal(box.Text!.Length, box.CaretIndex);
        Assert.StartsWith("test", digi.SendPane.Sent.Text);
        Press(digi, Avalonia.Input.Key.R);
        await Ui.UntilAsync(() => !window.DigiSender.IsTransmitting && _sent.Ended == 1, "the end");
        Assert.Contains("test one two", DigiSignal.Decode(DigiMode.Bpsk63, _sent.Audio(0), 1000));
        Assert.Equal("", box.Text);

        // Stop drops the rest and unkeys at once.
        var unkeyed = radio.Since(0).Count(l => l == Unkey);
        digi.KeyTextInput("a long text that isn't sent to its end");
        await ClickTxAsync(window);
        await Ui.UntilAsync(() => window.DigiSender.SentCount > 1, "the text");
        Press(digi, Avalonia.Input.Key.Escape, RawInputModifiers.None);
        Assert.False(window.DigiSender.IsTransmitting);
        await Ui.UntilAsync(() => radio.Since(0).Count(l => l == Unkey) > unkeyed && _sent.Ended == 2, "the unkey");
        Assert.Equal("", box.Text);
        // Enter is a line, not a button.
        digi.KeyPress(Avalonia.Input.Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\n");
        await Task.Delay(100);
        Assert.False(window.DigiSender.IsTransmitting);
    }, prepare: settings => settings.Digi.Mode = DigiMode.Bpsk63);

    [Fact]
    public Task ClosingItsWindowSendsTheRestThenUnkeys() => RunAsync(async (window, radio) =>
    {
        var digi = Open(window);
        window.DigiSender.Append("last words");
        await ClickTxAsync(window);
        await Ui.UntilAsync(() => window.DigiSender.SentCount > 1, "the text");
        digi.Close();
        Assert.True(window.DigiSender.IsTransmitting);
        await Ui.UntilAsync(() => !window.DigiSender.IsTransmitting && radio.Since(0).Contains(Unkey) && _sent.Ended == 1, "the end");
        Assert.Contains("last words", DigiSignal.Decode(DigiMode.Bpsk63, _sent.Audio(0), 1000));
    }, prepare: settings => settings.Digi.Mode = DigiMode.Bpsk63);

    [Theory]
    [InlineData("lock"), InlineData("disconnect"), InlineData("close"), InlineData("link")]
    public Task EverythingEndsIt(string how) => RunAsync(async (window, radio) =>
    {
        var digi = Open(window);
        window.DigiSender.Append(new string('e', 1500));
        await ClickTxAsync(window);
        await Ui.UntilAsync(() => window.DigiSender.SentCount > 1 && radio.Since(0).Contains(Key), "the text");
        switch (how)
        {
            case "lock": window.Find<ToggleButton>("TransmitButton").IsChecked = false; break;
            case "disconnect": window.Click(window.Find<Button>("ConnectButton")); break;
            case "close": window.Close(); break;
            case "link":
                radio.RigSilent = true;
                await Ui.UntilAsync(() => window.Session.RigSilent, "the silence");
                break;
        }
        await Ui.UntilAsync(() => !window.DigiSender.IsTransmitting && _sent.Ended == 1, "the end");
        // After a lost link the unkey goes out once it is back.
        await Ui.UntilAsync(() => radio.Since(0).Contains(Unkey), "the unkey");
        if (how == "link")
        {
            radio.RigSilent = false;
            await Ui.UntilAsync(() => window.DigiSender.BlockReason is null, "the link, unkeyed");
            Assert.False(window.Session.State.Ptt);
            await Task.Delay(300);
            // Nothing starts by itself, and what wasn't sent is gone.
            Assert.False(window.DigiSender.IsTransmitting);
            Assert.Equal("", window.DigiSender.Text);
        }
        Assert.Equal(1, radio.Since(0).Count(l => l == Key));
    }, prepare: settings => settings.Digi.Mode = DigiMode.Bpsk63, closes: how != "close");

    [Fact]
    public async Task NeverKeysWithNowhereToSendTheSound()
    {
        int nobody;
        using (var port = new TcpListener(IPAddress.Loopback, 0))
        {
            port.Start();
            nobody = ((IPEndPoint)port.LocalEndpoint).Port;
        }
        await RunAsync(async (window, radio) =>
        {
            var digi = Open(window);
            await ClickTxAsync(window);
            await Ui.UntilAsync(() => !window.DigiSender.IsTransmitting, "the refusal");
            await Ui.UntilAsync(() => digi.SendPane.Status.Text!.StartsWith(Loc.F("digiLink.audioLinkFailed", "")), "why");
            digi.Picture("digi-refused");
            Assert.DoesNotContain(Key, radio.Since(0));
        }, txPort: nobody);
    }

    [Fact]
    public Task WarnsAboutTheModSourceAndReadsTheTones() => RunAsync(async (window, radio) =>
    {
        var digi = Open(window);
        await Ui.UntilAsync(() => digi.SendPane.Status.Text == Loc.F("digiLink.modSourceWarning", "SSB", "MIC"), "the warning");
        await window.Session.Client!.SetMenuItemAsync(1, 1, 13, "1");
        await digi.SendPane.CheckModSourceAsync();
        await Ui.UntilAsync(() => digi.SendPane.Status.Text == Loc.S("digiSendPane.ready"), "its end");
        await window.Session.Client!.SetMenuItemAsync(1, 5, 15, "2");
        digi.Click(digi.RigTones);
        await Ui.UntilAsync(() => window.Digi.RttyShiftHz == 425 && window.Digi.CenterHz == 1487.5, "the tones");
        Assert.Equal(2, digi.Shift.SelectedIndex);
        digi.Reverse.IsChecked = true;
        digi.Afc.IsChecked = false;
        digi.Baud.SelectedIndex = 1;
        digi.Squelch.Value = 0.5;
        digi.SendPane.Level.Value = -12;
        var saved = Saved().Digi;
        Assert.Equal((true, false, 50, 0.5, -12), (saved.RttyReverse, saved.Afc, saved.RttyBaud, saved.Squelch, saved.TxLevelDb));
        Assert.Equal(-12, window.DigiSender.LevelDb);
    });

    [Fact]
    public Task DecodesARecordingAndEditsTheMacros() => RunAsync(async (window, _) =>
    {
        var digi = Open(window);
        var path = Path.Combine(_folder, "net.wav");
        using (var file = new WaveFileWriter(path, new WaveFormat(44_100, 16, 1)))
        {
            file.WriteSamples(DigiSignal.Make(DigiMode.Rtty, "QST DE W1AW", 2210, upperSideband: false).At(44_100), 0, DigiSignal.Make(DigiMode.Rtty, "QST DE W1AW", 2210).At(44_100).Length);
        }
        digi.PickFile = () => Task.FromResult<string?>(path);
        digi.Click(digi.Open);
        await Ui.UntilAsync(() => Shown(digi).Contains("— net.wav —") && Shown(digi).Contains("QST DE W1AW") && !window.Digi.IsDecodingFile, "the text");
        digi.PickFile = () => Task.FromResult<string?>(Path.Combine(_folder, "none.wav"));
        digi.Click(digi.Open);
        await Ui.UntilAsync(() => digi.Note.Text!.Contains("none.wav"), "the error");

        var pane = digi.SendPane;
        var count = pane.Macros.Children.Count;
        Assert.Equal(DigiMacro.Defaults().Count, count);
        digi.Click(pane.EditMacros);
        await Ui.UntilAsync(() => pane.EditorWindow is { IsVisible: true }, "the editor");
        var editor = pane.EditorWindow!;
        editor.Click(pane.Editor!.Add);
        pane.Editor.GetVisualDescendants().OfType<TextBox>().Last().Text = "{TX}\nhw? {CALL}\n{RX}";
        editor.Picture("digi-macros");
        editor.Click(editor.Action);
        await Ui.UntilAsync(() => pane.Macros.Children.Count == count + 1, "the new macro");
        Assert.Equal("{TX}\nhw? {CALL}\n{RX}", Saved().Digi.Macros![^1].Text);
        digi.Click(pane.Macros.Children[^1]);
        Assert.Equal(Loc.F("digiSender.isEmpty", Loc.S("digiSender.theirCall")), pane.Status.Text);
    }, connect: false);

    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("es"), InlineData("it"), InlineData("fr")]
    public Task FitsAtItsSmallest(string language) => RunAsync(async (window, _) =>
    {
        var before = (CultureInfo.CurrentUICulture, CultureInfo.DefaultThreadCurrentUICulture);
        CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo(language);
        try
        {
            var digi = Open(window);
            await Task.Delay(50);
            digi.Picture("digi-" + language);
            (digi.Width, digi.Height) = (digi.MinWidth, digi.MinHeight);
            await Task.Delay(50);
            digi.UpdateLayout();
            foreach (var control in digi.GetVisualDescendants().OfType<Control>().Where(c => c is Button or ToggleButton or Slider or CheckBox or ComboBox && c.TemplatedParent is null))
            {
                var right = control.TranslatePoint(new(control.Bounds.Width, control.Bounds.Height), digi)!.Value;
                Assert.True(right.X <= digi.Width && (right.Y <= digi.Height || digi.SendPane.IsVisualAncestorOf(control) || digi.LogPane.IsVisualAncestorOf(control)),
                    $"{language}: {control} ends at {right}");
            }
            digi.Picture("digi-small-" + language);
            Assert.True(digi.Text.Bounds.Height > 30, $"room for the text: {digi.Text.Bounds.Height}");
            var tx = digi.SendPane.Stop.TranslatePoint(new(0, digi.SendPane.Stop.Bounds.Height), digi)!.Value;
            Assert.True(tx.Y <= digi.Height, $"{language}: Stop is out of sight at {tx}");
        }
        finally
        {
            (CultureInfo.CurrentUICulture, CultureInfo.DefaultThreadCurrentUICulture) = before;
        }
    }, connect: false);
}
