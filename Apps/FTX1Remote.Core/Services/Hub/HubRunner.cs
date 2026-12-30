using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services.Hub;

/// For the tests: other ports, and nothing on the network.
public sealed record HubRunnerOptions
{
    public int RigctldPort { get; init; } = 4532;
    public int AudioPort { get; init; } = RemoteAudioStreamClient.DefaultPort;
    public int CwKeyPort { get; init; } = CwKey.CwRemoteKeyingDriver.DefaultPort;
    /// The key at this computer (HubSettings.CwKey); null = ALSA's.
    public Func<CwKey.ICwMidiInput>? Midi { get; init; }
    public TimeSpan? LocalKeyIdle { get; init; }
    public bool LoopbackOnly { get; init; }
    public bool TransmitEnabledAtStart { get; init; }
    public Func<ITxAudioSink?>? OpenTransmitSink { get; init; }
    public TimeSpan ConnectRetry { get; init; } = TimeSpan.FromSeconds(5);
}

/// The headless hub (docs/linux-port.md, "Phase 2 design"): a RigSession and a
/// HubHost on a thread of their own, and what the Windows app's window does
/// around them. Connects to the rig by itself, for as long as it takes, and
/// ends everything it keyed before it stops.
public sealed class HubRunner : IAsyncDisposable
{
    /// Hamlib's number for the FTX-1.
    private const int RigModel = RigConnection.RigModel;
    private const int AprsToleranceHz = 5_000;
    private const int AprsHistoryLimit = 1_000;

    private readonly HubSettings _settings;
    private readonly string _folder;
    private readonly HubRunnerOptions _options;
    private readonly SingleThreadContext _context = new("hub");
    private readonly CancellationTokenSource _stopping = new();
    private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _connecting = Task.CompletedTask;
    private Task? _stopped;

    private RigSession _session = null!;
    private HubHost _hub = null!;
    private AprsReceiver _aprs = null!;
    private WpsdFollower _wpsd = null!;
    private MemoryListStore _memoryList = null!;
    private HubLocalKey? _localKey;
    /// Off after every start: nobody sits next to this hub, so a restart
    /// mustn't leave it ready to transmit (user decision, 2026-12-28).
    private bool _transmitEnabled;

    private RemoteAudioStreamClient? _audio;
    private Task _audioChange = Task.CompletedTask;
    /// Which channel is MAIN, for the audio thread.
    private volatile bool _swapped;

    /// <param name="folder">Where it keeps the memory list, the APRS history,
    /// the swap state and the marker.</param>
    public HubRunner(HubSettings settings, string folder, HubRunnerOptions? options = null)
    {
        _settings = settings;
        _folder = folder;
        _options = options ?? new HubRunnerOptions();
        _transmitEnabled = _options.TransmitEnabledAtStart;
    }

    /// The first connection is up and its first poll done.
    public Task Connected => _connected.Task;

    private string SwapFile => Path.Combine(_folder, "audio-swapped");
    /// Exists while something may be keyed. Found at a start, the last run
    /// ended without unkeying.
    private string KeyedFile => Path.Combine(_folder, "keyed");

    /// Listens for clients, then goes on connecting to the rig on its own.
    /// Throws when it can't listen.
    public Task StartAsync() => _context.InvokeAsync(async () =>
    {
        Directory.CreateDirectory(_folder);
        _swapped = File.Exists(SwapFile);
        _session = new RigSession(new RigSessionOptions
        {
            PollIntervalMs = () => _settings.PollIntervalMs,
            SlowPollEvery = () => _settings.SlowPollEvery,
            TransmitEnabled = () => _transmitEnabled,
        }, _swapped)
        {
            Privileges = _settings.LicensePrivileges(),
        };
        _session.Message += LogMessage;
        _session.SwapTracker.Changed += SaveSwap;
        _session.Changed += OnRigChanged;
        _memoryList = new MemoryListStore(Path.Combine(_folder, "memory-channels.json"));
        var aprsStore = new AprsStore(Path.Combine(_folder, "aprs-history.json"), () => AprsHistoryLimit, () => AprsHistoryLimit);
        _aprs = new AprsReceiver(_session, aprsStore, hz => _settings.AprsDecode && hz is { } f and > 0
            && Math.Abs(f - _settings.AprsFrequencyHz) <= AprsToleranceHz);
        _wpsd = new WpsdFollower(_session, () => _settings.WpsdHost, () => TimeSpan.FromSeconds(1), () => TimeSpan.FromSeconds(30));
        _hub = new HubHost(_session, new HubServer(_settings.Port, _options.LoopbackOnly, _settings.IsTailscaleOnly()), _memoryList, aprsStore,
            new HubHostOptions
            {
                SetTransmitEnabledAsync = SetTransmitEnabledAsync,
                OpenTransmitSink = _options.OpenTransmitSink ?? OpenTransmitSink,
                AprsTags = () => _aprs.Tags,
                KeyingChanged = MarkKeyed,
                CwKeyingService = () => (_settings.RigHost, _options.CwKeyPort),
                Unattended = true,
                // Without a window to warn in: only in CW.
                CwKeyGate = reason => _localKey?.Update(_transmitEnabled, reason ?? (_session.TransmitsCw ? null : "The radio isn't transmitting in CW"),
                    _session.State.CwSpeedWpm),
            });
        if (_settings.CwKey.Length > 0)
        {
            _localKey = new HubLocalKey(_settings, _options.Midi?.Invoke() ?? new CwKey.AlsaMidiInput(), _options.CwKeyPort, _options.LocalKeyIdle);
            _session.HubWantsKeyerReads = () => true;   // its speed
        }
        _hub.Message += LogMessage;
        _hub.Server.StatusChanged += () => _context.Post(_ => UpdateAudio(), null);
        await _hub.StartAsync();
        if (!_hub.Server.IsListening)
        {
            throw new IOException($"can't listen on port {_settings.Port}: {_hub.Server.LastError}");
        }
        _connecting = ConnectAsync();
    });

    /// Runs on the hub's thread, for the tests.
    internal Task DoAsync(Func<RigSession, HubHost, Task> work) => _context.InvokeAsync(() => work(_session, _hub));

    // The rig

    private async Task ConnectAsync()
    {
        var token = _stopping.Token;
        string? logged = null;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await ConnectOnceAsync(token);
                return;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                if (ex.Message != logged)
                {
                    logged = ex.Message;
                    AppLog.Write($"connection: {ex.Message} — trying again every {_options.ConnectRetry.TotalSeconds:0.#} s");
                }
            }
            catch (Exception)
            {
                return;
            }
            try
            {
                await Task.Delay(_options.ConnectRetry, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task ConnectOnceAsync(CancellationToken token)
    {
        var host = _settings.RigHost;
        await using (var probe = new RigctldClient(host, _options.RigctldPort))
        {
            await probe.ConnectAsync(cancellationToken: token);
            var model = await probe.ReadRigModelAsync(token);
            if (model?.Number != RigModel)
            {
                throw new RigctldError($"the rigctld on {host} is for {model?.DisplayName ?? "an unknown radio"}, not the FTX-1 (model {RigModel})");
            }
        }
        var client = new RigctldClient(host, _options.RigctldPort);
        try
        {
            await client.ConnectAsync(cancellationToken: token);
            if (File.Exists(KeyedFile))
            {
                await UnkeyAfterCrashAsync(client);
            }
            token.ThrowIfCancellationRequested();
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }
        // From here on the client reopens a dropped link itself.
        _session.Attach(client);
        AppLog.Write($"connection: connected to {host}:{_options.RigctldPort}; audio swapped={_swapped}");
        _session.StartPolling();
        _ = UpdateAudio();
        await _session.PollOnceAsync();
        _connected.TrySetResult();
    }

    private async Task UnkeyAfterCrashAsync(RigctldClient client)
    {
        AppLog.Write("transmit: the last run ended while the rig may have been keyed — unkeying");
        await client.SetPttAsync(false);
        await client.SetRawIntAsync("KY0", 0, 1);
        await client.SetMoxAsync(false);
        File.Delete(KeyedFile);
    }

    private void OnRigChanged(RigChange change)
    {
        if (change == RigChange.Link)
        {
            AppLog.Write(_session.LinkLost ? "connection: lost" : "connection: back");
        }
    }

    // Transmit

    private async Task SetTransmitEnabledAsync(bool enabled)
    {
        if (enabled == _transmitEnabled || _stopping.IsCancellationRequested)
        {
            return;
        }
        _transmitEnabled = enabled;
        await _session.TransmitEnabledChangedAsync(enabled);
    }

    private ITxAudioSink OpenTransmitSink()
    {
        var sink = new RemoteTxAudioClient(_settings.RigHost);
        sink.Start();
        return sink;
    }

    /// Written before the key goes out. The process dying doesn't lose it; the
    /// flush, against a power cut, mustn't hold up the key.
    private void MarkKeyed(bool keyed)
    {
        try
        {
            if (!keyed)
            {
                File.Delete(KeyedFile);
                return;
            }
            var file = new FileStream(KeyedFile, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            _ = Task.Run(() =>
            {
                try
                {
                    using (file)
                    {
                        file.Flush(flushToDisk: true);
                    }
                }
                catch (IOException)
                {
                }
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write($"transmit: can't write {KeyedFile}: {ex.Message}");
        }
    }

    // Receive audio

    /// The rig's computer serves one audio client at a time, so it is held only
    /// while there is someone to hear it.
    private bool AudioWanted => !_stopping.IsCancellationRequested && _session.Client is not null && _hub.Server.Clients.Count > 0;

    /// The change under way, if any, or a new one: it looks again after each
    /// stop, so a client that came or went meanwhile isn't missed.
    private Task UpdateAudio() => _audioChange.IsCompleted ? _audioChange = ChangeAudioAsync() : _audioChange;

    private async Task ChangeAudioAsync()
    {
        while (AudioWanted != _audio is not null)
        {
            if (_audio is { } old)
            {
                await old.StopAsync();
                _audio = null;
                AppLog.Write("audio: released");
            }
            else
            {
                _audio = new RemoteAudioStreamClient(_settings.RigHost, Route, _options.AudioPort);
                _audio.Start();
            }
        }
    }

    /// Audio thread. The channels are the rig's receivers, MAIN and SUB
    /// whichever way round they are now (AudioChannelSwapTracker).
    private void Route(float[] left, float[] right)
    {
        var (main, sub) = _swapped ? (right, left) : (left, right);
        _hub.RelayAudio(main, sub, hasSub: true, RemoteAudioStreamClient.StreamSampleRate);
        _aprs.Feed(main, sub, RemoteAudioStreamClient.StreamSampleRate);
    }

    private void SaveSwap(string reason)
    {
        _swapped = _session.SwapTracker.Swapped;
        AppLog.Write($"audio-routing: swapped={_swapped} ({reason})");
        try
        {
            if (_swapped)
            {
                File.WriteAllText(SwapFile, "");
            }
            else
            {
                File.Delete(SwapFile);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write($"audio-routing: can't save the swap: {ex.Message}");
        }
    }

    private static void LogMessage(string message)
    {
        if (message.Length > 0)
        {
            AppLog.Write($"message: {message}");
        }
    }

    // Stopping

    /// Ends what a client keyed, then the clients and the link. Safe to call
    /// more than once.
    public Task StopAsync(string reason) => _stopped ??= StopOnceAsync(reason);

    private async Task StopOnceAsync(string reason)
    {
        AppLog.Write($"stopping: {reason}");
        await _context.InvokeAsync(async () =>
        {
            // Nothing new gets keyed from here on.
            _transmitEnabled = false;
            _stopping.Cancel();
            _localKey?.Dispose();   // unkeys
            _localKey = null;
            await _connecting;
            if (_session is null || _hub is null)
            {
                return;   // stopped before it started
            }
            _session.StopPolling();
            _memoryList.Cancel();
            await _hub.StopAsync(reason);
            _session.UnkeyBeforeDetach();
            _wpsd.Stop();
            await UpdateAudio();
            if (_hub.MayBeKeyed)
            {
                AppLog.Write("transmit: couldn't confirm that the rig is unkeyed; the next start tries again");
            }
            if (_session.Detach() is { } client)
            {
                await client.DisposeAsync();
            }
            _session.Dispose();
            _aprs.Dispose();
        });
        AppLog.Write("stopped");
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync("closing");
        _context.Dispose();
    }
}
