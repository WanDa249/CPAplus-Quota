import Foundation
import XCTest
@testable import QuotaCore

private final class RouteMockProtocol: URLProtocol {
    static var handler: ((URLRequest) throws -> (Int, [String: String], Data))!
    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func startLoading() {
        do {
            let (status, headers, data) = try Self.handler(request)
            let response = HTTPURLResponse(url: request.url!, statusCode: status, httpVersion: "HTTP/1.1", headerFields: headers)!
            client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
            client?.urlProtocol(self, didLoad: data)
            client?.urlProtocolDidFinishLoading(self)
        } catch {
            client?.urlProtocol(self, didFailWithError: error)
        }
    }
    override func stopLoading() {}
}

final class CpaRoutesTests: XCTestCase {
    override func tearDown() {
        CpaRoutes.reset()
        RouteMockProtocol.handler = nil
        super.tearDown()
    }

    private func mockSession() -> URLSession {
        let cfg = URLSessionConfiguration.ephemeral
        cfg.protocolClasses = [RouteMockProtocol.self]
        return URLSession(configuration: cfg)
    }

    func testScopedAlternateAndMemory() {
        XCTAssertEqual(CpaRoutes.alternate(for: "https://cpa.ecanda.top"), "https://cpa-alt.ecanda.top")
        XCTAssertNil(CpaRoutes.alternate(for: "https://sub2.ecanda.top"))
        XCTAssertNil(CpaRoutes.alternate(for: "https://custom.example.invalid"))

        let now = Date(timeIntervalSince1970: 10_000)
        XCTAssertEqual(CpaRoutes.preferredOrigin(for: "https://cpa.ecanda.top", now: now), "https://cpa.ecanda.top")
        CpaRoutes.remember(primary: "https://cpa.ecanda.top", usedAlternate: true, now: now)
        XCTAssertEqual(CpaRoutes.preferredOrigin(for: "https://cpa.ecanda.top", now: now.addingTimeInterval(60)), "https://cpa-alt.ecanda.top")
        XCTAssertEqual(CpaRoutes.preferredOrigin(for: "https://cpa.ecanda.top", now: now.addingTimeInterval(15 * 60 + 1)), "https://cpa.ecanda.top")
    }

    func testQuotaReadFailsOverToBackupAndNeverReplaysWrites() async throws {
        let api = try QuotaAPI(origin: "https://cpa.ecanda.top", session: mockSession())
        var hits: [String] = []
        let okBody = """
        {"accounts":[{"alias":"账号 a1","displayName":"A1","supported":true,"frozen":false,"disabled":false,"available":true,"availabilityKnown":true,"cacheStatus":"fresh","stale":false,"lastSuccessAt":"2026-10-20T00:00:00Z","fiveHour":{"remainingPercent":80,"resetAt":"2026-10-20T05:00:00Z"}}],"serverTime":"2026-10-20T00:00:10Z","staleAfterSeconds":300}
        """
        RouteMockProtocol.handler = { req in
            let host = req.url?.host ?? ""
            let path = req.url?.path ?? ""
            hits.append("\(req.httpMethod ?? "") \(host)\(path)")
            if host == "cpa.ecanda.top" && path == "/v1/me/quotas" {
                throw NSError(domain: NSURLErrorDomain, code: NSURLErrorTimedOut)
            }
            if path == "/healthz" {
                return (200, ["X-CPA-Maintenance-Gate": "active"], Data("{\"status\":\"ok\"}".utf8))
            }
            return (200, [:], Data(okBody.utf8))
        }
        let res = try await api.read(key: "cpa-fake-key-only")
        XCTAssertEqual(res.accounts.count, 1)
        XCTAssertEqual(CpaRoutes.preferredOrigin(for: "https://cpa.ecanda.top"), "https://cpa-alt.ecanda.top")
        XCTAssertTrue(hits.contains("GET cpa-alt.ecanda.top/healthz"))
        XCTAssertTrue(hits.contains("GET cpa-alt.ecanda.top/v1/me/quotas"))

        // Writes go ONCE to remembered healthy backup and NEVER replay on error.
        hits.removeAll()
        RouteMockProtocol.handler = { req in
            hits.append("\(req.httpMethod ?? "") \(req.url?.host ?? "")\(req.url?.path ?? "")")
            throw NSError(domain: NSURLErrorDomain, code: NSURLErrorTimedOut)
        }
        do {
            _ = try await api.refresh(key: "cpa-fake-key-only", alias: "账号 a1")
            XCTFail("Expected refresh failure without replay")
        } catch {}
        XCTAssertEqual(hits, ["POST cpa-alt.ecanda.top/v1/me/quotas/refresh"])
    }

    func testCertErrorStopsFailover() async throws {
        let api = try QuotaAPI(origin: "https://cpa.ecanda.top", session: mockSession())
        var hits: [String] = []
        RouteMockProtocol.handler = { req in
            hits.append(req.url?.host ?? "")
            throw NSError(domain: NSURLErrorDomain, code: NSURLErrorServerCertificateUntrusted)
        }
        do {
            _ = try await api.read(key: "cpa-fake-key-only")
            XCTFail("Certificate error must not fail over")
        } catch {}
        XCTAssertEqual(hits, ["cpa.ecanda.top"])
    }

    func testActiveOfficialModelAndPersistentEffortPreserved() throws {
        let data = try JSONSerialization.data(withJSONObject: [
            "data": [
                ["id": "gpt-6.3-astra", "owned_by": "openai"],
                ["id": "gpt-5.4", "owned_by": "openai"]
            ]
        ])
        let (defaultModel, catalog) = try CodexHistory.normalizeCatalog(data: data)
        XCTAssertEqual(defaultModel, "gpt-6.3-astra")
        let catalogJSON = try JSONSerialization.jsonObject(with: catalog) as? [String: Any]
        let models = try XCTUnwrap(catalogJSON?["models"] as? [[String: Any]])
        let astra = try XCTUnwrap(models.first { ($0["slug"] as? String) == "gpt-6.3-astra" })
        let efforts = (astra["supported_reasoning_levels"] as? [[String: Any]])?.compactMap { $0["effort"] as? String } ?? []
        XCTAssertTrue(efforts.contains("max"))
        XCTAssertTrue(efforts.contains("ultra"))
        XCTAssertTrue(efforts.contains("persistent"))

        let personal = """
        model = "gpt-5.4"
        model_reasoning_effort = "persistent"
        service_tier = "priority"
        """
        let chosen = CodexHistory.resolveActiveModel(defaultModel: defaultModel, catalogData: catalog, personalConfig: personal)
        XCTAssertEqual(chosen, "gpt-5.4")

        let unknownPersonal = """
        model = "nonexistent-model"
        """
        XCTAssertEqual(CodexHistory.resolveActiveModel(defaultModel: defaultModel, catalogData: catalog, personalConfig: unknownPersonal), "gpt-6.3-astra")

        let rendered = String(decoding: try CodexHistory.renderConfig(
            home: URL(fileURLWithPath: "/tmp/codex-test"),
            origin: "https://cpa.ecanda.top",
            defaultModel: chosen,
            sharedHistory: true,
            personalConfig: personal
        ), as: UTF8.self)
        XCTAssertTrue(rendered.contains("model = \"gpt-5.4\""))
        XCTAssertTrue(rendered.contains("model_reasoning_effort = \"persistent\""))
        XCTAssertTrue(rendered.contains("service_tier = \"priority\""))
    }
}
