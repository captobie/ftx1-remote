using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Tests;

/// A receiver's web page as SdrPageBridge sees it: knows its scripts by what they call and
/// keeps what they would have changed.
internal sealed partial class StandInPage(SdrPlatform? platform)
{
    /// null: some other page.
    public SdrPlatform? Platform { get; set; } = platform;
    public long FrequencyHz { get; set; } = 7_100_000;
    public string Mode { get; set; } = "lsb";
    public bool Muted { get; private set; }
    /// Silent until a script starts it, as in WebKitGTK.
    public bool Sounds { get; private set; }
    public List<string> Tuned { get; } = [];
    /// An OpenWebRX's: list box value, lowest and highest frequency; and the one it is on.
    public (string Id, long Low, long High)[] Profiles { get; set; } = [("rtl|2m", 144_000_000, 146_048_000), ("rtl|70cm", 430_000_000, 432_048_000)];
    public string Profile { get; private set; } = "rtl|2m";

    public Task<string> RunAsync(string script) => Task.FromResult(JsonSerializer.Serialize(Answer(script)));

    private object? Answer(string script)
    {
        if (script.Contains("return 'openWebRX'"))
        {
            return Platform switch { SdrPlatform.KiwiSdr => "kiwiSDR", SdrPlatform.WebSdr => "webSDR", SdrPlatform.OpenWebRx => "openWebRX", _ => null };
        }
        if (script == "document.title")
        {
            return "\"Stand-in WebSDR\"";
        }
        return Platform switch
        {
            SdrPlatform.KiwiSdr => Kiwi(script),
            SdrPlatform.WebSdr => WebSdr(script),
            SdrPlatform.OpenWebRx => OpenWebRx(script),
            _ => null,
        };
    }

    private object? Kiwi(string script)
    {
        if (MuteCall().Match(script) is { Success: true } mute)
        {
            Muted = mute.Groups[1].Value == "1";
            return "done";
        }
        return script.Contains("play_button_click_cb") ? Start() : script.Contains("return [freq_displayed_Hz") ? new object[] { FrequencyHz, Mode } : null;
    }

    private object? WebSdr(string script)
    {
        if (script.Contains("bandinfo.map"))
        {
            return new[] { new[] { 1_800_000L, 2_000_000 }, [7_000_000, 7_300_000], [14_000_000, 14_350_000] };
        }
        if (TuneCall().Match(script) is { Success: true } tune)
        {
            Tuned.Add(tune.Groups[1].Value);
            FrequencyHz = (long)(double.Parse(tune.Groups[2].Value, CultureInfo.InvariantCulture) * 1000);
            Mode = tune.Groups[3].Value.Length > 0 ? tune.Groups[3].Value : Mode;
            return true;
        }
        if (script.Contains("mutecheckbox"))
        {
            Muted = script.Contains("cb.checked = true");
            return "done";
        }
        return script.Contains("audioresume") ? Start() : script.Contains("return [nominalfreq() * 1000") ? new object[] { FrequencyHz, Mode.ToUpperInvariant() } : null;
    }

    private object? OpenWebRx(string script)
    {
        if (script.Contains("window.ftx1Profiles = undefined"))
        {
            return true;
        }
        if (script.Contains("'pending'"))
        {
            return new object[] { "Stand-in OpenWebRX", Profiles.Select(p => new object[] { p.Id, p.Low, p.High }).ToArray() };
        }
        if (RetuneCall().Match(script) is { Success: true } tune)
        {
            var (hz, mode, profile) = (long.Parse(tune.Groups[1].Value), JsonSerializer.Deserialize<string?>(tune.Groups[2].Value), JsonSerializer.Deserialize<string?>(tune.Groups[3].Value));
            if (Profiles.Single(p => p.Id == Profile) is var on && (hz < on.Low || hz > on.High))
            {
                Profile = profile ?? Profile;
                return profile is null ? "outside" : "waiting";
            }
            (FrequencyHz, Mode) = (hz, mode ?? Mode);
            Tuned.Add($"{hz}{mode}");
            return "done";
        }
        if (script.Contains("toggleMute"))
        {
            Muted = script.Contains("!== true");
            return "done";
        }
        return script.Contains("audioEngine.resume()") ? Start() : script.Contains("return [panel.center_freq + demod") ? new object[] { FrequencyHz, Mode } : null;
    }

    private string Start()
    {
        (var already, Sounds) = (Sounds, true);
        return already ? "done" : "waiting";
    }

    [GeneratedRegex(@"toggle_or_set_mute\((\d)\)")] private static partial Regex MuteCall();
    [GeneratedRegex("setfreqtune\\(\"(([0-9.]+)([a-z]*))\"\\)")] private static partial Regex TuneCall();
    [GeneratedRegex(@"\}\)\((\d+), (null|""[^""]*""), (null|""[^""]*"")\)\s*$")] private static partial Regex RetuneCall();
}
