using System.Text.Json;
using System.Text.RegularExpressions;

namespace FTX1RemoteWindows.Services;

/// Parsers for the WPSD hotspot replies WpsdCallsignMonitor reads — kept
/// apart from the monitor (no settings or WinUI types) so the test project
/// can compile them. Port of the parsers in
/// Sources/FTX1Core/WPSD/WPSDCallsignMonitor.swift, which stays the source
/// of truth.
public static class WpsdPages
{
    /// What LiveCallsignFromJson found in a usable reply: Value is null when
    /// nobody is transmitting from the network.
    public readonly record struct LiveCaller(string? Value);

    /// Reads `/api/?limit=1&names=false&country=false`'s newest row (WPSD's
    /// documented last-heard API, api/index.php). A live caller is a YSF
    /// transmission from the network (`src` "Net"; "RF" is the FTX-1 itself
    /// keying into the hotspot) that hasn't ended yet (`duration` empty —
    /// WPSD fills it in when the transmission ends, the same test its own
    /// "TX nn sec" cell uses). Null (raise nothing) for a reply that isn't
    /// the expected JSON array. The callsign is cut at the first character
    /// that isn't an ASCII letter or digit, as the HTML parser's QRZ-link
    /// match did. Same logic as the Mac's liveCallsign(inLastHeardJSON:).
    public static LiveCaller? LiveCallsignFromJson(string json)
    {
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(json);
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
        if (root.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        if (root.GetArrayLength() == 0)
        {
            return new LiveCaller(null);
        }
        var row = root[0];
        if (row.ValueKind != JsonValueKind.Object
            || Field(row, "mode") is not { } mode
            || Field(row, "callsign") is not { } callsign
            || Field(row, "src") is not { } src
            || Field(row, "duration") is not { } duration)
        {
            return null;
        }
        if (mode != "YSF" || src != "Net" || duration.Length != 0)
        {
            return new LiveCaller(null);
        }
        var length = 0;
        while (length < callsign.Length && char.IsAsciiLetterOrDigit(callsign[length]))
        {
            length++;
        }
        return new LiveCaller(length == 0 ? null : callsign[..length]);
    }

    /// A trimmed string field, or null if missing or not a string.
    private static string? Field(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!.Trim()
            : null;

    private static readonly Regex TagPattern = new("<[^>]+>");
    private static readonly Regex QrzCallsignPattern = new("qrz\\.com/db/([A-Za-z0-9]+)\"");
    private static readonly Regex PillValuePattern = new("class=['\"]pill-value['\"]>([^<]*)<");

    /// Used only for a hotspot without `/api/` (WpsdCallsignMonitor falls
    /// back to it on a 404). WPSD's "Current / Last Caller Details" table
    /// always shows the *last* caller, so the row must also read Src "Net"
    /// (relayed from the network to the radio, not the rig's own RF keying
    /// up) and have the live "TX nn sec" cell (a finished call shows
    /// elapsed seconds instead). With the tags stripped both conditions
    /// flatten to "Net TX" — WPSD's markup doesn't reliably close the cells
    /// between them, so this doesn't parse the table. Same logic as the
    /// Mac's liveCallsign(inCallerDetailsHTML:).
    public static string? LiveCallsignFromHtml(string html)
    {
        var flattened = TagPattern.Replace(html, " ");
        if (!flattened.Contains("Net TX", StringComparison.Ordinal))
        {
            return null;
        }
        var match = QrzCallsignPattern.Match(html);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// The first "pill-value" in repeaterinfo.php's "YSF Status" sidebar
    /// section (the Link pill, e.g. "US-KCWide"), up to the next section
    /// title. "Not Linked" (how WPSD renders the other modes' unlinked
    /// pills) or an empty value reads as none. Same logic as the Mac's
    /// linkedReflector(inRepeaterInfoHTML:).
    public static string? LinkedReflector(string html)
    {
        var start = html.IndexOf("YSF Status", StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }
        var section = html[(start + "YSF Status".Length)..];
        var next = section.IndexOf("sidebar-section-title", StringComparison.Ordinal);
        if (next >= 0)
        {
            section = section[..next];
        }
        var match = PillValuePattern.Match(section);
        if (!match.Success)
        {
            return null;
        }
        var value = match.Groups[1].Value.Trim();
        return value.Length == 0 || value.Equals("Not Linked", StringComparison.OrdinalIgnoreCase) ? null : value;
    }
}
