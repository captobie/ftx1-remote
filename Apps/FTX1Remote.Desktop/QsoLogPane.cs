using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// Log QSO: the Windows app's CwLogPane, logging to the app's own file and Wavelog.
/// Their call is the sender's, the one {CALL} stands for. Time on is when it was filled
/// in, time off when Log QSO is pressed; frequency, mode and power are the transmitting
/// side's then. The fields clear once every logbook has it.
public sealed class QsoLogPane : UserControl
{
    private static readonly FontFamily Mono = new("DejaVu Sans Mono, Liberation Mono, monospace");
    private static readonly IBrush Green = new SolidColorBrush(Color.Parse("#2FA84F"));
    /// Not the accent colour, which may look like one of the other two.
    private static readonly IBrush Blue = new SolidColorBrush(Color.Parse("#3B8EEA"));

    private readonly CwSender _sender;
    private readonly Func<CwTransmitter?> _transmitter;
    private readonly WorkedStationsStore _worked;
    private readonly Logbook _logbook;
    private readonly DesktopSettings _settings;
    private readonly DispatcherTimer _rigTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private DateTimeOffset? _timeOn;
    private string _shownCall = "";
    private bool _isLogging;
    private bool _updating;

    internal TextBlock Destination { get; } = new() { FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
    internal TextBox TheirCall { get; } = new() { Width = 130, PlaceholderText = Loc.S("common.theirCall") };
    internal TextBlock TimeOn { get; } = new() { FontFamily = Mono, MinWidth = 96, VerticalAlignment = VerticalAlignment.Center };
    internal Button ResetTimeOn { get; } = new() { Content = "↻" };
    internal TextBlock Worked { get; } = new() { VerticalAlignment = VerticalAlignment.Center };
    internal TextBox RstSent { get; } = new() { Width = 60, Text = QsoLogging.DefaultCwRst };
    internal TextBox RstReceived { get; } = new() { Width = 60, Text = QsoLogging.DefaultCwRst };
    internal TextBox StationName { get; } = new() { Width = 130, PlaceholderText = Loc.S("common.name") };
    internal TextBox Comment { get; } = new() { PlaceholderText = Loc.S("common.comment") };
    internal TextBlock Rig { get; } = new() { FontFamily = Mono, VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock Result { get; } = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    internal Button Retry { get; } = new();
    internal Button DismissRetry { get; } = new() { Content = "✕" };
    private readonly StackPanel _retry;
    internal Button Log { get; } = new() { Content = Loc.S("cwLogPane.logQSO"), Classes = { "accent" } };

    public QsoLogPane(CwSender sender, Func<CwTransmitter?> transmitter, WorkedStationsStore worked, Logbook logbook, DesktopSettings settings)
    {
        (_sender, _transmitter, _worked, _logbook, _settings) = (sender, transmitter, worked, logbook, settings);
        ToolTip.SetTip(TheirCall, Loc.S("cwLogPane.theStationYoureWorking"));
        AutomationProperties.SetName(TheirCall, Loc.S("common.theirCall"));
        UppercaseText.Follow(TheirCall);
        TheirCall.TextChanged += (_, _) =>
        {
            if (!_updating)
            {
                _sender.TheirCall = (TheirCall.Text ?? "").Trim();
                ShowCall();
            }
        };
        ToolTip.SetTip(ResetTimeOn, Loc.S("cwLogPane.setTheTimeOn"));
        AutomationProperties.SetName(ResetTimeOn, Loc.S("cwLogPane.setTheTimeOn"));
        ResetTimeOn.Click += (_, _) =>
        {
            _timeOn = DateTimeOffset.UtcNow;
            ShowTimeOn();
        };
        AutomationProperties.SetName(RstSent, Loc.S("cwLogPane.rSTSent"));
        AutomationProperties.SetName(RstReceived, Loc.S("cwLogPane.rSTReceived"));
        AutomationProperties.SetName(StationName, Loc.S("common.name"));
        AutomationProperties.SetName(Comment, Loc.S("common.comment"));
        ToolTip.SetTip(Rig, Loc.S("cwLogPane.loggedFromTheTransmitting"));
        ToolTip.SetTip(Log, Loc.S("cwLogPane.logThisQSOCtrl"));
        Log.Click += async (_, _) => await LogAsync();
        Retry.Click += async (_, _) => await RetryAsync();
        DismissRetry.Click += (_, _) =>
        {
            _logbook.NotInWavelog.RemoveAt(0);
            ShowRetry();
        };
        _retry = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, IsVisible = false, Children = { Retry, DismissRetry } };

        var head = Row("Auto,*", new TextBlock { Text = Loc.S("cwLogPane.logQSO"), FontWeight = FontWeight.SemiBold }, Destination);
        Destination.HorizontalAlignment = HorizontalAlignment.Right;
        var on = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Label("cwLogPane.on"), TimeOn, ResetTimeOn } };
        var call = new WrapPanel { ItemSpacing = 12, LineSpacing = 6, Children = { TheirCall, on, Worked } };
        var fields = Row("Auto,Auto,Auto,Auto,Auto,*", Label("cwLogPane.rSTSent"), RstSent, Label("cwLogPane.rSTReceived"), RstReceived, StationName, Comment);
        var action = Row("Auto,*,Auto,Auto", Rig, Result, _retry, Log);
        Content = new StackPanel { Spacing = 8, Children = { head, call, fields, action } };
        ShowTimeOn();
        ShowCall();
        ShowRig();
        ShowRetry();

        static TextBlock Label(string key) => new() { Text = Loc.S(key), Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
        static Grid Row(string columns, params Control[] controls)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), ColumnSpacing = 8 };
            foreach (var (column, control) in controls.Index())
            {
                Grid.SetColumn(control, column);
                row.Children.Add(control);
            }
            return row;
        }
    }

    /// Green: worked on this band; orange: on others; blue: never.
    public static IBrush ColorOf(WorkedStations.Status status) => status switch
    {
        WorkedStations.Status.ThisBand => Green,
        WorkedStations.Status.OtherBand => Brushes.DarkOrange,
        _ => Blue,
    };

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _sender.Changed += ShowCall;
        _worked.Changed += ShowWorked;
        _rigTimer.Tick += OnTick;
        _rigTimer.Start();
        ShowCall();
        ShowWorked();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _rigTimer.Stop();
        _rigTimer.Tick -= OnTick;
        _sender.Changed -= ShowCall;
        _worked.Changed -= ShowWorked;
    }

    private void OnTick(object? sender, EventArgs e) => ShowRig();

    private string Call => _sender.TheirCall.Trim().ToUpperInvariant();

    /// The box follows the sender's; the time on starts when it is filled.
    private void ShowCall()
    {
        var call = Call;
        if ((TheirCall.Text ?? "").Trim().ToUpperInvariant() != call)
        {
            _updating = true;
            TheirCall.Text = call;
            TheirCall.CaretIndex = call.Length;
            _updating = false;
        }
        Log.IsEnabled = !_isLogging && call.Length > 0;
        if (call == _shownCall)
        {
            return;
        }
        if (call.Length == 0)
        {
            _timeOn = null;
        }
        else if (_shownCall.Length == 0)
        {
            _timeOn = DateTimeOffset.UtcNow;
            SetResult(null, null);
        }
        _shownCall = call;
        ShowTimeOn();
        ShowWorked();
    }

    private void ShowTimeOn() => TimeOn.Text = _timeOn is { } on ? on.UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " UTC" : "—";

    private void ShowWorked()
    {
        var (text, status, bands) = QsoLogging.WorkedLine(_worked, Call);
        Worked.Text = text;
        Worked.IsVisible = text.Length > 0;
        if (status is { } known)
        {
            Worked.Foreground = ColorOf(known);
        }
        else
        {
            Worked.ClearValue(TextBlock.ForegroundProperty);
        }
        ToolTip.SetTip(Worked, bands);
    }

    private void ShowRig()
    {
        var tx = _transmitter();
        Rig.Text = tx is { } t
            ? $"{(t.FrequencyHz > 0 ? (t.FrequencyHz / 1_000_000.0).ToString("0.0000", CultureInfo.InvariantCulture) : "—")} MHz  "
              + $"{(t.IsC4fm ? "C4FM" : t.Mode?.DisplayName() ?? "—")}  {(t.PowerLevel is { } p ? $"{Math.Round(p * 100):0} W" : "— W")}"
            : "— MHz  —  — W";
        Rig.Opacity = tx is null ? 0.5 : 1;
        Destination.Text = Loc.F("cwLogPane.toX", _logbook.Destinations);
    }

    private void SetResult(QsoLogResult? kind, string? text)
    {
        Result.Text = text ?? "";
        Result.Foreground = kind switch
        {
            QsoLogResult.Success => Green,
            QsoLogResult.Warning => Brushes.DarkOrange,
            QsoLogResult.Failure => Brushes.OrangeRed,
            _ => Brushes.Gray,
        };
    }

    /// The button, and Ctrl+L.
    public async Task LogAsync()
    {
        if (Call.Length == 0 || _isLogging)
        {
            return;
        }
        var (made, problem) = QsoLogging.Make(new QsoLogging.Fields(Call, _timeOn, RstSent.Text ?? "", RstReceived.Text ?? "",
            StationName.Text ?? "", Comment.Text ?? "", _settings.Callsign, _settings.GridSquare), _transmitter());
        if (made is not { } qso)
        {
            SetResult(QsoLogResult.Failure, problem);
            return;
        }
        SetLogging(true);
        var outcomes = await _logbook.LogAsync(qso);
        SetLogging(false);
        if (outcomes.Primary is QsoLogOutcome.Logged)
        {
            _worked.Reload();
        }
        var report = QsoLogging.Report(outcomes, qso.Call, _logbook.FileName);
        if (report.RetryWavelog)
        {
            _logbook.NotInWavelog.Add(qso);
            ShowRetry();
            // The file has it: pressing Log QSO again would put it there twice.
            ClearIfStill(qso.Call);
        }
        Finish(report, qso);
    }

    private async Task RetryAsync()
    {
        if (_isLogging || _logbook.NotInWavelog.FirstOrDefault() is not { } qso)
        {
            return;
        }
        SetLogging(true);
        var outcome = await _logbook.LogToWavelogAsync(qso);
        SetLogging(false);
        var report = QsoLogging.ReportRetry(outcome, qso.Call);
        if (report.Done)
        {
            _logbook.NotInWavelog.Remove(qso);
            ShowRetry();
        }
        SetResult(report.Result, report.Text);
    }

    private void Finish(QsoLogReport report, LoggedQso qso)
    {
        if (report.Done)
        {
            ClearIfStill(qso.Call);
        }
        SetResult(report.Result, report.Text);
    }

    private void SetLogging(bool on)
    {
        _isLogging = on;
        Log.IsEnabled = !on && Call.Length > 0;
        _retry.IsEnabled = !on;
        if (on)
        {
            SetResult(null, Loc.S("cwLogPane.logging"));
        }
    }

    /// The oldest that Wavelog doesn't have.
    private void ShowRetry()
    {
        _retry.IsVisible = _logbook.NotInWavelog.Count > 0;
        if (_logbook.NotInWavelog.FirstOrDefault() is not { } qso)
        {
            return;
        }
        Retry.Content = Loc.F("cwLogPane.retryWavelogX", qso.Call);
        ToolTip.SetTip(Retry, Loc.F("cwLogPane.sendXToWavelog", qso.Call, _logbook.FileName));
        ToolTip.SetTip(DismissRetry, Loc.F("cwLogPane.dontSendXTo", qso.Call));
        AutomationProperties.SetName(DismissRetry, Loc.F("cwLogPane.dontSendXTo", qso.Call));
    }

    /// Unless the next one was begun meanwhile.
    private void ClearIfStill(string call)
    {
        if (Call != call)
        {
            return;
        }
        _sender.TheirCall = "";
        ShowCall();
        RstSent.Text = RstReceived.Text = QsoLogging.DefaultCwRst;
        StationName.Text = Comment.Text = "";
    }
}
