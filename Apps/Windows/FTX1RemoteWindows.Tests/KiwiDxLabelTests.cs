using System.Text;
using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The Mac's KiwiDXLabelTests, case for case.
public class KiwiDxLabelTests
{
    /// Trimmed from a real v1.902 reply.
    private const string Reply =
        """[{"t":4,"n":875,"s":1798074938,"m":994,"f":0,"pe":0,"fe":0,"tc":[2,14]},"""
        + """{"g":553,"f":9459.000,"lo":0,"hi":0,"o":0,"s":0,"fl":65202,"b":0,"e":2400,"i":"FAX%20NZL","n":"ZKLF","p":"fax%2c%2a"},"""
        + """{"g":557,"f":10000.000,"lo":0,"hi":0,"o":0,"s":0,"fl":65104,"b":0,"e":2400,"i":"WWVH%20%2f%20WWV","n":"say%20%22hi%22"}]""";

    [Fact]
    public void ParsesAReplyKeepingEncodedQuotesInsideStrings()
    {
        var payload = KiwiDxProtocol.MarkerPayload(Encoding.UTF8.GetBytes("MSG mkr=" + Reply));
        Assert.NotNull(payload);
        var labels = KiwiDxProtocol.Parse(payload!, KiwiDxDatabase.Stored)!;
        Assert.Equal(new[] { "FAX NZL", "WWVH / WWV" }, labels.Select(l => l.Name));
        Assert.Equal(new[] { 9_459_000, 10_000_000 }, labels.Select(l => l.FrequencyHz));
        Assert.Equal("say \"hi\"", labels[1].Notes);
        // 65202 = 0xFEB2: USB, type 11 (FAX), so the tag sits 1.5 kHz up.
        Assert.Equal(KiwiSdrMode.Usb, labels[0].Mode);
        Assert.Equal(11, labels[0].TypeIndex);
        Assert.Equal(9_460_500, labels[0].DisplayHz);
        // 65104 = 0xFE50: AM, type 5 (Time), at the carrier.
        Assert.Equal(KiwiSdrMode.Am, labels[1].Mode);
        Assert.Equal(5, labels[1].TypeIndex);
        Assert.Equal(10_000_000, labels[1].DisplayHz);
    }

    [Fact]
    public void EiBiTypesAndOffSchedule()
    {
        var label = KiwiDxProtocol.Parse(
            """[{"t":4},{"g":1,"f":9895,"lo":600,"hi":2650,"fl":261938,"i":"ALE"}]""", KiwiDxDatabase.EiBi)!.Single();
        Assert.Equal(3, label.TypeIndex);
        Assert.True(label.IsOffSchedule);
        Assert.Equal(9_896_625, label.DisplayHz);
    }

    [Fact]
    public void AnEmptyListIsAnAnswerAndOtherRepliesArent()
    {
        Assert.Empty(KiwiDxProtocol.Parse("""[{"t":4}]""", KiwiDxDatabase.Stored)!);
        Assert.Null(KiwiDxProtocol.Parse("""[{"t":2}]""", KiwiDxDatabase.Stored));
        Assert.Null(KiwiDxProtocol.Parse("nonsense", KiwiDxDatabase.Stored));
        Assert.Null(KiwiDxProtocol.MarkerPayload("MSG admin_mkr=[]"u8));
    }

    [Fact]
    public void RequestAndConfiguration()
    {
        Assert.Equal(
            "SET MARKER db=0 min=9900.000 max=10100.000 zoom=7 width=1024 eibi_types_mask=0xffffffff filter_tod=1 anti_clutter=1",
            KiwiDxProtocol.Request(KiwiDxDatabase.Stored, 9_900_000, 10_100_000, 7, 1024));
        Assert.Equal(KiwiDxDatabase.Community, KiwiDxProtocol.DefaultDatabase("""{"dx_default_db":2}"""));
        Assert.Equal(new[] { "cyan", "" }, KiwiDxProtocol.TypeColors("""{"dx_type":[{"color":"cyan"},{}]}""")!);
    }

    [Fact]
    public void Colours()
    {
        Assert.Equal(new KiwiCssColor(255, 182, 193), KiwiCssColor.Parse("lightPink"));
        Assert.Equal(new KiwiCssColor(255, 0, 0), KiwiCssColor.Parse("hsl(0,100%,50%)"));
        Assert.Equal(new KiwiCssColor(0, 255, 0), KiwiCssColor.Parse("#0f0"));
        Assert.Null(KiwiCssColor.Parse(""));
    }

    [Fact]
    public void LayoutStacksAndNamesHiddenLabels()
    {
        var labels = Enumerable.Range(0, 5).Select(i => new KiwiDxLabel(i, 10_000_000, $"STATION{i}")).ToList();
        var tags = KiwiDxLabelLayout.Place(labels, _ => 200, 400);
        Assert.Equal(KiwiDxLabelLayout.Rows, tags.Count(t => t.Box is not null));
        Assert.Equal(new[] { 0, 3, 4 }, tags[0].Covered.Select(l => l.Id));
    }

    [Fact]
    public void LayoutLeavesOutLabelsOutsideTheViewAndShortensLongNames()
    {
        KiwiDxLabel[] labels = [new(1, 1, "A very long station name indeed")];
        Assert.Empty(KiwiDxLabelLayout.Place(labels, _ => -10, 400));
        Assert.Equal(KiwiDxLabelLayout.MaxCharacters, KiwiDxLabelLayout.Title(labels[0]).Length);
    }

    [Fact]
    public void TheSwitchClearsTheListAndSaves()
    {
        bool? saved = null;
        var store = new KiwiDxLabelStore(enabled: true, save: value => saved = value);
        store.Receive(Reply);
        Assert.Equal(2, store.Labels.Count);
        store.SetEnabled(false);
        Assert.Empty(store.Labels);
        Assert.False(saved);
        store.Receive(Reply);
        Assert.Empty(store.Labels);
    }
}
