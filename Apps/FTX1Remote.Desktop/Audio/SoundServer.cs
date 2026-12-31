using System.ComponentModel;
using System.Diagnostics;

namespace FTX1Remote.Desktop.Audio;

/// What the desktop's sound server says about its default output.
internal static class SoundServer
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);

    /// With no output to play on, PipeWire and PulseAudio make up one that throws the
    /// sound away; programs' sound moves to a real one by itself when there is one.
    public static bool DefaultIsDummy() =>
        SaysDummy(Ask("wpctl", "inspect", "@DEFAULT_AUDIO_SINK@") ?? Ask("pactl", "get-default-sink"));

    internal static bool SaysDummy(string? answer) => answer?.Contains("auto_null", StringComparison.Ordinal) == true;

    /// Null: not installed, or no answer.
    private static string? Ask(string program, params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true };
            using var process = Process.Start(start)!;
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(Limit))
            {
                process.Kill();
                return null;
            }
            return process.ExitCode == 0 && output.Wait(Limit) ? output.Result : null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or AggregateException)
        {
            return null;
        }
    }
}
