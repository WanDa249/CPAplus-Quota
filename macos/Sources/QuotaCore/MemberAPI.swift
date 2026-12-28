import Foundation
#if canImport(CryptoKit)
import CryptoKit
#endif

public struct MemberBalance: Decodable {
    public let limit: Int64
    public let used: Int64?
    public let inflight: Int64?
    public let available: Int64
    public let reserved: Int64
    public let frozen: Int64
    public let endsAt: String
    public fileprivate(set) var lastUpstreamAccount: UpstreamAccount?

    public struct UpstreamAccount: Decodable {
        let hasUsage: Bool
        let publicAlias: String?
        enum CodingKeys: String, CodingKey { case hasUsage = "has_usage", publicAlias = "public_alias" }

        public var label: String {
            guard hasUsage else { return "暂无使用记录" }
            let alias = publicAlias?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            return alias.isEmpty ? "团队账号" : alias
        }
    }

    enum CodingKeys: String, CodingKey { case limit, used, inflight, available, reserved, frozen; case endsAt = "ends_at" }

    public init(limit: Int64, available: Int64, reserved: Int64, frozen: Int64, endsAt: String, used: Int64? = nil, inflight: Int64? = nil) {
        self.limit = limit
        self.used = used
        self.inflight = inflight
        self.available = available
        self.reserved = reserved
        self.frozen = frozen
        self.endsAt = endsAt
    }

    public var effectiveUsed: Int64 {
        max(0, used ?? (limit - max(0, available) - max(0, reserved) - max(0, frozen)))
    }

    public var statusLabel: String {
        guard limit > 0 else { return "未分配" }
        if available <= 0 { return "已用尽" }
        let pct = remainingPercent ?? 0
        if pct <= 20 { return "偏低" }
        if pct <= 50 { return "注意" }
        return "正常"
    }

    public var remainingPercent: Int? {
        guard limit > 0 else { return nil }
        return Int((Double(max(0, min(available, limit))) * 100 / Double(limit)).rounded(.down))
    }

    public var frozenPercent: Int {
        guard limit > 0, frozen > 0, let rem = remainingPercent else { return 0 }
        let raw = Int((Double(frozen) * 100 / Double(limit)).rounded())
        return min(max(0, 100 - rem), max(0, raw))
    }

    public var reservedPercent: Int {
        guard limit > 0, reserved > 0, let rem = remainingPercent else { return 0 }
        let raw = Int((Double(reserved) * 100 / Double(limit)).rounded())
        return min(max(0, 100 - rem - frozenPercent), max(0, raw))
    }

    public var usedPercent: Int {
        guard limit > 0 else { return 0 }
        let used = max(0, limit - max(0, available) - max(0, reserved) - max(0, frozen))
        return min(100, max(0, Int((Double(used) * 100 / Double(limit)).rounded(.down))))
    }
}

@MainActor
public final class MemberAPI {
    private struct Envelope<T: Decodable>: Decodable {
        let code: Int
        let data: T?
    }
    private struct Token: Decodable {
        let accessToken: String?
        let refreshToken: String?
        let expiresIn: Int?
        let requires2fa: Bool?
        let tempToken: String?
        enum CodingKeys: String, CodingKey {
            case accessToken = "access_token", refreshToken = "refresh_token", expiresIn = "expires_in"
            case requires2fa = "requires_2fa", tempToken = "temp_token"
        }
    }
    private struct Budget: Decodable {
        let balance: MemberBalance
        let lastUpstreamAccount: MemberBalance.UpstreamAccount?
        enum CodingKeys: String, CodingKey { case balance, lastUpstreamAccount = "last_upstream_account" }
    }

    public struct CodexDeviceOption: Identifiable, Hashable, Sendable {
        public let id: Int
        public let name: String
        public let createsDevice: Bool

        public init(id: Int, name: String, createsDevice: Bool) {
            self.id = id
            self.name = name
            self.createsDevice = createsDevice
        }
    }

    private struct MemberAccountDTO: Decodable {
        let id: Int
    }

    public func accountID(load: () throws -> String?, save: (String) throws -> Void) async throws -> Int {
        try await withFreshToken(load: load, save: save) {
            let account: MemberAccountDTO = try await send("/auth/me", authorization: bearer)
            guard account.id > 0 else { throw APIError.invalidResponse }
            return account.id
        }
    }

    private struct CodexGroupDTO: Decodable {
        let id: Int
        let name: String
        let status: String?
        let platform: String?
    }

    private struct CodexKeyDTO: Decodable {
        let id: Int
        let name: String?
        let key: String?
        let status: String?
        let group: CodexGroupDTO?
        let usable: Bool?
    }

    private struct CodexKeyPageDTO: Decodable {
        let items: [CodexKeyDTO]?
        let pages: Int?
    }

    public let origin: String
    private let session: URLSession
    private let ownsSession: Bool
    private var bearer: String?
    private var renewAt = Date.distantPast
    private var useLegacyBudgetPath = false

    public init(origin: String, session: URLSession? = nil) throws {
        self.origin = try Endpoint.normalize(origin)
        if let session {
            self.session = session
            self.ownsSession = false
        } else {
            let config = URLSessionConfiguration.ephemeral
            config.urlCache = nil
            config.httpShouldSetCookies = false
            self.session = URLSession(configuration: config, delegate: NoRedirectDelegate(), delegateQueue: nil)
            self.ownsSession = true
        }
    }

    deinit {
        if ownsSession {
            session.invalidateAndCancel()
        }
    }

    public func invalidate() {
        if ownsSession {
            session.invalidateAndCancel()
        }
    }

    public func signIn(email: String, password: String) async throws -> (challenge: String?, refresh: String?) {
        let token: Token = try await send("/auth/login", body: ["email": email, "password": password])
        if token.requires2fa == true {
            guard let challenge = token.tempToken, !challenge.isEmpty else { throw APIError.invalidResponse }
            return (challenge, nil)
        }
        return (nil, try accept(token))
    }

    public func verify(challenge: String, code: String) async throws -> String {
        let token: Token = try await send("/auth/login/2fa", body: ["temp_token": challenge, "totp_code": code])
        return try accept(token)
    }

    public func read(load: () throws -> String?, save: (String) throws -> Void) async throws -> MemberBalance? {
        if bearer == nil || Date() >= renewAt { try await renew(load: load, save: save) }
        do { return try await balance() }
        catch APIError.unauthorized {
            try await renew(load: load, save: save)
            return try await balance()
        }
    }

    public func signOut(refresh: String) async throws {
        let _: Empty = try await send("/auth/logout", body: ["refresh_token": refresh], allowEmpty: true)
        bearer = nil
    }

    private struct Empty: Decodable {}

    private func renew(load: () throws -> String?, save: (String) throws -> Void) async throws {
        guard let refresh = try load() else { throw APIError.unauthorized }
        let token: Token = try await send("/auth/refresh", body: ["refresh_token": refresh])
        guard let replacement = token.refreshToken, Endpoint.validKey(replacement) else { throw APIError.invalidResponse }
        try save(replacement)
        _ = try accept(token)
    }

    private func accept(_ token: Token) throws -> String {
        guard let access = token.accessToken, Endpoint.validKey(access),
              let refresh = token.refreshToken, Endpoint.validKey(refresh),
              let seconds = token.expiresIn, seconds > 0 else { throw APIError.invalidResponse }
        bearer = access
        renewAt = Date().addingTimeInterval(Double(max(1, seconds - 30)))
        return refresh
    }

    public func codexDeviceOptions(load: () throws -> String?, save: (String) throws -> Void) async throws -> [CodexDeviceOption] {
        try await withFreshToken(load: load, save: save) {
            let existing = try await existingCodexDevices()
            if existing.hasDevices { return existing.options }
            let groups: [CodexGroupDTO] = try await send("/groups/available", authorization: bearer)
            return groups
                .filter { $0.id > 0 && $0.status == "active" && $0.platform == "openai" }
                .map { CodexDeviceOption(id: $0.id, name: $0.name, createsDevice: true) }
        }
    }

    private func existingCodexDevices() async throws -> (hasDevices: Bool, options: [CodexDeviceOption]) {
        var devices: [CodexDeviceOption] = []
        var hasDevices = false
        var page = 1
        while true {
            try Task.checkCancellation()
            let result: CodexKeyPageDTO = try await send("/keys/codex-devices?page_size=100&page=\(page)", authorization: bearer)
            for item in result.items ?? [] where item.id > 0 {
                hasDevices = true
                guard item.usable != false else { continue }
                let name = item.name?.trimmingCharacters(in: .whitespacesAndNewlines)
                let label = name.flatMap { $0.isEmpty ? nil : $0 } ?? "Codex"
                devices.append(CodexDeviceOption(id: item.id, name: "\(label) #\(item.id)", createsDevice: false))
            }
            if page >= (result.pages ?? 1) { return (hasDevices, devices) }
            page += 1
        }
    }

    public func resolveCodexKey(option: CodexDeviceOption, load: () throws -> String?, save: (String) throws -> Void) async throws -> (deviceID: Int, key: String) {
        try await withFreshToken(load: load, save: save) {
            try Task.checkCancellation()
            let existing = try await existingCodexDevices()
            try Task.checkCancellation()
            let deviceID: Int
            if option.createsDevice {
                guard !existing.hasDevices else { throw APIError.forbidden }
                let created: CodexKeyDTO = try await send("/keys/codex-devices", jsonBody: ["group_id": option.id], authorization: bearer)
                guard created.id > 0 else { throw APIError.invalidResponse }
                deviceID = created.id
            } else {
                guard existing.options.contains(where: { $0.id == option.id }) else { throw APIError.forbidden }
                deviceID = option.id
            }
            let detail: CodexKeyDTO = try await send("/keys/\(deviceID)", authorization: bearer)
            guard detail.id == deviceID,
                  detail.status == "active",
                  detail.group?.status == "active",
                  detail.group?.platform == "openai",
                  let keyValue = detail.key,
                  Endpoint.validKey(keyValue) else {
                throw APIError.forbidden
            }
            return (deviceID, keyValue)
        }
    }

    private func withFreshToken<T>(load: () throws -> String?, save: (String) throws -> Void, _ work: () async throws -> T) async throws -> T {
        if bearer == nil || Date() >= renewAt { try await renew(load: load, save: save) }
        do { return try await work() }
        catch APIError.unauthorized {
            try await renew(load: load, save: save)
            return try await work()
        }
    }

    private func balance() async throws -> MemberBalance? {
        let paths = useLegacyBudgetPath ? ["/team-budget"] : ["/team-budget/balance", "/team-budget"]
        for (idx, path) in paths.enumerated() {
            do {
                let budget: Budget = try await send(path, authorization: bearer)
                if idx == 1 { useLegacyBudgetPath = true }
                var balance = budget.balance
                balance.lastUpstreamAccount = budget.lastUpstreamAccount
                return balance
            } catch APIError.http(404, _) { continue }
        }
        return nil
    }

    private func send<T: Decodable>(_ path: String, body: [String: String]? = nil,
                                    jsonBody: [String: Any]? = nil,
                                    authorization: String? = nil, allowEmpty: Bool = false) async throws -> T {
        guard let url = URL(string: origin + "/api/v1" + path) else { throw APIError.invalidEndpoint }
        var request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 10)
        request.setValue("no-cache, no-store", forHTTPHeaderField: "Cache-Control")
        if let authorization { request.setValue("Bearer " + authorization, forHTTPHeaderField: "Authorization") }
        if let body {
            request.httpMethod = "POST"
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
            request.httpBody = try JSONEncoder().encode(body)
        } else if let jsonBody {
            request.httpMethod = "POST"
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
            request.httpBody = try JSONSerialization.data(withJSONObject: jsonBody)
        }
        let isGet = (body == nil && jsonBody == nil)
        let maxAttempts = isGet ? 2 : 1
        var data = Data()
        var response: URLResponse?
        for attempt in 0..<maxAttempts {
            do {
                let res = try await session.data(for: request)
                data = res.0
                response = res.1
                break
            } catch {
                if attempt + 1 < maxAttempts && CpaRoutes.isTransientNetworkError(error) {
                    continue
                }
                throw error
            }
        }
        guard let http = response as? HTTPURLResponse else { throw APIError.invalidResponse }
        switch http.statusCode {
        case 401: throw APIError.unauthorized
        case 403: throw APIError.forbidden
        case 300..<400: throw APIError.redirect
        case 200..<300: break
        default: throw APIError.http(http.statusCode, QuotaAPI.retryDelay(http.value(forHTTPHeaderField: "Retry-After")))
        }
        let decoder = JSONDecoder()
        guard let envelope = try? decoder.decode(Envelope<T>.self, from: data), envelope.code == 0 else { throw APIError.invalidResponse }
        if let value = envelope.data { return value }
        if allowEmpty, let value = Empty() as? T { return value }
        throw APIError.invalidResponse
    }

    public struct MacReleaseAsset: Equatable, Sendable {
        public let version: String
        public let filename: String
        public let sha256: String

        public init(version: String, filename: String, sha256: String) {
            self.version = version
            self.filename = filename
            self.sha256 = sha256
        }
    }

    public nonisolated static func parseLatestMacRelease(from checksumsText: String) -> MacReleaseAsset? {
        let pattern = #"([0-9a-fA-F]{64})\s+\*?(SwitchboxQuota-([0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.]+)?)-macos-universal-UNSIGNED\.zip)"#
        guard let regex = try? NSRegularExpression(pattern: pattern) else { return nil }
        let fullRange = NSRange(checksumsText.startIndex..<checksumsText.endIndex, in: checksumsText)
        var best: MacReleaseAsset?
        for match in regex.matches(in: checksumsText, range: fullRange) {
            guard match.numberOfRanges >= 4,
                  let hashRange = Range(match.range(at: 1), in: checksumsText),
                  let fileRange = Range(match.range(at: 2), in: checksumsText),
                  let versionRange = Range(match.range(at: 3), in: checksumsText) else { continue }
            let asset = MacReleaseAsset(
                version: String(checksumsText[versionRange]),
                filename: String(checksumsText[fileRange]),
                sha256: String(checksumsText[hashRange]).lowercased()
            )
            if let current = best {
                if isNewerVersion(asset.version, than: current.version) { best = asset }
            } else {
                best = asset
            }
        }
        return best
    }

    public nonisolated static func parseLatestMacVersion(from checksumsText: String) -> String? {
        parseLatestMacRelease(from: checksumsText)?.version
    }

    private nonisolated static func numericVersionTuple(_ version: String) -> (Int, Int, Int)? {
        let core = version.split(separator: "-", maxSplits: 1).first.map(String.init) ?? version
        let parts = core.split(separator: ".").compactMap { Int($0) }
        guard parts.count >= 3 else { return nil }
        return (parts[0], parts[1], parts[2])
    }

    public nonisolated static func isNewerVersion(_ candidate: String, than current: String) -> Bool {
        guard let a = numericVersionTuple(candidate), let b = numericVersionTuple(current) else { return false }
        return a > b
    }

    public func latestMacRelease(load: () throws -> String?, save: (String) throws -> Void) async throws -> MacReleaseAsset? {
        try await withFreshToken(load: load, save: save) {
            guard let url = URL(string: origin + "/downloads/mac/SHA256SUMS.txt"),
                  let token = bearer else { throw APIError.invalidEndpoint }
            var request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 10)
            request.setValue("no-cache, no-store", forHTTPHeaderField: "Cache-Control")
            request.setValue("sb_dl_token=\(token)", forHTTPHeaderField: "Cookie")
            let (data, response) = try await session.data(for: request)
            guard let http = response as? HTTPURLResponse else { throw APIError.invalidResponse }
            switch http.statusCode {
            case 200:
                return Self.parseLatestMacRelease(from: String(decoding: data, as: UTF8.self))
            case 404:
                return nil
            case 401:
                throw APIError.unauthorized
            case 403:
                throw APIError.forbidden
            case 300..<400:
                throw APIError.redirect
            default:
                throw APIError.http(http.statusCode, QuotaAPI.retryDelay(http.value(forHTTPHeaderField: "Retry-After")))
            }
        }
    }

    public func latestMacVersion(load: () throws -> String?, save: (String) throws -> Void) async throws -> String? {
        try await latestMacRelease(load: load, save: save)?.version
    }

    public func downloadMacRelease(_ asset: MacReleaseAsset, to destinationURL: URL, load: () throws -> String?, save: (String) throws -> Void) async throws {
        guard !asset.filename.isEmpty,
              !asset.filename.contains("/"),
              !asset.filename.contains(".."),
              asset.sha256.count == 64 else {
            throw APIError.invalidResponse
        }
        try await withFreshToken(load: load, save: save) {
            guard let url = URL(string: origin + "/downloads/mac/" + asset.filename),
                  let token = bearer else { throw APIError.invalidEndpoint }
            var request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 180)
            request.setValue("no-cache, no-store", forHTTPHeaderField: "Cache-Control")
            request.setValue("sb_dl_token=\(token)", forHTTPHeaderField: "Cookie")
            let (data, response) = try await session.data(for: request)
            guard let http = response as? HTTPURLResponse else { throw APIError.invalidResponse }
            switch http.statusCode {
            case 200:
                break
            case 401:
                throw APIError.unauthorized
            case 403:
                throw APIError.forbidden
            case 300..<400:
                throw APIError.redirect
            default:
                throw APIError.http(http.statusCode, QuotaAPI.retryDelay(http.value(forHTTPHeaderField: "Retry-After")))
            }
            #if canImport(CryptoKit)
            let digest = SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
            guard digest == asset.sha256.lowercased() else {
                try? FileManager.default.removeItem(at: destinationURL)
                throw APIError.invalidResponse
            }
            #endif
            try data.write(to: destinationURL, options: .atomic)
        }
    }
}

public enum CpaPublicReleaseUpdater {
    public static let releasesAPIURL = URL(string: "https://api.github.com/repos/WanDa249/CPAplus-Quota/releases?per_page=20")!
    public static let releasesAtomURL = URL(string: "https://github.com/WanDa249/CPAplus-Quota/releases.atom")!
    public static let releasesWebURL = URL(string: "https://github.com/WanDa249/CPAplus-Quota/releases")!
    private static let tagPrefix = "cpa-macos-v"

    public static func isNewerVersion(_ candidate: String, than current: String) -> Bool {
        if MemberAPI.isNewerVersion(candidate, than: current) { return true }
        let c = candidate.trimmingCharacters(in: .whitespacesAndNewlines).replacingOccurrences(of: #"^[vV]"#, with: "", options: .regularExpression)
        let cur = current.trimmingCharacters(in: .whitespacesAndNewlines).replacingOccurrences(of: #"^[vV]"#, with: "", options: .regularExpression)
        let cParts = c.split(separator: "-", maxSplits: 1)
        let curParts = cur.split(separator: "-", maxSplits: 1)
        guard cParts.first == curParts.first else { return false }
        if cParts.count == 1 && curParts.count > 1 { return true }
        if cParts.count > 1 && curParts.count == 1 { return false }
        if cParts.count > 1 && curParts.count > 1 { return cParts[1] > curParts[1] }
        return false
    }

    public struct PublicReleaseAsset: Equatable, Sendable {
        public let version: String
        public let filename: String
        public let downloadURL: URL
        public let checksumsURL: URL?

        public init(version: String, filename: String, downloadURL: URL, checksumsURL: URL?) {
            self.version = version
            self.filename = filename
            self.downloadURL = downloadURL
            self.checksumsURL = checksumsURL
        }
    }

    private final class AllowedHostRedirectDelegate: NSObject, URLSessionTaskDelegate {
        func urlSession(_ session: URLSession, task: URLSessionTask,
                        willPerformHTTPRedirection response: HTTPURLResponse,
                        newRequest request: URLRequest,
                        completionHandler: @escaping (URLRequest?) -> Void) {
            if let url = request.url, CpaPublicReleaseUpdater.isAllowedDownloadURL(url) {
                completionHandler(request)
            } else {
                completionHandler(nil)
            }
        }
    }

    public static func isAllowedDownloadURL(_ url: URL) -> Bool {
        guard url.scheme?.lowercased() == "https",
              url.user == nil, url.password == nil,
              let host = url.host?.lowercased(), !host.isEmpty else { return false }
        return host == "github.com" || host == "api.github.com" ||
               host == "objects.githubusercontent.com" ||
               host.hasSuffix(".githubusercontent.com")
    }

    public static func parseSHA256(from checksumsText: String, filename: String) -> String? {
        let pattern = #"^([0-9a-fA-F]{64})\s+\*?(.+)$"#
        guard let regex = try? NSRegularExpression(pattern: pattern) else { return nil }
        for rawLine in checksumsText.components(separatedBy: .newlines) {
            let line = rawLine.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !line.isEmpty else { continue }
            let range = NSRange(line.startIndex..<line.endIndex, in: line)
            guard let match = regex.firstMatch(in: line, range: range),
                  match.numberOfRanges >= 3,
                  let hashRange = Range(match.range(at: 1), in: line),
                  let nameRange = Range(match.range(at: 2), in: line) else { continue }
            let listed = String(line[nameRange]).trimmingCharacters(in: .whitespaces)
            let listedBase = (listed as NSString).lastPathComponent
            if listed.caseInsensitiveCompare(filename) == .orderedSame ||
                listedBase.caseInsensitiveCompare(filename) == .orderedSame {
                return String(line[hashRange]).lowercased()
            }
        }
        return nil
    }

    public static func parseLatestMacRelease(from releasesJSON: Data) -> PublicReleaseAsset? {
        guard let array = try? JSONSerialization.jsonObject(with: releasesJSON) as? [[String: Any]] else { return nil }
        var best: PublicReleaseAsset?
        for item in array {
            if (item["draft"] as? Bool) == true { continue }
            guard let tag = item["tag_name"] as? String,
                  tag.lowercased().hasPrefix(tagPrefix) else { continue }
            let version = String(tag.dropFirst(tagPrefix.count)).trimmingCharacters(in: .whitespacesAndNewlines)
            guard !version.isEmpty,
                  let assets = item["assets"] as? [[String: Any]] else { continue }
            let expectedAsset = "CPAplusQuota-\(version)-macos-universal-UNSIGNED.zip"
            var downloadURL: URL?
            var fallbackAssetName: String?
            var fallbackURL: URL?
            var checksumsURL: URL?
            for asset in assets {
                guard let name = asset["name"] as? String,
                      let rawURL = asset["browser_download_url"] as? String,
                      let url = URL(string: rawURL),
                      isAllowedDownloadURL(url) else { continue }
                if name.caseInsensitiveCompare(expectedAsset) == .orderedSame {
                    downloadURL = url
                } else if fallbackURL == nil && name.lowercased().hasPrefix("cpaplusquota") && name.lowercased().hasSuffix(".zip") {
                    fallbackAssetName = name
                    fallbackURL = url
                } else if name.caseInsensitiveCompare("SHA256SUMS.txt") == .orderedSame {
                    checksumsURL = url
                }
            }
            guard let chosenURL = downloadURL ?? fallbackURL else { continue }
            let chosenName = downloadURL != nil ? expectedAsset : (fallbackAssetName ?? expectedAsset)
            let candidate = PublicReleaseAsset(version: version, filename: chosenName, downloadURL: chosenURL, checksumsURL: checksumsURL)
            if let current = best {
                if isNewerVersion(candidate.version, than: current.version) { best = candidate }
            } else {
                best = candidate
            }
        }
        return best
    }

    public static func parseLatestMacReleaseFromAtom(_ atomXML: String) -> PublicReleaseAsset? {
        let pattern = #"releases/tag/(cpa-macos-v([0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.]+)?))"#
        guard let regex = try? NSRegularExpression(pattern: pattern, options: [.caseInsensitive]) else { return nil }
        let fullRange = NSRange(atomXML.startIndex..<atomXML.endIndex, in: atomXML)
        var best: PublicReleaseAsset?
        for match in regex.matches(in: atomXML, range: fullRange) {
            guard match.numberOfRanges >= 3,
                  let tagRange = Range(match.range(at: 1), in: atomXML),
                  let verRange = Range(match.range(at: 2), in: atomXML) else { continue }
            let tag = String(atomXML[tagRange])
            let version = String(atomXML[verRange])
            let filename = "CPAplusQuota-\(version)-macos-universal-UNSIGNED.zip"
            guard let dl = URL(string: "https://github.com/WanDa249/CPAplus-Quota/releases/download/\(tag)/\(filename)"),
                  let sums = URL(string: "https://github.com/WanDa249/CPAplus-Quota/releases/download/\(tag)/SHA256SUMS.txt") else { continue }
            let candidate = PublicReleaseAsset(version: version, filename: filename, downloadURL: dl, checksumsURL: sums)
            if let current = best {
                if isNewerVersion(candidate.version, than: current.version) { best = candidate }
            } else {
                best = candidate
            }
        }
        return best
    }

    private static func makeSession() -> URLSession {
        let config = URLSessionConfiguration.ephemeral
        config.urlCache = nil
        config.httpShouldSetCookies = false
        return URLSession(configuration: config, delegate: AllowedHostRedirectDelegate(), delegateQueue: nil)
    }

    public static func fetchLatestMacRelease(userAgentVersion: String = "0.1", session: URLSession? = nil) async throws -> PublicReleaseAsset? {
        let owned = session == nil
        let activeSession = session ?? makeSession()
        defer { if owned { activeSession.invalidateAndCancel() } }
        var primaryError: Error?
        do {
            var request = URLRequest(url: releasesAPIURL, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 15)
            request.setValue("CPAplusQuota/\(userAgentVersion)", forHTTPHeaderField: "User-Agent")
            request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
            request.setValue("no-cache, no-store", forHTTPHeaderField: "Cache-Control")
            let (data, response) = try await activeSession.data(for: request)
            if let http = response as? HTTPURLResponse, (200..<300).contains(http.statusCode),
               let parsed = parseLatestMacRelease(from: data) {
                return parsed
            }
        } catch {
            primaryError = error
        }
        // Fallback to GitHub public Releases Atom feed (immune to 60/hr API rate limit).
        var atomReq = URLRequest(url: releasesAtomURL, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 15)
        atomReq.setValue("CPAplusQuota/\(userAgentVersion)", forHTTPHeaderField: "User-Agent")
        atomReq.setValue("no-cache, no-store", forHTTPHeaderField: "Cache-Control")
        let (atomData, atomResp) = try await activeSession.data(for: atomReq)
        guard let http = atomResp as? HTTPURLResponse, (200..<300).contains(http.statusCode) else {
            if let primaryError { throw primaryError }
            throw APIError.invalidResponse
        }
        return parseLatestMacReleaseFromAtom(String(decoding: atomData, as: UTF8.self))
    }

    public static func downloadRelease(_ asset: PublicReleaseAsset, to destinationURL: URL,
                                       userAgentVersion: String = "0.1", session: URLSession? = nil) async throws {
        guard isAllowedDownloadURL(asset.downloadURL),
              !asset.filename.isEmpty,
              !asset.filename.contains("/"),
              !asset.filename.contains("..") else { throw APIError.invalidResponse }
        let owned = session == nil
        let activeSession = session ?? makeSession()
        defer { if owned { activeSession.invalidateAndCancel() } }

        var expectedSHA: String?
        if let sumsURL = asset.checksumsURL, isAllowedDownloadURL(sumsURL) {
            var sumsReq = URLRequest(url: sumsURL, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 15)
            sumsReq.setValue("CPAplusQuota/\(userAgentVersion)", forHTTPHeaderField: "User-Agent")
            if let (sumsData, sumsResp) = try? await activeSession.data(for: sumsReq),
               let http = sumsResp as? HTTPURLResponse, (200..<300).contains(http.statusCode) {
                expectedSHA = parseSHA256(from: String(decoding: sumsData, as: UTF8.self), filename: asset.filename)
            }
        }

        var request = URLRequest(url: asset.downloadURL, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 180)
        request.setValue("CPAplusQuota/\(userAgentVersion)", forHTTPHeaderField: "User-Agent")
        request.setValue("no-cache, no-store", forHTTPHeaderField: "Cache-Control")
        let (data, response) = try await activeSession.data(for: request)
        guard let http = response as? HTTPURLResponse, (200..<300).contains(http.statusCode) else {
            throw APIError.invalidResponse
        }
        #if canImport(CryptoKit)
        if let expectedSHA {
            let digest = SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
            guard digest == expectedSHA.lowercased() else {
                try? FileManager.default.removeItem(at: destinationURL)
                throw APIError.invalidResponse
            }
        }
        #endif
        try data.write(to: destinationURL, options: .atomic)
    }
}
