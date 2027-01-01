using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1RemoteWindows.Services;

/// The APRS sender's way to the rig, for the Windows and Linux windows: the Mac's
/// HubService+APRSTransmitLink and its keying. The audio goes where the microphone's does;
/// the rig is keyed only once that is open, and unkeyed when it breaks.
///
/// Belongs to the session's thread, like the session.
/// <param name="frequency">The APRS frequency and its tolerance, in Hz.</param>
public sealed class AprsRigLink(RigSession session, AprsReceiver receiver, Func<(ITxAudioSink? Sink, string? Error)> openSink,
    Func<(long Hz, long Tolerance)> frequency) : IAprsTransmitLink
{
    /// Something this program sends with has the rig, besides PTT, TUNE and APRS.
    public Func<bool> OthersTransmit { get; init; } = () => false;
    /// Why there is nowhere to send audio at all.
    public Func<string?> AudioProblem { get; init; } = () => null;

    /// The open transmission's; one per packet.
    private ITxAudioSink? _sink;
    /// Every key and unkey waits for the one before. Two independent tasks once
    /// interleaved on the Mac: "FT1", "TX0", "FT0", then "TX1" keyed MAIN on HF.
    private Task _keying = Task.CompletedTask;

    private bool RigAnswers => session.IsConnected && !session.LinkLost && !session.RigSilent;

    public AprsTransmitDecision PlanTransmit()
    {
        if (!RigAnswers)
        {
            return AprsTransmitDecision.Blocked(Loc.S("digiLink.notConnected"));
        }
        if (session.Hub is not null)
        {
            return AprsTransmitDecision.Blocked(Loc.S("hubClient.aprsReceiveOnly"));
        }
        if (session.State.Ptt || session.PttHeld || session.IsTuning || session.State.MoxEnabled == true || session.HubTransmits() || OthersTransmit())
        {
            return AprsTransmitDecision.Blocked(Loc.S("digiLink.alreadyTransmitting"));
        }
        if (AudioProblem() is { } problem)
        {
            return AprsTransmitDecision.Blocked(problem);
        }
        var (hz, tolerance) = frequency();
        return AprsTransmitPlanner.Plan(RigView(), session.Options.TransmitEnabled(), session.Privileges, hz, tolerance);
    }

    /// Judged as if <paramref name="side"/> transmits: right after keying the rig may
    /// still report the old TX side.
    public string? TransmitBlock(AprsSource side)
    {
        if (!RigAnswers)
        {
            return Loc.S("digiLink.notConnected");
        }
        var rig = RigView();
        return TransmitGate.BlockReason(TransmitAction.PttOn, session.Options.TransmitEnabled(), side == AprsSource.Main ? rig.Main : rig.Sub, session.Privileges)
            ?? ((_sink as ITxAudioLink)?.Failure is { } failure ? Loc.F("digiLink.audioLinkFailed", failure) : null);
    }

    public async Task<string?> OpenAudioAsync()
    {
        CloseAudio();
        (var sink, var error) = openSink();
        if (sink is null)
        {
            return Loc.F("digiLink.audioLinkFailed", error ?? "");
        }
        _sink = sink;
        return sink is ITxAudioLink link && await link.Connected is { } refused ? Loc.F("digiLink.audioLinkFailed", refused) : null;
    }

    public void CloseAudio()
    {
        var sink = _sink;
        _sink = null;
        sink?.Finish();
    }

    public void Key(AprsSource? switchTo) =>
        Enqueue(() => session.KeyForAprsAsync(switchTo is { } side ? side == AprsSource.Sub : null));

    public void Unkey(AprsSource? restoreSide)
    {
        CloseAudio();
        Enqueue(async () =>
        {
            await session.SendPttOffAsync();
            if (restoreSide is { } side)
            {
                await session.SetTxSideAsync(side == AprsSource.Sub);
            }
        });
    }

    public void SendAudio(byte[] pcm) => _sink?.Send(pcm);

    public bool ChannelBusy(AprsSource side, double seconds) => receiver.HeardActivity(side, seconds);

    private void Enqueue(Func<Task> step)
    {
        _keying = RunAsync(_keying);

        async Task RunAsync(Task before)
        {
            await before;
            try
            {
                await step();
            }
            catch (Exception ex)
            {
                AppLog.Write($"aprs-tx: keying: {ex.Message}");
            }
        }
    }

    /// Each side with its own TX clarifier: judged as if that side transmits.
    private AprsRigView RigView()
    {
        var state = session.State;
        return new(state.MemoryScanActive, session.SplitOn, session.SingleReceive, session.TxSideSub,
            new TransmitSignal(state.FrequencyHz, state.Mode, state.MainIsC4fm == true, Clarifier.TransmitOffsets(false, false, state.MainClarifier, null)),
            new TransmitSignal(state.SecondaryFrequencyHz ?? 0, state.SubMode, state.SubIsC4fm == true, Clarifier.TransmitOffsets(false, true, state.MainClarifier, null)));
    }
}
