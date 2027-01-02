using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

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

    /// Whether the default output is known to be another device than these sound cards. Not
    /// knowing counts as no: sound there would go into the radio's transmit input.
    public static bool DefaultIsNot(IReadOnlyList<string> cards)
    {
        if (Ask("wpctl", "inspect", "@DEFAULT_AUDIO_SINK@") is { } sink)
        {
            return IsNot(sink, cards);
        }
        return Ask("pactl", "get-default-sink")?.Trim() is { Length: > 0 } name && IsNot(SinkNamed(name, Ask("pactl", "list", "sinks")), cards);
    }

    /// pactl's paragraph on one output.
    internal static string? SinkNamed(string name, string? sinks) =>
        sinks?.Split("\n\n").FirstOrDefault(sink => sink.Split('\n').Any(line => line.Trim() == $"Name: {name}"));

    internal static bool IsNot(string? sink, IReadOnlyList<string> cards, string sys = "/sys")
    {
        if (sink is null)
        {
            return false;
        }
        if (Regex.Match(sink, @"(?<![\w.])alsa\.card = ""(\d+)""") is { Success: true } card)
        {
            try
            {
                return !cards.Contains(File.ReadAllText(Path.Combine(sys, "class/sound", "card" + card.Groups[1].Value, "id")).Trim());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
        // Bluetooth, or nowhere. Others without a card of their own may pass the sound on to one.
        return SaysDummy(sink) || sink.Contains("bluez", StringComparison.Ordinal);
    }

    /// Null: not installed, or no answer.
    private static string? Ask(string program, params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true };
            start.Environment["LC_ALL"] = "C";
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
