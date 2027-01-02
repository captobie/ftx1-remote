using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1RemoteWindows.Services;

/// The rig's MENU pages.
public enum MenuPage
{
    Ssb,
    Cw,
    Fm,
    /// The Integrated View's Transmit settings (MenuGrid.TransmitSettings).
    Transmit,
}

/// The MENU grid's commands and reads, without its buttons: what each
/// setting sends (the Mac's CommandQueue.swift), and the reads that keep it
/// current (HubService.refreshSlowTier). The Windows MenuGrid draws from it,
/// and the Desktop hub's dispatcher calls it for the iPad. Not thread-safe:
/// use it from the thread (or SynchronizationContext) it belongs to.
///
/// Only the page on screen is read in the slow poll tier, and switching
/// pages reads the new one at once, so the tier doesn't grow with every page.
/// The Mac reads all pages every tier, and so does this one while it is a hub
/// with clients (<see cref="ReadsEveryPage"/>). Nothing here depends on a hidden
/// page's values (Enable Transmit's force-unkey sends MOX off
/// unconditionally).
public sealed class RigMenuControls(RigState state)
{
    private RigctldClient? _client;

    public RigState State { get; } = state;

    /// The page the slow tier reads.
    public MenuPage Page { get; set; } = MenuPage.Ssb;

    /// The Integrated View shows the transmit settings beside that page: they are read too.
    public bool ReadsTransmitSettings { get; set; }

    /// The mode the Transmit page was built for (C4FM flagged apart, since
    /// RigMode has none); it decides which settings that page reads.
    public (RigMode? Mode, bool IsC4fm) TransmitMode { get; set; }

    /// Keeps the poll's read and a page switch's read from running at
    /// once; a request that arrives mid-read runs when that one finishes.
    private bool _refreshInFlight;
    private bool _refreshPending;

    /// Bumped before and after every command. A slow-tier read that saw it
    /// change was racing that command, so it's thrown away rather than
    /// overwriting the optimistic value with a stale one — the Mac's
    /// commandGeneration check in refreshSlowTier.
    private int _commandGeneration;

    /// The state changed here: a read or a command landed.
    public event Action? Changed;
    public event Action? ClientChanged;

    /// A command or read failed, or was refused.
    public event Action<string>? StatusMessage;
    public void Report(string message) => StatusMessage?.Invoke(message);

    /// Awaited right before MOX on or ANT TUNE keys the rig: a running
    /// memory scan is stopped there, as before PTT.
    public Func<Task>? BeforeTransmitAsync { get; set; }

    /// RF POWER sent a new level (0.0-1.0), so another power control can
    /// move and hold like it does for its own sends.
    public event Action<double>? PowerLevelSent;

    /// Set on connect, null on disconnect.
    public RigctldClient? Client
    {
        get => _client;
        set
        {
            _client = value;
            ClientChanged?.Invoke();
        }
    }

    /// Set while the link is a hub, null otherwise: sends a command there and shows what
    /// the action changes (RigSession.Hub.cs).
    internal Action<RigCommand, Action>? HubSend
    {
        get => _hubSend;
        set
        {
            _hubSend = value;
            ClientChanged?.Invoke();
        }
    }

    private Action<RigCommand, Action>? _hubSend;

    /// There is a radio to set, directly or through a hub.
    public bool IsUsable => _client is not null || _hubSend is not null;

    /// The hub's state was put into <see cref="State"/>.
    internal void StateShown() => Changed?.Invoke();

    /// True: every page is read, not only the one on screen. While this program is a hub
    /// with clients, whose pages it doesn't know.
    public Func<bool> ReadsEveryPage { get; set; } = () => false;

    /// MainWindow's transmit gate (Enable Transmit, the transmitting side's
    /// band and license privileges) — it knows the TX side, which RigState
    /// doesn't carry. Until set, everything is blocked.
    public Func<TransmitAction, string?>? GateReason { get; set; }

    public string? GateReasonFor(TransmitAction action) => GateReason is { } gate ? gate(action) : Loc.S("transmitGate.transmitDisabled");

    // Settings: what each button sends, with the value applied to the
    // shared RigState at once (see SendAsync). Public for the Desktop hub,
    // which runs the iPad's MENU grid through them. Values are the rig's
    // (the hub checks ranges first, HubCommandPolicy.ValueProblem).

    public Task SetDisplayLevelAsync(double db) =>
        SendAsync("D-LEVEL", new SetDisplayLevel(db), () => State.DisplayLevel = db, c => c.SetSpectrumScopeLevelAsync(db));

    // "SS"'s PEAK/MARKER sub-functions pack P3 ahead of four fixed "0"s.
    public Task SetDisplayPeakAsync(int level) =>
        SendAsync("D-PEAK", new SetDisplayPeak(level), () => State.DisplayPeak = level, c => c.SetRawPackedDigitAsync("SS01", level, 4));

    public Task SetDisplayMarkerAsync(bool on) =>
        SendAsync("D-MARKER", new SetDisplayMarker(on), () => State.DisplayMarker = on, c => c.SetRawPackedDigitAsync("SS02", on ? 1 : 0, 4));

    // "SS"'s COLOR sub-function: P3 "0"-"9"/"A" ahead of four fixed "0"s.
    public Task SetDisplayColorAsync(int index) =>
        SendAsync("D-COLOR", new SetDisplayColor(index), () => State.DisplayColor = index, c => c.SetSpectrumScopeColorAsync(index));

    // "DA" sets contrast and both brightnesses in one command, so each
    // reads the current triple first and writes the other two back
    // unchanged (CommandQueue.swift's .setDisplayContrast).
    public Task SetDisplayContrastAsync(int value) =>
        SendAsync("D-CONTRAST", new SetDisplayContrast(value), () => State.DisplayContrast = value, async c =>
        {
            var current = await ReadOrNull(() => c.GetDisplaySettingsAsync());
            await c.SetDisplaySettingsAsync(value, current?.Brightness ?? 10, current?.LedBrightness ?? 10);
        });

    public Task SetDisplayDimmerAsync(int value) =>
        SendAsync("DIMMER", new SetDisplayDimmer(value), () => State.DisplayDimmer = value, async c =>
        {
            var current = await ReadOrNull(() => c.GetDisplaySettingsAsync());
            await c.SetDisplaySettingsAsync(current?.Contrast ?? 10, value, current?.LedBrightness ?? 10);
        });

    public Task SetAttAsync(bool on) =>
        SendAsync("ATT", new SetAtt(on), () => State.AttEnabled = on, c => c.SetRawBoolAsync("RA0", on));

    // "PA0": P1 fixed to HF/50, P2 = IPO/AMP1/AMP2.
    public Task SetPreampAsync(int mode) =>
        SendAsync("IPO/AMP", new SetPreamp(mode), () => State.PreampMode = mode, c => c.SetRawIntAsync("PA0", mode, 1));

    public Task SetDnfAsync(bool on) =>
        SendAsync("DNF", new SetDnf(on), () => State.DnfEnabled = on, c => c.SetRawBoolAsync("BC0", on));

    public Task SetAgcAsync(int mode) =>
        SendAsync("AGC", new SetAgc(mode), () => State.AgcMode = mode, c => c.SetRawIntAsync("GT0", mode, 1));

    // "PR1": plain 0/1 — the manual's 1/2 is wrong (hardware-confirmed).
    public Task SetMicEqAsync(bool on) =>
        SendAsync("MIC EQ", new SetMicEq(on), () => State.MicEqEnabled = on, c => c.SetRawBoolAsync("PR1", on));

    public Task SetProcLevelAsync(int level) =>
        SendAsync("PROC LEVEL", new SetProcLevel(level), () => State.ProcLevel = level, c => c.SetRawIntAsync("PL", level, 3));

    // "AC10x": P1=1 is what works on this rig's internal tuner, not the
    // manual's P1=0 (hardware-confirmed on the Mac; don't "fix" it).
    public Task SetTunerAsync(bool on) =>
        SendAsync("TUNER", new SetTuner(on), () => State.TunerEnabled = on, c => c.SetRawBoolAsync("AC10", on));

    public Task SetNbLevelAsync(int level) =>
        SendAsync("NB", new SetNbLevel(level), () => State.NbLevel = level, c => c.SetRawIntAsync("NL0", level, 3));

    public Task SetDnrLevelAsync(int level) =>
        SendAsync("DNR", new SetDnrLevel(level), () => State.DnrLevel = level, c => c.SetRawIntAsync("RL0", level, 2));

    // No mnemonic: Table 3's HF ANT SELECT through "EX" 03/07/04.
    public Task SetAntSelectAsync(int antenna) =>
        SendAsync("ANT", new SetAntSelect(antenna), () => State.AntSelect = antenna, c => c.SetMenuItemAsync(3, 7, 4, antenna.ToString()));

    // "TS" is a bare 0/1, no MAIN/SUB P1.
    public Task SetTxwAsync(bool on) =>
        SendAsync("TXW", new SetTxw(on), () => State.TxwEnabled = on, c => c.SetRawBoolAsync("TS", on));

    public Task SetMicGainAsync(int value) =>
        SendAsync("MIC GAIN", new SetMicGain(value), () => State.MicGain = value, c => c.SetRawIntAsync("MG", value, 3));

    public Task SetAmcLevelAsync(int value) =>
        SendAsync("AMC LEVEL", new SetAmcLevel(value), () => State.AmcLevel = value, c => c.SetRawIntAsync("AO", value, 3));

    public Task SetVoxAsync(bool on) =>
        SendAsync("VOX", new SetVox(on), () => State.VoxEnabled = on, c => c.SetRawBoolAsync("VX", on));

    public Task SetVoxGainAsync(int value) =>
        SendAsync("VOX GAIN", new SetVoxGain(value), () => State.VoxGain = value, c => c.SetRawIntAsync("VG", value, 3));

    /// <paramref name="ms"/> must be one of RigDelayCode's values; anything
    /// else sends nothing.
    public Task SetVoxDelayAsync(int ms) => RigDelayCode.Code(ms) is { } code
        ? SendAsync("VOX DELAY", new SetVoxDelay(ms), () => State.VoxDelayMs = ms, c => c.SetRawIntAsync("VD", code, 2))
        : Task.CompletedTask;

    // "ML1" is MONI's level; "ML0" (its on/off) isn't used — a level of
    // 0 already means off on the rig, so 0 shows as OFF.
    public Task SetMoniLevelAsync(int level) =>
        SendAsync("MONI LEVEL", new SetMoniLevel(level), () => State.MoniLevel = level, c => c.SetRawIntAsync("ML1", level, 3));

    public Task SetKeyerAsync(bool on) =>
        SendAsync("KEYER", new SetKeyer(on), () => State.KeyerEnabled = on, c => c.SetRawBoolAsync("KR", on));

    public Task SetBreakInAsync(bool on) =>
        SendAsync("BK-IN", new SetBreakIn(on), () => State.BreakIn = on, c => c.SetRawBoolAsync("BI", on));

    public Task SetCwSpeedAsync(int wpm) =>
        SendAsync("CW SPEED", new SetCwSpeed(wpm), () => State.CwSpeedWpm = wpm, c => c.SetRawIntAsync("KS", wpm, 3));

    // "KP" is 00-75: 10 Hz steps above 300 Hz.
    public Task SetCwPitchAsync(int hz) =>
        SendAsync("CW PITCH", new SetCwPitch(hz), () => State.CwPitchHz = hz, c => c.SetRawIntAsync("KP", (hz - 300) / 10, 2));

    /// <paramref name="ms"/> must be one of RigDelayCode's values; anything
    /// else sends nothing.
    public Task SetBreakInDelayAsync(int ms) => RigDelayCode.Code(ms) is { } code
        ? SendAsync("BK-DELAY", new SetBreakInDelay(ms), () => State.BkDelayMs = ms, c => c.SetRawIntAsync("SD", code, 2))
        : Task.CompletedTask;

    // Momentary: "ZI0" zero-ins the MAIN side. Receive-only, so not
    // transmit-gated (nor is it on the Mac).
    public Task TriggerZeroInAsync() =>
        SendAsync("ZIN", new TriggerZeroIn(), () => { }, c => c.SendRawFireAndForgetAsync("ZI0"));

    public Task SetCwSpotAsync(bool on) =>
        SendAsync("CW SPOT", new SetCwSpot(on), () => State.CwSpot = on, c => c.SetRawBoolAsync("CS", on));

    // "OS0": fixed MAIN-side P1.
    public Task SetRepeaterShiftAsync(int mode) =>
        SendAsync("RPT SHIFT", new SetRepeaterShift(mode), () => State.RepeaterShiftMode = mode, c => c.SetRawIntAsync("OS0", mode, 1));

    // A plain rig setting over CAT (Table 3's BEACON TYPE, "EX" 07/01/01),
    // so it works without APRS decoding.
    public Task SetAprsBeaconTypeAsync(int type) =>
        SendAsync("BEACON", new SetAprsBeaconType(type), () => State.AprsBeaconType = type, c => c.SetMenuItemAsync(7, 1, 1, type.ToString()));

    // Table 3's FM CH STEP, "EX" 03/06/06.
    public Task SetFmChannelStepAsync(int step) =>
        SendAsync("CH STEP", new SetFmChannelStep(step), () => State.FmChannelStep = step, c => c.SetMenuItemAsync(3, 6, 6, step.ToString()));

    // "CT0": fixed MAIN-side P1.
    public Task SetSquelchTypeAsync(int mode) =>
        SendAsync("SQL TYPE", new SetSquelchType(mode), () => State.SquelchType = mode, c => c.SetRawIntAsync("CT0", mode, 1));

    // "CN00"/"CN01" take an index into the tone/code table.
    public Task SetToneIndexAsync(int index) =>
        SendAsync("TONE FREQ", new SetToneFrequency(index), () => State.CtcssToneIndex = index, c => c.SetRawIntAsync("CN00", index, 3));

    public Task SetDcsIndexAsync(int index) =>
        SendAsync("DCS", new SetDcsCode(index), () => State.DcsCodeIndex = index, c => c.SetRawIntAsync("CN01", index, 3));

    /// This program switched MOX on, and no "off" of its has got through since. The rig
    /// doesn't say whether MOX is on.
    public bool MoxIsOurs { get; private set; }

    /// Switched off without this class (RigSession's force-unkey).
    public void MoxWentOff()
    {
        MoxIsOurs = false;
        State.MoxEnabled = false;
    }

    /// MOX. Only the "on" direction is gated; the reason is returned (and
    /// shown) when it's refused.
    public async Task<string?> SetMoxAsync(bool on)
    {
        if (on && GateReasonFor(TransmitAction.MoxOn) is { } reason)
        {
            AppLog.Write($"transmit-gate: blocked MOX on ({reason})");
            StatusMessage?.Invoke(reason);
            return reason;
        }
        if (_hubSend is not null)
        {
            // Off is for anyone's, on is ours.
            MoxIsOurs = on;
        }
        await SendAsync("MOX", new SetMox(on), () => State.MoxEnabled = on, async c =>
        {
            if (on && BeforeTransmitAsync is { } before)
            {
                await before();
            }
            MoxIsOurs |= on;
            try
            {
                await c.SetMoxAsync(on);
                MoxIsOurs = on;
            }
            catch
            {
                // Not known now: HubHost mustn't take it for off.
                State.MoxEnabled = null;
                throw;
            }
        });
        return null;
    }

    /// ANT TUNE, momentary ("AC103", tuning start). It keys the rig to
    /// tune, hence the gate; the reason is returned when it's refused.
    public async Task<string?> TriggerAntennaTuneAsync()
    {
        if (GateReasonFor(TransmitAction.TriggerAntennaTune) is { } reason)
        {
            AppLog.Write($"transmit-gate: blocked ANT TUNE ({reason})");
            StatusMessage?.Invoke(reason);
            return reason;
        }
        await SendAsync("ANT TUNE", new TriggerAntennaTune(), () => { }, async c =>
        {
            if (BeforeTransmitAsync is { } before)
            {
                await before();
            }
            await c.SendRawFireAndForgetAsync("AC103");
        });
        return null;
    }

    /// RF POWER (5-100 %, read ×100 W): the button's slider, and the
    /// Integrated View's.
    public Task SetPowerLevelAsync(double level)
    {
        level = Math.Clamp(Math.Round(level * 100) / 100, RigState.MinimumPowerLevel, 1);
        PowerLevelSent?.Invoke(level);
        return SendAsync("RF POWER", new SetPowerLevel(level), () => State.PowerLevel = level, c => c.SetPowerLevelAsync(level));
    }

    /// Reads the settings of the page on screen, one best-effort read each
    /// (a failure keeps the last value), then applies them all at once —
    /// unless a command landed or the page changed meanwhile, in which case
    /// the snapshot is dropped (see _commandGeneration). Called from
    /// MainWindow's slow poll tier and on a page switch; same reads as
    /// HubService.refreshSlowTier.
    public async Task RefreshFromRigAsync(RigctldClient client)
    {
        if (_refreshInFlight)
        {
            _refreshPending = true;
            return;
        }
        _refreshInFlight = true;
        try
        {
            do
            {
                _refreshPending = false;
                var generationAtStart = _commandGeneration;
                var pageAtStart = Page;
                foreach (var page in PagesToRead())
                {
                    var apply = page switch
                    {
                        MenuPage.Ssb => await ReadSsbPageAsync(client),
                        MenuPage.Cw => await ReadCwPageAsync(client),
                        MenuPage.Fm => await ReadFmPageAsync(client),
                        MenuPage.Transmit => await ReadTransmitPagesAsync(client),
                        _ => null,
                    };
                    if (apply is not null && generationAtStart == _commandGeneration
                        && pageAtStart == Page && ReferenceEquals(client, _client))
                    {
                        apply();
                        Changed?.Invoke();
                    }
                }
            }
            while (_refreshPending && ReferenceEquals(client, _client));
        }
        finally
        {
            _refreshInFlight = false;
        }
    }

    /// The CW page first: a hub's client that just connected may want to send.
    private MenuPage[] PagesToRead() => ReadsEveryPage() ? [MenuPage.Cw, MenuPage.Fm, MenuPage.Ssb]
        : ReadsTransmitSettings ? [.. new[] { Page, MenuPage.Ssb }.Concat(ModePage() is { } page ? [page] : []).Distinct()]
        : [Page];

    /// The page with the transmitting mode's own settings, besides the SSB page.
    private MenuPage? ModePage() => TransmitMode switch
    {
        (_, true) or (RigMode.Fm or RigMode.DataFm, _) => MenuPage.Fm,
        (RigMode.Cw, _) => MenuPage.Cw,
        _ => null,
    };

    /// The CW window's send pane: break-in and keyer speed, through the same
    /// path as the CW page's BK-IN and CW SPEED buttons (so a slow-tier read
    /// overlapping the set is dropped, and the buttons follow).
    public void SetBreakIn(bool on) => _ = SetBreakInAsync(on);

    public void SetCwSpeed(int wpm) => _ = SetCwSpeedAsync(wpm);

    /// Break-in, keyer speed and CW pitch, read for the CW window while it's
    /// open and the CW page isn't on screen (that page reads them itself).
    /// Best-effort, dropped if a command landed meanwhile, like
    /// RefreshFromRigAsync.
    public async Task RefreshKeyerAsync(RigctldClient client)
    {
        if (PagesToRead().Contains(MenuPage.Cw))
        {
            return;
        }
        var generationAtStart = _commandGeneration;
        var breakIn = await ReadOrNull(() => client.GetRawBoolAsync("BI"));
        var speed = await ReadOrNull(() => client.GetRawIntAsync("KS"));
        var pitchCode = await ReadOrNull(() => client.GetRawIntAsync("KP"));
        if (generationAtStart != _commandGeneration || !ReferenceEquals(client, _client))
        {
            return;
        }
        State.BreakIn = breakIn ?? State.BreakIn;
        State.CwSpeedWpm = speed ?? State.CwSpeedWpm;
        State.CwPitchHz = pitchCode is { } p ? 300 + p * 10 : State.CwPitchHz;
        Changed?.Invoke();
    }

    /// The status strip's settings, whichever page is on screen. The pages
    /// only read their own, so the ones they share are read again here.
    /// Best-effort, dropped if a command landed meanwhile, like
    /// RefreshFromRigAsync.
    public async Task RefreshStatusAsync(RigctldClient client)
    {
        var generationAtStart = _commandGeneration;
        var keyer = await ReadOrNull(() => client.GetRawBoolAsync("KR"));
        var breakIn = await ReadOrNull(() => client.GetRawBoolAsync("BI"));
        var vox = await ReadOrNull(() => client.GetRawBoolAsync("VX"));
        var tuner = await ReadOrNull(() => client.GetTunerEnabledAsync());
        var repeaterShift = await ReadOrNull(() => client.GetRawDigitAsync("OS0"));
        // "ML0" answers three digits (000/001), so not GetRawBoolAsync.
        var moni = await ReadOrNull(() => client.GetRawIntAsync("ML0"));
        // Skipped in C4FM like "PR1" (see ReadSsbPageAsync).
        var proc = State.Mode is not null && State.MainIsC4fm != true
            ? await ReadOrNull(() => client.GetRawIntAsync("PR0"))
            : null;
        var locked = await ReadOrNull(() => client.GetRawBoolAsync("LK"));
        var fineFast = await ReadOrNull(() => client.GetRawIntAsync("FN"));
        // The VFO boxes' FM squelch tags.
        var squelchType = await ReadOrNull(() => client.GetRawDigitAsync("CT0"));
        var subSquelchType = await ReadOrNull(() => client.GetRawDigitAsync("CT1"));
        // The receive lamps.
        var att = await ReadOrNull(() => client.GetRawBoolAsync("RA0"));
        var range = State.MainPreampRange;
        var preamp = range == PreampRange.Hf ? await ReadOrNull(() => client.GetRawIntAsync("PA0")) : null;
        var vhfPreamp = range == PreampRange.Vhf ? await ReadOrNull(() => client.GetRawBoolAsync("PA1")) : null;
        var uhfPreamp = range == PreampRange.Uhf ? await ReadOrNull(() => client.GetRawBoolAsync("PA2")) : null;
        var dnf = await ReadOrNull(() => client.GetRawBoolAsync("BC0"));
        var nb = await ReadOrNull(() => client.GetRawIntAsync("NL0"));
        var dnr = await ReadOrNull(() => client.GetRawIntAsync("RL0"));
        var narrow = await ReadOrNull(() => client.GetRawBoolAsync("NA0"));
        // Unanswered in C4FM (see ReadSsbPageAsync).
        var agc = State.Mode is not null && State.MainIsC4fm != true
            ? await ReadOrNull(() => client.GetRawIntAsync("GT0"))
            : null;
        if (generationAtStart != _commandGeneration || !ReferenceEquals(client, _client))
        {
            return;
        }
        State.AttEnabled = att ?? State.AttEnabled;
        State.PreampMode = preamp ?? State.PreampMode;
        State.VhfPreampEnabled = vhfPreamp ?? State.VhfPreampEnabled;
        State.UhfPreampEnabled = uhfPreamp ?? State.UhfPreampEnabled;
        State.DnfEnabled = dnf ?? State.DnfEnabled;
        State.NbLevel = nb ?? State.NbLevel;
        State.DnrLevel = dnr ?? State.DnrLevel;
        State.MainNarrowEnabled = narrow ?? State.MainNarrowEnabled;
        State.AgcMode = agc ?? State.AgcMode;
        State.KeyerEnabled = keyer ?? State.KeyerEnabled;
        State.BreakIn = breakIn ?? State.BreakIn;
        State.VoxEnabled = vox ?? State.VoxEnabled;
        State.TunerEnabled = tuner ?? State.TunerEnabled;
        State.RepeaterShiftMode = repeaterShift ?? State.RepeaterShiftMode;
        State.MoniEnabled = moni is { } m ? m != 0 : State.MoniEnabled;
        State.ProcEnabled = proc is { } p ? p != 0 : State.ProcEnabled;
        State.LockEnabled = locked ?? State.LockEnabled;
        State.FineTuningMode = fineFast ?? State.FineTuningMode;
        State.SquelchType = squelchType ?? State.SquelchType;
        State.SubSquelchType = subSquelchType ?? State.SubSquelchType;
        Changed?.Invoke();
    }

    /// TransmitSettings: the SSB page (MOX, TUNER, ANT, the mic settings),
    /// plus the CW or FM page for those modes' items.
    private async Task<Action> ReadTransmitPagesAsync(RigctldClient client)
    {
        var modePage = ModePage();
        var ssb = await ReadSsbPageAsync(client);
        var extra = modePage switch
        {
            MenuPage.Fm => await ReadFmPageAsync(client),
            MenuPage.Cw => await ReadCwPageAsync(client),
            _ => null,
        };
        return () =>
        {
            ssb();
            extra?.Invoke();
        };
    }

    private async Task<Action> ReadCwPageAsync(RigctldClient client)
    {
        var moniLevel = await ReadOrNull(() => client.GetRawIntAsync("ML1"));
        var keyer = await ReadOrNull(() => client.GetRawBoolAsync("KR"));
        var breakIn = await ReadOrNull(() => client.GetRawBoolAsync("BI"));
        var speed = await ReadOrNull(() => client.GetRawIntAsync("KS"));
        var pitchCode = await ReadOrNull(() => client.GetRawIntAsync("KP"));
        var delayCode = await ReadOrNull(() => client.GetRawIntAsync("SD"));
        var spot = await ReadOrNull(() => client.GetRawBoolAsync("CS"));

        return () =>
        {
            State.MoniLevel = moniLevel ?? State.MoniLevel;
            State.KeyerEnabled = keyer ?? State.KeyerEnabled;
            State.BreakIn = breakIn ?? State.BreakIn;
            State.CwSpeedWpm = speed ?? State.CwSpeedWpm;
            State.CwPitchHz = pitchCode is { } p ? 300 + p * 10 : State.CwPitchHz;
            State.BkDelayMs = delayCode is { } code ? RigDelayCode.Milliseconds(code) ?? State.BkDelayMs : State.BkDelayMs;
            State.CwSpot = spot ?? State.CwSpot;
        };
    }

    private async Task<Action> ReadFmPageAsync(RigctldClient client)
    {
        // "OS0"/"CT0" answers are read as one digit, like the Mac's.
        var repeaterShift = await ReadOrNull(() => client.GetRawDigitAsync("OS0"));
        var beaconRaw = await ReadStringOrNull(() => client.GetMenuItemAsync(7, 1, 1));
        var channelStepRaw = await ReadStringOrNull(() => client.GetMenuItemAsync(3, 6, 6));
        var squelchType = await ReadOrNull(() => client.GetRawDigitAsync("CT0"));
        var toneIndex = await ReadOrNull(() => client.GetRawIntAsync("CN00"));
        var dcsIndex = await ReadOrNull(() => client.GetRawIntAsync("CN01"));

        return () =>
        {
            State.RepeaterShiftMode = repeaterShift ?? State.RepeaterShiftMode;
            State.AprsBeaconType = int.TryParse(beaconRaw, out var beacon) ? beacon : State.AprsBeaconType;
            State.FmChannelStep = int.TryParse(channelStepRaw, out var step) ? step : State.FmChannelStep;
            State.SquelchType = squelchType ?? State.SquelchType;
            State.CtcssToneIndex = toneIndex ?? State.CtcssToneIndex;
            State.DcsCodeIndex = dcsIndex ?? State.DcsCodeIndex;
        };
    }

    private async Task<Action> ReadSsbPageAsync(RigctldClient client)
    {
        var displaySettings = await ReadOrNull(() => client.GetDisplaySettingsAsync());
        var displayLevel = await ReadOrNull(() => client.GetSpectrumScopeLevelAsync());
        var displayPeak = await ReadOrNull(() => client.GetRawDigitAsync("SS01"));
        var displayMarker = await ReadOrNull(() => client.GetRawBoolAsync("SS02"));
        var displayColor = await ReadOrNull(() => client.GetSpectrumScopeColorAsync());
        var mox = await ReadOrNull(() => client.GetRawBoolAsync("MX"));
        var att = await ReadOrNull(() => client.GetRawBoolAsync("RA0"));
        var preamp = await ReadOrNull(() => client.GetRawIntAsync("PA0"));
        var dnf = await ReadOrNull(() => client.GetRawBoolAsync("BC0"));
        // "GT0"/"PR1" get no reply at all in C4FM, and each unanswered read
        // costs the 1 s timeout plus a reconnect. The Mac skips them in
        // C4FM; this app's RigMode has no C4FM (it reads back as null), so
        // they're skipped whenever the mode isn't one we recognize, or the
        // raw "MD0" read (RigState.MainIsC4fm) says C4FM.
        int? agc = null;
        bool? micEq = null;
        if (State.Mode is not null && State.MainIsC4fm != true)
        {
            agc = await ReadOrNull(() => client.GetRawIntAsync("GT0"));
            micEq = await ReadOrNull(() => client.GetRawBoolAsync("PR1"));
        }
        var procLevel = await ReadOrNull(() => client.GetRawIntAsync("PL"));
        var tuner = await ReadOrNull(() => client.GetTunerEnabledAsync());
        var nbLevel = await ReadOrNull(() => client.GetRawIntAsync("NL0"));
        var dnrLevel = await ReadOrNull(() => client.GetRawIntAsync("RL0"));
        var antSelectRaw = await ReadStringOrNull(() => client.GetMenuItemAsync(3, 7, 4));
        var txw = await ReadOrNull(() => client.GetRawBoolAsync("TS"));
        var micGain = await ReadOrNull(() => client.GetRawIntAsync("MG"));
        var amcLevel = await ReadOrNull(() => client.GetRawIntAsync("AO"));
        var vox = await ReadOrNull(() => client.GetRawBoolAsync("VX"));
        var voxGain = await ReadOrNull(() => client.GetRawIntAsync("VG"));
        var voxDelayCode = await ReadOrNull(() => client.GetRawIntAsync("VD"));

        return () =>
        {
            State.DisplayContrast = displaySettings?.Contrast ?? State.DisplayContrast;
            State.DisplayDimmer = displaySettings?.Brightness ?? State.DisplayDimmer;
            State.DisplayLevel = displayLevel ?? State.DisplayLevel;
            State.DisplayPeak = displayPeak ?? State.DisplayPeak;
            State.DisplayMarker = displayMarker ?? State.DisplayMarker;
            State.DisplayColor = displayColor ?? State.DisplayColor;
            State.MoxEnabled = mox ?? State.MoxEnabled;
            State.AttEnabled = att ?? State.AttEnabled;
            State.PreampMode = preamp ?? State.PreampMode;
            State.DnfEnabled = dnf ?? State.DnfEnabled;
            State.AgcMode = agc ?? State.AgcMode;
            State.MicEqEnabled = micEq ?? State.MicEqEnabled;
            State.ProcLevel = procLevel ?? State.ProcLevel;
            State.TunerEnabled = tuner ?? State.TunerEnabled;
            State.NbLevel = nbLevel ?? State.NbLevel;
            State.DnrLevel = dnrLevel ?? State.DnrLevel;
            State.AntSelect = int.TryParse(antSelectRaw, out var ant) ? ant : State.AntSelect;
            State.TxwEnabled = txw ?? State.TxwEnabled;
            State.MicGain = micGain ?? State.MicGain;
            State.AmcLevel = amcLevel ?? State.AmcLevel;
            State.VoxEnabled = vox ?? State.VoxEnabled;
            State.VoxGain = voxGain ?? State.VoxGain;
            State.VoxDelayMs = voxDelayCode is { } code ? RigDelayCode.Milliseconds(code) ?? State.VoxDelayMs : State.VoxDelayMs;
        };
    }

    private static async Task<T?> ReadOrNull<T>(Func<Task<T?>> read) where T : struct
    {
        try
        {
            return await read();
        }
        catch (Exception ex)
        {
            AppLog.Write($"menu-grid: read failed: {ex.Message}");
            return null;
        }
    }

    private static async Task<string?> ReadStringOrNull(Func<Task<string?>> read)
    {
        try
        {
            return await read();
        }
        catch (Exception ex)
        {
            AppLog.Write($"menu-grid: read failed: {ex.Message}");
            return null;
        }
    }

    /// Applies the new value at once (so the button updates without
    /// waiting for the next slow poll, like the Mac's applyOptimistically),
    /// then sends it. A failed send is reported; the next poll puts the
    /// rig's real value back. Never throws.
    /// <paramref name="hubCommand"/> is the same setting for a hub.
    private async Task SendAsync(string what, RigCommand hubCommand, Action applyOptimistic, Func<RigctldClient, Task> command)
    {
        if (_hubSend is { } toHub)
        {
            toHub(hubCommand, applyOptimistic);
            return;
        }
        if (_client is not { } client)
        {
            return;
        }
        _commandGeneration++;
        applyOptimistic();
        Changed?.Invoke();
        try
        {
            await command(client);
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke($"{what} failed: {ex.Message}");
        }
        _commandGeneration++;
    }

    /// Clears the page's values so a new session doesn't show the previous
    /// one's as current until the first read lands.
    public void ClearState()
    {
        State.DisplayLevel = null;
        State.DisplayPeak = null;
        State.DisplayMarker = null;
        State.DisplayColor = null;
        State.DisplayContrast = null;
        State.DisplayDimmer = null;
        State.MoxEnabled = null;
        State.AttEnabled = null;
        State.PreampMode = null;
        State.VhfPreampEnabled = null;
        State.UhfPreampEnabled = null;
        State.MainNarrowEnabled = null;
        State.DnfEnabled = null;
        State.AgcMode = null;
        State.MicEqEnabled = null;
        State.ProcLevel = null;
        State.TunerEnabled = null;
        State.NbLevel = null;
        State.DnrLevel = null;
        State.AntSelect = null;
        State.TxwEnabled = null;
        State.MicGain = null;
        State.AmcLevel = null;
        State.VoxEnabled = null;
        State.VoxGain = null;
        State.VoxDelayMs = null;
        State.MoniLevel = null;
        State.MoniEnabled = null;
        State.ProcEnabled = null;
        State.LockEnabled = null;
        State.FineTuningMode = null;
        State.TunerTuning = null;
        State.CwMessageStatus = null;
        State.KeyerEnabled = null;
        State.BreakIn = null;
        State.CwSpeedWpm = null;
        State.CwPitchHz = null;
        State.BkDelayMs = null;
        State.CwSpot = null;
        State.RepeaterShiftMode = null;
        State.AprsBeaconType = null;
        State.FmChannelStep = null;
        State.SquelchType = null;
        State.SubSquelchType = null;
        State.CtcssToneIndex = null;
        State.DcsCodeIndex = null;
        Changed?.Invoke();
    }
}
