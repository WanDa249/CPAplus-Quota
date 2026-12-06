import Foundation
import CryptoKit

public struct CodexHistory {
    public struct Chat: Identifiable, Hashable {
        public let id: UUID
        public let title: String
        public let path: URL
        public let project: String
    }

    public enum Failure: LocalizedError {
        case history, catalog, model(String)
        public var errorDescription: String? {
            switch self {
            case .history: return "无法读取或导入这条 Codex 聊天。请检查 Codex 版本，关闭正在使用该团队聊天的窗口后重试。"
            case .catalog: return "无法读取团队模型列表。请检查 GPT 分组密钥和网络。"
            case .model(let name): return "团队暂不支持原模型 \(name)。"
            }
        }
    }

    public let personal: URL
    public let cli: URL
    private let scope: URL
    public var team: URL { scope.appendingPathComponent("chats", isDirectory: true) }
    public var clean: URL { scope.appendingPathComponent("clean", isDirectory: true) }
    private let files = FileManager.default
    typealias Object = [String: Any]

    public init(personal: URL, cli: URL, origin: String) {
        self.personal = personal.resolvingSymlinksInPath()
        self.cli = cli
        let digest = SHA256.hash(data: Data(origin.utf8)).map { String(format: "%02x", $0) }.joined()
        self.scope = self.personal.appendingPathComponent("switchbox", isDirectory: true)
            .appendingPathComponent(digest, isDirectory: true)
    }

    private func environment(_ home: URL, key: String? = nil) -> [String: String] {
        var env = ProcessInfo.processInfo.environment
        for name in ["CODEX_SQLITE_HOME", "CODEX_ACCESS_TOKEN", "OPENAI_API_KEY",
                     "CODEX_CLI_PATH", "CODEX_APP_RUNTIME_CLI_PATH", "SWITCHBOX_MODEL_KEY"] {
            env.removeValue(forKey: name)
        }
        env["CODEX_HOME"] = home.path
        env["SWITCHBOX_MODEL_KEY"] = key
        return env
    }

    public func launchEnvironment(home: URL, key: String) -> [String: String] {
        var env = environment(home, key: key)
        env["CODEX_ELECTRON_USER_DATA_PATH"] = home.appendingPathComponent("desktop").path
        return env
    }

    private func run(_ home: URL, _ arguments: [String], key: String? = nil,
                     requests: [(String, Object)] = []) throws -> [Object] {
        let process = Process()
        let input = Pipe(), output = Pipe()
        process.executableURL = cli
        process.arguments = arguments
        process.environment = environment(home, key: key)
        process.currentDirectoryURL = home
        process.standardInput = input
        process.standardOutput = output
        process.standardError = FileHandle.nullDevice
        try process.run()
        let timeout = DispatchWorkItem { if process.isRunning { process.terminate() } }
        DispatchQueue.global().asyncAfter(deadline: .now() + 25, execute: timeout)
        defer { timeout.cancel() }
        if !requests.isEmpty {
            defer {
                try? input.fileHandleForWriting.close()
                if process.isRunning { process.terminate() }
                process.waitUntilExit()
            }
            var buffered = Data()
            func reply(_ expected: Int) throws -> Object {
                while true {
                    if let newline = buffered.firstIndex(of: 10) {
                        let line = Data(buffered[..<newline])
                        buffered.removeSubrange(...newline)
                        if let frame = try? JSONSerialization.jsonObject(with: line) as? Object,
                           frame["id"] as? Int == expected {
                            guard let result = frame["result"] as? Object else { throw Failure.history }
                            return result
                        }
                    } else {
                        let chunk = output.fileHandleForReading.availableData
                        guard !chunk.isEmpty else { throw Failure.history }
                        buffered.append(chunk)
                    }
                }
            }
            try send(["id": 0, "method": "initialize", "params": [
                "clientInfo": ["name": "switchbox_mac_assistant", "version": "1.0"],
                "capabilities": ["experimentalApi": true]
            ]], to: input)
            _ = try reply(0)
            try send(["method": "initialized"], to: input)
            return try requests.enumerated().map { index, request in
                try send(["id": index + 1, "method": request.0, "params": request.1], to: input)
                return try reply(index + 1)
            }
        }
        try input.fileHandleForWriting.close()
        _ = output.fileHandleForReading.readDataToEndOfFile()
        process.waitUntilExit()
        guard process.terminationStatus == 0 else { throw Failure.history }
        return []
    }

    private func send(_ frame: Object, to input: Pipe) throws {
        var data = try JSONSerialization.data(withJSONObject: frame)
        data.append(10)
        try input.fileHandleForWriting.write(contentsOf: data)
    }

    private func request(_ home: URL, _ method: String, _ params: Object, key: String? = nil) throws -> Object {
        try run(home, ["-c", "features.plugins=false", "app-server"], key: key, requests: [(method, params)])[0]
    }

    private func list(_ home: URL, archived: Bool, key: String? = nil) throws -> [Object] {
        var rows: [Object] = []
        var cursor: String?
        repeat {
            let page = try request(home, "thread/list", [
                "modelProviders": [] as [String], "archived": archived, "limit": 100, "cursor": cursor as Any? ?? NSNull()
            ], key: key)
            rows += page["data"] as? [Object] ?? []
            cursor = page["nextCursor"] as? String
        } while cursor != nil
        return rows
    }

    public func chats() throws -> [Chat] {
        guard files.fileExists(atPath: personal.path) else { return [] }
        var seen = Set<UUID>()
        return try (list(personal, archived: false) + list(personal, archived: true))
            .sorted { ($0["updatedAt"] as? Int64 ?? 0) > ($1["updatedAt"] as? Int64 ?? 0) }
            .compactMap { row in
                guard let raw = row["id"] as? String, let id = UUID(uuidString: raw),
                      let path = row["path"] as? String, path.hasPrefix("/"),
                      seen.insert(id).inserted else { return nil }
                return Chat(id: id, title: row["name"] as? String ?? row["preview"] as? String ?? "未命名聊天",
                            path: URL(fileURLWithPath: path), project: row["cwd"] as? String ?? "")
            }
    }

    public func configure(home: URL, origin: String, key: String) async throws -> Set<String> {
        guard Endpoint.validKey(key) else { throw APIError.invalidKey }
        let origin = try Endpoint.normalize(origin)
        let process = Process()
        let output = Pipe()
        process.executableURL = cli
        process.arguments = ["--version"]
        process.standardOutput = output
        process.standardError = FileHandle.nullDevice
        try process.run()
        let versionText = String(decoding: output.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
        guard let range = versionText.range(of: #"[0-9]+\.[0-9]+\.[0-9]+"#, options: .regularExpression),
              let url = URL(string: origin + "/v1/models?client_version=" + String(versionText[range])) else { throw Failure.catalog }
        let session = URLSession(configuration: .ephemeral, delegate: NoRedirectDelegate(), delegateQueue: nil)
        defer { session.finishTasksAndInvalidate() }
        var query = URLRequest(url: url, timeoutInterval: 12)
        query.setValue("Bearer " + key, forHTTPHeaderField: "Authorization")
        let (catalog, response) = try await session.data(for: query)
        guard (response as? HTTPURLResponse)?.statusCode == 200,
              let manifest = try JSONSerialization.jsonObject(with: catalog) as? Object,
              let models = manifest["models"] as? [Object] else { throw Failure.catalog }
        let available = models.compactMap { item -> String? in
            guard item["visibility"] == nil || item["visibility"] as? String == "list",
                  let slug = item["slug"] as? String,
                  slug.range(of: #"^[A-Za-z0-9._:/-]{1,128}$"#, options: .regularExpression) != nil else { return nil }
            return slug
        }
        guard let defaultModel = available.first else { throw Failure.catalog }
        try files.createDirectory(at: home, withIntermediateDirectories: true)
        let catalogURL = home.appendingPathComponent("switchbox-models.json")
        let catalogPath = String(decoding: try JSONEncoder().encode(catalogURL.path), as: UTF8.self)
        let config = """
        model_provider = "switchbox-team"
        model = "\(defaultModel)"
        model_catalog_json = \(catalogPath)
        cli_auth_credentials_store = "ephemeral"

        [model_providers.switchbox-team]
        name = "Switchbox Team"
        base_url = "\(origin)/v1"
        env_key = "SWITCHBOX_MODEL_KEY"
        wire_api = "responses"
        supports_websockets = false
        requires_openai_auth = false
        """
        try catalog.write(to: catalogURL, options: .atomic)
        try config.write(to: home.appendingPathComponent("config.toml"), atomically: true, encoding: .utf8)
        return Set(available)
    }

    public func importChats(_ chats: [Chat], available: Set<String>, key: String) throws -> [UUID] {
        guard !chats.isEmpty else { return [] }
        let saved = try list(team, archived: false, key: key) + list(team, archived: true, key: key)
        return try chats.map { chat in
            let source = try Data(contentsOf: chat.path)
            let records = source.split(separator: 10).map { Data($0) }
            let model = records.reversed().lazy.compactMap { line -> String? in
                guard line.range(of: Data("\"turn_context\"".utf8)) != nil,
                      let row = try? JSONSerialization.jsonObject(with: Data(line)) as? Object,
                      row["type"] as? String == "turn_context",
                      let payload = row["payload"] as? Object else { return nil }
                return payload["model"] as? String
            }.first
            if let model, !available.contains(model) { throw Failure.model(model) }
            let prior = saved.first { row in
                if let parent = row["forkedFromId"] as? String { return UUID(uuidString: parent) == chat.id }
                guard let id = row["id"] as? String,
                      let reply = try? request(team, "thread/read", ["threadId": id, "includeTurns": false], key: key),
                      let thread = reply["thread"] as? Object,
                      let parent = thread["forkedFromId"] as? String else { return false }
                return UUID(uuidString: parent) == chat.id
            }
            let id: UUID
            if let prior, let priorID = (prior["id"] as? String).flatMap(UUID.init(uuidString:)) {
                id = priorID
            } else {
                id = try fork(chat, source: source, records: records, model: model, key: key)
            }
            return id
        }
    }

    private func fork(_ chat: Chat, source: Data, records: [Data], model: String?, key: String) throws -> UUID {
        let staging = team.appendingPathComponent("import-" + UUID().uuidString, isDirectory: true)
        let sessions = staging.appendingPathComponent("sessions", isDirectory: true)
        try files.createDirectory(at: sessions, withIntermediateDirectories: true)
        defer { try? files.removeItem(at: staging) }
        try files.copyItem(at: team.appendingPathComponent("config.toml"), to: staging.appendingPathComponent("config.toml"))
        let parent = sessions.appendingPathComponent(chat.path.lastPathComponent)
        try source.write(to: parent)
        let result = try request(staging, "thread/fork", [
            "threadId": chat.id.uuidString.lowercased(), "path": parent.path,
            "modelProvider": "switchbox-team", "model": model as Any? ?? NSNull(), "excludeTurns": true
        ], key: key)
        guard let thread = result["thread"] as? Object, let rawID = thread["id"] as? String,
              let id = UUID(uuidString: rawID), id != chat.id,
              let path = thread["path"] as? String,
              thread["modelProvider"] as? String == "switchbox-team" else { throw Failure.history }
        let fork = URL(fileURLWithPath: path).resolvingSymlinksInPath()
        let stagingRoot = staging.resolvingSymlinksInPath().path + "/"
        guard fork.path.hasPrefix(stagingRoot + "sessions/") else { throw Failure.history }
        let destination = team.appendingPathComponent(String(fork.path.dropFirst(stagingRoot.count)))
        let lines = try Data(contentsOf: fork).split(separator: 10)
        guard let first = lines.first, var metadata = try JSONSerialization.jsonObject(with: first) as? Object,
              var payload = metadata["payload"] as? Object else { throw Failure.history }
        try files.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
        let paginated = payload.removeValue(forKey: "history_base") != nil
        if paginated {
            guard let end = payload["forked_from_ordinal_exclusive"] as? Int,
                  end > 0, end <= records.count else { throw Failure.history }
            payload.removeValue(forKey: "history_mode")
            metadata["payload"] = payload
            var full = try JSONSerialization.data(withJSONObject: metadata)
            full.append(10)
            for line in Array(records[1..<end]) + lines.dropFirst().map({ Data($0) }) {
                full.append(line)
                full.append(10)
            }
            try full.write(to: destination, options: .atomic)
        } else {
            try files.moveItem(at: fork, to: destination)
        }
        let args: Object = ["threadId": rawID, "excludeTurns": true]
        _ = try run(team, ["-c", "features.plugins=false", "app-server"], key: key, requests: [
            ("thread/resume", args), ("thread/name/set", ["threadId": rawID, "name": chat.title])
        ])
        if paginated { _ = try run(team, ["migrate-rollouts", "--apply", "--thread", rawID], key: key) }
        return id
    }
}
