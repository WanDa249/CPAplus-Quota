import Foundation
import XCTest
import QuotaCore
@testable import CPAplusQuota

final class MemberTests: XCTestCase {
    @MainActor
    func testMenuVisibilityPreferenceDefaultsOnAndPreservesOff() throws {
        let name = "Switchbox.visibility." + UUID().uuidString
        let preferences = try XCTUnwrap(UserDefaults(suiteName: name))
        defer { preferences.removePersistentDomain(forName: name) }
        XCTAssertTrue(QuotaStore.initialAlwaysShow(preferences))
        preferences.set(false, forKey: "alwaysShow")
        XCTAssertFalse(QuotaStore.initialAlwaysShow(preferences))
    }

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

        let seg = MemberBalance(limit: 100, available: 45, reserved: 20, frozen: 15, endsAt: "2026-12-14T00:00:00Z")
        XCTAssertEqual(seg.remainingPercent, 45)
        XCTAssertEqual(seg.reservedPercent, 20)
        XCTAssertEqual(seg.frozenPercent, 15)
        XCTAssertEqual(seg.usedPercent, 20)
    }

    @MainActor
    func testLegacyBudgetFallbackCachedAndCodexDeviceAutoResolve() async throws {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [HeldProtocol.self]
        let session = URLSession(configuration: configuration)
        defer { HeldProtocol.handler = nil; session.invalidateAndCancel() }
        let api = try MemberAPI(origin: "https://team.example.invalid", session: session)
        var requests: [String] = []
        HeldProtocol.handler = { pending in
            let path = pending.request.url!.path
            requests.append(path)
            switch path {
            case "/api/v1/auth/refresh":
                pending.finish(data: Data(#"{"code":0,"data":{"access_token":"acc-1","refresh_token":"ref-1","expires_in":3600}}"#.utf8))
            case "/api/v1/team-budget/balance":
                pending.finish(404, data: Data())
            case "/api/v1/team-budget":
                pending.finish(data: Data(#"{"code":0,"data":{"balance":{"limit":1000,"available":800,"reserved":50,"frozen":0,"ends_at":"2026-12-14T00:00:00Z"}}}"#.utf8))
            case "/api/v1/keys/codex-devices":
                pending.finish(data: Data(#"{"code":0,"data":{"items":[{"id":77,"name":"MacBook Pro"}],"pages":1}}"#.utf8))
            case "/api/v1/keys/77":
                pending.finish(data: Data(#"{"code":0,"data":{"id":77,"name":"MacBook Pro","key":"sk-team-mac-key","status":"active","group":{"id":3,"name":"GPT Team","status":"active","platform":"openai"}}}"#.utf8))
            default:
                XCTFail("Unexpected path \(path)")
                pending.finish(404, data: Data())
            }
        }
        var refresh = "ref-0"
        let first = try await api.read(load: { refresh }, save: { refresh = $0 })
        XCTAssertEqual(first?.remainingPercent, 80)
        let second = try await api.read(load: { refresh }, save: { refresh = $0 })
        XCTAssertEqual(second?.remainingPercent, 80)
        // /team-budget/balance should only be probed once after falling back to /team-budget
        XCTAssertEqual(requests.filter { $0 == "/api/v1/team-budget/balance" }.count, 1)

        let options = try await api.codexDeviceOptions(load: { refresh }, save: { refresh = $0 })
        XCTAssertEqual(options.count, 1)
        XCTAssertEqual(options[0].id, 77)
        let resolved = try await api.resolveCodexKey(option: options[0], load: { refresh }, save: { refresh = $0 })
        XCTAssertEqual(resolved.deviceID, 77)
        XCTAssertEqual(resolved.key, "sk-team-mac-key")
    }

    func testDiagnosticReportIncludesGuidanceAndSteps() {
        let report = CodexHistory.buildDiagnosticReport(
            appVersion: "0.1.11",
            origin: "https://sub2.ecanda.top",
            steps: [("校验团队设备与密钥", "完成"), ("检查并优雅退出旧 Codex 窗口", "失败")],
            failedStep: "检查并优雅退出旧 Codex 窗口",
            errorMessage: "Codex 未退出",
            logs: ["12:00:00 [quit] 等待旧窗口"]
        )
        XCTAssertTrue(report.contains("Switchbox macOS Codex 切换诊断报告"))
        XCTAssertTrue(report.contains("0.1.11"))
        XCTAssertTrue(report.contains("Command + Q"))
        XCTAssertTrue(report.contains("[进程日志]"))
    }
}
