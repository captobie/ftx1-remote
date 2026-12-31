using System.Text;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The app's own ADIF log, and what the log, the CW sender and Wavelog take from the rig.
public sealed class LoggingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-log-test").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string File_(string name) => Path.Combine(_folder, name);
    private AdifLog Log => new(File_("sub/log.adi"));

    private static LoggedQso Qso(string call, string date = "2026-12-30T18:05:09Z", long hz = 7_025_000) => new()
    {
        Call = call, Start = DateTimeOffset.Parse(date), End = DateTimeOffset.Parse(date), FrequencyHz = hz, Mode = "CW", Name = "Jürgen", Comments = "5 < 6 <eor> ok",
    };

    [Fact]
    public void WhatIsLoggedIsReadBack()
    {
        var log = Log;
        Assert.Empty(log.Read());
        log.Append(Qso("DL1ABC"));
        log.Append(Qso("W1AW/0", "2026-12-31T00:00:00Z", 14_030_000));
        var text = File.ReadAllText(log.Path);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "<EOH>"));
        Assert.Contains("<name:7>Jürgen", text);
        Assert.Equal(
            [new("DL1ABC", "40m", "CW", DateTimeOffset.Parse("2026-12-30T18:05:09Z")), new("W1AW/0", "20m", "CW", DateTimeOffset.Parse("2026-12-31T00:00:00Z"))],
            log.Read());
        Assert.Equal(WorkedStations.Status.ThisBand, new WorkedStations(log.Read()).StatusOf("DL1ABC", "40m"));
    }

    [Fact]
    public void AHalfWrittenRecordCostsOnlyItself()
    {
        var log = Log;
        log.Append(Qso("DL1ABC"));
        File.AppendAllText(log.Path, "<call:5>K6NA <qso_da");
        log.Append(Qso("G3PLX"));
        Assert.Equal(["DL1ABC", "G3PLX"], log.Read().Select(q => q.Call));
    }

    [Fact]
    public void ImportsOtherProgramsFilesOnce()
    {
        var log = Log;
        log.Append(Qso("DL1ABC"));
        // No header; lower and upper case; no seconds, no band; lengths counted in characters; types.
        File.WriteAllText(File_("other.adi"), """
            <CALL:6:S>dl1abc<QSO_DATE:8:D>20261230<TIME_ON:4>1805<BAND:3>40M<MODE:2>CW<EOR>
            <call:4>K6NA <qso_date:8>20240102 <time_on:6>030405 <freq:6>14.074 <mode:4>MFSK <submode:3>FT4 <name:6>Jürgen <qth:2>Kö <eor>
            <call:5>NODAT <band:3>20m <eor>
            <call:4>K6NA <qso_date:8>20240102 <time_on:6>030405 <band:3>20m <mode:3>FT8 <eor>
            """);
        Assert.Equal((1, 2), log.Import(File_("other.adi")));
        Assert.Equal((0, 3), log.Import(File_("other.adi")));
        Assert.Equal(new WorkedStations.Qso("K6NA", "20m", "FT4", DateTimeOffset.Parse("2024-01-02T03:04:05Z")), log.Read()[1]);
        // As it was there, fields unknown here included.
        Assert.Contains("<qth:2>Kö <eor>", File.ReadAllText(log.Path));

        File.WriteAllBytes(File_("noise"), [.. Enumerable.Range(0, 4000).Select(i => (byte)(i * 7919 % 256)), .. "<call:99999999999>x<call:-1>y<call:900>"u8]);
        Assert.Equal((0, 0), log.Import(File_("noise")));
        Assert.Throws<FileNotFoundException>(() => log.Import(File_("none")));
    }

    [Fact]
    public void ReadsALargeLogQuickly()
    {
        var record = Encoding.UTF8.GetBytes(AdifRecord.Record(Qso("DL1ABC")) + "\n");
        using (var file = File.Create(File_("large.adi")))
        {
            for (var i = 0; i < 50_000; i++)
            {
                file.Write(record);
            }
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(50_000, new AdifLog(File_("large.adi")).Read().Count);
        Assert.True(clock.Elapsed.TotalSeconds < 10, $"{clock.Elapsed}");
    }

    private static readonly QsoLogging.Fields Fields = new("DL1ABC", DateTimeOffset.Parse("2026-12-30T18:05:09.7Z"), "599", " 579 ", " Uwe ", "", "TE5T", "FN31pr");

    [Fact]
    public void MakesTheQsoFromTheFieldsAndTheRig()
    {
        Assert.NotNull(QsoLogging.Make(Fields, null).Problem);
        Assert.NotNull(QsoLogging.Make(Fields, new(0, RigMode.Cw, false, 0.1)).Problem);
        Assert.NotNull(QsoLogging.Make(Fields, new(14_074_000, RigMode.DataUsb, false, 0.1)).Problem);
        var qso = QsoLogging.Make(Fields, new(7_025_000, RigMode.Cw, false, 0.15)).Qso!;
        Assert.Equal(("DL1ABC", "CW", "15", "579", "Uwe", "TE5T", "40m"), (qso.Call, qso.Mode, qso.TxPower, qso.RstReceived, qso.Name, qso.MyCall, qso.Band));
        Assert.Equal(DateTimeOffset.Parse("2026-12-30T18:05:09Z"), qso.Start);
        Assert.Equal(qso.End, QsoLogging.Make(Fields with { TimeOn = null }, new(7_025_000, RigMode.Cw, false, null)).Qso!.Start, TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void SaysWhatBecameOfIt()
    {
        QsoLogOutcome logged = new QsoLogOutcome.Logged(), failed = new QsoLogOutcome.Failed("no"), had = new QsoLogOutcome.AlreadyLogged(),
            unsure = new QsoLogOutcome.SentUnconfirmed("sent");
        QsoLogReport Report(QsoLogOutcome? primary, QsoLogOutcome? wavelog) => QsoLogging.Report(new(primary, wavelog), "DL1ABC", "HRD");
        Assert.Equal(new(QsoLogResult.Success, "DL1ABC logged to HRD", Done: true), Report(logged, null));
        Assert.Equal(new(QsoLogResult.Success, "DL1ABC logged to HRD and Wavelog", Done: true), Report(logged, logged));
        Assert.True(Report(logged, had).Done);
        Assert.Equal((QsoLogResult.Warning, false, true), (Report(logged, failed).Result, Report(logged, failed).Done, Report(logged, failed).RetryWavelog));
        Assert.Equal((QsoLogResult.Warning, false, false), (Report(unsure, logged).Result, Report(unsure, logged).Done, Report(unsure, logged).RetryWavelog));
        Assert.True(Report(unsure, failed).RetryWavelog);
        Assert.EndsWith(" · Wavelog: no", Report(logged, failed).Text);
        Assert.EndsWith("HRD · Wavelog: no", Report(logged, new QsoLogOutcome.Failed("Wavelog: no")).Text);
        Assert.Equal((QsoLogResult.Failure, false, false), (Report(failed, logged).Result, Report(failed, logged).Done, Report(failed, logged).RetryWavelog));
        Assert.Equal((QsoLogResult.Success, true), (Report(null, logged).Result, Report(null, logged).Done));
        Assert.Equal((QsoLogResult.Failure, false), (Report(null, failed).Result, Report(null, failed).RetryWavelog));
        Assert.True(QsoLogging.ReportRetry(had, "DL1ABC").Done);
        Assert.False(QsoLogging.ReportRetry(failed, "DL1ABC").Done);
    }

    /// Connected in CW on 14.030 with a sender, as the windows set it up.
    private static async Task RunAsync(Func<RigSession, FakeRigctld, CwSender, Task> test)
    {
        using var server = new FakeRigctld();
        server.Rig.FrontPanel("main cw");
        using var context = new SingleThreadContext("logging test");
        await context.InvokeAsync(async () =>
        {
            using var session = new RigSession(new RigSessionOptions { SlowPollEvery = () => 1, KeyerReadsWanted = () => true });
            session.Options.TransmitEnabled = () => true;
            CwSender sender = null!;
            sender = new CwSender(new CwRigLink
            {
                Client = () => session.Client, BlockReason = session.CwSendBlockReason, SpeedWpm = () => session.State.CwSpeedWpm,
                Ptt = () => session.State.Ptt, BeforeKeyAsync = session.StopMemoryScanBeforeTransmitAsync, Station = () => ("TE5T", "FN31pr"),
            });
            session.Options.SenderTransmits = () => sender.IsKeying;
            session.StopSenders += (_, _) => sender.Stop();
            var client = new RigctldClient("127.0.0.1", server.Port);
            await client.ConnectAsync();
            session.Attach(client);
            await session.PollOnceAsync();
            await session.SetMainFrequencyAsync(14_030_000);
            await session.PollOnceAsync();
            await test(session, server, sender);
            sender.Stop();
        }).WaitAsync(TimeSpan.FromSeconds(40));
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        for (var i = 0; !done(); i++)
        {
            Assert.True(i < 1000, "waited 10 s");
            await Task.Delay(10);
        }
    }

    [Fact]
    public Task TheSenderKeysAndEverythingElseWaits() => RunAsync(async (session, server, sender) =>
    {
        Assert.Null(session.CwSendBlockReason());
        var pressing = session.PressPttAsync();
        Assert.Equal(CwSendBlockKind.Transmitting, session.CwSendBlockReason()!.Kind);
        await pressing;
        await session.ReleasePttAsync();

        Assert.Equal("CQ DE TE5T", sender.TextFor(new CwMacro { Text = "CQ DE {MYCALL}" }).Text);
        sender.Enqueue("CQ DE TE5T");
        await UntilAsync(() => sender.IsKeying && server.Since(0).Any(l => l.StartsWith("W KY01")));
        Assert.Contains("w KM1CQ DE TE5T;", server.Since(0));
        Assert.NotNull(session.TuneBlockReason());
        // Leaving: the keyer is stopped, and the rig unkeyed, while there still is a link.
        session.UnkeyBeforeDetach();
        await UntilAsync(() => server.Since(0).Contains("W KY00; 0") && server.Since(0).Contains("T currVFO 0"));
        Assert.False(sender.IsKeying || sender.IsSending);
        Assert.Equal(CwSendState.Stopped, sender.Items[0].State);
    });

    [Fact]
    public Task TheSenderIsBlockedForAReason() => RunAsync(async (session, server, _) =>
    {
        await session.Menu.SetBreakInAsync(false);
        Assert.Equal(CwSendBlockKind.BreakInOff, session.CwSendBlockReason()!.Kind);
        server.Rig.FrontPanel("main usb");
        await session.PollOnceAsync();
        Assert.Equal(CwSendBlockKind.NotCw, session.CwSendBlockReason()!.Kind);
        await session.SetMainFrequencyAsync(15_000_000);
        await session.PollOnceAsync();
        Assert.Equal(CwSendBlockKind.TransmitBlocked, session.CwSendBlockReason()!.Kind);
        session.Detach();
        Assert.Equal(CwSendBlockKind.NotConnected, session.CwSendBlockReason()!.Kind);
        Assert.Null(session.WavelogStatus);
        Assert.NotNull(session.TuneFromWavelog(new(14_000_000, null)));
    });

    [Fact]
    public Task WavelogFollowsTheRigAndTunesIt() => RunAsync(async (session, server, _) =>
    {
        Assert.Equal((14_030_000, "CW", null), (session.WavelogStatus!.FrequencyHz, session.WavelogStatus.Mode, session.WavelogStatus.FrequencyRxHz));
        Assert.Null(session.TuneFromWavelog(new(7_030_000, RigMode.Lsb)));
        await Task.Delay(300);
        await session.PollOnceAsync();
        Assert.Equal((7_030_000, RigMode.Lsb), (session.State.FrequencyHz, session.State.Mode));
        server.Rig.FrontPanel("key");
        await session.PollOnceAsync();
        Assert.NotNull(session.TuneFromWavelog(new(14_000_000, null)));
        server.Rig.FrontPanel("unkey");
        server.Rig.FrontPanel("tx sub");
        await session.PollOnceAsync();
        Assert.Equal(7_030_000, session.WavelogStatus!.FrequencyRxHz);
        server.Rig.FrontPanel("main memory");
        await session.PollOnceAsync();
        Assert.NotNull(session.TuneFromWavelog(new(14_000_000, null)));
    });

    [Fact]
    public void TheMonitorSoundsAsLongAsTheKeying()
    {
        var tone = CwMonitorTone.Render(new CwKeyingChunk("PARIS", 20, 600), 48_000);
        Assert.InRange(tone.Length / 48_000.0, 2.4, 3.1);
        Assert.InRange(tone.Max(), 0.2f, 0.26f);
        Assert.Equal(0, tone[0]);
    }
}
