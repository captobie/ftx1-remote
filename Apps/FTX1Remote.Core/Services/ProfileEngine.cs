using System.Globalization;
using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services;

/// What ProfileEngine needs of the rig: RigctldProfileRig, or a test's fake.
public interface IProfileRig
{
    /// The raw answer to a raw CAT read, e.g. "SH0" → "SH0013;"; null when
    /// the rig doesn't answer. Throws when the link itself is gone.
    Task<string?> ReadAsync(string command);
    /// A raw CAT set. A rejected one isn't reported; read back to check.
    Task WriteAsync(string command);
    /// A set whose value holds spaces (menu texts), which the usual set
    /// can't carry.
    Task WriteTextAsync(string command, string value);
    /// SUB's V/M, which the rig only takes with SUB selected.
    Task SetSubVfoMemoryModeAsync(bool memory);
}

/// One setting that differs between the radio and a profile.
public sealed record ProfileChange(string Id, string Current, string Target);

public sealed class ProfileApplyReport
{
    public int Written { get; set; }
    /// Settings the rig didn't take: read back different, or not at all.
    public List<string> Failed { get; } = [];
    /// Stopped early (the operator cancelled, or the rig started
    /// transmitting).
    public bool Stopped { get; set; }
}

/// Reads the rig's settings into a profile and writes one back. Only what
/// differs is written, and every write is read back. Port of
/// ProfileEngine.swift. Doesn't use ConfigureAwait(false), so progress and
/// the stop check run on the caller's (UI) thread.
public sealed class ProfileEngine(IProfileRig rig, IReadOnlyList<ProfileItem>? items = null)
{
    private const int UnansweredBeforeAsking = 5;

    private readonly IReadOnlyList<ProfileItem> _items = items ?? ProfileCatalog.Items;
    /// Reads in a row without any answer; "?;" is one.
    private int _unanswered;

    /// Every setting the rig answers now. One it doesn't answer in this mode
    /// (e.g. AGC in C4FM) is left out; a lost link throws, and so does a radio that has
    /// gone silent, whose settings would all look left out.
    public async Task<Dictionary<string, string>> CaptureAsync(Action<int, int>? progress = null, CancellationToken cancellationToken = default)
    {
        var values = new Dictionary<string, string>();
        _unanswered = 0;
        for (var i = 0; i < _items.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await ReadAsync(_items[i]) is { } value)
            {
                values[_items[i].Id] = value;
            }
            if (_unanswered >= UnansweredBeforeAsking || (_unanswered > 0 && i == _items.Count - 1))
            {
                if (await rig.ReadAsync("FA") is null)
                {
                    throw new RigctldError(Loc.S("profiles.radioSilent"));
                }
                _unanswered = 0;
            }
            progress?.Invoke(i + 1, _items.Count);
        }
        return values;
    }

    /// What applying profile over current would change, in write order.
    /// Settings missing from either side are left alone.
    public List<ProfileChange> Differences(IReadOnlyDictionary<string, string> profile, IReadOnlyDictionary<string, string> current)
    {
        var changes = new List<ProfileChange>();
        foreach (var item in _items)
        {
            if (!IsRelevant(item.Id, profile)
                || !profile.TryGetValue(item.Id, out var wanted)
                || !current.TryGetValue(item.Id, out var now))
            {
                continue;
            }
            var target = item.Normalized(wanted);
            if (item.Accepts(target) && item.Normalized(now) != target)
            {
                changes.Add(new ProfileChange(item.Id, now, target));
            }
        }
        return changes;
    }

    /// Writes profile's values for groups. Operating state goes first and is
    /// read just before each write, since one write moves others (a new band
    /// brings its own mode). The function settings are then read again,
    /// because they're now the new band's and mode's. The menu doesn't
    /// depend on either, so current — the capture the differences were shown
    /// from — is used for it.
    public async Task<ProfileApplyReport> ApplyAsync(
        IReadOnlyDictionary<string, string> profile,
        IReadOnlyDictionary<string, string> current,
        IReadOnlySet<ProfileGroup> groups,
        Func<bool>? shouldStop = null,
        Action<int, int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var selected = _items
            .Where(item => groups.Contains(item.Group) && profile.ContainsKey(item.Id) && IsRelevant(item.Id, profile))
            .ToList();
        var report = new ProfileApplyReport();
        for (var i = 0; i < selected.Count; i++)
        {
            var item = selected[i];
            progress?.Invoke(i, selected.Count);
            var target = item.Normalized(profile[item.Id]);
            if (!item.Accepts(target))
            {
                continue;
            }
            var now = item.Id.StartsWith("EX", StringComparison.Ordinal)
                ? current.GetValueOrDefault(item.Id)
                : await ReadAsync(item);
            // Not answering now means not settable now (no such setting in
            // this mode); SET menu items the capture didn't have likewise.
            if (now is null || item.Normalized(now) == target)
            {
                continue;
            }
            if (cancellationToken.IsCancellationRequested || shouldStop?.Invoke() == true)
            {
                report.Stopped = true;
                break;
            }
            await WriteAsync(item, target);
            var after = await ReadAsync(item);
            if (after is not null && item.Normalized(after) == target)
            {
                report.Written++;
            }
            else
            {
                report.Failed.Add(item.Id);
            }
        }
        progress?.Invoke(selected.Count, selected.Count);
        return report;
    }

    /// Whether a profile's value for id means anything given the rest of it:
    /// a memory channel's frequency and mode are the channel's, not the
    /// VFO's, and a channel number only matters in memory mode.
    public static bool IsRelevant(string id, IReadOnlyDictionary<string, string> profile)
    {
        string? Value(string key) => profile.GetValueOrDefault(key);
        var split = Value("ST") == "1";
        return id switch
        {
            "MC0" => Value("VM0") == "11",
            "FA" or "MD0" => Value("VM0") != "11",
            "MC1" => Value("VM1") == "11",
            "MD1" => Value("VM1") != "11",
            // In split "FB" is MAIN's TX VFO, whatever SUB is doing.
            "FB" => split || Value("VM1") != "11",
            // Split sets the single display itself.
            "FR" => !split,
            // PMS and the other memory kinds aren't set from here.
            "VM0" or "VM1" => Value(id) is "00" or "11",
            _ => true,
        };
    }

    private async Task<string?> ReadAsync(ProfileItem item)
    {
        var value = await AnswerAsync(item.Id);
        if (value is null || !item.Accepts(value))
        {
            return null;
        }
        // With RX CLAR on, "FA" answers the clarified frequency; keep the
        // VFO's, or writing it back would add the offset twice.
        if (item.Id == "FA"
            && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var hz)
            && (await AnswerAsync("CF000"))?.StartsWith('1') == true
            && int.TryParse(await AnswerAsync("CF001"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var offset))
        {
            value = (hz - offset).ToString("000000000", CultureInfo.InvariantCulture);
        }
        return value;
    }

    /// The value part of a read's answer; null when the rig says "?;",
    /// answers something else, or not at all.
    private async Task<string?> AnswerAsync(string command)
    {
        var reply = await rig.ReadAsync(command);
        _unanswered = reply is null ? _unanswered + 1 : 0;
        if (reply is null || !reply.StartsWith(command, StringComparison.Ordinal))
        {
            return null;
        }
        var value = reply[command.Length..];
        return value.EndsWith(';') ? value[..^1] : value;
    }

    private async Task WriteAsync(ProfileItem item, string value)
    {
        switch (item.Id)
        {
            case "VM0" when value == "11":
                // The rig ignores "VM011" unless "MC0" was written just before.
                if (await AnswerAsync("MC0") is { } channel)
                {
                    await rig.WriteAsync("MC0" + channel);
                }
                await rig.WriteAsync("VM011");
                break;
            case "VM1":
                await rig.SetSubVfoMemoryModeAsync(value == "11");
                break;
            default:
                if (value.Contains(' '))
                {
                    await rig.WriteTextAsync(item.Id, value);
                }
                else
                {
                    await rig.WriteAsync(item.Id + value);
                }
                break;
        }
    }
}
