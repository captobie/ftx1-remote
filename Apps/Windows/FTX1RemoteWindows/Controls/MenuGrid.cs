using System.Diagnostics;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Settings;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace FTX1RemoteWindows.Controls;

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

/// Port of the Mac's MENU grid (Sources/FTX1Core/UI/MenuPageView.swift):
/// 7×4 buttons mirroring the FTX-1's own MENU pages, each wired to the raw
/// CAT command the Mac already uses (CommandQueue.swift for the writes,
/// HubService.refreshSlowTier for the reads), sent straight to rigctld.
/// All three pages (SSB, CW, FM/C4FM) are ported. CW's PLAY/RECORD open
/// the Recordings window and record the rig's Main audio (RecordingsWindow,
/// AudioRecorder, both through MainWindow); FM's APRS S.LIST/M.LIST open
/// the decoded APRS lists (AprsListWindow, through MainWindow), and its
/// bottom row the Deep Settings screens (DeepSettingsDialog).
///
/// What the buttons send, and the reads behind their values, are in Core's
/// RigMenuControls.
///
/// Built in code rather than XAML: every cell is a label plus a CAT
/// mapping, and keeping the two side by side is easier to check against
/// MenuPageView than 28 XAML blocks with the wiring elsewhere.
///
/// Button kinds follow the Mac: on/off settings flip on a tap, small choice
/// sets (IPO/AMP, AGC, D-PEAK, ANT) cycle to the next value on a tap, and
/// wide numeric ranges open a flyout stepper (the Mac's popover Stepper),
/// which sends on every step. RF POWER's flyout is a slider that sends on
/// release, like the main window's power slider.
public sealed class MenuGrid : UserControl
{
    private const int PageColumns = 7;
    private const int Rows = 4;
    private const int TransmitColumns = 3;
    /// 7 on the MENU pages, 3 in the Integrated View's transmit settings.
    private readonly int _columns;
    /// The Integrated View's compact transmit settings (no page bar, smaller cells).
    private readonly bool _transmitSettings;
    /// The mode the rig transmits in, for TransmitSettings (C4FM flagged
    /// apart, since RigMode has none). Read each time the page is rebuilt.
    public Func<(RigMode? Mode, bool IsC4fm)>? TransmitMode { get; set; }

    /// Shared by every value line, so Settings → Appearance recolors them
    /// all by changing its Color (see ValueColor). Orange by default, like
    /// the rig's own MENU display.
    private readonly SolidColorBrush _valueBrush = new(AppSettings.ButtonValueColor.Color());
    private static readonly FontFamily ValueFont = new("Consolas");

    /// What the buttons send and where their values are read.
    public RigMenuControls Controls { get; }
    private readonly RigState _state;
    private readonly Grid _grid = new() { ColumnSpacing = 6, RowSpacing = 6 };
    /// Re-renders every cell's value line (and open flyouts) from _state.
    private readonly List<Action> _refreshers = [];

    private readonly SelectorBar _pageBar = new();
    /// The value lines' color (Settings → Appearance → Button Value Color).
    public Windows.UI.Color ValueColor
    {
        get => _valueBrush.Color;
        set => _valueBrush.Color = value;
    }

    /// HOME wants the Main VFO tuned here. MainWindow owns frequency sets,
    /// since each one also has to reset VFO swap tracking.
    public event Action<long>? FrequencyRequested;

    /// S.LIST/M.LIST: MainWindow owns the APRS store and the list windows.
    public event Action<AprsListKind>? AprsListRequested;

    /// CW page PLAY / RECORD: MainWindow owns the recorder and the
    /// Recordings window.
    public event Action? RecordingsRequested;
    public event Action? RecordToggleRequested;

    /// Set by MainWindow: RECORD's ON/OFF, and whether there's audio to
    /// record (RECORD is disabled without it — the audio switch is off, or
    /// the source couldn't start).
    private bool _isRecording;
    private bool _canRecord;
    public void SetRecordingState(bool isRecording, bool canRecord)
    {
        _isRecording = isRecording;
        _canRecord = canRecord;
        RefreshLabels();
    }

    public MenuGrid(RigMenuControls controls) : this(controls, transmitSettings: false)
    {
    }

    /// The Integrated View's Transmit settings: the transmit-side items for
    /// the transmitting mode (TransmitMode), three to a row, smaller. Call
    /// RefreshTransmitMode when the mode may have changed.
    public static MenuGrid TransmitSettings(RigMenuControls controls, Func<(RigMode? Mode, bool IsC4fm)> transmitMode) =>
        new(controls, transmitSettings: true, transmitMode);

    private MenuGrid(RigMenuControls controls, bool transmitSettings, Func<(RigMode? Mode, bool IsC4fm)>? transmitMode = null)
    {
        Controls = controls;
        _state = controls.State;
        controls.Changed += RefreshLabels;
        controls.ClientChanged += OnClientChanged;
        IsEnabled = controls.Client is not null;
        _transmitSettings = transmitSettings;
        _columns = transmitSettings ? TransmitColumns : PageColumns;
        TransmitMode = transmitMode;
        if (transmitSettings)
        {
            Controls.Page = MenuPage.Transmit;
            _grid.ColumnSpacing = 4;
            _grid.RowSpacing = 4;
        }
        for (var c = 0; c < _columns; c++)
        {
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        for (var r = 0; r < (transmitSettings ? 5 : Rows); r++)
        {
            _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        if (transmitSettings)
        {
            Content = _grid;
            BuildPage();
            return;
        }
        // The Mac's segmented page picker.
        foreach (var (page, name) in new[] { (MenuPage.Ssb, "SSB"), (MenuPage.Cw, "CW"), (MenuPage.Fm, "FM/C4FM") })
        {
            _pageBar.Items.Add(new SelectorBarItem { Text = name, Tag = page });
        }
        _pageBar.SelectedItem = _pageBar.Items[0];
        _pageBar.SelectionChanged += (_, _) =>
        {
            if (_pageBar.SelectedItem is { Tag: MenuPage page })
            {
                ShowPage(page);
            }
        };
        Content = new StackPanel { Spacing = 8, Children = { _pageBar, _grid } };
        BuildPage();
    }

    /// Rebuilds the cells for <paramref name="page"/> and reads its
    /// settings now rather than waiting for the next slow tier. Reached
    /// from both the page bar and the ◀/▶ buttons, which keep each other
    /// in step.
    private void ShowPage(MenuPage page)
    {
        if (page == Controls.Page)
        {
            return;
        }
        Controls.Page = page;
        if (_pageBar.Items.FirstOrDefault(i => i.Tag is MenuPage p && p == page) is { } item
            && !ReferenceEquals(_pageBar.SelectedItem, item))
        {
            _pageBar.SelectedItem = item;
        }
        BuildPage();
        if (Controls.Client is { } client)
        {
            _ = Controls.RefreshFromRigAsync(client);
        }
    }

    private void BuildPage()
    {
        _grid.Children.Clear();
        _refreshers.Clear();
        switch (Controls.Page)
        {
            case MenuPage.Ssb:
                BuildSsbPage();
                break;
            case MenuPage.Cw:
                BuildCwPage();
                break;
            case MenuPage.Fm:
                BuildFmPage();
                break;
            case MenuPage.Transmit:
                Controls.TransmitMode = TransmitMode?.Invoke() ?? (null, false);
                BuildTransmitPage();
                break;
        }
        RefreshLabels();
    }

    /// TransmitSettings: rebuilds the cells when the transmitting mode
    /// changed (they differ by mode), else only the values.
    public void RefreshTransmitMode()
    {
        if (_transmitSettings && (TransmitMode?.Invoke() ?? (null, false)) != Controls.TransmitMode)
        {
            BuildPage();
        }
        else
        {
            RefreshLabels();
        }
    }

    /// The grid is disabled while there's no client.
    private void OnClientChanged()
    {
        IsEnabled = Controls.Client is not null;
        if (Controls.Client is null)
        {
            _deepSettings?.Hide();
        }
    }

    public void RefreshLabels()
    {
        foreach (var refresh in _refreshers)
        {
            refresh();
        }
        Refreshed?.Invoke();
    }

    /// The labels were redrawn from the state — a read or a command landed.
    public event Action? Refreshed;

    // SSB page (page 1/3). Item numbers are the rig's own, left to right,
    // top to bottom; see MenuPageView.menuButton(for:)'s doc comment for
    // how each one was worked out and hardware-confirmed on the Mac. Every
    // button acts through one of the public setters further down, which
    // the iPad's Desktop hub (Services/Hub/RigCommandDispatcher.cs) calls
    // too, so the two can't drift apart.

    private void BuildSsbPage()
    {
        // 1: the rig's page-select button. A no-op on the Mac too.
        AddCell(1, "PAGE 1/3", () => "SSB");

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

    private void BuildCwPage()
    {
        AddCell(1, "PAGE 2/3", () => "CW");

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
        AddWord(20, "PLAY", enabled: true).Click += (_, _) => RecordingsRequested?.Invoke();
        var record = AddCell(21, "RECORD", () => _isRecording ? "ON" : "OFF");
        record.Click += (_, _) => RecordToggleRequested?.Invoke();
        _refreshers.Add(() =>
        {
            // Stays clickable while recording, so it can always be stopped.
            record.IsEnabled = _isRecording || _canRecord;
            ToolTipService.SetToolTip(record, _isRecording
                ? Loc.S("menuGrid.stopRecordingAndSave")
                : _canRecord ? Loc.S("menuGrid.recordTheMainAudio") : Loc.S("menuGrid.turnOnAudioToRecord"));
        });

        AddNav(22, "◀", MenuPage.Ssb);
        AddNav(28, "▶", MenuPage.Fm);
    }

    // FM/C4FM page (page 3/3). Items 4, 5, 16 and 17 have no function on
    // this page on the rig and are left empty (the Mac's hiddenFMItems).

    private void BuildFmPage()
    {
        AddCell(1, "PAGE 3/3", () => "FM");

        // Opens a DTMF entry screen on the rig — no CAT path to it, and
        // sending DTMF transmits. A single word on the rig, like HOME.
        AddWord(2, "DTMF", enabled: false);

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
        AddPair(11, "APRS", "S.LIST").Click += (_, _) => AprsListRequested?.Invoke(AprsListKind.Stations);
        AddPair(12, "APRS", "M.LIST").Click += (_, _) => AprsListRequested?.Invoke(AprsListKind.Messages);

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
        var home = AddWord(21, "HOME", enabled: true);
        home.Click += (_, _) =>
        {
            if (HomeBand.Containing(_state.FrequencyHz) is { } band)
            {
                FrequencyRequested?.Invoke(AppSettings.HomeFrequencyHz(band));
            }
        };

        AddNav(22, "◀", MenuPage.Cw);

        // The rig's page-3 bottom row opens the SET-mode (Deep Settings)
        // screens. APRS spans Table 3's categories 6-8 (SETTING/BEACON/
        // FILTER), like the rig's button and the Mac's.
        AddDeepSettings(23, "RADIO", [1]);
        AddDeepSettings(24, "CW", [2]);
        AddDeepSettings(25, "OPERATION", [3]);
        AddDeepSettings(26, "DISPLAY", [4]);
        AddDeepSettings(27, "EXTENSION", [5]);
        AddDeepSettings(28, "APRS", [6, 7, 8]);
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
                var zin = AddCell(index, "ZIN", () => "PUSH");
                zin.Click += (_, _) => _ = Controls.TriggerZeroInAsync();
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
    private void BuildTransmitPage()
    {
        var (mode, isC4fm) = Controls.TransmitMode;
        var index = 1;
        foreach (var item in TransmitMenuItems.For(mode, isC4fm))
        {
            AddTransmitItem(item, index++);
        }
    }

    /// The Deep Settings screen that's open, so a disconnect can close it.
    private DeepSettingsDialog? _deepSettings;

    private void AddDeepSettings(int item, string name, int[] p1s)
    {
        var button = AddPair(item, name, "SETTING");
        button.Click += async (_, _) =>
        {
            if (Controls.Client is not { } client || _deepSettings is not null)
            {
                return;
            }
            _deepSettings = new DeepSettingsDialog(XamlRoot, ActualTheme, $"{name} SETTING", p1s, client);
            try
            {
                await _deepSettings.ShowAsync();
            }
            catch (Exception ex)
            {
                // Only one ContentDialog can be open per window.
                Controls.Report($"Deep Settings: {ex.Message}");
            }
            finally
            {
                _deepSettings = null;
            }
        };
    }

    // Transmit-capable buttons. Both check TransmitGate on click as well as
    // being disabled while it would block, same as PTT and the Mac's
    // HubService.send re-check.

    /// 8: MOX. Only the "on" direction is gated, so it stays clickable
    /// while MOX is on — it's one way to unkey.
    private void AddMox(int item)
    {
        var button = AddCell(item, "MOX", () => OnOff(_state.MoxEnabled));
        button.Click += (_, _) => _ = Controls.SetMoxAsync(!(_state.MoxEnabled ?? false));
        _refreshers.Add(() =>
        {
            var reason = _state.MoxEnabled == true ? null : Controls.GateReasonFor(TransmitAction.MoxOn);
            button.IsEnabled = reason is null;
            ToolTipService.SetToolTip(button, reason);
        });
    }

    /// 15: ANT TUNE.
    private void AddAntennaTune(int item)
    {
        var button = AddCell(item, "ANT TUNE", () => "PUSH");
        button.Click += (_, _) => _ = Controls.TriggerAntennaTuneAsync();
        _refreshers.Add(() =>
        {
            var reason = Controls.GateReasonFor(TransmitAction.TriggerAntennaTune);
            button.IsEnabled = reason is null;
            ToolTipService.SetToolTip(button, reason);
        });
    }

    /// 22: RF POWER (the "RFPOWER" level, 5-100%; the rig's floor is 5 W). A slider rather than a
    /// stepper, as on the Mac: sends once on release (or per key press),
    /// not per drag tick.
    private void AddRfPower(int item)
    {
        var button = AddCell(item, "RF POWER", () => RfPowerLabel(_state.PowerLevel));
        var valueText = new TextBlock { FontFamily = ValueFont, HorizontalAlignment = HorizontalAlignment.Center };
        var slider = new Slider { Minimum = RigState.MinimumPowerLevel * 100, Maximum = 100, Width = 200 };
        var dragging = false;
        var suppress = false;

        void SendLevel() => _ = Controls.SetPowerLevelAsync(slider.Value / 100.0);

        slider.ValueChanged += (_, e) =>
        {
            valueText.Text = RfPowerLabel(e.NewValue / 100.0);
            if (!suppress && !dragging)
            {
                SendLevel();
            }
        };
        // The Thumb marks its own pointer events handled, hence
        // handledEventsToo — same as MainWindow's PowerSlider.
        slider.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => dragging = true), true);
        void Done(object sender, PointerRoutedEventArgs e)
        {
            if (!dragging)
            {
                return;
            }
            dragging = false;
            if (_state.PowerLevel is { } rig && Math.Abs(rig * 100 - slider.Value) < 0.05)
            {
                return;
            }
            SendLevel();
        }
        slider.AddHandler(PointerReleasedEvent, new PointerEventHandler(Done), true);
        slider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(Done), true);

        // ◀/▶ fine-step by one whole watt (1%); the slider's ValueChanged
        // sends it, as for a key press, and quick clicks add up.
        Button StepButton(int step, string glyph, string tip)
        {
            var b = new Button
            {
                Content = new FontIcon { Glyph = glyph, FontSize = 10 },
                Padding = new Thickness(6, 4, 6, 4),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTipService.SetToolTip(b, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, tip);
            b.Click += (_, _) => slider.Value = Math.Clamp(Math.Round(slider.Value) + step, RigState.MinimumPowerLevel * 100, 100);
            return b;
        }
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Children =
            {
                StepButton(-1, "\uE76B", Loc.S("menuGrid.decreaseRfPowerBy")),
                slider,
                StepButton(1, "\uE76C", Loc.S("menuGrid.increaseRfPowerBy")),
            },
        };

        var flyout = new Flyout
        {
            Content = new StackPanel { Spacing = 4, Children = { valueText, row } },
        };
        flyout.Opening += (_, _) =>
        {
            suppress = true;
            slider.Value = (_state.PowerLevel ?? RigState.MinimumPowerLevel) * 100;
            suppress = false;
            valueText.Text = RfPowerLabel(slider.Value / 100.0);
        };
        button.Flyout = flyout;
    }

    // Cell builders.

    /// A button with the rig's two-line label: the function name on top
    /// and its current setting below in orange (the rig's own MENU colors).
    private Button AddCell(int item, string top, Func<string> bottom, bool colorize = true)
    {
        var topText = new TextBlock { Text = top, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
        var bottomText = new TextBlock { FontFamily = ValueFont, FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center };
        if (colorize)
        {
            bottomText.Foreground = _valueBrush;
        }
        var button = new Button
        {
            Content = new StackPanel { Spacing = 2, Children = { topText, bottomText } },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(4, 8, 4, 8),
        };
        Grid.SetRow(button, (item - 1) / _columns);
        Grid.SetColumn(button, (item - 1) % _columns);
        if (_transmitSettings)
        {
            // Compact, like the Mac's compactMenuItems.
            topText.FontSize = 10;
            bottomText.FontSize = 13;
            button.Padding = new Thickness(2, 4, 2, 4);
        }
        _grid.Children.Add(button);
        _refreshers.Add(() => bottomText.Text = bottom());
        return button;
    }

    private void AddToggle(int item, string top, Func<bool?> get, Action<bool> set)
    {
        var button = AddCell(item, top, () => OnOff(get()));
        button.Click += (_, _) => set(!(get() ?? false));
    }

    private void AddCycle(int item, string top, Func<string> label, Action next)
    {
        var button = AddCell(item, top, label);
        button.Click += (_, _) => next();
    }

    /// The Mac's popover Stepper: − value + in a flyout. Each step sends at
    /// once (holding a button repeats). <paramref name="current"/> falls
    /// back to the Mac's default while the setting hasn't been read yet.
    private void AddStepper(int item, string top, Func<string> label, Func<double> current,
        double min, double max, double step, Func<double, string> valueLabel, Action<double> set)
    {
        var button = AddCell(item, top, label);
        var valueText = new TextBlock
        {
            FontFamily = ValueFont,
            MinWidth = 90,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var minus = new RepeatButton { Content = "−", Width = 40, Delay = 400, Interval = 120 };
        var plus = new RepeatButton { Content = "+", Width = 40, Delay = 400, Interval = 120 };

        void Update()
        {
            var value = current();
            valueText.Text = valueLabel(value);
            minus.IsEnabled = value > min;
            plus.IsEnabled = value < max;
        }

        void Step(double delta)
        {
            // Rounded to the step grid so repeated 0.5 dB steps can't drift.
            var value = Math.Clamp(Math.Round((current() + delta) / step) * step, min, max);
            if (value != current())
            {
                set(value);
            }
            Update();
        }

        minus.Click += (_, _) => Step(-step);
        plus.Click += (_, _) => Step(step);

        var flyout = new Flyout
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { minus, valueText, plus } },
        };
        flyout.Opening += (_, _) => Update();
        button.Flyout = flyout;
        _refreshers.Add(Update);
    }

    /// Known rig label, but not wired (no CAT command, deprioritized, or not
    /// built on Windows yet — say which in <paramref name="tooltip"/>).
    private void AddDisabled(int item, string top, string? tooltip = null)
    {
        var button = AddCell(item, top, () => "—", colorize: false);
        button.IsEnabled = false;
        if (tooltip is not null)
        {
            ToolTipService.SetToolTip(button, tooltip);
        }
    }

    /// Page nav (22 = previous, 28 = next), labelled with the target page
    /// like the Mac's.
    private void AddNav(int item, string arrow, MenuPage target)
    {
        var name = target switch { MenuPage.Ssb => "SSB", MenuPage.Cw => "CW", _ => "FM" };
        var button = AddCell(item, arrow, () => name, colorize: false);
        button.Click += (_, _) => ShowPage(target);
    }

    /// Two caption-sized label words ("APRS" / "S.LIST"), not a name and a
    /// value — the Mac's equal-size buttons.
    private Button AddPair(int item, string top, string bottom)
    {
        var button = AddCell(item, top, () => bottom, colorize: false);
        if (button.Content is StackPanel { Children: [_, TextBlock bottomText] })
        {
            bottomText.FontFamily = FontFamily.XamlAutoFontFamily;
            bottomText.FontSize = 11;
        }
        return button;
    }

    /// A button whose rig label is one word (HOME, DTMF), centered at the
    /// value line's size in the normal text color — the Mac's
    /// singleWordButton. An empty top line keeps it the same height as the
    /// two-line buttons.
    private Button AddWord(int item, string word, bool enabled)
    {
        var button = AddCell(item, " ", () => word, colorize: false);
        button.IsEnabled = enabled;
        return button;
    }

    // Labels, same text as MenuPageView's.

    private static string OnOff(bool? on) => on switch { true => "ON", false => "OFF", null => "—" };

    private static string IntLabel(int? value) => value?.ToString() ?? "—";

    /// PROC LEVEL/NB/DNR/MONI LEVEL read 0 as "OFF".
    private static string OffOrNumber(int? value) => value switch { null => "—", 0 => "OFF", _ => value.Value.ToString() };

    private static string DisplayLevelLabel(double? db) =>
        db is { } v ? v.ToString("+0.0;-0.0;+0.0", System.Globalization.CultureInfo.InvariantCulture) + " dB" : "—";

    private static string RfPowerLabel(double? level) => level is { } l ? $"{Math.Round(l * 100):0}W" : "—";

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
