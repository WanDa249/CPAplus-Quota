import Foundation
import XCTest
import QuotaCore
@testable import CPAplusQuota

final class MemberTests: XCTestCase {
    @MainActor
    func testRejectedMemberLoginDoesNotReportAKeyError() async throws {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [HeldProtocol.self]
        let session = URLSession(configuration: configuration)
        defer { HeldProtocol.handler = nil; session.invalidateAndCancel() }
        let api = try MemberAPI(origin: "https://team.example.invalid", session: session)
        HeldProtocol.handler = { pending in
            XCTAssertEqual(pending.request.url?.path, "/api/v1/auth/login")
            pending.finish(401, data: Data())
        }
        do {
            _ = try await api.signIn(email: "test@example.invalid", password: "wrong-fixture")
            XCTFail("A rejected password must not complete login")
        } catch let error as APIError {
            XCTAssertEqual(error, .unauthorized)
            XCTAssertTrue(SettingsView.loginError(error, verification: false).contains("邮箱或密码"))
            XCTAssertTrue(SettingsView.loginError(error, verification: true).contains("验证码"))
        }
        XCTAssertTrue(SettingsView.loginError(APIError.http(400, 0), verification: true).contains("验证码"))
        XCTAssertTrue(SettingsView.loginError(APIError.http(429, 30), verification: false).contains("稍后"))
    }

    @MainActor
    func testPasswordLoginWithNoAssignedQuotaStillShowsSummary() async throws {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [HeldProtocol.self]
        let session = URLSession(configuration: configuration)
        defer { HeldProtocol.handler = nil; session.invalidateAndCancel() }
        let api = try MemberAPI(origin: "https://team.example.invalid", session: session)
        HeldProtocol.handler = { pending in
            switch pending.request.url?.path {
            case "/api/v1/auth/login":
                pending.finish(data: Data(#"{"code":0,"data":{"access_token":"fixture-access","refresh_token":"fixture-refresh","expires_in":3600}}"#.utf8))
            case "/api/v1/team-budget/balance", "/api/v1/team-budget":
                XCTAssertEqual(pending.request.value(forHTTPHeaderField: "Authorization"), "Bearer fixture-access")
                pending.finish(404, data: Data())
            default:
                XCTFail("Unexpected request")
                pending.finish(500, data: Data())
            }
        }
        let login = try await api.signIn(email: "test@example.invalid", password: "fixture")
        XCTAssertNil(login.challenge)
        XCTAssertEqual(login.refresh, "fixture-refresh")
        let balance = try await api.read(load: { nil }, save: { _ in XCTFail("Unexpected refresh") })
        XCTAssertNil(balance)
        let store = QuotaStore(previewMemberBalance: balance, origin: api.origin)
        XCTAssertTrue(store.showsMemberSummary)
        XCTAssertEqual(store.title, "Switchbox · 未分配")
    }

    @MainActor
    func testMemberMenuDistinguishesUnallocatedFromUnavailable() {
        let store = QuotaStore(previewMemberBalance: nil, origin: "https://team.example.invalid")
        XCTAssertEqual(store.title, "Switchbox · 未分配")
        store.connectionFailed = true
        XCTAssertEqual(store.title, "Switchbox · 读取失败")
        let balance = MemberBalance(limit: 10, available: 0, reserved: 0, frozen: 0, endsAt: "")
        let empty = QuotaStore(previewMemberBalance: balance, origin: "https://team.example.invalid")
        XCTAssertEqual(empty.title, "Switchbox · 0%")
    }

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

    func testHandoffRequiresAWebsiteAndMemberAndRetainsTheirIdentity() throws {
        let url = try XCTUnwrap(URL(string: "sub2-codex://connect/77/32?site=https%3A%2F%2FTEAM.example.invalid%3A443"))
        let handoff = try XCTUnwrap(CodexHandoff(url: url))
        XCTAssertEqual(handoff.deviceID, 77)
        XCTAssertEqual(handoff.memberID, 32)
        XCTAssertEqual(handoff.origin, "https://team.example.invalid")
        for text in [
            "sub2-codex://connect/77/32",
            "sub2-codex://connect/77?site=https://team.example.invalid",
            "sub2-codex://connect/77/0?site=https://team.example.invalid",
            "sub2-codex://connect/77/32?site=http://team.example.invalid",
            "sub2-codex://connect/77/32?site=https://team.example.invalid&site=https://another.example.invalid"
        ] {
            XCTAssertNil(CodexHandoff(url: try XCTUnwrap(URL(string: text))), text)
        }
    }

    @MainActor
    func testOldWizardCannotAcquireOrReleaseAnotherSessionsSwitch() throws {
        let store = QuotaStore(previewMemberBalance: nil, origin: "https://team.example.invalid")
        let current = store.codexSessionID
        XCTAssertThrowsError(try store.beginCodexSwitch(session: UUID(), origin: store.origin)) {
            XCTAssertTrue($0 is CancellationError)
        }
        XCTAssertThrowsError(try store.beginCodexSwitch(session: current, origin: "https://another.example.invalid")) {
            XCTAssertTrue($0 is CancellationError)
        }

        let active = try store.beginCodexSwitch(session: current, origin: store.origin)
        XCTAssertThrowsError(try store.beginCodexSwitch(session: current, origin: store.origin))
        store.endCodexSwitch(UUID())
        XCTAssertThrowsError(try store.beginCodexSwitch(session: current, origin: store.origin))
        store.endCodexSwitch(active)
        let next = try store.beginCodexSwitch(session: current, origin: store.origin)
        store.endCodexSwitch(next)
    }

    @MainActor
    func testDeviceRestrictionIsRecheckedBeforeFetchingASecret() async throws {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [HeldProtocol.self]
        let session = URLSession(configuration: configuration)
        let api = try MemberAPI(origin: "https://team.example.invalid", session: session)
        defer { HeldProtocol.handler = nil; session.invalidateAndCancel() }

        var requests: [String] = []
        var device88Usable = true
        HeldProtocol.handler = { pending in
            let path = pending.request.url!.path
            requests.append(path)
            let response: String
            switch path {
            case "/api/v1/auth/refresh":
                response = #"{"access_token":"synthetic-access","refresh_token":"synthetic-refresh","expires_in":3600}"#
            case "/api/v1/auth/me":
                response = #"{"id":32}"#
            case "/api/v1/keys/codex-devices":
                response = """
                {"items":[{"id":77,"name":"Limited","usable":false},
                  {"id":88,"name":"Available","usable":\(device88Usable)}],"pages":1}
                """
            default:
                XCTFail("Unexpected request: \(path)")
                pending.finish(500, data: Data())
                return
            }
            if path != "/api/v1/auth/refresh" {
                XCTAssertEqual(pending.request.value(forHTTPHeaderField: "Authorization"), "Bearer synthetic-access")
            }
            pending.finish(data: Data(("{\"code\":0,\"data\":" + response + "}").utf8))
        }
        let member = try await api.accountID(load: { "synthetic-old-refresh" }, save: { _ in })
        XCTAssertEqual(member, 32)
        let options = try await api.codexDeviceOptions(load: { "synthetic-refresh" }, save: { _ in })
        XCTAssertEqual(options.map(\.id), [88])
        device88Usable = false
        do {
            _ = try await api.resolveCodexKey(option: try XCTUnwrap(options.first), load: { "synthetic-refresh" }, save: { _ in })
            XCTFail("A newly restricted device must not fetch a secret")
        } catch {
            XCTAssertEqual(error as? APIError, .forbidden)
        }
        let restricted = try await api.codexDeviceOptions(load: { "synthetic-refresh" }, save: { _ in })
        XCTAssertTrue(restricted.isEmpty)
        XCTAssertEqual(requests, ["/api/v1/auth/refresh", "/api/v1/auth/me",
                                  "/api/v1/keys/codex-devices", "/api/v1/keys/codex-devices", "/api/v1/keys/codex-devices"])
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

    func testParseLatestMacVersionAndSemverComparison() {
        let checksums = """
        aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  SwitchboxQuota-0.1.21-beta-macos-universal-UNSIGNED.zip
        bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb  SwitchboxQuota-0.1.23-beta-macos-universal-UNSIGNED.zip
        cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc  SwitchboxQuota-0.1.22-beta-macos-universal-UNSIGNED.zip
        """
        XCTAssertEqual(MemberAPI.parseLatestMacVersion(from: checksums), "0.1.23-beta")
        let release = MemberAPI.parseLatestMacRelease(from: checksums)
        XCTAssertEqual(release?.version, "0.1.23-beta")
        XCTAssertEqual(release?.filename, "SwitchboxQuota-0.1.23-beta-macos-universal-UNSIGNED.zip")
        XCTAssertEqual(release?.sha256, String(repeating: "b", count: 64))
        XCTAssertNil(MemberAPI.parseLatestMacRelease(from: "not-a-hash  SwitchboxQuota-0.1.24-beta-macos-universal-UNSIGNED.zip"))
        XCTAssertNil(MemberAPI.parseLatestMacVersion(from: "no matching files"))
        XCTAssertFalse(MemberAPI.isNewerVersion("0.1.23-beta", than: "0.1.23"))
        XCTAssertTrue(MemberAPI.isNewerVersion("0.1.24-beta", than: "0.1.23"))
        XCTAssertTrue(MemberAPI.isNewerVersion("0.2.0-beta", than: "0.1.99"))
        XCTAssertFalse(MemberAPI.isNewerVersion("0.1.22-beta", than: "0.1.23"))
    }

    func testCpaPublicReleaseUpdaterParsingAndHostAllowlist() throws {
        let json = """
        [
          {"tag_name":"cpa-macos-v0.1.10-beta","draft":false,"assets":[
            {"name":"CPAplusQuota-0.1.10-beta-macos-universal-UNSIGNED.zip","browser_download_url":"https://github.com/WanDa249/CPAplus-Quota/releases/download/cpa-macos-v0.1.10-beta/CPAplusQuota-0.1.10-beta-macos-universal-UNSIGNED.zip"}
          ]},
          {"tag_name":"cpa-macos-v0.9.9-beta","draft":true,"assets":[
            {"name":"CPAplusQuota-0.9.9-beta-macos-universal-UNSIGNED.zip","browser_download_url":"https://github.com/WanDa249/CPAplus-Quota/releases/download/cpa-macos-v0.9.9-beta/CPAplusQuota-0.9.9-beta-macos-universal-UNSIGNED.zip"}
          ]},
          {"tag_name":"cpa-macos-v0.1.11-beta","draft":false,"assets":[
            {"name":"CPAplusQuota-0.1.11-beta-macos-universal-UNSIGNED.zip","browser_download_url":"https://github.com/WanDa249/CPAplus-Quota/releases/download/cpa-macos-v0.1.11-beta/CPAplusQuota-0.1.11-beta-macos-universal-UNSIGNED.zip"},
            {"name":"SHA256SUMS.txt","browser_download_url":"https://github.com/WanDa249/CPAplus-Quota/releases/download/cpa-macos-v0.1.11-beta/SHA256SUMS.txt"}
          ]}
        ]
        """
        let parsed = try XCTUnwrap(CpaPublicReleaseUpdater.parseLatestMacRelease(from: Data(json.utf8)))
        XCTAssertEqual(parsed.version, "0.1.11-beta")
        XCTAssertEqual(parsed.filename, "CPAplusQuota-0.1.11-beta-macos-universal-UNSIGNED.zip")
        XCTAssertNotNil(parsed.checksumsURL)

        let sums = """
        \(String(repeating: "a", count: 64))  CPAplusQuota-0.1.10-beta-macos-universal-UNSIGNED.zip
        \(String(repeating: "c", count: 64)) *CPAplusQuota-0.1.11-beta-macos-universal-UNSIGNED.zip
        """
        XCTAssertEqual(CpaPublicReleaseUpdater.parseSHA256(from: sums, filename: parsed.filename), String(repeating: "c", count: 64))

        XCTAssertTrue(CpaPublicReleaseUpdater.isAllowedDownloadURL(URL(string: "https://github.com/WanDa249/CPAplus-Quota/releases/download/v1/a.zip")!))
        XCTAssertTrue(CpaPublicReleaseUpdater.isAllowedDownloadURL(URL(string: "https://objects.githubusercontent.com/assets/123")!))
        XCTAssertFalse(CpaPublicReleaseUpdater.isAllowedDownloadURL(URL(string: "http://github.com/a.zip")!))
        XCTAssertFalse(CpaPublicReleaseUpdater.isAllowedDownloadURL(URL(string: "https://evil.example.invalid/a.zip")!))
        XCTAssertFalse(CpaPublicReleaseUpdater.isAllowedDownloadURL(URL(string: "https://user:pass@github.com/a.zip")!))

        let atom = """
        <feed>
          <entry><link href="https://github.com/WanDa249/CPAplus-Quota/releases/tag/cpa-macos-v0.1.11-beta"/></entry>
          <entry><link href="https://github.com/WanDa249/CPAplus-Quota/releases/tag/cpa-macos-v0.1.12-beta"/></entry>
          <entry><link href="https://github.com/WanDa249/CPAplus-Quota/releases/tag/cpa-windows-v0.9.9-beta"/></entry>
        </feed>
        """
        let atomRel = try XCTUnwrap(CpaPublicReleaseUpdater.parseLatestMacReleaseFromAtom(atom))
        XCTAssertEqual(atomRel.version, "0.1.12-beta")
        XCTAssertEqual(atomRel.filename, "CPAplusQuota-0.1.12-beta-macos-universal-UNSIGNED.zip")
        XCTAssertTrue(CpaPublicReleaseUpdater.isNewerVersion("0.1.12", than: "0.1.12-beta"))
        XCTAssertFalse(CpaPublicReleaseUpdater.isNewerVersion("0.1.12-beta", than: "0.1.12"))
    }
}
