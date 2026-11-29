namespace FTX1RemoteWindows.Services.DxCluster;

/// Where each DX spot's callsign tag goes on the MyKiwiSDR waterfall's spot
/// strip — the Mac's DXSpotLayout: two rows of tags, each centred on its
/// frequency and kept inside the strip. The newest and most-spotted get their
/// place first; a spot whose tag fits on neither row still gets its tick.
/// WinUI-free (unit-tested).
public static class DxSpotLayout
{
    public readonly record struct Box(double X, double Y, double Width, double Height)
    {
        public double Right => X + Width;
        public bool Intersects(Box other) =>
            X < other.Right && other.X < Right && Y < other.Y + other.Height && other.Y < Y + Height;
    }

    /// Box null = no room for its tag (tick only).
    public sealed record Tag(DxSpot Spot, Box? Box, double X);

    public const double RowHeight = 15;
    public const int Rows = 2;
    public const double Height = RowHeight * Rows + 2;
    private const double Gap = 3;

    public static List<Tag> Place(IReadOnlyList<DxSpot> spots, Func<long, double> x, double width, double charWidth = 6.6)
    {
        var order = Enumerable.Range(0, spots.Count)
            .OrderByDescending(i => spots[i].ReceivedAtUtc)
            .ThenByDescending(i => spots[i].Count)
            .ThenBy(i => spots[i].FrequencyHz)
            .ToList();
        var taken = Enumerable.Range(0, Rows).Select(_ => new List<Box>()).ToArray();
        var boxes = new Box?[spots.Count];
        foreach (var index in order)
        {
            var centre = x(spots[index].FrequencyHz);
            if (centre < 0 || centre > width)
            {
                continue;
            }
            var tagWidth = spots[index].DxCall.Length * charWidth + 8;
            var left = Math.Min(Math.Max(centre - tagWidth / 2, 0), Math.Max(width - tagWidth, 0));
            for (var row = 0; row < Rows; row++)
            {
                var box = new Box(left, row * (RowHeight + 1), tagWidth, RowHeight);
                var padded = box with { X = box.X - Gap / 2, Width = box.Width + Gap };
                if (!taken[row].Any(t => t.Intersects(padded)))
                {
                    taken[row].Add(padded);
                    boxes[index] = box;
                    break;
                }
            }
        }
        var tags = new List<Tag>();
        for (var i = 0; i < spots.Count; i++)
        {
            var centre = x(spots[i].FrequencyHz);
            if (centre >= 0 && centre <= width)
            {
                tags.Add(new Tag(spots[i], boxes[i], centre));
            }
        }
        return tags;
    }

    /// Full colour up to 5 minutes old, fading to 45% at DxSpotStore.MaxAge.
    public static double Opacity(TimeSpan age)
    {
        var fresh = TimeSpan.FromMinutes(5);
        if (age <= fresh)
        {
            return 1;
        }
        var t = Math.Min((age - fresh) / (DxSpotStore.MaxAge - fresh), 1);
        return 1 - 0.55 * t;
    }
}
