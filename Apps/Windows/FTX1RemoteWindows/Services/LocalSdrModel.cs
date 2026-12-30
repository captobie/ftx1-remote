using FTX1RemoteWindows.Controls;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Settings;
using Microsoft.UI.Dispatching;

namespace FTX1RemoteWindows.Services;

/// The MyKiwiSDR window's way back into MainWindow — the parts of the Mac's
/// HubService that LocalSDRModel uses.
public sealed class LocalSdrRigLink
{
    /// The rig as of the last poll (the Mac's hub.rigState).
    public required Func<RigSnapshot> Current { get; init; }
    /// Whether the rig link is up (the Mac's hub.connectionState).
    public required Func<bool> Connected { get; init; }
    /// A receiver's frequency (null = unchanged) and mode (null = unchanged)
    /// — the Mac's hub.send(.setFrequency/.setMode), or the Secondary ones
    /// for SUB.
    public required Action<FilterSide, long?, RigMode?> Tune { get; init; }
    /// The Mac's setSDRAudible(_:source:side:): mutes that receiver's
    /// playback while the SDR is audible.
    public required Action<bool, FilterSide> SetAudioActive { get; init; }
    /// A receiver's filter as a Kiwi passband, null if unknown or the filter
    /// block is on the other side (Follow width).
    public required Func<FilterSide, KiwiPassband?> RigFilter { get; init; }
    /// The CW and RTTY/PSK windows' MyKiwiSDR source (the Mac's hub.localSDRSource).
    public required LocalSdrAudioSource Source { get; init; }
}

/// MyKiwiSDR: native audio and waterfall from the operator's own KiwiSDR over
/// its WebSockets (KiwiSdrClient / KiwiWaterfallClient), bypassing the Kiwi's
/// web page (which the WebSDR window embeds). A port of the Mac's
/// LocalSDRModel: decoder source, recording, Follow width and the playout
/// controller included.
///
/// Explicit connect only: the window opens disconnected, and Disconnect or
/// closing the window closes the sockets (the Kiwi frees the channel). The
/// waterfall is a second stream opened with the sound stream's timestamp once
/// that one is ready; a waterfall failure leaves the audio playing.
///
/// Rig link, the WebSDR window's rules on the open socket (KiwiRigLink holds
/// the pure part): Follow tunes the Kiwi to the rig's MAIN frequency/mode
/// (debounced 400 ms) with one "SET mod=… freq=…"; Tune rig sends the
/// window's own tunes to the rig (at most every 100 ms, the last always going
/// out). Mute on TX silences the playback while the rig transmits.
///
/// UI thread only: every await resumes on the window's dispatcher.
public sealed class LocalSdrModel
{
    public enum ConnectionState { Disconnected, Connecting, Connected, Failed }

    public enum WaterfallState { Off, Connecting, Running, Failed }

    /// The waterfall position asked for (start in x_bin units, zoom).
    public readonly record struct WaterfallView(int Start, int Zoom);

    /// The rig as the link sees it: MAIN's frequency and mode, and its filter
    /// as a Kiwi passband (null if unknown).
    private readonly record struct RigTarget(FilterSide Side, int Frequency, RigMode? Mode, KiwiPassband? Filter);

    /// A Kiwi's range (the top grows to its reported bandwidth).
    public static readonly (int Min, int Max) FrequencyRange = (10_000, 30_000_000);
    public static readonly (int Min, int Max) RtlFrequencyRange = (RtlSdrSession.MinFrequencyHz, RtlSdrSession.MaxFrequencyHz);
    public static readonly (int Min, int Max) RtlPpmRange = (-200, 200);
    private static readonly TimeSpan RigSendInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan RetuneInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan ViewInterval = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan FollowDebounce = TimeSpan.FromMilliseconds(400);

    private readonly LocalSdrRigLink _rig;
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private readonly KiwiRigLink _link = new();

    private ISdrSoundStream? _client;
    private ISdrWaterfallStream? _waterfallClient;
    private RtlSdrSession? _rtlSession;
    private KiwiAudioPlayer? _player;
    private long _timestamp;
    private string _connectedHost = "";
    private string _passwordInUse = "";
    /// Read once per session, so the sound and waterfall streams agree.
    private string _identUser = "NOCALL";
    private int _preferredZoom;
    private DateTime _lastRetune = DateTime.MinValue;
    private DispatcherQueueTimer? _retuneTimer;
    private DateTime _lastViewSend = DateTime.MinValue;
    private DispatcherQueueTimer? _viewTimer;
    private DateTime _lastRigSend = DateTime.MinValue;
    private DispatcherQueueTimer? _rigSendTimer;
    private DispatcherQueueTimer? _receiverTimer;
    private DispatcherQueueTimer? _followTimer;
    private DispatcherQueueTimer? _pendingExpiry;
    private int? _queuedRigFrequency;
    private RigMode? _queuedRigMode;
    private RigSnapshot? _lastPushed;
    private RigTarget? _rigTarget;
    private KiwiPlayoutAdjuster? _adjuster;
    private SdrAudioFileWriter? _recorder;
    private KiwiRecordingSplit? _recordingSplit;
    private DispatcherQueueTimer? _splitCheck;
    private double? _audioSampleRate;
    /// PTT, held through the gaps after it drops; made on the first use.
    private TransmitHold? _txHold;
    private bool _isTransmitting => _txHold?.IsHeld == true;
    private DateTime _lastMeterPublish = DateTime.MinValue;
    private int _session;

    /// lockedRigLink: Follow and Tune rig stay on and aren't saved, and the
    /// followed receiver is MAIN (the Integrated View transmits on MAIN).
    public LocalSdrModel(LocalSdrRigLink rig, bool lockedRigLink = false)
    {
        _rig = rig;
        LockedRigLink = lockedRigLink;
        var saved = AppSettings.LocalSdr;
        FrequencyHz = saved.FrequencyHz is var f && f >= FrequencyRange.Min && f <= FrequencyRange.Max ? f : 14_074_000;
        Mode = KiwiSdrModeExtensions.FromRawValue(saved.Mode) ?? KiwiSdrMode.Usb;
        if (Mode == KiwiSdrMode.Wfm)
        {
            Mode = KiwiSdrMode.Fm;
        }
        Passband = SavedPassband(Mode);
        _volume = Math.Clamp(saved.Volume, 0, 1);
        IsMuted = saved.Muted;
        Receiver = saved.Receiver.Clamped();
        _preferredZoom = saved.WaterfallZoom;
        _followRigWidth = saved.FollowRigWidth;
        _followRig = lockedRigLink || saved.FollowRig;
        _tuneRig = lockedRigLink || saved.TuneRig;
        _followSide = lockedRigLink ? SdrFollowSide.Main : SdrFollowSideExtensions.FromRawValue(saved.FollowSide);
        _muteOnTransmit = saved.MuteOnTransmit;
        RtlGainTenthsDb = saved.RtlGainTenthsDb < 0 ? null : saved.RtlGainTenthsDb;
        _fmSquelch = Math.Clamp(saved.RtlFmSquelch, 0, 1);
        _rtlPpm = Math.Clamp(saved.RtlPpm, RtlPpmRange.Min, RtlPpmRange.Max);
    }

    public bool LockedRigLink { get; }

    private static LocalSdrModel? s_activeSession;

    /// Another model's Connect closed this one's session.
    public event Action? TakenOver;

    /// The session (or the last one) is an RTL-SDR on rtl_tcp, not a Kiwi.
    public bool IsRtl { get; private set; }
    /// The RTL-SDR's tuner gain, tenths of a dB; null = automatic.
    public int? RtlGainTenthsDb { get; private set; }

    private double _fmSquelch;
    /// The RTL-SDR's FM/WFM noise squelch, 0 (always open) … 1, saved and
    /// applied at once.
    public double FmSquelch
    {
        get => _fmSquelch;
        set
        {
            var clamped = Math.Clamp(value, 0, 1);
            if (clamped == _fmSquelch)
            {
                return;
            }
            _fmSquelch = clamped;
            AppSettings.LocalSdr.RtlFmSquelch = clamped;
            AppSettings.SaveLocalSdr();
            _rtlSession?.SetSquelch(clamped);
        }
    }

    private int _rtlPpm;
    /// The RTL-SDR's frequency correction, ppm (the dongle's crystal error;
    /// a signal shown below its real frequency needs a positive value).
    public int RtlPpm
    {
        get => _rtlPpm;
        set
        {
            var clamped = Math.Clamp(value, RtlPpmRange.Min, RtlPpmRange.Max);
            if (clamped == _rtlPpm)
            {
                return;
            }
            _rtlPpm = clamped;
            AppSettings.LocalSdr.RtlPpm = clamped;
            AppSettings.SaveLocalSdr();
            _rtlSession?.SetPpm(clamped);
            Changed?.Invoke();
        }
    }

    /// Settings → Devices saved: an open session picks up the new ppm.
    public void ReloadSettings()
    {
        var saved = Math.Clamp(AppSettings.LocalSdr.RtlPpm, RtlPpmRange.Min, RtlPpmRange.Max);
        if (saved != _rtlPpm)
        {
            RtlPpm = saved;
        }
    }

    /// The RTL-SDR's tuner gain (null = automatic), saved and sent at once.
    public void SetRtlGain(int? tenthsDb)
    {
        if (tenthsDb == RtlGainTenthsDb)
        {
            return;
        }
        RtlGainTenthsDb = tenthsDb;
        AppSettings.LocalSdr.RtlGainTenthsDb = tenthsDb ?? -1;
        AppSettings.SaveLocalSdr();
        _rtlSession?.SetGain(tenthsDb);
        Changed?.Invoke();
    }

    /// The modes the connected receiver can demodulate (WFM: an RTL-SDR).
    public IReadOnlyList<KiwiSdrMode> AvailableModes => KiwiSdrModeExtensions.Modes(IsRtl);

    private SdrFollowSide _followSide;
    /// Which receiver Follow, Tune rig, Follow width and the rig-audio mute
    /// use (Auto: the one tuned inside this SDR's range).
    public SdrFollowSide FollowSide
    {
        get => _followSide;
        set
        {
            if (_followSide == value)
            {
                return;
            }
            _followSide = value;
            if (!LockedRigLink)
            {
                AppSettings.LocalSdr.FollowSide = value.RawValue();
                AppSettings.SaveLocalSdr();
            }
            if (IsConnected)
            {
                RigChanged();
            }
            Changed?.Invoke();
        }
    }

    /// The receiver being followed now (FollowSide resolved against the rig;
    /// null when SUB was picked and isn't receiving).
    public FilterSide? FollowedSide { get; private set; } = FilterSide.Main;

    /// The rig's frequency minus the SDR's (the Integrated View's Offset
    /// link): Follow puts the SDR at rig − offset, Tune rig sends SDR + offset.
    public int RigOffsetHz { get; private set; }

    /// A new offset. With Tune rig on and the session open, the rig moves to
    /// the SDR's dial + the new offset (the SDR stays); otherwise only the
    /// offset changes, and Follow applies it from the next rig change.
    public void SetRigOffset(int hz)
    {
        if (hz == RigOffsetHz)
        {
            return;
        }
        RigOffsetHz = hz;
        _link.Reset();
        WindowTuned();
    }

    /// For the Integrated View's Free link: Follow and Tune rig off/on
    /// without saving (a locked model never saves them).
    public void SetLinkEnabled(bool follow, bool tune)
    {
        TuneRig = tune;
        FollowRig = follow;
    }

    // MARK: State

    /// Raised on any change the window should redraw its controls for.
    public event Action? Changed;
    /// ~10 a second while connected (dBm, overload).
    public event Action? MeterChanged;
    /// A new waterfall row is in <see cref="Bitmap"/> (~19 a second).
    public event Action? PictureChanged;

    /// The Kiwi's own DX labels and their switch.
    public KiwiDxLabelStore DxLabels { get; } = new(AppSettings.LocalSdr.DxLabels, enabled =>
    {
        AppSettings.LocalSdr.DxLabels = enabled;
        AppSettings.SaveLocalSdr();
    });

    /// Asks the Kiwi for the DX labels in a range (nothing for an RTL-SDR).
    public void RequestDxLabels(double lowHz, double highHz, int zoom, int width)
    {
        if (_waterfallClient is KiwiWaterfallClient client && DxLabels.Enabled)
        {
            client.RequestDxLabels(DxLabels.Database, lowHz, highHz, zoom, width);
        }
    }

    public ConnectionState State { get; private set; } = ConnectionState.Disconnected;
    public KiwiSdrError? Error { get; private set; }
    public double SampleRate { get; private set; }
    public string ConnectedHostPort => _connectedHost;
    public int FrequencyHz { get; private set; }
    public KiwiSdrMode Mode { get; private set; }
    public KiwiPassband Passband { get; private set; }
    public bool IsMuted { get; private set; }
    public KiwiReceiverSettings Receiver { get; private set; }
    public string? RigLinkNote { get; private set; }

    public bool IsRecording { get; private set; }
    /// When the current file started (the Stop button's timer).
    public DateTime? SegmentStartedAt { get; private set; }
    /// "Saved ..." after a file is finished, for the status line.
    public string? RecordingNote { get; private set; }
    public double? MeterDbm { get; private set; }
    public bool MeterOverload { get; private set; }

    public WaterfallState Waterfall { get; private set; } = WaterfallState.Off;
    public KiwiSdrError? WaterfallError { get; private set; }
    public KiwiWaterfallGeometry Geometry { get; private set; } = new();
    /// The view asked for; null until the waterfall stream is set up.
    public WaterfallView? View { get; private set; }
    /// The picture and the position of its newest row (null without one).
    public KiwiWaterfallBitmap? Bitmap { get; private set; }
    public WaterfallView? PicturePosition { get; private set; }
    /// The bitmap's rows as the Kiwi's raw bytes, and the current range's
    /// wire byte → palette step — for the 3D panadapter.
    public KiwiWaterfallLevels? Levels { get; private set; }
    public byte[] PaletteSteps { get; private set; } = IdentitySteps();

    private static byte[] IdentitySteps() => Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
    public (double Floor, double Ceiling)? RangeDbm =>
        _autoRange.IsSettled ? (_autoRange.FloorDbm, _autoRange.CeilingDbm) : null;

    private readonly KiwiWaterfallAutoRange _autoRange = new();
    /// The newest row for the spectrum scope, and its scale.
    public KiwiScopeTrace Scope { get; } = new();
    public KiwiScopeRange? ScopeRange =>
        _autoRange.IsSettled ? KiwiScopeRange.Around(_autoRange.FloorDbm, _autoRange.CeilingDbm) : null;
    private (int XBin, int Zoom)? _anchor;
    private int _cal = -13;
    private uint[] _colors = BuildColors(null, 0);

    public bool IsConnected => State is ConnectionState.Connecting or ConnectionState.Connected;

    public static string SavedHostPort => AppSettings.LocalSdr.Host.Trim();

    /// hostPort is the address in Settings → Devices.
    public static bool IsSavedHost(string hostPort) => IsSameHost(SavedHostPort, hostPort);

    /// The same Kiwi (KiwiProtocol.IsSameHost).
    public static bool IsSameHost(string a, string b) => KiwiProtocol.IsSameHost(a, b);

    public static bool IsValidHost(string hostPort) =>
        IsRtlHost(hostPort) ? RtlTcpProtocol.Endpoint(hostPort) is not null
                            : KiwiProtocol.SoundUrl(hostPort.Trim(), 0) is not null;

    /// An "rtl_tcp://…" address: an RTL-SDR, not a Kiwi.
    public static bool IsRtlHost(string hostPort) => RtlTcpProtocol.IsRtlHost(hostPort);

    /// Settings → Devices' RTL-SDR as an "rtl_tcp://" address, or "".
    public static string SavedRtlHostPort
    {
        get
        {
            var host = AppSettings.LocalSdr.RtlHost.Trim();
            if (host.Length == 0)
            {
                return "";
            }
            return IsRtlHost(host) ? host : RtlTcpProtocol.Scheme + host;
        }
    }

    /// Settings → Devices has the operator's own KiwiSDR, switched on.
    public static bool HasOwnKiwi => AppSettings.LocalSdr.IsEnabled && IsValidHost(SavedHostPort);

    /// Settings → Devices has an RTL-SDR.
    public static bool HasOwnRtl => SavedRtlHostPort is { Length: > 0 } host && IsValidHost(host);

    /// Another model (the SDR window's or the Integrated View's) has the
    /// native session.
    public bool AnotherSessionIsActive =>
        s_activeSession is { } other && !ReferenceEquals(other, this) && (other.IsConnected || other.IsLoadingPassword);

    private double _volume;
    public double Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0, 1);
            AppSettings.LocalSdr.Volume = _volume;
            AppSettings.SaveLocalSdr();
            ApplyVolume();
        }
    }

    private bool _followRig;
    /// Rig → Kiwi.
    public bool FollowRig
    {
        get => _followRig;
        set
        {
            if (_followRig == value)
            {
                return;
            }
            _followRig = value;
            if (!LockedRigLink)
            {
                AppSettings.LocalSdr.FollowRig = value;
                AppSettings.SaveLocalSdr();
            }
            if (value && _rigTarget is { } target)
            {
                Follow(target);
            }
            else
            {
                RigLinkNote = null;
                if (!value && FollowRigWidth)
                {
                    RestoreSavedPassband();
                }
            }
            Changed?.Invoke();
        }
    }

    private bool _followRigWidth;
    /// With Follow on, the passband follows MAIN's filter. Changed through
    /// <see cref="SetFollowRigWidth"/> (the toggle) or by a manual drag.
    public bool FollowRigWidth => _followRigWidth;

    private bool IsFollowingRigWidth => FollowRig && FollowRigWidth;

    private bool _tuneRig;
    /// Kiwi → rig.
    public bool TuneRig
    {
        get => _tuneRig;
        set
        {
            if (_tuneRig == value)
            {
                return;
            }
            _tuneRig = value;
            if (!LockedRigLink)
            {
                AppSettings.LocalSdr.TuneRig = value;
                AppSettings.SaveLocalSdr();
            }
            if (!value)
            {
                CancelRigSend();
                _link.Reset();
                RigLinkNote = null;
            }
            Changed?.Invoke();
        }
    }

    private bool _muteOnTransmit;
    /// Silences the playback while the rig transmits; the Mute button and the
    /// rig's own audio are left alone.
    public bool MuteOnTransmit
    {
        get => _muteOnTransmit;
        set
        {
            _muteOnTransmit = value;
            AppSettings.LocalSdr.MuteOnTransmit = value;
            AppSettings.SaveLocalSdr();
            ApplyVolume();
            Changed?.Invoke();
        }
    }

    // MARK: Connection

    private static double Now => Environment.TickCount64 / 1000.0;

    /// Reads the password (Credential Manager) off the UI thread, then
    /// connects to the saved address.
    public void Connect() => Connect(SavedHostPort);

    /// Connects to any Kiwi (the SDR window's native view of a public one).
    /// The saved password is used only for the address in Settings → Devices
    /// (the operator's own Kiwi); any other host gets none, as its web page
    /// would. The Mac's LocalSDRModel.connect(hostPort:).
    public async void Connect(string rawHostPort)
    {
        if (IsLoadingPassword)
        {
            return;
        }
        // One native session at a time (the SDR window's and the Integrated
        // View's): both play the SDR, mute MAIN and feed the decoders, and
        // each would take a Kiwi channel — the Mac's KiwiSessionArbiter.
        if (s_activeSession is { } other && AnotherSessionIsActive)
        {
            other.Disconnect();
            other.TakenOver?.Invoke();
        }
        s_activeSession = this;
        CloseSession();
        var hostPort = rawHostPort.Trim();
        if (!IsValidHost(hostPort))
        {
            Fail(new KiwiSdrError(KiwiErrorKind.InvalidHost));
            return;
        }
        State = ConnectionState.Disconnected;
        Error = null;
        if (IsRtlHost(hostPort))
        {
            ++_session;
            StartRtlSession(hostPort);
            return;
        }
        IsRtl = false;
        if (Mode == KiwiSdrMode.Wfm)
        {
            // A Kiwi has no wide FM.
            Mode = KiwiSdrMode.Fm;
            Passband = SavedPassband(KiwiSdrMode.Fm);
        }
        if (FrequencyHz < FrequencyRange.Min || FrequencyHz > FrequencyRange.Max)
        {
            var savedHz = AppSettings.LocalSdr.FrequencyHz;
            FrequencyHz = savedHz >= FrequencyRange.Min && savedHz <= FrequencyRange.Max ? savedHz : 14_074_000;
        }
        if (!IsSavedHost(hostPort))
        {
            ++_session;
            StartSession(hostPort, "");
            return;
        }
        IsLoadingPassword = true;
        Changed?.Invoke();
        var session = ++_session;
        var password = await Task.Run(LocalSdrPassword.Read);
        IsLoadingPassword = false;
        if (session != _session)
        {
            return;
        }
        StartSession(hostPort, password);
    }

    public bool IsLoadingPassword { get; private set; }

    private void StartSession(string hostPort, string password)
    {
        PrepareSession();
        _timestamp = KiwiProtocol.TimestampNow();
        _connectedHost = hostPort;
        _passwordInUse = password;
        _identUser = KiwiProtocol.IdentUser(AppSettings.Callsign);
        var client = new KiwiSdrClient(hostPort, password, CurrentTuning, Receiver, _timestamp, _identUser);
        _client = client;
        State = ConnectionState.Connecting;
        Changed?.Invoke();
        _ = PumpAsync(client, _session);
        client.Start();
    }

    /// An RTL-SDR on rtl_tcp: the same session shape, with the IQ
    /// demodulated here (RtlSdrSession).
    private void StartRtlSession(string hostPort)
    {
        IsRtl = true;
        if (FrequencyHz < RtlFrequencyRange.Min || FrequencyHz > RtlFrequencyRange.Max)
        {
            var savedHz = AppSettings.LocalSdr.RtlFrequencyHz;
            FrequencyHz = savedHz >= RtlFrequencyRange.Min && savedHz <= RtlFrequencyRange.Max ? savedHz : 145_000_000;
        }
        PrepareSession();
        _timestamp = KiwiProtocol.TimestampNow();
        _connectedHost = hostPort;
        _passwordInUse = "";
        var session = new RtlSdrSession(hostPort, CurrentTuning, RtlGainTenthsDb, RtlPpm, FmSquelch);
        _rtlSession = session;
        _client = session.Sound;
        State = ConnectionState.Connecting;
        Changed?.Invoke();
        _ = PumpAsync(session.Sound, _session);
        session.Sound.Start();
    }

    /// The rig link for a new session (either kind): start where the rig is,
    /// so the first tune is already right.
    private void PrepareSession()
    {
        if (FollowRig && _rig.Connected() && TargetFor(_rig.Current()) is { } target)
        {
            _rigTarget = target;
            if (_link.Follow(RigAsSdr(target), target.Mode, FrequencyHz, Mode, MaxFrequencyHz, Now, MinFrequencyHz)
                is KiwiRigLink.FollowDecision.Tune tune)
            {
                ApplyTuning(tune.FrequencyHz, tune.Mode);
            }
            ApplyRigWidth(target);
        }
        UpdateTransmitting(_rig.Current());
    }

    public void Disconnect()
    {
        CloseSession();
        State = ConnectionState.Disconnected;
        Error = null;
        // Again, now that the state says so: CloseSession still saw the SDR
        // as audible and kept the rig's audio muted.
        UpdateMainAudio();
        Changed?.Invoke();
    }

    private void Fail(KiwiSdrError error)
    {
        State = ConnectionState.Failed;
        Error = error;
        Changed?.Invoke();
    }

    private void CloseSession()
    {
        _session++;
        IsLoadingPassword = false;
        EndAudioSession();
        StopRigLink();
        _client?.Stop();
        _client = null;
        _rtlSession = null;
        CancelTimer(ref _retuneTimer);
        CancelTimer(ref _receiverTimer);
        StopWaterfall();
        StopPlayback();
        MeterDbm = null;
        MeterOverload = false;
        UpdateMainAudio();
    }

    private async Task PumpAsync(ISdrSoundStream client, int session)
    {
        try
        {
            await foreach (var kiwiEvent in client.Events.ReadAllAsync())
            {
                if (_client != client || session != _session)
                {
                    return;
                }
                Handle(kiwiEvent);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"kiwisdr: event loop failed: {ex.Message}");
        }
    }

    private void Handle(KiwiSdrEvent kiwiEvent)
    {
        switch (kiwiEvent)
        {
            case KiwiSdrEvent.Ready ready:
                AppLog.Write($"{(IsRtl ? "rtlsdr" : "kiwisdr")}: connected, audio at {ready.SampleRate} Hz");
                SampleRate = ready.SampleRate;
                _audioSampleRate = ready.SampleRate;
                State = ConnectionState.Connected;
                _rig.Source.SessionStarted(ready.SampleRate, Mode, FrequencyHz, IsSavedHost(_connectedHost));
                StartPlayback(ready.SampleRate);
                StartWaterfall();
                SubscribeToRig();
                UpdateMainAudio();
                Changed?.Invoke();
                break;
            case KiwiSdrEvent.Audio audio:
                // Only the player's copy is adjusted: the recording and the
                // decoders get every sample as it came.
                var played = _adjuster is { } adjuster
                    ? adjuster.Process(audio.Chunk.Samples, _player?.BufferedSeconds, Now)
                    : audio.Chunk.Samples;
                if (played.Length > 0)
                {
                    _player?.Push(played);
                }
                // Both before the volume/mute: a muted Kiwi still decodes and records.
                if (_recorder is { } recorder && _audioSampleRate is { } rate)
                {
                    recorder.Append(LittleEndianPcm(audio.Chunk.Samples), (int)rate);
                }
                if (_rig.Source.IsWanted)
                {
                    _rig.Source.Deliver(audio.Chunk.Samples);
                }
                if (DateTime.UtcNow - _lastMeterPublish >= TimeSpan.FromMilliseconds(100))
                {
                    _lastMeterPublish = DateTime.UtcNow;
                    MeterDbm = audio.Chunk.SmeterDbm;
                    MeterOverload = audio.Chunk.Flags.HasFlag(KiwiSoundFlags.AdcOverflow);
                    MeterChanged?.Invoke();
                }
                break;
            case KiwiSdrEvent.DxDatabase dx:
                DxLabels.SetDatabase(dx.Database);
                break;
            case KiwiSdrEvent.DxColors dx:
                DxLabels.SetColors(dx.Colors, dx.Community);
                break;
            case KiwiSdrEvent.Closed closed:
                _client = null;
                _rtlSession = null;
                CancelTimer(ref _retuneTimer);
                CancelTimer(ref _receiverTimer);
                EndAudioSession();
                StopRigLink();
                StopWaterfall();
                StopPlayback();
                MeterDbm = null;
                State = closed.Error is null ? ConnectionState.Disconnected : ConnectionState.Failed;
                Error = closed.Error;
                UpdateMainAudio();
                Changed?.Invoke();
                MeterChanged?.Invoke();
                break;
        }
    }

    private void StartPlayback(double sampleRate)
    {
        StopPlayback();
        var player = new KiwiAudioPlayer(sampleRate, 0);
        var error = player.Start(AudioPlayback.ResolveOutputId(AppSettings.AudioOutputDeviceId));
        if (error is not null)
        {
            AppLog.Write($"kiwisdr: no audio output: {error}");
        }
        _player = player;
        _adjuster = new KiwiPlayoutAdjuster(sampleRate, KiwiAudioPlayer.TargetSeconds);
        ApplyVolume();
    }

    private void StopPlayback()
    {
        _adjuster = null;
        _player?.Dispose();
        _player = null;
    }

    // MARK: Tuning and audio

    private KiwiTuning CurrentTuning =>
        new(FrequencyHz, Mode, Passband.Low, Passband.High, Passband.CwShiftHz);

    /// The Kiwi's reported bandwidth (30 MHz until the waterfall says), or
    /// the RTL-SDR tuner's top.
    public int MaxFrequencyHz => IsRtl ? RtlFrequencyRange.Max : (int)Geometry.BandwidthHz;

    /// 10 kHz for a Kiwi, the tuner's bottom for an RTL-SDR.
    public int MinFrequencyHz => IsRtl ? RtlFrequencyRange.Min : FrequencyRange.Min;

    /// A frequency the window tuned to (entry, steppers). Clamped to the
    /// receiver's range.
    public void SetFrequency(int hz)
    {
        var clamped = Math.Min(Math.Max(hz, MinFrequencyHz), MaxFrequencyHz);
        if (clamped == FrequencyHz)
        {
            return;
        }
        ApplyTuning(clamped, null);
        WindowTuned();
    }

    /// The window's mode picker.
    public void SelectMode(KiwiSdrMode mode)
    {
        if (mode == Mode)
        {
            return;
        }
        ApplyTuning(null, mode);
        WindowTuned();
    }

    public void Step(int deltaHz) => SetFrequency(FrequencyHz + deltaHz);

    /// A DX spot's tag on the waterfall: the dial to hz, in mode when the
    /// spot says which (null = keep the mode). Like any window tune, the rig
    /// follows with Tune rig on.
    public void TuneToSpot(int hz, KiwiSdrMode? mode)
    {
        var clamped = Math.Min(Math.Max(hz, MinFrequencyHz), MaxFrequencyHz);
        KiwiSdrMode? changeMode = mode is { } m && m != Mode ? m : null;
        if (clamped == FrequencyHz && changeMode is null)
        {
            return;
        }
        ApplyTuning(clamped == FrequencyHz ? null : clamped, changeMode);
        WindowTuned();
    }

    /// A click on the waterfall: the dial goes there, snapped to the mode's
    /// step (the dial is the carrier, or the signal in CW).
    public void TuneToWaterfallHz(double hz)
    {
        double step = Mode.WaterfallStepHz();
        SetFrequency((int)(Math.Round(hz / step, MidpointRounding.AwayFromZero) * step));
    }

    /// One scroll-wheel step up (+1) or down (−1), landing on the step grid:
    /// from an off-grid frequency the first step snaps to it.
    public void ScrollStep(int direction)
    {
        if (direction == 0)
        {
            return;
        }
        var step = Mode.WaterfallStepHz();
        var ratio = (double)FrequencyHz / step;
        var baseHz = (int)(direction > 0 ? Math.Floor(ratio) : Math.Ceiling(ratio)) * step;
        SetFrequency(baseHz + direction * step);
    }

    /// Changes the Kiwi's tuning (null = keep) and sends it on the open
    /// socket, panning the waterfall only if the passband nears an edge.
    /// Doesn't touch the rig: WindowTuned does that for the window's own
    /// tunes, and Follow's must not echo back.
    private void ApplyTuning(int? frequencyHz, KiwiSdrMode? mode)
    {
        var changed = false;
        if (frequencyHz is { } hz && hz != FrequencyHz)
        {
            FrequencyHz = hz;
            if (IsRtl)
            {
                AppSettings.LocalSdr.RtlFrequencyHz = hz;
            }
            else
            {
                AppSettings.LocalSdr.FrequencyHz = hz;
            }
            _rig.Source.FrequencyChanged(hz);
            changed = true;
        }
        if (mode is { } newMode && newMode != Mode)
        {
            Mode = newMode;
            Passband = RigBand(_rigTarget, newMode) ?? SavedPassband(newMode);
            if (newMode != KiwiSdrMode.Wfm || IsRtl)
            {
                AppSettings.LocalSdr.Mode = newMode.RawValue();
            }
            changed = true;
        }
        if (!changed)
        {
            return;
        }
        AppSettings.SaveLocalSdr();
        Retune();
        KeepPassbandVisible();
        _rig.Source.ModeChanged(Mode);
        CheckRecordingSplit();
        Changed?.Invoke();
    }

    /// Retunes the open socket ("SET mod=… freq=…"), no reconnect. At most
    /// every 50 ms (a drag asks for one per mouse event), the last one always
    /// going out.
    private void Retune()
    {
        if (_client is null)
        {
            return;
        }
        var elapsed = DateTime.UtcNow - _lastRetune;
        if (elapsed >= RetuneInterval)
        {
            CancelTimer(ref _retuneTimer);
            SendRetune();
        }
        else if (_retuneTimer is null)
        {
            _retuneTimer = OneShot(RetuneInterval - elapsed, () =>
            {
                _retuneTimer = null;
                SendRetune();
            });
        }
    }

    private void SendRetune()
    {
        if (_client is null)
        {
            return;
        }
        _lastRetune = DateTime.UtcNow;
        _client.Tune(CurrentTuning);
    }

    // MARK: Receiver controls

    /// A change from the Receiver section: saved at once, and sent at most
    /// every 100 ms so a dragged slider doesn't flood the socket.
    public void UpdateReceiver(Func<KiwiReceiverSettings, KiwiReceiverSettings> change)
    {
        var updated = change(Receiver).Clamped();
        if (updated == Receiver)
        {
            return;
        }
        Receiver = updated;
        AppSettings.LocalSdr.Receiver = updated;
        AppSettings.SaveLocalSdr();
        Changed?.Invoke();
        if (_client is null || _receiverTimer is not null)
        {
            return;
        }
        _receiverTimer = OneShot(TimeSpan.FromMilliseconds(100), () =>
        {
            _receiverTimer = null;
            _client?.SetReceiver(Receiver);
        });
    }

    // MARK: Passband

    public bool IsPassbandDefault => Passband == KiwiPassband.DefaultFor(Mode);

    /// A drag of one edge on the waterfall; hz is where the mouse is.
    public void DragPassbandEdge(KiwiPassband.Edge edge, double waterfallHz)
    {
        StopFollowingWidth();
        SetPassband(Passband.Dragging(edge, waterfallHz - FrequencyHz, Mode));
    }

    public void ResetPassband()
    {
        StopFollowingWidth();
        SetPassband(KiwiPassband.DefaultFor(Mode));
        KeepPassbandVisible();
    }

    private void SetPassband(KiwiPassband passband)
    {
        if (passband == Passband)
        {
            return;
        }
        Passband = passband;
        AppSettings.LocalSdr.Passbands[Mode.RawValue()] = [passband.Low, passband.High];
        AppSettings.SaveLocalSdr();
        Retune();
        Changed?.Invoke();
    }

    private static KiwiPassband SavedPassband(KiwiSdrMode mode)
    {
        if (AppSettings.LocalSdr.Passbands.TryGetValue(mode.RawValue(), out var saved) && saved.Length == 2)
        {
            var band = new KiwiPassband(saved[0], saved[1]);
            if (band.IsValid(mode))
            {
                return band;
            }
        }
        return KiwiPassband.DefaultFor(mode);
    }

    public void ToggleMuted()
    {
        IsMuted = !IsMuted;
        AppSettings.LocalSdr.Muted = IsMuted;
        AppSettings.SaveLocalSdr();
        ApplyVolume();
        Changed?.Invoke();
    }

    /// Mute is volume 0, so the player keeps its buffer and unmuting is
    /// immediate. Mute on TX the same way, without touching IsMuted.
    private void ApplyVolume()
    {
        var silent = IsMuted || (MuteOnTransmit && _isTransmitting);
        if (_player is not null)
        {
            _player.Volume = silent ? 0 : (float)_volume;
        }
        UpdateMainAudio();
    }

    /// The receiver whose playback this SDR has muted, null if none.
    private FilterSide? _mutedSide;

    /// While the SDR is audible (connected, not muted here), the followed
    /// receiver's playback is muted, and given back once it isn't or another
    /// receiver is followed.
    private void UpdateMainAudio()
    {
        var audible = State == ConnectionState.Connected && !IsMuted;
        FilterSide? want = audible ? FollowedSide ?? FilterSide.Main : null;
        if (want == _mutedSide)
        {
            return;
        }
        if (_mutedSide is { } old)
        {
            _rig.SetAudioActive(false, old);
        }
        _mutedSide = want;
        if (want is { } side)
        {
            _rig.SetAudioActive(true, side);
        }
    }

    // MARK: Follow width

    /// The Follow width toggle.
    public void SetFollowRigWidth(bool on)
    {
        if (on == _followRigWidth)
        {
            return;
        }
        _followRigWidth = on;
        AppSettings.LocalSdr.FollowRigWidth = on;
        AppSettings.SaveLocalSdr();
        if (on && _rigTarget is { } target)
        {
            ApplyRigWidth(target);
        }
        else if (!on)
        {
            RestoreSavedPassband();
        }
        Changed?.Invoke();
    }

    /// A manual drag or Reset takes the passband back from the rig.
    private void StopFollowingWidth()
    {
        if (_followRigWidth)
        {
            _followRigWidth = false;
            AppSettings.LocalSdr.FollowRigWidth = false;
            AppSettings.SaveLocalSdr();
        }
    }

    /// MAIN's filter as a passband, if it's being followed and applies to "mode".
    private KiwiPassband? RigBand(RigTarget? target, KiwiSdrMode mode) =>
        IsFollowingRigWidth && target is { } t && KiwiSdrModeExtensions.FromRigMode(t.Mode) == mode ? t.Filter : null;

    private void ApplyRigWidth(RigTarget target)
    {
        if (RigBand(target, Mode) is not { } band || band == Passband)
        {
            return;
        }
        AppLog.Write($"kiwisdr: rig link: passband {band.Low}…{band.High} from the rig");
        Passband = band;
        Retune();
        KeepPassbandVisible();
        Changed?.Invoke();
    }

    /// Following stopped: the mode's own passband again.
    private void RestoreSavedPassband()
    {
        var saved = SavedPassband(Mode);
        if (saved == Passband)
        {
            return;
        }
        Passband = saved;
        Retune();
        KeepPassbandVisible();
    }

    // MARK: Recording

    /// Record while connected; Stop saves the file.
    public void ToggleRecording()
    {
        if (IsRecording)
        {
            StopRecording();
        }
        else if (State == ConnectionState.Connected)
        {
            IsRecording = true;
            RecordingNote = null;
            BeginFile();
        }
        Changed?.Invoke();
    }

    private KiwiRecordingSplit.Tuning SplitTuning => new(FrequencyHz, Mode);

    private void BeginFile()
    {
        _recordingSplit = new KiwiRecordingSplit(SplitTuning);
        var receiver = IsRtl ? "RTL-SDR" : "KiwiSDR";
        var label = $"{Recordings.Label(FrequencyHz, Mode.Label())} {receiver}";
        var date = DateTime.Now;
        var path = Recordings.NewRecordingPath(label, date);
        for (var n = 2; File.Exists(path); n++)
        {
            path = Recordings.NewRecordingPath($"{label} {n}", date);
        }
        _recorder = new SdrAudioFileWriter(path, "kiwisdr-recording");
        SegmentStartedAt = date;
        AppLog.Write($"kiwisdr: recording to {Path.GetFileName(path)}");
    }

    /// Closes the current file (everything handed over is already written).
    private void FinishFile()
    {
        if (_recorder is not { } recorder)
        {
            return;
        }
        _recorder = null;
        if (recorder.Finish() is { } path)
        {
            AppLog.Write($"kiwisdr: saved {Path.GetFileName(path)}");
            RecordingNote = Loc.F("localSdr.recording.saved", Path.GetFileNameWithoutExtension(path));
        }
    }

    private void StopRecording()
    {
        if (!IsRecording)
        {
            return;
        }
        FinishFile();
        IsRecording = false;
        SegmentStartedAt = null;
        _recordingSplit = null;
        CancelTimer(ref _splitCheck);
    }

    /// After every tune, and again when a pending split has had time to
    /// settle: starts a new file once a retune has held.
    private void CheckRecordingSplit()
    {
        if (!IsRecording || _recordingSplit is not { } split)
        {
            return;
        }
        CancelTimer(ref _splitCheck);
        if (split.Update(SplitTuning, Now) is { } tuning)
        {
            AppLog.Write($"kiwisdr: recording: retuned to {tuning.FrequencyHz} Hz {tuning.Mode.Label()}, new file");
            FinishFile();
            BeginFile();
            return;
        }
        if (split.NextCheck is { } next)
        {
            _splitCheck = OneShot(TimeSpan.FromSeconds(Math.Max(0, next - Now) + 0.02), () =>
            {
                _splitCheck = null;
                CheckRecordingSplit();
                Changed?.Invoke();
            });
        }
    }

    /// The Kiwi's audio stopped (Disconnect, a dropped connection, the window
    /// closing): the recording is saved and the decoders told.
    private void EndAudioSession()
    {
        StopRecording();
        _audioSampleRate = null;
        _rig.Source.SessionEnded();
    }

    private static byte[] LittleEndianPcm(short[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        return BitConverter.IsLittleEndian ? bytes : bytes.Chunk(2).SelectMany(p => p.Reverse()).ToArray();
    }

    // MARK: Rig link

    /// MainWindow pushes the rig state after every poll (the Mac subscribes to
    /// hub.$rigState): the PTT at once, the frequency/mode debounced 400 ms.
    public void OnRigState()
    {
        if (!IsConnected)
        {
            return;
        }
        var snapshot = _rig.Current();
        UpdateTransmitting(snapshot);
        var pushed = snapshot;
        if (_lastPushed == pushed)
        {
            return;
        }
        _lastPushed = pushed;
        _followTimer?.Stop();
        _followTimer = OneShot(FollowDebounce, () =>
        {
            _followTimer = null;
            RigChanged();
        });
    }

    private void UpdateTransmitting(RigSnapshot snapshot)
    {
        if (_txHold is null)
        {
            _txHold = new TransmitHold(() => AppSettings.TransmitHoldSeconds);
            _txHold.Changed += ApplyVolume;
        }
        _txHold.Update(snapshot.Ptt, snapshot.TransmitsCw);
    }

    private void SubscribeToRig()
    {
        var snapshot = _rig.Current();
        UpdateTransmitting(snapshot);
        _lastPushed = snapshot;
        _rigTarget = TargetFor(snapshot);
        ApplyVolume();
    }

    private void StopRigLink()
    {
        if (IsFollowingRigWidth)
        {
            RestoreSavedPassband();
        }
        _followTimer?.Stop();
        _followTimer = null;
        _lastPushed = null;
        _rigTarget = null;
        _txHold?.Reset();
        CancelRigSend();
        CancelTimer(ref _pendingExpiry);
        _link.Reset();
        RigLinkNote = null;
        ApplyVolume();
    }

    /// The followed receiver's target (updating FollowedSide and the
    /// rig-audio mute when the side changes), null when SUB was picked and
    /// isn't receiving.
    private RigTarget? TargetFor(RigSnapshot rig)
    {
        var side = FollowSide.Resolved(rig, MinFrequencyHz, MaxFrequencyHz);
        if (side != FollowedSide)
        {
            FollowedSide = side;
            _link.Reset();
            ApplyVolume();
            Changed?.Invoke();
        }
        return side is { } s
            ? new RigTarget(s, (int)rig.ReceiverFrequencyHz(s), rig.ReceiverMode(s), _rig.RigFilter(s))
            : null;
    }

    /// The rig's frequency in the SDR's terms (the offset taken off).
    private int RigAsSdr(RigTarget target) => target.Frequency > 0 ? target.Frequency - RigOffsetHz : 0;

    /// A (debounced) rig change, or a new follow side: follow it if what's
    /// followed changed.
    private void RigChanged()
    {
        var rig = _rig.Current();
        if (TargetFor(rig) is not { } target)
        {
            _rigTarget = null;
            // Only when the rig says so: before its first read SUB just has
            // no frequency yet.
            if (FollowRig && IsConnected && (rig.SingleReceive == true || rig.SplitEnabled == true))
            {
                RigLinkNote = Loc.S("localSdr.rigLink.subNotReceiving");
                Changed?.Invoke();
            }
            else if (RigLinkNote is not null)
            {
                RigLinkNote = null;
                Changed?.Invoke();
            }
            return;
        }
        if (_rigTarget == target)
        {
            return;
        }
        _rigTarget = target;
        Follow(target);
    }

    private static string Mhz(double hz, int digits) =>
        (hz / 1e6).ToString("F" + digits, System.Globalization.CultureInfo.InvariantCulture);

    private void Follow(RigTarget target)
    {
        if (!FollowRig || !IsConnected)
        {
            return;
        }
        switch (_link.Follow(RigAsSdr(target), target.Mode, FrequencyHz, Mode, MaxFrequencyHz, Now, MinFrequencyHz))
        {
            case KiwiRigLink.FollowDecision.Tune tune:
                AppLog.Write($"kiwisdr: rig link: follow → Kiwi {tune.FrequencyHz} Hz {tune.Mode?.Label() ?? "-"}");
                RigLinkNote = null;
                ApplyTuning(tune.FrequencyHz, tune.Mode);
                ApplyRigWidth(target);
                break;
            case KiwiRigLink.FollowDecision.AlreadyThere:
                if (RigLinkNote is not null)
                {
                    RigLinkNote = null;
                    Changed?.Invoke();
                }
                ApplyRigWidth(target);
                break;
            case KiwiRigLink.FollowDecision.OutOfRange range:
                RigLinkNote = IsRtl
                    ? Loc.F("localSdr.rigLink.outOfTuningRange", Mhz(range.FrequencyHz, 3), Mhz(MinFrequencyHz, 0), Mhz(MaxFrequencyHz, 0))
                    : Loc.F("localSdr.rigLink.outOfRange", Mhz(range.FrequencyHz, 3), Mhz(MaxFrequencyHz, 0));
                Changed?.Invoke();
                break;
        }
    }

    private KiwiRigSnapshot RigSnapshotNow()
    {
        var rig = _rig.Current();
        var side = FollowedSide ?? FilterSide.Main;
        var hz = (int)rig.ReceiverFrequencyHz(side);
        return new KiwiRigSnapshot(_rig.Connected(), rig.Ptt, rig.ReceiverInMemoryMode(side),
                                   hz > 0 ? hz - RigOffsetHz : 0, rig.ReceiverMode(side));
    }

    /// A tune made in the window: to the rig too, if Tune rig is on.
    private void WindowTuned()
    {
        if (!TuneRig || !IsConnected || FollowedSide is null)
        {
            return;
        }
        switch (_link.WindowTuned(FrequencyHz, Mode, RigSnapshotNow(), Now))
        {
            case KiwiRigLink.TuneRigDecision.Send send:
                if (send.FrequencyHz is { } hz) { _queuedRigFrequency = hz; }
                if (send.Mode is { } mode) { _queuedRigMode = mode; }
                ScheduleRigSend();
                SchedulePendingExpiry();
                break;
            case KiwiRigLink.TuneRigDecision.Refused refused:
                NoteRefusal(refused.Reason);
                break;
        }
    }

    private void NoteRefusal(KiwiRigLink.Refusal refusal)
    {
        var reason = Loc.S(refusal switch
        {
            KiwiRigLink.Refusal.RigDisconnected => "localSdr.rigLink.refused.disconnected",
            KiwiRigLink.Refusal.NoRigFrequency => "localSdr.rigLink.refused.noFrequency",
            KiwiRigLink.Refusal.Transmitting => "localSdr.rigLink.refused.transmitting",
            _ => "localSdr.rigLink.refused.memory",
        });
        RigLinkNote = Loc.F("localSdr.rigLink.refused", reason, DateTime.Now.ToLongTimeString());
        Changed?.Invoke();
    }

    /// At most one rig tune every 100 ms, the last always going out.
    private void ScheduleRigSend()
    {
        var elapsed = DateTime.UtcNow - _lastRigSend;
        if (elapsed >= RigSendInterval)
        {
            CancelTimer(ref _rigSendTimer);
            SendQueuedRigTune();
        }
        else if (_rigSendTimer is null)
        {
            _rigSendTimer = OneShot(RigSendInterval - elapsed, () =>
            {
                _rigSendTimer = null;
                SendQueuedRigTune();
            });
        }
    }

    private void SendQueuedRigTune()
    {
        var hz = _queuedRigFrequency;
        var mode = _queuedRigMode;
        _queuedRigFrequency = null;
        _queuedRigMode = null;
        if (hz is null && mode is null)
        {
            return;
        }
        // The rig may have started transmitting (etc.) since the tune.
        if (KiwiRigLink.RefusalFor(RigSnapshotNow()) is { } refusal)
        {
            _link.Reset();
            NoteRefusal(refusal);
            return;
        }
        _lastRigSend = DateTime.UtcNow;
        AppLog.Write($"kiwisdr: rig link: Kiwi → rig {hz ?? 0} Hz {mode?.DisplayName() ?? "-"}");
        if (RigLinkNote is not null)
        {
            RigLinkNote = null;
            Changed?.Invoke();
        }
        if (FollowedSide is not { } side)
        {
            return;
        }
        _rig.Tune(side, hz is { } h ? h + RigOffsetHz : null, mode);
    }

    private void CancelRigSend()
    {
        CancelTimer(ref _rigSendTimer);
        _queuedRigFrequency = null;
        _queuedRigMode = null;
    }

    /// If the rig never shows the window's tune (rejected, link lost), follow
    /// its actual state again once the grace period is over.
    private void SchedulePendingExpiry()
    {
        CancelTimer(ref _pendingExpiry);
        _pendingExpiry = OneShot(TimeSpan.FromSeconds(KiwiRigLink.RigTuneGrace + 0.1), () =>
        {
            _pendingExpiry = null;
            if (_link.ExpirePending(Now) && _rigTarget is { } target)
            {
                Follow(target);
            }
        });
    }

    // MARK: Waterfall

    /// The demodulated passband in absolute Hz.
    public (double Low, double High) PassbandHz
    {
        get
        {
            var tuning = CurrentTuning;
            double carrier = tuning.CarrierHz;
            return (carrier + tuning.LowCut, carrier + tuning.HighCut);
        }
    }

    private double PassbandCentreHz => (PassbandHz.Low + PassbandHz.High) / 2;

    public bool CanZoomIn => (View?.Zoom ?? int.MaxValue) < Geometry.ZoomMax;
    public bool CanZoomOut => (View?.Zoom ?? 0) > Geometry.ZoomMin;

    private void StartWaterfall()
    {
        StopWaterfall();
        ISdrWaterfallStream client = _rtlSession is { } rtl
            ? rtl.MakeWaterfall()
            : new KiwiWaterfallClient(_connectedHost, _passwordInUse, _timestamp, _identUser);
        _waterfallClient = client;
        Waterfall = WaterfallState.Connecting;
        ResetPicture();
        _ = PumpWaterfallAsync(client, _session);
        client.Start();
    }

    private void StopWaterfall()
    {
        DxLabels.Clear();
        _waterfallClient?.Stop();
        _waterfallClient = null;
        CancelTimer(ref _viewTimer);
        View = null;
        Waterfall = WaterfallState.Off;
        ResetPicture();
    }

    private async Task PumpWaterfallAsync(ISdrWaterfallStream client, int session)
    {
        try
        {
            await foreach (var kiwiEvent in client.Events.ReadAllAsync())
            {
                if (_waterfallClient != client || session != _session)
                {
                    return;
                }
                switch (kiwiEvent)
                {
                    case KiwiWaterfallEvent.Ready ready:
                        AppLog.Write("kiwisdr: waterfall running");
                        ConfigurePicture(ready.Geometry, ready.Cal);
                        Waterfall = WaterfallState.Running;
                        var zoom = ready.Geometry.ClampZoom(_preferredZoom);
                        RequestView(new WaterfallView(ready.Geometry.Start(PassbandCentreHz, zoom), zoom));
                        Changed?.Invoke();
                        break;
                    case KiwiWaterfallEvent.Row row:
                        // The waterfall holds still while the rig transmits;
                        // the spectrum scope carries on.
                        AddRow(row.Frame, _rig.Connected() && _isTransmitting && AppSettings.PauseWaterfallOnTransmit);
                        break;
                    case KiwiWaterfallEvent.DxLabels dx:
                        DxLabels.Receive(dx.Payload);
                        break;
                    case KiwiWaterfallEvent.DxStale:
                        DxLabels.MarkStale();
                        break;
                    case KiwiWaterfallEvent.Closed closed:
                        DxLabels.Clear();
                        // The audio carries on: only the waterfall stopped.
                        _waterfallClient = null;
                        View = null;
                        CancelTimer(ref _viewTimer);
                        Waterfall = closed.Error is null ? WaterfallState.Off : WaterfallState.Failed;
                        WaterfallError = closed.Error;
                        Changed?.Invoke();
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"kiwisdr: waterfall loop failed: {ex.Message}");
        }
    }

    public const int HistoryRows = 300;

    private void ConfigurePicture(KiwiWaterfallGeometry geometry, int cal)
    {
        Geometry = geometry;
        _cal = cal;
        Bitmap = new KiwiWaterfallBitmap(geometry.FftSize, HistoryRows, BlankColor);
        Levels = new KiwiWaterfallLevels(geometry.FftSize, HistoryRows);
        _anchor = null;
        _autoRange.Reset();
        Scope.Reset();
        PicturePosition = null;
    }

    private void ResetPicture()
    {
        // An RTL-SDR's geometry mustn't set the next Kiwi session's range.
        Geometry = new();
        Bitmap = null;
        Levels = null;
        _anchor = null;
        _autoRange.Reset();
        Scope.Reset();
        PicturePosition = null;
        PictureChanged?.Invoke();
    }

    private static uint BlankColor => WaterfallPalette.Packed(0);

    private void AddRow(KiwiWaterfallFrame row, bool holdsHistory)
    {
        if (Bitmap is not { } bitmap || row.Bins.Length != Geometry.FftSize || row.Zoom > Geometry.ZoomMax)
        {
            return;
        }
        var position = (row.XBin, row.Zoom);
        switch (KiwiWaterfallPlacement.Place(position, _anchor, Geometry))
        {
            case KiwiWaterfallPlacement.Shift shift:
                bitmap.Shift(shift.Bins);
                Levels?.Shift(shift.Bins);
                break;
            case KiwiWaterfallPlacement.Rezoom:
                if (_anchor is { } anchor)
                {
                    var map = KiwiWaterfallPlacement.ColumnMap(anchor, position, Geometry);
                    bitmap.Remap(map);
                    Levels?.Remap(map);
                }
                break;
        }
        _anchor = position;
        // Not while held: our own transmission would rescale everything.
        if ((!holdsHistory || !_autoRange.IsSettled) && _autoRange.Add(row.Bins, _cal))
        {
            _colors = BuildColors(_autoRange, _cal);
            PaletteSteps = _autoRange.PaletteSteps(_cal);
        }
        Scope.Add(row.Bins, row.XBin, row.Zoom, _cal);
        // Held, the waterfall and 3D view take no new row, but they still
        // follow a pan or zoom.
        if (!holdsHistory)
        {
            bitmap.Append(row.Bins, _colors);
            Levels?.Append(row.Bins);
        }
        PicturePosition = new WaterfallView(row.XBin, row.Zoom);
        PictureChanged?.Invoke();
    }

    private static uint[] BuildColors(KiwiWaterfallAutoRange? range, int cal)
    {
        var colors = new uint[256];
        var steps = range?.PaletteSteps(cal);
        for (var value = 0; value < 256; value++)
        {
            colors[value] = WaterfallPalette.Packed(steps?[value] ?? 0);
        }
        return colors;
    }

    /// Pans only when the passband is near or past an edge of the span.
    private void KeepPassbandVisible()
    {
        if (View is not { } view)
        {
            return;
        }
        var band = PassbandHz;
        if (Geometry.StartKeeping(band.Low, band.High, view.Start, view.Zoom) is { } start)
        {
            RequestView(new WaterfallView(start, view.Zoom));
        }
    }

    /// Zooms one step, centred on the passband (the Kiwi page's rule), or on
    /// the middle of the span when the passband is out of view.
    public void Zoom(int delta)
    {
        if (View is not { } view)
        {
            return;
        }
        var zoom = Geometry.ClampZoom(view.Zoom + delta);
        if (zoom == view.Zoom)
        {
            return;
        }
        var band = PassbandHz;
        var visible = Geometry.StartKeeping(band.Low, band.High, view.Start, view.Zoom, 0) is null;
        var centre = visible
            ? PassbandCentreHz
            : Geometry.HzAtColumn(Geometry.FftSize / 2.0, view.Start, view.Zoom);
        _preferredZoom = zoom;
        AppSettings.LocalSdr.WaterfallZoom = zoom;
        AppSettings.SaveLocalSdr();
        RequestView(new WaterfallView(Geometry.Start(centre, zoom), zoom));
    }

    /// A drag: the new left edge (clamped to the band and a whole bin).
    public void Pan(int start)
    {
        if (View is not { } view)
        {
            return;
        }
        var clamped = Geometry.ClampStart(start, view.Zoom);
        if (clamped != view.Start)
        {
            RequestView(new WaterfallView(clamped, view.Zoom));
        }
    }

    /// Publishes the view at once and sends it at most every 60 ms (a drag
    /// asks for one per mouse event), the last one always going out.
    private void RequestView(WaterfallView view)
    {
        View = view;
        Changed?.Invoke();
        if (_waterfallClient is null)
        {
            return;
        }
        var elapsed = DateTime.UtcNow - _lastViewSend;
        if (elapsed >= ViewInterval)
        {
            CancelTimer(ref _viewTimer);
            SendView();
        }
        else if (_viewTimer is null)
        {
            _viewTimer = OneShot(ViewInterval - elapsed, () =>
            {
                _viewTimer = null;
                SendView();
            });
        }
    }

    private void SendView()
    {
        if (_waterfallClient is { } client && View is { } view)
        {
            _lastViewSend = DateTime.UtcNow;
            client.SetView(view.Zoom, view.Start);
        }
    }

    // MARK: Timers

    private DispatcherQueueTimer OneShot(TimeSpan delay, Action action)
    {
        var timer = _dispatcher.CreateTimer();
        timer.Interval = delay < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : delay;
        timer.IsRepeating = false;
        timer.Tick += (t, _) =>
        {
            t.Stop();
            action();
        };
        timer.Start();
        return timer;
    }

    private static void CancelTimer(ref DispatcherQueueTimer? timer)
    {
        timer?.Stop();
        timer = null;
    }
}
