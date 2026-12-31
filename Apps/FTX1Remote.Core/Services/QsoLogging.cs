using System.Globalization;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services.Digi;

namespace FTX1RemoteWindows.Services;

/// The side the rig transmits on, as a QSO is logged: frequency,
/// mode (C4FM is a flag, as in RigState) and the RF power setting (0–1). From the
/// RTTY/PSK window also what is sent as sound, which the rig can't tell.
public readonly record struct CwTransmitter(long FrequencyHz, RigMode? Mode, bool IsC4fm, double? PowerLevel, DigiMode? Digi = null)
{
    /// As logged, for the screen.
    public string? ModeTitle => Digi?.Title() ?? (IsC4fm ? "C4FM" : Mode?.DisplayName());

    /// The same transmitter with an RTTY/PSK signal <paramref name="toneHz"/> into its
    /// audio: the signal's own frequency in USB and LSB, the dial in other modes.
    public CwTransmitter WithSignal(DigiMode mode, double toneHz) => this with
    {
        Digi = mode,
        FrequencyHz = FrequencyHz <= 0 || IsC4fm ? FrequencyHz : Mode switch
        {
            RigMode.Usb or RigMode.DataUsb => FrequencyHz + (long)Math.Round(toneHz),
            RigMode.Lsb => FrequencyHz - (long)Math.Round(toneHz),
            _ => FrequencyHz,
        },
    };
}

/// The sender of a mode, as far as the log pane needs it: whom it is working.
public interface IHasTheirCall
{
    string TheirCall { get; set; }
    event Action? Changed;
}

/// What happened to a QSO handed to the logbook.
public abstract record QsoLogOutcome
{
    /// Found in the logbook's file afterward, or written there by this program.
    public sealed record Logged : QsoLogOutcome;
    /// Sent, but not (yet) in the log — the program not running, its ADIF
    /// receiver off, or the log can't be read here.
    public sealed record SentUnconfirmed(string Reason) : QsoLogOutcome;
    public sealed record Failed(string Reason) : QsoLogOutcome;
    /// Wavelog only: it already had this QSO (its own duplicate check).
    public sealed record AlreadyLogged : QsoLogOutcome;
}

/// What each logbook made of one Log QSO; null = not sent there.
public sealed record QsoLogOutcomes(QsoLogOutcome? Primary, QsoLogOutcome? Wavelog);

public enum QsoLogResult { Success, Warning, Failure }

/// The line to show for it. <paramref name="Done"/>: every logbook has it, the
/// fields can be cleared. <paramref name="RetryWavelog"/>: the primary has it (or
/// may), Wavelog doesn't, and it alone should be offered it again.
public sealed record QsoLogReport(QsoLogResult Result, string Text, bool Done = false, bool RetryWavelog = false);

/// What the Log QSO panes have in common: making the QSO, Wavelog, and what to say.
public static class QsoLogging
{
    public const string DefaultCwRst = "599";

    /// What the operator filled in.
    public sealed record Fields(string Call, DateTimeOffset? TimeOn, string RstSent, string RstReceived, string Name, string Comment,
        string MyCall, string MyGrid);

    /// The QSO ending now, or why it can't be logged.
    public static (LoggedQso? Qso, string? Problem) Make(Fields fields, CwTransmitter? transmitter)
    {
        if (transmitter is not { } tx)
        {
            return (null, Loc.S("cwLogPane.notConnectedToThe"));
        }
        if (tx.FrequencyHz <= 0)
        {
            return (null, Loc.S("cwLogPane.theTransmittingSidesFrequency"));
        }
        if ((tx.Digi is { } digi ? AdifMode.For(digi) : AdifMode.For(tx.Mode, tx.IsC4fm)) is not { } mode)
        {
            return (null, Loc.F("cwLogPane.cantLogInX", tx.Mode?.DisplayName() ?? Loc.S("common.anUnknownMode")));
        }
        var end = DateTimeOffset.UtcNow;
        return (new LoggedQso
        {
            Call = fields.Call,
            // To the second: what the ADIF record carries, and what the log is
            // searched for to confirm it.
            Start = ToSecond(fields.TimeOn ?? end),
            End = ToSecond(end),
            FrequencyHz = tx.FrequencyHz,
            Mode = mode.Mode,
            Submode = mode.Submode,
            RstSent = fields.RstSent.Trim(),
            RstReceived = fields.RstReceived.Trim(),
            TxPower = tx.PowerLevel is { } p ? Math.Round(p * 100).ToString("0", CultureInfo.InvariantCulture) : "",
            Comments = fields.Comment.Trim(),
            Name = fields.Name.Trim(),
            MyCall = fields.MyCall,
            MyGrid = fields.MyGrid,
        }, null);
    }

    private static DateTimeOffset ToSecond(DateTimeOffset date) => new(date.UtcTicks - date.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero);

    /// There's an answer, so Logged is confirmed.
    public static async Task<QsoLogOutcome> LogToWavelogAsync(LoggedQso qso, WavelogSettings settings, string token)
    {
        var url = settings.Url.Trim();
        var problem = url.Length == 0 ? "qsoLogger.wavelogHasNoURL"
            : token.Length == 0 ? "qsoLogger.wavelogHasNoAPI"
            : settings.StationId.Length == 0 ? "qsoLogger.noWavelogStationLocation" : null;
        if (problem is not null)
        {
            return new QsoLogOutcome.Failed(Loc.S(problem));
        }
        try
        {
            switch (await Wavelog.LogAsync(qso, url, token, settings.StationId))
            {
                case Wavelog.LogResult.Created:
                    AppLog.Write($"Logbook: logged {qso.Call} to Wavelog");
                    return new QsoLogOutcome.Logged();
                case Wavelog.LogResult.Duplicate:
                    AppLog.Write($"Logbook: {qso.Call} was already in Wavelog");
                    return new QsoLogOutcome.AlreadyLogged();
                case Wavelog.LogResult.Rejected(var reason):
                    AppLog.Write($"Logbook: Wavelog refused {qso.Call}: {reason}");
                    return new QsoLogOutcome.Failed(reason);
            }
        }
        catch (Wavelog.ApiException e)
        {
            AppLog.Write($"Logbook: logging {qso.Call} to Wavelog failed: {e.Message}");
            return new QsoLogOutcome.Failed(e.Message);
        }
        return new QsoLogOutcome.Failed(Loc.S("common.wavelogDidntImportThe"));
    }

    /// One line for both logbooks: the primary's outcome first, then
    /// Wavelog's when it went wrong (or was a duplicate) — the Mac's
    /// CWLogPane.show.
    public static QsoLogReport Report(QsoLogOutcomes outcomes, string call, string primaryName)
    {
        var wavelogNote = outcomes.Wavelog switch
        {
            QsoLogOutcome.AlreadyLogged => Loc.S("cwLogPane.alreadyInWavelog"),
            QsoLogOutcome.SentUnconfirmed(var reason) => FromWavelog(reason),
            QsoLogOutcome.Failed(var reason) => FromWavelog(reason),
            _ => null,
        };
        var wavelogOk = outcomes.Wavelog is null or QsoLogOutcome.Logged or QsoLogOutcome.AlreadyLogged;
        string WithWavelog(string text) => wavelogNote is null ? text : $"{text} · {wavelogNote}";

        return outcomes.Primary switch
        {
            // Wavelog alone: Log QSO again is the retry.
            null => wavelogOk
                ? new(QsoLogResult.Success, WithWavelog(Loc.F("cwLogPane.xLoggedToWavelog", call)), Done: true)
                : new(QsoLogResult.Failure, WithWavelog(Loc.F("cwLogPane.xNotLogged", call))),
            QsoLogOutcome.Logged or QsoLogOutcome.AlreadyLogged => wavelogOk
                ? new(QsoLogResult.Success, WithWavelog(Loc.F("cwLogPane.xLoggedToX", call,
                    outcomes.Wavelog is null ? primaryName : Loc.F("cwLogPane.xAndWavelog", primaryName))), Done: true)
                : new(QsoLogResult.Warning, WithWavelog(Loc.F("cwLogPane.xLoggedToX", call, primaryName)), RetryWavelog: true),
            QsoLogOutcome.SentUnconfirmed(var reason) =>
                new(QsoLogResult.Warning, WithWavelog(Loc.F("cwLogPane.xCheckXBefore", reason, primaryName, call)), RetryWavelog: !wavelogOk),
            // Nothing reached the primary: Log QSO again resends both,
            // and Wavelog's duplicate check absorbs a second copy there.
            QsoLogOutcome.Failed(var reason) => new(QsoLogResult.Failure, WithWavelog(reason)),
            _ => throw new InvalidOperationException(),
        };
    }

    /// Its own messages say so already.
    private static string FromWavelog(string reason) =>
        reason.StartsWith(Loc.F("common.wavelogX", ""), StringComparison.Ordinal) ? reason : Loc.F("common.wavelogX", reason);

    /// Of Retry Wavelog.
    public static QsoLogReport ReportRetry(QsoLogOutcome outcome, string call) => outcome switch
    {
        QsoLogOutcome.Logged => new(QsoLogResult.Success, Loc.F("cwLogPane.xLoggedToWavelog", call), Done: true),
        QsoLogOutcome.AlreadyLogged => new(QsoLogResult.Success, Loc.F("cwLogPane.xWasAlreadyIn", call), Done: true),
        QsoLogOutcome.SentUnconfirmed(var reason) => new(QsoLogResult.Failure, FromWavelog(reason), RetryWavelog: true),
        QsoLogOutcome.Failed(var reason) => new(QsoLogResult.Failure, FromWavelog(reason), RetryWavelog: true),
        _ => throw new InvalidOperationException(),
    };

    /// Worked-before for the call being entered: how often, the last QSO,
    /// and whether the band the rig transmits on is new for this station. Status null:
    /// not known.
    public static (string Text, WorkedStations.Status? Status, string? Bands) WorkedLine(WorkedStationsStore worked, string call)
    {
        if (call.Length == 0)
        {
            return ("", null, null);
        }
        if (worked.Problem is { } problem)
        {
            return (Loc.F("cwLogPane.workedBeforeX", problem), null, null);
        }
        if (worked.Worked.SummaryOf(call) is not { } summary)
        {
            return (Loc.S("cwLogPane.newStation"), WorkedStations.Status.Never, null);
        }
        var last = summary.Last;
        var text = Loc.F("cwLogPane.workedXLastX", summary.Count, last.Date.UtcDateTime, last.Band.ToLowerInvariant(), last.Mode);
        var newBand = worked.Band is { } band && !summary.Bands.Contains(band.ToLowerInvariant());
        return (newBand ? text + Loc.F("cwLogPane.newOnX", worked.Band) : text,
            newBand ? WorkedStations.Status.OtherBand : WorkedStations.Status.ThisBand,
            string.Join(", ", summary.Bands.Order()));
    }
}
