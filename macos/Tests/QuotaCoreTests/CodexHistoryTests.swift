import Foundation
import XCTest
@testable import QuotaCore

final class CodexHistoryTests: XCTestCase {
    func testBundledCLILayoutsAndEscapingSymlinks() throws {
        let files = FileManager.default
        let root = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? files.removeItem(at: root) }
        let app = root.appendingPathComponent("Codex.app")
        let resources = app.appendingPathComponent("Contents/Resources")
        try files.createDirectory(at: resources, withIntermediateDirectories: true)
        let outside = root.appendingPathComponent("external")
        XCTAssertTrue(files.createFile(atPath: outside.path, contents: Data(), attributes: [.posixPermissions: 0o755]))
        let legacy = resources.appendingPathComponent("codex")
        try files.createSymbolicLink(at: legacy, withDestinationURL: outside)
        XCTAssertThrowsError(try CodexIdentity.bundledCLI(in: app)) { error in
            XCTAssertEqual(error as? CodexIdentity.DesktopFailure, .missingCLI)
        }
        try files.removeItem(at: legacy)
        for path in ["codex", "codex-cli/bin/codex", "codex-cli/CodexCLI.app/Contents/MacOS/codex"] {
            let file = resources.appendingPathComponent(path)
            try files.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            XCTAssertTrue(files.createFile(atPath: file.path, contents: Data(), attributes: [.posixPermissions: 0o755]))
            XCTAssertEqual(try CodexIdentity.bundledCLI(in: app).path, file.resolvingSymlinksInPath().path)
            try files.removeItem(at: file)
        }
    }

    func testFreshMacWithoutPersonalHomeOrHistory() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let history = CodexHistory(personal: root, cli: root.appendingPathComponent("must-not-run"),
                                   origin: "https://team.example.invalid", memberID: 7)
        XCTAssertTrue(try history.chats().isEmpty)
        let result = try history.importChats([], key: "synthetic")
        XCTAssertTrue(result.imported.isEmpty && result.failed.isEmpty)
        XCTAssertFalse(FileManager.default.fileExists(atPath: root.path))
        let config = CodexHistory.PreparedConfiguration(home: history.clean, catalog: Data("{}".utf8), config: Data())
        let backup = try config.install()
        XCTAssertTrue(FileManager.default.fileExists(atPath: history.clean.appendingPathComponent("config.toml").path))
        XCTAssertFalse(FileManager.default.fileExists(atPath: history.team.path))
        try backup.restore()
    }

    func testSavedChatIndexRecognizesForkFromFileHead() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        let child = UUID(), parent = UUID()
        let file = root.appendingPathComponent("chat.jsonl")
        let payload: [String: Any] = ["forked_from_id": parent.uuidString, "switchbox_migration_pending": true]
        let head = try JSONSerialization.data(withJSONObject: ["type": "session_meta", "payload": payload])
        try (head + Data([10])).write(to: file)
        let index = CodexHistory.savedChatIndex([["id": child.uuidString, "path": file.path]])
        XCTAssertEqual(index[child]?.id, child)
        XCTAssertEqual(index[parent]?.id, child)
        XCTAssertEqual(index[parent]?.pending, true)
    }

    func testMemberProfilesIsolateSameSiteAccountsAndPreserveLegacyHistory() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let cli = root.appendingPathComponent("synthetic-codex")
        let origin = "https://team.example.invalid"
        let legacy = CodexHistory(personal: root, cli: cli, origin: origin)
        let first = CodexHistory(personal: root, cli: cli, origin: origin, memberID: 10)
        let other = CodexHistory(personal: root, cli: cli, origin: origin, memberID: 20)
        let originalSigner = CodexHistory(personal: root, cli: cli, origin: origin, memberID: 10)
        let anotherSite = CodexHistory(personal: root, cli: cli, origin: "https://another.example.invalid", memberID: 10)
        let fixture = Data("synthetic legacy team chat".utf8)
        try FileManager.default.createDirectory(at: legacy.team, withIntermediateDirectories: true)
        try fixture.write(to: legacy.team.appendingPathComponent("legacy.jsonl"))

        XCTAssertEqual(first.personal, other.personal)
        XCTAssertEqual(first.team, originalSigner.team)
        XCTAssertEqual(first.clean, originalSigner.clean)
        XCTAssertNotEqual(first.team, other.team)
        XCTAssertNotEqual(first.clean, other.clean)
        XCTAssertNotEqual(first.team, anotherSite.team)
        XCTAssertNotEqual(first.clean, anotherSite.clean)
        XCTAssertNotEqual(first.team, legacy.team)
        XCTAssertNotEqual(first.clean, legacy.clean)
        XCTAssertEqual(first.legacyHomes, [legacy.team])
        XCTAssertFalse(FileManager.default.fileExists(atPath: first.team.appendingPathComponent("legacy.jsonl").path))
        XCTAssertEqual(try Data(contentsOf: legacy.team.appendingPathComponent("legacy.jsonl")), fixture)
    }

    func testConfigurationRestorePreservesPreviousFilesAndPersonalHistory() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let home = root.appendingPathComponent("team")
        try FileManager.default.createDirectory(at: home, withIntermediateDirectories: true)
        let personal = root.appendingPathComponent("personal.jsonl")
        let originalHistory = Data("synthetic personal history".utf8)
        try originalHistory.write(to: personal)
        let config = home.appendingPathComponent("config.toml")
        let catalog = home.appendingPathComponent("switchbox-models.json")
        let oldConfig = Data("model = 'previous'".utf8)
        try oldConfig.write(to: config)
        let prepared = CodexHistory.PreparedConfiguration(home: home,
                                                           catalog: Data("synthetic catalog".utf8),
                                                           config: Data("model = 'candidate'".utf8))
        XCTAssertEqual(try Data(contentsOf: config), oldConfig)
        XCTAssertFalse(FileManager.default.fileExists(atPath: catalog.path))

        let backup = try prepared.install()
        XCTAssertEqual(try Data(contentsOf: config), prepared.config)
        XCTAssertEqual(try Data(contentsOf: catalog), prepared.catalog)
        try backup.restore()
        XCTAssertEqual(try Data(contentsOf: config), oldConfig)
        XCTAssertFalse(FileManager.default.fileExists(atPath: catalog.path))
        XCTAssertEqual(try Data(contentsOf: personal), originalHistory)
    }

    func testConfigurationRestorePreservesExternalEdits() throws {
        let home = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: home) }
        let prepared = CodexHistory.PreparedConfiguration(home: home,
                                                           catalog: Data("catalog".utf8),
                                                           config: Data("generated config".utf8))
        let backup = try prepared.install()
        let config = home.appendingPathComponent("config.toml")
        let external = Data("outside editor's config".utf8)
        try external.write(to: config, options: .atomic)
        XCTAssertThrowsError(try backup.restore())
        XCTAssertEqual(try Data(contentsOf: config), external)
        XCTAssertFalse(FileManager.default.fileExists(atPath: home.appendingPathComponent("switchbox-models.json").path))
    }

    func testSelectedHistoryIsImportedAndReused() throws {
        try assertSelectedHistoryIsImported(fromLegacyTeam: false)
    }

    func testLegacyTeamHistoryCopiesSelectedChatAndPreservesBothHomes() throws {
        try assertSelectedHistoryIsImported(fromLegacyTeam: true)
    }

    func testLegacyTeamInventoryReadsArchivedRolloutsAndRejectsOtherSources() throws {
        let files = FileManager.default
        let root = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? files.removeItem(at: root) }
        let origin = "https://fixture.invalid"
        let cli = root.appendingPathComponent("unused")
        let legacy = CodexHistory(personal: root, cli: cli, origin: origin)
        let history = CodexHistory(personal: root, cli: cli, origin: origin, memberID: 17)
        let otherSite = CodexHistory(personal: root, cli: cli, origin: "https://another.invalid")
        let id = "0191f2d4-3412-7123-8123-123456789abd"
        let original = try writeChat(id, title: "archived team chat", root: legacy.clean)
        let archived = legacy.clean.appendingPathComponent("archived_sessions", isDirectory: true)
        try files.createDirectory(at: archived, withIntermediateDirectories: true)
        let path = archived.appendingPathComponent(original.lastPathComponent)
        try files.moveItem(at: original, to: path)
        try files.createSymbolicLink(at: original, withDestinationURL: path)
        let before = try Data(contentsOf: path)

        let chats = try history.legacyChats(in: legacy.clean)
        XCTAssertEqual(chats.map(\.id), [try XCTUnwrap(UUID(uuidString: id))])
        XCTAssertEqual(chats.first?.path.resolvingSymlinksInPath().path, path.resolvingSymlinksInPath().path)
        XCTAssertEqual(chats.first?.title, "archived team chat")
        XCTAssertEqual(try Data(contentsOf: path), before)
        XCTAssertThrowsError(try history.legacyChats(in: otherSite.clean))
        XCTAssertFalse(files.fileExists(atPath: history.team.path))
    }

    private func assertSelectedHistoryIsImported(fromLegacyTeam: Bool) throws {
        guard let executable = ProcessInfo.processInfo.environment["SWITCHBOX_TEST_CODEX"] else {
            throw XCTSkip("Requires the Codex CLI fixture.")
        }
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let cli = URL(fileURLWithPath: executable)
        let origin = "https://fixture.invalid"
        let history = CodexHistory(personal: root, cli: cli, origin: origin, memberID: fromLegacyTeam ? 17 : nil)
        let legacyHome = fromLegacyTeam ? CodexHistory(personal: root, cli: cli, origin: origin).team : nil
        let ids = ["0191f2d4-3412-7123-8123-123456789abd", "0191f2d4-3413-7123-8123-123456789abd"]
        let paths = try ids.enumerated().map { index, id in
            try writeChat(id, title: "old-chat-\(index)", root: legacyHome ?? root)
        }
        let before = try paths.map { try Data(contentsOf: $0) }
        let chats = try legacyHome.map { try history.legacyChats(in: $0) } ?? history.chats()
        XCTAssertEqual(Set(chats.map { $0.id.uuidString.lowercased() }), Set(ids))
        let chosen = try XCTUnwrap(chats.first { $0.id.uuidString.lowercased() == ids[0] })
        try FileManager.default.createDirectory(at: history.team, withIntermediateDirectories: true)
        let config = """
        model_provider = "switchbox-team"
        model = "team-default"
        cli_auth_credentials_store = "ephemeral"
        [model_providers.switchbox-team]
        name = "Synthetic team"
        base_url = "http://127.0.0.1:1/v1"
        env_key = "SWITCHBOX_MODEL_KEY"
        wire_api = "responses"
        """
        try config.write(to: history.team.appendingPathComponent("config.toml"), atomically: true, encoding: .utf8)
        let key = "sk-synthetic-fixture"
        let imported = try history.importChats([chosen], key: key, legacyHome: legacyHome).imported
        XCTAssertEqual(imported.count, 1)
        XCTAssertEqual(imported.first, chosen.id)
        let lookup = CodexHistory(personal: history.team, cli: URL(fileURLWithPath: executable),
                                  origin: "https://fixture.invalid")
        let listed = try lookup.chats()
        XCTAssertEqual(listed.map(\.id), imported)
        let rollout = try String(contentsOf: XCTUnwrap(listed.first).path, encoding: .utf8)
        XCTAssertTrue(rollout.contains("old-chat-0"))
        XCTAssertTrue(rollout.contains("original-model"))
        XCTAssertFalse(rollout.contains("old-chat-1"))
        let repeated = try history.importChats([chosen], key: key, legacyHome: legacyHome)
        if fromLegacyTeam {
            XCTAssertTrue(repeated.imported.isEmpty)
            XCTAssertEqual(repeated.failed[chosen.id], "新版已有同一会话 ID，已保留新版记录。")
            XCTAssertEqual(try String(contentsOf: XCTUnwrap(listed.first).path, encoding: .utf8), rollout)
            // Resuming can append settings to the new copy, so check the retry before resuming.
            let resumed = try history.request(history.team, "thread/resume", [
                "threadId": chosen.id.uuidString.lowercased(), "modelProvider": "switchbox-team"
            ], key: key)
            let thread = try XCTUnwrap(resumed["thread"] as? [String: Any])
            XCTAssertEqual(thread["id"] as? String, chosen.id.uuidString.lowercased())
            let response = String(decoding: try JSONSerialization.data(withJSONObject: resumed), as: UTF8.self)
            XCTAssertTrue(response.contains("old-chat-0"))
            XCTAssertFalse(response.contains("old-chat-1"))
        } else {
            XCTAssertEqual(repeated.imported, imported)
        }
        XCTAssertEqual(try paths.map { try Data(contentsOf: $0) }, before)
        XCTAssertTrue(try history.importChats([], key: key).imported.isEmpty)
        XCTAssertFalse(FileManager.default.fileExists(atPath: history.clean.appendingPathComponent("sessions").path))
    }

    func testRenderedConfigAlwaysIncludesLocalModelCatalogForModernCodexCLI() throws {
        let home = URL(fileURLWithPath: "/tmp/switchbox-test/clean", isDirectory: true)
        let rendered = String(decoding: try CodexHistory.renderConfig(
            home: home,
            origin: "https://team.example.invalid",
            defaultModel: "gpt-6.3-astra"
        ), as: UTF8.self)
        XCTAssertTrue(rendered.contains("model = \"gpt-6.3-astra\""))
        XCTAssertTrue(rendered.contains("model_catalog_json = \"/tmp/switchbox-test/clean/switchbox-models.json\""))
        XCTAssertFalse(rendered.contains("model_catalog_url"))
        XCTAssertTrue(rendered.contains("base_url = \"https://team.example.invalid/v1\""))
        XCTAssertTrue(rendered.contains("requires_openai_auth = false"))
    }

    private func writeChat(_ id: String, title: String, root: URL) throws -> URL {
        let timestamp = "2024-09-13T09:00:00.000Z"
        let folder = root.appendingPathComponent("sessions/2024/09/13")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let path = folder.appendingPathComponent("rollout-2024-09-13T09-00-00-\(id).jsonl")
        let entries: [(String, [String: Any])] = [
            ("session_meta", ["id": id, "timestamp": timestamp, "cwd": root.path,
                              "originator": "codex_cli_rs", "cli_version": "0.173.0",
                              "source": "cli", "model_provider": "openai"]),
            ("event_msg", ["type": "user_message", "message": title]),
            ("response_item", ["type": "message", "role": "user",
                               "content": [["type": "input_text", "text": title]]]),
            ("turn_context", ["cwd": root.path, "approval_policy": "on-request",
                              "sandbox_policy": ["type": "read-only"], "model": "original-model"])
        ]
        var data = Data()
        for (type, payload) in entries {
            data.append(try JSONSerialization.data(withJSONObject: ["timestamp": timestamp, "type": type, "payload": payload]))
            data.append(10)
        }
        try data.write(to: path)
        return path
    }
}
