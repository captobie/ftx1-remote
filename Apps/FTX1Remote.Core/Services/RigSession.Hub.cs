using System.Reflection;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1RemoteWindows.Services;

/// The session's other kind of link: a hub (ftx1-hub, the Windows app or a Mac) that has
/// the radio, in place of a rigctld. Nothing is polled. The hub's state fills
/// <see cref="State"/>, and the commands go to the hub, which applies its own rules
/// to them: the scan stop, the restored VFO, the swapped audio.
public sealed partial class RigSession
{
    /// How long a value set here is shown against a hub that says otherwise.
    private static readonly TimeSpan HubConfirmLimit = TimeSpan.FromSeconds(1);
    /// Steps of tuning go out no faster: the hub takes every one to the radio.
    private static readonly TimeSpan HubTuningPause = TimeSpan.FromMilliseconds(100);

    private HubClient? _hub;
    /// As it came, and with what is held.
    private RigStateWire _hubState = new(), _shownHubState = new();
    /// Values set here that the hub hasn't confirmed, by RigStateWire's property. Without
    /// this a state from just before would make a control jump back.
    private readonly Dictionary<string, (object? Value, DateTime Until)> _held = [];

    /// This program has keyed the rig through the hub and not unkeyed it. The hub unkeys
    /// by itself when the connection closes. Also read by the microphone's thread.
    private volatile bool _hubKeyed;
    /// The hub has shown the MOX this program switched on.
    private bool _hubMoxSeen;
    /// How long a key may take to show in the hub's state.
    private static readonly TimeSpan HubKeyLimit = TimeSpan.FromSeconds(2);

    /// The hub's memory list and APRS history; null without a hub, or until it sends them.
    public MemoryListSnapshotWire? HubMemoryList { get; private set; }
    public AprsListPushWire? HubAprsList { get; private set; }
    /// Either has changed, or gone.
    public event Action? HubListsChanged;

    /// The APRS lines of the VFO boxes, as the hub shows them.
    public HubAprsTags HubAprsTags => new(_shownHubState.AprsActive, _shownHubState.AprsLastCallsign,
        _shownHubState.AprsSubActive, _shownHubState.AprsSubLastCallsign);

    /// Null unless the link is a hub.
    public HubClient? Hub => _hub;

    /// Which channel plays as MAIN is the hub's business then. Null: it doesn't say.
    public bool? AudioSwapped => _hub is null ? _swapTracker.Swapped : _shownHubState.AudioChannelsSwapped;

    /// The manual override.
    public void ToggleAudioSwap()
    {
        if (_hub is null)
        {
            _swapTracker.Toggle();
        }
        else if (AudioSwapped is { } swapped)
        {
            SendToHub(new SetAudioChannelsSwapped(!swapped), (nameof(RigStateWire.AudioChannelsSwapped), !swapped));
        }
    }

    /// As <see cref="Attach"/>, with the first state the hub sent.
    public void AttachHub(HubClient hub, RigStateWire state)
    {
        _linkLost = _rigSilent = false;
        Menu.ClearState();
        Filter.ClearState();
        _hub = hub;
        Menu.HubSend = Filter.HubSend = SendSettingToHub;
        _held.Clear();
        _shownHubState = new();
        _hubKeyed = _hubMoxSeen = false;
        ClearSession();
        ShowHubState(state);
        HubListsChanged?.Invoke();   // they may have come first
    }

    /// The caller stops it.
    public HubClient? DetachHub()
    {
        var hub = _hub;
        _hub = null;
        _hubKeyed = PttHeld = false;
        Menu.MoxWentOff();
        Menu.HubSend = Filter.HubSend = null;
        _held.Clear();
        _shownHubState = new();
        _rigSilent = false;
        HubMemoryList = null;
        HubAprsList = null;
        HubListsChanged?.Invoke();
        Menu.ClearState();
        Filter.ClearState();
        State.Ptt = false;   // another client's transmission is no longer seen
        ClearSession();
        return hub;
    }

    /// The connection to the hub dropped, or is back (with the first state after it).
    public void HubLinkChanged(bool lost)
    {
        if (_hub is null || lost == _linkLost)
        {
            return;
        }
        _linkLost = lost;
        _held.Clear();
        AppLog.Write(lost ? "connection: lost, reconnecting" : "connection: restored");
        if (lost)
        {
            // The hub has unkeyed by itself, or is about to. Nothing goes on by itself
            // once it is back.
            _hubKeyed = PttHeld = false;
            State.Ptt = false;
            StopSenders?.Invoke(TransmitStop.Disconnecting, Loc.S("connection.connectionLost"));
            if (IsTuning)
            {
                _ = StopTuneAsync(Loc.S("connection.connectionLost"));
            }
            _shownHubState = _shownHubState.Copy();
            _shownHubState.Ptt = false;
        }
        Notify(RigChange.Link);
        if (!lost && Menu.MoxIsOurs)
        {
            // A hub with other clients, or a Mac, left it on.
            AppLog.Write("mox: the link is back — switching MOX off");
            EndHubMox();
        }
        TransmitChanged();
    }

    // Transmitting through the hub, which has the last word with its own gate

    private bool KeyThroughHub()
    {
        if (!SendKeying(new SetPtt(true), HubKeyLimit, (nameof(RigStateWire.Ptt), true)))
        {
            return false;
        }
        _hubKeyed = true;   // from here on the audio goes out, behind the command
        TransmitChanged();
        return true;
    }

    /// Only what this program keyed.
    private void UnkeyThroughHub()
    {
        if (!_hubKeyed)
        {
            return;
        }
        _hubKeyed = false;
        SendKeying(new SetPtt(false), HubConfirmLimit, (nameof(RigStateWire.Ptt), false));
        TransmitChanged();
    }

    private void EndHubMox()
    {
        // Without a connection it stays ours, for when the hub is back.
        if (Menu.MoxIsOurs && SendKeying(new SetMox(false), HubConfirmLimit, (nameof(RigStateWire.MoxEnabled), false)))
        {
            Menu.MoxWentOff();
            _hubMoxSeen = false;
        }
    }

    /// Switches the hub's Enable Transmit, for everyone on it.
    public void SetHubTransmitEnabled(bool on) =>
        SendToHub(new SetTransmitEnabled(on), (nameof(RigStateWire.TransmitEnabled), on));

    /// Transmit audio through the hub, one per transmission. It takes frames only while
    /// this program has the rig keyed; the hub unkeys when they stop for 1.5 s.
    public ITxAudioLink OpenHubAudio() => new HubAudioLink(this, _linkLost ? null : _hub);

    private sealed class HubAudioLink(RigSession session, HubClient? hub) : ITxAudioLink
    {
        private volatile bool _finished;

        public Task<string?> Connected => Task.FromResult(hub is null ? Loc.S("connection.connectionLost") : null);
        public string? Failure => hub is null || session._hub != hub || session._linkLost ? Loc.S("connection.connectionLost") : null;
        public void Finish() => _finished = true;

        public void Send(byte[] pcm)
        {
            if (!_finished && session._hubKeyed && pcm.Length > 0)
            {
                hub?.SendAudio(pcm);
            }
        }
    }

    /// The radio's CW keyer, its own or the hub's; null while it can't be reached.
    public IRigCwKeyer? CwKeyer => _hub is null ? Client : _linkLost ? null : _hubKeyer?.Hub == _hub ? _hubKeyer : _hubKeyer = new HubCwKeyer(this, _hub);

    private HubCwKeyer? _hubKeyer;

    /// A hub's keyer. A Mac lets one client at a time have it; the other hubs always
    /// say yes.
    private sealed class HubCwKeyer(RigSession session, HubClient hub) : IRigCwKeyer
    {
        private bool _ours;

        public HubClient Hub => hub;

        public Task EnsureTextMemoryAsync(int slot) => hub.AskKeyerAsync(new CwKeyerRequestWire { Slot = slot });

        public async Task<string> WriteKeyerMemoryAsync(int slot, string text, CancellationToken cancellationToken) =>
            (await hub.AskKeyerAsync(new CwKeyerRequestWire { Slot = slot, Text = text })).Stored ?? "";

        public async Task<string?> AcquireAsync()
        {
            var reply = await hub.AskKeyerAsync(new CwKeyerRequestWire { Action = CwKeyerRequestWire.AcquireAction });
            _ours = reply is { Busy: null, BusyCode: null };
            return _ours ? null : HubClient.KeyerHolder(reply);
        }

        public void Release()
        {
            if (_ours)
            {
                _ours = false;
                hub.ReleaseKeyer();
            }
        }

        public Task PlayAsync(int slot)
        {
            if (slot == 0 && !_ours)
            {
                return Task.CompletedTask;   // it may be another's message
            }
            return session.SendKeying(new PlayCwTextMemory(slot), HubConfirmLimit) ? Task.CompletedTask
                : throw new InvalidOperationException(Loc.S("connection.connectionLost"));
        }
    }

    /// A state from the hub.
    public void ShowHubState(RigStateWire state)
    {
        _hubState = state;
        ApplyHubState();
    }

    public void ShowHubMemoryList(MemoryListSnapshotWire list)
    {
        HubMemoryList = list;
        HubListsChanged?.Invoke();
    }

    public void ShowHubAprsList(AprsListPushWire list)
    {
        HubAprsList = list;
        HubListsChanged?.Invoke();
    }

    /// The hub reads the channels again; the list comes as it does.
    public void RefreshHubMemoryList() => SendToHub(new RefreshMemoryList());

    /// The hub didn't carry a command out: what was shown for it goes back now, not when
    /// it runs out.
    public void ShowHubRefusal(CommandRefusedWire refusal)
    {
        if (_hub is null)
        {
            return;
        }
        AppLog.Write($"hub-client: the hub refused {refusal.Command}: {refusal.Reason}");
        if (_held.Count > 0)
        {
            _held.Clear();
            ApplyHubState();
        }
        var why = refusal.Code switch
        {
            CommandRefusedWire.NotConnected => Loc.S("hubClient.hubHasNoRadio"),
            CommandRefusedWire.TransmitLocked => Loc.S("hubClient.transmitLocked"),
            _ => Loc.F("hubClient.refused", refusal.Reason),
        };
        if (refusal.Command == SetMoxName)
        {
            Menu.MoxWentOff();
            ApplyHubState();
        }
        else if ((refusal.Command == SetPttName && _hubKeyed) || refusal.Command == PlayName)
        {
            // What counted on the rig being keyed ends now.
            StopSenders?.Invoke(TransmitStop.Locked, why);
            PttHeld = false;
            UnkeyThroughHub();
            if (IsTuning)
            {
                _ = StopTuneAsync(why);
            }
            TransmitChanged();
        }
        Say(why);
    }

    private static readonly string SetPttName = new SetPtt(true).Name, SetMoxName = new SetMox(true).Name, PlayName = new PlayCwTextMemory(1).Name;

    // Deep Settings, from whichever radio there is

    /// The item's raw value, or null if the radio doesn't answer with one. Throws when it
    /// can't be asked.
    public Task<string?> ReadMenuItemAsync(int p1, int p2, int p3) =>
        _hub is { } hub ? hub.ReadMenuItemAsync(p1, p2, p3)
        : Client is { } client ? client.GetMenuItemAsync(p1, p2, p3)
        : throw new InvalidOperationException(Loc.S("common.notConnected"));

    public Task WriteMenuItemAsync(int p1, int p2, int p3, string rawValue)
    {
        if (_hub is null)
        {
            return Client is { } client ? client.SetMenuItemAsync(p1, p2, p3, rawValue)
                : throw new InvalidOperationException(Loc.S("common.notConnected"));
        }
        // An empty text is a space, as the client itself writes it; a hub takes no empty one.
        return SendToHub(new SetMenuItem(p1, p2, p3, rawValue.Length == 0 ? " " : rawValue))
            ? Task.CompletedTask : throw new InvalidOperationException(Loc.S("common.notConnected"));
    }

    /// The MENU grid's and the filters' commands: what <paramref name="apply"/> changes in
    /// the state is shown until the hub confirms it.
    private void SendSettingToHub(RigCommand command, Action apply)
    {
        var before = RigStateWireMapper.From(State, NoExtras);
        apply();
        var after = RigStateWireMapper.From(State, NoExtras);
        var changed = WireValues.Select(value => (value.Name, Before: value.GetValue(before), After: value.GetValue(after)))
            .Where(value => !Equals(value.Before, value.After)).Select(value => (value.Name, value.After)).ToArray();
        if (!SendToHub(command, changed) || changed.Length == 0)
        {
            ApplyHubState();   // as it was
        }
        if (command is SetClarifierOffset or SetClarifierRx or SetClarifierTx)
        {
            TransmitChanged();
        }
    }

    private static readonly HubStateExtras NoExtras = new(TransmitEnabled: false);

    /// Sends a command and shows what it sets at once. False if it couldn't be sent.
    private bool SendToHub(RigCommand command, params (string Property, object? Value)[] shown)
    {
        if (!SendKeying(command, HubConfirmLimit, shown))
        {
            return false;
        }
        Say("");
        return true;
    }

    /// Without clearing the message line, which may just say why something stopped.
    private bool SendKeying(RigCommand command, TimeSpan heldFor, params (string Property, object? Value)[] shown)
    {
        if (_linkLost || _hub?.Send(command) != true)
        {
            AppLog.Write($"hub-client: {command} not sent: no connection");
            Say(Loc.S("connection.connectionLost"));
            return false;
        }
        AppLog.Write($"hub-client: {command}");
        _commandGeneration++;
        if (command is SetBand or SwapActiveVfo or SetSplit or SetVfoMemoryMode or SetSubVfoMemoryMode or SetMemoryChannel or SetSubMemoryChannel
            or StepMemoryChannel or StepSubMemoryChannel or RecallMemoryChannel)
        {
            _held.Clear();   // it brings a frequency or a channel of its own
        }
        if (shown.Length == 0)
        {
            return true;
        }
        var until = DateTime.UtcNow + heldFor;
        foreach (var (property, value) in shown)
        {
            _held[property] = (value, until);
        }
        ApplyHubState();
        _ = GiveUpHeldAsync(heldFor);
        return true;
    }

    /// A hub that refused may have nothing new to send.
    private async Task GiveUpHeldAsync(TimeSpan heldFor)
    {
        await Task.Delay(heldFor + TimeSpan.FromMilliseconds(20));
        if (_hub is not null && _held.Count > 0)
        {
            ApplyHubState();
        }
    }

    private void ApplyHubState()
    {
        var wire = _hubState;
        if (_held.Count > 0)
        {
            wire = wire.Copy();
            var now = DateTime.UtcNow;
            foreach (var (name, (value, until)) in _held.ToArray())
            {
                var property = typeof(RigStateWire).GetProperty(name)!;
                if (now >= until || Equals(property.GetValue(wire), value))
                {
                    _held.Remove(name);
                }
                else
                {
                    property.SetValue(wire, value);
                }
            }
        }

        // The other receiver's filter isn't known until the hub has read it.
        if (wire.FilterSide != _hubState.FilterSide)
        {
            wire.FilterWidthIndex = wire.IfShiftHz = wire.NotchHz = wire.ContourHz = wire.ApfHz = wire.NarrowWidthHz = null;
            wire.NotchEnabled = wire.ContourEnabled = wire.ApfEnabled = wire.NarrowEnabled = null;
        }

        // Ten states a second come in, mostly for the meters.
        var locked = _shownHubState.TransmitEnabled && !wire.TransmitEnabled;
        var onlyMeters = !WireValues.Any(value => !IsMeter(value) && !Equals(value.GetValue(wire), value.GetValue(_shownHubState)));
        _shownHubState = wire;
        RigStateWireMapper.Apply(wire, State);
        if (Menu.MoxIsOurs)
        {
            _hubMoxSeen |= wire.MoxEnabled == true;
            if (_hubMoxSeen && wire.MoxEnabled == false)
            {
                _hubMoxSeen = false;   // switched off elsewhere
                Menu.MoxWentOff();
            }
        }
        _splitOn = wire.SplitEnabled;
        _txSideSub = wire.TxSide is { } side ? side == 1 : null;
        _singleReceive = wire.SingleReceive;
        if (!onlyMeters)
        {
            Menu.StateShown();
            Filter.StateShown(_singleReceive);
        }
        var silent = wire.RadioAnswers == false;
        if (silent != _rigSilent)
        {
            _rigSilent = silent;
            AppLog.Write(silent ? "connection: the hub answers, its radio doesn't" : "connection: the hub's radio answers again");
            Notify(RigChange.RigSilent);
        }
        MeterReadings = new MeterReadings(State.PowerWatts, State.Swr, State.TxMeters);
        // 0: the hub hasn't read it.
        if (State.FrequencyHz > 0)
        {
            FrequencyWasRead(sub: false, _mainTuning.Sends);
        }
        if (State.SecondaryFrequencyHz > 0)
        {
            FrequencyWasRead(sub: true, _subTuning.Sends);
        }
        foreach (var change in onlyMeters ? HubMeterChanges : HubChanges)
        {
            Notify(change);
        }
        if (locked)
        {
            // Here or by anyone: the hub unkeys, and what sends here has to stop too.
            StopSenders?.Invoke(TransmitStop.Locked, Loc.S("transmitGate.transmitDisabled"));
            PttHeld = false;
            UnkeyThroughHub();
            EndHubMox();
            if (IsTuning)
            {
                _ = StopTuneAsync(Loc.S("tune.transmitOff"));
            }
            TransmitChanged();
        }
        else if (!onlyMeters)
        {
            EnforcePrivilegesWhileKeyed();
        }
    }

    /// In a poll's order.
    private static readonly RigChange[] HubChanges =
    [
        RigChange.Information, RigChange.MainFrequency, RigChange.SubFrequency, RigChange.Clarifier, RigChange.SingleReceive,
        RigChange.Split, RigChange.TxSide, RigChange.Memory, RigChange.Scan, RigChange.Modes, RigChange.Filter, RigChange.Power,
        RigChange.PowerMeter, RigChange.Meters, RigChange.AudioSwap, RigChange.PollDone, RigChange.Transmit,
    ];

    private static readonly RigChange[] HubMeterChanges = [RigChange.PowerMeter, RigChange.Meters, RigChange.PollDone];

    private static readonly PropertyInfo[] WireValues = typeof(RigStateWire).GetProperties();

    private static bool IsMeter(PropertyInfo value) => value.Name is nameof(RigStateWire.SmeterDb) or nameof(RigStateWire.SubSmeterDb)
        or nameof(RigStateWire.PowerWatts) or nameof(RigStateWire.Swr) or nameof(RigStateWire.TxMeters) or nameof(RigStateWire.LastUpdated);

    // The commands: what each of the session's methods does with a hub

    private void SetHubFrequency(bool sub, long hz)
    {
        if (sub)
        {
            SendToHub(new SetSecondaryFrequency(hz), (nameof(RigStateWire.SecondaryFrequencyHz), hz));
        }
        else
        {
            // It is read back with the RX clarifier's offset.
            SendToHub(new SetFrequency(hz), (nameof(RigStateWire.FrequencyHz), hz + ReceiveOffsetHz(sub)));
        }
    }

    private void SetHubMode(bool sub, string mode) => SendToHub(sub ? new SetSecondaryMode(mode) : new SetMode(mode),
        (sub ? nameof(RigStateWire.SecondaryMode) : nameof(RigStateWire.Mode), mode));

    private void SwapHubVfos()
    {
        var now = _shownHubState;
        if (now.SecondaryFrequencyHz is not { } sub)
        {
            SendToHub(new SwapActiveVfo());
            return;
        }
        List<(string, object?)> shown = [(nameof(RigStateWire.FrequencyHz), sub), (nameof(RigStateWire.SecondaryFrequencyHz), (long?)now.FrequencyHz)];
        // In split both are MAIN's.
        if (_splitOn != true && now.SecondaryMode is { } subMode)
        {
            shown.Add((nameof(RigStateWire.Mode), subMode));
            shown.Add((nameof(RigStateWire.SecondaryMode), now.Mode));
        }
        SendToHub(new SwapActiveVfo(), [.. shown]);
    }

    private void SetHubMemoryMode(bool sub, bool memory) => SendToHub(sub ? new SetSubVfoMemoryMode(memory) : new SetVfoMemoryMode(memory),
        (sub ? nameof(RigStateWire.SubVfoMemoryMode) : nameof(RigStateWire.VfoMemoryMode), VfoMemoryModeWire.FromRawP2(memory ? 11 : 0)));

    private void RecallHubChannel(bool sub, int channel)
    {
        // The old channel's name isn't the new one's.
        _hubState = _hubState.Copy();
        if (sub)
        {
            _hubState.SubMemoryChannelTag = null;
        }
        else
        {
            _hubState.MemoryChannelTag = null;
        }
        SendToHub(new RecallMemoryChannel(channel, sub),
            (sub ? nameof(RigStateWire.SubVfoMemoryMode) : nameof(RigStateWire.VfoMemoryMode), VfoMemoryModeWire.FromRawP2(11)),
            (sub ? nameof(RigStateWire.SubMemoryChannel) : nameof(RigStateWire.MemoryChannel), channel));
    }

    private void ScanThroughHub(MemoryScanDirection direction, bool sub) =>
        SendToHub(new SetMemoryScan(direction, sub ? FilterSide.Sub : FilterSide.Main),
            (nameof(RigStateWire.MemoryScan), direction == MemoryScanDirection.Off ? "stopped" : "scanning"),
            (nameof(RigStateWire.MemoryScanSide), sub ? 1 : 0));

    /// Only once the hub says that SPLIT is on is the second frequency the TX VFO's; a hub
    /// that refused must not retune SUB.
    private async Task QuickSplitThroughHubAsync(long hz)
    {
        if (!SendToHub(new SetSplit(true)))
        {
            return;
        }
        for (var waited = 0; waited < 5000; waited += 50)
        {
            if (_hub is null || _linkLost)
            {
                return;
            }
            if (_splitOn == true)
            {
                SetHubFrequency(sub: true, hz);
                return;
            }
            await Task.Delay(50);
        }
        AppLog.Write("split: the hub didn't switch it on");
    }
}
