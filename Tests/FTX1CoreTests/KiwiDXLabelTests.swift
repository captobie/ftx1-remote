import XCTest
@testable import FTX1Core

final class KiwiDXLabelTests: XCTestCase {
    /// Trimmed from a real v1.902 reply.
    private let reply = """
    [{"t":4,"n":875,"s":1798074938,"m":994,"f":0,"pe":0,"fe":0,"tc":[2,14]},\
    {"g":553,"f":9459.000,"lo":0,"hi":0,"o":0,"s":0,"fl":65202,"b":0,"e":2400,"i":"FAX%20NZL","n":"ZKLF","p":"fax%2c%2a"},\
    {"g":557,"f":10000.000,"lo":0,"hi":0,"o":0,"s":0,"fl":65104,"b":0,"e":2400,"i":"WWVH%20%2f%20WWV","n":"say%20%22hi%22"}]
    """

    func testParsesAReplyKeepingEncodedQuotesInsideStrings() throws {
        var frame = Data("MSG mkr=".utf8)
        frame.append(Data(reply.utf8))
        let payload = try XCTUnwrap(KiwiDXProtocol.markerPayload(frame: frame))
        let labels = try XCTUnwrap(KiwiDXProtocol.parse(payload, database: .stored))
        XCTAssertEqual(labels.map(\.name), ["FAX NZL", "WWVH / WWV"])
        XCTAssertEqual(labels.map(\.frequencyHz), [9_459_000, 10_000_000])
        XCTAssertEqual(labels[1].notes, "say \"hi\"")
        // 65202 = 0xFEB2: USB, type 11 (FAX), so the tag sits 1.5 kHz up.
        XCTAssertEqual(labels[0].mode, .usb)
        XCTAssertEqual(labels[0].typeIndex, 11)
        XCTAssertEqual(labels[0].displayHz, 9_460_500)
        // 65104 = 0xFE50: AM, type 5 (Time), at the carrier.
        XCTAssertEqual(labels[1].mode, .am)
        XCTAssertEqual(labels[1].typeIndex, 5)
        XCTAssertEqual(labels[1].displayHz, 10_000_000)
    }

    func testEiBiTypesAndOffSchedule() throws {
        let json = "[{\"t\":4},{\"g\":1,\"f\":9895,\"lo\":600,\"hi\":2650,\"fl\":261938,\"i\":\"ALE\"}]"
        let label = try XCTUnwrap(KiwiDXProtocol.parse(Data(json.utf8), database: .eibi)?.first)
        XCTAssertEqual(label.typeIndex, 3)
        XCTAssertTrue(label.isOffSchedule)
        XCTAssertEqual(label.displayHz, 9_896_625)
    }

    func testAnEmptyListIsAnAnswerAndOtherRepliesArent() {
        XCTAssertEqual(KiwiDXProtocol.parse(Data("[{\"t\":4}]".utf8), database: .stored), [])
        XCTAssertNil(KiwiDXProtocol.parse(Data("[{\"t\":2}]".utf8), database: .stored))
        XCTAssertNil(KiwiDXProtocol.parse(Data("nonsense".utf8), database: .stored))
        XCTAssertNil(KiwiDXProtocol.markerPayload(frame: Data("MSG admin_mkr=[]".utf8)))
    }

    func testRequestAndConfiguration() {
        XCTAssertEqual(
            KiwiDXProtocol.request(database: .stored, lowHz: 9_900_000, highHz: 10_100_000, zoom: 7, width: 1024),
            "SET MARKER db=0 min=9900.000 max=10100.000 zoom=7 width=1024 eibi_types_mask=0xffffffff filter_tod=1 anti_clutter=1")
        XCTAssertEqual(KiwiDXProtocol.defaultDatabase(configJSON: "{\"dx_default_db\":2}"), .community)
        XCTAssertEqual(KiwiDXProtocol.typeColors(configJSON: "{\"dx_type\":[{\"color\":\"cyan\"},{}]}"), ["cyan", ""])
    }

    func testColours() {
        XCTAssertEqual(KiwiCSSColor(css: "lightPink"), KiwiCSSColor(red: 1, green: 182.0 / 255, blue: 193.0 / 255))
        XCTAssertEqual(KiwiCSSColor(css: "hsl(0,100%,50%)"), KiwiCSSColor(red: 1, green: 0, blue: 0))
        XCTAssertEqual(KiwiCSSColor(css: "#0f0"), KiwiCSSColor(red: 0, green: 1, blue: 0))
        XCTAssertNil(KiwiCSSColor(css: ""))
    }

    func testLayoutStacksAndNamesHiddenLabels() {
        let labels = (0..<5).map { KiwiDXLabel(id: $0, frequencyHz: 10_000_000, name: "STATION\($0)") }
        let tags = KiwiDXLabelLayout.place(labels, x: { _ in 200 }, width: 400)
        XCTAssertEqual(tags.filter { $0.rect != nil }.count, KiwiDXLabelLayout.rows)
        XCTAssertEqual(tags.first?.covered.map(\.id), [0, 3, 4])
    }

    func testLayoutLeavesOutLabelsOutsideTheViewAndShortensLongNames() {
        let labels = [KiwiDXLabel(id: 1, frequencyHz: 1, name: "A very long station name indeed")]
        XCTAssertTrue(KiwiDXLabelLayout.place(labels, x: { _ in -10 }, width: 400).isEmpty)
        XCTAssertEqual(KiwiDXLabelLayout.title(labels[0]).count, KiwiDXLabelLayout.maxCharacters)
    }
}
