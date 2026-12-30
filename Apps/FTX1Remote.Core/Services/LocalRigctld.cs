using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace FTX1RemoteWindows.Services;

/// The FTX-1's two serial ports on a Linux computer, by their lasting names.
public static class RadioPorts
{
    public const string Folder = "/dev/serial/by-id";

    /// The first port of the radio's CP2105, which rigctld uses.
    public static List<string> Cat(string folder = Folder) => Find("-if00", folder);

    /// The second one, whose RTS or DTR keys the radio, of the same radio as the first.
    public static string KeyingFor(string cat) => cat.Contains("CP2105", StringComparison.Ordinal) ? cat.Replace("-if00-", "-if01-") : "";

    private static List<string> Find(string part, string folder)
    {
        try
        {
            return [.. Directory.GetFiles(folder)
                .Where(port => Path.GetFileName(port) is var name && name.Contains("CP2105", StringComparison.Ordinal) && name.Contains(part, StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];   // none is plugged in
        }
    }
}

/// Local mode on Linux: the rigctld for a radio on this computer's USB, started here
/// inside a <see cref="RigGuard"/>, or one that already runs, with a guard beside it.
public sealed class LocalRigctld : IRigctldHost
{
    public sealed record Options
    {
        /// The radio's port as chosen, "" = the one that is plugged in.
        public required Func<string> Port { get; init; }
        public required Func<int> BaudRate { get; init; }
        /// This app's own program file, for the guard.
        public required string Program { get; init; }
        public int RigctldPort { get; init; } = RigConnection.DefaultPort;
        /// Where ftx1-hub's audio service would answer.
        public int HubAudioPort { get; init; } = RemoteAudioStreamClient.DefaultPort;
        public string PortFolder { get; init; } = RadioPorts.Folder;
        /// Null = the app's own copy, or an installed one that knows the radio.
        public RigctldBinary.Choice? Binary { get; init; }
    }

    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(8);
    /// A rigctld that lost the radio's USB doesn't find it again by itself: every so many
    /// tries it is started anew.
    private const int TriesPerStart = 4;

    private readonly Options _options;
    private readonly RigctldProcessController _controller = new();
    private Process? _guard;
    private int _tries;
    private bool _adopted;

    public LocalRigctld(Options options)
    {
        _options = options;
        _controller.UnexpectedExit += message => AppLog.Write($"connection: {message}");
    }

    /// The port it was started on, or would be; "" when no radio is plugged in.
    public string Device => _options.Port() is { Length: > 0 } chosen ? chosen : RadioPorts.Cat(_options.PortFolder).FirstOrDefault() ?? "";

    /// Twice a second while connected: whether this app has keyed the radio.
    public void Report(bool keyed)
    {
        if (_controller.Input is { } wrapped)
        {
            RigGuard.Report(wrapped, keyed);
        }
        if (_guard is { HasExited: false } guard)
        {
            RigGuard.Report(guard.StandardInput, keyed);
        }
    }

    public async Task PrepareAsync(CancellationToken cancellationToken)
    {
        if (_controller.IsOwnedProcessRunning)
        {
            if (File.Exists(Device) && ++_tries % TriesPerStart != 0)
            {
                return;
            }
            await StopRigctldAsync();
        }
        if (_adopted && await AnswersAsync(_options.RigctldPort, cancellationToken))
        {
            return;   // someone else's: never replaced
        }
        await StopGuardAsync();
        _tries = 0;
        if (await AnswersAsync(_options.HubAudioPort, cancellationToken))
        {
            throw new RigctldError(Loc.S("desktopLocal.hubIsHere"));
        }
        var device = Device;
        if (device.Length == 0 || !File.Exists(device))
        {
            throw new RigctldError(Loc.S("desktopLocal.noRadio"));
        }
        if (access(device, ReadAndWrite) != 0)
        {
            throw new RigctldError(Loc.F("desktopLocal.notAllowed", device));
        }
        var binary = _options.Binary ?? (File.Exists(RigctldBinary.BuiltInPath) ? RigctldBinary.Choice.BuiltIn : RigctldBinary.Choice.Automatic);
        var started = await _controller.StartAsync(new RigctldProcessController.Configuration(
            binary, RigConnection.RigModel, device, _options.BaudRate(), "127.0.0.1", _options.RigctldPort)
        {
            // The hub's too: hamlib's own 50 ms after each command makes a poll slow.
            Tuning = "timeout=300,retry=0,post_write_delay=10",
            Wrap = rigctld => RigGuard.StartInfo(_options.Program, _options.RigctldPort, rigctld),
        });
        if (started == RigctldProcessController.StartResult.Adopted)
        {
            AppLog.Write($"connection: using the rigctld that is already running on port {_options.RigctldPort}");
            _adopted = true;
            StartGuard();
            return;
        }
        AppLog.Write($"connection: started rigctld on {device}, {_options.BaudRate()} baud");
        // It opens the radio before it takes connections.
        for (var begun = Stopwatch.GetTimestamp(); !await AnswersAsync(_options.RigctldPort, cancellationToken);)
        {
            if (!_controller.IsOwnedProcessRunning || Stopwatch.GetElapsedTime(begun) > StartLimit)
            {
                var tail = _controller.StderrTail();
                await StopRigctldAsync();
                var ended = Loc.S("mainWindow.rigctldExitedDuringStartup");
                throw new RigctldError(tail.Length > 0 ? Loc.F("mainWindow.xRigctldSaidX", ended, tail) : ended);
            }
            await Task.Delay(100, cancellationToken);
        }
    }

    public async Task ReleaseAsync()
    {
        await StopRigctldAsync();
        await StopGuardAsync();
    }

    private Task StopRigctldAsync()
    {
        if (_controller.Input is { } wrapped)
        {
            RigGuard.SayGoodbye(wrapped);
        }
        return Task.Run(_controller.Stop);   // waits for it to end
    }

    private void StartGuard()
    {
        try
        {
            _guard = Process.Start(RigGuard.StartInfo(_options.Program, _options.RigctldPort));
            _guard!.ErrorDataReceived += (_, e) => { if (e.Data is { Length: > 0 } line) AppLog.Write(line); };
            _guard.BeginErrorReadLine();
            _guard.BeginOutputReadLine();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new RigctldError(Loc.F("rigctldProcessController.couldntStartRigctldX", ex.Message));
        }
    }

    private async Task StopGuardAsync()
    {
        _adopted = false;
        if (_guard is not { } guard)
        {
            return;
        }
        _guard = null;
        try
        {
            RigGuard.SayGoodbye(guard.StandardInput);
            guard.StandardInput.Close();
        }
        catch (IOException)
        {
        }
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await guard.WaitForExitAsync(limit.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        guard.Dispose();
    }

    private static async Task<bool> AnswersAsync(int port, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(500);
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, port, limit.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return false;
        }
    }

    private const int ReadAndWrite = 4 | 2;

    [DllImport("libc")]
    private static extern int access([MarshalAs(UnmanagedType.LPStr)] string path, int mode);
}
