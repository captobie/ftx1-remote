using System.Globalization;
using System.Text;
using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services;

/// A log of the app's own: an ADIF file that only ever grows. Any thread.
public sealed class AdifLog(string path)
{
    private readonly Lock _lock = new();

    public string Path { get; } = path;

    /// On the disk when it returns. Throws IOException or UnauthorizedAccessException.
    public void Append(LoggedQso qso) => Append([Encoding.UTF8.GetBytes(AdifRecord.Record(qso))]);

    /// Every QSO in it; none when there is no file yet.
    public List<WorkedStations.Qso> Read() => File.Exists(Path) ? [.. Records(File.ReadAllBytes(Path)).Select(r => r.Qso).OfType<WorkedStations.Qso>()] : [];

    /// Adds another log's QSOs, each as it is written there, except those already here:
    /// the same call, start and band. Returns how many were added and how many
    /// were here. Throws like <see cref="Append(LoggedQso)"/>.
    public (int Added, int Present) Import(string other)
    {
        var records = Records(File.ReadAllBytes(other)).Where(r => r.Qso is not null).ToList();
        var known = Read().Select(Key).ToHashSet();
        var added = records.Where(r => known.Add(Key(r.Qso!))).Select(r => r.Text).ToList();
        if (added.Count > 0)
        {
            Append(added);
        }
        return (added.Count, records.Count - added.Count);

        // To the minute: many programs write no seconds.
        static (string, long, string) Key(WorkedStations.Qso qso) =>
            (qso.Call.ToUpperInvariant(), qso.Date.UtcTicks / TimeSpan.TicksPerMinute, qso.Band.ToLowerInvariant());
    }

    private void Append(IEnumerable<byte[]> records)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            using var file = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.Read);
            using var text = new MemoryStream();
            if (file.Position == 0)
            {
                text.Write(Encoding.ASCII.GetBytes($"FTX1 Remote's log\n<adif_ver:5>3.1.4\n{AdifRecord.Field("programid", AdifRecord.ProgramId)}\n<EOH>\n"));
            }
            else
            {
                text.WriteByte((byte)'\n');   // whatever a crash left there ends here
            }
            foreach (var record in records)
            {
                text.Write(record);
                text.WriteByte((byte)'\n');
            }
            file.Write(text.GetBuffer(), 0, (int)text.Length);
            file.Flush(flushToDisk: true);
        }
    }

    /// Each record as it stands, and what of it is needed here: null without a call or
    /// a date. Lengths count bytes in some programs' files and characters in others', so
    /// after each value the next "&lt;" is looked for.
    internal static IEnumerable<(byte[] Text, WorkedStations.Qso? Qso)> Records(byte[] file)
    {
        // One character per byte.
        var text = Encoding.Latin1.GetString(file);
        var header = text.IndexOf("<eoh>", StringComparison.OrdinalIgnoreCase);
        var at = header < 0 ? 0 : header + 5;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var start = -1;
        while ((at = text.IndexOf('<', at)) >= 0)
        {
            var end = text.IndexOf('>', at);
            if (end < 0)
            {
                yield break;
            }
            if (text.LastIndexOf('<', end) is var inner && inner > at)
            {
                at = inner;   // a tag that was never finished
            }
            if (start < 0)
            {
                start = at;
            }
            var tag = text[(at + 1)..end].Split(':');
            if (tag.Length == 1 && tag[0].Trim().Equals("eor", StringComparison.OrdinalIgnoreCase))
            {
                yield return (file[start..(end + 1)], Qso(fields));
                fields.Clear();
                start = -1;
                at = end + 1;
            }
            else if (tag.Length > 1 && int.TryParse(tag[1], NumberStyles.None, CultureInfo.InvariantCulture, out var length) && length <= text.Length - end - 1)
            {
                var name = tag[0].Trim();
                if (name.Equals("call", StringComparison.OrdinalIgnoreCase) && fields.ContainsKey("call"))
                {
                    fields.Clear();   // the record before was never finished
                    start = at;
                }
                fields[name] = Encoding.UTF8.GetString(file, end + 1, length).Trim();
                at = end + 1 + length;
            }
            else
            {
                at++;
            }
        }
    }

    private static WorkedStations.Qso? Qso(Dictionary<string, string> fields)
    {
        var call = fields.GetValueOrDefault("call", "").ToUpperInvariant();
        var time = fields.GetValueOrDefault("time_on", "").PadRight(6, '0');
        if (call.Length == 0 || !DateTimeOffset.TryParseExact(fields.GetValueOrDefault("qso_date", "") + time[..6], "yyyyMMddHHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
        {
            return null;
        }
        var band = fields.GetValueOrDefault("band", "");
        if (band.Length == 0 && double.TryParse(fields.GetValueOrDefault("freq", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var mhz)
            && mhz is > 0 and < 1e6)
        {
            band = BandPlan.BandContaining((long)Math.Round(mhz * 1e6))?.Name ?? "";
        }
        var submode = fields.GetValueOrDefault("submode", "");
        return new(call, band, submode.Length > 0 ? submode : fields.GetValueOrDefault("mode", ""), date);
    }
}
