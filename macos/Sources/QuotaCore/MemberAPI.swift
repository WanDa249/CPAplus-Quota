import Foundation

public struct MemberBalance: Decodable {
    public let limit: Int64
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

    enum CodingKeys: String, CodingKey { case limit, available, reserved, frozen; case endsAt = "ends_at" }

    public init(limit: Int64, available: Int64, reserved: Int64, frozen: Int64, endsAt: String) {
        self.limit = limit
        self.available = available
        self.reserved = reserved
        self.frozen = frozen
        self.endsAt = endsAt
    }

    public var remainingPercent: Int? {
        guard limit > 0 else { return nil }
        return Int((Double(max(0, min(available, limit))) * 100 / Double(limit)).rounded(.down))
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

    public let origin: String
    private let session: URLSession
    private var bearer: String?
    private var renewAt = Date.distantPast

    public init(origin: String, session: URLSession? = nil) throws {
        self.origin = try Endpoint.normalize(origin)
        let config = URLSessionConfiguration.ephemeral
        config.urlCache = nil
        config.httpShouldSetCookies = false
        self.session = session ?? URLSession(configuration: config, delegate: NoRedirectDelegate(), delegateQueue: nil)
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

    private func balance() async throws -> MemberBalance? {
        for path in ["/team-budget/balance", "/team-budget"] {
            do {
                let budget: Budget = try await send(path, authorization: bearer)
                var balance = budget.balance
                balance.lastUpstreamAccount = budget.lastUpstreamAccount
                return balance
            } catch APIError.http(404, _) { continue }
        }
        return nil
    }

    private func send<T: Decodable>(_ path: String, body: [String: String]? = nil,
                                    authorization: String? = nil, allowEmpty: Bool = false) async throws -> T {
        guard let url = URL(string: origin + "/api/v1" + path) else { throw APIError.invalidEndpoint }
        var request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 10)
        request.setValue("no-cache, no-store", forHTTPHeaderField: "Cache-Control")
        if let authorization { request.setValue("Bearer " + authorization, forHTTPHeaderField: "Authorization") }
        if let body {
            request.httpMethod = "POST"
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
            request.httpBody = try JSONEncoder().encode(body)
        }
        let (data, response) = try await session.data(for: request)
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
}
