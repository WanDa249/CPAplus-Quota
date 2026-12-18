import XCTest
@testable import CPAplusQuota

final class BrandMigrationTests: XCTestCase {
    func testMemberMigrationSelectsOnlyMemberPreferencesAndDevice() throws {
        let server = "https://members.example.invalid"
        let old: [String: Any] = [
            "server": server, "memberMode": true, "alwaysShow": false,
            "codexDevice:" + server: 42, "notes:" + server: ["private": "note"]
        ]
        let result = try XCTUnwrap(Brand.legacyPreferences(old, member: true))
        XCTAssertEqual(result["server"] as? String, server)
        XCTAssertEqual(result["codexDevice:" + server] as? Int, 42)
        XCTAssertEqual(result["alwaysShow"] as? Bool, false)
        XCTAssertNil(result["notes:" + server])
        XCTAssertNil(Brand.legacyPreferences(old, member: false))
    }

    func testPreMemberPreferencesAndAmbiguousOrigin() throws {
        let server = "https://cpa.example.invalid"
        let old: [String: Any] = ["server": server, "notes:" + server: ["account": "test"]]
        XCTAssertNotNil(Brand.legacyPreferences(old, member: false)?["notes:" + server])
        XCTAssertNil(Brand.legacyPreferences(old, member: true))
        XCTAssertNil(Brand.legacyPreferences(["server": server + "/path"], member: false))
        XCTAssertNil(Brand.legacyPreferences(["alwaysShow": true], member: false))
    }
}
