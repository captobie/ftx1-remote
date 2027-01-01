namespace FTX1RemoteWindows.Services.CwKey;

/// The sidetone for a key interface that has none of its own.
public interface ICwSidetone
{
    /// From any thread; heard at once.
    void SetKey(bool down);
    void SetPitch(int hz);
    /// 0…1.
    void SetLevel(double level);
    /// Called again every 2 s while wanted, to follow a changed or re-plugged output.
    void SetRunning(bool running);
}

/// What the controller needs from the app it runs in.
public sealed class CwKeyControllerOptions
{
    public required CwKeySettings Settings { get; init; }
    public required Action SaveSettings { get; init; }
    /// Runs an action on the UI thread, later.
    public required Action<Action> Post { get; init; }
    public required ICwMidiInput Midi { get; init; }
    public required Func<string, ICwSerialPort> MakeSerialPort { get; init; }
    public required ICwSidetone Sidetone { get; init; }
    /// Local mode's keyer on this computer's port; null = this app has no Local mode.
    public Func<string, CwKeyingLine, bool, ICwKeyer>? MakeKeyer { get; init; }
    /// Local mode's keying port where the app finds it itself; null = the operator's
    /// choice in the settings.
    public Func<string>? KeyingPort { get; init; }
    /// Local mode's rigctld port, never to be keyed.
    public Func<string> CatPort { get; init; } = () => "";
}

/// Tools → CW Key (the Mac's StraightKeyController): owns the key sources and
/// the driver — CwKeyingDriver in Local mode, CwRemoteKeyingDriver (keying on
/// the Pi, or through a hub) in Remote and Hub mode — feeds the driver the transmit gate, pushes the paddle
/// keyer's settings to the interface, and publishes what the window shows.
/// Arming is never remembered. Everything here runs on the UI thread.
public sealed class CwKeyController
{
    private readonly CwKeyControllerOptions _options;
    private readonly SerialCwKeySource _serialSource;
    private readonly CwMidiKeySource _midiSource;
    /// Whichever of the two is picked; what the driver reads.
    private readonly CwSelectableKeySource _source;
    private readonly ICwSidetone _sidetone;
    private readonly Timer _sidetoneTimer;

    private ICwKeyingDriver? _driver;
    private CwRemoteKeyingDriver? _remoteDriver;
    private string _host = "";
    private int _port = CwRemoteKeyingDriver.DefaultPort;
    private int _generation;
    private bool _started;
    private bool _shutDown;
    /// When keyer commands last went out, so a device that keeps reporting
    /// something else (an old sketch, a speed pot) isn't flooded.
    private long _lastKeyerSync = long.MinValue;
    private bool _keyerSyncRetryPending;

    public CwKeySnapshot Snapshot { get; private set; } = new();
    /// Why the last arm was refused before reaching the driver.
    public string? ArmRefusal { get; private set; }
    /// What blocks keying on the app's side (rig link, Enable Transmit, band,
    /// license privileges) — null when keying may go ahead.
    public string? BlockReason { get; private set; }
    /// Shown, not enforced: the transmitting side isn't in CW.
    public string? ModeWarning { get; private set; }
    /// The rig's keyer speed ("KS"), for Follow rig.
    public int? RigKeyerWpm { get; private set; }

    public event Action? Changed;

    public bool IsRemote { get; private set; }
    /// Remote, but by way of a hub.
    public bool IsThroughHub { get; private set; }
    public string PiKeyerAddress => $"{_host}:{_port}";
    public CwKeySettings Settings => _options.Settings;
    public IReadOnlyList<string> MidiDevices() => _options.Midi.Devices();

    public CwKeyController(CwKeyControllerOptions options)
    {
        _options = options;
        _sidetone = options.Sidetone;
        _sidetone.SetLevel(Settings.SidetoneLevel);
        _serialSource = new SerialCwKeySource(Settings.InterfacePort, options.MakeSerialPort);
        _midiSource = new CwMidiKeySource(options.Midi, Settings.MidiDevice, down => _sidetone.SetKey(down));
        _midiSource.SetKeyType(Settings.KeyType);
        _source = new CwSelectableKeySource([_serialSource, _midiSource], Settings.UseMidi ? 1 : 0);
        // A changed or re-plugged output device.
        _sidetoneTimer = new Timer(_ => options.Post(UpdateSidetone));
    }

    /// The connection mode and Pi host, which pick the driver. A change
    /// replaces it (disarmed).
    public void Configure(bool remote, string host, int port = CwRemoteKeyingDriver.DefaultPort, bool throughHub = false)
    {
        throughHub &= remote;
        if (_shutDown || (_driver is not null && remote == IsRemote && throughHub == IsThroughHub && (!remote || (host == _host && port == _port))))
        {
            return;
        }
        _driver?.Shutdown();
        IsRemote = remote;
        IsThroughHub = throughHub;
        _host = host;
        _port = port;
        var generation = ++_generation;
        void OnSnapshot(CwKeySnapshot snapshot) => _options.Post(() =>
        {
            if (generation == _generation)
            {
                SnapshotChanged(snapshot);
            }
        });
        if (remote)
        {
            _remoteDriver = new CwRemoteKeyingDriver(_source, host, Environment.MachineName, RemoteSettings(), OnSnapshot, port, throughHub);
            _driver = _remoteDriver;
        }
        else
        {
            _remoteDriver = null;
            _driver = new CwKeyingDriver(_source, () =>
            {
                var keyingPort = KeyingPort;
                return keyingPort.Length == 0 ? null : _options.MakeKeyer?.Invoke(keyingPort, Settings.KeyingLine, Settings.InvertedPolarity);
            }, OnSnapshot, new CwStraightKeyEngine(Settings.PlayoutDelayMs / 1000.0, maxKeyDown: Settings.MaxKeyDownSeconds));
        }
        Snapshot = new CwKeySnapshot();
        _driver.SetBlockReason(BlockReason);
        if (_started)
        {
            _driver.Start();
        }
        Changed?.Invoke();
    }

    public void Start()
    {
        if (_started || _shutDown)
        {
            return;
        }
        _started = true;
        _driver?.Start();
        _sidetoneTimer.Change(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    /// App close: unkeys and closes the ports before returning.
    public void Shutdown()
    {
        if (_shutDown)
        {
            return;
        }
        _shutDown = true;
        _sidetoneTimer.Dispose();
        _driver?.Shutdown();
        _driver = null;
        _midiSource.Dispose();
        _sidetone.SetRunning(false);
    }

    /// The rig's side of things, after every poll.
    public void RigChanged(string? blockReason, string? modeWarning, int? pitchHz, int? keyerWpm)
    {
        _sidetone.SetPitch(pitchHz ?? 700);
        var changed = false;
        if (blockReason != BlockReason)
        {
            BlockReason = blockReason;
            _driver?.SetBlockReason(blockReason);
            changed = true;
        }
        if (modeWarning != ModeWarning)
        {
            ModeWarning = modeWarning;
            changed = true;
        }
        if (keyerWpm != RigKeyerWpm)
        {
            RigKeyerWpm = keyerWpm;
            changed = true;
            if (Settings.KeyerFollowsRig)
            {
                SyncKeyerSettings();
            }
        }
        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// The Armed switch.
    public void SetArmed(bool armed)
    {
        ArmRefusal = armed ? ArmRefusalReason() : null;
        if (ArmRefusal is null)
        {
            AppLog.Write($"cw-key: {(armed ? "arm" : "disarm")} requested");
            _driver?.SetArmed(armed);
        }
        Changed?.Invoke();
    }

    /// The speed the interface should run at: the rig's while following
    /// (clamped to the sketch's 5–50), else the stepper's.
    public int EffectiveKeyerWpm => Settings.KeyerFollowsRig && RigKeyerWpm is { } rig
        ? Math.Clamp(rig, 5, 50) : Settings.KeyerWpm;

    private string KeyingPort => _options.KeyingPort?.Invoke() ?? Settings.KeyingPort;

    private string? ArmRefusalReason()
    {
        if (!Settings.UseMidi && Settings.InterfacePort.Length == 0)
        {
            return Loc.S("straightKeyController.pickTheKeyInterfaces");
        }
        if (IsRemote)
        {
            return null;   // the keying port is the Pi's
        }
        var keyingPort = KeyingPort;
        if (keyingPort.Length == 0)
        {
            return Loc.S("straightKeyController.pickTheRigsKeying");
        }
        if (SameDevice(keyingPort, _options.CatPort()))
        {
            return Loc.F("straightKeyController.isRigctldsPortPick", keyingPort);
        }
        if (!Settings.UseMidi && SameDevice(keyingPort, Settings.InterfacePort))
        {
            return Loc.S("straightKeyController.theKeyingPortCant");
        }
        return null;
    }

    private static bool SameDevice(string a, string b)
    {
        static string Normalized(string port) => port.Trim().Replace(@"\\.\", "").TrimEnd(':');
        return a.Length > 0 && b.Length > 0 && string.Equals(Normalized(a), Normalized(b), StringComparison.OrdinalIgnoreCase);
    }

    // Settings, as the window changes them.

    public void SetInterfacePort(string port)
    {
        if (port == Settings.InterfacePort)
        {
            return;
        }
        Save(data => data.InterfacePort = port);
        _serialSource.SetPath(port);   // reopens by itself once started
    }

    public void SetUseMidi(bool midi)
    {
        if (midi == Settings.UseMidi)
        {
            return;
        }
        Save(data => data.UseMidi = midi);
        DisarmForSettingsChange();
        _lastKeyerSync = long.MinValue;
        _source.Select(midi ? 1 : 0);
        UpdateSidetone();
    }

    public void SetMidiDevice(string name)
    {
        if (name == Settings.MidiDevice)
        {
            return;
        }
        Save(data => data.MidiDevice = name);
        DisarmForSettingsChange();
        _midiSource.SetDevice(name);
    }

    public void SetKeyType(CwKeyType type)
    {
        if (type == Settings.KeyType)
        {
            return;
        }
        Save(data => data.KeyType = type);
        DisarmForSettingsChange();
        _midiSource.SetKeyType(type);
    }

    public void SetSidetoneLevel(double level)
    {
        Save(data => data.SidetoneLevel = level);
        _sidetone.SetLevel(level);
    }

    /// A different port, line or polarity applies at the next arm; never swap
    /// the keyer under a live line.
    public void SetKeying(Action<CwKeySettings> change)
    {
        Save(change);
        _remoteDriver?.SetSettings(RemoteSettings());
        DisarmForSettingsChange();
    }

    public void SetTiming(Action<CwKeySettings> change)
    {
        Save(change);
        if (_remoteDriver is not null)
        {
            _remoteDriver.SetSettings(RemoteSettings());
        }
        else
        {
            _driver?.SetPlayoutDelay(Settings.PlayoutDelayMs / 1000.0);
            _driver?.SetMaxKeyDown(Settings.MaxKeyDownSeconds);
        }
        Changed?.Invoke();
    }

    public void SetKeyer(Action<CwKeySettings> change)
    {
        Save(change);
        _lastKeyerSync = long.MinValue;   // the operator's change goes out at once
        SyncKeyerSettings();
        UpdateSidetone();
        Changed?.Invoke();
    }

    private void Save(Action<CwKeySettings> change)
    {
        change(Settings);
        _options.SaveSettings();
    }

    private CwRemoteSettings RemoteSettings() => new(
        Settings.KeyingLine, Settings.InvertedPolarity,
        Settings.RemotePlayoutDelayMs / 1000.0, Settings.RemoteHeartbeatTimeoutMs / 1000.0,
        Settings.MaxKeyDownSeconds);

    private void DisarmForSettingsChange()
    {
        _sidetone.SetKey(false);
        if (Snapshot.Armed)
        {
            _driver?.SetArmed(false);
            ArmRefusal = Loc.S("straightKeyController.disarmedKeyingSettingsChanged");
        }
        Changed?.Invoke();
    }

    private void SnapshotChanged(CwKeySnapshot snapshot)
    {
        var previous = Snapshot;
        Snapshot = snapshot;
        if (snapshot.Link != previous.Link || snapshot.DeviceStatus != previous.DeviceStatus)
        {
            SyncKeyerSettings();
            UpdateSidetone();
        }
        Changed?.Invoke();
    }

    /// The PC's sidetone runs while a MIDI key is connected and wants it
    /// (armed or not, for practice); the Arduino has its own.
    private void UpdateSidetone()
    {
        var wanted = !_shutDown && Settings.UseMidi && Settings.SidetoneOn && Snapshot.Link.IsConnected;
        if (!wanted)
        {
            _sidetone.SetKey(false);
        }
        _sidetone.SetRunning(wanted);
    }

    /// Sends the keyer settings the interface doesn't report yet: on connect,
    /// on every "S" line (the sketch sends one at boot and after every
    /// command) and on a change here. This PC's settings win.
    private void SyncKeyerSettings()
    {
        if (!Snapshot.Link.IsConnected)
        {
            return;
        }
        var status = Snapshot.DeviceStatus;
        var commands = new List<string>();
        if (status?.Wpm != EffectiveKeyerWpm) commands.Add($"W{EffectiveKeyerWpm}");
        if (status?.IambicModeB != Settings.IambicModeB) commands.Add(Settings.IambicModeB ? "MB" : "MA");
        if (status?.PaddleReversed != Settings.PaddleReversed) commands.Add(Settings.PaddleReversed ? "R1" : "R0");
        if (status?.SidetoneOn != Settings.SidetoneOn) commands.Add(Settings.SidetoneOn ? "T1" : "T0");
        if (commands.Count == 0)
        {
            return;
        }
        if (_lastKeyerSync != long.MinValue && Environment.TickCount64 - _lastKeyerSync < 1000)
        {
            // The "S" lines answering the last batch are still arriving.
            if (!_keyerSyncRetryPending)
            {
                _keyerSyncRetryPending = true;
                _ = Task.Delay(1000).ContinueWith(_ => _options.Post(() =>
                {
                    _keyerSyncRetryPending = false;
                    SyncKeyerSettings();
                }));
            }
            return;
        }
        _lastKeyerSync = Environment.TickCount64;
        AppLog.Write($"cw-key: keyer settings: {string.Join(' ', commands)}");
        foreach (var command in commands)
        {
            if (Settings.UseMidi)
            {
                _midiSource.Send(command);
            }
            else
            {
                _serialSource.Send(command);
            }
        }
    }
}
