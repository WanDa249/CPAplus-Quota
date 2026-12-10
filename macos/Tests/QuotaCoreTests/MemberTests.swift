import XCTest
import QuotaCore

final class MemberTests: XCTestCase {
    @MainActor
    func testMemberMFAAndRefreshBalance() async throws {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [HeldProtocol.self]
        let session = URLSession(configuration: configuration)
        defer { HeldProtocol.handler = nil; session.invalidateAndCancel() }
        let host = "https://team.example.invalid"
        let api = try MemberAPI(origin: host, session: session)
        var requests = [String]()
        var aliasField = ""
        HeldProtocol.handler = { pending in
            let request = pending.request
            XCTAssertEqual(request.url?.host, "team.example.invalid")
            let path = request.url!.path
            requests.append(path)
            let payload: String
            switch path {
            case "/api/v1/auth/login":
                payload = #"{"requires_2fa":true,"temp_token":"challenge"}"#
            case "/api/v1/auth/login/2fa", "/api/v1/auth/refresh":
                payload = #"{"access_token":"access-token","refresh_token":"refresh-token","expires_in":3600}"#
            case "/api/v1/team-budget/balance":
                XCTAssertEqual(request.value(forHTTPHeaderField: "Authorization"), "Bearer access-token")
                payload = "{" + aliasField + #""balance":{"limit":1000,"available":709,"reserved":4,"frozen":9,"ends_at":"2026-12-07T00:00:00Z"}}"#
            default:
                XCTFail("Unexpected path")
                pending.finish(404, data: Data())
                return
            }
            pending.finish(data: Data(("{\"code\":0,\"data\":" + payload + "}").utf8))
        }
        let login = try await api.signIn(email: "test@example.invalid", password: "fixture")
        XCTAssertEqual(login.challenge, "challenge")
        XCTAssertNil(login.refresh)
        let refresh = try await api.verify(challenge: "challenge", code: "123456")
        XCTAssertEqual(refresh, "refresh-token")
        let reopened = try MemberAPI(origin: host, session: session)
        var saved: String?
        let balance = try await reopened.read(load: { refresh }, save: { saved = $0 })
        XCTAssertEqual(saved, refresh)
        XCTAssertEqual(balance?.remainingPercent, 70)
        XCTAssertEqual(balance?.frozen, 9)
        XCTAssertEqual(requests, ["/api/v1/auth/login", "/api/v1/auth/login/2fa", "/api/v1/auth/refresh", "/api/v1/team-budget/balance"])
        XCTAssertNil(balance?.lastUpstreamAccount)
        for (field, expected) in [
            (#""last_upstream_account":{"has_usage":false},"#, "暂无使用记录" as String?),
            (#""last_upstream_account":{"has_usage":true},"#, "团队账号"),
            (#""last_upstream_account":{"has_usage":true,"public_alias":"松墨"},"#, "松墨"),
            ("", nil)
        ] {
            aliasField = field
            let refreshed = try await reopened.read(load: { refresh }, save: { saved = $0 })
            XCTAssertEqual(refreshed?.lastUpstreamAccount?.label, expected)
        }
    }

    func testUnallocatedAndOverdrawnBalance() throws {
        func percent(_ limit: Int, _ available: Int) throws -> Int? {
            let data = Data("""
                {"limit":\(limit),"available":\(available),"reserved":0,"frozen":0,"ends_at":"2026-12-07T00:00:00Z"}
                """.utf8)
            return try JSONDecoder().decode(MemberBalance.self, from: data).remainingPercent
        }
        XCTAssertNil(try percent(0, 0))
        XCTAssertEqual(try percent(10, -5), 0)
        XCTAssertEqual(try percent(10, 12), 100)
    }
}
