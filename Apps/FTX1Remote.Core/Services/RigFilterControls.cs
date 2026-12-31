using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1RemoteWindows.Services;

/// The Filter rows' commands and reads, without their controls: the CAT side
/// of the Mac's HubService/CommandQueue for WIDTH, SHIFT, CONTOUR/APF, N/W,
/// NOTCH, the MAIN/SUB choice and MAIN's clarifier. The Windows FilterPanel
/// draws from it, and the Desktop hub's dispatcher calls it for the iPad. Not
/// thread-safe: use it from the thread (or SynchronizationContext) it
/// belongs to.
public sealed class RigFilterControls(RigState state)
{
    private RigctldClient? _client;

    public RigState State { get; } = state;

    /// Bumped around every command and on a side switch; a read that saw it
    /// change is dropped rather than overwriting newer values — the Mac's
    /// commandGeneration, as in RigMenuControls.
    private int _generation;
    private bool _refreshInFlight;
    private bool _refreshPending;

    /// "FR" single-receive display, from the slow tier; null until read
    /// (treated as dual, like the Mac).
    private bool? _singleReceive;

    /// The state changed here: a read or a command landed, or a command
    /// was refused (so a control moved by hand goes back).
    public event Action? Changed;
    public event Action? ClientChanged;

    /// A command failed, or was refused.
    public event Action<string>? StatusMessage;

    /// Whether this app is keying the rig right now (PTT and the transmit
    /// senders); with the rig's own PTT/MOX it locks the clarifier's offset
    /// and TX CLAR, which would move the transmit frequency after the gate
    /// checked it.
    public Func<bool>? IsTransmitting { get; set; }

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

    /// As RigMenuControls.HubSend.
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
    internal void StateShown(bool? singleReceive)
    {
        _singleReceive = singleReceive;   // the hub itself goes back to MAIN
        Changed?.Invoke();
    }

    /// From MainWindow's "FR" read. Going single-receive while SUB is
    /// selected falls back to MAIN.
    public bool? SingleReceive
    {
        get => _singleReceive;
        set
        {
            _singleReceive = value;
            if (value == true && State.FilterSide == FilterSide.Sub)
            {
                AppLog.Write("filter: single-receive display while SUB selected — falling back to MAIN");
                SelectSide(FilterSide.Main);
            }
            Changed?.Invoke();
        }
    }

    /// A new session starts from unread values; the selected side is kept.
    public void ClearState()
    {
        ClearFilterFields();
        State.MainClarifier = null;
        State.SubClarifier = null;
        State.SubMode = null;
        _singleReceive = null;
        Changed?.Invoke();
    }

    private void ClearFilterFields()
    {
        State.FilterWidthIndex = null;
        State.IfShiftHz = null;
        State.NotchEnabled = null;
        State.NotchHz = null;
        State.ContourEnabled = null;
        State.ContourHz = null;
        State.ApfEnabled = null;
        State.ApfHz = null;
        State.NarrowEnabled = null;
        State.NarrowWidthHz = null;
    }

    // Reads

    /// MAIN's clarifier ("IF"; MAIN only, Clarifier.Side), every fast
    /// poll — a TX CLAR change on the front panel moves the transmit
    /// frequency, so the gate and the VFO box's warning should see it at
    /// once. A read that straddled a clarifier command is dropped; a failed
    /// one keeps the last value.
    public async Task RefreshClarifiersAsync(RigctldClient client)
    {
        var generationAtStart = _generation;
        ClarifierState? main = null;
        try
        {
            main = await client.GetClarifierAsync(FilterSide.Main);
        }
        catch (Exception ex)
        {
            AppLog.Write($"poll: clarifier read failed: {ex.Message}");
        }
        if (generationAtStart != _generation || !ReferenceEquals(client, _client))
        {
            return;
        }
        State.MainClarifier = main ?? State.MainClarifier;
    }

    /// Reads the selected side's filter state — the slow poll tier, and the
    /// fast paths below. Same in-flight/pending shape as MenuGrid's: a
    /// request mid-read runs again when that one finishes.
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
                var generationAtStart = _generation;
                var side = State.FilterSide;
                var apply = await ReadFilterStateAsync(client, side);
                if (generationAtStart == _generation && side == State.FilterSide && ReferenceEquals(client, _client))
                {
                    apply();
                    Changed?.Invoke();
                }
            }
            while (_refreshPending && ReferenceEquals(client, _client));
        }
        finally
        {
            _refreshInFlight = false;
        }
    }

    /// Re-reads the selected side soon, rather than at the next slow tier:
    /// after a MAIN/SUB switch, or a VFO swap (whether a receiver's filter
    /// travels with the VFO or stays put, the read shows what's there now).
    public void RequestRefresh(TimeSpan delay)
    {
        if (_client is not { } client)
        {
            return;
        }
        _ = RefreshAfterDelayAsync(client, delay);
    }

    private async Task RefreshAfterDelayAsync(RigctldClient client, TimeSpan delay)
    {
        await Task.Delay(delay);
        if (ReferenceEquals(client, _client))
        {
            await RefreshFromRigAsync(client);
        }
    }

    /// One read of <paramref name="side"/>'s filter fields (HubService.
    /// readFilterState), each best-effort: a failed read keeps the last
    /// known value when applied. For SUB, "MD1" comes first — the NAR WIDTH
    /// preset is per mode, and the slow tier's Sub mode can be ~5 s old.
    private async Task<Action> ReadFilterStateAsync(RigctldClient client, FilterSide side)
    {
        var p1 = side.P1();
        char? subModeCode = null;
        var mode = State.FilterModeFor(side);
        if (side == FilterSide.Sub)
        {
            subModeCode = await ReadOrNull(() => client.GetModeCodeAsync(sub: true));
            if (subModeCode is { } code)
            {
                mode = code is 'H' or 'I' ? null : RigModeExtensions.FromCatModeCode(code) ?? State.SubMode;
            }
        }

        // "SH<p1>": the reply's P2 ("0") lands as the value's leading digit,
        // dropped for free by the int parse.
        var width = await ReadOrNull(() => client.GetRawIntAsync($"SH{p1}"));
        var shift = await ReadOrNull(() => client.GetIFShiftHzAsync((int)side));
        // 3- and 4-digit on/off fields, so ints (!= 0), never GetRawBoolAsync.
        var notchRaw = await ReadOrNull(() => client.GetRawIntAsync($"BP{p1}0"));
        var notchCode = await ReadOrNull(() => client.GetRawIntAsync($"BP{p1}1"));
        var contourRaw = await ReadOrNull(() => client.GetRawIntAsync($"CO{p1}0"));
        var contourHz = await ReadOrNull(() => client.GetRawIntAsync($"CO{p1}1"));
        var apfRaw = await ReadOrNull(() => client.GetRawIntAsync($"CO{p1}2"));
        var apfCode = await ReadOrNull(() => client.GetRawIntAsync($"CO{p1}3"));
        var narrow = await ReadOrNull(() => client.GetRawBoolAsync($"NA{p1}"));
        int? narrowWidth = null;
        if (NarrowWidthPreset.Item(mode) is { } item
            && await ReadStringOrNull(() => client.GetMenuItemAsync(item.P1, item.P2, item.P3)) is { } raw)
        {
            narrowWidth = NarrowWidthPreset.Hz(raw, mode);
        }
        // The CW pitch places the passband and the APF peak. The MENU grid
        // reads it too, but only while its CW page is showing.
        var pitchCode = mode == RigMode.Cw ? await ReadOrNull(() => client.GetRawIntAsync("KP")) : null;

        return () =>
        {
            if (subModeCode is { } code)
            {
                State.SubIsC4fm = code is 'H' or 'I';
                State.SubMode = RigModeExtensions.FromCatModeCode(code) ?? State.SubMode;
            }
            State.FilterWidthIndex = width ?? State.FilterWidthIndex;
            State.IfShiftHz = shift ?? State.IfShiftHz;
            State.NotchEnabled = notchRaw is { } n ? n != 0 : State.NotchEnabled;
            State.NotchHz = notchCode is { } nc ? IFNotch.HzForCode(nc) ?? State.NotchHz : State.NotchHz;
            State.ContourEnabled = contourRaw is { } c ? c != 0 : State.ContourEnabled;
            State.ContourHz = contourHz is { } ch and >= IFContour.ContourMinHz and <= IFContour.ContourMaxHz ? ch : State.ContourHz;
            State.ApfEnabled = apfRaw is { } a ? a != 0 : State.ApfEnabled;
            State.ApfHz = apfCode is { } ac ? IFContour.ApfHzForCode(ac) ?? State.ApfHz : State.ApfHz;
            State.NarrowEnabled = narrow ?? State.NarrowEnabled;
            // Cleared (not held over) in a mode without a preset, so AM/FM
            // never inherit an SSB value.
            State.NarrowWidthHz = NarrowWidthPreset.Item(mode) is null ? null : narrowWidth ?? State.NarrowWidthHz;
            State.CwPitchHz = pitchCode is { } p ? 300 + p * 10 : State.CwPitchHz;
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
            AppLog.Write($"filter: read failed: {ex.Message}");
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
            AppLog.Write($"filter: read failed: {ex.Message}");
            return null;
        }
    }

    // Commands

    /// Applies <paramref name="applyOptimistic"/> and sends <paramref
    /// name="command"/> to the selected side (its P1 digit is passed in).
    /// The side is read here, on the UI thread, so a MAIN/SUB switch just
    /// before can't be overtaken.
    private async Task SendAsync(string what, RigCommand hubCommand, Action applyOptimistic, Func<RigctldClient, string, Task> command)
    {
        if (_hubSend is { } toHub)
        {
            toHub(hubCommand, applyOptimistic);
            return;
        }
        if (_client is not { } client)
        {
            Changed?.Invoke();
            return;
        }
        var p1 = State.FilterSide.P1();
        _generation++;
        applyOptimistic();
        Changed?.Invoke();
        try
        {
            await command(client, p1);
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke(Loc.F("filterPanel.xFailedY", what, ex.Message));
        }
        _generation++;
    }

    // The selected side's filter settings. The controls above act through
    // these, and so does the iPad's Desktop hub (Services/Hub/
    // RigCommandDispatcher.cs), so the two can't drift apart. Frequencies
    // are snapped to the rig's grid here, as the Mac's CommandQueue does.

    /// 3 digits: P2 ("0") + the 2-digit index, e.g. "SH0017".
    public Task SetWidthAsync(int index) =>
        SendAsync("Filter width", new SetFilterWidth(index), () => State.FilterWidthIndex = index, (c, p1) => c.SetRawIntAsync($"SH{p1}", index, 3));

    public Task SetShiftAsync(int hz)
    {
        var snapped = IFShift.Snapped(hz);
        return SendAsync("IF shift", new SetIfShift(snapped), () => State.IfShiftHz = snapped, (c, p1) => c.SetIFShiftHzAsync(int.Parse(p1), snapped));
    }

    public Task SetNotchAsync(bool on) =>
        SendAsync("Notch", new SetNotch(on), () => State.NotchEnabled = on, (c, p1) => c.SetRawIntAsync($"BP{p1}0", on ? 1 : 0, 3));

    public Task SetNotchFrequencyAsync(int hz)
    {
        var snapped = IFNotch.SnappedHz(hz);
        return SendAsync("Notch", new SetNotchFrequency(snapped), () => State.NotchHz = snapped, (c, p1) => c.SetRawIntAsync($"BP{p1}1", IFNotch.Code(snapped), 3));
    }

    public Task SetContourAsync(bool on) =>
        SendAsync("Contour", new SetContour(on), () => State.ContourEnabled = on, (c, p1) => c.SetRawIntAsync($"CO{p1}0", on ? 1 : 0, 4));

    public Task SetContourFrequencyAsync(int hz)
    {
        var snapped = IFContour.SnappedContourHz(hz);
        return SendAsync("Contour", new SetContourFrequency(snapped), () => State.ContourHz = snapped, (c, p1) => c.SetRawIntAsync($"CO{p1}1", snapped, 4));
    }

    public Task SetApfAsync(bool on) =>
        SendAsync("APF", new SetApf(on), () => State.ApfEnabled = on, (c, p1) => c.SetRawIntAsync($"CO{p1}2", on ? 1 : 0, 4));

    public Task SetApfOffsetAsync(int hz)
    {
        var snapped = IFContour.SnappedApfHz(hz);
        return SendAsync("APF", new SetApfOffset(snapped), () => State.ApfHz = snapped, (c, p1) => c.SetRawIntAsync($"CO{p1}3", IFContour.ApfCode(snapped), 4));
    }

    /// A slider released on notch/contour/APF: the frequency, then "on" if
    /// it was off, so it appears where it was dropped. Dropped if a mode
    /// change switched CONTOUR ↔ APF mid-drag, so a contour frequency is
    /// never sent as an APF offset.
    public async Task CommitToggleSliderAsync(IFContour.Face? face, Func<Task> setValue, Func<bool?> isOn, Func<Task> turnOn)
    {
        if (face is { } f && IFContour.FaceFor(State.FilterMode) != f)
        {
            Changed?.Invoke();
            return;
        }
        await setValue();
        if (isOn() != true)
        {
            await turnOn();
        }
    }

    /// NARROW moves the passband to the mode's narrow preset, so re-read
    /// the width right behind the write instead of waiting for the slow
    /// tier (HubService.refreshWidthAfterNarrow).
    public async Task SetNarrowAsync(bool on)
    {
        await SendAsync("Narrow", new SetNarrow(on), () => State.NarrowEnabled = on, (c, p1) => c.SetRawBoolAsync($"NA{p1}", on));
        if (_client is not { } client)
        {
            return;
        }
        var side = State.FilterSide;
        var mode = State.FilterMode;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await Task.Delay(300);
            if (await ReadOrNull(() => client.GetRawIntAsync($"SH{side.P1()}")) is not { } width)
            {
                continue;
            }
            // In SSB/CW/RTTY/DATA "SH" doesn't move with NARROW — the
            // narrowed bandwidth is the mode's NAR WIDTH preset.
            int? presetHz = null;
            if (NarrowWidthPreset.Item(mode) is { } item
                && await ReadStringOrNull(() => client.GetMenuItemAsync(item.P1, item.P2, item.P3)) is { } raw)
            {
                presetHz = NarrowWidthPreset.Hz(raw, mode);
            }
            if (State.FilterSide != side || !ReferenceEquals(client, _client))
            {
                return;
            }
            _generation++;
            State.FilterWidthIndex = width;
            if (presetHz is { } hz)
            {
                State.NarrowWidthHz = hz;
            }
            Changed?.Invoke();
            return;
        }
    }

    /// MAIN/SUB. False (and nothing changes) for SUB in single-receive
    /// display, where the SUB receiver isn't shown.
    public bool SelectSide(FilterSide side)
    {
        if (side == FilterSide.Sub && _singleReceive == true)
        {
            Changed?.Invoke();
            return false;
        }
        if (side != State.FilterSide && _hubSend is { } toHub)
        {
            toHub(new SetFilterSide(side), () => State.FilterSide = side);
        }
        else if (side != State.FilterSide)
        {
            AppLog.Write($"filter: {side.DisplayName()} selected");
            _generation++;
            State.FilterSide = side;
            ClearFilterFields();
            RequestRefresh(TimeSpan.FromMilliseconds(200));
        }
        Changed?.Invoke();
        return true;
    }

    // The clarifier — per side, given explicitly (the hub's commands name
    // theirs); this row passes the selected filter side.

    public bool ClarifierLocked => IsTransmitting?.Invoke() == true || State.Ptt || State.MoxEnabled == true;

    public Task SetClarifierOffsetAsync(FilterSide side, int hz)
    {
        if (ClarifierLocked)
        {
            StatusMessage?.Invoke(Loc.S("filterPanel.clarifierLocked"));
            return Task.CompletedTask;
        }
        var value = Clarifier.Clamped(hz);
        return SendClarifierAsync(
            new SetClarifierOffset(side, value),
            () => State.SetClarifier(side, (State.ClarifierFor(side) ?? new ClarifierState(0, false, false)) with { OffsetHz = value }),
            c => c.SetClarifierOffsetAsync(side, value));
    }

    public Task SetClarifierRxAsync(FilterSide side, bool on) =>
        SendClarifierAsync(
            new SetClarifierRx(side, on),
            () => { if (State.ClarifierFor(side) is { } c) State.SetClarifier(side, c with { RxOn = on }); },
            c => c.SetClarifierEnableAsync(side, rx: on));

    public Task SetClarifierTxAsync(FilterSide side, bool on)
    {
        if (ClarifierLocked)
        {
            StatusMessage?.Invoke(Loc.S("filterPanel.clarifierLocked"));
            return Task.CompletedTask;
        }
        return SendClarifierAsync(
            new SetClarifierTx(side, on),
            () => { if (State.ClarifierFor(side) is { } c) State.SetClarifier(side, c with { TxOn = on }); },
            c => c.SetClarifierEnableAsync(side, tx: on));
    }

    private async Task SendClarifierAsync(RigCommand hubCommand, Action applyOptimistic, Func<RigctldClient, Task> command)
    {
        if (_hubSend is { } toHub)
        {
            toHub(hubCommand, applyOptimistic);
            return;
        }
        if (_client is not { } client)
        {
            Changed?.Invoke();
            return;
        }
        _generation++;
        applyOptimistic();
        Changed?.Invoke();
        ClarifierChanged?.Invoke();
        try
        {
            await command(client);
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke(Loc.F("filterPanel.xFailedY", Loc.S("filterPanel.clarifier"), ex.Message));
        }
        _generation++;
    }

    /// A clarifier command was applied here (optimistically): MainWindow
    /// re-checks the transmit controls and the VFO boxes' warning.
    public event Action? ClarifierChanged;
}
