using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services;

/// The poll: one pass over the rig's state per tick, a slow tier every few.
public sealed partial class RigSession
{
    /// Polls each field independently, falling back to the last-known
    /// value on any individual failure rather than tearing down the whole
    /// connection. This is not incidental caution — see
    /// Apps/Windows/README.md's porting table entry for "Poll loop": the
    /// Mac app shipped exactly this bug (one unwrapped read in the poll
    /// cycle causing reconnect storms over the Tailscale hop) and only
    /// caught it during real-hardware validation on 2026-09-07.
    public async Task PollOnceAsync()
    {
        if (Client is not { } client)
        {
            return;
        }
        if (_pollInFlight)
        {
            // Watchdog: a poll that never finishes blocks every later poll
            // and every command (they share the client's round-trip lock),
            // so say where it's stuck, every 5 s while it lasts.
            if (_pollStartedAt is { } started && DateTime.UtcNow - started > TimeSpan.FromSeconds(5)
                && DateTime.UtcNow - _lastStuckLog > TimeSpan.FromSeconds(5))
            {
                _lastStuckLog = DateTime.UtcNow;
                AppLog.Write($"poll: stuck for {(DateTime.UtcNow - started).TotalSeconds:F0} s; last rigctld command '{client.LastCommand}' sent {(DateTime.UtcNow - client.LastCommandAt).TotalSeconds:F1} s ago");
            }
            return;
        }
        // Over Tailscale a poll can outlast the 500 ms tick; overlapping polls
        // would interleave their reads and confuse swap tracking.
        _pollInFlight = true;
        _pollStartedAt = DateTime.UtcNow;
        try
        {
            // A dropped rigctld link (the Pi's service restarted, network
            // gone): nothing to read until it's back.
            if (!await client.EnsureLinkAsync())
            {
                ShowLinkLost(client, true);
                return;
            }
            ShowLinkLost(client, false);
            var answered = await client.RunReadsAsync(() => PollFieldsAsync(client));
            ShowLinkLost(client, !client.HasLink);
            if (!answered)
            {
                ShowRigSilent(client, true);
            }
            // The hub pushes every poll: this stamp alone changes its JSON.
            State.LastUpdated = DateTimeOffset.UtcNow;
        }
        finally
        {
            var took = DateTime.UtcNow - _pollStartedAt.Value;
            if (took > TimeSpan.FromSeconds(2))
            {
                AppLog.Write($"poll: took {took.TotalSeconds:F1} s");
            }
            _pollInFlight = false;
            _pollStartedAt = null;
        }
    }

    /// The rigctld link went down and is being reopened, or is back.
    private void ShowLinkLost(RigctldClient client, bool lost)
    {
        if (lost == _linkLost || !ReferenceEquals(client, Client))
        {
            return;
        }
        _linkLost = lost;
        _moxOwed |= lost && Menu.MoxIsOurs;
        AppLog.Write(lost ? "connection: lost, reconnecting" : "connection: restored");
        if (!lost)
        {
            _slowPollRequested = true;
        }
        Notify(RigChange.Link);
    }

    /// "FA" is the one read the radio answers in every mode, so several in a
    /// row without an answer mean the radio itself is gone. One lost reply
    /// doesn't: that is tried again. Null when it can't be read.
    private async Task<long?> ReadMainFrequencyAsync(RigctldClient client)
    {
        // Known to be silent: one try a poll is enough to notice it's back.
        for (var tries = _rigSilent ? 1 : 3; ; tries--)
        {
            try
            {
                var hz = await client.GetMainFrequencyAsync();
                ShowRigSilent(client, false);
                SendOwedUnkey();
                return hz;
            }
            catch (Exception ex)
            {
                if (!_rigSilent)
                {
                    AppLog.Write($"poll: getFrequency failed: {ex.Message}");
                }
            }
            if (!client.HasLink || !ReferenceEquals(client, Client))
            {
                return null;   // the link is the problem, not the radio
            }
            if (tries <= 1)
            {
                ShowRigSilent(client, true);
                return null;
            }
            await Task.Delay(250);
        }
    }

    private void ShowRigSilent(RigctldClient client, bool silent)
    {
        if (silent == _rigSilent || !ReferenceEquals(client, Client))
        {
            return;
        }
        _rigSilent = silent;
        AppLog.Write(silent ? "connection: rigctld answers, the radio doesn't" : "connection: the radio answers again");
        if (!silent)
        {
            _slowPollRequested = true;
        }
        Notify(RigChange.RigSilent);
    }

    private async Task PollFieldsAsync(RigctldClient client)
    {
        // The rig's memory scan (RigSession.MemoryScan.cs): while it runs,
        // a short scan tick replaces this poll.
        if (await MemoryScanPollAsync(client))
        {
            return;
        }
        var generationAtStart = _commandGeneration;
        long? polledMain = null;
        long? polledSub = null;

        // Each box is read by side — MAIN raw "FA"/"MD0", SUB "f Sub" — not
        // by hamlib's active VFO. Until 2026-10-06 these were "f currVFO",
        // "m currVFO" and a `v`-based read for SUB, so whenever "VS"/"FT"
        // was SUB (TX:SUB, or a SUB memory scan) the two boxes traded
        // places. Same fix as the Mac's fast tier.
        var sends = _mainTuning.Sends;
        if (await ReadMainFrequencyAsync(client) is { } mainHz)
        {
            polledMain = mainHz;
            if (FrequencyWasRead(sub: false, sends))
            {
                State.FrequencyHz = mainHz;
                Notify(RigChange.MainFrequency);
            }
        }
        else if (_rigSilent)
        {
            // Each of the other reads would wait out its timeout too, which
            // is minutes for a whole poll.
            return;
        }

        try
        {
            sends = _subTuning.Sends;
            var hz = await client.GetSubFrequencyAsync();
            polledSub = hz;
            if (FrequencyWasRead(sub: true, sends))
            {
                State.SecondaryFrequencyHz = hz;
                Notify(RigChange.SubFrequency);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"poll: getSecondaryFrequency failed: {ex.Message}");
        }

        // Fast tier, like the Mac's refreshFastTier, so _lastVfoState never
        // pairs a frequency with a stale VFO/Memory reading.
        var mainMemory = await ReadMemoryStateAsync(client, sub: false);
        var subMemory = await ReadMemoryStateAsync(client, sub: true);
        // Both clarifiers, every poll (RigFilterControls.RefreshClarifiersAsync).
        await Filter.RefreshClarifiersAsync(client);
        Notify(RigChange.Clarifier);

        var slowTier = (_pollCount++ % Options.SlowPollEvery() == 0 || _slowPollRequested) && !ProfileBusy;
        if (slowTier)
        {
            _slowPollRequested = false;
            try
            {
                // Not from a poll that straddled a command: a split write
                // changes "FR" too, and this read may predate it.
                if (await client.GetRawIntAsync("FR") is { } fr && generationAtStart == _commandGeneration)
                {
                    ApplySingleReceive(fr);
                }
            }
            catch (Exception ex)
            {
                AppLog.Write($"poll: FR failed: {ex.Message}");
            }

            try
            {
                if (await client.GetRawBoolAsync("ST") is { } split
                    && generationAtStart == _commandGeneration && split != _splitOn)
                {
                    AppLog.Write($"split: ST reply {(split ? 1 : 0)}");
                    _splitOn = split;
                    Notify(RigChange.Split);
                }
                if (await client.GetRawDigitAsync("FT") is { } ft)
                {
                    _txSideSub = ft == 1;
                }
                Notify(RigChange.TxSide);
            }
            catch (Exception ex)
            {
                AppLog.Write($"poll: ST/FT failed: {ex.Message}");
            }

            // Slow tier: modes rarely change, and a C4FM switch only has to
            // start the WPSD lookup and skip the MENU grid's GT0/PR1 (which
            // go unanswered in C4FM). Main's fast-tier mode read also clears
            // MainIsC4fm as soon as it reads a mode this app knows.
            State.MainIsC4fm = await ReadC4fmAsync(client, sub: false) ?? State.MainIsC4fm;
            // Sub's whole mode, not just C4FM: the filter controls need it
            // while SUB is selected (hamlib's "m" only reads the active side).
            if (await ReadModeCodeAsync(client, sub: true) is { } subCode)
            {
                State.SubIsC4fm = subCode is 'H' or 'I';
                State.SubMode = RigModeExtensions.FromCatModeCode(subCode) ?? State.SubMode;
            }
            if (State.MainIsC4fm == true && State.Mode is not null)
            {
                // hamlib's mode read fails in C4FM, which left the last
                // analog mode showing.
                State.Mode = null;
                Notify(RigChange.Modes);
            }
        }

        var generationChanged = generationAtStart != _commandGeneration;
        if ((polledMain, polledSub) != _lastLoggedPoll)
        {
            _lastLoggedPoll = (polledMain, polledSub);
            AppLog.Write($"poll: main={polledMain?.ToString() ?? "failed"} sub={polledSub?.ToString() ?? "failed"}{(generationChanged ? " (command mid-poll, swap tracking skipped)" : "")} swapped={_swapTracker.Swapped}");
        }

        // In split "FB" is MAIN's TX VFO, not the SUB receiver, so an exchange
        // there is MAIN's A/B swap and the L/R audio stays put.
        if (_splitOn == true)
        {
            _swapTracker.ResetBaseline();
        }
        else if (polledMain is { } main && !generationChanged)
        {
            _swapTracker.OnPoll(main, polledSub);
        }

        // A V/M or channel command that landed mid-poll already set these
        // optimistically; this poll's reads may predate it.
        if (!generationChanged)
        {
            ApplyMemoryState(mainMemory, subMemory);
        }

        // Raw "MD0" rather than hamlib's "m currVFO" (see the frequency
        // reads above); it also reads C4FM, which "m" answered with an error.
        ApplyMainModeCode(await ReadModeCodeAsync(client, sub: false));

        // Only from a genuine VFO-mode snapshot — in Memory mode Main's
        // frequency/mode are the channel's, not the VFO's.
        if (State.InVfoMode && polledMain is { } vfoHz && generationAtStart == _commandGeneration)
        {
            _lastVfoState = (vfoHz, State.Mode);
        }

        try
        {
            var ptt = await client.GetPttAsync();
            State.Ptt = ptt;
        }
        catch (Exception ex)
        {
            AppLog.Write($"poll: getPtt failed: {ex.Message}");
        }

        try
        {
            var level = await client.GetLevelAsync("RFPOWER");
            // Held after a send, so the MENU grid's RF POWER label
            // doesn't flick back to a level read just before a send landed.
            if (level is { } shown && !Options.HoldsPower() && DateTime.UtcNow >= _powerHoldUntil)
            {
                State.PowerLevel = shown;
                Notify(RigChange.Power);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"poll: getLevel(RFPOWER) failed: {ex.Message}");
        }

        // The meters use only this poll's readings (null on failure, so the
        // needle rests); the text fields keep their last value.
        double? polledWatts = null;
        double? polledSwr = null;
        try
        {
            var watts = await client.GetLevelAsync("RFPOWER_METER_WATTS");
            polledWatts = watts;
            if (watts is { } w)
            {
                State.PowerWatts = w;
                Notify(RigChange.PowerMeter);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"poll: getLevel(RFPOWER_METER_WATTS) failed: {ex.Message}");
        }

        try
        {
            var swr = await client.GetLevelAsync("SWR");
            polledSwr = swr;
            if (swr is { } s)
            {
                State.Swr = s;
                Notify(RigChange.PowerMeter);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"poll: getLevel(SWR) failed: {ex.Message}");
        }

        await PollMetersAsync(client, polledWatts, polledSwr);

        // Last, so its C4FM check sees this poll's mode. Each read is
        // best-effort inside.
        if (slowTier)
        {
            await Menu.RefreshFromRigAsync(client);
            await Menu.RefreshStatusAsync(client);
            await Filter.RefreshFromRigAsync(client);
            // The CW window's speed/BK-IN/pitch, unless the CW page has
            // just read them.
            // Also while a hub client is connected: the iPad's CW pane
            // blocks on BK-IN and times its chunks by the keyer speed, both
            // from the pushed state.
            if (Options.KeyerReadsWanted() || HubWantsKeyerReads())
            {
                await Menu.RefreshKeyerAsync(client);
            }
        }
        Notify(RigChange.PollDone);
        TransmitChanged();
    }

    private static async Task<bool?> ReadC4fmAsync(RigctldClient client, bool sub)
    {
        try
        {
            return await client.IsC4fmAsync(sub);
        }
        catch (Exception ex)
        {
            AppLog.Write($"poll: {(sub ? "MD1" : "MD0")} failed: {ex.Message}");
            return null;
        }
    }

    private static async Task<char?> ReadModeCodeAsync(RigctldClient client, bool sub)
    {
        try
        {
            return await client.GetModeCodeAsync(sub);
        }
        catch (Exception ex)
        {
            AppLog.Write($"poll: {(sub ? "MD1" : "MD0")} failed: {ex.Message}");
            return null;
        }
    }

    /// S-meter reads, same as the Mac's refreshFastTier: Main from hamlib's
    /// STRENGTH, Sub from raw "RM2" (STRENGTH only reads the active side),
    /// and COMP/ALC/ID/VDD from raw "RM" only while transmitting — four
    /// extra round trips aren't worth paying in RX. Nothing is carried
    /// forward on failure: a live meter should fall to rest, not freeze.
    private async Task PollMetersAsync(RigctldClient client, double? powerWatts, double? swr)
    {
        async Task<T?> Try<T>(string what, Func<Task<T?>> read) where T : struct
        {
            try
            {
                return await read();
            }
            catch (Exception ex)
            {
                AppLog.Write($"poll: {what} failed: {ex.Message}");
                return null;
            }
        }

        State.SmeterDb = await Try("getLevel(STRENGTH)", () => client.GetLevelAsync("STRENGTH"));
        var subRaw = await Try("RM2", () => client.GetMeterReadingAsync(2));
        State.SubSmeterDb = subRaw is { } raw ? SMeterScale.StrengthDb(raw) : null;
        State.TxMeters = State.Ptt
            ? new TxMeterReadings(
                Comp: await Try("RM3", () => client.GetMeterReadingAsync(3)),
                Alc: await Try("RM4", () => client.GetMeterReadingAsync(4)),
                Idd: await Try("RM7", () => client.GetMeterReadingAsync(7)),
                Vdd: await Try("RM8", () => client.GetMeterReadingAsync(8)))
            : null;

        MeterReadings = new MeterReadings(powerWatts, swr, State.TxMeters);
        Notify(RigChange.Meters);
    }

    /// One side's VFO/Memory reading: "VM", then "MC" and "MT" only while
    /// in plain Memory mode (two extra round trips only when they mean
    /// something, as on the Mac). Null when "VM" itself failed, so the
    /// last known state is kept rather than blanked by one bad reply.
    private static async Task<(int Raw, int? Channel, string? Tag)?> ReadMemoryStateAsync(RigctldClient client, bool sub)
    {
        var p1 = sub ? 1 : 0;
        int raw;
        try
        {
            if (await client.GetVfoMemoryModeAsync(sub) is not { } value)
            {
                return null;
            }
            raw = value;
        }
        catch (Exception ex)
        {
            AppLog.Write($"poll: VM{p1} failed: {ex.Message}");
            return null;
        }
        if (raw != 11)
        {
            return (raw, null, null);
        }
        int? channel = null;
        string? tag = null;
        try
        {
            channel = await client.GetMemoryChannelAsync(sub);
            if (channel is { } c)
            {
                tag = await client.GetMemoryChannelTagAsync(c);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"poll: MC{p1}/MT failed: {ex.Message}");
        }
        return (raw, channel, tag);
    }

    private void ApplyMemoryState((int Raw, int? Channel, string? Tag)? main, (int Raw, int? Channel, string? Tag)? sub)
    {
        if (main is { } m)
        {
            if (m.Raw != State.VfoMemoryRaw)
            {
                AppLog.Write($"memory: VM0 {State.VfoMemoryRaw?.ToString() ?? "unread"} -> {m.Raw}");
            }
            State.VfoMemoryRaw = m.Raw;
            State.MemoryChannel = m.Channel;
            State.MemoryChannelTag = m.Tag;
        }
        if (sub is { } s)
        {
            State.SubVfoMemoryRaw = s.Raw;
            State.SubMemoryChannel = s.Channel;
            State.SubMemoryChannelTag = s.Tag;
        }
        Notify(RigChange.Memory);
    }

    /// A new session starts from unread: the rig may have been changed
    /// from its front panel (or by another app) in between.
    private void ClearMemoryState()
    {
        State.VfoMemoryRaw = null;
        State.MemoryChannel = null;
        State.MemoryChannelTag = null;
        State.SubVfoMemoryRaw = null;
        State.SubMemoryChannel = null;
        State.SubMemoryChannelTag = null;
        _lastVfoState = null;
        State.MemoryScan = null;
        _txSideBeforeScanSub = null;
        State.HighSwr = null;
        Notify(RigChange.TxSide);
        ScanChanged();
    }
}
