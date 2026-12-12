using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// WpsdPages.LiveCallsignFromJson against WPSD's
/// `/api/?limit=1&names=false&country=false` replies — the Mac's
/// WPSDCallsignMonitorTests (Tests/FTX1CoreTests/), same cases. The ended
/// row is a real reply from the user's hotspot (2026-12-12); the others
/// change only the fields the parser looks at.
public class WpsdPagesTests
{
    private static string Row(string mode = "YSF", string callsign = "DO2EN", string src = "Net", string duration = "") =>
        $$"""[{"time_utc":"2026-12-12 18:47:22","mode":"{{mode}}","callsign":"{{callsign}}","callsign_suffix":"","target":"DG-ID 0 at DO2EN","src":"{{src}}","duration":"{{duration}}","loss":"0%"}]""";

    [Fact]
    public void EndedTransmissionIsNotLive() =>
        Assert.Equal(new WpsdPages.LiveCaller(null), WpsdPages.LiveCallsignFromJson(Row(duration: "1.2")));

    [Fact]
    public void LiveNetworkCallerIsReported() =>
        Assert.Equal(new WpsdPages.LiveCaller("DO2EN"), WpsdPages.LiveCallsignFromJson(Row()));

    [Fact]
    public void OwnRfTransmissionIsNotReported() =>
        Assert.Equal(new WpsdPages.LiveCaller(null), WpsdPages.LiveCallsignFromJson(Row(src: "RF")));

    [Fact]
    public void OtherModesAreNotReported() =>
        Assert.Equal(new WpsdPages.LiveCaller(null), WpsdPages.LiveCallsignFromJson(Row(mode: "DMR Slot 2", callsign: "W1AW")));

    [Theory]
    [InlineData("DO2EN-ROB", "DO2EN")]
    [InlineData(" W1AW/P ", "W1AW")]
    public void CallsignIsCutAtSuffix(string callsign, string expected) =>
        Assert.Equal(new WpsdPages.LiveCaller(expected), WpsdPages.LiveCallsignFromJson(Row(callsign: callsign)));

    [Fact]
    public void EmptyListMeansNoCaller() =>
        Assert.Equal(new WpsdPages.LiveCaller(null), WpsdPages.LiveCallsignFromJson("[]"));

    [Theory]
    [InlineData("<html>404</html>")]
    [InlineData("""{"error":"x"}""")]
    [InlineData("""[{"mode":"YSF"}]""")]
    public void UnusableReplyRaisesNothing(string reply) =>
        Assert.Null(WpsdPages.LiveCallsignFromJson(reply));

    [Fact]
    public void HtmlFallbackStillParsesALiveCaller()
    {
        // WPSD's real shape: the Src cell is never closed (caller_details_table.php).
        const string html = """<tr><td><a href="https://www.qrz.com/db/W4BTJ" target="_blank">W4BTJ</a></td> <td class='text-center' style='font-size:1.3em;'>Net<td class='text-center' style="background:#d11141;">TX 3+ sec</td></tr>""";
        Assert.Equal("W4BTJ", WpsdPages.LiveCallsignFromHtml(html));
    }
}
