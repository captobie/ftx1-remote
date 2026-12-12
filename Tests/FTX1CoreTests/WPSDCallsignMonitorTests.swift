import Foundation
import Testing
@testable import FTX1Core

/// `WPSDCallsignMonitor.liveCallsign(inLastHeardJSON:)` against WPSD's
/// `/api/?limit=1&names=false&country=false` replies. The ended row is a
/// real reply from the user's hotspot (2026-12-12); the others change only
/// the fields the parser looks at.
struct WPSDCallsignMonitorTests {
    private func parse(_ json: String) -> WPSDCallsignMonitor.LiveCallsign? {
        WPSDCallsignMonitor.liveCallsign(inLastHeardJSON: Data(json.utf8))
    }

    private func row(mode: String = "YSF", callsign: String = "DO2EN", src: String = "Net", duration: String = "") -> String {
        #"[{"time_utc":"2026-12-12 18:47:22","mode":"\#(mode)","callsign":"\#(callsign)","callsign_suffix":"","target":"DG-ID 0 at DO2EN","src":"\#(src)","duration":"\#(duration)","loss":"0%"}]"#
    }

    @Test func endedTransmissionIsNotLive() {
        #expect(parse(row(duration: "1.2")) == .init(value: nil))
    }

    @Test func liveNetworkCallerIsReported() {
        #expect(parse(row()) == .init(value: "DO2EN"))
    }

    @Test func ownRFTransmissionIsNotReported() {
        #expect(parse(row(src: "RF")) == .init(value: nil))
    }

    @Test func otherModesAreNotReported() {
        #expect(parse(row(mode: "DMR Slot 2", callsign: "W1AW")) == .init(value: nil))
    }

    @Test func callsignIsCutAtSuffix() {
        #expect(parse(row(callsign: "DO2EN-ROB")) == .init(value: "DO2EN"))
        #expect(parse(row(callsign: " W1AW/P ")) == .init(value: "W1AW"))
    }

    @Test func emptyListMeansNoCaller() {
        #expect(parse("[]") == .init(value: nil))
    }

    @Test func unusableReplyReportsNothing() {
        #expect(parse("<html>404</html>") == nil)
        #expect(parse(#"{"error":"x"}"#) == nil)
    }
}
