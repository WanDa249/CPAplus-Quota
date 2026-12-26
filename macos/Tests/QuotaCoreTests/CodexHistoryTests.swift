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

    func testCurrentMemberHistoryMigratesBothHomesAndKeepsCanonicalCopies() throws {
        let files = FileManager.default
        let root = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? files.removeItem(at: root) }
        let cli = root.appendingPathComponent("unused")
        let origin = "https://fixture.invalid"
        let history = CodexHistory(personal: root, cli: cli, origin: origin, memberID: 17)
        let other = CodexHistory(personal: root, cli: cli, origin: origin, memberID: 18)
        let legacy = CodexHistory(personal: root, cli: cli, origin: origin)
        let cleanID = try XCTUnwrap(UUID(uuidString: "0191f2d4-3412-7123-8123-123456789abd"))
        let made = try writeChat(cleanID.uuidString.lowercased(), title: "synthetic clean",
                                 root: history.clean, provider: "switchbox-team")
        let importedID = "0191f2d4-3413-7123-8123-123456789abd"
        _ = try writeChat(importedID, title: "synthetic imported", root: history.team)
        let names = Data("""
        {"id":"\(importedID)","thread_name":"最新显示标题","updated_at":"2026-12-18T19:31:00Z"}
        {"id":"\(importedID)","thread_name":"过期标题","updated_at":"2026-12-18T19:30:00Z"}
        """.utf8)
        let namesFile = history.team.appendingPathComponent("session_index.jsonl")
        try names.write(to: namesFile)
        _ = try writeChat("0191f2d4-3414-7123-8123-123456789abd", title: "other member", root: other.clean)
        _ = try writeChat("0191f2d4-3415-7123-8123-123456789abd", title: "unclaimed legacy", root: legacy.team)
        let config = history.personal.appendingPathComponent("config.toml")
        let syntheticConfig = Data("""
        model = "gpt-5.4"
        cli_auth_credentials_store = "ephemeral"
        openai_base_url = "http://127.0.0.1:1/v1"
        """.utf8)
        try syntheticConfig.write(to: config)
        let before = try Data(contentsOf: made)

        let rows = try history.memberChats()
        XCTAssertEqual(Set(rows.map { $0.chat.id.uuidString.lowercased() }), [cleanID.uuidString.lowercased(), importedID])
        XCTAssertEqual(rows.first(where: { $0.chat.id == cleanID })?.home, history.clean)
        XCTAssertEqual(rows.first(where: { $0.chat.id.uuidString.lowercased() == importedID })?.chat.title, "最新显示标题")
        XCTAssertThrowsError(try history.copyChatToSharedHistory(id: cleanID, from: other.clean))
        try history.migrateVerifiedChatsToSharedHistory()
        try history.migrateVerifiedChatsToSharedHistory()
        let entries = try XCTUnwrap(files.enumerator(atPath: history.personal.appendingPathComponent("sessions").path))
        let copiedRows = entries.compactMap { $0 as? String }.filter { $0.hasSuffix(".jsonl") }
        XCTAssertEqual(copiedRows.count, 2)
        XCTAssertTrue(copiedRows.contains { $0.contains(importedID) })
        let copied = try XCTUnwrap(copiedRows.first { $0.contains(cleanID.uuidString.lowercased()) })
        let output = history.personal.appendingPathComponent("sessions/" + copied)
        let payload = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(
            try Data(contentsOf: output).prefix { $0 != 10 }
        )) as? [String: Any])["payload"] as? [String: Any]
        XCTAssertEqual(payload?["id"] as? String, cleanID.uuidString.lowercased())
        XCTAssertEqual(payload?["model_provider"] as? String, "openai")
        let copiedBytes = try Data(contentsOf: output)
        XCTAssertThrowsError(try history.copyChatToSharedHistory(id: cleanID, from: history.clean))
        XCTAssertEqual(try Data(contentsOf: output), copiedBytes)
        if let executable = ProcessInfo.processInfo.environment["SWITCHBOX_TEST_CODEX"] {
            let official = CodexHistory(personal: root, cli: URL(fileURLWithPath: executable), origin: origin)
            let resumed = try official.request(official.personal, "thread/resume", [
                "threadId": cleanID.uuidString.lowercased(), "modelProvider": "openai"
            ])
            let thread = try XCTUnwrap(resumed["thread"] as? [String: Any])
            XCTAssertEqual(thread["id"] as? String, cleanID.uuidString.lowercased())
            let response = String(decoding: try JSONSerialization.data(withJSONObject: resumed), as: UTF8.self)
            XCTAssertTrue(response.contains("synthetic clean"))
            XCTAssertFalse(response.contains("synthetic imported"))
        }
        XCTAssertEqual(try Data(contentsOf: made), before)
        XCTAssertEqual(try Data(contentsOf: namesFile), names)
        XCTAssertEqual(try Data(contentsOf: config), syntheticConfig)
    }

    func testCatalogUsesCompleteCodexVersionWithoutAcceptingExtraArguments() {
        XCTAssertEqual(CodexHistory.catalogClientVersion("codex-cli 0.177.4\n"), "0.177.4")
        XCTAssertEqual(CodexHistory.catalogClientVersion("codex-cli 0.179.0-alpha.5.1\r\n"), "0.179.0-alpha.5.1")
        XCTAssertNil(CodexHistory.catalogClientVersion("codex-cli 0.179.0&target=other"))
        XCTAssertNil(CodexHistory.catalogClientVersion("other-cli 0.179.0"))
    }

    func testMissingLegacyParentLeavesSourceAndDoesNotBlockSharedHistory() throws {
        let files = FileManager.default
        let root = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? files.removeItem(at: root) }
        let history = CodexHistory(personal: root, cli: root.appendingPathComponent("unused"),
                                   origin: "https://fixture.invalid", memberID: 17)
        let broken = UUID()
        let recoverable = UUID()
        let badPath = try writeChat(broken.uuidString.lowercased(), title: "unlinked chat", root: history.clean)
        let rows = try Data(contentsOf: badPath).split(separator: 10)
        var metadata = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(try XCTUnwrap(rows.first))) as? [String: Any])
        var payload = try XCTUnwrap(metadata["payload"] as? [String: Any])
        payload["history_base"] = ["thread_id": UUID().uuidString.lowercased(), "end_ordinal_exclusive": 2]
        metadata["payload"] = payload
        var source = try JSONSerialization.data(withJSONObject: metadata)
        source.append(10)
        for row in rows.dropFirst() {
            source.append(Data(row))
            source.append(10)
        }
        try source.write(to: badPath)
        let goodPath = try writeChat(recoverable.uuidString.lowercased(), title: "recoverable", root: history.clean)
        try files.setAttributes([.modificationDate: Date(timeIntervalSince1970: 100)], ofItemAtPath: goodPath.path)

        try history.prepareSharedHistory()
        XCTAssertEqual(try history.migrateVerifiedChatsToSharedHistory(), Set([broken]))
        XCTAssertEqual(try history.migrateVerifiedChatsToSharedHistory(), Set([broken]))
        XCTAssertEqual(try Data(contentsOf: badPath), source)

        let sessions = try XCTUnwrap(files.enumerator(atPath: history.personal.appendingPathComponent("sessions").path))
        let copied = sessions.compactMap { $0 as? String }.filter { $0.hasSuffix(".jsonl") }
        XCTAssertEqual(copied.count, 1)
        XCTAssertTrue(copied[0].hasSuffix(recoverable.uuidString.lowercased() + ".jsonl"))
        let new = try writeChat(UUID().uuidString.lowercased(), title: "new shared chat", root: history.shared)
        let canonical = history.personal.appendingPathComponent("sessions/2024/09/13/" + new.lastPathComponent)
        XCTAssertEqual(try Data(contentsOf: canonical), try Data(contentsOf: new))
    }

    func testSharedHistoryKeepsTwoConfigurationsAndOneHistoryLocation() throws {
        let files = FileManager.default
        let root = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? files.removeItem(at: root) }
        let origin = "https://fixture.invalid"
        let cli = root.appendingPathComponent("unused")
        let history = CodexHistory(personal: root, cli: cli, origin: origin, memberID: 17)
        let unclaimed = CodexHistory(personal: root, cli: cli, origin: origin)
        let id = "0191f2d4-3412-7123-8123-123456789abd"
        let original = try writeChat(id, title: "one synthetic history", root: history.personal)
        let config = history.personal.appendingPathComponent("config.toml")
        let originalConfig = Data("model = \"original\"".utf8)
        try originalConfig.write(to: config)
        XCTAssertThrowsError(try unclaimed.prepareSharedHistory())

        try history.prepareSharedHistory()
        try history.prepareSharedHistory()
        for folder in ["sessions", "archived_sessions"] {
            XCTAssertEqual(try files.destinationOfSymbolicLink(atPath: history.shared.appendingPathComponent(folder).path),
                           history.personal.appendingPathComponent(folder).path)
        }
        let teamView = history.shared.appendingPathComponent("sessions/2024/09/13/" + original.lastPathComponent)
        XCTAssertEqual(try Data(contentsOf: original), try Data(contentsOf: teamView))
        let context = history.launchEnvironment(home: history.shared, key: "synthetic-only")
        XCTAssertEqual(context["CODEX_HOME"], history.shared.path)
        XCTAssertEqual(context["CODEX_SQLITE_HOME"], history.personal.path)
        XCTAssertNil(context["CODEX_API_KEY"])
        XCTAssertNil(context["OPENAI_API_KEY"])
        XCTAssertNil(context["SWITCHBOX_MODEL_KEY"])
        let rendered = String(decoding: try CodexHistory.renderConfig(
            home: history.shared, origin: origin, defaultModel: "synthetic-model", sharedHistory: true
        ), as: UTF8.self)
        XCTAssertTrue(rendered.contains("model_provider = \"openai\""))
        XCTAssertTrue(rendered.contains("openai_base_url = \"https://fixture.invalid/v1\""))
        XCTAssertTrue(rendered.contains("cli_auth_credentials_store = \"file\""))
        XCTAssertFalse(rendered.contains("forced_login_method"))
        XCTAssertFalse(rendered.contains("ephemeral"))
        XCTAssertFalse(rendered.contains("synthetic-only"))
        let authData = try CodexHistory.renderAuth(key: "synthetic-only")
        let authJSON = try XCTUnwrap(JSONSerialization.jsonObject(with: authData) as? [String: Any])
        XCTAssertEqual(authJSON["auth_mode"] as? String, "apikey")
        XCTAssertEqual(authJSON["OPENAI_API_KEY"] as? String, "synthetic-only")
        let prepared = CodexHistory.PreparedConfiguration(
            home: history.shared,
            catalog: Data("{\"models\":[]}".utf8),
            config: Data(rendered.utf8),
            auth: authData
        )
        let backup = try prepared.install()
        let authURL = history.shared.appendingPathComponent("auth.json")
        let perms = try XCTUnwrap(files.attributesOfItem(atPath: authURL.path)[.posixPermissions] as? NSNumber)
        XCTAssertEqual(perms.intValue & 0o777, 0o600)
        XCTAssertEqual(try Data(contentsOf: authURL), authData)
        try backup.restore()
        XCTAssertFalse(files.fileExists(atPath: authURL.path))
        XCTAssertFalse(files.fileExists(atPath: history.personal.appendingPathComponent("auth.json").path))
        XCTAssertEqual(try Data(contentsOf: config), originalConfig)
        XCTAssertNil(history.launchEnvironment(home: history.team, key: "synthetic-only")["CODEX_API_KEY"])
    }

    private static let syntheticCatalogJSON = Data("""
        {
          "models": [
            {
              "slug": "gpt-5.4",
              "display_name": "GPT-5.4",
              "description": "Synthetic regression model",
              "default_reasoning_level": "medium",
              "supported_reasoning_levels": [{"effort": "medium", "description": "Balanced"}],
              "shell_type": "shell_command",
              "visibility": "list",
              "supported_in_api": true,
              "priority": 1,
              "base_instructions": "Synthetic",
              "model_messages": {
                "instructions_template": "Synthetic",
                "instructions_variables": {}
              },
              "supports_reasoning_summaries": false,
              "support_verbosity": false,
              "truncation_policy": {"mode": "bytes", "limit": 10000},
              "supports_parallel_tool_calls": true,
              "experimental_supported_tools": [],
              "context_window": 272000,
              "effective_context_window_percent": 95,
              "input_modalities": ["text"]
            }
          ]
        }
        """.utf8)

    func testSharedHistoryResumesFromTeamAndOfficialWithoutCopying() throws {
        guard let executable = ProcessInfo.processInfo.environment["SWITCHBOX_TEST_CODEX"] else {
            throw XCTSkip("Requires the Codex CLI fixture.")
        }
        let files = FileManager.default
        let root = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? files.removeItem(at: root) }
        let history = CodexHistory(personal: root, cli: URL(fileURLWithPath: executable),
                                   origin: "https://fixture.invalid", memberID: 17)
        let id = "0191f2d4-3412-7123-8123-123456789abd"
        let title = "one synthetic shared conversation"
        let original = try writeChat(id, title: title, root: history.personal)
        try history.prepareSharedHistory()
        let sharedConfig = try CodexHistory.renderConfig(
            home: history.shared, origin: "https://fixture.invalid", defaultModel: "gpt-5.4", sharedHistory: true
        )
        let authData = try CodexHistory.renderAuth(key: "sk-synthetic-team-only")
        _ = try CodexHistory.PreparedConfiguration(
            home: history.shared, catalog: Self.syntheticCatalogJSON, config: sharedConfig, auth: authData
        ).install()
        let personalConfig = """
        model_provider = "openai"
        model = "gpt-5.4"
        openai_base_url = "http://127.0.0.1:1/v1"
        cli_auth_credentials_store = "file"
        """
        try personalConfig.write(to: history.personal.appendingPathComponent("config.toml"), atomically: true, encoding: .utf8)
        for home in [history.shared, history.personal] {
            let resumed = try history.request(home, "thread/resume", ["threadId": id, "modelProvider": "openai"])
            let thread = try XCTUnwrap(resumed["thread"] as? [String: Any])
            XCTAssertEqual(thread["id"] as? String, id)
            XCTAssertTrue(String(decoding: try JSONSerialization.data(withJSONObject: resumed), as: UTF8.self).contains(title))
        }
        let link = history.shared.appendingPathComponent("sessions/2024/09/13/" + original.lastPathComponent)
        XCTAssertEqual(link.resolvingSymlinksInPath().path, original.resolvingSymlinksInPath().path)
    }

    func testSharedHistoryAuthenticatesRealAppServerWithoutLoginWall() throws {
        guard let executable = ProcessInfo.processInfo.environment["SWITCHBOX_TEST_CODEX"] else {
            throw XCTSkip("Requires the Codex CLI fixture.")
        }
        let files = FileManager.default
        let root = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? files.removeItem(at: root) }
        let history = CodexHistory(personal: root, cli: URL(fileURLWithPath: executable),
                                   origin: "https://fixture.invalid", memberID: 17)
        let id = "0191f2d4-3412-7123-8123-123456789abe"
        let title = "synthetic auth wall regression"
        _ = try writeChat(id, title: title, root: history.personal)
        let personalConfigURL = history.personal.appendingPathComponent("config.toml")
        let personalConfig = Data("model = \"original-personal\"\n".utf8)
        try personalConfig.write(to: personalConfigURL)
        let catalog = Self.syntheticCatalogJSON
        try history.prepareSharedHistory()
        let sharedConfig = try CodexHistory.renderConfig(
            home: history.shared, origin: "https://fixture.invalid", defaultModel: "gpt-5.4", sharedHistory: true
        )
        let sharedAuth = try CodexHistory.renderAuth(key: "sk-synthetic-team-fixture")
        _ = try CodexHistory.PreparedConfiguration(
            home: history.shared, catalog: catalog, config: sharedConfig, auth: sharedAuth
        ).install()
        let sharedAccountReply = try history.request(history.shared, "account/read", ["refreshToken": false])
        let sharedAccount = try XCTUnwrap(sharedAccountReply["account"] as? [String: Any],
                                          "Expected apiKey account from shared auth.json, got: \(sharedAccountReply)")
        XCTAssertEqual(sharedAccount["type"] as? String, "apiKey")
        let sharedModelsReply = try history.request(history.shared, "model/list", [:])
        let sharedModels = (sharedModelsReply["data"] as? [[String: Any]] ?? []).compactMap { $0["model"] as? String ?? $0["id"] as? String }
        XCTAssertTrue(sharedModels.contains("gpt-5.4"), "Expected gpt-5.4 in shared model/list, got: \(sharedModelsReply)")
        let resumed = try history.request(history.shared, "thread/resume", ["threadId": id, "modelProvider": "openai"])
        XCTAssertEqual((resumed["thread"] as? [String: Any])?["id"] as? String, id)
        XCTAssertEqual(try Data(contentsOf: personalConfigURL), personalConfig)
        XCTAssertFalse(files.fileExists(atPath: history.personal.appendingPathComponent("auth.json").path))

        let cleanConfig = try CodexHistory.renderConfig(
            home: history.clean, origin: "https://fixture.invalid", defaultModel: "gpt-5.4", sharedHistory: false
        )
        _ = try CodexHistory.PreparedConfiguration(
            home: history.clean, catalog: catalog, config: cleanConfig
        ).install()
        let cleanAccountReply = try history.request(history.clean, "account/read", ["refreshToken": false],
                                                    key: "sk-synthetic-team-fixture")
        XCTAssertEqual(cleanAccountReply["requiresOpenaiAuth"] as? Bool, false,
                       "Expected requiresOpenaiAuth=false for clean home, got: \(cleanAccountReply)")
        let cleanModelsReply = try history.request(history.clean, "model/list", [:], key: "sk-synthetic-team-fixture")
        let cleanModels = (cleanModelsReply["data"] as? [[String: Any]] ?? []).compactMap { $0["model"] as? String ?? $0["id"] as? String }
        XCTAssertTrue(cleanModels.contains("gpt-5.4"), "Expected gpt-5.4 in clean model/list, got: \(cleanModelsReply)")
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
        XCTAssertTrue(rendered.contains("[shell_environment_policy]"))
        XCTAssertTrue(rendered.contains("SWITCHBOX_MODEL_KEY"))
    }

    func testSharedHistorySharesAndMergesSessionIndexAndNewestTimestamp() throws {
        let files = FileManager.default
        let root = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? files.removeItem(at: root) }
        let history = CodexHistory(personal: root, cli: root.appendingPathComponent("unused"),
                                   origin: "https://fixture.invalid", memberID: 17)
        let id = "0191f2d4-3412-7123-8123-123456789abd"
        try files.createDirectory(at: history.shared, withIntermediateDirectories: true)
        let sharedIndex = history.shared.appendingPathComponent("session_index.jsonl")
        let personalIndex = history.personal.appendingPathComponent("session_index.jsonl")
        // Fractional seconds must beat whole-second timestamp even though '.' < 'Z' in ASCII.
        try """
        {"id":"\(id)","thread_name":"旧标题","updated_at":"2026-12-20T10:00:00Z"}
        """.write(to: personalIndex, atomically: true, encoding: .utf8)
        try """
        {"id":"\(id)","thread_name":"新标题","updated_at":"2026-12-20T10:00:00.500Z"}
        """.write(to: sharedIndex, atomically: true, encoding: .utf8)
        // Also place an empty directory at shared/sessions to test safe self-healing.
        try files.createDirectory(at: history.shared.appendingPathComponent("sessions"), withIntermediateDirectories: true)

        try history.prepareSharedHistory()
        XCTAssertEqual(try files.destinationOfSymbolicLink(atPath: sharedIndex.path),
                       personalIndex.resolvingSymlinksInPath().path)
        XCTAssertEqual(try files.destinationOfSymbolicLink(atPath: history.shared.appendingPathComponent("sessions").path),
                       history.personal.appendingPathComponent("sessions").resolvingSymlinksInPath().path)
        let merged = try String(contentsOf: personalIndex, encoding: .utf8)
        XCTAssertTrue(merged.contains("新标题"))
    }

    func testStoredChatIDsRecognizesZstAndPreservesNestedArchiveOnMigration() throws {
        let files = FileManager.default
        let root = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? files.removeItem(at: root) }
        let history = CodexHistory(personal: root, cli: root.appendingPathComponent("unused"),
                                   origin: "https://fixture.invalid", memberID: 17)
        let zstID = try XCTUnwrap(UUID(uuidString: "0191f2d4-3412-7123-8123-123456789aaa"))
        let zstFolder = history.personal.appendingPathComponent("sessions/2026/12/20", isDirectory: true)
        try files.createDirectory(at: zstFolder, withIntermediateDirectories: true)
        let zstFile = zstFolder.appendingPathComponent("rollout-2026-12-20T10-00-00-\(zstID.uuidString.lowercased()).jsonl.zst")
        try Data([0x28, 0xb5, 0x2f, 0xfd]).write(to: zstFile)
        // Duplicate plain .jsonl in old team folder must be skipped because canonical already has .jsonl.zst.
        _ = try writeChat(zstID.uuidString.lowercased(), title: "dup", root: history.team)
        // Nested archived chat must migrate into archived_sessions and sync its custom title.
        let archivedID = "0191f2d4-3412-7123-8123-123456789bbb"
        let nestedDir = history.team.appendingPathComponent("archived_sessions/2026/12/18", isDirectory: true)
        try files.createDirectory(at: nestedDir, withIntermediateDirectories: true)
        let plainChat = try writeChat(archivedID, title: "fallback", root: history.team)
        let nestedTarget = nestedDir.appendingPathComponent(plainChat.lastPathComponent)
        try files.moveItem(at: plainChat, to: nestedTarget)
        try """
        {"id":"\(archivedID)","thread_name":"归档自定义标题","updated_at":"2026-12-18T12:00:00Z"}
        """.write(to: history.team.appendingPathComponent("session_index.jsonl"), atomically: true, encoding: .utf8)

        let failed = try history.migrateVerifiedChatsToSharedHistory()
        XCTAssertTrue(failed.isEmpty)
        XCTAssertTrue(history.storedChatIDs(in: history.personal).contains(zstID))
        let migratedArchive = history.personal.appendingPathComponent("archived_sessions/" + plainChat.lastPathComponent)
        XCTAssertTrue(files.fileExists(atPath: migratedArchive.path))
        let personalIndex = try String(contentsOf: history.personal.appendingPathComponent("session_index.jsonl"), encoding: .utf8)
        XCTAssertTrue(personalIndex.contains("归档自定义标题"))
        let dupInPersonal = try XCTUnwrap(files.enumerator(atPath: history.personal.appendingPathComponent("sessions").path))
            .compactMap { $0 as? String }.filter { $0.contains(zstID.uuidString.lowercased()) }
        XCTAssertEqual(dupInPersonal.count, 1)
    }

    func testClassifyCatalogFailureMapsBusinessCodes() {
        XCTAssertEqual(CodexHistory.classifyCatalogFailure(status: 429, body: Data(#"{"code":"INTERNAL_BUDGET_EXHAUSTED"}"#.utf8)), .budgetExhausted)
        XCTAssertEqual(CodexHistory.classifyCatalogFailure(status: 429, body: Data(#"{"code":"INTERNAL_KEY_BUDGET_EXHAUSTED"}"#.utf8)), .keyBudgetExhausted)
        XCTAssertEqual(CodexHistory.classifyCatalogFailure(status: 403, body: Data(#"{"code":"API_KEY_EXPIRED"}"#.utf8)), .keyUnavailable)
        XCTAssertEqual(CodexHistory.classifyCatalogFailure(status: 403, body: Data(#"{"code":"GROUP_NOT_ALLOWED"}"#.utf8)), .permissionDenied)
        XCTAssertEqual(CodexHistory.classifyCatalogFailure(status: 503, body: Data(#"{"error":{"message":"unavailable"}}"#.utf8)), .catalog)
    }

    func testSharedHistoryLinksPersonalEcosystemWithoutDestroyingConflicts() throws {
        let files = FileManager.default
        let root = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? files.removeItem(at: root) }
        let history = CodexHistory(personal: root, cli: root.appendingPathComponent("unused"),
                                   origin: "https://fixture.invalid", memberID: 17)
        try files.createDirectory(at: history.personal.appendingPathComponent("vendor_imports/skills"), withIntermediateDirectories: true)
        try files.createDirectory(at: history.shared.appendingPathComponent("skills"), withIntermediateDirectories: true)
        let keepFile = history.shared.appendingPathComponent("skills/keep.txt")
        try Data("keep-me".utf8).write(to: keepFile)
        let agentsFile = history.personal.appendingPathComponent("AGENTS.md")
        try Data("# Global Agents\n".utf8).write(to: agentsFile)
        let overrideFile = history.personal.appendingPathComponent("AGENTS.override.md")
        try Data("# Override\n".utf8).write(to: overrideFile)
        let staleLink = history.shared.appendingPathComponent("rules")
        try files.createSymbolicLink(atPath: staleLink.path, withDestinationPath: root.appendingPathComponent("missing-target").path)

        try history.prepareSharedHistory()

        // Existing non-empty shared/skills directory must be preserved without failing prepareSharedHistory.
        XCTAssertEqual(try String(contentsOf: keepFile, encoding: .utf8), "keep-me")
        XCTAssertNil(try? files.destinationOfSymbolicLink(atPath: history.shared.appendingPathComponent("skills").path))
        // Other ecosystem paths must link cleanly to personal ~/.codex.
        XCTAssertEqual(try files.destinationOfSymbolicLink(atPath: history.shared.appendingPathComponent("rules").path),
                       history.personal.appendingPathComponent("rules").resolvingSymlinksInPath().path)
        XCTAssertEqual(try files.destinationOfSymbolicLink(atPath: history.shared.appendingPathComponent("vendor_imports/skills").path),
                       history.personal.appendingPathComponent("vendor_imports/skills").resolvingSymlinksInPath().path)
        XCTAssertEqual(try files.destinationOfSymbolicLink(atPath: history.shared.appendingPathComponent("AGENTS.md").path),
                       agentsFile.resolvingSymlinksInPath().path)
        XCTAssertEqual(try files.destinationOfSymbolicLink(atPath: history.shared.appendingPathComponent("AGENTS.override.md").path),
                       overrideFile.resolvingSymlinksInPath().path)

        // Removing personal AGENTS.md must clean up the dangling symlink on next prepare.
        try files.removeItem(at: agentsFile)
        try history.prepareSharedHistory()
        XCTAssertNil(try? files.destinationOfSymbolicLink(atPath: history.shared.appendingPathComponent("AGENTS.md").path))
    }

    func testRenderConfigMergesPersonalPreferencesAndMcpWhileEnforcingSwitchboxAuth() throws {
        let home = URL(fileURLWithPath: "/tmp/switchbox-shared-fixture", isDirectory: true)
        let personalTOML = """
        model = "gpt-personal-old"
        model_provider = "openai"
        openai_base_url = "https://old.invalid/v1"
        forced_login_method = "chatgpt"
        cli_auth_credentials_store = "keyring"
        profile = "work"
        model_reasoning_effort = "high"
        approval_policy = "on-request"
        model_providers.openai.base_url = "https://dot.invalid/v1"
        shell_environment_policy.exclude = ["OLD_ONLY"]

        [shell_environment_policy]
        inherit = "core"
        exclude = ["SHOULD_DROP"]

        [model_providers.openai]
        name = "Old OpenAI"
        base_url = "https://old-table.invalid/v1"

        [model_providers.switchbox-team]
        name = "Old Team"

        [mcp_servers.demo]
        command = "echo"
        args = ["hello"]

        [projects."/tmp/demo"]
        trust_level = "trusted"

        [features]
        unified_exec = true
        """
        let rendered = String(decoding: try CodexHistory.renderConfig(
            home: home,
            origin: "https://sub2.example.invalid",
            defaultModel: "gpt-5.4",
            sharedHistory: true,
            personalConfig: personalTOML
        ), as: UTF8.self)

        XCTAssertTrue(rendered.contains("model_provider = \"openai\""))
        XCTAssertTrue(rendered.contains("model = \"gpt-5.4\""))
        XCTAssertTrue(rendered.contains("openai_base_url = \"https://sub2.example.invalid/v1\""))
        XCTAssertTrue(rendered.contains("cli_auth_credentials_store = \"file\""))
        XCTAssertTrue(rendered.contains("model_reasoning_effort = \"high\""))
        XCTAssertTrue(rendered.contains("approval_policy = \"on-request\""))
        XCTAssertTrue(rendered.contains("[mcp_servers.demo]"))
        XCTAssertTrue(rendered.contains("[projects.\"/tmp/demo\"]"))
        XCTAssertTrue(rendered.contains("[features]"))
        XCTAssertTrue(rendered.contains("exclude = [\"CODEX_API_KEY\", \"OPENAI_API_KEY\", \"SWITCHBOX_MODEL_KEY\"]"))
        // Personal auth/provider overrides must be stripped.
        XCTAssertFalse(rendered.contains("gpt-personal-old"))
        XCTAssertFalse(rendered.contains("forced_login_method"))
        XCTAssertFalse(rendered.contains("keyring"))
        XCTAssertFalse(rendered.contains("profile = \"work\""))
        XCTAssertFalse(rendered.contains("old.invalid"))
        XCTAssertFalse(rendered.contains("dot.invalid"))
        XCTAssertFalse(rendered.contains("old-table.invalid"))
        XCTAssertFalse(rendered.contains("SHOULD_DROP"))
        XCTAssertFalse(rendered.contains("OLD_ONLY"))
        XCTAssertFalse(rendered.contains("switchbox-team"))
        // TOML ordering: preserved root keys must appear before [shell_environment_policy], tables after.
        let effortRange = try XCTUnwrap(rendered.range(of: "model_reasoning_effort = \"high\""))
        let envRange = try XCTUnwrap(rendered.range(of: "[shell_environment_policy]"))
        let mcpRange = try XCTUnwrap(rendered.range(of: "[mcp_servers.demo]"))
        XCTAssertLessThan(effortRange.lowerBound, envRange.lowerBound)
        XCTAssertLessThan(envRange.lowerBound, mcpRange.lowerBound)

        // Malformed personal TOML with unclosed triple-quote must fall back cleanly without throwing.
        let malformed = "approval_policy = \"\"\"\nunclosed string"
        let fallback = String(decoding: try CodexHistory.renderConfig(
            home: home,
            origin: "https://sub2.example.invalid",
            defaultModel: "gpt-5.4",
            sharedHistory: true,
            personalConfig: malformed
        ), as: UTF8.self)
        XCTAssertTrue(fallback.contains("model_provider = \"openai\""))
        XCTAssertFalse(fallback.contains("unclosed string"))
    }

    func testMergedPersonalConfigParsesInRealAppServer() throws {
        guard let executable = ProcessInfo.processInfo.environment["SWITCHBOX_TEST_CODEX"] else {
            throw XCTSkip("Requires the Codex CLI fixture.")
        }
        let files = FileManager.default
        let root = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? files.removeItem(at: root) }
        let history = CodexHistory(personal: root, cli: URL(fileURLWithPath: executable),
                                   origin: "https://fixture.invalid", memberID: 17)
        try history.prepareSharedHistory()
        let personalTOML = """
        model = "gpt-old"
        model_reasoning_effort = "high"
        approval_policy = "on-request"

        [mcp_servers.demo]
        command = "echo"
        args = ["ok"]

        [projects."/tmp/demo"]
        trust_level = "trusted"
        """
        let mergedConfig = try CodexHistory.renderConfig(
            home: history.shared, origin: "https://fixture.invalid",
            defaultModel: "gpt-5.4", sharedHistory: true, personalConfig: personalTOML
        )
        let sharedAuth = try CodexHistory.renderAuth(key: "sk-synthetic-team-fixture")
        _ = try CodexHistory.PreparedConfiguration(
            home: history.shared, catalog: Self.syntheticCatalogJSON, config: mergedConfig, auth: sharedAuth
        ).install()
        let accountReply = try history.request(history.shared, "account/read", ["refreshToken": false])
        let account = try XCTUnwrap(accountReply["account"] as? [String: Any],
                                    "Expected apiKey account with merged config, got: \(accountReply)")
        XCTAssertEqual(account["type"] as? String, "apiKey")
        let modelsReply = try history.request(history.shared, "model/list", [:])
        let models = (modelsReply["data"] as? [[String: Any]] ?? []).compactMap { $0["model"] as? String ?? $0["id"] as? String }
        XCTAssertTrue(models.contains("gpt-5.4"), "Expected gpt-5.4 in merged config model/list, got: \(modelsReply)")
    }

    func testNormalizeCatalogSynthesizesOpenAIModelList() throws {
        let openAI = Data(#"""
        {"object":"list","data":[
            {"id":"codex-auto-review","owned_by":"openai"},
            {"id":"claude-sonnet-5-5-high","owned_by":"anthropic"},
            {"id":"gemini-4-argon-high","owned_by":"google"},
            {"id":"step-image-edit-2","owned_by":"stepfun"},
            {"id":"gpt-image-2","owned_by":"openai"},
            {"id":"gpt-6-chat-thinking","owned_by":"openai"},
            {"id":"gpt-oss-120b-medium","owned_by":"openai"},
            {"id":"gpt-5.3-codex","owned_by":"openai"},
            {"id":"gpt-5.4","owned_by":"openai"},
            {"id":"gpt-5.4","owned_by":"openai"},
            {"id":"bad id","owned_by":"openai"}
        ]}
        """#.utf8)
        let (defaultModel, catalog) = try CodexHistory.normalizeCatalog(data: openAI)
        XCTAssertEqual(defaultModel, "gpt-5.4")
        let doc = try XCTUnwrap(try JSONSerialization.jsonObject(with: catalog) as? [String: Any])
        let models = try XCTUnwrap(doc["models"] as? [[String: Any]])
        XCTAssertEqual(models.compactMap { $0["slug"] as? String }, ["gpt-5.4", "gpt-5.3-codex"])
        XCTAssertEqual(models.first?["display_name"] as? String, "GPT-5.4")
        XCTAssertEqual(models.first?["shell_type"] as? String, "shell_command")
        XCTAssertEqual(models.first?["supported_in_api"] as? Bool, true)
        XCTAssertThrowsError(try CodexHistory.normalizeCatalog(data: Data(#"{"object":"list","data":[]}"#.utf8))) { error in
            XCTAssertEqual(error as? CodexHistory.Failure, .noUsableModels)
        }

        let cacheDir = FileManager.default.temporaryDirectory.appendingPathComponent("official-cache-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: cacheDir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: cacheDir) }
        let cacheURL = cacheDir.appendingPathComponent("models_cache.json")
        try Data(#"""
        {"models":[
            {"slug":"gpt-6.3-astra","display_name":"GPT-6.3-Astra","description":"Our most capable and intuitive model.","visibility":"list","supported_in_api":true,"priority":1,"shell_type":"unified_exec"},
            {"slug":"gpt-reserve","display_name":"GPT-Reserve","visibility":"hide","supported_in_api":true,"priority":2},
            {"slug":"gpt-5.6-terra","display_name":"GPT-5.6-Terra","visibility":"hide","supported_in_api":true,"priority":11},
            {"slug":"gpt-5.6-luna","display_name":"GPT-5.6-Luna","visibility":"list","supported_in_api":true,"priority":12},
            {"slug":"codex-auto-review","display_name":"Codex Auto Review","visibility":"hide","supported_in_api":true,"priority":13}
        ]}
        """#.utf8).write(to: cacheURL)
        let cpaList = Data(#"""
        {"object":"list","data":[
            {"id":"gpt-5.6-terra","owned_by":"openai"},
            {"id":"gpt-5.6-luna","owned_by":"openai"},
            {"id":"gpt-6.3-astra","owned_by":"openai"},
            {"id":"gpt-image-2","owned_by":"openai"},
            {"id":"claude-sonnet-5-5-high","owned_by":"anthropic"},
            {"id":"codex-auto-review","owned_by":"openai"}
        ]}
        """#.utf8)
        let (enrichedDefault, enrichedCatalog) = try CodexHistory.normalizeCatalog(data: cpaList, officialCacheURLs: [cacheURL])
        XCTAssertEqual(enrichedDefault, "gpt-6.3-astra")
        let enrichedDoc = try XCTUnwrap(try JSONSerialization.jsonObject(with: enrichedCatalog) as? [String: Any])
        let enrichedModels = try XCTUnwrap(enrichedDoc["models"] as? [[String: Any]])
        XCTAssertEqual(enrichedModels.compactMap { $0["slug"] as? String }, ["gpt-6.3-astra", "gpt-5.6-terra", "gpt-5.6-luna", "codex-auto-review"])
        XCTAssertEqual(enrichedModels.first?["display_name"] as? String, "GPT-6.3-Astra")
        XCTAssertEqual(enrichedModels.first?["shell_type"] as? String, "unified_exec")
        XCTAssertEqual(enrichedModels[1]["visibility"] as? String, "hide")
    }

    func testCpaScopePreparesSharedHistoryWithoutTouchingPersonalAuthOrConfig() throws {
        let files = FileManager.default
        let root = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? files.removeItem(at: root) }
        try files.createDirectory(at: root.appendingPathComponent("skills/demo"), withIntermediateDirectories: true)
        let personalConfigURL = root.appendingPathComponent("config.toml")
        let personalAuthURL = root.appendingPathComponent("auth.json")
        let personalConfig = Data("model_provider = \"openai\"\nmodel = \"gpt-personal\"\n".utf8)
        let personalAuth = Data("{\"auth_mode\":\"chatgpt\"}\n".utf8)
        try personalConfig.write(to: personalConfigURL)
        try personalAuth.write(to: personalAuthURL)

        let cliPath = ProcessInfo.processInfo.environment["SWITCHBOX_TEST_CODEX"] ?? "/usr/bin/true"
        let history = CodexHistory(personal: root, cli: URL(fileURLWithPath: cliPath),
                                   origin: "https://cpa.fixture.invalid", cpaScope: true)
        XCTAssertTrue(history.shared.path.contains("/cpa/"))
        try history.prepareSharedHistory()
        let (_, catalog) = try CodexHistory.normalizeCatalog(data: Data(#"{"object":"list","data":[{"id":"gpt-5.4"}]}"#.utf8))
        let rendered = try CodexHistory.renderConfig(
            home: history.shared, origin: "https://cpa.fixture.invalid", defaultModel: "gpt-5.4", sharedHistory: true
        )
        let auth = try CodexHistory.renderAuth(key: "sk-cpa-synthetic-0001")
        _ = try CodexHistory.PreparedConfiguration(home: history.shared, catalog: catalog, config: rendered, auth: auth).install()

        XCTAssertEqual(try Data(contentsOf: personalConfigURL), personalConfig)
        XCTAssertEqual(try Data(contentsOf: personalAuthURL), personalAuth)
        XCTAssertTrue(files.fileExists(atPath: history.shared.appendingPathComponent("skills/demo").path))
        if ProcessInfo.processInfo.environment["SWITCHBOX_TEST_CODEX"] != nil {
            let accountReply = try history.request(history.shared, "account/read", ["refreshToken": false])
            let account = try XCTUnwrap(accountReply["account"] as? [String: Any])
            XCTAssertEqual(account["type"] as? String, "apiKey")
            let modelsReply = try history.request(history.shared, "model/list", [:])
            let models = (modelsReply["data"] as? [[String: Any]] ?? []).compactMap { $0["model"] as? String ?? $0["id"] as? String }
            XCTAssertTrue(models.contains("gpt-5.4"))
        }
    }

    func testOfficialAccountPoolSaveSwitchPrepareNewAndRemove() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("official-pool-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }

        func makeJWT(email: String, accountID: String, plan: String) -> String {
            func b64url(_ s: String) -> String {
                Data(s.utf8).base64EncodedString()
                    .replacingOccurrences(of: "+", with: "-")
                    .replacingOccurrences(of: "/", with: "_")
                    .replacingOccurrences(of: "=", with: "")
            }
            let h = b64url(#"{"alg":"none"}"#)
            let p = b64url(#"{"email":"\#(email)","https://api.openai.com/auth":{"chatgpt_account_id":"\#(accountID)","chatgpt_plan_type":"\#(plan)"}}"#)
            return "\(h).\(p).sig"
        }

        let authA = Data(#"{"auth_mode":"chatgpt","tokens":{"id_token":"\#(makeJWT(email: "alice@example.invalid", accountID: "acct-aaa", plan: "plus"))","access_token":"tok-a"}}"# .utf8)
        let authB = Data(#"{"auth_mode":"chatgpt","tokens":{"id_token":"\#(makeJWT(email: "bob@example.invalid", accountID: "acct-bbb", plan: "pro"))","access_token":"tok-b"}}"# .utf8)
        let proxyAuth = Data(#"{"OPENAI_API_KEY":"sk-proxy-test","auth_mode":"apikey"}"#.utf8)
        XCTAssertNil(OfficialAccountStore.parseOfficialAuth(proxyAuth))

        try authA.write(to: root.appendingPathComponent("auth.json"))
        let first = OfficialAccountStore.list(personalHome: root)
        XCTAssertEqual(first.count, 1)
        XCTAssertEqual(first[0].label, "alice@example.invalid (Plus)")
        let slotA = first[0].id

        try OfficialAccountStore.prepareNewLogin(personalHome: root)
        XCTAssertFalse(FileManager.default.fileExists(atPath: root.appendingPathComponent("auth.json").path))
        XCTAssertEqual(OfficialAccountStore.list(personalHome: root).count, 1)

        try authB.write(to: root.appendingPathComponent("auth.json"))
        let both = OfficialAccountStore.list(personalHome: root)
        XCTAssertEqual(both.count, 2)
        let slotB = try XCTUnwrap(both.first(where: { $0.email == "bob@example.invalid" })?.id)

        try OfficialAccountStore.switchTo(slotID: slotA, personalHome: root)
        XCTAssertEqual(try Data(contentsOf: root.appendingPathComponent("auth.json")), authA)
        let configText = try String(contentsOf: root.appendingPathComponent("config.toml"), encoding: .utf8)
        XCTAssertTrue(configText.contains(#"cli_auth_credentials_store = "file""#))

        XCTAssertTrue(try OfficialAccountStore.remove(slotID: slotB, personalHome: root))
        let remaining = OfficialAccountStore.list(personalHome: root)
        XCTAssertEqual(remaining.map(\.id), [slotA])
    }

    private func writeChat(_ id: String, title: String, root: URL, provider: String = "openai") throws -> URL {
        let timestamp = "2024-09-13T09:00:00.000Z"
        let folder = root.appendingPathComponent("sessions/2024/09/13")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let path = folder.appendingPathComponent("rollout-2024-09-13T09-00-00-\(id).jsonl")
        let entries: [(String, [String: Any])] = [
            ("session_meta", ["id": id, "timestamp": timestamp, "cwd": root.path,
                              "originator": "codex_cli_rs", "cli_version": "0.173.0",
                              "source": "cli", "model_provider": provider]),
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
