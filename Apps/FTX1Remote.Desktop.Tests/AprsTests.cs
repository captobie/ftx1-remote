using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// APRS: packets out of the stand-in radio's sound into the lists and onto the map, and
/// what is sent decoded again. Only the fake radio is keyed, and no map server is asked.
public sealed class AprsTests : IDisposable
{
    private const string KeyOn = "T currVFO 1", KeyOff = "T currVFO 0";
    private const long Hz = 144_390_000;
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;
    private readonly FakeAudioStream _stream = new() { Left = 0.001f, Right = 0.001f };
    private readonly TxRecorder _sent = new();
    private readonly PaintedTiles _tiles = new();

    public void Dispose()
    {
        _stream.Dispose();
        _sent.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    /// A gray tile with an edge.
    private sealed class PaintedTiles : IMapTiles
    {
        public bool Gone;
        public readonly HashSet<(int, int, int)> Asked = [];
        private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAQAAAAEACAAAAAB5Gfe6AAABPElEQVR42u3QAQ0AAAgDoPdPYyxjuFnjEIHMdosAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECPiAcgfCYp3Ces/mTAAAAABJRU5ErkJggg==");

        public Task<byte[]?> GetAsync(int zoom, int x, int y, CancellationToken cancellation)
        {
            Asked.Add((zoom, x, y));
            return Task.FromResult(Gone ? null : Png);
        }

        public void Dispose() { }
    }

    private DesktopSettings Saved() => DesktopSettings.Load(Path.Combine(_folder, "settings.json"));

    /// MAIN on 14.093 USB, SUB on the APRS frequency in FM, as on the user's radio.
    private Task RunAsync(Func<MainWindow, FakeRigctld, Task> test, bool connect = true, Action<DesktopSettings>? prepare = null, int? txPort = null, bool closes = true) => Ui.RunAsync(async () =>
    {
        using var radio = new FakeRigctld();
        radio.Rig.FrontPanel("main usb");
        var settings = Saved();
        (settings.Host, settings.Callsign, settings.AudioChannelsSwapped) = ("127.0.0.1", "TE5T", true);   // the left channel is SUB's
        (settings.Aprs.Decodes, settings.Aprs.Transmits, settings.Aprs.Ssid, settings.Aprs.Latitude, settings.Aprs.Longitude) = (true, true, 7, 41.7083, -72.72);
        prepare?.Invoke(settings);
        settings.Save();
        var window = new MainWindow(settings, radio.Port, TimeSpan.FromMilliseconds(100), new FakeOutput(), _stream.Port, txAudioPort: txPort ?? _sent.Port, dataFolder: _folder) { MapTiles = _tiles };
        window.Session.Options.PollIntervalMs = () => 50;
        window.Show();
        if (connect)
        {
            window.Click(window.Find<Button>("ConnectButton"));
            await Ui.UntilAsync(() => window.Audio.IsStreaming && window.Session.State.SubMode is not null, "the audio");
            await window.Session.SetMainFrequencyAsync(14_093_000);
            await window.Session.SetSubFrequencyAsync(Hz);
            await window.Session.SetSubModeAsync(RigMode.Fm, false);
            window.Find<ToggleButton>("TransmitButton").IsChecked = true;
            await Ui.UntilAsync(() => window.Session.State is { SecondaryFrequencyHz: Hz, SubMode: RigMode.Fm, FrequencyHz: 14_093_000, Ptt: false }
                && window.Session.TxSideSub == false && window.Session.TransmitBlockReason(TransmitAction.PttOn) is null, "the radio");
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
        Assert.False(radio.Since(0).Contains(KeyOn) && !radio.Since(0).Contains(KeyOff), "left keyed");
    });

    /// Packets one after the other, as the radio's sound.
    private static float[] Sound(params (string From, string Info)[] packets) =>
    [
        .. packets.SelectMany(p => new float[4410].Concat(Ax25Encoder.Afsk(Ax25Encoder.LineBits(
            Ax25Encoder.Frame(new("APRS", 0), Ax25Encoder.ParseAddress(p.From)!.Value, [], Encoding.UTF8.GetBytes(p.Info)), Ax25Encoder.Flags(0.3), 3), 44_100, 0.5f))),
        .. new float[4410],
    ];

    /// What was sent, decoded again: from 8 kHz up to the decoder's rate.
    private static List<string> Decode(float[] sent)
    {
        var up = new FTX1RemoteWindows.Services.Digi.DigiResampler(44_100).Convert([.. new float[400], .. sent, .. new float[2000]], 8000);
        var bits = new List<bool>();
        new AfskDemodulator(44_100).Process(up, bits);
        return [.. new Ax25FrameDecoder().Process(bits).Select(f => $"{f.Source.DisplayString}>{Encoding.UTF8.GetString(f.Info)}")];
    }

    private static MenuItem Entry(MainWindow window, string key) => window.ModesMenu().Items.OfType<MenuItem>().Single(i => (string?)i.Header == "APRS")
        .Items.OfType<MenuItem>().Single(i => (string?)i.Header == Loc.S(key));

    private static void Choose(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static AprsListWindow OpenList(MainWindow window, AprsListKind kind)
    {
        Choose(Entry(window, kind == AprsListKind.Stations ? "mainWindow.stationsSLIST" : "mainWindow.messagesMLIST"));
        return window.AprsList(kind)!;
    }

    private static AprsMapWindow OpenMap(MainWindow window)
    {
        Choose(Entry(window, "mainWindow.map"));
        return window.AprsMap!;
    }

    private static MenuItem Offer(AprsListWindow list, object item, string text) => list.Menu(item).Items.OfType<MenuItem>().Single(i => (string?)i.Header == text);

    private static TextBlock Part(MainWindow window, bool sub, string name) => window.GetVisualDescendants().OfType<VfoBoxView>()
        .Single(b => b.FindControl<TextBlock>("SideText")!.Text == (sub ? "SUB" : "MAIN")).FindControl<TextBlock>(name)!;

    /// With no window open: it runs by itself once it is on.
    [Fact]
    public Task DecodesInTheBackground() => RunAsync(async (window, _) =>
    {
        await Ui.UntilAsync(() => Part(window, sub: true, "ReflectorText") is { IsVisible: true, Text: "APRS" }, "SUB's APRS tag");
        Assert.False(Part(window, sub: false, "ReflectorText").IsVisible);
        _stream.Signal = Sound(("W1AW-9", "=4142.50N/07243.20W>on the road"), ("N0CALL", ":BLN1     :net at eight"));
        await Ui.UntilAsync(() => Part(window, sub: true, "CallerText") is { IsVisible: true, Text: "W1AW-9" }, "the callsign");
        window.Picture("aprs-main");
        await Ui.UntilAsync(() => window.AprsStore.Messages.Count == 1, "the bulletin");
        await Ui.UntilAsync(() => !Part(window, sub: true, "CallerText").IsVisible, "the callsign to go");

        // The MENU's FM page leads there too.
        window.Click(window.Find<ToggleButton>("MenuButton"));
        for (var i = 0; window.Session.Menu.Page != MenuPage.Fm; i++)
        {
            Assert.True(i < 40, "the FM page");
            window.Menu.Buttons.Single(b => b.Cell.Top == "▶").Button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(50);
        }
        window.Menu.Buttons.Single(b => b.Cell.Top == "S.LIST" || b.Cell.Bottom?.Invoke() == "S.LIST").Button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var list = window.AprsList(AprsListKind.Stations)!;
        var station = (AprsStation)list.Items.Single(i => ((AprsStation)i).Callsign == "W1AW-9");
        Assert.Equal((AprsSource.Sub, "on the road", "41.7083, -72.7200"), (station.Source, station.Comment, AprsTexts.Position(station)));
        window.Click(window.Find<Button>("ConnectButton"));
        await Ui.UntilAsync(() => !Part(window, sub: true, "ReflectorText").IsVisible, "the tag to go");
    });

    [Fact]
    public Task ListsFilterAndKeepTheirPlace() => RunAsync(async (window, _) =>
    {
        Fill(window);
        var list = OpenList(window, AprsListKind.Stations);
        await Task.Delay(100);
        Assert.Equal((40, "K0AA"), (list.Items.Count, ((AprsStation)list.Items[0]).Callsign));
        Assert.Equal(Loc.P("aprsListWindow.stationCount", 40), list.Count.Text);
        list.Picture("aprs-stations");
        var scroller = list.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Content is ItemsControl);
        scroller.Offset = new Vector(0, 280);
        window.AprsStore.RecordStation("K9ZZ", null, null, null, null, "new", DateTimeOffset.Now, AprsSource.Main);
        await Ui.UntilAsync(() => scroller.Offset.Y == 308, "the place to be kept");
        list.Click(list.Source.Button(AprsSource.Main));
        Assert.All(list.Items, i => Assert.Equal(AprsSource.Main, ((AprsStation)i).Source));
        Assert.Equal(Loc.P("aprsListWindow.stationsShown", 41, list.Items.Count), list.Count.Text);

        Choose(Offer(list, list.Items[0], Loc.F("aprsCompose.messageTo", "K9ZZ")));
        Assert.Equal("K9ZZ", list.Compose!.To.Text);
        list.Compose.Close();
    }, connect: false);

    private static void Fill(MainWindow window)
    {
        var now = DateTimeOffset.Now;
        for (var i = 39; i >= 0; i--)
        {
            window.AprsStore.RecordStation($"K{i % 10}{(char)('A' + i / 10)}{(char)('A' + i % 26)}", 41.2 + i * 0.03, -73.4 + i * 37 % 40 * 0.05, "/", ">", "Monitoring 146.520",
                now.AddMinutes(-7 * i), i % 3 == 0 ? AprsSource.Main : AprsSource.Sub);
        }
        window.AprsStore.RecordMessage("W1AW-9", "TE5T-7", "Are you coming to the field day this year?", "12", now.AddMinutes(-3), AprsSource.Sub);
        window.AprsStore.RecordOutgoing(new AprsMessage { From = "TE5T-7", To = "W1AW-9", Text = "Yes, with the FTX-1!", MessageId = "1", ReceivedAt = now, Delivery = new() { State = AprsDeliveryState.Acked, Attempts = 1 } });
    }

    [Fact]
    public Task BeaconsOnSubAndPutsMainBack() => RunAsync(async (window, radio) =>
    {
        Choose(Entry(window, "aprsTransmit.beaconNow"));
        await Ui.UntilAsync(() => window.AprsTransmitter.IsTransmitting, "the packet");
        // Nothing else transmits meanwhile.
        window.Click(window.Find<Border>("PttButton"));
        Assert.False(window.Session.PttHeld);
        Assert.False(window.Find<Button>("TuneButton").IsEnabled);
        Assert.Equal(CwSendBlockKind.Transmitting, window.CwSender.BlockReason?.Kind);
        Assert.Equal(Loc.S("digiLink.alreadyTransmitting"), window.DigiSender.BlockReason);

        await Ui.UntilAsync(() => _sent.Ended == 1 && radio.Since(0).Any(l => l.StartsWith("W FT0")), "the end");
        Assert.Equal(["TE5T-7>=4142.50N/07243.20W-"], Decode(_sent.Audio(0)));
        var lines = radio.Since(0).Where(l => l is KeyOn or KeyOff || l.StartsWith("W FT0;") && l.EndsWith("0") || l.StartsWith("W FT1;")).ToList();
        Assert.Equal(["FT1", KeyOn, KeyOff, "FT0"], lines.Select(l => l.StartsWith("W ") ? l[2..5] : l));
        await Ui.UntilAsync(() => window.Find<TextBlock>("MessageText").Text == Loc.F("aprsMessaging.beaconSent", "SUB"), "the word about it");
        Assert.Equal(1, _sent.Count);
    });

    [Fact]
    public Task AMessageUntilItIsAcknowledged() => RunAsync(async (window, radio) =>
    {
        var list = OpenList(window, AprsListKind.Messages);
        await Task.Delay(50);
        list.Click(list.NewMessage);
        var compose = list.Compose!;
        await Task.Delay(50);
        compose.Action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal((true, AprsSetupProblem.BadAddressee.Message()), (compose.IsVisible, compose.Problem.Text));
        (compose.To.Text, compose.Text.Text) = ("w1aw-9", "Hello from Linux");
        await Ui.UntilAsync(() => compose.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "16/67"), "the count");
        compose.Picture("aprs-compose");
        compose.Action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Ui.UntilAsync(() => !compose.IsVisible, "the question to close");

        await Ui.UntilAsync(() => ((AprsMessage)list.Items[0]).Delivery!.Attempts == 1 && _sent.Ended == 1, "the message");
        Assert.Equal(["TE5T-7>:W1AW-9   :Hello from Linux{1"], Decode(_sent.Audio(0)));
        Assert.Equal(1, Saved().Aprs.MessageCounter);
        // Its copy from a digipeater isn't listed, nor is the ack; a message to us is, and is
        // acknowledged once.
        _stream.Signal = Sound(("TE5T-7", ":W1AW-9   :Hello from Linux{1"), ("W1AW-9", ":TE5T-7   :ack1"), ("W1AW-9", ":TE5T-7   :Hello back{77"), ("W1AW-9", ":TE5T-7   :Hello back{77"));
        await Ui.UntilAsync(() => window.AprsStore.Messages.Any(m => m.Delivery?.State == AprsDeliveryState.Acked), "the ack");
        await Ui.UntilAsync(() => _sent.Ended == 2, "our ack");
        Assert.Equal(["TE5T-7>:W1AW-9   :ack77"], Decode(_sent.Audio(1)));
        Assert.Equal(["Hello back", "Hello from Linux"], list.Items.Select(i => ((AprsMessage)i).Text));
        list.Picture("aprs-messages");

        var received = list.Items[0];
        Choose(Offer(list, received, Loc.F("aprsMessageList.reply", "W1AW-9")));
        Assert.Equal("W1AW-9", list.Compose!.To.Text);
        list.Compose.Close();
        Choose(Offer(list, list.Items[1], Loc.S("aprsMessageList.sendAgain")));
        await Ui.UntilAsync(() => _sent.Count == 3, "it once more");
    });

    [Theory]
    [InlineData("lock"), InlineData("disconnect"), InlineData("close"), InlineData("link"), InlineData("off")]
    public Task EverythingEndsIt(string how) => RunAsync(async (window, radio) =>
    {
        // Before the packet: on a Raspberry Pi opening it takes as long as one.
        var form = how == "off" ? window.OpenSettings().AprsForm : null;
        Choose(Entry(window, "aprsTransmit.beaconNow"));
        await Ui.UntilAsync(() => radio.Since(0).Contains(KeyOn), "the key");
        switch (how)
        {
            case "lock": window.Find<ToggleButton>("TransmitButton").IsChecked = false; break;
            case "disconnect": window.Click(window.Find<Button>("ConnectButton")); break;
            case "close": window.Close(); break;
            case "off": form!.Transmit.IsChecked = false; break;
            case "link": radio.RigSilent = true; break;
        }
        await Ui.UntilAsync(() => !window.AprsTransmitter.IsTransmitting && _sent.Ended == 1, "the end");
        if (how == "link")
        {
            await Task.Delay(300);
        }
        radio.RigSilent = false;   // after a silence the unkey goes out once it answers
        await Ui.UntilAsync(() => radio.Since(0).Contains(KeyOff), "the unkey");
        await Task.Delay(300);
        Assert.Equal(1, radio.Since(0).Count(l => l == KeyOn));
        if (how is not ("close" or "disconnect" or "link"))
        {
            Assert.True(_sent.Audio(0).Length < 8000 * 1.2, "cut short");
            Assert.False(window.Session.TxSideSub);
        }
    }, prepare: settings => settings.Aprs.TxDelayMs = 1000, closes: how != "close");

    [Fact]
    public async Task SaysWhyItDoesNotSend()
    {
        int nobody;
        using (var port = new TcpListener(IPAddress.Loopback, 0))
        {
            port.Start();
            nobody = ((IPEndPoint)port.LocalEndpoint).Port;
        }
        await RunAsync(async (window, radio) =>
        {
            var list = OpenList(window, AprsListKind.Messages);
            await Task.Delay(50);
            async Task Refused(string why)
            {
                list.Click(list.Beacon);
                await Ui.UntilAsync(() => list.Status.Text == Loc.F("aprsMessaging.beaconNotSent", why), why);
            }
            list.Click(list.Beacon);
            await Ui.UntilAsync(() => list.Status.Text!.StartsWith(Loc.F("aprsMessaging.beaconNotSent", Loc.F("digiLink.audioLinkFailed", ""))), "no way for the sound");
            await window.Session.SetSubModeAsync(RigMode.Usb, false);
            await Ui.UntilAsync(() => window.Session.State.SubMode == RigMode.Usb, "SUB in USB");
            await Refused(Loc.F("aprsTransmit.wrongMode", "144.390"));
            await window.Session.SetSubFrequencyAsync(146_520_000);
            await Ui.UntilAsync(() => window.Session.State.SecondaryFrequencyHz == 146_520_000, "SUB elsewhere");
            await Refused(Loc.F("aprsTransmit.notOnFrequency", "144.390"));
            window.Find<ToggleButton>("TransmitButton").IsChecked = false;
            await window.Session.SetSubFrequencyAsync(Hz);
            await window.Session.SetSubModeAsync(RigMode.Fm, false);
            await Ui.UntilAsync(() => window.Session.State is { SecondaryFrequencyHz: Hz, SubMode: RigMode.Fm }, "SUB back");
            await Refused(Loc.S("transmitGate.transmitDisabled"));
            window.Click(window.Find<Button>("ConnectButton"));
            await Ui.UntilAsync(() => !window.Session.IsConnected, "the end of the connection");
            await Refused(Loc.S("digiLink.notConnected"));

            window.OpenSettings().AprsForm.Transmit.IsChecked = false;
            Assert.Equal((false, true, Loc.S("aprsTransmit.offHint")), (list.Beacon.IsEnabled, list.Settings.IsVisible, list.Status.Text));
            list.UpdateLayout();
            list.Click(list.Settings);
            await Ui.UntilAsync(() => window.SettingsWindow!.AprsForm.Decode.IsFocused, "its settings");
            await Task.Delay(100);
            window.SettingsWindow!.Picture("aprs-settings");
            Assert.DoesNotContain(KeyOn, radio.Since(0));
        }, txPort: nobody);
    }

    [Fact]
    public async Task SettingsApplyAtOnceAndAreKept()
    {
        await RunAsync(async (window, _) =>
        {
            Fill(window);
            var settings = window.OpenSettings();
            var form = settings.AprsForm;
            void Type(TextBox box, string text)
            {
                box.Text = text;
                box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            }
            Assert.Equal("TE5T-7", form.SentAs.Text);
            form.Ssid.SelectedIndex = 0;
            Assert.Equal("TE5T", form.SentAs.Text);
            Type(settings.Callsign, "k6na");
            Assert.Equal("K6NA", form.SentAs.Text);
            Type(form.Latitude, "48,137");
            Type(form.Longitude, "181");
            Assert.Equal(("48.137", "-72.72", Loc.S("settings.aprsTransmit.badCoordinate")), (form.Latitude.Text, form.Longitude.Text, form.TransmitError.Text));
            Type(form.Longitude, "");
            Assert.False(form.TransmitError.IsVisible);
            Type(form.Frequency, "x");
            Assert.Equal(("144.390000", Loc.F("settings.aprsXIsntAFrequency", "x")), (form.Frequency.Text, form.ReceiveError.Text));
            Type(form.Frequency, "144.8");
            Type(form.Path, "WIDE1-1,BAD CALL");
            Assert.Equal(("WIDE2-1", Loc.S("aprsTransmit.badPath")), (form.Path.Text, form.TransmitError.Text));
            Type(form.Path, "wide1-1,wide2-1");
            form.SymbolPreset.SelectedIndex = 2;
            Assert.Equal("/>", form.Symbol.Text);
            Type(form.Symbol, "x");
            Assert.Equal("/>", form.Symbol.Text);
            form.Beacon.SelectedIndex = 2;
            Assert.NotNull(window.AprsMessaging.NextBeaconAt);
            form.Level.Value = -12;
            form.TxDelay.Value = 300;
            // While it is being typed nothing is thrown away.
            form.Stations.Value = 12;
            Assert.Equal(40, window.AprsStore.Stations.Count);
            settings.Close();
            Assert.Equal(12, window.AprsStore.Stations.Count);
            await Task.CompletedTask;
        }, connect: false);
        var saved = Saved().Aprs;
        Assert.Equal((144_800_000L, 0, 48.137, null, "WIDE1-1,WIDE2-1", "/>"), (saved.FrequencyHz, saved.Ssid, saved.Latitude, saved.Longitude, saved.Path, saved.Symbol));
        Assert.Equal((15, -12.0, 300, 12, 1000), (saved.BeaconMinutes, saved.LevelDb, saved.TxDelayMs, saved.MaxStations, saved.MaxMessages));
        Assert.True(saved.IsActive(144_803_000));
        Assert.False(saved.IsActive(144_390_000) || saved.IsActive(null));
    }

    [Fact]
    public Task ClearingAsksFirst() => RunAsync(async (window, _) =>
    {
        Fill(window);
        var settings = window.OpenSettings();
        AskWindow Ask()
        {
            settings.AprsForm.Clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return settings.OwnedWindows.OfType<AskWindow>().Single();
        }
        Ask().Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(50);
        Assert.Equal(40, window.AprsStore.Stations.Count);
        Ask().Action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Ui.UntilAsync(() => window.AprsStore.Stations.Count == 0 && window.AprsStore.Messages.Count == 0, "the end of them");
    }, connect: false);

    [Fact]
    public Task TheMapShowsAndNames() => RunAsync(async (window, _) =>
    {
        var map = OpenMap(window);
        await Task.Delay(100);
        Assert.Contains("144.39", map.EmptyHint.Text);
        map.Picture("aprs-map-empty");
        window.AprsStore.RecordStation("W1AW", 41.7147, -72.7272, "/", "-", "Newington", DateTimeOffset.Now, AprsSource.Main);
        Assert.Equal(11, map.Map.Zoom);
        Assert.InRange(map.Map.Center.Latitude, 41.71, 41.72);
        Fill(window);
        Assert.Equal(11, map.Map.Zoom);   // it doesn't jump about
        map.Click(map.FitAll);
        Assert.InRange(map.Map.Zoom, 7, 9);
        await Task.Delay(100);
        map.Picture("aprs-map");

        var marker = new MapMarker("W1AW", 41.7147, -72.7272, false);
        var at = map.Map.Place(marker);
        Pointer(map, at);
        Assert.Equal("W1AW", map.Map.Selected);
        Assert.StartsWith("W1AW\n41.7147, -72.7272", map.CardText.Text);
        await Task.Delay(50);
        map.Picture("aprs-map-card");

        // The wheel keeps what is under the pointer there; a drag takes it along.
        var zoom = map.Map.Zoom;
        map.MouseWheel(map.Map.TranslatePoint(at, map)!.Value, new Vector(0, 1));
        Assert.Equal(zoom + 1, map.Map.Zoom);
        Assert.True(Point.Distance(at, map.Map.Place(marker)) < 1);
        var from = map.Map.TranslatePoint(new Point(300, 300), map)!.Value;
        map.MouseDown(from, MouseButton.Left);
        map.MouseMove(from + new Point(60, -40));
        map.MouseUp(from + new Point(60, -40), MouseButton.Left);
        Assert.True(Point.Distance(at + new Point(60, -40), map.Map.Place(marker)) < 1);
        Assert.Equal("W1AW", map.Map.Selected);

        map.Click(map.Source.Button(AprsSource.Sub));
        Assert.Null(map.Map.Selected);
        Assert.False(map.Card.IsVisible);
        map.Close();
        Assert.Null(window.AprsMap);
    }, connect: false);

    private static void Pointer(AprsMapWindow map, Point at)
    {
        var point = map.Map.TranslatePoint(at, map)!.Value;
        map.MouseMove(point);
        map.MouseDown(point, MouseButton.Left);
        map.MouseUp(point, MouseButton.Left);
    }

    [Fact]
    public Task SaysThatThereAreNoMapPictures() => RunAsync(async (window, _) =>
    {
        _tiles.Gone = true;
        var map = OpenMap(window);
        await Ui.UntilAsync(() => map.Problem.IsVisible, "the word about it");
        var asked = _tiles.Asked.Count;
        map.Map.ZoomBy(0);
        Assert.Equal(asked, _tiles.Asked.Count);   // not at once again
        _tiles.Gone = false;
        map.Map.ZoomBy(1);
        await Ui.UntilAsync(() => !map.Problem.IsVisible, "it to go");
    }, connect: false);

    [Fact]
    public void TheProjectionIsTheUsualOne()
    {
        // Tile 8/75/95 begins at 74.53125° W, 42.03297° N.
        var world = MapView.World(42.032974, -74.53125);
        Assert.Equal((75, 95), ((int)Math.Round(world.X * 256), (int)Math.Round(world.Y * 256)));
        var (latitude, longitude) = MapView.Degrees(world);
        Assert.Equal((42.032974, -74.53125), (Math.Round(latitude, 6), Math.Round(longitude, 6)));
        Assert.Equal(["50 m", "1 km", "20 km"], new[] { 0.6, 11, 370 }.Select(m => MapView.RulerLength(m).Text));
    }

    /// Asks a stand-in server; what it got it keeps.
    [Fact]
    public async Task KeepsItsTiles()
    {
        using var server = new HttpListener();
        int port;
        using (var free = new TcpListener(IPAddress.Loopback, 0))
        {
            free.Start();
            port = ((IPEndPoint)free.LocalEndpoint).Port;
        }
        server.Prefixes.Add($"http://127.0.0.1:{port}/");
        server.Start();
        var (asked, agent, body) = (new List<string>(), "", new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3, 4, 5 });
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                var context = await server.GetContextAsync();
                asked.Add(context.Request.Url!.AbsolutePath);
                agent = context.Request.UserAgent;
                context.Response.StatusCode = context.Request.Url.AbsolutePath == "/3/9/9.png" ? 404 : 200;
                context.Response.OutputStream.Write(context.Request.Url.AbsolutePath == "/3/1/1.png" ? "<html>log in</html>"u8 : body);
                context.Response.Close();
            }
        });
        var folder = Path.Combine(_folder, "tiles");
        using var tiles = new OsmTiles(folder) { Server = new Uri($"http://127.0.0.1:{port}/") };
        Assert.Equal(body, await tiles.GetAsync(3, 4, 5, default));
        Assert.Equal(body, await tiles.GetAsync(3, 4, 5, default));
        Assert.Null(await tiles.GetAsync(3, 9, 9, default));
        Assert.Null(await tiles.GetAsync(3, 1, 1, default));
        Assert.Equal(["/3/4/5.png", "/3/9/9.png", "/3/1/1.png"], asked);
        Assert.StartsWith("FTX1Remote-Linux/", agent);
        // An old one is asked for again, and is better than none.
        var file = Path.Combine(folder, "3", "4", "5.png");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-8));
        server.Stop();
        Assert.Equal(body, await tiles.GetAsync(3, 4, 5, default));
        using var small = new OsmTiles(folder, maxBytes: 4) { Server = tiles.Server };
        Assert.Null(await small.GetAsync(3, 4, 5, default));
        Assert.False(File.Exists(file));
    }

    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("es"), InlineData("it"), InlineData("fr")]
    public Task FitsAtItsSmallest(string language) => RunAsync(async (window, _) =>
    {
        var before = (CultureInfo.CurrentUICulture, CultureInfo.DefaultThreadCurrentUICulture);
        CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo(language);
        try
        {
            Fill(window);
            foreach (var open in new Window[] { OpenList(window, AprsListKind.Stations), OpenList(window, AprsListKind.Messages), OpenMap(window) })
            {
                (open.Width, open.Height) = (open.MinWidth, open.MinHeight);
                await Task.Delay(100);
                open.UpdateLayout();
                foreach (var control in open.GetVisualDescendants().OfType<Control>().Where(c => c is Button && c.TemplatedParent is null && c.IsEffectivelyVisible))
                {
                    var right = control.TranslatePoint(new(control.Bounds.Width, control.Bounds.Height), open)!.Value;
                    Assert.True(right.X <= open.Width && right.Y <= open.Height, $"{language}: {control} ends at {right}");
                }
                open.Picture($"aprs-{open.GetType().Name}-{open.Title!.Replace(' ', '-')}-{language}");
            }
        }
        finally
        {
            (CultureInfo.CurrentUICulture, CultureInfo.DefaultThreadCurrentUICulture) = before;
        }
    }, connect: false, prepare: settings => settings.Aprs.Transmits = false);
}
