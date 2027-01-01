using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

public class KiwiBandBarLayoutTests
{
    private static readonly KiwiWaterfallGeometry Kiwi = new();

    private static IReadOnlyList<BandBarItem> Place(double middleHz, int zoom, double width, bool technician = false)
    {
        var start = Kiwi.Start(middleHz, zoom);
        return KiwiBandBarLayout.Place(Kiwi, start, zoom, width, technician, (text, size) => text.Length * size * 0.6);
    }

    private static List<string> Texts(IReadOnlyList<BandBarItem> items) => items.OfType<BandBarText>().Select(t => t.Text).ToList();

    [Fact]
    public void ShowsThePlanOnceTheBandFillsTheView()
    {
        // All of it, 30 MHz: the names that fit, on the top line.
        var wide = Place(15_000_000, 0, 1000);
        Assert.All(wide, item => Assert.True(item is BandBarBox { Y: < KiwiBandBarLayout.RowHeight } or BandBarText { CentreY: < KiwiBandBarLayout.RowHeight }));
        // 20 m, 234 kHz.
        var near = Texts(Place(14_100_000, 7, 1000));
        Assert.Contains(near, t => t.StartsWith("20m"));
        Assert.Contains("FT8", near);
        Assert.Contains(near, t => t.Contains("General"));
        Assert.Contains(Place(14_010_000, 9, 1000), item => item is BandBarBox { Hatched: true });
    }

    [Fact]
    public void TechnicianOnlyForThatLicense()
    {
        Assert.DoesNotContain(Texts(Place(28_400_000, 6, 1000)), t => t.Contains("Technician"));
        Assert.Contains(Texts(Place(28_400_000, 6, 1000, technician: true)), t => t.Contains("Technician"));
        Assert.True(KiwiBandBarLayout.ShowsTechnician("us.novice"));
        Assert.False(KiwiBandBarLayout.ShowsTechnician("us.general"));
    }

    /// Everywhere, at every zoom: nothing outside, no label on another.
    [Fact]
    public void LabelsStayInsideAndApart()
    {
        foreach (var width in new[] { 700.0, 1900 })
        {
            for (var zoom = 0; zoom <= 14; zoom++)
            {
                for (var hz = 500_000; hz < 30_000_000; hz += 700_000)
                {
                    var items = Place(hz, zoom, width);
                    Assert.All(items.OfType<BandBarBox>(), b => Assert.True(b.Width >= 0 && b.X >= -50 && b.X + b.Width <= width + 50, $"{b}"));
                    var labels = items.OfType<BandBarText>().Select(t => (t, Half: t.Text.Length * t.Size * 0.3)).ToList();
                    Assert.All(labels, l => Assert.True(l.t.CentreX - l.Half >= -1 && l.t.CentreX + l.Half <= width + 1, $"{l.t} at {width}"));
                    foreach (var row in labels.GroupBy(l => (int)(l.t.CentreY / (KiwiBandBarLayout.RowHeight + 1))))
                    {
                        var sorted = row.OrderBy(l => l.t.CentreX).ToList();
                        for (var i = 1; i < sorted.Count; i++)
                        {
                            Assert.True(sorted[i - 1].t.CentreX + sorted[i - 1].Half <= sorted[i].t.CentreX - sorted[i].Half + 1, $"{sorted[i - 1].t} and {sorted[i].t}, zoom {zoom}");
                        }
                    }
                }
            }
        }
    }
}
