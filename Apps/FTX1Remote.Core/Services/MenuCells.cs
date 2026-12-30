using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services;

/// The MENU grid's transmit-side items — the Mac's TransmitMenuItem.
public enum TransmitMenuItem
{
    MicGain, ProcLevel, AmcLevel, MicEq, Txw, MoniLevel, Vox, VoxGain, VoxDelay,
    CwSpeed, CwPitch, Keyer, BreakIn, BkDelay, CwSpot, ZeroIn,
    RepeaterShift, SquelchType, ToneFreq, Dcs,
    AntennaTune, Tuner, Antenna, Mox,
}

public static class TransmitMenuItems
{
    /// The items for the mode the rig transmits in (C4FM counts as FM) —
    /// the Mac's TransmitMenuItem.items(for:), same order.
    public static IReadOnlyList<TransmitMenuItem> For(RigMode? mode, bool isC4fm)
    {
        TransmitMenuItem[] antennaRow = [TransmitMenuItem.AntennaTune, TransmitMenuItem.Tuner, TransmitMenuItem.Antenna, TransmitMenuItem.Mox];
        if (isC4fm)
        {
            mode = RigMode.Fm;
        }
        TransmitMenuItem[] items = mode switch
        {
            RigMode.Usb or RigMode.Lsb or RigMode.Am =>
            [
                TransmitMenuItem.MicGain, TransmitMenuItem.ProcLevel, TransmitMenuItem.AmcLevel, TransmitMenuItem.MicEq,
                TransmitMenuItem.Txw, TransmitMenuItem.MoniLevel, TransmitMenuItem.Vox, TransmitMenuItem.VoxGain, TransmitMenuItem.VoxDelay,
            ],
            RigMode.Cw =>
            [
                TransmitMenuItem.CwSpeed, TransmitMenuItem.CwPitch, TransmitMenuItem.Keyer, TransmitMenuItem.BreakIn,
                TransmitMenuItem.BkDelay, TransmitMenuItem.MoniLevel, TransmitMenuItem.CwSpot, TransmitMenuItem.ZeroIn,
            ],
            RigMode.Fm or RigMode.DataFm =>
            [
                TransmitMenuItem.RepeaterShift, TransmitMenuItem.SquelchType, TransmitMenuItem.ToneFreq, TransmitMenuItem.Dcs,
                TransmitMenuItem.MicGain, TransmitMenuItem.MoniLevel,
            ],
            RigMode.Rtty or RigMode.DataUsb => [TransmitMenuItem.MoniLevel, TransmitMenuItem.Txw],
            _ => [TransmitMenuItem.MoniLevel],
        };
        return [.. items, .. antennaRow];
    }
}

public enum MenuCellLook
{
    /// A name over a value, the value in the rig's orange.
    Value,
    /// The same in the ordinary text colour: page keys, keys without a function here.
    Plain,
    /// Two words of the same size ("APRS" / "S.LIST").
    Pair,
    /// One word at the value's size (HOME).
    Word,
}

/// A range picked with − and +; each step is sent at once. Current falls back to the
/// Mac's default while the setting hasn't been read.
public sealed record MenuStepper(Func<double> Current, double Min, double Max, double Step, Func<double, string> Label, Action<double> Set)
{
    /// One step up or down, rounded to the grid so repeated 0.5 dB steps can't drift.
    public void Move(int steps)
    {
        var value = Math.Clamp(Math.Round((Current() + steps * Step) / Step) * Step, Min, Max);
        if (value != Current())
        {
            Set(value);
        }
    }
}

/// One button of the MENU grid. Index is its place on the rig's page, from 1.
public sealed record MenuCell(int Index, string Top, Func<string> Bottom)
{
    public MenuCellLook Look { get; init; }
    /// What a press does; null for the ones that open a stepper or the power slider,
    /// and for the page title.
    public Action? Press { get; init; }
    public MenuStepper? Stepper { get; init; }
    /// RF POWER: a slider, sent when let go (Controls.SetPowerLevelAsync).
    public bool IsPower { get; init; }
    /// Whether it can be pressed now, and a tooltip. Null: always, none.
    public Func<(bool Enabled, string? Tip)>? Status { get; init; }
}

/// What the grid needs from its window. A null one leaves its buttons greyed.
public sealed record MenuHost
{
    /// HOME: tune MAIN to this group's HOME frequency.
    public Action<HomeBand>? TuneHome { get; init; }
    public Action<AprsListKind>? ShowAprsList { get; init; }
    /// PLAY and RECORD: the app's own recorder of MAIN's audio.
    public Action? ShowRecordings { get; init; }
    public Action? ToggleRecording { get; init; }
    public Func<(bool IsRecording, bool CanRecord)>? Recording { get; init; }
    /// The page 3 bottom row: a title and the first level of its "EX" items.
    public Action<string, int[]>? ShowDeepSettings { get; init; }
}

/// The MENU grid as a table (the Mac's MenuPageView): what each button is called, shows
/// and does. The Windows and Linux grids draw it; what is sent, and the reads behind the
/// values, are RigMenuControls'. Kinds follow the Mac: on/off settings flip, small
/// choices go to the next value, wide ranges open a stepper.
public sealed class MenuCells
{
    public const int Columns = 7, Rows = 4;

    private readonly RigState _state;
    private readonly MenuHost _host;
    private List<MenuCell> _cells = [];

    public RigMenuControls Controls { get; }

    public MenuCells(RigMenuControls controls, MenuHost host)
    {
        Controls = controls;
        _state = controls.State;
        _host = host;
    }

    /// The buttons of a page. The Transmit page is the one for Controls.TransmitMode.
    public IReadOnlyList<MenuCell> Page(MenuPage page)
    {
        _cells = [];
        switch (page)
        {
            case MenuPage.Ssb: SsbPage(); break;
            case MenuPage.Cw: CwPage(); break;
            case MenuPage.Fm: FmPage(); break;
            case MenuPage.Transmit: TransmitPage(); break;
        }
        return _cells;
    }

    // SSB page (page 1/3). Item numbers are the rig's own, left to right,
    // top to bottom; see MenuPageView.menuButton(for:)'s doc comment for
    // how each one was worked out and hardware-confirmed on the Mac. Every
    // button acts through one of the public setters further down, which
    // the iPad's Desktop hub (Services/Hub/RigCommandDispatcher.cs) calls
    // too, so the two can't drift apart.

    private void SsbPage()
    {
        // 1: the rig's page-select button. A no-op on the Mac too.
        Add(new(1, "PAGE 1/3", () => "SSB"));

        AddStepper(2, "D-LEVEL", () => DisplayLevelLabel(_state.DisplayLevel),
            current: () => _state.DisplayLevel ?? 0, min: -30, max: 30, step: 0.5,
            valueLabel: db => DisplayLevelLabel(db),
            set: db => _ = Controls.SetDisplayLevelAsync(db));

        AddCycle(3, "D-PEAK", () => _state.DisplayPeak is { } p ? $"LV{p + 1}" : "—",
            () => _ = Controls.SetDisplayPeakAsync(((_state.DisplayPeak ?? 0) + 1) % 5));

        AddToggle(4, "D-MARKER", () => _state.DisplayMarker, on => _ = Controls.SetDisplayMarkerAsync(on));

        // "SS"'s COLOR sub-function (P2=3), the rig's own scope colors.
        AddStepper(5, "D-COLOR", () => SpectrumScopeColor.Label(_state.DisplayColor),
            current: () => _state.DisplayColor ?? 0, min: 0, max: SpectrumScopeColor.Count - 1, step: 1,
            valueLabel: v => SpectrumScopeColor.Label((int)v),
            set: v => _ = Controls.SetDisplayColorAsync((int)v));

        AddStepper(6, "D-CONTRAST", () => IntLabel(_state.DisplayContrast),
            current: () => _state.DisplayContrast ?? 10, min: 0, max: 20, step: 1,
            valueLabel: v => $"{v:0}",
            set: v => _ = Controls.SetDisplayContrastAsync((int)v));

        AddStepper(7, "DIMMER", () => IntLabel(_state.DisplayDimmer),
            current: () => _state.DisplayDimmer ?? 10, min: 0, max: 20, step: 1,
            valueLabel: v => $"{v:0}",
            set: v => _ = Controls.SetDisplayDimmerAsync((int)v));

        AddMox(8);

        AddToggle(9, "ATT", () => _state.AttEnabled, on => _ = Controls.SetAttAsync(on));

        AddCycle(10, "IPO/AMP", () => PreampLabel(_state.PreampMode),
            () => _ = Controls.SetPreampAsync(((_state.PreampMode ?? 0) + 1) % 3));

        AddToggle(11, "DNF", () => _state.DnfEnabled, on => _ = Controls.SetDnfAsync(on));

        // The read can report AUTO's sub-states (5/6); the set takes 0-4
        // only, so the cycle collapses them to AUTO before stepping.
        AddCycle(12, "AGC", () => AgcLabel(_state.AgcMode),
            () => _ = Controls.SetAgcAsync((AgcCollapsedMode(_state.AgcMode) + 1) % 5));

        AddTransmitItem(TransmitMenuItem.MicEq, 13);

        AddTransmitItem(TransmitMenuItem.ProcLevel, 14);

        AddAntennaTune(15);

        AddTransmitItem(TransmitMenuItem.Tuner, 16);

        // 17: no function on this page on the rig; left empty.

        AddStepper(18, "NB", () => OffOrNumber(_state.NbLevel),
            current: () => _state.NbLevel ?? 5, min: 0, max: 10, step: 1,
            valueLabel: v => OffOrNumber((int)v),
            set: v => _ = Controls.SetNbLevelAsync((int)v));

        AddStepper(19, "DNR", () => OffOrNumber(_state.DnrLevel),
            current: () => _state.DnrLevel ?? 5, min: 0, max: 10, step: 1,
            valueLabel: v => OffOrNumber((int)v),
            set: v => _ = Controls.SetDnrLevelAsync((int)v));

        AddTransmitItem(TransmitMenuItem.Antenna, 20);

        AddTransmitItem(TransmitMenuItem.Txw, 21);

        AddRfPower(22);

        AddTransmitItem(TransmitMenuItem.MicGain, 23);

        AddTransmitItem(TransmitMenuItem.AmcLevel, 24);

        AddTransmitItem(TransmitMenuItem.Vox, 25);

        AddTransmitItem(TransmitMenuItem.VoxGain, 26);

        AddTransmitItem(TransmitMenuItem.VoxDelay, 27);

        AddNav(28, "▶", MenuPage.Cw);
    }

    // CW page (page 2/3). Items 3-7, 15-18 and 23-27 have no function on
    // this page on the rig and are left empty (the Mac's hiddenCWItems).

    private void CwPage()
    {
        Add(new(1, "PAGE 2/3", () => "CW"));

        AddTransmitItem(TransmitMenuItem.MoniLevel, 2);

        AddTransmitItem(TransmitMenuItem.Keyer, 8);

        AddTransmitItem(TransmitMenuItem.BreakIn, 9);

        AddTransmitItem(TransmitMenuItem.CwSpeed, 10);

        AddTransmitItem(TransmitMenuItem.CwPitch, 11);

        AddTransmitItem(TransmitMenuItem.BkDelay, 12);

        AddTransmitItem(TransmitMenuItem.ZeroIn, 13);

        AddTransmitItem(TransmitMenuItem.CwSpot, 14);

        // CW MESSAGE memory: wired on the Mac but unreliable there, so it's
        // a disabled placeholder on both. Its play ("KY1") must pass
        // TransmitGate's PlayCwMessage check if it's ever enabled.
        AddDisabled(19, "MESSAGE");

        // Not the rig's CW MESSAGE memory (as on the rig): the Mac
        // repurposes these to record the app's own Main audio to a WAV
        // (RECORD, AudioRecorder) and browse/play what's recorded (PLAY,
        // the Recordings window).
        AddHost(20, "PLAY", " ", MenuCellLook.Word, _host.ShowRecordings);
        // Stays clickable while recording, so it can always be stopped.
        Add(new(21, "RECORD", () => _host.Recording?.Invoke().IsRecording == true ? "ON" : "OFF")
        {
            Press = () => _host.ToggleRecording?.Invoke(),
            Status = () => _host.ToggleRecording is null || _host.Recording is null ? (false, null) : _host.Recording() switch
            {
                (true, _) => (true, Loc.S("menuGrid.stopRecordingAndSave")),
                (_, true) => (true, Loc.S("menuGrid.recordTheMainAudio")),
                _ => (false, Loc.S("menuGrid.turnOnAudioToRecord")),
            },
        });

        AddNav(22, "◀", MenuPage.Ssb);
        AddNav(28, "▶", MenuPage.Fm);
    }

    // FM/C4FM page (page 3/3). Items 4, 5, 16 and 17 have no function on
    // this page on the rig and are left empty (the Mac's hiddenFMItems).

    private void FmPage()
    {
        Add(new(1, "PAGE 3/3", () => "FM"));

        // Opens a DTMF entry screen on the rig — no CAT path to it, and
        // sending DTMF transmits. A single word on the rig, like HOME.
        Add(new(2, " ", () => "DTMF") { Look = MenuCellLook.Word, Status = Never });

        // No CAT command anywhere for these (manual, Table 3, hamlib); see
        // MenuPageView's doc comment.
        AddDisabled(3, "T-CALL");

        AddTransmitItem(TransmitMenuItem.RepeaterShift, 6);

        AddDisabled(7, "REV");
        AddDisabled(8, "DG-ID TX");
        AddDisabled(9, "DG-ID RX");
        AddDisabled(10, "HRI MODE");

        // The station/message lists come from this app's own APRS decoder
        // (off the audio, Services/AprsDecoder.cs), as on the Mac — the rig
        // has no CAT read for its own lists.
        AddHost(11, "S.LIST", "APRS", MenuCellLook.Pair, _host.ShowAprsList is { } stations ? () => stations(AprsListKind.Stations) : null);
        AddHost(12, "M.LIST", "APRS", MenuCellLook.Pair, _host.ShowAprsList is { } messages ? () => messages(AprsListKind.Messages) : null);

        AddCycle(13, "BEACON", () => _state.AprsBeaconType switch { 0 => "OFF", 1 => "AUTO", 2 => "SMART", _ => "—" },
            () => _ = Controls.SetAprsBeaconTypeAsync(((_state.AprsBeaconType ?? 0) + 1) % 3));

        // Momentary "send beacon now": no mnemonic and no Table 3 entry, and
        // it transmits, so the Mac never probed for one either.
        AddDisabled(14, "BCN-TX");

        AddCycle(15, "CH STEP", () => FmChannelStepLabel(_state.FmChannelStep),
            () => _ = Controls.SetFmChannelStepAsync(((_state.FmChannelStep ?? 0) + 1) % 6));

        AddTransmitItem(TransmitMenuItem.SquelchType, 18);

        AddTransmitItem(TransmitMenuItem.ToneFreq, 19);

        AddTransmitItem(TransmitMenuItem.Dcs, 20);

        // No CAT for the rig's own HOME channels: tunes to the current band
        // group's HOME frequency instead (see HomeBand; editable in
        // Settings → Home Freq). Does nothing
        // between groups.
        AddHost(21, "HOME", " ", MenuCellLook.Word, _host.TuneHome is { } tune
            ? () =>
            {
                if (HomeBand.Containing(_state.FrequencyHz) is { } band)
                {
                    tune(band);
                }
            }
            : null);

        AddNav(22, "◀", MenuPage.Cw);

        // The rig's page-3 bottom row opens the SET-mode (Deep Settings)
        // screens. APRS spans Table 3's categories 6-8 (SETTING/BEACON/
        // FILTER), like the rig's button and the Mac's.
        AddHost(23, "SETTING", "RADIO", MenuCellLook.Pair, DeepSettings("RADIO", 1));
        AddHost(24, "SETTING", "CW", MenuCellLook.Pair, DeepSettings("CW", 2));
        AddHost(25, "SETTING", "OPERATION", MenuCellLook.Pair, DeepSettings("OPERATION", 3));
        AddHost(26, "SETTING", "DISPLAY", MenuCellLook.Pair, DeepSettings("DISPLAY", 4));
        AddHost(27, "SETTING", "EXTENSION", MenuCellLook.Pair, DeepSettings("EXTENSION", 5));
        AddHost(28, "SETTING", "APRS", MenuCellLook.Pair, DeepSettings("APRS", 6, 7, 8));
    }

    /// One transmit-side MENU item at grid position <paramref name="index"/>:
    /// the cells the SSB/CW/FM pages and the Integrated View's transmit
    /// settings (TransmitItems) share, so both look and send the same — the
    /// Mac's TransmitMenuButton.
    private void AddTransmitItem(TransmitMenuItem item, int index)
    {
        switch (item)
        {
            case TransmitMenuItem.MicGain:
                AddStepper(index, "MIC GAIN", () => IntLabel(_state.MicGain),
                    current: () => _state.MicGain ?? 50, min: 0, max: 100, step: 1,
                    valueLabel: v => $"{v:0}",
                    set: v => _ = Controls.SetMicGainAsync((int)v));
                break;
            case TransmitMenuItem.ProcLevel:
                AddStepper(index, "PROC LEVEL", () => OffOrNumber(_state.ProcLevel),
                    current: () => _state.ProcLevel ?? 50, min: 0, max: 100, step: 1,
                    valueLabel: v => OffOrNumber((int)v),
                    set: v => _ = Controls.SetProcLevelAsync((int)v));
                break;
            case TransmitMenuItem.AmcLevel:
                AddStepper(index, "AMC LEVEL", () => IntLabel(_state.AmcLevel),
                    current: () => _state.AmcLevel ?? 50, min: 1, max: 100, step: 1,
                    valueLabel: v => $"{v:0}",
                    set: v => _ = Controls.SetAmcLevelAsync((int)v));
                break;
            case TransmitMenuItem.MicEq:
                AddToggle(index, "MIC EQ", () => _state.MicEqEnabled, on => _ = Controls.SetMicEqAsync(on));
                break;
            case TransmitMenuItem.Txw:
                AddToggle(index, "TXW", () => _state.TxwEnabled, on => _ = Controls.SetTxwAsync(on));
                break;
            case TransmitMenuItem.MoniLevel:
                AddStepper(index, "MONI LEVEL", () => OffOrNumber(_state.MoniLevel),
                    current: () => _state.MoniLevel ?? 50, min: 0, max: 100, step: 1,
                    valueLabel: v => OffOrNumber((int)v),
                    set: v => _ = Controls.SetMoniLevelAsync((int)v));
                break;
            case TransmitMenuItem.Vox:
                AddToggle(index, "VOX", () => _state.VoxEnabled, on => _ = Controls.SetVoxAsync(on));
                break;
            case TransmitMenuItem.VoxGain:
                AddStepper(index, "VOX GAIN", () => IntLabel(_state.VoxGain),
                    current: () => _state.VoxGain ?? 50, min: 0, max: 100, step: 1,
                    valueLabel: v => $"{v:0}",
                    set: v => _ = Controls.SetVoxGainAsync((int)v));
                break;
            case TransmitMenuItem.VoxDelay:
                // Steps through RigDelayCode's 0-33 codes, shown in ms.
                AddStepper(index, "VOX DELAY", () => _state.VoxDelayMs is { } ms ? $"{ms} ms" : "—",
                    current: () => RigDelayCode.Code(_state.VoxDelayMs ?? 300) ?? 6, min: 0, max: RigDelayCode.MaxCode, step: 1,
                    valueLabel: code => $"{RigDelayCode.Milliseconds((int)code)} ms",
                    set: code =>
                    {
                        if (RigDelayCode.Milliseconds((int)code) is { } ms)
                        {
                            _ = Controls.SetVoxDelayAsync(ms);
                        }
                    });
                break;
            case TransmitMenuItem.CwSpeed:
                AddStepper(index, "CW SPEED", () => _state.CwSpeedWpm is { } wpm ? $"{wpm} WPM" : "—",
                    current: () => _state.CwSpeedWpm ?? 20, min: 4, max: 60, step: 1,
                    valueLabel: v => $"{v:0} WPM",
                    set: v => _ = Controls.SetCwSpeedAsync((int)v));
                break;
            case TransmitMenuItem.CwPitch:
                AddStepper(index, "CW PITCH", () => _state.CwPitchHz is { } hz ? $"{hz} Hz" : "—",
                    current: () => _state.CwPitchHz ?? 700, min: 300, max: 1050, step: 10,
                    valueLabel: v => $"{v:0} Hz",
                    set: v => _ = Controls.SetCwPitchAsync((int)v));
                break;
            case TransmitMenuItem.Keyer:
                AddToggle(index, "KEYER", () => _state.KeyerEnabled, on => _ = Controls.SetKeyerAsync(on));
                break;
            case TransmitMenuItem.BreakIn:
                AddToggle(index, "BK-IN", () => _state.BreakIn, on => _ = Controls.SetBreakInAsync(on));
                break;
            case TransmitMenuItem.BkDelay:
                // "SD" uses the same 00-33 code as VOX DELAY's "VD".
                AddStepper(index, "BK-DELAY", () => _state.BkDelayMs is { } ms ? $"{ms} ms" : "—",
                    current: () => RigDelayCode.Code(_state.BkDelayMs ?? 300) ?? 6, min: 0, max: RigDelayCode.MaxCode, step: 1,
                    valueLabel: code => $"{RigDelayCode.Milliseconds((int)code)} ms",
                    set: code =>
                    {
                        if (RigDelayCode.Milliseconds((int)code) is { } ms)
                        {
                            _ = Controls.SetBreakInDelayAsync(ms);
                        }
                    });
                break;
            case TransmitMenuItem.CwSpot:
                AddToggle(index, "CW SPOT", () => _state.CwSpot, on => _ = Controls.SetCwSpotAsync(on));
                break;
            case TransmitMenuItem.ZeroIn:
                Add(new(index, "ZIN", () => "PUSH") { Press = () => _ = Controls.TriggerZeroInAsync() });
                break;
            case TransmitMenuItem.RepeaterShift:
                AddCycle(index, "RPT SHIFT", () => RepeaterShiftLabel(_state.RepeaterShiftMode),
                    () => _ = Controls.SetRepeaterShiftAsync(((_state.RepeaterShiftMode ?? 0) + 1) % 4));
                break;
            case TransmitMenuItem.SquelchType:
                AddCycle(index, "SQL TYPE", () => SqlTypeLabel(_state.SquelchType),
                    () => _ = Controls.SetSquelchTypeAsync(((_state.SquelchType ?? 0) + 1) % 6));
                break;
            case TransmitMenuItem.ToneFreq:
                // Defaults while unread are the Mac's: 100.0 Hz (index 12) and 023.
                AddStepper(index, "TONE FREQ", () => ToneLabel(_state.CtcssToneIndex),
                    current: () => _state.CtcssToneIndex ?? 12, min: 0, max: RigCtcssTone.AllValuesHz.Length - 1, step: 1,
                    valueLabel: i => ToneLabel((int)i),
                    set: i => _ = Controls.SetToneIndexAsync((int)i));
                break;
            case TransmitMenuItem.Dcs:
                AddStepper(index, "DCS", () => RigDcsCode.Code(_state.DcsCodeIndex ?? -1) ?? "—",
                    current: () => _state.DcsCodeIndex ?? 0, min: 0, max: RigDcsCode.AllValues.Length - 1, step: 1,
                    valueLabel: i => RigDcsCode.Code((int)i) ?? "—",
                    set: i => _ = Controls.SetDcsIndexAsync((int)i));
                break;
            case TransmitMenuItem.Tuner:
                AddToggle(index, "TUNER", () => _state.TunerEnabled, on => _ = Controls.SetTunerAsync(on));
                break;
            case TransmitMenuItem.Antenna:
                AddCycle(index, "ANT", () => _state.AntSelect switch { 0 => "ANT1", 1 => "ANT2", _ => "—" },
                    () => _ = Controls.SetAntSelectAsync(((_state.AntSelect ?? 0) + 1) % 2));
                break;
            case TransmitMenuItem.AntennaTune:
                AddAntennaTune(index);
                break;
            case TransmitMenuItem.Mox:
                AddMox(index);
                break;
        }
    }

    /// The Integrated View's Transmit settings: the transmit-side items for
    /// <paramref name="mode"/> (the transmitting side's; null = C4FM or
    /// unknown), three to a row — the Mac's TransmitMenuItem.items(for:).
    private void TransmitPage()
    {
        var (mode, isC4fm) = Controls.TransmitMode;
        var index = 1;
        foreach (var item in TransmitMenuItems.For(mode, isC4fm))
        {
            AddTransmitItem(item, index++);
        }
    }

    /// MOX. Only "on" is gated, so it can always be switched off.
    private void AddMox(int index) => Add(new(index, "MOX", () => OnOff(_state.MoxEnabled))
    {
        Press = () => _ = Controls.SetMoxAsync(!(_state.MoxEnabled ?? false)),
        Status = () => _state.MoxEnabled == true ? (true, null) : Gated(TransmitAction.MoxOn),
    });

    private void AddAntennaTune(int index) => Add(new(index, "ANT TUNE", () => "PUSH")
    {
        Press = () => _ = Controls.TriggerAntennaTuneAsync(),
        Status = () => Gated(TransmitAction.TriggerAntennaTune),
    });

    /// The "RFPOWER" level, 5-100%; the rig's floor is 5 W.
    private void AddRfPower(int index) => Add(new(index, "RF POWER", () => RfPowerLabel(_state.PowerLevel)) { IsPower = true });

    // Builders.

    private void Add(MenuCell cell) => _cells.Add(cell);

    private (bool, string?) Gated(TransmitAction action)
    {
        var reason = Controls.GateReasonFor(action);
        return (reason is null, reason);
    }

    private static (bool, string?) Never() => (false, null);

    private void AddToggle(int index, string top, Func<bool?> get, Action<bool> set) =>
        Add(new(index, top, () => OnOff(get())) { Press = () => set(!(get() ?? false)) });

    private void AddCycle(int index, string top, Func<string> label, Action next) => Add(new(index, top, label) { Press = next });

    private void AddStepper(int index, string top, Func<string> label, Func<double> current,
        double min, double max, double step, Func<double, string> valueLabel, Action<double> set) =>
        Add(new(index, top, label) { Stepper = new(current, min, max, step, valueLabel, set) });

    /// A known rig label that isn't wired: no CAT command, or not worth it.
    private void AddDisabled(int index, string top) =>
        Add(new(index, top, () => "—") { Look = MenuCellLook.Plain, Status = Never });

    /// Page keys (22 back, 28 on), labelled with where they go.
    private void AddNav(int index, string arrow, MenuPage target)
    {
        var name = target switch { MenuPage.Ssb => "SSB", MenuPage.Cw => "CW", _ => "FM" };
        Add(new(index, arrow, () => name) { Look = MenuCellLook.Plain, Press = () => PageRequested?.Invoke(target) });
    }

    /// A page key was pressed.
    public event Action<MenuPage>? PageRequested;

    /// One the window does; greyed when it can't.
    private void AddHost(int index, string bottom, string top, MenuCellLook look, Action? press) =>
        Add(new(index, top, () => bottom) { Look = look, Press = press, Status = press is null ? Never : null });

    private Action? DeepSettings(string name, params int[] p1s) =>
        _host.ShowDeepSettings is { } show ? () => show($"{name} SETTING", p1s) : null;

    // Labels, same text as MenuPageView's.

    private static string OnOff(bool? on) => on switch { true => "ON", false => "OFF", null => "—" };

    private static string IntLabel(int? value) => value?.ToString() ?? "—";

    /// PROC LEVEL/NB/DNR/MONI LEVEL read 0 as "OFF".
    private static string OffOrNumber(int? value) => value switch { null => "—", 0 => "OFF", _ => value.Value.ToString() };

    private static string DisplayLevelLabel(double? db) =>
        db is { } v ? v.ToString("+0.0;-0.0;+0.0", System.Globalization.CultureInfo.InvariantCulture) + " dB" : "—";

    public static string RfPowerLabel(double? level) => level is { } l ? $"{Math.Round(l * 100):0}W" : "—";

    private static string RepeaterShiftLabel(int? mode) => mode switch
    {
        0 => "SIMPLEX",
        1 => "+",
        2 => "-",
        3 => "ARS",
        _ => "—",
    };

    private static string FmChannelStepLabel(int? step) => step switch
    {
        0 => "5 kHz",
        1 => "6.25 kHz",
        2 => "10 kHz",
        3 => "12.5 kHz",
        4 => "20 kHz",
        5 => "25 kHz",
        _ => "—",
    };

    private static string SqlTypeLabel(int? mode) => mode switch
    {
        0 => "OFF",
        1 => "ENC",
        2 => "TSQ",
        3 => "DCS",
        4 => "PR FREQ",
        5 => "REV TONE",
        _ => "—",
    };

    private static string ToneLabel(int? index) =>
        index is { } i && RigCtcssTone.Hertz(i) is { } hz
            ? hz.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " Hz"
            : "—";

    private static string PreampLabel(int? mode) => mode switch { 0 => "IPO", 1 => "AMP1", 2 => "AMP2", _ => "—" };

    private static string AgcLabel(int? mode) => mode switch
    {
        0 => "OFF",
        1 => "FAST",
        2 => "MID",
        3 => "SLOW",
        4 or 5 or 6 => "AUTO",
        _ => "—",
    };

    private static int AgcCollapsedMode(int? mode) => mode switch
    {
        5 or 6 => 4,
        >= 0 and <= 4 => mode.Value,
        _ => 0,
    };
}
