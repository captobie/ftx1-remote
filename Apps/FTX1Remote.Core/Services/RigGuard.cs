using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace FTX1RemoteWindows.Services;

/// Unkeys a radio on this computer when the program that keyed it can't any more.
/// Another computer's radio has ftx1-txaudio.py for that; here nothing else is left,
/// and rigctld never unkeys by itself, not even when it ends.
///
/// It is a process of its own: the app starts itself again with <see cref="Argument"/>,
/// around rigctld, or alone beside one that was already running. The app says twice a
/// second whether it has keyed the radio. When its input ends without a goodbye, or
/// stays quiet while keyed, this unkeys. Then it ends the rigctld it started.
/// Linux only.
public static class RigGuard
{
    public const string Argument = "--rig-guard";
    private const string Keyed = "keyed", Idle = "idle", Goodbye = "bye";
    /// Not mistaken for the app by "pkill ftx1-remote". At most 15 characters.
    private const string ProcessName = "ftx1-rig-guard";
    private static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan TryLimit = TimeSpan.FromSeconds(3);
    private const int UnkeyTries = 5;

    /// How to start it: <paramref name="program"/> is this app's own file.
    /// <paramref name="rigctld"/> null: beside one that is running.
    public static ProcessStartInfo StartInfo(string program, int port, ProcessStartInfo? rigctld = null)
    {
        var info = new ProcessStartInfo
        {
            FileName = program, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        info.ArgumentList.Add(Argument);
        info.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
        if (rigctld is not null)
        {
            info.ArgumentList.Add(rigctld.FileName);
            foreach (var argument in rigctld.ArgumentList)
            {
                info.ArgumentList.Add(argument);
            }
        }
        return info;
    }

    /// The app's side. False: the guard is gone.
    public static bool Report(StreamWriter guard, bool keyed) => Write(guard, keyed ? Keyed : Idle);
    public static bool SayGoodbye(StreamWriter guard) => Write(guard, Goodbye);

    private static bool Write(StreamWriter guard, string line)
    {
        try
        {
            guard.WriteLine(line);
            guard.Flush();
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }
    }

    // The guard's side

    [DllImport("libc")]
    private static extern int setsid();
    [DllImport("libc")]
    private static extern int prctl(int option, [MarshalAs(UnmanagedType.LPStr)] string name, nint a, nint b, nint c);
    [DllImport("libc")]
    private static extern int kill(int process, int signal);

    /// The arguments after <see cref="Argument"/>. Returns rigctld's exit code.
    public static int Run(string[] args)
    {
        // Ctrl+C in the app's terminal and a logout reach the whole group: the app has
        // to unkey through rigctld first, so neither may end with it.
        setsid();
        prctl(15, ProcessName, 0, 0, 0);   // PR_SET_NAME
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => context.Cancel = true);
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => context.Cancel = true);
        using var hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, context => context.Cancel = true);

        var port = int.Parse(args[0], CultureInfo.InvariantCulture);
        var rigctld = args.Length > 1 ? Start(args) : null;
        var keyed = false;
        var ended = false;
        var goodbye = false;
        var heard = Stopwatch.GetTimestamp();
        var change = new object();
        new Thread(() =>
        {
            while (Console.In.ReadLine() is { } line)
            {
                lock (change)
                {
                    goodbye = line == Goodbye;
                    keyed = goodbye ? keyed : line == Keyed;
                    heard = Stopwatch.GetTimestamp();
                }
            }
            lock (change)
            {
                ended = true;
                Monitor.PulseAll(change);
            }
        }) { IsBackground = true }.Start();

        while (true)
        {
            bool isKeyed, isOver, isQuiet;
            lock (change)
            {
                if (!ended)
                {
                    Monitor.Wait(change, 100);
                }
                (isKeyed, isOver, isQuiet) = (keyed, ended, Stopwatch.GetElapsedTime(heard) > SilenceLimit);
                if (isKeyed && isQuiet)
                {
                    keyed = false;   // once
                }
            }
            if (rigctld is { HasExited: true })
            {
                var code = rigctld.ExitCode;
                if (isKeyed)
                {
                    // It took the way to unkey with it.
                    rigctld = Start(args);
                    Unkey(port, "rigctld ended while the radio was keyed");
                    End(rigctld);
                }
                return code;
            }
            if (isOver)
            {
                if (!goodbye || isKeyed)
                {
                    Unkey(port, goodbye ? "the app left it keyed" : "the app is gone");
                }
                End(rigctld);
                return 0;
            }
            if (isKeyed && isQuiet)
            {
                Unkey(port, "the app has stopped answering");
            }
        }
    }

    private static Process Start(string[] args)
    {
        var info = new ProcessStartInfo { FileName = args[1], UseShellExecute = false };
        foreach (var argument in args.Skip(2))
        {
            info.ArgumentList.Add(argument);
        }
        return Process.Start(info)!;
    }

    private static void End(Process? rigctld)
    {
        if (rigctld is null || rigctld.HasExited)
        {
            return;
        }
        kill(rigctld.Id, 15);
        if (!rigctld.WaitForExit(2000))
        {
            rigctld.Kill();
            rigctld.WaitForExit(1000);
        }
    }

    /// PTT, MOX and the rig's keyer off. A rig that wasn't keyed doesn't mind.
    private static void Unkey(int port, string why)
    {
        for (var i = 0; i < UnkeyTries; i++)
        {
            try
            {
                UnkeyOnceAsync(port).GetAwaiter().GetResult();
                Console.Error.WriteLine($"rig-guard: unkeyed: {why}");
                return;
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException)
            {
                Thread.Sleep(500);
            }
        }
        Console.Error.WriteLine($"rig-guard: couldn't unkey ({why})");
    }

    /// Not through RigctldClient, which doesn't say whether rigctld refused.
    private static async Task UnkeyOnceAsync(int port)
    {
        using var limit = new CancellationTokenSource(TryLimit);
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", port, limit.Token);
        var stream = client.GetStream();
        // The keyer first: while it sends a message, the rig takes seconds to answer
        // the others, and goes on sending.
        await stream.WriteAsync("W KY00; 0\n"u8.ToArray(), limit.Token);
        _ = await stream.ReadAsync(new byte[64], limit.Token);
        await stream.WriteAsync("T currVFO 0\n"u8.ToArray(), limit.Token);
        var reply = new byte[64];
        var read = await stream.ReadAsync(reply, limit.Token);
        // Whatever it says to this: PTT is off first.
        await stream.WriteAsync("W MX0; 0\n"u8.ToArray(), limit.Token);
        _ = await stream.ReadAsync(new byte[64], limit.Token);
        if (!reply.AsSpan(0, read).StartsWith("RPRT 0"u8))
        {
            throw new IOException("rigctld refused");
        }
    }
}
