using System.Globalization;
using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services;

/// How the Integrated View's receive (SDR) and transmit (rig) frequencies move —
/// the Mac's IntegratedLinkMode.
public enum IntegratedLinkMode { Locked, Offset, Free }

/// The Integrated View's settings (the Mac's integrated.* keys).
public sealed class IntegratedData
{
    /// IntegratedLinkMode raw value: locked, offset, free.
    public string LinkMode { get; set; } = "locked";
    public int OffsetHz { get; set; } = 1_000;
    /// Which SDR receives (SdrReceiverChoice raw value: auto, kiwiSDR, rtlSDR).
    public string Receiver { get; set; } = "auto";
}

/// What the Integrated View does, without its window — the Mac's IntegratedView.swift:
/// the operator's own SDR receives and the rig transmits. The SDR's dial is the receive
/// frequency, the rig's transmitting VFO the transmit frequency.
///
/// Locked and Offset run the SDR model's own rig link (Follow + Tune rig, never saved:
/// LocalSdrModel.LockedRigLink, with RigOffsetHz for Offset); Free turns it off, and TX is
/// moved by itself. The receiver is the KiwiSDR or the RTL-SDR (SdrReceiverChoice); after
/// Connect a band change moves the session to the other one.
///
/// Belongs to the session's thread. The window calls OnRigState after every change there.
public sealed class IntegratedModel
{
    public const int MaxOffsetHz = 100_000;
    private static readonly TimeSpan TransmitInterval = TimeSpan.FromMilliseconds(100);
    /// Settled, so a memory scan hopping between bands doesn't reconnect at each hop.
    private static readonly TimeSpan SwitchDelay = TimeSpan.FromSeconds(1);

    private readonly RigSession _session;
    private readonly LocalSdrData _receivers;
    private readonly IntegratedData _settings;
    private readonly Action _save;
    /// The rig's MAIN frequency is above the KiwiSDR's range; null until read.
    private bool? _rigAboveKiwi;
    /// Connect was pressed, and not Disconnect since.
    private bool _wanted;
    /// The address last connected to, and the one a switch is under way to.
    private string _target = "";
    private string _scheduled = "";
    private OneShotTimer? _switch;
    private OneShotTimer? _throttle;
    private long? _queuedTransmit;
    private long _lastTransmit;
    private bool _closed;

    /// <paramref name="sdr"/> is made with lockedRigLink.
    public IntegratedModel(RigSession session, LocalSdrModel sdr, LocalSdrData receivers, IntegratedData settings, Action save)
    {
        (_session, Sdr, _receivers, _settings, _save) = (session, sdr, receivers, settings, save);
        _choice = SdrReceiverChoiceExtensions.FromRawValue(settings.Receiver);
        _linkMode = settings.LinkMode switch { "offset" => IntegratedLinkMode.Offset, "free" => IntegratedLinkMode.Free, _ => IntegratedLinkMode.Locked };
        OffsetHz = Math.Clamp(settings.OffsetHz, -MaxOffsetHz, MaxOffsetHz);
        Sdr.Changed += Notify;
        Sdr.TakenOver += OnTakenOver;
        ApplyLink();
        OnRigState();
    }

    public LocalSdrModel Sdr { get; }

    /// Anything here or in the SDR's model.
    public event Action? Changed;

    private void Notify() => Changed?.Invoke();

    /// The window closed: gives the SDR back.
    public void Close()
    {
        _closed = true;
        _switch?.Stop();
        _throttle?.Stop();
        _wanted = false;
        Sdr.Changed -= Notify;
        Sdr.TakenOver -= OnTakenOver;
        Sdr.Disconnect();
    }

    // Receiver

    private SdrReceiverChoice _choice;
    public SdrReceiverChoice Choice
    {
        get => _choice;
        set
        {
            if (value != _choice)
            {
                _choice = value;
                _settings.Receiver = value.RawValue();
                _save();
                ReceiverChanged();
            }
        }
    }

    public bool HasKiwi => _receivers.HasOwnKiwi;
    public bool HasRtl => _receivers.HasOwnRtl;

    /// The receiver to use now.
    public SdrReceiver Receiver => _choice.Receiver(
        _rigAboveKiwi is { } above ? (above ? SdrReceiverChoiceExtensions.KiwiTopHz + 1 : 1) : 0, HasKiwi, HasRtl,
        _target.Length == 0 ? null : LocalSdrModel.IsRtlHost(_target) ? SdrReceiver.RtlSdr : SdrReceiver.KiwiSdr)
        ?? SdrReceiver.KiwiSdr;

    public string ReceiverName => Receiver == SdrReceiver.RtlSdr ? "RTL-SDR" : "KiwiSDR";
    public string ReceiverHost => Receiver == SdrReceiver.RtlSdr ? _receivers.SavedRtlHostPort : _receivers.SavedHostPort;

    public bool IsLive => Sdr.IsConnected || Sdr.IsLoadingPassword;

    /// The SDR window connected, which ended this one's session.
    public bool WasTakenOver { get; private set; }

    public void Connect()
    {
        WasTakenOver = false;
        _wanted = true;
        Start(ReceiverHost);
    }

    public void Disconnect()
    {
        _wanted = false;
        Sdr.Disconnect();
    }

    private void OnTakenOver()
    {
        _wanted = false;
        WasTakenOver = true;
        Notify();
    }

    private void Start(string hostPort)
    {
        // Connect ignores a call while a password read is under way.
        if (Sdr.IsLoadingPassword)
        {
            Sdr.Disconnect();
        }
        _target = _scheduled = hostPort;
        Sdr.Connect(hostPort);
        // Linked, the new session follows the rig; Free, it starts there too.
        if (_linkMode == IntegratedLinkMode.Free && _session.IsConnected && _session.State.FrequencyHz is > 0 and var hz)
        {
            Sdr.SetFrequency((int)Math.Min(hz, int.MaxValue));
        }
    }

    /// Another choice, band or address.
    private void ReceiverChanged()
    {
        if (ReceiverHost != _scheduled)
        {
            _scheduled = ReceiverHost;
            _switch?.Stop();
            _switch = new OneShotTimer(SwitchDelay, Switch);
        }
        Notify();
    }

    private void Switch()
    {
        if (!_wanted || ReceiverHost == _target)
        {
            return;
        }
        // The SDR window connected meanwhile: it keeps the receiver.
        if (Sdr.AnotherSessionIsActive)
        {
            _wanted = false;
            return;
        }
        Start(ReceiverHost);
    }

    /// The settings changed: a session to an address that is no longer there ends.
    public void OnSettingsChanged()
    {
        if (IsLive && !(HasKiwi && _target == _receivers.SavedHostPort) && !(HasRtl && _target == _receivers.SavedRtlHostPort))
        {
            Disconnect();
        }
        ReceiverChanged();
    }

    // Link

    private IntegratedLinkMode _linkMode;
    public IntegratedLinkMode LinkMode
    {
        get => _linkMode;
        set
        {
            if (value != _linkMode)
            {
                _linkMode = value;
                _settings.LinkMode = value.ToString().ToLowerInvariant();
                _save();
                ApplyLink();
                Notify();
            }
        }
    }

    /// The link is turned off first and Follow back on before Tune rig, so TX stays where
    /// it is and RX moves to it (− the offset).
    private void ApplyLink()
    {
        Sdr.TuneRig = false;
        Sdr.FollowRig = false;
        Sdr.SetRigOffset(_linkMode == IntegratedLinkMode.Offset ? OffsetHz : 0);
        if (_linkMode != IntegratedLinkMode.Free)
        {
            Sdr.FollowRig = true;
            Sdr.TuneRig = true;
        }
    }

    public int OffsetHz { get; private set; }

    /// Signed kHz, always with a point: frequencies don't follow the language.
    public string OffsetText => (OffsetHz < 0 ? "-" : "+") + SdrTexts.KHz(Math.Abs(OffsetHz));

    public void SetOffset(int hz)
    {
        hz = Math.Clamp(hz, -MaxOffsetHz, MaxOffsetHz);
        if (hz == OffsetHz)
        {
            return;
        }
        OffsetHz = hz;
        _settings.OffsetHz = hz;
        _save();
        if (_linkMode == IntegratedLinkMode.Offset)
        {
            Sdr.SetRigOffset(hz);
        }
        Notify();
    }

    /// What was typed in the offset's field, in kHz; anything else changes nothing.
    public void SetOffset(string? kHz)
    {
        if (double.TryParse((kHz ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var typed) && Math.Abs(typed) < 1_000_000)
        {
            SetOffset((int)Math.Round(typed * 1000, MidpointRounding.AwayFromZero));
        }
    }

    /// What the TX marker moved by hand does; null = it can't be moved.
    public Action<long>? TransmitMoved => _linkMode switch
    {
        IntegratedLinkMode.Offset => hz => SetOffset((int)Math.Clamp(hz - Sdr.FrequencyHz, -MaxOffsetHz, MaxOffsetHz)),
        IntegratedLinkMode.Free => MoveTransmit,
        _ => null,
    };

    /// Split, or TX:SUB: the link, which moves MAIN, doesn't move TX.
    public bool TransmitsElsewhere => _session.SplitOn == true || _session.TxSideSub == true;
    private bool TransmitsOnSub => _session.SplitOn != true && _session.TxSideSub == true;

    /// Where the rig transmits; null while that isn't known.
    public long? TransmitHz => _session.IsConnected && _session.Transmitter.FrequencyHz is > 0 and var hz ? hz : null;
    public bool IsKeyed => _session.IsConnected && (_session.PttHeld || _session.State.Ptt);

    /// Why TX can't be moved now (Free), null if it can.
    public string? TransmitRefusal()
    {
        var state = _session.State;
        return !_session.IsConnected ? Loc.S("integrated.txRefused.disconnected")
            : IsKeyed ? Loc.S("integrated.txRefused.transmitting")
            : (TransmitsOnSub ? state.SubVfoMemoryRaw : _session.SplitOn == true ? null : state.VfoMemoryRaw) == 11 ? Loc.S("integrated.txRefused.memory")
            : null;
    }

    public void TransmitOnReceive() => MoveTransmit(Sdr.FrequencyHz);

    /// Free: the transmitting VFO to there, at most every 100 ms; the last always goes out.
    public void MoveTransmit(long hz)
    {
        if (hz <= 0)
        {
            return;
        }
        _queuedTransmit = hz;
        if (_throttle is null)
        {
            var since = TimeSpan.FromMilliseconds(Environment.TickCount64 - _lastTransmit);
            if (since >= TransmitInterval)
            {
                SendTransmit();
                return;
            }
            _throttle = new OneShotTimer(TransmitInterval - since, () =>
            {
                _throttle = null;
                SendTransmit();
            });
        }
    }

    private void SendTransmit()
    {
        if (_queuedTransmit is not { } hz)
        {
            return;
        }
        _queuedTransmit = null;
        if (_linkMode != IntegratedLinkMode.Free || TransmitRefusal() is not null)
        {
            Notify();
            return;
        }
        _lastTransmit = Environment.TickCount64;
        _ = TransmitsElsewhere ? _session.SetSubFrequencyAsync(hz) : _session.SetMainFrequencyAsync(hz);
    }

    /// Linked, but TX doesn't follow.
    public string? LinkProblem => _linkMode == IntegratedLinkMode.Free ? null
        : Sdr.RigLinkNote ?? (TransmitsElsewhere ? Loc.S("integrated.link.mainOnly") : null);

    /// The rig's mode. Linked, the SDR follows; Free, it is told too.
    public void SelectMode(RigMode mode)
    {
        _ = _session.SetMainModeAsync(mode);
        if (_linkMode == IntegratedLinkMode.Free && KiwiSdrModeExtensions.FromRigMode(mode) is { } sdrMode)
        {
            Sdr.SelectMode(sdrMode);
        }
    }

    /// The session changed.
    public void OnRigState()
    {
        if (_closed || !_session.IsConnected)
        {
            return;
        }
        // MAIN's filter is the one shown here, whichever the main window picks.
        if (_session.State.FilterSide != FilterSide.Main)
        {
            _session.Filter.SelectSide(FilterSide.Main);
        }
        if (_session.State.FrequencyHz is > 0 and var hz && hz > SdrReceiverChoiceExtensions.KiwiTopHz != _rigAboveKiwi)
        {
            _rigAboveKiwi = hz > SdrReceiverChoiceExtensions.KiwiTopHz;
            ReceiverChanged();
        }
    }
}
