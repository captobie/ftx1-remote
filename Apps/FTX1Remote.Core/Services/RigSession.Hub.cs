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
        _held.Clear();
        _shownHubState = new();
        ClearSession();
        ShowHubState(state);
    }

    /// The caller stops it.
    public HubClient? DetachHub()
    {
        var hub = _hub;
        _hub = null;
        _held.Clear();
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
        Notify(RigChange.Link);
    }

    /// A state from the hub.
    public void ShowHubState(RigStateWire state)
    {
        _hubState = state;
        ApplyHubState();
    }

    /// Sends a command and shows what it sets at once. False if it couldn't be sent.
    private bool SendToHub(RigCommand command, params (string Property, object? Value)[] shown)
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
        Say("");
        if (shown.Length == 0)
        {
            return true;
        }
        var until = DateTime.UtcNow + HubConfirmLimit;
        foreach (var (property, value) in shown)
        {
            _held[property] = (value, until);
        }
        ApplyHubState();
        _ = GiveUpHeldAsync();
        return true;
    }

    /// A hub that refused may have nothing new to send.
    private async Task GiveUpHeldAsync()
    {
        await Task.Delay(HubConfirmLimit + TimeSpan.FromMilliseconds(20));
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

        // Ten states a second come in, mostly for the meters.
        var onlyMeters = !WireValues.Any(value => !IsMeter(value) && !Equals(value.GetValue(wire), value.GetValue(_shownHubState)));
        _shownHubState = wire;
        RigStateWireMapper.Apply(wire, State);
        _splitOn = wire.SplitEnabled;
        _txSideSub = wire.TxSide is { } side ? side == 1 : null;
        _singleReceive = wire.SingleReceive;
        Filter.SingleReceive = _singleReceive;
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
