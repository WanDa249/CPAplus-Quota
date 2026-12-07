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
                     requests: [(String, Object)] = [], allowRejected: Bool = false) throws -> [Object] {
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
                            if allowRejected && expected != 0 && frame["error"] != nil { return ["switchboxRejected": true] }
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

    public struct ImportResult: Sendable {
        public var imported: [UUID] = []
        public var failed: [UUID: String] = [:]
    }

    public func importChats(_ chats: [Chat], available: Set<String>, key: String) throws -> ImportResult {
        var result = ImportResult()
        guard !chats.isEmpty else { return result }
        let saved = try list(team, archived: false, key: key) + list(team, archived: true, key: key)
        let personalRows = try list(personal, archived: false) + list(personal, archived: true)
        let paths = Dictionary(personalRows.compactMap { row -> (UUID, URL)? in
            guard let raw = row["id"] as? String, let id = UUID(uuidString: raw),
                  let path = row["path"] as? String else { return nil }
            return (id, URL(fileURLWithPath: path))
        }, uniquingKeysWith: { first, _ in first })
        var prepared: [(Chat, UUID, Bool)] = []
        for chat in chats {
            do {
                let source = try rollout(chat.path)
                let model = source.lines.reversed().lazy.compactMap { line -> String? in
                    guard line.range(of: Data("\"turn_context\"".utf8)) != nil,
                          let row = try? JSONSerialization.jsonObject(with: line) as? Object,
                          row["type"] as? String == "turn_context",
                          let payload = row["payload"] as? Object else { return nil }
                    return payload["model"] as? String
                }.first
                if let model, !available.contains(model) { throw Failure.model(model) }
                let prior = saved.first { row in
                    if (row["id"] as? String).flatMap(UUID.init(uuidString:)) == chat.id { return true }
                    if let parent = row["forkedFromId"] as? String { return UUID(uuidString: parent) == chat.id }
                    guard let path = row["path"] as? String,
                          let metadata = try? FileHandle(forReadingFrom: URL(fileURLWithPath: path)) else { return false }
                    defer { try? metadata.close() }
                    guard let data = try? metadata.read(upToCount: 1024 * 1024), let first = data.split(separator: 10).first,
                          let entry = try? JSONSerialization.jsonObject(with: first) as? Object,
                          let payload = entry["payload"] as? Object,
                          let parent = payload["forked_from_id"] as? String else { return false }
                    return UUID(uuidString: parent) == chat.id
                }
                let id = (prior?["id"] as? String).flatMap(UUID.init(uuidString:)) ?? chat.id
                let migrate: Bool
                if let path = prior?["path"] as? String {
                    migrate = try rollout(URL(fileURLWithPath: path)).payload["switchbox_migration_pending"] as? Bool == true
                } else {
                    migrate = try transfer(chat, source: source, paths: paths)
                }
                prepared.append((chat, id, migrate))
            } catch { result.failed[chat.id] = error.localizedDescription }
        }
        let requests: [(String, Object)] = prepared.map { item in
            ("thread/name/set", ["threadId": item.1.uuidString.lowercased(),
                                  "name": item.0.title.isEmpty ? "未命名聊天" : item.0.title])
        }
        guard !requests.isEmpty else { return result }
        let replies = try run(team, ["-c", "features.plugins=false", "app-server"], key: key,
                              requests: requests, allowRejected: true)
        let indexed = zip(prepared, replies).compactMap { item, reply -> (Chat, UUID, Bool)? in
            if reply["switchboxRejected"] as? Bool == true {
                result.failed[item.0.id] = Failure.history.localizedDescription
                return nil
            }
            return item
        }
        let pending = indexed.filter { $0.2 }
        if !pending.isEmpty {
            do { try migrate(pending.map { $0.1 }, key: key) }
            catch {
                for (chat, id, _) in pending {
                    do { try migrate([id], key: key) }
                    catch { result.failed[chat.id] = error.localizedDescription }
                }
            }
        }
        result.imported = indexed.filter { result.failed[$0.0.id] == nil }.map { $0.1 }
        return result
    }

    private typealias Rollout = (metadata: Object, payload: Object, lines: [Data])

    private func rollout(_ url: URL) throws -> Rollout {
        let lines = try Data(contentsOf: url).split(separator: 10).map { Data($0) }
        guard let first = lines.first, let metadata = try JSONSerialization.jsonObject(with: first) as? Object,
              metadata["type"] as? String == "session_meta", let payload = metadata["payload"] as? Object else { throw Failure.history }
        return (metadata, payload, Array(lines.dropFirst()))
    }

    private func inherited(_ source: Rollout, paths: [UUID: URL], seen: Set<UUID>, end: Int) throws -> [Data] {
        guard let base = source.payload["history_base"] as? Object else { return Array(source.lines.prefix(end - 1)) }
        guard let raw = base["thread_id"] as? String, let id = UUID(uuidString: raw),
              let limit = base["end_ordinal_exclusive"] as? Int, limit > 0,
              let path = paths[id], !seen.contains(id), seen.count < 64 else { throw Failure.history }
        let parent = try inherited(rollout(path), paths: paths, seen: seen.union([id]), end: min(end, limit))
        guard parent.count == min(end, limit) - 1 else { throw Failure.history }
        return parent + source.lines.prefix(max(0, end - limit))
    }

    private func transfer(_ chat: Chat, source: Rollout, paths: [UUID: URL]) throws -> Bool {
        guard ((source.payload["id"] ?? source.payload["session_id"]) as? String).flatMap(UUID.init(uuidString:)) == chat.id else { throw Failure.history }
        var (metadata, payload, _) = source
        let paginated = payload["history_mode"] as? String == "paginated" || payload["history_base"] != nil
        payload["model_provider"] = "switchbox-team"
        payload["account_scoped"] = false
        payload.removeValue(forKey: "history_base")
        payload.removeValue(forKey: "history_mode")
        if paginated { payload["switchbox_migration_pending"] = true }
        metadata["payload"] = payload
        var data = try JSONSerialization.data(withJSONObject: metadata)
        data.append(10)
        for var line in try inherited(source, paths: paths, seen: [chat.id], end: Int.max) {
            if line.range(of: Data("\"thread_settings_applied\"".utf8)) != nil,
               var entry = try? JSONSerialization.jsonObject(with: line) as? Object,
               var event = entry["payload"] as? Object, event["type"] as? String == "thread_settings_applied",
               var settings = event["thread_settings"] as? Object {
                settings["model_provider_id"] = "switchbox-team"
                event["thread_settings"] = settings
                entry["payload"] = event
                line = try JSONSerialization.data(withJSONObject: entry)
            }
            data.append(line)
            data.append(10)
        }
        let clock = DateFormatter()
        clock.calendar = Calendar(identifier: .gregorian)
        clock.locale = Locale(identifier: "en_US_POSIX")
        clock.timeZone = TimeZone(secondsFromGMT: 0)
        clock.dateFormat = "yyyy/MM/dd"
        let directory = team.appendingPathComponent("sessions/" + clock.string(from: Date()))
        try files.createDirectory(at: directory, withIntermediateDirectories: true)
        try data.write(to: directory.appendingPathComponent(chat.path.lastPathComponent), options: .atomic)
        return paginated
    }

    private func migrate(_ ids: [UUID], key: String) throws {
        _ = try run(team, ["migrate-rollouts", "--apply"] + ids.flatMap { ["--thread", $0.uuidString.lowercased()] }, key: key)
    }
}
