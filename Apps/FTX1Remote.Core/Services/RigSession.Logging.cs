using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services.FreeDv;

namespace FTX1RemoteWindows.Services;

/// What the CW sender, the log and Wavelog ask of the rig.
public sealed partial class RigSession
{
    /// The side the rig transmits on, for the log; null while disconnected.
    public CwTransmitter? LogTransmitter => IsConnected && Transmitter is var tx
        ? new CwTransmitter(tx.FrequencyHz, tx.Mode, tx.IsC4fm, State.PowerLevel)
        : null;

    /// Why the CW sender can't key the rig right now (the Mac's
    /// CWSender.blockReason): checked before every chunk, and the queue
    /// waits while there's a reason.
    public CwSendBlock? CwSendBlockReason()
    {
        if (!IsConnected || (_hub is not null && (_linkLost || RigSilent)))
        {
            return CwSendBlock.NotConnected;
        }
        if (TransmitBlockReason(TransmitAction.PlayCwTextMemory) is { } reason)
        {
            return CwSendBlock.TransmitBlocked(reason);
        }
        // Not State.Ptt: that is on while the sender's own line goes out.
        if (PttHeld || IsTuning || (_hub is not null && State.Ptt && !Options.SenderTransmits()))
        {
            return CwSendBlock.Transmitting;
        }
        if (State.MainIsC4fm == true)
        {
            return CwSendBlock.NotCw("C4FM");
        }
        if (State.Mode != RigMode.Cw)
        {
            return CwSendBlock.NotCw(State.Mode?.DisplayName() ?? Loc.S("common.anUnknownMode"));
        }
        return State.BreakIn == false ? CwSendBlock.BreakInOff : null;
    }

    /// What Wavelog is told: the transmitting side (the log's rule), and MAIN as RX
    /// while it isn't the one transmitting and differs — the Mac's
    /// WavelogRadioReporter.status. Null while there is nothing to tell.
    public Wavelog.RadioStatus? WavelogStatus
    {
        get
        {
            if (LogTransmitter is not { FrequencyHz: > 0 } tx)
            {
                return null;
            }
            var status = new Wavelog.RadioStatus(
                tx.FrequencyHz,
                Wavelog.CatMode(tx.Mode, tx.IsC4fm),
                PowerWatts: tx.PowerLevel is { } level ? Math.Round(level * 100) : null);
            if ((SplitOn == true || TxSideSub == true) && State.FrequencyHz > 0)
            {
                var mainMode = Wavelog.CatMode(State.Mode, State.MainIsC4fm == true);
                if (State.FrequencyHz != tx.FrequencyHz || mainMode != status.Mode)
                {
                    status = status with { FrequencyRxHz = State.FrequencyHz, ModeRx = mainMode };
                }
            }
            return status;
        }
    }

    /// A spot clicked in Wavelog. Returns why it didn't tune, in words Settings shows.
    public string? TuneFromWavelog(WavelogTuneRequest request) => TuneMain(request.FrequencyHz, request.Mode);

    /// A station picked in FreeDV Reporter's list, on the band's sideband.
    public string? TuneToFreeDv(long hz) => TuneMain(hz, FreeDvSidebands.ModeFor(hz, State.Mode));

    /// MAIN's frequency and, if named, its mode, by the WebSDR window's click-to-tune
    /// rules: not while transmitting, not in Memory mode. Returns why it didn't.
    private string? TuneMain(long wantedHz, RigMode? wantedMode)
    {
        if (!IsConnected)
        {
            return Loc.S("common.theRigIsntConnected");
        }
        if (State.Ptt || PttHeld || Options.SenderTransmits())
        {
            return Loc.S("mainWindow.theRigIsTransmitting");
        }
        if (State.InMemoryMode)
        {
            return Loc.S("mainWindow.mAINIsInMemory");
        }
        _ = TuneAsync(wantedHz != State.FrequencyHz ? wantedHz : null,
            wantedMode is { } m && (m != State.Mode || State.MainIsC4fm == true) ? m : null);
        return null;

        async Task TuneAsync(long? hz, RigMode? mode)
        {
            if (hz is { } frequency)
            {
                await SetMainFrequencyAsync(frequency);
            }
            if (mode is { } newMode)
            {
                await SetMainModeAsync(newMode);
            }
        }
    }
}
