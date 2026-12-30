using System.Text;
using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// WpsdControlClient's parsers — the Mac's WPSDControlTests, same cases.
/// Fixtures follow WPSD-WebCode's own output (api/index.php,
/// mmdvmhost/ysf_manager.php, admin/system_api.php).
public class WpsdControlTests
{
    private static byte[] Bytes(string s) => Encoding.UTF8.GetBytes(s);

    [Theory]
    [InlineData(" http://wpsd/ ", "wpsd")]
    [InlineData("HTTP://100.75.175.9:80//", "100.75.175.9:80")]
    [InlineData("wpsd.local", "wpsd.local")]
    [InlineData("", "")]
    public void APastedAddress(string typed, string host) => Assert.Equal(host, WpsdControlClient.NormalizeHost(typed));

    [Fact]
    public void LastHeardRows()
    {
        const string json = """
        [{"time_utc":"2026-12-12 23:23:53","mode":"YSF","callsign":"K6OWF","callsign_suffix":"","target":"DG-ID 0 at K6OWF","src":"Net","duration":"","loss":""},
         {"time_utc":"2026-12-12 23:23:49","mode":"YSF","callsign":"AI5Q","callsign_suffix":"ROB","target":"DG-ID 0","src":"RF","duration":"41.6","loss":"0%"}]
        """;
        var rows = WpsdControlClient.LastHeard(Bytes(json));
        Assert.NotNull(rows);
        Assert.Equal(2, rows!.Count);
        Assert.True(rows[0].IsLive);
        Assert.Null(rows[0].DurationSeconds);
        Assert.Equal("DG-ID 0 at K6OWF", rows[0].Target);
        Assert.Equal("AI5Q", rows[1].Callsign);
        Assert.Equal("ROB", rows[1].Suffix);
        Assert.Equal(41.6, rows[1].DurationSeconds);
        Assert.False(rows[1].IsLive);
        Assert.Equal("RF", rows[1].Source);
        Assert.Equal("0%", rows[1].Loss);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_797_117_829).UtcDateTime, rows[1].Date);
    }

    [Fact]
    public void LastHeardRejectsOtherReplies()
    {
        Assert.Null(WpsdControlClient.LastHeard(Bytes("<html>")));
        Assert.Empty(WpsdControlClient.LastHeard(Bytes("[]"))!);
    }

    private const string AdminHtml = """
    <div class="ysf-body">
    <form action="//wpsd/admin/index.php?func=ysf_man" method="post">
    <select name="ysfLinkHost" class="ysfLinkHost" style="width:100%;">
    <option value="none" >None</option>
    <option value="YSF00001" >YSF00001 - Parrot</option>
    <option value="YSF00002" >YSF00002 - Link YSF2DMR</option>
    <option value="YSF12345" selected="selected">YSF12345 - America-Link - USA &amp; Canada</option>
    <option value="FCS00290" >FCS00290 - Deutschland</option>
    <option value="YSF12345" >YSF12345 - duplicate</option>
    </select>
    </div>
    <div class="ysf-status-box">
        <span class="CheckLink"> [In Room]  America Link (YSF12345)</span>
    </div>
    <select name="other"><option value="YSF99999">YSF99999 - not the list</option></select>
    """;

    [Fact]
    public void ReflectorList()
    {
        var page = WpsdControlClient.ReflectorPage(AdminHtml);
        Assert.NotNull(page);
        Assert.Equal(["YSF00001", "YSF00002", "YSF12345", "FCS00290"], page!.Reflectors.Select(r => r.Id));
        Assert.Equal("Parrot", page.Reflectors[0].Name);
        Assert.Equal("America-Link - USA & Canada", page.Reflectors[2].Name);
        Assert.Equal("[In Room] America Link (YSF12345)", page.CurrentLink);
        Assert.Equal("YSF12345", page.CurrentReflectorId);
    }

    [Fact]
    public void NotLinked()
    {
        var page = WpsdControlClient.ReflectorPage(AdminHtml.Replace(" [In Room]  America Link (YSF12345)", " Not Linked"));
        Assert.Equal("Not Linked", page!.CurrentLink);
        Assert.Null(page.CurrentReflectorId);
    }

    [Fact]
    public void PageWithoutManager() =>
        Assert.Null(WpsdControlClient.ReflectorPage("<html><body>Admin</body></html>"));

    [Fact]
    public void LinkReplies()
    {
        const string sent = """<div class="ysf-alert ysf-alert-success"><strong>Command Sent</strong><br>OK<br><br>Page reloading...</div></div></div></div>""";
        Assert.Equal((true, "OK"), WpsdControlClient.LinkOutcome(sent));
        const string refused = """<div class="ysf-alert ysf-alert-error"><strong>Error:</strong> No target specified. Please try again.<br>Page reloading...</div>""";
        Assert.Equal((false, "No target specified. Please try again."), WpsdControlClient.LinkOutcome(refused));
        Assert.Null(WpsdControlClient.LinkOutcome("<html></html>"));
    }

    [Fact]
    public void ReflectorIds()
    {
        Assert.True(WpsdControlClient.IsReflectorId("YSF12345"));
        Assert.True(WpsdControlClient.IsReflectorId("FCS00290"));
        Assert.False(WpsdControlClient.IsReflectorId("YSF"));
        Assert.False(WpsdControlClient.IsReflectorId("YSF12a45"));
        Assert.False(WpsdControlClient.IsReflectorId("none"));
        Assert.False(WpsdControlClient.IsReflectorId("DMR12345"));
    }

    [Fact]
    public void SystemReplies()
    {
        var ok = Assert.IsType<WpsdSystemActionResult.Succeeded>(
            WpsdControlClient.SystemActionResult(Bytes("""{"output":["done"],"exit_status":0}""")));
        Assert.Equal(["done"], ok.Output);
        var failed = Assert.IsType<WpsdSystemActionResult.Failed>(
            WpsdControlClient.SystemActionResult(Bytes("""{"output":null,"exit_status":1}""")));
        Assert.Equal(1, failed.ExitStatus);
        Assert.Empty(failed.Output);
        Assert.Null(WpsdControlClient.SystemActionResult(Bytes("""{"error":"Invalid action"}""")));
        Assert.Null(WpsdControlClient.SystemActionResult(Bytes("<html>")));
    }

    [Fact]
    public void FormEncoding() =>
        Assert.Equal("ysfMgrSubmit=Execute+Action&ysfLinkHost=YSF12345",
                     WpsdControlClient.FormEncoded([("ysfMgrSubmit", "Execute Action"), ("ysfLinkHost", "YSF12345")]));
}
