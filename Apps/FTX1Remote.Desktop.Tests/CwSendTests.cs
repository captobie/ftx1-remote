using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests;
using FTX1RemoteWindows.Tests.RigRecording;
using NAudio.Wave;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// Sending and the log in the CW window, on the stand-in radio and a stand-in Wavelog.
public sealed partial class CwTests
{
    private static void Own(DesktopSettings settings)
    {
        (settings.Callsign, settings.GridSquare) = ("TE5T", "FN31pr");
    }

    private static async Task ReadyAsync(MainWindow window, CwWindow cw)
    {
        await window.Session.SetMainFrequencyAsync(14_030_000);
        window.Find<Avalonia.Controls.Primitives.ToggleButton>("TransmitButton").IsChecked = true;
        await Ui.UntilAsync(() => window.CwSender.BlockReason is null && window.CwSender.SpeedWpm == 20 && window.Session.State.FrequencyHz == 14_030_000, "the rig");
        await Ui.UntilAsync(() => cw.SendPane.Speed.Text == "20 WPM", "the speed on screen");
    }

    private static void Type(CwWindow cw, TextBox box, string text)
    {
        box.Focus();
        cw.KeyTextInput(text);
    }

    [Fact]
    public Task SendsAMacroWithTheRadiosKeyer() => RunAsync(async (window, radio) =>
    {
        var cw = Open(window);
        await ReadyAsync(window, cw);
        var pane = cw.SendPane;
        Type(cw, cw.LogPane.TheirCall, "dl1abc");
        Assert.Equal("DL1ABC", window.CwSender.TheirCall);
        cw.KeyPress(Key.D3, RawInputModifiers.Control, PhysicalKey.Digit3, "3");
        Assert.Contains("DL1ABC", pane.Line.Text);
        Assert.Empty(window.CwSender.Items);
        pane.Line.Text = "";
        Type(cw, pane.Line, "cq te5t");
        Assert.Equal("CQ TE5T", pane.Line.Text);
        cw.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal("", pane.Line.Text);
        await Ui.UntilAsync(() => window.CwSender.IsKeying && radio.Since(0).Any(l => l.StartsWith("W KY01")), "the keyer");
        Assert.Contains("w KM1CQ TE5T;", radio.Since(0));
        Assert.True(pane.Stop.IsEnabled);
        Assert.False(pane.Slot.IsEnabled);
        cw.Picture("cw-sending");

        // Nothing else transmits meanwhile, and the decoder pauses.
        Assert.Equal(Loc.S("cwWindow.pausedWhileTransmitting"), cw.Note.Text);
        var ptt = window.Find<Border>("PttButton");
        window.Click(ptt);
        Assert.False(window.Session.PttHeld);

        cw.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await Ui.UntilAsync(() => radio.Since(0).Contains("W KY00; 0") && !window.CwSender.IsSending, "the stop");
        Assert.Equal(CwSendState.Stopped, window.CwSender.Items[0].State);
        Assert.Empty(radio.Rig.Unknown);

        // To its end this time.
        Type(cw, pane.Line, "E");
        cw.Click(pane.Send);
        await Ui.UntilAsync(() => window.CwSender.IsKeying, "the keyer");
        radio.Rig.FrontPanel("keyer finishes");
        await Ui.UntilAsync(() => window.CwSender.Items[^1].State == CwSendState.Sent, "its end");
        cw.Click(pane.Clear);
        Assert.Empty(window.CwSender.Items);
    }, prepare: Own);

    [Fact]
    public Task SaysWhyItCantSend() => RunAsync(async (window, radio) =>
    {
        var cw = Open(window);
        await ReadyAsync(window, cw);
        var pane = cw.SendPane;
        cw.Click(pane.BreakIn);
        await Ui.UntilAsync(() => pane.TurnOnBreakIn.IsVisible, "break-in off");
        Type(cw, pane.Line, "TEST");
        cw.Click(pane.Send);
        await Ui.UntilAsync(() => window.CwSender.Activity is not null, "waiting");
        cw.Picture("cw-waiting");
        Assert.DoesNotContain(radio.Since(0), l => l.StartsWith("W KY01"));
        await Ui.UntilAsync(() => pane.TurnOnBreakIn.IsVisible || pane.Stop.IsEnabled, "the offer");

        // What waits is given up with the connection: nothing starts by itself later.
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => !window.CwSender.IsSending && !window.CwSender.HasWaiting, "giving up");
        await Ui.UntilAsync(() => pane.Status.Text!.Contains(Loc.F("cwSendPane.cantSendX", window.CwSender.BlockReason!.Message)), "why");
        Assert.DoesNotContain(radio.Since(0), l => l.StartsWith("W KY01"));
    }, prepare: Own);

    [Fact]
    public Task LeavingStopsTheKeyer() => RunAsync(async (window, radio) =>
    {
        var cw = Open(window);
        await ReadyAsync(window, cw);
        window.CwSender.Enqueue("CQ CQ CQ DE TE5T TE5T K");
        await Ui.UntilAsync(() => window.CwSender.IsKeying && radio.Since(0).Any(l => l.StartsWith("W KY01")), "the keyer");
        // The window of the mode doesn't matter.
        cw.Close();
        await Task.Delay(200);
        Assert.True(window.CwSender.IsKeying);
        window.Close();
        await Ui.UntilAsync(() => !window.IsVisible, "the window to close");
        await Ui.UntilAsync(() => radio.Since(0).Contains("W KY00; 0"), "the stop");
    }, prepare: Own);

    [Fact]
    public Task TheMonitorIsHeard() => RunAsync(async (window, radio) =>
    {
        _stream.Signal = new float[10];   // silence
        var cw = Open(window);
        await ReadyAsync(window, cw);
        cw.SendPane.Monitor.IsChecked = true;
        Assert.True(Saved().CwSend.Monitor);
        await Ui.UntilAsync(() => _output.Level < 0.001f, "silence");
        window.CwSender.Enqueue("TTTTTTTTTTTTTTTTTTTTTTT");
        await Ui.UntilAsync(() => _output.Level > 0.05f, "the tone");
        cw.Click(cw.SendPane.Stop);
        await Ui.UntilAsync(() => _output.Level < 0.001f, "silence again");
    }, prepare: Own);

    [Fact]
    public Task EditsTheMacros() => RunAsync(async (window, _) =>
    {
        var cw = Open(window);
        var pane = cw.SendPane;
        var count = pane.Macros.Children.Count;
        cw.Click(pane.EditMacros);
        await Ui.UntilAsync(() => pane.EditorWindow is { IsVisible: true }, "the editor");
        var editor = pane.EditorWindow!;
        editor.Click(pane.Editor!.Add);
        pane.Editor.GetVisualDescendants().OfType<TextBox>().Reverse().Skip(1).First().Text = "Mine";
        pane.Editor.GetVisualDescendants().OfType<TextBox>().Last().Text = "HW? {CALL}";
        editor.Picture("cw-macros");
        editor.Click(editor.GetVisualDescendants().OfType<Button>().Single(b => (b.Content as string) == Loc.S("cwSendPane.save")));
        await Ui.UntilAsync(() => pane.Macros.Children.Count == count + 1, "the new macro");
        Assert.Equal("HW? {CALL}", Saved().CwSend.Macros![^1].Text);
        // Without a call it says so and puts nothing in the line.
        cw.Click(pane.Macros.Children[^1]);
        Assert.Equal("", pane.Line.Text ?? "");
        Assert.NotEqual("", pane.Status.Text);
        window.CwSender.TheirCall = "G3PLX";
        cw.Click(pane.Macros.Children[^1]);
        Assert.Equal("HW? G3PLX", pane.Line.Text);

        cw.Click(cw.ShowsSend);
        cw.Click(cw.ShowsLog);
        Assert.False(pane.IsVisible || cw.LogPane.IsVisible || Saved().ShowsCwSend || Saved().ShowsCwLog);
        cw.Picture("cw-receive-only");
    }, connect: false, prepare: Own);

    [Fact]
    public async Task LogsAndKnowsWhoWasWorked()
    {
        using var wavelog = new FakeWavelog();
        await RunAsync(async (window, _) =>
        {
            var cw = Open(window);
            await ReadyAsync(window, cw);
            var log = cw.LogPane;
            Assert.False(log.Log.IsEnabled);
            Type(cw, log.TheirCall, "dl1abc");
            Assert.EndsWith("UTC", log.TimeOn.Text);
            await Ui.UntilAsync(() => log.Rig.Text!.StartsWith("14.0300 MHz  CW") && log.Worked.IsVisible, "the rig line");
            log.StationName.Text = "Uwe";
            cw.Picture("cw-log");

            // Wavelog doesn't answer: the file has it, Wavelog can be tried again, also later.
            wavelog.Fails = true;
            cw.KeyPress(Key.L, RawInputModifiers.Control, PhysicalKey.L, "l");
            await Ui.UntilAsync(() => log.Retry.IsEffectivelyVisible, "the refusal");
            Assert.Equal(("", ""), (log.TheirCall.Text, log.StationName.Text));
            Assert.Contains("<call:6>DL1ABC", File.ReadAllText(Path.Combine(_folder, "log.adi")));
            Assert.Contains("Out of order", log.Result.Text);
            cw.Picture("cw-retry");
            cw.Close();
            cw = Open(window);
            log = cw.LogPane;
            Assert.True(log.Retry.IsEffectivelyVisible);
            wavelog.Fails = false;
            await Task.Delay(50);
            cw.Click(log.Retry);
            await Ui.UntilAsync(() => !log.Retry.IsEffectivelyVisible, "Wavelog");
            Assert.Equal(2, wavelog.Requests("qso").Count);
            Assert.Contains("DL1ABC", wavelog.Requests("qso")[1]);

            Type(cw, log.TheirCall, "K6NA");
            cw.Click(log.Log);
            await Ui.UntilAsync(() => log.Result.Text == QsoLogging.Report(new(new QsoLogOutcome.Logged(), new QsoLogOutcome.Logged()), "K6NA", "log.adi").Text, "both");
            Assert.Equal(["DL1ABC", "K6NA"], window.Logbook.File.Read().Select(q => q.Call));

            // Worked before, in the text too, and a click makes one Their call.
            var path = Path.Combine(_folder, "calls.wav");
            using (var file = new WaveFileWriter(path, new WaveFormat(8_000, 16, 1)))
            {
                foreach (var sample in CwSignal.Make("DL1ABC DE G3PLX", 8_000))
                {
                    file.WriteSample(sample);
                }
            }
            window.Cw.DecodeFile(path);
            await Ui.UntilAsync(() => !window.Cw.IsDecodingFile && Text(cw).Contains("G3PLX") && cw.Legend.IsVisible, "the text");
            var block = cw.Decoded.Children.OfType<SelectableTextBlock>().Last();
            var runs = block.Inlines!.OfType<Avalonia.Controls.Documents.Run>().ToList();
            await Ui.UntilAsync(() => ColorIn("DL1ABC") == QsoLogPane.ColorOf(WorkedStations.Status.ThisBand), "the colour");
            Assert.Equal(QsoLogPane.ColorOf(WorkedStations.Status.Never), ColorIn("G3PLX"));
            cw.Picture("cw-worked");
            await Task.Delay(50);
            var box = block.TextLayout.HitTestTextPosition(window.Cw.DecodedText[^block.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Sum(r => r.Text!.Length)..].IndexOf("G3PLX") + 2);
            var at = block.TranslatePoint(box.Center, cw)!.Value;
            cw.MouseMove(at);
            cw.MouseDown(at, MouseButton.Left);
            cw.MouseUp(at, MouseButton.Left);
            Assert.Equal("G3PLX", log.TheirCall.Text);
            log.TheirCall.Text = "DL1ABC/P";
            await Ui.UntilAsync(() => log.Worked.Foreground == QsoLogPane.ColorOf(WorkedStations.Status.ThisBand), "worked");

            Avalonia.Media.IBrush? ColorIn(string call) => block.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Single(r => r.Text == call).Foreground;
        }, prepare: settings =>
        {
            Own(settings);
            (settings.Wavelog.Enabled, settings.Wavelog.Url, settings.Wavelog.StationId) = (true, wavelog.Url, "2");
            settings.WavelogToken.Write("wl2_right");
        });
    }

    [Fact]
    public async Task SetsUpTheLogbook()
    {
        using var wavelog = new FakeWavelog();
        await RunAsync(async (window, radio) =>
        {
            var form = window.OpenSettings().LogbookForm;
            var settings = window.SettingsWindow!;
            settings.Height = 900;
            form.BringIntoView();
            await Task.Delay(50);
            Assert.EndsWith("log.adi", form.FilePath.Text);
            Assert.False(form.Url.IsEffectivelyVisible);
            form.LogsToWavelog.IsChecked = form.ReportsRig.IsChecked = form.TunesRig.IsChecked = true;
            Assert.True(form.Url.IsEffectivelyVisible);

            void Fill(TextBox box, string text)
            {
                box.Focus();
                box.Text = text;
                settings.Callsign.Focus();
            }
            Fill(form.Url, "not a url");
            Assert.True(form.UrlError.IsVisible);
            Assert.Equal("", form.Url.Text);
            Fill(form.Url, wavelog.Url);
            Assert.False(form.UrlError.IsVisible);
            Fill(form.Token, "wl123");
            Assert.True(form.TokenError.IsVisible);
            Assert.False(form.RefreshStations.IsEnabled);
            Fill(form.Token, "wl2_right");
            await Ui.UntilAsync(() => form.Station.SelectedIndex == 1, "the locations");
            Assert.Equal(("2", "TE5T/P"), (Saved().Wavelog.StationId, Saved().Wavelog.StationCallsign));
            Assert.True(form.Mismatch.IsVisible);
            Assert.DoesNotContain("wl2_right", File.ReadAllText(Path.Combine(_folder, "settings.json")));
            Assert.True(OperatingSystem.IsLinux());
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(_folder, "wavelog-token")));
            form.Station.SelectedIndex = 0;
            Assert.False(form.Mismatch.IsVisible);
            form.BringIntoView();
            await Task.Delay(50);
            form.Test.BringIntoView();
            await Task.Delay(50);
            settings.Click(form.Test);
            await Ui.UntilAsync(() => form.Status.Text == Loc.S("settings.connectedTheTokenCan"), "the test");
            Assert.Contains("dryrun", wavelog.Requests("qso").Single());

            // It follows the rig, and tunes it.
            await Ui.UntilAsync(() => wavelog.Requests("radio").Count > 0, "the rig's frequency");
            var port = FakeWavelog.FreePort();
            form.Port.Value = port;
            await Ui.UntilAsync(() => form.TuneStatus.Text == Loc.F("settings.listeningOn1270", port), "the port");
            using var browser = new HttpClient();
            browser.DefaultRequestHeaders.Add("Origin", new Uri(wavelog.Url).GetLeftPart(UriPartial.Authority));
            var reply = await browser.GetAsync($"http://127.0.0.1:{port}/7030000/cw");
            Assert.True(reply.IsSuccessStatusCode);
            await Ui.UntilAsync(() => window.Session.State.FrequencyHz == 7_030_000, "the tuning");
            await Ui.UntilAsync(() => wavelog.Requests("radio").Any(r => r.Contains("7030000")), "the new frequency");
            await Ui.UntilAsync(() => form.TuneStatus.Text!.Contains('('), "the last request");

            // Another program's log.
            File.WriteAllText(Path.Combine(_folder, "old.adi"), "<call:4>K6NA <qso_date:8>20240102 <time_on:4>0304 <band:3>20m <mode:2>CW <eor>");
            form.PickFile = () => Task.FromResult<string?>(Path.Combine(_folder, "old.adi"));
            form.Import.BringIntoView();
            await Task.Delay(50);
            settings.Click(form.Import);
            await Ui.UntilAsync(() => form.ImportResult.Text == Loc.F("desktopLog.imported", 1, 0), "the import");
            Assert.Single(window.Logbook.File.Read());
            settings.Picture("settings-logbook");
            form.PickFile = () => Task.FromResult<string?>(Path.Combine(_folder, "none.adi"));
            settings.Click(form.Import);
            await Ui.UntilAsync(() => form.ImportResult.Text!.Contains("none.adi"), "the error");
        }, prepare: Own);
    }
}
