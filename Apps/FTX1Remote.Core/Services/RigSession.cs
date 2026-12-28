using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services;

/// What a <see cref="RigSession"/> needs from the program around it. Read each
/// time it's used, so a changed setting applies at once.
public sealed class RigSessionOptions
{
    public Func<int> PollIntervalMs { get; set; } = () => 500;
    /// The slow tier runs on every Nth poll.
    public Func<int> SlowPollEvery { get; set; } = () => 10;
    /// Whether the slow tier also reads BK-IN, keyer speed and pitch when the
    /// MENU grid's CW page isn't the one being read.
    public Func<bool> KeyerReadsWanted { get; set; } = () => false;
    /// RF POWER was just sent or is being dragged: the poll's reading may be
    /// the old level, so it's dropped.
    public Func<bool> HoldsPower { get; set; } = () => false;
}

/// What changed, so a window can redraw just that. Raised in the order the
/// values are read: a poll over Tailscale takes long enough to see.
public enum RigChange
{
    /// A client was attached or detached, everything unread.
    Session,
    /// The rigctld link dropped or is back (<see cref="RigSession.LinkLost"/>).
    Link,
    MainFrequency,
    SubFrequency,
    /// Either side's mode, C4FM included.
    Modes,
    /// V/M, memory channel or tag, either side.
    Memory,
    /// The memory scan's state or side.
    Scan,
    /// "ST": also changes what the left VFO box shows.
    Split,
    /// "FR", single-receive display.
    SingleReceive,
    TxSide,
    /// "RI0": Hi-SWR, tuning, CW message.
    Information,
    Clarifier,
    Power,
    /// The transmitted watts or SWR.
    PowerMeter,
    Meters,
    /// The rig started or stopped transmitting, seen during a scan.
    Transmit,
    /// Something the filter controls depend on.
    Filter,
    /// A poll has finished.
    PollDone,
}

/// A connection to the rig: the client, the rig's state, the poll loop and the
/// receive-side commands, with no UI (docs/linux-port.md, "RigSession"). The
/// Windows window draws from it, and the Pi's hub is to run it with no window.
/// Transmitting (PTT, split, the TX side, TUNE) is still the window's.
///
/// Not thread-safe and never locks: it belongs to the SynchronizationContext it
/// was created on. Its polls run there, and it must be called from there.
public sealed partial class RigSession : IDisposable
{
    private readonly RigPollTimer _pollTimer;
    private readonly AudioChannelSwapTracker _swapTracker;

    /// Bumped by every app command that moves a VFO. A poll that saw one
    /// land mid-cycle has a mix of before/after values, so it skips swap
    /// tracking rather than risk reading the app's own swap as a
    /// front-panel one (the Mac's commandGeneration, same reason).
    private int _commandGeneration;
    /// "FR" (FUNCTION RX): false dual receive, true single, null not read
    /// yet. Read in the slow tier.
    private bool? _singleReceive;
    /// "ST" (SPLIT) and "FT" (which side transmits: false MAIN, true SUB),
    /// read in the slow tier.
    private bool? _splitOn;
    private bool? _txSideSub;

    /// Main's frequency/mode as last polled in plain VFO mode — frozen once
    /// Memory mode is entered, and put back after leaving it: "VM000" sent
    /// over CAT leaves Main parked on the memory channel's values, and the
    /// rig exposes no read of its parked VFO (the Mac's
    /// HubService.lastVFOState, which has the full story). Null until a
    /// VFO-mode poll completes; the exit is then a bare "VM000". Mode is
    /// null in C4FM (this app's RigMode has none), so only the frequency is
    /// restored then.
    private (long Hz, RigMode? Mode)? _lastVfoState;

    private int _pollCount;
    /// Run the slow tier on the next poll, not on its own count.
    private bool _slowPollRequested;
    /// When the in-flight poll started, for the stuck-poll watchdog in
    /// PollOnceAsync; null when none is running.
    private DateTime? _pollStartedAt;
    private DateTime _lastStuckLog;
    /// Last logged (Main, Sub) poll result — the poll log line is
    /// written only when it changes, so a 500 ms poll doesn't flood app.log.
    private (long?, long?) _lastLoggedPoll;
    private bool _linkLost;
    private bool _pollInFlight;

    public RigSession(RigSessionOptions options, bool audioChannelsSwapped = false)
    {
        Options = options;
        _pollTimer = new RigPollTimer(PollOnceAsync);
        Menu = new RigMenuControls(State);
        Filter = new RigFilterControls(State);
        _swapTracker = new AudioChannelSwapTracker(audioChannelsSwapped);
        _swapTracker.Changed += reason =>
        {
            // A front-panel swap puts the other receiver on Main, so the
            // remembered VFO isn't Main's any more (see SwapVfoAsync),
            // and the selected filter side may now hold other values.
            if (reason.StartsWith("front-panel", StringComparison.Ordinal))
            {
                _lastVfoState = null;
                Filter.RequestRefresh(TimeSpan.FromMilliseconds(400));
            }
        };
        Menu.BeforeTransmitAsync = StopMemoryScanBeforeTransmitAsync;
    }

    public RigSessionOptions Options { get; }
    public RigState State { get; } = new();
    /// The MENU grid's and the Filter rows' commands and reads.
    public RigMenuControls Menu { get; }
    public RigFilterControls Filter { get; }
    /// L/R audio vs. Main/Sub role parity.
    public AudioChannelSwapTracker SwapTracker => _swapTracker;

    /// Null while not connected.
    public RigctldClient? Client { get; private set; }
    public bool IsConnected => Client is not null;
    public bool LinkLost => _linkLost;
    public bool? SingleReceive => _singleReceive;
    public bool? SplitOn => _splitOn;
    public bool? TxSideSub => _txSideSub;
    /// The last poll's PO/SWR/TX meters; null values when that read failed.
    public MeterReadings MeterReadings { get; private set; } = new(null, null, null);
    /// While a profile reads or writes the rig, the slow tier stands aside,
    /// or each of its ~400 reads would wait behind the slow tier's. The fast
    /// tier goes on, so PTT and the meters stay live.
    public bool ProfileBusy { get; set; }

    public event Action<RigChange>? Changed;
    /// A line for the status bar; empty clears it.
    public event Action<string>? Message;

    private void Notify(RigChange change) => Changed?.Invoke(change);

    private void Say(string message) => Message?.Invoke(message);

    // Connection

    /// Takes over a connected client; everything starts from unread. Then
    /// <see cref="StartPolling"/> and a first <see cref="PollOnceAsync"/>.
    public void Attach(RigctldClient client)
    {
        Client = client;
        _linkLost = false;
        Menu.ClearState();
        Menu.Client = client;
        Filter.ClearState();
        Filter.Client = client;
        ClearSession();
        // Run the slow tier (FR, MENU grid) on the first poll.
        _pollCount = 0;
    }

    /// Lets go of the client, which the caller disposes of. Stop polling, and
    /// anything transmitting, first.
    public RigctldClient? Detach()
    {
        var client = Client;
        Client = null;
        Menu.Client = null;
        Filter.Client = null;
        ClearSession();
        return client;
    }

    private void ClearSession()
    {
        ClearMemoryState();
        // The slow tier reads "ST" on its first poll.
        _splitOn = null;
        Notify(RigChange.Split);
        State.MainIsC4fm = null;
        State.SubIsC4fm = null;
        Notify(RigChange.Session);
    }

    public void StartPolling()
    {
        ApplyPollInterval();
        _pollTimer.Start();
    }

    public void StopPolling() => _pollTimer.Stop();

    /// After the poll interval setting changed; also what gives a running
    /// scan its short tick.
    public void ApplyPollInterval() => _pollTimer.Interval = State.MemoryScan == MemoryScanState.Scanning
        ? MemoryScanTickInterval
        : TimeSpan.FromMilliseconds(Options.PollIntervalMs());

    /// The program is closing: drops the link without telling anyone.
    public void Dispose()
    {
        _pollTimer.Stop();
        Client?.Disconnect();
        Client = null;
    }

    private void ScanChanged()
    {
        ApplyPollInterval();
        Notify(RigChange.Scan);
    }

    /// An "FR" reply (0 dual, 1 single), from the slow tier or a split write.
    private void ApplySingleReceive(int fr)
    {
        var single = fr == 1;
        if (single != _singleReceive)
        {
            AppLog.Write($"audio-routing: FR reply {fr} — {(single ? "single" : "dual")} receive");
        }
        _singleReceive = single;
        Filter.SingleReceive = single;
        Notify(RigChange.SingleReceive);
    }

    // For the commands that are still the window's (step 4 moves them here).

    /// A command of the caller's own is about to change what the poll reads.
    public void CommandStarts() => _commandGeneration++;

    /// The operator chose where to transmit: a memory scan that stops later
    /// doesn't undo it.
    public void ForgetScanTxSide() => _txSideBeforeScanSub = null;

    /// "FT" was sent.
    public void ApplyTxSide(bool sub)
    {
        _txSideSub = sub;
        Notify(RigChange.TxSide);
    }

    /// What was read right after a split write; null = that read failed.
    public void ApplySplitReads(bool? split, bool? txSideSub, int? singleReceive, int? subHz)
    {
        // A poll that straddled the write has the old values.
        _commandGeneration++;
        _splitOn = split ?? _splitOn;
        _txSideSub = txSideSub ?? _txSideSub;
        if (singleReceive is { } fr)
        {
            ApplySingleReceive(fr);
        }
        if (subHz is { } hz and > 0)
        {
            State.SecondaryFrequencyHz = hz;
            Notify(RigChange.SubFrequency);
            _swapTracker.ResetBaseline();
        }
        Notify(RigChange.Split);
    }

    /// After a profile was written: everything remembered from before may be
    /// wrong, and most of what changed is only read by the slow tier.
    public void ProfileDidApply()
    {
        _commandGeneration++;
        // Frequencies changing places here isn't a front-panel swap, and the
        // remembered VFO and pre-scan TX side are the old setup's.
        _swapTracker.ResetBaseline();
        _lastVfoState = null;
        _txSideBeforeScanSub = null;
        _slowPollRequested = true;
    }
}
