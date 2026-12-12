import Foundation
import Testing
@testable import FTX1Core

/// Fixtures follow WPSD-WebCode's own output (`api/index.php`,
/// `mmdvmhost/ysf_manager.php`, `admin/system_api.php`).
struct WPSDControlTests {
    @Test func lastHeardRows() throws {
        let json = #"""
        [{"time_utc":"2026-12-12 23:23:53","mode":"YSF","callsign":"K6OWF","callsign_suffix":"","target":"DG-ID 0 at K6OWF","src":"Net","duration":"","loss":""},
         {"time_utc":"2026-12-12 23:23:49","mode":"YSF","callsign":"AI5Q","callsign_suffix":"ROB","target":"DG-ID 0","src":"RF","duration":"41.6","loss":"0%"}]
        """#
        let rows = try #require(WPSDControlClient.lastHeard(inJSON: Data(json.utf8)))
        #expect(rows.count == 2)
        #expect(rows[0].isLive && rows[0].durationSeconds == nil)
        #expect(rows[0].target == "DG-ID 0 at K6OWF")
        #expect(rows[1].callsign == "AI5Q" && rows[1].suffix == "ROB")
        #expect(rows[1].durationSeconds == 41.6 && !rows[1].isLive)
        #expect(rows[1].source == "RF" && rows[1].loss == "0%")
        #expect(rows[1].date == Date(timeIntervalSince1970: 1_797_117_829))
    }

    @Test func lastHeardRejectsOtherReplies() {
        #expect(WPSDControlClient.lastHeard(inJSON: Data("<html>".utf8)) == nil)
        #expect(WPSDControlClient.lastHeard(inJSON: Data("[]".utf8)) == [])
    }

    static let adminHTML = """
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
    """

    @Test func reflectorList() throws {
        let page = try #require(WPSDControlClient.reflectorPage(inAdminHTML: Self.adminHTML))
        #expect(page.reflectors.map(\.id) == ["YSF00001", "YSF00002", "YSF12345", "FCS00290"])
        #expect(page.reflectors[0].name == "Parrot")
        #expect(page.reflectors[2].name == "America-Link - USA & Canada")
        #expect(page.currentLink == "[In Room] America Link (YSF12345)")
        #expect(page.currentReflectorID == "YSF12345")
    }

    @Test func notLinked() throws {
        let html = Self.adminHTML.replacingOccurrences(
            of: " [In Room]  America Link (YSF12345)", with: " Not Linked")
        let page = try #require(WPSDControlClient.reflectorPage(inAdminHTML: html))
        #expect(page.currentLink == "Not Linked")
        #expect(page.currentReflectorID == nil)
    }

    @Test func pageWithoutManager() {
        #expect(WPSDControlClient.reflectorPage(inAdminHTML: "<html><body>Admin</body></html>") == nil)
    }

    @Test func linkReplies() {
        let sent = """
        <div class="ysf-alert ysf-alert-success"><strong>Command Sent</strong><br>OK<br><br>Page reloading...</div></div></div></div>
        """
        #expect(WPSDControlClient.linkOutcome(inResponseHTML: sent) == .sent("OK"))
        let refused = """
        <div class="ysf-alert ysf-alert-error"><strong>Error:</strong> No target specified. Please try again.<br>Page reloading...</div>
        """
        #expect(WPSDControlClient.linkOutcome(inResponseHTML: refused) == .refused("No target specified. Please try again."))
        #expect(WPSDControlClient.linkOutcome(inResponseHTML: "<html></html>") == nil)
    }

    @Test func reflectorIDs() {
        #expect(WPSDControlClient.isReflectorID("YSF12345"))
        #expect(WPSDControlClient.isReflectorID("FCS00290"))
        #expect(!WPSDControlClient.isReflectorID("YSF"))
        #expect(!WPSDControlClient.isReflectorID("YSF12a45"))
        #expect(!WPSDControlClient.isReflectorID("none"))
        #expect(!WPSDControlClient.isReflectorID("DMR12345"))
    }

    @Test func systemReplies() {
        #expect(WPSDControlClient.systemActionResult(inJSON: Data(#"{"output":["done"],"exit_status":0}"#.utf8))
                == .succeeded(output: ["done"]))
        #expect(WPSDControlClient.systemActionResult(inJSON: Data(#"{"output":null,"exit_status":1}"#.utf8))
                == .failed(exitStatus: 1, output: []))
        #expect(WPSDControlClient.systemActionResult(inJSON: Data(#"{"error":"Invalid action"}"#.utf8)) == nil)
        #expect(WPSDControlClient.systemActionResult(inJSON: Data("<html>".utf8)) == nil)
    }

    @Test func formEncoding() {
        #expect(WPSDControlClient.formEncoded([("ysfMgrSubmit", "Execute Action"), ("ysfLinkHost", "YSF12345")])
                == "ysfMgrSubmit=Execute+Action&ysfLinkHost=YSF12345")
    }
}
