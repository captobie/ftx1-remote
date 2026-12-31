using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1RemoteWindows.Services;

/// The receive-side commands: VFO, mode, band, swap and memory. The window's
/// controls and the Desktop hub both go through these.
public sealed partial class RigSession
{
    /// Tunes the Main VFO: the VFO entry flyout and the MENU grid's HOME. An app
    /// tune resets swap tracking's baseline, so it isn't mistaken for a
    /// front-panel swap.
    public async Task SetMainFrequencyAsync(long hz)
    {
        if (_hub is not null)
        {
            SetHubFrequency(sub: false, hz);
            return;
        }
        if (Client is not { } client)
        {
            return;
        }
        await StopMemoryScanForAsync(client, null, ScanStopTxSide.Restore);
        _commandGeneration++;
        _swapTracker.ResetBaseline();
        try
        {
            await client.SetFrequencyAsync(hz);
            Say("");
        }
        catch (Exception ex)
        {
            Say(Loc.F("mainWindow.setFrequencyFailedX", ex.Message));
        }
    }

    public async Task SetSubFrequencyAsync(long hz)
    {
        if (_hub is not null)
        {
            SetHubFrequency(sub: true, hz);
            return;
        }
        if (Client is not { } client)
        {
            return;
        }
        await StopMemoryScanForAsync(client, onlySub: true, ScanStopTxSide.Restore);
        _commandGeneration++;
        _swapTracker.ResetBaseline();
        await client.SetSecondaryFrequencyAsync(hz);
        Say("");
    }

    /// The band picker, and the Desktop hub's set_band.
    public async Task SetBandAsync(Band band)
    {
        if (_hub is not null)
        {
            SendToHub(new SetBand(band.Name));   // where in the band is the hub's to say
            return;
        }
        if (Client is null)
        {
            return;
        }
        await StopMemoryScanForAsync(Client, null, ScanStopTxSide.Restore);
        if (Client is null)
        {
            return;
        }
        _commandGeneration++;
        _swapTracker.ResetBaseline();
        try
        {
            await Client.SetFrequencyAsync(band.DefaultFrequencyHz);
        }
        catch (Exception ex)
        {
            Say(Loc.F("mainWindow.setBandFailedX", ex.Message));
        }
    }

    /// MAIN's mode: the mode picker, the MAIN box's mode controls and the
    /// Desktop hub's set_mode.
    public async Task SetMainModeAsync(RigMode mode)
    {
        if (_hub is not null)
        {
            SetHubMode(sub: false, mode.RawValue());
            return;
        }
        if (Client is null)
        {
            return;
        }
        await StopMemoryScanForAsync(Client, null, ScanStopTxSide.Restore);
        if (Client is null)
        {
            return;
        }
        try
        {
            await Client.SetModeAsync(mode);
        }
        catch (Exception ex)
        {
            Say(Loc.F("mainWindow.setModeFailedX", ex.Message));
        }
    }

    /// MAIN to C4FM (raw "MD0H"), from the MAIN box's mode controls and the
    /// Desktop hub's set_mode; the mode picker has no C4FM.
    public async Task SetMainModeC4fmAsync()
    {
        if (_hub is not null)
        {
            SetHubMode(sub: false, HubMode.C4fm);
            return;
        }
        if (Client is null)
        {
            return;
        }
        await StopMemoryScanForAsync(Client, null, ScanStopTxSide.Restore);
        if (Client is not { } client)
        {
            return;
        }
        try
        {
            await client.SendRawFireAndForgetAsync("MD0H");
        }
        catch (Exception ex)
        {
            Say(Loc.F("mainWindow.setModeFailedX", ex.Message));
        }
    }

    /// SUB's mode by side, raw "MD1<code>" — the Mac's .setSecondaryMode,
    /// from the SUB box's mode controls and the Desktop hub. Shown at once, as the Mac's applyOptimistically does; the slow
    /// tier's "MD1" read confirms it.
    public async Task SetSubModeAsync(RigMode? mode, bool c4fm)
    {
        if (_hub is not null)
        {
            if ((c4fm ? HubMode.C4fm : mode?.RawValue()) is { } raw)
            {
                SetHubMode(sub: true, raw);
            }
            return;
        }
        if (Client is not { } client)
        {
            return;
        }
        var code = c4fm ? 'H' : mode is { } m ? m.CatModeCode() : (char?)null;
        if (code is not { } c)
        {
            return;
        }
        await StopMemoryScanForAsync(client, onlySub: true, ScanStopTxSide.Restore);
        State.SubIsC4fm = c4fm;
        if (mode is { } newMode)
        {
            State.SubMode = newMode;
        }
        Notify(RigChange.Modes);
        Notify(RigChange.Filter);
        try
        {
            await client.SendRawFireAndForgetAsync($"MD1{c}");
        }
        catch (Exception ex)
        {
            Say(Loc.F("mainWindow.setSUBModeFailed", ex.Message));
        }
    }

    /// ⇄, and the Desktop hub's swap_active_vfo.
    public async Task SwapVfoAsync()
    {
        if (_hub is not null)
        {
            SwapHubVfos();
            return;
        }
        if (Client is null)
        {
            return;
        }
        await StopMemoryScanForAsync(Client, null, ScanStopTxSide.Restore);
        if (Client is null)
        {
            return;
        }
        _commandGeneration++;
        // The remembered VFO belonged to the receiver that's now Sub:
        // restoring it after V/M would put the other receiver's frequency
        // and mode on Main. Re-learned at the next VFO-mode poll; until
        // then leaving Memory is a bare "VM000".
        _lastVfoState = null;
        AppLog.Write($"swap: ⇄ clicked (main {State.FrequencyHz}, sub {State.SecondaryFrequencyHz}, single receive {_singleReceive?.ToString() ?? "unknown"}, poll in flight {_pollInFlight})");
        try
        {
            await Client.SwapActiveVfoAsync();
            AppLog.Write("swap: SV sent");
            _swapTracker.OnAppSwap(_singleReceive, State.FrequencyHz, State.SecondaryFrequencyHz);
            if (_singleReceive == true)
            {
                AppLog.Write($"audio-routing: app swap in single-receive display — audio channels left as is (swapped={_swapTracker.Swapped})");
            }
            // Show the swap now rather than on the next poll.
            if (State.SecondaryFrequencyHz is { } sub)
            {
                (State.FrequencyHz, State.SecondaryFrequencyHz) = (sub, State.FrequencyHz);
                Notify(RigChange.MainFrequency);
                Notify(RigChange.SubFrequency);
            }
            // The modes swap too, so the filter controls match their
            // receivers until the polls confirm; then re-read the selected
            // side's filter, which now holds the other VFO's settings or not.
            // In split both VFOs are MAIN's and share its mode, and SubMode
            // is still the SUB receiver's: leave both.
            if (_splitOn != true)
            {
                if (State.SubMode is { } subMode)
                {
                    (State.Mode, State.SubMode) = (subMode, State.Mode);
                }
                (State.MainIsC4fm, State.SubIsC4fm) = (State.SubIsC4fm, State.MainIsC4fm);
            }
            Notify(RigChange.Modes);
            Notify(RigChange.Filter);
            Filter.RequestRefresh(TimeSpan.FromMilliseconds(400));
        }
        catch (Exception ex)
        {
            Say(Loc.F("mainWindow.swapVFOFailedX", ex.Message));
            AppLog.Write($"swap: SV failed: {ex.Message}");
        }
    }

    /// SUB's V/M is offered only while SUB is a receiver of its own: in
    /// split the left box is MAIN's TX VFO, and in single-receive display
    /// SUB isn't shown.
    public bool CanChangeSubVfoMemoryMode =>
        State.SubVfoMemoryRaw is not null && _splitOn != true && _singleReceive != true;

    /// SUB's V/M with an explicit target, also the Desktop hub's
    /// set_sub_vfo_memory_mode. Unlike MAIN, SUB comes back on its own VFO
    /// (rig-confirmed on the Mac), so nothing is replayed; the next poll
    /// reads its frequency.
    public async Task SetSubVfoMemoryModeAsync(bool enterMemory)
    {
        if (_hub is not null)
        {
            if (CanChangeSubVfoMemoryMode)
            {
                SetHubMemoryMode(sub: true, enterMemory);
            }
            return;
        }
        if (Client is not { } client)
        {
            Notify(RigChange.Memory);
            return;
        }
        if (!CanChangeSubVfoMemoryMode)
        {
            AppLog.Write("memory: SUB V/M refused (split, single-receive display or VM1 unread)");
            return;
        }
        await StopMemoryScanForAsync(client, onlySub: true, ScanStopTxSide.Restore);
        _commandGeneration++;
        _swapTracker.ResetBaseline();
        AppLog.Write($"memory: SUB V/M (VM1 {State.SubVfoMemoryRaw?.ToString() ?? "unread"}) — {(enterMemory ? "entering Memory" : "leaving to VFO")}");

        State.SubVfoMemoryRaw = enterMemory ? 11 : 0;
        State.SubMemoryChannel = null;
        State.SubMemoryChannelTag = null;
        Notify(RigChange.Memory);
        try
        {
            await client.SetVfoMemoryModeAsync(enterMemory, sub: true);
            Say("");
        }
        catch (Exception ex)
        {
            Say(Loc.F("mainWindow.vMFailedX", ex.Message));
            AppLog.Write($"memory: SUB V/M failed: {ex.Message}");
        }
    }

    /// V/M with an explicit target, also the Desktop hub's
    /// set_vfo_memory_mode. Leaving puts back Main's last VFO (_lastVfoState).
    public async Task SetVfoMemoryModeAsync(bool enterMemory)
    {
        if (_hub is not null)
        {
            SetHubMemoryMode(sub: false, enterMemory);
            return;
        }
        if (Client is not { } client)
        {
            Notify(RigChange.Memory);
            return;
        }
        await StopMemoryScanForAsync(client, onlySub: false, ScanStopTxSide.Restore);
        var restore = enterMemory ? null : _lastVfoState;
        _commandGeneration++;
        _swapTracker.ResetBaseline();
        AppLog.Write($"memory: V/M clicked (VM0 {State.VfoMemoryRaw?.ToString() ?? "unread"}) — {(enterMemory ? "entering Memory" : $"leaving to VFO, restoring {restore?.Hz.ToString() ?? "nothing"} {restore?.Mode?.DisplayName() ?? ""}")}");

        State.VfoMemoryRaw = enterMemory ? 11 : 0;
        State.MemoryChannel = null;
        State.MemoryChannelTag = null;
        Notify(RigChange.Memory);
        try
        {
            await client.SetVfoMemoryModeAsync(enterMemory);
            // In this order: the rig rejects "FA" while still in Memory
            // mode, and the client serializes commands.
            if (restore is { } last)
            {
                await client.SetFrequencyAsync(last.Hz);
                if (last.Mode is { } mode)
                {
                    await client.SetModeAsync(mode);
                }
                State.FrequencyHz = last.Hz;
                Notify(RigChange.MainFrequency);
            }
            Say("");
        }
        catch (Exception ex)
        {
            Say(Loc.F("mainWindow.vMFailedX", ex.Message));
            AppLog.Write($"memory: V/M failed: {ex.Message}");
        }
    }

    /// No optimistic channel number: the rig ignores a set to a blank
    /// channel, so the next poll's read-back is the only true value
    /// (the Mac dropped its optimistic value for the same reason).
    public async Task SetMemoryChannelAsync(bool sub, int channel)
    {
        if (_hub is not null)
        {
            SendToHub(sub ? new SetSubMemoryChannel(channel) : new SetMemoryChannel(channel));
            return;
        }
        if (Client is not { } client)
        {
            return;
        }
        await StopMemoryScanForAsync(client, sub, ScanStopTxSide.Restore);
        _commandGeneration++;
        _swapTracker.ResetBaseline();
        await (sub ? client.SetSubMemoryChannelAsync(channel) : client.SetMemoryChannelAsync(channel));
        Say("");
    }

    /// The rig resolves what up/down means ("CH"; its wrap and blank-channel
    /// behavior aren't confirmed yet), so nothing is shown until the next
    /// poll reads the channel back — a guessed ±1 could be a blank channel
    /// the rig skipped.
    public async Task StepMemoryChannelAsync(bool sub, bool up)
    {
        if (_hub is not null)
        {
            SendToHub(sub ? new StepSubMemoryChannel(up) : new StepMemoryChannel(up));
            return;
        }
        if (Client is not { } client)
        {
            return;
        }
        // MAIN's step is "CH", which follows the active side — see
        // StopMemoryScanForAsync.
        await StopMemoryScanForAsync(client, sub ? true : null, ScanStopTxSide.Restore);
        _commandGeneration++;
        _swapTracker.ResetBaseline();
        await (sub ? client.StepSubMemoryChannelAsync(up) : client.StepMemoryChannelAsync(up));
        Say("");
    }

    /// A row's MAIN/SUB button: "MC" then, unless already there, "VM…11"
    /// (RigctldClient.RecallMemoryChannelAsync). Shown at once (the list
    /// only holds programmed channels, which the rig doesn't ignore); the
    /// next poll reads back the tag and corrects anything else. Main's
    /// remembered VFO is left alone, so V/M still returns to it.
    public async Task RecallMemoryChannelAsync(int channel, bool sub)
    {
        if (_hub is not null)
        {
            RecallHubChannel(sub, channel);
            return;
        }
        if (Client is not { } client)
        {
            return;
        }
        await StopMemoryScanForAsync(client, sub, ScanStopTxSide.Restore);
        _commandGeneration++;
        _swapTracker.ResetBaseline();
        AppLog.Write($"memory: list recall of channel {channel} on {(sub ? "SUB" : "MAIN")}");
        if (sub)
        {
            State.SubVfoMemoryRaw = 11;
            State.SubMemoryChannel = channel;
            State.SubMemoryChannelTag = null;
        }
        else
        {
            State.VfoMemoryRaw = 11;
            State.MemoryChannel = channel;
            State.MemoryChannelTag = null;
        }
        Notify(RigChange.Memory);
        try
        {
            await client.RecallMemoryChannelAsync(channel, sub);
            Say("");
        }
        catch (Exception ex)
        {
            Say(Loc.F("mainWindow.recallChannelXFailed", channel, ex.Message));
            AppLog.Write($"memory: list recall failed: {ex.Message}");
        }
    }
}
