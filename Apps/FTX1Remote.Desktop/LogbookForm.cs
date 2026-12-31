using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The settings' Logbook section: the ADIF file, and Wavelog's three parts, which can be
/// on without each other. Everything applies at once.
public sealed class LogbookForm : UserControl
{
    private enum Tone { Plain, Good, Warning, Bad }

    private readonly DesktopSettings _settings;
    private readonly Logbook _logbook;
    /// Null until they were asked for: the chosen one is all that is known then.
    private List<Wavelog.Station>? _stations;
    private bool _busy;
    private bool _filling;

    internal SelectableTextBlock FilePath { get; } = new() { TextWrapping = TextWrapping.Wrap };
    internal Button Import { get; } = new() { Content = Loc.S("desktopLog.importAdif") };
    internal TextBlock ImportResult { get; } = Line();
    internal CheckBox LogsToWavelog { get; } = Box("settings.alsoLogQSOsTo", null);
    internal CheckBox ReportsRig { get; } = Box("settings.sendRigFrequencyAnd", "settings.wavelogsQSOFormAnd");
    internal CheckBox TunesRig { get; } = Box("settings.tuneTheRigFrom", "settings.clickingASpotIn");
    internal TextBox Url { get; } = new() { PlaceholderText = "https://log.example.org" };
    internal TextBlock UrlError { get; } = Line();
    internal TextBox Token { get; } = new() { PasswordChar = '•', RevealPassword = false, PlaceholderText = "wl2_…" };
    internal TextBlock TokenError { get; } = Line();
    internal ComboBox Station { get; } = new();
    internal Button RefreshStations { get; } = new() { Content = Loc.S("common.refresh") };
    internal TextBlock Mismatch { get; } = Line();
    internal Button Test { get; } = new() { Content = Loc.S("settings.test") };
    internal TextBlock Status { get; } = Line();
    internal TextBox RadioName { get; } = new() { PlaceholderText = WavelogSettings.DefaultRadioName, MaxLength = 250 };
    internal TextBlock ReportStatus { get; } = Line();
    internal NumericUpDown Port { get; } = FormPanel.Number(1024, 65535, 1);
    internal TextBlock TuneStatus { get; } = Line();
    private readonly FormPanel _access = Group(), _logging = Group(), _reporting = Group(), _tuning = Group();

    /// The file to import; the tests put their own here.
    internal Func<Task<string?>> PickFile { get; set; }

    /// <paramref name="whenDone"/> calls back when a field has been typed in.
    public LogbookForm(DesktopSettings settings, Logbook logbook, Action<TextBox, Action> whenDone)
    {
        (_settings, _logbook) = (settings, logbook);
        var wavelog = settings.Wavelog;
        PickFile = async () =>
        {
            var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.S("desktopLog.importAdif"),
                FileTypeFilter = [new FilePickerFileType("ADIF") { Patterns = ["*.adi", "*.adif", "*.ADI", "*.ADIF"] }],
            });
            return files.Count > 0 ? files[0].TryGetLocalPath() : null;
        };

        FilePath.Text = logbook.File.Path;
        var form = Group();
        form.Row("desktopLog.logFile", FilePath);
        form.Note("desktopLog.logFileHelp");
        form.Children.Add(Beside(Import, ImportResult));
        form.Note("desktopLog.importHelp");
        form.Children.AddRange([LogsToWavelog, ReportsRig, TunesRig, _access, _logging, _reporting, _tuning]);
        _access.Row("settings.uRL", Url);
        _access.Children.Add(UrlError);
        _access.Row("settings.aPIToken", Token);
        _access.Children.Add(TokenError);
        _access.Note("desktopLog.tokenHelp");
        _logging.Row("settings.stationLocation", Station, RefreshStations);
        _logging.Children.Add(Mismatch);
        _logging.Children.Add(Beside(Test, Status));
        ToolTip.SetTip(Test, Loc.S("settings.wavelogsDryRunChecks"));
        _reporting.Row("settings.radioName", RadioName);
        _reporting.Note("settings.theRadioWavelogShows");
        _reporting.Children.Add(ReportStatus);
        _tuning.Row("settings.listenOnPort", Port);
        _tuning.Note("settings.thePortInWavelogs");
        _tuning.Children.Add(TuneStatus);
        Content = form;

        Import.Click += async (_, _) => await ImportAsync();
        LogsToWavelog.IsChecked = wavelog.Enabled;
        ReportsRig.IsChecked = wavelog.CatEnabled;
        TunesRig.IsChecked = wavelog.TuneEnabled;
        LogsToWavelog.IsCheckedChanged += (_, _) =>
        {
            wavelog.Enabled = LogsToWavelog.IsChecked == true;
            Apply();
            LoadStationsOnce();
        };
        ReportsRig.IsCheckedChanged += (_, _) =>
        {
            wavelog.CatEnabled = ReportsRig.IsChecked == true;
            Apply();
        };
        TunesRig.IsCheckedChanged += (_, _) =>
        {
            wavelog.TuneEnabled = TunesRig.IsChecked == true;
            Apply();
        };
        Url.Text = wavelog.Url;
        whenDone(Url, TakeUrl);
        Token.Text = settings.WavelogToken.Read();
        whenDone(Token, TakeToken);
        RadioName.Text = wavelog.RadioName;
        whenDone(RadioName, () =>
        {
            var name = RadioName.Text = (RadioName.Text ?? "").Trim();
            if (name != wavelog.RadioName)
            {
                wavelog.RadioName = name;
                Apply();
            }
        });
        Port.Value = wavelog.TunePort;
        Port.ValueChanged += (_, e) =>
        {
            if (e.NewValue is { } port)   // null while it is being typed
            {
                wavelog.TunePort = (int)port;
                Apply();
            }
        };
        RefreshStations.Click += async (_, _) => await LoadStationsAsync();
        Test.Click += async (_, _) => await TestAsync();
        Station.SelectionChanged += (_, _) =>
        {
            if (!_filling && Station.SelectedIndex >= 0 && Station.SelectedIndex < _stations?.Count)
            {
                Choose(_stations[Station.SelectedIndex]);
                Say(Status, "", Tone.Plain);
                Apply();
            }
        };
        FillStations();
        Refresh();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _logbook.Reporter.Changed += Refresh;
        _logbook.Tuner.Changed += RefreshLater;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _logbook.Reporter.Changed -= Refresh;
        _logbook.Tuner.Changed -= RefreshLater;
    }

    /// The tuner's events come from any thread.
    private void RefreshLater() => Dispatcher.UIThread.Post(Refresh);

    private void Apply()
    {
        _settings.Save();
        _logbook.Apply();
        Refresh();
    }

    private void TakeUrl()
    {
        var url = (Url.Text ?? "").Trim();
        var usable = url.Length == 0 || Wavelog.ApiUrl(url, "qso") is not null;
        Say(UrlError, usable ? "" : Loc.F("settings.xIsntAWavelogUrl", url), Tone.Bad);
        if (usable && url != _settings.Wavelog.Url)
        {
            _settings.Wavelog.Url = url;
            _stations = null;
            Apply();
            LoadStationsOnce();
        }
        Url.Text = _settings.Wavelog.Url;
    }

    private void TakeToken()
    {
        var token = Token.Text = (Token.Text ?? "").Trim();
        if (token == _settings.WavelogToken.Read())
        {
            return;
        }
        try
        {
            _settings.WavelogToken.Write(token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say(TokenError, ex.Message, Tone.Bad);
            return;
        }
        _stations = null;
        Apply();
        LoadStationsOnce();
    }

    /// API v1's keys lack the prefix; v2 refuses them with a less helpful message.
    private bool HasOldKey => Token.Text is { Length: > 0 } token && !token.StartsWith(Wavelog.TokenPrefix, StringComparison.Ordinal);
    private bool HasAccess => _settings.Wavelog.Url.Length > 0 && Token.Text is { Length: > 0 } && !HasOldKey;

    private void Refresh()
    {
        var wavelog = _settings.Wavelog;
        _access.IsVisible = wavelog.Enabled || wavelog.CatEnabled || wavelog.TuneEnabled;
        _logging.IsVisible = wavelog.Enabled;
        _reporting.IsVisible = wavelog.CatEnabled;
        _tuning.IsVisible = wavelog.TuneEnabled;
        Say(TokenError, HasOldKey ? Loc.S("settings.thisLooksLikeAn") : "", Tone.Warning);
        RefreshStations.IsEnabled = !_busy && HasAccess;
        Test.IsEnabled = !_busy && HasAccess && wavelog.StationId.Length > 0;

        // Wavelog files a QSO under its location's callsign, whatever the QSO says.
        var (mine, theirs) = (_settings.Callsign, wavelog.StationCallsign);
        var differs = mine.Length > 0 && theirs.Length > 0 && !mine.Equals(theirs, StringComparison.OrdinalIgnoreCase);
        Say(Mismatch, differs ? Loc.F("settings.settingsStationsCallsignX", mine, theirs, theirs, mine) : "", Tone.Warning);

        switch (_logbook.Reporter.LastResult)
        {
            case { Error: { } error }: Say(ReportStatus, error, Tone.Bad); break;
            case { } result: Say(ReportStatus, Loc.F("settings.wavelogUpdatedX", result.At.ToLocalTime()), Tone.Good); break;
            default: Say(ReportStatus, Loc.S("settings.sentOnceTheRig"), Tone.Plain); break;
        }
        switch (_logbook.Tuner.State)
        {
            case WavelogTuneListener.ListenerState.Failed(var message):
                Say(TuneStatus, message, Tone.Bad);
                break;
            case WavelogTuneListener.ListenerState.Listening when WavelogTuneRequest.OriginOfWavelogUrl(wavelog.Url) is null:
                Say(TuneStatus, Loc.S("settings.setTheWavelogURL"), Tone.Warning);
                break;
            case WavelogTuneListener.ListenerState.Listening when _logbook.Tuner.LastEvent is { } last:
                Say(TuneStatus, $"{last.Text} ({last.At.ToLocalTime():HH:mm:ss})", last.Ok ? Tone.Good : Tone.Warning);
                break;
            case WavelogTuneListener.ListenerState.Listening(var port):
                Say(TuneStatus, Loc.F("settings.listeningOn1270", port), Tone.Plain);
                break;
            default:
                Say(TuneStatus, "", Tone.Plain);
                break;
        }
    }

    private void Choose(Wavelog.Station station)
    {
        var wavelog = _settings.Wavelog;
        (wavelog.StationId, wavelog.StationName, wavelog.StationCallsign) = (station.Id, station.Name, station.Callsign);
    }

    private void FillStations()
    {
        var wavelog = _settings.Wavelog;
        _filling = true;
        List<Wavelog.Station> stations = _stations
            ?? (wavelog.StationId.Length > 0 ? [new(wavelog.StationId, wavelog.StationName, wavelog.StationCallsign, "", false)] : []);
        Station.ItemsSource = stations.Select(Title).ToArray();
        Station.PlaceholderText = Loc.S("settings.none");
        Station.SelectedIndex = stations.FindIndex(s => s.Id == wavelog.StationId);
        _filling = false;

        static string Title(Wavelog.Station station)
        {
            var name = station.Name.Length == 0 ? Loc.F("settings.locationX", station.Id) : station.Name;
            return station.Callsign.Length == 0 ? name : $"{name} ({station.Callsign})";
        }
    }

    private void LoadStationsOnce()
    {
        if (_settings.Wavelog.Enabled && _stations is null && !_busy && HasAccess && TopLevel.GetTopLevel(this) is { IsVisible: true })
        {
            _ = LoadStationsAsync();
        }
    }

    private Task LoadStationsAsync() => AskWavelogAsync(async (url, token) =>
    {
        _stations = await Wavelog.StationsAsync(url, token);
        if ((_stations.FirstOrDefault(s => s.Id == _settings.Wavelog.StationId) ?? _stations.FirstOrDefault(s => s.IsActive) ?? _stations.FirstOrDefault()) is { } pick)
        {
            Choose(pick);
            _settings.Save();
        }
        FillStations();
        Say(Status, _stations.Count == 0 ? Loc.S("settings.thisWavelogAccountHas") : "", Tone.Bad);
    });

    /// The API's dry run with a made-up QSO: nothing is written there.
    private Task TestAsync() => AskWavelogAsync(async (url, token) =>
    {
        var now = DateTimeOffset.UtcNow;
        var qso = new LoggedQso { Call = "TE5T", Start = now, End = now, FrequencyHz = 14_025_000, Mode = "CW", MyCall = _settings.Callsign };
        if (await Wavelog.LogAsync(qso, url, token, _settings.Wavelog.StationId, dryRun: true) is Wavelog.LogResult.Rejected(var reason))
        {
            Say(Status, reason, Tone.Bad);
        }
        else
        {
            Say(Status, Loc.S("settings.connectedTheTokenCan"), Tone.Good);
        }
    });

    private async Task AskWavelogAsync(Func<string, string, Task> ask)
    {
        _busy = true;
        Say(Status, "", Tone.Plain);
        Refresh();
        try
        {
            await ask(_settings.Wavelog.Url, _settings.WavelogToken.Read());
        }
        catch (Wavelog.ApiException ex)
        {
            Say(Status, ex.Message, Tone.Bad);
        }
        finally
        {
            _busy = false;
            Refresh();
        }
    }

    private async Task ImportAsync()
    {
        if (await PickFile() is not { } path)
        {
            return;
        }
        Import.IsEnabled = false;
        try
        {
            var (added, present) = await Task.Run(() => _logbook.File.Import(path));
            Say(ImportResult, added + present == 0 ? Loc.F("desktopLog.noQsos", System.IO.Path.GetFileName(path)) : Loc.F("desktopLog.imported", added, present),
                added + present == 0 ? Tone.Warning : Tone.Good);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say(ImportResult, ex.Message, Tone.Bad);
        }
        Import.IsEnabled = true;
    }

    private static void Say(TextBlock line, string text, Tone tone)
    {
        line.Text = text;
        line.IsVisible = text.Length > 0;
        if (tone == Tone.Plain)
        {
            line.ClearValue(TextBlock.ForegroundProperty);
        }
        else
        {
            line.Foreground = tone switch { Tone.Good => Brushes.Green, Tone.Warning => Brushes.DarkOrange, _ => Brushes.OrangeRed };
        }
    }

    private static TextBlock Line() => new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
    private static FormPanel Group() => new() { Margin = default };

    private static CheckBox Box(string key, string? tipKey)
    {
        var box = new CheckBox { Content = new TextBlock { Text = Loc.S(key), TextWrapping = TextWrapping.Wrap } };
        ToolTip.SetTip(box, tipKey is null ? null : Loc.S(tipKey));
        return box;
    }

    private static Grid Beside(Control button, Control text)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12, Children = { button, text } };
        Grid.SetColumn(text, 1);
        return row;
    }
}
