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

/// The Pi's hub (HubRunner) in this process, on any system. Has to send the
/// radio the same as the Windows app.
internal sealed class HeadlessHub : IRecordedApp
{
    private readonly Task _started;

    public HeadlessHub(int pollIntervalMs, int slowPollEvery, IPAddress radio, int rigctldPort, int hubPort, string dataFolder,
        Func<ITxAudioSink?>? openSink = null, int audioPort = 1, int cwKeyPort = 1)
    {
        Runner = new HubRunner(
            new HubSettings { RigHost = radio.ToString(), License = "off", Port = hubPort, PollIntervalMs = pollIntervalMs, SlowPollEvery = slowPollEvery },
            dataFolder,
            // Port 1: no audio there.
            new HubRunnerOptions { RigctldPort = rigctldPort, AudioPort = audioPort, CwKeyPort = cwKeyPort, LoopbackOnly = true, TransmitEnabledAtStart = true, OpenTransmitSink = openSink ?? (() => null) });
        _started = Runner.StartAsync();
    }

    public HubRunner Runner { get; }
    public bool HasExited { get; private set; }

    /// Connected and the first poll done; throws what went wrong.
    public Task Started => _started.ContinueWith(t => t.IsFaulted ? t : Runner.Connected, TaskScheduler.Default).Unwrap();

    /// Runs on the session's thread.
    public Task DoAsync(Func<RigSession, HubHost, Task> work) => Runner.DoAsync(work);

    public void Close() => _ = CloseAsync();

    private async Task CloseAsync()
    {
        await Runner.StopAsync("closed by the test");
        HasExited = true;
    }

    public ValueTask DisposeAsync() => Runner.DisposeAsync();
}

/// The Pi's program itself, stopped as systemd does it. Linux only.
internal sealed class HubProgramProcess : IRecordedApp
{
    private readonly Process _process;

    public HubProgramProcess(string program, RigScenario scenario, IPAddress radio, int hubPort, string dataFolder)
    {
        var settings = Path.Combine(dataFolder, "hub.json");
        File.WriteAllText(settings,
            $$"""{"RigHost":"{{radio}}","License":"off","Port":{{hubPort}},"PollIntervalMs":{{scenario.PollIntervalMs}},"SlowPollEvery":{{scenario.SlowPollEvery}}}""");
        _process = Process.Start(new ProcessStartInfo(program, ["--config", settings, "--data", dataFolder]) { UseShellExecute = false, RedirectStandardOutput = true })!;
        _process.OutputDataReceived += (_, _) => { };
        _process.BeginOutputReadLine();
    }

    public bool HasExited => _process.HasExited;

    public void Close() => Process.Start("kill", ["-TERM", _process.Id.ToString(CultureInfo.InvariantCulture)]).Dispose();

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
