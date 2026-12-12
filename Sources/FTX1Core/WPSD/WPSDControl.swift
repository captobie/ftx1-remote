import Foundation
import Security
import os

// The WPSD Control Panel's link to the hotspot (Mac, Tools → WPSD, since
// 2026-12-12). Everything here talks to the dashboard's own endpoints, read
// from WPSD-WebCode's source (repo.w0chp.net/WPSD-Dev):
//
// - `/api/` — the documented, unauthenticated JSON last-heard list
//   (`api/index.php`), the same one `WPSDCallsignMonitor` reads.
// - `/admin/?func=ysf_man` — the admin page's YSF Manager
//   (`mmdvmhost/ysf_manager.php`): GET lists the reflectors (an HTML
//   `<select name="ysfLinkHost">` built from YSFHosts.txt/FCSHosts.txt) and
//   shows the current link (`<span class="CheckLink">`); a POST with
//   `ysfMgrSubmit`, `ysfLinkHost` (YSFnnnnn, FCSnnnnn or none) and
//   `Link` (LINK/UNLINK) runs YSFGateway's `RemoteCommand <port> LinkYSF
//   <id>`/`UnLink`. Needs YSF and YSFGateway's remote commands enabled.
// - `/admin/system_api.php?action=…&format=json` — WPSD's documented system
//   API: `{"output": [...], "exit_status": n}`.
//
// `/admin/` is behind HTTP basic auth (lighttpd, `/var/www/.htpasswd`,
// user pi-star). The password goes over plain HTTP, as it does from a
// browser on the dashboard: fine over Tailscale or the home LAN.
//
// Every WPSD PHP request shares one session (`session_id('wpsdsession')`),
// so requests run one at a time on the hotspot: keep polling light.

/// The dashboard's admin login: the user name in `UserDefaults`
/// (`wpsd.adminUser`, "pi-star" when unset), the password in the keychain
/// (service "FTX1Remote-WPSD", account "admin"). Same pattern and the same
/// main-actor caveat as `LocalSDRPassword`: read and write off the main
/// actor, since macOS may show a keychain prompt.
public enum WPSDAdminCredentials {
    public static let userKey = "wpsd.adminUser"
    public static let defaultUser = "pi-star"

    nonisolated private static let service = "FTX1Remote-WPSD"
    nonisolated private static let account = "admin"

    public static var user: String {
        let saved = SettingsStore.defaults.string(forKey: userKey)?
            .trimmingCharacters(in: .whitespaces) ?? ""
        return saved.isEmpty ? defaultUser : saved
    }

    nonisolated private static var query: [String: Any] {
        [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
        ]
    }

    /// Empty when none is stored.
    nonisolated public static func readPassword(logSubsystem: String = "com.ftx1remote.mac") -> String {
        var query = query
        query[kSecReturnData as String] = true
        query[kSecMatchLimit as String] = kSecMatchLimitOne
        var item: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &item)
        guard status == errSecSuccess, let data = item as? Data else {
            if status != errSecItemNotFound {
                logger(logSubsystem).error("Reading the WPSD admin password failed: \(status)")
            }
            return ""
        }
        return String(decoding: data, as: UTF8.self)
    }

    /// Stores `password`; an empty one removes the item.
    nonisolated public static func writePassword(_ password: String, logSubsystem: String = "com.ftx1remote.mac") {
        guard !password.isEmpty else {
            let status = SecItemDelete(query as CFDictionary)
            if status != errSecSuccess && status != errSecItemNotFound {
                logger(logSubsystem).error("Removing the WPSD admin password failed: \(status)")
            }
            return
        }
        let data = Data(password.utf8)
        var status = SecItemUpdate(query as CFDictionary, [kSecValueData as String: data] as CFDictionary)
        if status == errSecItemNotFound {
            var add = query
            add[kSecValueData as String] = data
            add[kSecAttrLabel as String] = "FTX1Remote WPSD admin password"
            status = SecItemAdd(add as CFDictionary, nil)
        }
        if status != errSecSuccess {
            logger(logSubsystem).error("Storing the WPSD admin password failed: \(status)")
        }
    }

    nonisolated private static func logger(_ subsystem: String) -> Logger {
        Logger(subsystem: subsystem, category: "wpsd")
    }
}

/// One row of WPSD's `/api/` last-heard list.
public struct WPSDLastHeardEntry: Identifiable, Equatable, Sendable {
    /// time + callsign + mode: WPSD has no row id, and a station's next
    /// transmission always has a new time.
    public var id: String { "\(timeUTC)|\(callsign)|\(mode)" }
    /// "yyyy-MM-dd HH:mm:ss", UTC, as WPSD sends it.
    public let timeUTC: String
    public let date: Date?
    public let mode: String
    public let callsign: String
    public let suffix: String
    public let target: String
    /// "RF" or "Net".
    public let source: String
    /// Seconds; nil while the transmission is still live (WPSD's empty
    /// duration) or when WPSD sent something that isn't a number.
    public let durationSeconds: Double?
    public let isLive: Bool
    /// As WPSD sends it, e.g. "0%"; empty for RF and live rows.
    public let loss: String
}

/// A reflector in the hotspot's YSF Manager list.
public struct WPSDReflector: Identifiable, Equatable, Hashable, Sendable {
    /// What the manager posts: "YSF12345", "FCS00290", …
    public let id: String
    /// The option's text after the id, e.g. "America-Link - USA".
    public let name: String
}

/// The YSF Manager page: its reflector list and the current link.
public struct WPSDReflectorPage: Equatable, Sendable {
    public let reflectors: [WPSDReflector]
    /// The "Current Link" box as WPSD words it (translated by WPSD), e.g.
    /// "[In Room] America-Link (YSF12345)" or "Not Linked"; nil if the page
    /// had none.
    public let currentLink: String?
    /// The YSF/FCS id in `currentLink`, when it names one.
    public let currentReflectorID: String?
}

/// WPSD's system API actions offered in the panel.
public enum WPSDSystemAction: String, CaseIterable, Sendable {
    case restartServices = "restart_wpsd_services"
    case updateHostFiles = "update_hostfiles"
    case reboot = "reboot"
    case shutdown = "shutdown"

    /// How long to wait for the reply: the action runs before PHP answers.
    var timeout: TimeInterval {
        switch self {
        case .restartServices: 90
        case .updateHostFiles: 180
        case .reboot, .shutdown: 20
        }
    }

    /// Reboot/shut down may take the web server down before it answers.
    var mayDropConnection: Bool { self == .reboot || self == .shutdown }
}

public enum WPSDSystemActionResult: Equatable, Sendable {
    case succeeded(output: [String])
    case failed(exitStatus: Int, output: [String])
    /// The connection dropped or timed out, as it may for reboot/shut down:
    /// the command was most likely carried out.
    case sentNoReply
}

public enum WPSDControlError: Error, Equatable, Sendable {
    case noHost
    case noPassword
    /// 401: wrong user or password.
    case unauthorized
    /// The page wasn't there (an older WPSD, or not WPSD at all).
    case notFound
    case httpStatus(Int)
    case network(String)
    case unexpectedReply
    /// The admin page has no YSF Manager: YSF or YSFGateway's remote
    /// commands are off on the hotspot.
    case ysfManagerUnavailable
    /// The manager answered with its error box; WPSD's own text.
    case linkRefused(String)
}

/// Talks to one hotspot. A value type: make a new one when the host or the
/// login changes.
public struct WPSDControlClient: Sendable {
    public let host: String
    private let user: String
    private let password: String
    private let session: URLSession

    public init(host: String, user: String, password: String) {
        self.host = host.trimmingCharacters(in: .whitespacesAndNewlines)
        self.user = user
        self.password = password
        let configuration = URLSessionConfiguration.ephemeral
        // The Pi Zero's PHP is slow and every request waits its turn on the
        // shared session (see above).
        configuration.timeoutIntervalForRequest = 15
        configuration.httpCookieAcceptPolicy = .never
        configuration.httpShouldSetCookies = false
        session = URLSession(configuration: configuration)
    }

    // MARK: Last heard (no login)

    public func lastHeard(limit: Int = 30) async throws -> [WPSDLastHeardEntry] {
        let data = try await get("/api/?limit=\(limit)&names=false&country=false", authenticated: false)
        guard let rows = Self.lastHeard(inJSON: data) else { throw WPSDControlError.unexpectedReply }
        return rows
    }

    // MARK: Reflectors (login)

    public func reflectorPage() async throws -> WPSDReflectorPage {
        let data = try await get("/admin/?func=ysf_man", authenticated: true)
        let html = String(decoding: data, as: UTF8.self)
        guard let page = Self.reflectorPage(inAdminHTML: html) else {
            throw WPSDControlError.ysfManagerUnavailable
        }
        return page
    }

    /// Links to `reflectorID` ("YSF12345"/"FCS00290"), or unlinks with nil.
    /// Returns WPSD's "Command Sent" text (RemoteCommand's own output).
    @discardableResult
    public func link(to reflectorID: String?) async throws -> String {
        let target = reflectorID ?? "none"
        guard target == "none" || Self.isReflectorID(target) else { throw WPSDControlError.unexpectedReply }
        let form: [(String, String)] = [
            ("func", "ysf_man"),
            ("ysfLinkHost", target),
            ("Link", reflectorID == nil ? "UNLINK" : "LINK"),
            ("ysfMgrSubmit", "Execute Action"),
        ]
        let data = try await post("/admin/?func=ysf_man", form: form)
        let html = String(decoding: data, as: UTF8.self)
        switch Self.linkOutcome(inResponseHTML: html) {
        case .sent(let text): return text
        case .refused(let text): throw WPSDControlError.linkRefused(text)
        case nil: throw WPSDControlError.ysfManagerUnavailable
        }
    }

    // MARK: System API (login)

    public func run(_ action: WPSDSystemAction) async throws -> WPSDSystemActionResult {
        let data: Data
        do {
            data = try await get("/admin/system_api.php?action=\(action.rawValue)&format=json",
                                 authenticated: true, timeout: action.timeout)
        } catch WPSDControlError.network(_) where action.mayDropConnection {
            return .sentNoReply
        }
        if data.isEmpty, action.mayDropConnection { return .sentNoReply }
        guard let result = Self.systemActionResult(inJSON: data) else { throw WPSDControlError.unexpectedReply }
        return result
    }

    // MARK: HTTP

    private func url(_ path: String) throws -> URL {
        guard !host.isEmpty else { throw WPSDControlError.noHost }
        guard let url = URL(string: "http://\(host)\(path)") else { throw WPSDControlError.noHost }
        return url
    }

    private func authorize(_ request: inout URLRequest) throws {
        guard !password.isEmpty else { throw WPSDControlError.noPassword }
        let token = Data("\(user):\(password)".utf8).base64EncodedString()
        request.setValue("Basic \(token)", forHTTPHeaderField: "Authorization")
    }

    private func get(_ path: String, authenticated: Bool, timeout: TimeInterval? = nil) async throws -> Data {
        var request = URLRequest(url: try url(path))
        if let timeout { request.timeoutInterval = timeout }
        if authenticated { try authorize(&request) }
        return try await send(request)
    }

    private func post(_ path: String, form: [(String, String)]) async throws -> Data {
        var request = URLRequest(url: try url(path))
        request.httpMethod = "POST"
        try authorize(&request)
        request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        request.httpBody = Data(Self.formEncoded(form).utf8)
        return try await send(request)
    }

    private func send(_ request: URLRequest) async throws -> Data {
        let data: Data
        let response: URLResponse
        do {
            (data, response) = try await session.data(for: request)
        } catch {
            throw WPSDControlError.network(error.localizedDescription)
        }
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        switch status {
        case 200: return data
        case 401: throw WPSDControlError.unauthorized
        case 404: throw WPSDControlError.notFound
        default: throw WPSDControlError.httpStatus(status)
        }
    }

    // MARK: Parsing (static, tested)

    static func formEncoded(_ fields: [(String, String)]) -> String {
        var allowed = CharacterSet.alphanumerics
        allowed.insert(charactersIn: "-._*")
        return fields.map { key, value in
            let encode = { (s: String) in
                (s.addingPercentEncoding(withAllowedCharacters: allowed) ?? s).replacingOccurrences(of: "%20", with: "+")
            }
            return "\(encode(key))=\(encode(value))"
        }.joined(separator: "&")
    }

    /// "YSF" or "FCS" followed by digits — what the manager accepts (it
    /// drops anything with non-alphanumerics).
    public static func isReflectorID(_ id: String) -> Bool {
        let prefix = id.prefix(3)
        let digits = id.dropFirst(3)
        return (prefix == "YSF" || prefix == "FCS") && !digits.isEmpty && digits.allSatisfy(\.isASCII) && digits.allSatisfy(\.isNumber)
    }

    private struct APIRow: Decodable {
        let time_utc: String
        let mode: String
        let callsign: String
        let callsign_suffix: String?
        let target: String?
        let src: String?
        let duration: String?
        let loss: String?
    }

    nonisolated(unsafe) private static let apiDateFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = TimeZone(identifier: "UTC")
        formatter.dateFormat = "yyyy-MM-dd HH:mm:ss"
        return formatter
    }()

    /// nil when `data` isn't the API's array of rows.
    public static func lastHeard(inJSON data: Data) -> [WPSDLastHeardEntry]? {
        guard let rows = try? JSONDecoder().decode([APIRow].self, from: data) else { return nil }
        return rows.map { row in
            let duration = (row.duration ?? "").trimmingCharacters(in: .whitespaces)
            return WPSDLastHeardEntry(
                timeUTC: row.time_utc,
                date: apiDateFormatter.date(from: row.time_utc),
                mode: row.mode.trimmingCharacters(in: .whitespaces),
                callsign: row.callsign.trimmingCharacters(in: .whitespaces),
                suffix: (row.callsign_suffix ?? "").trimmingCharacters(in: .whitespaces),
                target: (row.target ?? "").trimmingCharacters(in: .whitespaces),
                source: (row.src ?? "").trimmingCharacters(in: .whitespaces),
                durationSeconds: Double(duration),
                isLive: duration.isEmpty,
                loss: (row.loss ?? "").trimmingCharacters(in: .whitespaces)
            )
        }
    }

    /// nil when the page has no YSF Manager reflector list.
    public static func reflectorPage(inAdminHTML html: String) -> WPSDReflectorPage? {
        guard let selectStart = html.range(of: "name=\"ysfLinkHost\"") else { return nil }
        let afterSelect = html[selectStart.upperBound...]
        let selectBody = afterSelect.range(of: "</select>").map { afterSelect[..<$0.lowerBound] } ?? afterSelect

        var reflectors: [WPSDReflector] = []
        var seen = Set<String>()
        let pattern = #/<option\s+value="([^"]*)"[^>]*>([^<]*)<\/option>/#
        for match in selectBody.matches(of: pattern) {
            let value = String(match.1)
            guard isReflectorID(value), seen.insert(value).inserted else { continue }
            var text = decodeEntities(String(match.2)).trimmingCharacters(in: .whitespacesAndNewlines)
            // "YSF12345 - Name - Description": drop the repeated id.
            if text.hasPrefix(value) {
                text = String(text.dropFirst(value.count))
                text = text.trimmingCharacters(in: .whitespaces)
                if text.hasPrefix("-") { text = String(text.dropFirst()).trimmingCharacters(in: .whitespaces) }
            }
            reflectors.append(WPSDReflector(id: value, name: text))
        }
        guard !reflectors.isEmpty else { return nil }

        var currentLink: String?
        var currentID: String?
        if let span = html.firstMatch(of: #/<span class="CheckLink">([\s\S]*?)<\/span>/#) {
            let text = collapseWhitespace(decodeEntities(stripTags(String(span.1))))
            if !text.isEmpty {
                currentLink = text
                if let id = text.firstMatch(of: #/\((YSF\d+|FCS\d+)\)/#) {
                    currentID = String(id.1)
                }
            }
        }
        return WPSDReflectorPage(reflectors: reflectors, currentLink: currentLink, currentReflectorID: currentID)
    }

    enum LinkOutcome: Equatable {
        case sent(String)
        case refused(String)
    }

    /// The manager's reply box: `ysf-alert-success` ("Command Sent" +
    /// RemoteCommand's output) or `ysf-alert-error`. nil if neither.
    static func linkOutcome(inResponseHTML html: String) -> LinkOutcome? {
        func boxText(_ cssClass: String) -> String? {
            guard let match = html.firstMatch(of: try! Regex<(Substring, Substring)>(
                "<div class=\"ysf-alert \(cssClass)\">([\\s\\S]*?)</div>")) else { return nil }
            // The box ends with "Page reloading..." after <br><br> (success)
            // or a single <br> (error); drop it, and the bold heading.
            var body = String(match.1)
            if let end = body.range(of: "<br><br>") ?? body.range(of: "<br>", options: .backwards) {
                body = String(body[..<end.lowerBound])
            }
            if let strongEnd = body.range(of: "</strong>") { body = String(body[strongEnd.upperBound...]) }
            return collapseWhitespace(decodeEntities(stripTags(body)))
        }
        if let text = boxText("ysf-alert-success") { return .sent(text) }
        if let text = boxText("ysf-alert-error") { return .refused(text) }
        return nil
    }

    private struct SystemReply: Decodable {
        let output: [String]?
        let exit_status: Int?
        let error: String?
    }

    static func systemActionResult(inJSON data: Data) -> WPSDSystemActionResult? {
        guard let reply = try? JSONDecoder().decode(SystemReply.self, from: data) else { return nil }
        if reply.error != nil { return nil }
        guard let status = reply.exit_status else { return nil }
        let output = reply.output ?? []
        return status == 0 ? .succeeded(output: output) : .failed(exitStatus: status, output: output)
    }

    static func stripTags(_ s: String) -> String {
        s.replacing(#/<[^>]*>/#, with: " ")
    }

    static func collapseWhitespace(_ s: String) -> String {
        s.split(whereSeparator: \.isWhitespace).joined(separator: " ")
    }

    static func decodeEntities(_ s: String) -> String {
        guard s.contains("&") else { return s }
        var out = s
        for (entity, char) in [("&quot;", "\""), ("&#039;", "'"), ("&#39;", "'"), ("&apos;", "'"),
                               ("&lt;", "<"), ("&gt;", ">"), ("&nbsp;", " ")] {
            out = out.replacingOccurrences(of: entity, with: char)
        }
        return out.replacingOccurrences(of: "&amp;", with: "&")
    }
}
