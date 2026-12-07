import Foundation
import XCTest
import QuotaCore

final class CodexHistoryTests: XCTestCase {
    func testSelectedHistoryIsImportedAndReused() throws {
        guard let executable = ProcessInfo.processInfo.environment["SWITCHBOX_TEST_CODEX"] else {
            throw XCTSkip("Requires the Codex CLI fixture.")
        }
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let history = CodexHistory(personal: root, cli: URL(fileURLWithPath: executable),
                                   origin: "https://fixture.invalid")
        let ids = ["0191f2d4-3412-7123-8123-123456789abd", "0191f2d4-3413-7123-8123-123456789abd"]
        let paths = try ids.enumerated().map { index, id in
            try writeChat(id, title: "old-chat-\(index)", root: root)
        }
        let before = try paths.map { try Data(contentsOf: $0) }
        let chats = try history.chats()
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
        XCTAssertNotNil(try history.importChats([chosen], available: ["other-model"], key: key).failed[chosen.id])
        let imported = try history.importChats([chosen], available: ["original-model"], key: key).imported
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
        XCTAssertEqual(try history.importChats([chosen], available: ["original-model"], key: key).imported, imported)
        XCTAssertEqual(try paths.map { try Data(contentsOf: $0) }, before)
        XCTAssertTrue(try history.importChats([], available: [], key: key).imported.isEmpty)
        XCTAssertFalse(FileManager.default.fileExists(atPath: history.clean.appendingPathComponent("sessions").path))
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
