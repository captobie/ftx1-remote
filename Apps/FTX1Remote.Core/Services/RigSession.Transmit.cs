using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1RemoteWindows.Services;

/// Why everything that transmits has to stop.
public enum TransmitStop
{
    /// Enable Transmit was switched off.
    Locked,
    /// The rig left the license privileges (or, by its clarifier, the band).
    Privileges,
    /// The link is about to be closed.
    Disconnecting,
}

/// Transmitting: PTT, the gate, every way of unkeying, the TX side, split and
/// RF POWER. TUNE is in RigSession.Tune.cs. What sends audio or keyer memories
/// (CW, RTTY/PSK, FreeDV, APRS, a hub client) isn't the session's: those key
/// through it, and stop when <see cref="StopSenders"/> says so.
public sealed partial class RigSession
{
    private static readonly TimeSpan PowerHoldAfterSend = TimeSpan.FromSeconds(2);

    private PrivilegeProfile? _privileges;
    /// Set once a transmission has been cut off for leaving the
    /// privileges, so the next polls don't send the unkey again; cleared
    /// when the rig is back on receive.
    private bool _privilegeUnkeySent;
    /// The poll leaves RF POWER alone briefly after a send, until the rig
    /// reports the new level — otherwise a poll that read the old level just
    /// before the set landed would put it back.
    private DateTime _powerHoldUntil;

    /// Settings → License's privileges (null = off: the gate checks the
    /// amateur bands only). A change applies at once.
    public PrivilegeProfile? Privileges
    {
        get => _privileges;
        set
        {
            _privileges = value;
            TransmitChanged();
        }
    }

    /// True while a PTT control here is held down and allowed to key. Counts as
    /// transmitting straight away, rather than waiting for the poll.
    public bool PttHeld { get; private set; }

    /// Everything outside the session that transmits must stop now; the unkey
    /// follows. The text is the reason, for people.
    public event Action<TransmitStop, string>? StopSenders;

    /// Stops a keyer memory a hub client played, confirming that it did. Set by
    /// HubHost, like the one below.
    public Func<string, Task> StopHubKeyerAsync { get; set; } = _ => Task.CompletedTask;
    /// The rig is keyed for a hub client.
    public Func<bool> HubTransmits { get; set; } = () => false;
    /// Something in this program goes by the keyer settings all the time.
    public Func<bool> HubWantsKeyerReads { get; set; } = () => false;

    /// Something other than PTT and TUNE here is transmitting.
    private bool SenderTransmits => Options.SenderTransmits() || HubTransmits();

    // The gate

    public bool TransmitsCw => Transmitter is { Mode: RigMode.Cw, IsC4fm: not true };

    /// The frequency and mode the rig transmits on (TransmitGate.Transmitter).
    /// With the TX clarifier offsets that may move it (Clarifier.TransmitOffsets).
    public TransmitSignal Transmitter => TransmitGate.Transmitter(_splitOn, _txSideSub,
        new TransmitSignal(State.FrequencyHz, State.Mode, State.MainIsC4fm == true),
        new TransmitSignal(State.SecondaryFrequencyHz ?? 0, State.SubMode, State.SubIsC4fm == true))
        with { ClarifierOffsetsHz = Clarifier.TransmitOffsets(_splitOn, _txSideSub, State.MainClarifier, State.SubClarifier) };

    /// Why a transmit action would be refused right now (null: it goes
    /// through) — Enable Transmit, the amateur bands and, when chosen, the
    /// license privileges, all on the transmitting side. The Mac's
    /// HubService.transmitBlockReason.
    public string? TransmitBlockReason(TransmitAction action) =>
        TransmitGate.BlockReason(action, TransmitEnabled, Transmitter, _privileges);

    /// Enable Transmit: this program's own, or the hub's, which all its clients share.
    public bool TransmitEnabled => _hub is null ? Options.TransmitEnabled() : _shownHubState.TransmitEnabled;

    /// Something that decides whether the rig transmits, or may, has changed.
    /// Call it after changing State.Ptt from outside, too.
    public void TransmitChanged()
    {
        Notify(RigChange.Transmit);
        EnforcePrivilegesWhileKeyed();
    }

    /// With license privileges on, the gate is checked again after every
    /// poll (and every local keying change) while the rig transmits, so
    /// tuning or switching mode out of them mid-transmission — on the rig,
    /// in the app or from the iPad — unkeys at once, like Enable
    /// Transmit going off. Only the license guardrail does this; with it
    /// off, nothing changes from before. The Mac's
    /// HubService.enforcePrivilegesWhileKeyed.
    private void EnforcePrivilegesWhileKeyed()
    {
        // With a hub it may be another client's transmission.
        var keyed = _hub is null ? PttHeld || State.Ptt || State.MoxEnabled == true
            : _hubKeyed || Menu.MoxIsOurs || Options.SenderTransmits();
        if (!keyed)
        {
            _privilegeUnkeySent = false;
            return;
        }
        // Also with the guardrail off while a TX clarifier offset is on: a
        // front-panel offset change mid-transmission can carry the signal
        // over a band edge (the app's own clarifier is locked while keyed).
        var clarifierShifts = Clarifier.TransmitWarningHz(_splitOn, _txSideSub, State.MainClarifier, State.SubClarifier) != 0;
        if ((_privileges is null && !clarifierShifts) || _privilegeUnkeySent
            || TransmitGate.BlockReason(TransmitAction.PttOn, true, Transmitter, _privileges) is not { } reason)
        {
            return;
        }
        _privilegeUnkeySent = true;
        AppLog.Write($"transmit-gate: unkeying — {reason}");
        Say(reason);
        _ = UnkeyOutsidePrivilegesAsync(reason);
    }

    private async Task UnkeyOutsidePrivilegesAsync(string reason)
    {
        StopSenders?.Invoke(TransmitStop.Privileges, reason);
        if (Client is { } client)
        {
            // The rig's keyer finishes a memory on its own otherwise. Never
            // gated, like every stop.
            try
            {
                await client.SetRawIntAsync("KY0", 0, 1);
            }
            catch (Exception ex)
            {
                AppLog.Write($"transmit-gate: KY00 failed: {ex.Message}");
            }
        }
        await ForceUnkeyAsync(reason);
        await StopHubKeyerAsync("left the license privileges");
    }

    /// Enable Transmit was switched (Options.TransmitEnabled already says so).
    /// Switching it off mid-transmission unkeys the rig rather than only
    /// blocking the next key-up — the Mac's HubService.transmitEnabled didSet —
    /// and stops everything that sends.
    public async Task TransmitEnabledChangedAsync(bool enabled)
    {
        TransmitChanged();
        if (!enabled)
        {
            StopSenders?.Invoke(TransmitStop.Locked, Loc.S("transmitGate.transmitDisabled"));
            // The keyer stop first: with a message going out, the PTT and MOX
            // off took 2.5 s on the rig (2026-12-28), and it kept sending. Only
            // sent first, not waited for: confirming it takes a second, and a
            // held PTT mustn't wait for that.
            var keyerStop = StopHubKeyerAsync("lock: Enable Transmit turned off");
            await ForceUnkeyAsync("transmit disabled");
            await keyerStop;
        }
    }

    // PTT

    /// A PTT control was pressed: keyed while held, like the Mac/iPad. False
    /// when the gate refused it.
    public async Task<bool> PressPttAsync()
    {
        if (!IsConnected)
        {
            return false;
        }
        // Checked here as well as by dimming the button, same as the Mac,
        // where HubService.send re-checks what the PTT button already shows.
        if (TransmitBlockReason(TransmitAction.PttOn) is { } reason)
        {
            AppLog.Write($"transmit-gate: blocked PTT on ({reason}) at {Transmitter.FrequencyHz} Hz");
            Say(reason);
            return false;
        }
        if (_hub is not null && State.Ptt && !_hubKeyed)
        {
            Say(Loc.S("digiLink.alreadyTransmitting"));
            return false;
        }
        PttHeld = true;
        TransmitChanged();
        await StopMemoryScanBeforeTransmitAsync();
        // Released while the scan stop was going out?
        if (PttHeld)
        {
            await SendPttOnAsync();
        }
        return true;
    }

    /// The control was let go. Always unkeys, whoever keyed the rig and even if
    /// the press was refused, so pressing and releasing ends a TX started
    /// elsewhere. The T 0 queues behind a T 1 still in flight (RigctldClient
    /// serializes commands), so a quick tap can't leave the rig keyed. Through a hub
    /// only what this program keyed: the rest is another client's.
    public async Task ReleasePttAsync()
    {
        PttHeld = false;
        TransmitChanged();
        await SendPttOffAsync();
    }

    /// Keys the rig for a sender that has already passed the gate, the memory
    /// scan stopping first. <paramref name="stillWanted"/> is asked once more
    /// before keying: the sender may have stopped meanwhile.
    public async Task KeyForSenderAsync(Func<bool> stillWanted)
    {
        State.Ptt = true;
        TransmitChanged();
        await StopMemoryScanBeforeTransmitAsync();
        if (stillWanted())
        {
            await SendPttOnAsync();
        }
    }

    /// The same for APRS, which moves the TX side itself (the gate was judged
    /// for that side) and never sends during a scan.
    public async Task KeyForAprsAsync(bool? switchToSub)
    {
        if (Client is null)
        {
            return;
        }
        if (switchToSub is { } sub)
        {
            await SetTxSideAsync(sub);
        }
        State.Ptt = true;
        TransmitChanged();
        await SendPttOnAsync();
    }

    private async Task SendPttOnAsync()
    {
        if (_hub is not null)
        {
            KeyThroughHub();
            return;
        }
        if (Client is not { } client)
        {
            return;
        }
        try
        {
            _keyedCount++;
            _mayBeKeyed = true;
            await client.SetPttAsync(true);
        }
        catch (Exception ex)
        {
            Say(Loc.F("mainWindow.setPTTFailedX", ex.Message));
        }
    }

    /// Keyed by this program, and no unkey sent since has been answered: closing must
    /// not overtake one that is still waiting its turn.
    private bool _mayBeKeyed;
    private int _keyedCount;

    private async Task UnkeyRigAsync(RigctldClient client)
    {
        var keyed = _keyedCount;
        await client.SetPttAsync(false);
        _unkeyOwed = false;
        _mayBeKeyed &= keyed != _keyedCount;   // not when keyed again meanwhile
    }

    /// An unkey didn't get through: sent again as soon as the radio answers.
    private bool _unkeyOwed;

    /// The link went while this program's MOX was on. Nobody could have switched it off
    /// from here meanwhile, so it goes off once the link is back.
    private bool _moxOwed;

    private void SendOwedUnkey()
    {
        if (_moxOwed)
        {
            _moxOwed = false;
            AppLog.Write("mox: the link is back — switching MOX off");
            _ = Menu.SetMoxAsync(false);
        }
        if (_unkeyOwed && !PttHeld)
        {
            _unkeyOwed = false;
            AppLog.Write("ptt: the radio answers again — sending the unkey that failed");
            _ = SendPttOffAsync();
        }
    }

    /// PTT off, for whoever keyed it (through a hub, only for this program). Never gated.
    public async Task SendPttOffAsync()
    {
        if (_hub is not null)
        {
            UnkeyThroughHub();
            return;
        }
        if (Client is not { } client)
        {
            return;
        }
        try
        {
            await UnkeyRigAsync(client);
            State.Ptt = false;
            TransmitChanged();
        }
        catch (Exception ex)
        {
            _unkeyOwed = true;
            Say(Loc.F("mainWindow.unkeyFailedCheckThe", ex.Message));
        }
    }

    /// Sends PTT off and MOX off unconditionally rather than only when the
    /// last poll saw them on (the Mac checks rigState first): the poll is up
    /// to a second stale, and unkeying an idle rig is a no-op. rigctld
    /// serializes commands, so this lands after any key-up already in flight.
    private async Task ForceUnkeyAsync(string reason)
    {
        if (_hub is not null)
        {
            PttHeld = false;
            UnkeyThroughHub();
            EndHubMox();
            TransmitChanged();
            return;
        }
        if (Client is not { } client)
        {
            return;
        }
        AppLog.Write($"transmit-gate: {reason} — forcing PTT and MOX off");
        try
        {
            await UnkeyRigAsync(client);
            PttHeld = false;
            State.Ptt = false;
        }
        catch (Exception ex)
        {
            _unkeyOwed = true;
            Say(Loc.F("mainWindow.unkeyFailedCheckThe", ex.Message));
        }
        try
        {
            await client.SetMoxAsync(false);
            Menu.MoxWentOff();
        }
        catch (Exception ex)
        {
            Say(Loc.F("mainWindow.mOXOffFailedCheck", ex.Message));
        }
        TransmitChanged();
    }

    /// Before <see cref="Detach"/> or <see cref="Dispose"/>, while the client
    /// can still send: a PTT release later would find none. Blocks briefly (the
    /// client's awaits don't need this thread) since the program may be ending.
    public void UnkeyBeforeDetach()
    {
        // Keyed for a hub client counts too: its holder would otherwise
        // stay keyed with nobody left to unkey (the Pi's watchdog aside).
        var senderKeyed = SenderTransmits;
        // The senders' own async unkey goes out ahead of the blocking one below.
        StopSenders?.Invoke(TransmitStop.Disconnecting, "disconnecting from the rig");
        // Unkeys (and restores the mode) itself.
        StopTuneBeforeDetach();
        if (_hub is not null)
        {
            // Queued; the connection closes behind them, which would unkey too.
            PttHeld = false;
            UnkeyThroughHub();
            EndHubMox();
            return;
        }
        var mox = Menu.MoxIsOurs;
        if (!(PttHeld || senderKeyed || mox || _mayBeKeyed) || Client is not { } client)
        {
            return;
        }
        PttHeld = _mayBeKeyed = false;
        try
        {
            var unkeyed = Task.WhenAll(client.SetPttAsync(false), mox ? client.SetMoxAsync(false) : Task.CompletedTask);
            if (unkeyed.Wait(TimeSpan.FromSeconds(1)))
            {
                Menu.MoxWentOff();
                return;
            }
            AppLog.Write("ptt: unkey before disconnect is stuck behind another command");
        }
        catch (Exception ex)
        {
            AppLog.Write($"ptt: unkey before disconnect failed: {ex.Message}");
        }
        client.UnkeyOnItsOwnConnection(TimeSpan.FromSeconds(1), mox, keyerToo: senderKeyed);
        Menu.MoxWentOff();
    }

    // TX side

    /// TX:MAIN/SUB, and the Desktop hub's set_tx_side.
    public async Task SetTxSideAsync(bool toSub)
    {
        if (_hub is not null)
        {
            SendToHub(new SetTxSide(toSub ? FilterSide.Sub : FilterSide.Main), (nameof(RigStateWire.TxSide), toSub ? 1 : 0));
            return;
        }
        if (Client is not { } client)
        {
            return;
        }
        // Chosen by the operator: not undone when a memory scan stops.
        _txSideBeforeScanSub = null;
        try
        {
            await client.SetRawIntAsync("FT", toSub ? 1 : 0, 1);
            _txSideSub = toSub;
            Notify(RigChange.TxSide);
            // The gate checks the transmitting side.
            TransmitChanged();
            AppLog.Write($"tx side: FT{(toSub ? 1 : 0)} sent");
        }
        catch (Exception ex)
        {
            Say(Loc.F("mainWindow.setTXSideFailed", ex.Message));
        }
    }

    // Split. What the rig does, read on it 2026-10-31:
    //  - "ST1" isn't "transmit on the SUB receiver". It turns the dual display
    //    off ("FR01"); MAIN receives, and the rig transmits from a second VFO
    //    that "FB" (and hamlib's "f Sub") reads, always in MAIN's mode. "FT"
    //    stays 0.
    //  - The SUB receiver keeps its own state ("VM1"/"MC1"/"MD1" still describe
    //    it).
    //  - "ST0" brings the dual display back.

    /// Whether SPLIT can be switched now: connected, not transmitting
    /// (switching it moves the transmitter to the other VFO's frequency),
    /// and no memory scan running (the scan moves the TX side itself).
    public bool CanChangeSplit =>
        IsConnected && !PttHeld && !State.Ptt && State.MoxEnabled != true && !State.MemoryScanActive;

    public bool CanQuickSplit => CanChangeSplit && State.FrequencyHz > 0;

    /// The SPLIT button, and the Desktop hub's set_split.
    public async Task SetSplitAsync(bool on)
    {
        if (_hub is not null && CanChangeSplit)
        {
            SendToHub(new SetSplit(on));   // shown once it is on: the frequencies change with it
            return;
        }
        if (Client is not { } client || !CanChangeSplit)
        {
            AppLog.Write($"split: ignored {(on ? "on" : "off")}: not connected, transmitting or scanning");
            Notify(RigChange.Split);
            return;
        }
        // Chosen by the operator: not undone when a memory scan stops.
        _txSideBeforeScanSub = null;
        _commandGeneration++;
        _swapTracker.ResetBaseline();
        try
        {
            await client.SetRawBoolAsync("ST", on);
            AppLog.Write($"split: ST{(on ? 1 : 0)} sent");
            await RefreshAfterSplitAsync(client);
        }
        catch (Exception ex)
        {
            Say(Loc.F("mainWindow.setSplitFailed", ex.Message));
            AppLog.Write($"split: ST failed: {ex.Message}");
        }
        Notify(RigChange.Split);
    }

    /// Quick split: SPLIT on, then the TX VFO to MAIN's frequency plus
    /// <paramref name="offsetHz"/>. In that order: only in split does "FB"
    /// address the TX VFO — before, it's the SUB receiver. No mode to set:
    /// the TX VFO follows MAIN's.
    public async Task QuickSplitAsync(int offsetHz)
    {
        if (_hub is not null && CanQuickSplit && State.FrequencyHz + offsetHz is > 0 and var txHz)
        {
            await QuickSplitThroughHubAsync(txHz);
            return;
        }
        if (Client is not { } client || !CanQuickSplit)
        {
            AppLog.Write($"split: ignored quick split (offset {offsetHz} Hz)");
            return;
        }
        var target = State.FrequencyHz + offsetHz;
        if (target <= 0)
        {
            return;
        }
        AppLog.Write($"split: quick split, TX VFO to {target} Hz");
        _txSideBeforeScanSub = null;
        _commandGeneration++;
        _swapTracker.ResetBaseline();
        try
        {
            await client.SetRawBoolAsync("ST", true);
            await client.SetSecondaryFrequencyAsync(target);
            await RefreshAfterSplitAsync(client);
        }
        catch (Exception ex)
        {
            Say(Loc.F("mainWindow.setSplitFailed", ex.Message));
            AppLog.Write($"split: quick split failed: {ex.Message}");
        }
        Notify(RigChange.Split);
    }

    /// Reads what a split write changes right away instead of waiting for
    /// the slow tier: SPLIT, the TX side, the display mode and "FB", which
    /// switches between the TX VFO and the SUB receiver — so the left box,
    /// the tags and the transmit gate follow at once.
    private async Task RefreshAfterSplitAsync(RigctldClient client)
    {
        await Task.Delay(300);
        if (Client != client)
        {
            return;
        }
        // Best-effort, each on its own: the write has already gone out, and
        // the slow tier picks up whatever fails here.
        var split = await Read(() => client.GetRawBoolAsync("ST"));
        var txSide = await Read(() => client.GetRawDigitAsync("FT"));
        var fr = await Read(() => client.GetRawIntAsync("FR"));
        var fb = await Read(() => client.GetRawIntAsync("FB"));
        AppLog.Write($"split: after write ST={Show(split)} FT={Show(txSide)} FR={Show(fr)} FB={Show(fb)}");
        if (Client != client)
        {
            return;
        }
        // A poll that straddled the write has the old values.
        _commandGeneration++;
        _splitOn = split ?? _splitOn;
        _txSideSub = txSide is { } side ? side == 1 : _txSideSub;
        if (fr is { } value)
        {
            ApplySingleReceive(value);
        }
        if (fb is { } hz and > 0)
        {
            State.SecondaryFrequencyHz = hz;
            Notify(RigChange.SubFrequency);
            _swapTracker.ResetBaseline();
        }
        Notify(RigChange.Split);
        // The gate checks the transmitting frequency, which just moved.
        TransmitChanged();

        static string Show<T>(T? value) where T : struct => value?.ToString() ?? "?";

        static async Task<T?> Read<T>(Func<Task<T?>> read) where T : struct
        {
            try
            {
                return await read();
            }
            catch (Exception ex)
            {
                AppLog.Write($"split: read-back failed: {ex.Message}");
                return null;
            }
        }
    }

    // RF POWER

    /// The local side of a power send: clamps, holds off the poll and shows the
    /// level. Returns the level sent.
    private double ShowSentPowerLevel(double level)
    {
        level = Math.Clamp(level, RigState.MinimumPowerLevel, 1);
        State.PowerLevel = level;
        HoldPower();
        return level;
    }

    private void HoldPower()
    {
        _powerHoldUntil = DateTime.UtcNow + PowerHoldAfterSend;
        Notify(RigChange.Power);
    }

    /// RFPOWER, 0.0-1.0: the power slider, and the Desktop hub's set_power
    /// (the iPad's RF POWER).
    public async Task SetPowerLevelAsync(double level)
    {
        if (_hub is not null)
        {
            level = Math.Clamp(level, RigState.MinimumPowerLevel, 1);
            SendToHub(new SetPowerLevel(level), (nameof(RigStateWire.PowerLevel), level));
            return;
        }
        if (Client is not { } client)
        {
            return;
        }
        level = ShowSentPowerLevel(level);
        try
        {
            await client.SetPowerLevelAsync(level);
        }
        catch (Exception ex)
        {
            Say(Loc.F("mainWindow.setPowerFailedX", ex.Message));
        }
    }
}
