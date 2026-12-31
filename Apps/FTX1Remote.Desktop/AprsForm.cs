using Avalonia.Controls;
using Avalonia.Media;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The settings' APRS section: decoding, and what beacons and messages carry. Everything
/// applies at once; what can't be used is said and kept out.
public sealed class AprsForm : FormPanel
{
    private readonly DesktopSettings _settings;
    private readonly Action _changed;

    internal CheckBox Decode { get; } = Box("settings.decodeAPRS");
    internal TextBox Frequency { get; } = new();
    internal NumericUpDown Tolerance { get; } = Number(AprsSettings.MinTolerance, AprsSettings.MaxTolerance, 1_000);
    internal NumericUpDown Stations { get; } = Number(AprsSettings.MinKept, AprsSettings.MaxKept, 100);
    internal NumericUpDown Messages { get; } = Number(AprsSettings.MinKept, AprsSettings.MaxKept, 100);
    internal Button Clear { get; } = new() { Content = Loc.S("settings.clearHistory") };
    internal TextBlock ReceiveError { get; } = Error();
    internal CheckBox Transmit { get; } = Box("settings.aprsTransmit.enable");
    internal TextBlock SentAs { get; } = new() { TextWrapping = TextWrapping.Wrap };
    internal ComboBox Ssid { get; } = new() { ItemsSource = Enumerable.Range(0, 16).Select(n => n == 0 ? Loc.S("settings.aprsTransmit.ssidNone") : $"-{n}").ToArray() };
    internal TextBox Latitude { get; } = new() { PlaceholderText = "41.7083" };
    internal TextBox Longitude { get; } = new() { PlaceholderText = "-72.7200" };
    internal ComboBox Ambiguity { get; } = new() { ItemsSource = AprsTexts.AmbiguityKeys.Select(Loc.S).ToArray() };
    internal TextBox Symbol { get; } = new() { MaxLength = 2, MinWidth = 60 };
    internal ComboBox SymbolPreset { get; } = new()
    {
        ItemsSource = AprsTexts.Symbols.Select(s => $"{Loc.S(s.NameKey)}  {s.Code}").ToArray(), PlaceholderText = Loc.S("settings.aprsTransmit.symbolPresets"),
    };
    internal TextBox Comment { get; } = new() { MaxLength = 43 };
    internal TextBox Path { get; } = new() { PlaceholderText = AprsTransmitSettings.DefaultPath };
    internal ComboBox Beacon { get; } = new()
    {
        ItemsSource = AprsTransmitSettings.BeaconChoices.Select(m => m == 0 ? Loc.S("settings.aprsTransmit.beaconOff") : Loc.P("settings.aprsTransmit.minutes", m)).ToArray(),
    };
    internal CheckBox AutoAck { get; } = Box("settings.aprsTransmit.autoAck");
    internal Slider Level { get; } = new() { Minimum = AprsTransmitSettings.MinLevelDb, Maximum = AprsTransmitSettings.MaxLevelDb, TickFrequency = 1, IsSnapToTickEnabled = true };
    internal NumericUpDown TxDelay { get; } = Number(AprsTransmitSettings.MinTxDelayMs, AprsTransmitSettings.MaxTxDelayMs, 50);
    internal TextBlock TransmitError { get; } = Error();

    /// <paramref name="whenDone"/> calls back when a field has been typed in.
    public AprsForm(DesktopSettings settings, Action changed, Func<Task> clearHistory, Action<TextBox, Action> whenDone)
    {
        (_settings, _changed) = (settings, changed);
        Margin = default;
        var aprs = settings.Aprs;

        Children.Add(Decode);
        Row("settings.frequencyMHz", Frequency);
        Row("settings.toleranceHz", Tolerance);
        Children.Add(ReceiveError);
        Note("settings.eachReceiverIsDecoded");
        Row("settings.stationsToKeep", Stations);
        Row("settings.messagesToKeep", Messages);
        Children.Add(Clear);
        Children.Add(Transmit);
        Note("desktopAprs.transmitHelp");
        Row("settings.aprsTransmit.sentAs", SentAs);
        Row("settings.aprsTransmit.ssid", Ssid);
        Row("settings.aprsTransmit.latitude", Latitude);
        Row("settings.aprsTransmit.longitude", Longitude);
        Row("settings.aprsTransmit.ambiguity", Ambiguity);
        Row("settings.aprsTransmit.symbol", Symbol, SymbolPreset);
        Row("settings.aprsTransmit.comment", Comment);
        Row("settings.aprsTransmit.path", Path);
        Children.Add(TransmitError);
        Row("settings.aprsTransmit.beaconEvery", Beacon);
        Children.Add(AutoAck);
        var level = new TextBlock { Width = 60, TextAlignment = TextAlignment.Right };
        Row("settings.aprsTransmit.level", Level, level);
        Row("settings.aprsTransmit.txDelayMs", TxDelay);

        Check(Decode, aprs.Decodes, on => aprs.Decodes = on);
        Frequency.Text = FrequencyText.MHz(aprs.FrequencyHz);
        whenDone(Frequency, () =>
        {
            var text = (Frequency.Text ?? "").Trim();
            var hz = FrequencyText.Parse(text);
            Say(ReceiveError, hz switch
            {
                null => Loc.F("settings.aprsXIsntAFrequency", text),
                <= 0 => Loc.S("settings.aprsFrequencyAboveZero"),
                _ => null,
            });
            Take(hz is > 0 && hz != aprs.FrequencyHz, () => aprs.FrequencyHz = hz!.Value);
            Frequency.Text = FrequencyText.MHz(aprs.FrequencyHz);
        });
        Numbers(Tolerance, aprs.ToleranceHz, n => aprs.ToleranceHz = n);
        // Half a number typed must not throw the history away.
        Limit(Stations, aprs.MaxStations, n => aprs.MaxStations = n);
        Limit(Messages, aprs.MaxMessages, n => aprs.MaxMessages = n);
        Clear.Click += async (_, _) => await clearHistory();

        Check(Transmit, aprs.Transmits, on => aprs.Transmits = on);
        Choice(Ssid, Math.Clamp(aprs.Ssid, 0, 15), n => aprs.Ssid = n);
        Latitude.Text = AprsTexts.Coordinate(aprs.Latitude);
        Longitude.Text = AprsTexts.Coordinate(aprs.Longitude);
        whenDone(Latitude, () => TakeCoordinate(Latitude, 90, aprs.Latitude, v => aprs.Latitude = v));
        whenDone(Longitude, () => TakeCoordinate(Longitude, 180, aprs.Longitude, v => aprs.Longitude = v));
        Choice(Ambiguity, Math.Clamp(aprs.Ambiguity, 0, 4), n => aprs.Ambiguity = n);
        Symbol.Text = aprs.Symbol;
        whenDone(Symbol, TakeSymbol);
        SymbolPreset.SelectionChanged += (_, _) =>
        {
            if (SymbolPreset.SelectedIndex is >= 0 and var index)
            {
                Symbol.Text = AprsTexts.Symbols[index].Code;
                TakeSymbol();
            }
        };
        Comment.Text = aprs.Comment;
        whenDone(Comment, () =>
        {
            var comment = Comment.Text = AprsOutgoing.Sanitized(Comment.Text ?? "");
            Take(comment != aprs.Comment, () => aprs.Comment = comment);
        });
        Path.Text = aprs.Path;
        whenDone(Path, () =>
        {
            var path = (Path.Text ?? "").Trim().ToUpperInvariant();
            var usable = Ax25Encoder.ParsePath(path) is not null;
            Say(TransmitError, usable ? null : Loc.S("aprsTransmit.badPath"));
            Take(usable && path != aprs.Path, () => aprs.Path = path);
            Path.Text = aprs.Path;
        });
        Choice(Beacon, Math.Max(0, Array.IndexOf(AprsTransmitSettings.BeaconChoices, aprs.BeaconMinutes)), n => aprs.BeaconMinutes = AprsTransmitSettings.BeaconChoices[n]);
        Check(AutoAck, aprs.AutoAck, on => aprs.AutoAck = on);
        Level.Value = aprs.LevelDb;
        level.Text = $"{Level.Value:0} dBFS";
        Level.ValueChanged += (_, e) =>
        {
            level.Text = $"{e.NewValue:0} dBFS";
            Take(true, () => aprs.LevelDb = Math.Round(e.NewValue));
        };
        Numbers(TxDelay, aprs.TxDelayMs, n => aprs.TxDelayMs = n);
        ShowSentAs();

        void TakeSymbol()
        {
            var symbol = Symbol.Text ?? "";
            var usable = AprsTexts.IsSymbol(symbol);
            Say(TransmitError, usable ? null : Loc.S("aprsMessaging.badSymbol"));
            Take(usable && symbol != aprs.Symbol, () => aprs.Symbol = symbol);
            Symbol.Text = aprs.Symbol;
        }
    }

    /// The callsign may have changed.
    public void ShowSentAs() =>
        SentAs.Text = AprsTransmitSettings.SourceCallFor(_settings.Callsign, _settings.Aprs.Ssid) ?? Loc.S("settings.aprsTransmit.needCallsign");

    private void TakeCoordinate(TextBox box, double limit, double? now, Action<double?> set)
    {
        var usable = AprsTexts.ParseCoordinate(box.Text ?? "", limit, out var value);
        Say(TransmitError, usable ? null : Loc.S("settings.aprsTransmit.badCoordinate"));
        Take(usable && value != now, () => set(value));
        box.Text = AprsTexts.Coordinate(usable ? value : now);
    }

    private void Take(bool changed, Action set)
    {
        if (changed)
        {
            set();
            _settings.Save();
            ShowSentAs();
            _changed();
        }
    }

    private void Check(CheckBox box, bool on, Action<bool> set)
    {
        box.IsChecked = on;
        box.IsCheckedChanged += (_, _) => Take(true, () => set(box.IsChecked == true));
    }

    private void Choice(ComboBox box, int index, Action<int> set)
    {
        box.SelectedIndex = index;
        box.SelectionChanged += (_, _) => Take(box.SelectedIndex >= 0, () => set(box.SelectedIndex));
    }

    private void Numbers(NumericUpDown box, int value, Action<int> set)
    {
        box.Value = value;
        box.ValueChanged += (_, e) => Take(e.NewValue is not null, () => set((int)e.NewValue!.Value));   // null while it is being typed
    }

    private void Limit(NumericUpDown box, int value, Action<int> set)
    {
        var taken = value;
        box.Value = value;
        box.Spinned += (_, _) => TakeLimit();
        box.LostFocus += (_, _) => TakeLimit();
        box.DetachedFromVisualTree += (_, _) => TakeLimit();

        void TakeLimit()
        {
            if (box.Value is { } number && (int)number != taken)
            {
                Take(true, () => set(taken = (int)number));
            }
        }
    }

    private static void Say(TextBlock block, string? text) => (block.Text, block.IsVisible) = (text, text is not null);

    private static TextBlock Error() => new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed, IsVisible = false };

    private static CheckBox Box(string key) => new() { Content = new TextBlock { Text = Loc.S(key), TextWrapping = TextWrapping.Wrap } };
}
