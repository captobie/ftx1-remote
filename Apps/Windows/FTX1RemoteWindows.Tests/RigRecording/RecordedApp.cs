using System.Diagnostics;
using System.Globalization;
using System.Net;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1RemoteWindows.Tests.RigRecording;

/// What RigRecorder drives: something that connects to the fake radio by
/// itself and serves the hub.
internal interface IRecordedApp : IAsyncDisposable
{
    bool HasExited { get; }
    /// As its user would close it.
    void Close();
}

/// The real Windows app, a Debug build, in a process of its own.
internal sealed class WindowsAppProcess : IRecordedApp
{
    private readonly Process _process;

    public WindowsAppProcess(string app, RigScenario scenario, IPAddress radio, int hubPort, string dataFolder)
    {
        File.WriteAllText(Path.Combine(dataFolder, "settings.json"),
            $$"""{"ConnectionMode":0,"PiHost":"{{radio}}","AudioEnabled":false,"HubEnabled":true,"CheckForUpdatesAtLaunch":false,"PollIntervalMs":{{scenario.PollIntervalMs}},"SlowPollEvery":{{scenario.SlowPollEvery}}}""");
        var start = new ProcessStartInfo(app) { UseShellExecute = false };
        start.Environment["FTX1REMOTE_DATA_FOLDER"] = dataFolder;
        start.Environment["FTX1REMOTE_CONNECT_ON_LAUNCH"] = "1";
        start.Environment["FTX1REMOTE_HUB_PORT"] = hubPort.ToString(CultureInfo.InvariantCulture);
        start.Environment["FTX1REMOTE_UI_LANGUAGE"] = "en";
        _process = Process.Start(start)!;
    }

    public bool HasExited => _process.HasExited;

    public void Close()
    {
        if (!_process.CloseMainWindow())
        {
            throw new InvalidOperationException("the app has no window to close");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            _process.Kill();
            await _process.WaitForExitAsync();
        }
        _process.Dispose();
    }
}

/// RigSession and HubHost with no window, in this process: what the Pi's hub
/// is. Has to send the radio the same as the Windows app.
internal sealed class HeadlessHub : IRecordedApp
{
    private readonly SingleThreadContext _context = new("headless hub");
    private readonly Task _started;
    private RigSession? _session;
    private HubHost? _hub;
    private bool _transmitEnabled = true;

    public HeadlessHub(int pollIntervalMs, int slowPollEvery, IPAddress radio, int rigctldPort, int hubPort, string dataFolder,
        Func<ITxAudioSink?>? openSink = null)
    {
        _started = _context.InvokeAsync(async () =>
        {
            var session = _session = new RigSession(new RigSessionOptions
            {
                PollIntervalMs = () => pollIntervalMs,
                SlowPollEvery = () => slowPollEvery,
                TransmitEnabled = () => _transmitEnabled,
            });
            _hub = new HubHost(session, new HubServer(hubPort, loopbackOnly: true),
                new MemoryListStore(Path.Combine(dataFolder, "memory-channels.json")),
                new AprsStore(Path.Combine(dataFolder, "aprs-history.json"), () => 100, () => 100),
                new HubHostOptions
                {
                    SetTransmitEnabledAsync = async on =>
                    {
                        if (on != _transmitEnabled)
                        {
                            _transmitEnabled = on;
                            await session.TransmitEnabledChangedAsync(on);
                        }
                    },
                    OpenTransmitSink = openSink ?? (() => null),
                });
            await _hub.StartAsync();
            var client = new RigctldClient(radio.ToString(), rigctldPort);
            await client.ConnectAsync();
            session.Attach(client);
            session.StartPolling();
            await session.PollOnceAsync();
        });
    }

    public bool HasExited { get; private set; }

    /// Connected and the first poll done; throws what went wrong.
    public Task Started => _started;

    /// Runs on the session's thread.
    public Task DoAsync(Func<RigSession, HubHost, Task> work) => _context.InvokeAsync(() => work(_session!, _hub!));

    public void Close() => _ = CloseAsync();

    private Task CloseAsync() => _context.InvokeAsync(() =>
    {
        if (!HasExited)
        {
            _session?.StopPolling();
            _hub?.Close();
            _session?.UnkeyBeforeDetach();
            _session?.Dispose();
            HasExited = true;
        }
        return Task.CompletedTask;
    });

    public async ValueTask DisposeAsync()
    {
        await CloseAsync();
        if (_hub is { } hub)
        {
            await hub.Server.StopAsync();
        }
        _context.Dispose();
    }
}
