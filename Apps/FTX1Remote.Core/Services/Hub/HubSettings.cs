using System.Text.Json;
using System.Text.Json.Serialization;
using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services.Hub;

/// The hub program's settings file (docs/linux-port.md, "Phase 2 design"):
/// JSON, comments allowed. Read once at start.
public sealed record HubSettings
{
    /// Where rigctld and the audio scripts run: a name or an address.
    public string RigHost { get; init; } = "";
    /// A PrivilegeChoice: "us.general", "itu.region1"…, or "off" for just the
    /// amateur bands.
    public string License { get; init; } = "";
    /// Who may connect: "private" (home network and Tailscale) or "tailscale".
    public string Allow { get; init; } = "private";
    public int Port { get; init; } = HubServer.Port;
    /// The C4FM hotspot; empty = off.
    public string WpsdHost { get; init; } = "";
    public bool AprsDecode { get; init; }
    public long AprsFrequencyHz { get; init; } = 144_390_000;
    public int PollIntervalMs { get; init; } = 500;
    public int SlowPollEvery { get; init; } = 10;

    public bool IsTailscaleOnly() => Allow == "tailscale";
    /// Null = off.
    public PrivilegeProfile? LicensePrivileges() => PrivilegeChoice.Profile(License, new PrivilegeProfile("", []));

    private static readonly JsonSerializerOptions Options = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// Throws a <see cref="HubSettingsException"/> that says what to correct.
    public static HubSettings Parse(string json)
    {
        HubSettings settings;
        try
        {
            settings = JsonSerializer.Deserialize<HubSettings>(json, Options) ?? throw new HubSettingsException("the file is empty");
        }
        catch (JsonException ex)
        {
            var setting = ex.Path is { Length: > 2 } path ? $"{path[2..]}: " : "";
            var line = ex.LineNumber is { } number ? $" (line {number + 1})" : "";
            throw new HubSettingsException(ex.Message.Contains("could not be mapped", StringComparison.Ordinal)
                ? $"{setting}no such setting{line}" : $"{setting}not a valid value, or a comma or quote is missing{line}");
        }
        settings.Check();
        return settings;
    }

    private void Check()
    {
        if (string.IsNullOrWhiteSpace(RigHost) || Uri.CheckHostName(RigHost) == UriHostNameType.Unknown)
        {
            throw new HubSettingsException("RigHost: set the name or address of the computer the radio is connected to, without a port");
        }
        // Core reads an unknown choice as "off": here that would quietly take
        // the guardrail away.
        var licenses = PrivilegePresets.All.Select(p => p.RawValue).Append(PrivilegeChoice.Off).ToList();
        if (!licenses.Contains(License))
        {
            throw new HubSettingsException($"License: set one of {string.Join(", ", licenses)}");
        }
        if (Allow is not ("private" or "tailscale"))
        {
            throw new HubSettingsException("Allow: set private or tailscale");
        }
        if (WpsdHost is null)
        {
            throw new HubSettingsException("WpsdHost: leave it out, or empty, for none");
        }
        Range(nameof(Port), Port, 1024, 65535);
        Range(nameof(AprsFrequencyHz), AprsFrequencyHz, 1_000_000, 500_000_000);
        Range(nameof(PollIntervalMs), PollIntervalMs, 100, 5_000);
        Range(nameof(SlowPollEvery), SlowPollEvery, 1, 60);
    }

    private static void Range(string name, long value, long low, long high)
    {
        if (value < low || value > high)
        {
            throw new HubSettingsException($"{name}: {value} is outside {low} to {high}");
        }
    }
}

public sealed class HubSettingsException(string message) : Exception(message);
