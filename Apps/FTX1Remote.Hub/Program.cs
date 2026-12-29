using System.Reflection;
using System.Runtime.InteropServices;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;

const string Usage = """
    ftx1-hub [--config FILE] [--data FOLDER] [--check]

      --config FILE   the settings (default /etc/ftx1-hub/hub.json)
      --data FOLDER   where it keeps its files (default systemd's state folder,
                      else ~/.local/share/ftx1-hub)
      --check         check the settings and exit
    """;

var config = "/etc/ftx1-hub/hub.json";
var data = Environment.GetEnvironmentVariable("STATE_DIRECTORY") is { Length: > 0 } state
    ? state.Split(':')[0]
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "ftx1-hub");
var check = false;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--config" when i + 1 < args.Length: config = args[++i]; break;
        case "--data" when i + 1 < args.Length: data = args[++i]; break;
        case "--check": check = true; break;
        default:
            Console.Error.WriteLine(Usage);
            return args[i] is "--help" or "-h" ? 0 : ExitCode.Settings;
    }
}

HubSettings settings;
try
{
    settings = HubSettings.Parse(File.ReadAllText(config));
}
catch (Exception ex) when (ex is HubSettingsException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"{config}: {ex.Message}");
    return ExitCode.Settings;
}
if (check)
{
    Console.WriteLine($"{config}: OK");
    return 0;
}

// The journal puts its own time on each line.
var stamped = Environment.GetEnvironmentVariable("JOURNAL_STREAM") is null;
AppLog.SetDestination(line =>
{
    // One write per line: lines come from several threads.
    Console.Out.WriteLine(stamped ? $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}" : line);
    Console.Out.Flush();
});
var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3);
AppLog.Write($"ftx1-hub {version}: radio at {settings.RigHost}, license {settings.License}, allows {settings.Allow}");

// systemd's stop, and Ctrl-C.
var stop = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
void OnSignal(PosixSignalContext context)
{
    context.Cancel = true;
    stop.TrySetResult($"{context.Signal}");
}
using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal);
using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal);

await using var hub = new HubRunner(settings, data);
try
{
    await hub.StartAsync();
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
{
    AppLog.Write($"can't start: {ex.Message}");
    return ExitCode.Start;
}
await hub.StopAsync(await stop.Task);
return 0;

internal static class ExitCode
{
    public const int Start = 1;
    /// systemd isn't to restart it: the file has to be corrected first.
    public const int Settings = 2;
}
