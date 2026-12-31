using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services.Hub;

/// What a <see cref="HubHost"/> needs from the program around it.
public sealed class HubHostOptions
{
    /// The iPad's lock button: save Enable Transmit, then
    /// RigSession.TransmitEnabledChangedAsync.
    public required Func<bool, Task> SetTransmitEnabledAsync { get; init; }
    /// Where a transmission's audio goes, opened on its first frame: null
    /// (after logging why) when there's nowhere to send it.
    public required Func<ITxAudioSink?> OpenTransmitSink { get; init; }
    /// Another over is being sent from here (FreeDV): a client's audio is
    /// dropped rather than mixed into it.
    public Func<bool> DropsTransmitAudio { get; init; } = () => false;
    /// The APRS tags in the client's VFO boxes.
    public Func<HubAprsTags> AprsTags { get; init; } = () => new HubAprsTags();
    /// True just before the rig is keyed for a client (PTT, MOX, its keyer),
    /// false once it is known to be off again.
    public Action<bool>? KeyingChanged { get; init; }
    /// The rig's CW keying service (ftx1-cwkey), or null while there is none.
    public Func<(string Host, int Port)?> CwKeyingService { get; init; } = () => null;
    /// Why a CW key may not key the rig now, or null; told again at every look.
    public Action<string?>? CwKeyGate { get; init; }
    /// Nobody sits next to this hub: MOX a client switched on goes off when no
    /// client is left and when the hub stops, and an unkey that didn't get
    /// through is sent again until it does.
    public bool Unattended { get; init; }
}

/// Each receiver: decoding on the APRS frequency, and the callsign to show.
public readonly record struct HubAprsTags(bool Main = false, string? MainCallsign = null, bool Sub = false, string? SubCallsign = null);

/// The iPad's Desktop hub around a <see cref="RigSession"/>, with no UI
/// (Apps/Windows/README.md, "Desktop hub for the iPad"). HubServer has the
/// sockets; this pushes the session's state and the memory and APRS lists to
/// it, relays receive audio, runs the clients' commands (RigCommandDispatcher),
/// and keys the rig for a client's PTT and keyer, unkeying when that client
/// drops, goes silent, the lock goes on or the hub stops.
///
/// It runs whether the rig is connected or not, so an iPad stays connected
/// across rigctld reconnects. One 100 ms timer sends the state whenever its
/// JSON changed: every poll does (it stamps LastUpdated), and a change made
/// here or by an iPad shows within 100 ms. The iPad doesn't apply its own
/// commands optimistically, so that push is how its controls follow.
///
/// Belongs to the session's thread, except <see cref="RelayAudio"/>.
public sealed class HubHost
{
    private readonly RigSession _session;
    private readonly MemoryListStore _memoryList;
    private readonly AprsStore _aprs;
    private readonly RigCommandDispatcher _dispatcher;
    private readonly RigPollTimer _timer;
    private readonly HubTransmitAudio _tx;
    /// Clients' keyer plays: played since the last stop, and whether the rig's
    /// TX is that play.
    private readonly HubKeyerTracker _keyer = new();
    private readonly HubAudioEncoder _mainEncoder = new();
    private readonly HubAudioEncoder _subEncoder = new();
    /// The Mac's rates: memory list at most once a second, APRS history at
    /// most every 2 s.
    private readonly HubPushThrottle _memoryListThrottle = new(TimeSpan.FromSeconds(1));
    private readonly HubPushThrottle _aprsListThrottle = new(TimeSpan.FromSeconds(2));
    private string? _lastState;
    private string? _lastMemoryList;
    private string? _lastAprsList;
    private int _clientCount;
    private long? _txDropLoggedAt;
    /// What went out for a client and isn't known to be off yet.
    private bool _pttSent;
    private bool _moxSent;
    private bool _keyerStopFailed;
    private bool _keyingReported;
    private long? _moxEndTriedAt;
    private long? _pttLeftSince;
    private bool _closing;
    private readonly HubCwKeyRelay _cwKey;

    public HubHost(RigSession session, HubServer server, MemoryListStore memoryList, AprsStore aprs, HubHostOptions options)
    {
        var context = SynchronizationContext.Current
            ?? throw new InvalidOperationException("A HubHost runs on its RigSession's SynchronizationContext.");
        _session = session;
        _memoryList = memoryList;
        _aprs = aprs;
        Server = server;
        Options = options;
        _tx = new HubTransmitAudio(options.OpenTransmitSink);
        _dispatcher = new RigCommandDispatcher(session, this);
        _cwKey = new HubCwKeyRelay(options.CwKeyingService);
        server.CwKeyRelay = _cwKey;

        session.HubTransmits = () => IsKeyed;
        // A client may be showing any page of the MENU grid.
        session.Menu.ReadsEveryPage = () => server.HasClients;
        session.StopHubKeyerAsync = StopKeyerIfPlayedAsync;
        session.StopSenders += (why, reason) =>
        {
            EndTransmit(why switch
            {
                TransmitStop.Locked => "lock: Enable Transmit turned off",
                TransmitStop.Privileges => "left the license privileges",
                _ => reason,
            });
            UpdateCwKey();
        };
        session.Changed += change =>
        {
            UpdateCwKey();
            if (change == RigChange.Transmit)
            {
                _keyer.OnPtt(session.State.Ptt, Environment.TickCount64);
                _keyerStopFailed &= session.State.Ptt;
            }
        };

        server.CommandReceived += _dispatcher.Enqueue;
        server.TxAudioReceived += _dispatcher.EnqueueTxAudio;
        server.PttHolderDisconnected += _dispatcher.EnqueueHolderDisconnected;
        server.KeyerPlayerDisconnected += _dispatcher.EnqueueKeyerPlayerDisconnected;
        server.CwKeyerHandler = WriteKeyerAsync;
        server.MenuItemReader = ReadMenuItemAsync;
        server.StatusChanged += () => context.Post(_ => ReadMenuForNewClient(), null);
        // Progress (scanningChannel) as well as contents: the iPad shows the
        // read running.
        memoryList.EntriesChanged += _memoryListThrottle.MarkDirty;
        memoryList.StatusChanged += _memoryListThrottle.MarkDirty;
        aprs.Changed += _aprsListThrottle.MarkDirty;

        _timer = new RigPollTimer(TickAsync) { Interval = TimeSpan.FromMilliseconds(100) };
        // The FIFO's awaits resume on the thread it starts on.
        context.Post(_ => _ = _dispatcher.RunAsync(), null);
    }

    public HubServer Server { get; }
    public HubHostOptions Options { get; }

    /// The client the rig is keyed for, or null.
    public int? KeyedBy => _tx.KeyedBy;
    public bool IsKeyed => _tx.IsKeyed;

    /// Something a client keyed may still be transmitting.
    public bool MayBeKeyed => _pttSent || _moxSent || _keyer.Active || _keyerStopFailed;

    /// A line for a status bar: something the operator has to know.
    public event Action<string>? Message;

    // Running

    /// Listens and starts pushing; Server.LastError says why if it couldn't.
    public async Task StartAsync()
    {
        _closing = false;
        _cwKey.SetRunning(true);
        UpdateCwKey();
        await Server.StartAsync();
        if (!Server.IsListening)
        {
            return;
        }
        // Everything at once, so the first client gets it on connect.
        _lastState = _lastMemoryList = _lastAprsList = null;
        _memoryListThrottle.MarkDirty();
        _aprsListThrottle.MarkDirty();
        PushStateIfChanged();
        PushListsIfDue();
        _timer.Start();
    }

    /// Turns the hub off with the rig still connected: what a client keyed or
    /// played is stopped first.
    public async Task StopAsync(string reason)
    {
        _timer.Stop();
        _cwKey.SetRunning(false);
        if (IsKeyed)
        {
            await UnkeyAsync(reason);
        }
        await StopKeyerIfPlayedAsync(reason);
        if (Options.Unattended && _moxSent)
        {
            await EndMoxAsync(reason);
        }
        UpdateKeying();
        // Closing the clients reports the one that keyed as gone, which has
        // just been dealt with.
        _closing = true;
        await Server.StopAsync();
    }

    /// The program is closing. Unkeying is RigSession.UnkeyBeforeDetach's, next.
    public void Close()
    {
        _timer.Stop();
        _cwKey.SetRunning(false);
        _ = Server.StopAsync();
    }

    private Task TickAsync()
    {
        PushStateIfChanged();
        PushListsIfDue();
        CheckTransmitWatchdog();
        UpdateCwKey();
        UpdateKeying();
        CheckLeftKeyed();
        return Task.CompletedTask;
    }

    // Pushes

    private void PushStateIfChanged()
    {
        if (Server.IsListening)
        {
            PublishIfChanged(ref _lastState, "state", () => RigStateWireMapper.Push(_session.State, Extras()), Server.Publish);
        }
    }

    /// The memory list and APRS history, each when it changed and its throttle
    /// allows.
    private void PushListsIfDue()
    {
        if (!Server.IsListening)
        {
            return;
        }
        var now = Environment.TickCount64;
        if (_memoryListThrottle.TakeDue(now))
        {
            PublishIfChanged(ref _lastMemoryList, "memory list", () => HubListWireMapper.MemoryList(
                _memoryList.Entries, _memoryList.LastScanned, _memoryList.ScanningChannel), Server.PublishMemoryList);
        }
        if (_aprsListThrottle.TakeDue(now))
        {
            PublishIfChanged(ref _lastAprsList, "APRS list",
                () => HubListWireMapper.AprsList(_aprs.Stations, _aprs.Messages), Server.PublishAprsList);
        }
    }

    private static void PublishIfChanged<T>(ref string? last, string what, Func<T> build, Action<string> publish)
    {
        string json;
        try
        {
            json = HubWire.Serialize(build());
        }
        catch (Exception ex)
        {
            AppLog.Write($"hub: {what} encode failed: {ex.Message}");
            return;
        }
        if (json == last)
        {
            return;
        }
        last = json;
        publish(json);
    }

    /// What the wire needs from outside RigState.
    private HubStateExtras Extras()
    {
        var aprs = Options.AprsTags();
        return new HubStateExtras(
            TransmitEnabled: _session.Options.TransmitEnabled(),
            AudioChannelsSwapped: _session.SwapTracker.Swapped,
            SingleReceive: _session.SingleReceive,
            SplitEnabled: _session.SplitOn,
            TxSideSub: _session.TxSideSub,
            AprsActive: aprs.Main,
            AprsLastCallsign: aprs.MainCallsign,
            AprsSubActive: aprs.Sub,
            AprsSubLastCallsign: aprs.SubCallsign,
            RadioAnswers: ReachesRadio);
    }

    /// Receive audio for the clients, from the audio source's callback on any
    /// one thread: MAIN and SUB as roles (after the swap), before the
    /// program's own mute/volume/squelch, each chunk → one 8 kHz frame per
    /// channel. SUB only when the source really has a second channel, as on
    /// the Mac. Nothing is encoded while no client is connected.
    public void RelayAudio(float[] main, float[] sub, bool hasSub, int sampleRate)
    {
        if (!Server.HasClients || sampleRate <= 0)
        {
            return;
        }
        try
        {
            var mainFrame = _mainEncoder.Encode(main, sampleRate, HubAudioTags.Main);
            if (mainFrame.Length > 1)
            {
                Server.BroadcastAudio(mainFrame);
            }
            if (hasSub)
            {
                var subFrame = _subEncoder.Encode(sub, sampleRate, HubAudioTags.Sub);
                if (subFrame.Length > 1)
                {
                    Server.BroadcastAudio(subFrame);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"hub: audio encode failed: {ex.Message}");
        }
    }

    // Reads and lists for a client

    private bool ReachesRadio => _session.Client is not null && !_session.LinkLost && !_session.RigSilent;

    /// A Deep Settings item for a client's read_menu_item: the raw P4, null if
    /// the rig doesn't answer with it. From the server's thread, off the
    /// command FIFO; the client serializes it with everything else on the link.
    private Task<string?> ReadMenuItemAsync(int p1, int p2, int p3) =>
        _session.Client is { } client ? client.GetMenuItemAsync(p1, p2, p3) : Task.FromResult<string?>(null);

    /// Starts the memory list re-read, unless it is running. False: no radio to read.
    internal bool RefreshMemoryList()
    {
        if (_session.Client is null)
        {
            return false;
        }
        _memoryList.Refresh(() => _session.Client);
        return true;
    }

    // PTT and transmit audio

    /// Keys the rig for a client and marks it keyed for it, so its frames are
    /// sent on. The gate and the scan stop were the dispatcher's.
    internal async Task KeyAsync(int clientId)
    {
        if (_session.Client is not { } client)
        {
            return;
        }
        AppLog.Write($"hub: key — client {clientId} (holder press) at {_session.State.FrequencyHz} Hz");
        // Marked before the round trip, as the session does for its own PTT:
        // the frames queued behind this command are looked at only after it
        // completes anyway.
        _tx.Keyed(clientId, Environment.TickCount64);
        _pttSent = true;
        ReportKeying();
        _session.State.Ptt = true;
        _session.TransmitChanged();
        try
        {
            await client.SetPttAsync(true);
        }
        catch (Exception ex)
        {
            AppLog.Write($"hub: key for client {clientId} failed: {ex.Message}");
            _tx.Unkeyed();
            // It may have got through without the answer coming back.
            await _session.SendPttOffAsync();
        }
    }

    /// Unkeys (never gated) and ends the client's TX audio; the reason is
    /// logged ("holder release", "holder disconnect", the watchdog's).
    internal async Task UnkeyAsync(string reason)
    {
        if (_closing && !MayBeKeyed)
        {
            return;
        }
        var was = _tx.Unkeyed();
        AppLog.Write(was is null ? $"hub: unkey ({reason})" : $"hub: unkey — {reason}");
        await _session.SendPttOffAsync();
    }

    /// Ends a client's TX audio after an unkey made elsewhere (a PTT release
    /// here, the lock, a disconnect), logging why if it was keyed for one. The
    /// rig unkey is the caller's.
    public void EndTransmit(string reason)
    {
        if (_tx.Unkeyed() is { } client)
        {
            AppLog.Write($"hub: unkey — client {client} ({reason})");
        }
    }

    /// One TX audio frame's payload from the PTT holder.
    internal void TransmitAudio(int clientId, byte[] pcm)
    {
        if (Options.DropsTransmitAudio())
        {
            return;
        }
        if (_tx.Frame(clientId, pcm, Environment.TickCount64) == TxFrameResult.DroppedNotKeyed)
        {
            LogTransmitAudioDropped(clientId);
        }
    }

    /// Frames from the holder while the rig isn't keyed for it (a refused
    /// press, after an unkey), at most every 5 s.
    private void LogTransmitAudioDropped(int clientId)
    {
        var now = Environment.TickCount64;
        if (_txDropLoggedAt is { } last && now - last < 5000)
        {
            return;
        }
        _txDropLoggedAt = now;
        AppLog.Write($"hub: client {clientId}: TX audio dropped (the rig isn't keyed for it through the hub)");
    }

    /// Keyed for a client and no first frame within 5 s of the key, or no
    /// frame for 1.5 s after one → unkey, through the FIFO.
    private void CheckTransmitWatchdog()
    {
        if (KeyedBy is not { } client)
        {
            return;
        }
        var reason = _tx.TakeWatchdogExpiry(Environment.TickCount64) switch
        {
            TxWatchdogExpiry.NoFirstFrame => "watchdog: no transmit audio within 5 s of the key — unkeying",
            TxWatchdogExpiry.Silence => "watchdog: transmit audio stopped while keyed — unkeying",
            _ => null,
        };
        if (reason is not null)
        {
            _dispatcher.EnqueueUnkey(client, $"client {client}, {reason}");
        }
    }

    /// The gate for a key on a client's computer: the same as for its PTT.
    private void UpdateCwKey()
    {
        var reason = !ReachesRadio ? "The hub isn't connected to the radio"
            : _session.TransmitBlockReason(TransmitAction.PttOn);
        _cwKey.SetBlockReason(reason);
        Options.CwKeyGate?.Invoke(reason);
    }

    // What may still be on the air

    private void ReportKeying()
    {
        if (MayBeKeyed != _keyingReported)
        {
            _keyingReported = MayBeKeyed;
            Options.KeyingChanged?.Invoke(_keyingReported);
        }
    }

    /// State.Ptt and MoxEnabled go off with a command that got through, or a
    /// poll that says so; without a link nothing is known, so nothing changes.
    private void UpdateKeying()
    {
        if (_pttSent && !IsKeyed && !_session.State.Ptt)
        {
            _pttSent = false;
        }
        if (_moxSent && _session.State.MoxEnabled == false)
        {
            _moxSent = false;
        }
        ReportKeying();
    }

    /// A client's MOX button, already through the gate.
    internal async Task SetMoxAsync(bool on)
    {
        if (on)
        {
            _moxSent = true;
            ReportKeying();
        }
        await _session.Menu.SetMoxAsync(on);
    }

    private void CheckLeftKeyed()
    {
        if (!Options.Unattended)
        {
            return;
        }
        var now = Environment.TickCount64;
        // Longer than an unkey takes: this one failed, or got no answer.
        _pttLeftSince = _pttSent && !IsKeyed ? _pttLeftSince ?? now : null;
        if (now - _pttLeftSince >= 2000 && _session.Client is not null)
        {
            _pttLeftSince = now;
            _ = UnkeyAsync("the last one wasn't confirmed");
        }
        if (_moxSent && Server.Clients.Count == 0 && _session.Client is not null
            && !(_moxEndTriedAt is { } tried && now - tried < 2000))
        {
            _moxEndTriedAt = now;
            _ = EndMoxAsync("no client left");
        }
    }

    private Task EndMoxAsync(string reason)
    {
        AppLog.Write($"hub: MOX off — {reason}");
        return _session.Menu.SetMoxAsync(false);
    }

    // The CW keyer

    /// A client's cw_keyer write (text) or TEXT check (no text), already
    /// checked by HubKeyerPolicy. From the server's thread, off the command
    /// FIFO; the client's round-trip lock orders it with everything else on
    /// the link. Throws with a readable message, which goes back as the
    /// reply's error.
    private async Task<string?> WriteKeyerAsync(int slot, string? text)
    {
        var client = _session.Client ?? throw new InvalidOperationException("Not connected to the rig");
        if (text is null)
        {
            await client.EnsureTextMemoryAsync(slot);
            return null;
        }
        return await client.WriteKeyerMemoryAsync(slot, text);
    }

    /// The MENU pages as soon as a client connects, rather than at the next slow
    /// poll. The CW page comes first: the iPad's CW pane blocks on BK-IN and times
    /// its chunks by the keyer speed, both from the pushed state. The slow tier
    /// keeps them current while a client stays connected.
    private void ReadMenuForNewClient()
    {
        var count = Server.Clients.Count;
        var grew = count > _clientCount;
        _clientCount = count;
        if (grew && ReachesRadio && _session.Client is { } client)
        {
            _ = _session.Menu.RefreshFromRigAsync(client);
        }
    }

    /// Why a client's keyer play mustn't start now (something else is
    /// transmitting), or null.
    internal string? KeyerPlayRefusal() => HubKeyerPolicy.PlayRefusal(
        windowPtt: _session.PttHeld,
        mox: _session.State.MoxEnabled == true,
        hubPtt: IsKeyed,
        rigTransmitting: _session.State.Ptt,
        hubKeyerActive: _keyer.Active);

    /// A client's "KY0n" (n ≠ 0) went out.
    internal void KeyerPlayed()
    {
        _keyer.Played(Environment.TickCount64);
        ReportKeying();
    }

    /// A client's "KY00" went out.
    internal void KeyerStopped()
    {
        _keyer.Stopped();
        _keyerStopFailed = false;
    }

    /// The lock, hub off and disconnecting: a confirmed "KY00" if a client
    /// played the keyer since the last stop.
    public async Task StopKeyerIfPlayedAsync(string reason)
    {
        if (_keyer.PlayedSinceStop)
        {
            await StopKeyerConfirmedAsync(reason);
        }
    }

    /// "KY00", then the rig's TX state ~1 s later, retried and finally PTT off
    /// (HubKeyerStop) — every try and the result in the log. A stop that
    /// couldn't be confirmed also goes out as a <see cref="Message"/>.
    internal async Task StopKeyerConfirmedAsync(string reason)
    {
        if (_closing && !MayBeKeyed)
        {
            return;
        }
        if (_session.Client is not { } client)
        {
            AppLog.Write($"hub: keyer stop — not connected to the rig, nothing sent ({reason})");
            _keyerStopFailed |= _keyer.Active;
            _keyer.Stopped();
            return;
        }
        var result = await HubKeyerStop.RunAsync(reason,
            sendStop: () => client.SetRawIntAsync("KY0", 0, 1),
            readTransmitting: async () => await client.GetPttAsync(),
            pttOff: () => client.SetPttAsync(false),
            delay: d => Task.Delay(d),
            log: AppLog.Write);
        _keyer.Stopped();
        _keyerStopFailed = result is HubKeyerStopResult.StillTransmitting or HubKeyerStopResult.Unconfirmed;
        if (_keyerStopFailed)
        {
            Message?.Invoke(Loc.S("mainWindow.theKeyerMayStill"));
        }
    }
}
