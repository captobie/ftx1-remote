using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is [RigGuard.Argument, .. var guarded])
        {
            return RigGuard.Run(guarded);
        }
        AppLog.SetDestination(new FileLog(Path.Combine(DesktopFolders.Data, "app.log")).Write);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Write($"crash: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => AppLog.Write($"unobserved: {e.Exception}");
        Loc.ApplyNumberFormat();
        Loc.ApplyDebugLanguageOverride();
        AppLog.Write($"app: ftx1-remote {typeof(Program).Assembly.GetName().Version?.ToString(3)} on {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}");
        // Logging out, or a kill: close the window the ordinary way, which
        // lets go of the radio first.
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Quit);
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Quit);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont();

    private static void Quit(PosixSignalContext context)
    {
        context.Cancel = true;
        Dispatcher.UIThread.Post(() => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow?.Close());
    }
}
