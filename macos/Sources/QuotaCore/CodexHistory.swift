import Foundation
import Darwin
import CryptoKit

public struct CodexHistory {
    public struct Chat: Identifiable, Hashable, Sendable {
        public let id: UUID
        public let title: String
        public let path: URL
        public let project: String
        public let updatedAt: Date?
        public let provider: String?

        public init(id: UUID, title: String, path: URL, project: String, updatedAt: Date? = nil, provider: String? = nil) {
            self.id = id
            self.title = title
            self.path = path
            self.project = project
            self.updatedAt = updatedAt
            self.provider = provider
        }
    }

    public struct MemberChat: Sendable {
        public let chat: Chat
        public let home: URL
    }

    public enum Failure: LocalizedError, Equatable {
        case history, sharedDirectory, selectedChatRecovery, officialConflict, catalog, noUsableModels
        case budgetExhausted, keyBudgetExhausted, keyUnavailable, concurrencyLimit, permissionDenied
        case launch, officialLaunch, switchInProgress, configurationRecovery
        public var errorDescription: String? {
            switch self {
            case .history: return "无法读取或导入这条 Codex 聊天。请检查 Codex 版本，关闭正在使用该团队聊天的窗口后重试。"
            case .sharedDirectory: return "无法连接 Codex 共用聊天目录。请复制诊断以便检查目录。"
            case .selectedChatRecovery: return "所选旧聊天未能恢复，原记录已保留。你仍可新建对话或打开其他聊天。"
            case .officialConflict: return "官方历史中已有同一会话 ID。已保留两个空间里的记录。"
            case .catalog: return "无法读取团队模型列表。请检查 GPT 分组密钥和网络。"
            case .noUsableModels: return "当前设备暂无可用模型。请稍后刷新重试。"
            case .budgetExhausted: return "团队 Codex 当前可用额度不足。请查看额度明细或改用官方连接打开。"
            case .keyBudgetExhausted: return "本设备的团队额度不足。请联系团队管理员核对设备限额。"
            case .keyUnavailable: return "当前设备密钥已失效或已停用。请刷新设备列表或重新绑定。"
            case .concurrencyLimit: return "团队请求已达并发上限。请等当前请求完成后重试。"
            case .permissionDenied: return "当前账号没有可用的 GPT 分组权限或订阅。请联系管理员核对。"
            case .launch: return "团队 Codex 启动后立即退出。请检查官方 Codex 是否可正常打开，再重试团队连接。"
            case .officialLaunch: return "官方 Codex 启动后立即退出。请检查官方 Codex 是否可正常打开后重试。"
            case .switchInProgress: return "上一次 Codex 切换正在收尾，请稍后重试。"
            case .configurationRecovery: return "未能恢复团队 Codex 配置。个人环境未修改，请检查团队目录权限后重试。"
            }
        }
    }

    private static let diagnosticLock = NSLock()
    private static var lastDiagnosticValue: String?

    private static func recordDiagnostic(_ text: String) {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        diagnosticLock.lock()
        lastDiagnosticValue = String(trimmed.prefix(500))
        diagnosticLock.unlock()
    }

    public static func takeLastDiagnostic() -> String? {
        diagnosticLock.lock()
        defer { diagnosticLock.unlock() }
        let value = lastDiagnosticValue
        lastDiagnosticValue = nil
        return value
    }

    static func classifyCatalogFailure(status: Int, body: Data) -> Failure {
        if body.count <= 8192,
           let obj = try? JSONSerialization.jsonObject(with: body) as? Object,
           let code = (obj["code"] as? String) ?? ((obj["error"] as? Object)?["code"] as? String) {
            switch code {
            case "API_KEY_EXPIRED", "API_KEY_DISABLED", "INVALID_API_KEY":
                return .keyUnavailable
            case "INSUFFICIENT_BALANCE", "API_KEY_QUOTA_EXHAUSTED", "INTERNAL_BUDGET_EXHAUSTED":
                return .budgetExhausted
            case "INTERNAL_KEY_BUDGET_EXHAUSTED":
                return .keyBudgetExhausted
            case "INTERNAL_BUDGET_CONCURRENCY_LIMIT":
                return .concurrencyLimit
            case "SUBSCRIPTION_NOT_FOUND", "SUBSCRIPTION_INVALID", "GROUP_NOT_ALLOWED", "INTERNAL_BUDGET_PERMISSION_REVOKED":
                return .permissionDenied
            default:
                break
            }
        }
        if status == 401 { return .keyUnavailable }
        return .catalog
    }

    public let personal: URL
    public let cli: URL
    private let personalSQLiteHome: URL
    private let scope: URL
    private let siteScope: URL
    public var team: URL { scope.appendingPathComponent("chats", isDirectory: true) }
    public var clean: URL { scope.appendingPathComponent("clean", isDirectory: true) }
    public var shared: URL { scope.appendingPathComponent("shared", isDirectory: true) }
    public var legacyHomes: [URL] {
        ["chats", "clean"].map { siteScope.appendingPathComponent($0, isDirectory: true) }
            .filter { files.fileExists(atPath: $0.path) }
    }
    private let files = FileManager.default
    typealias Object = [String: Any]

    public init(personal: URL, cli: URL, origin: String, memberID: Int? = nil, personalSQLiteHome: URL? = nil, cpaScope: Bool = false) {
        self.personal = personal.resolvingSymlinksInPath()
        self.cli = cli
        self.personalSQLiteHome = personalSQLiteHome?.resolvingSymlinksInPath() ?? self.personal
        let digest = SHA256.hash(data: Data(origin.utf8)).map { String(format: "%02x", $0) }.joined()
        let rootName = cpaScope ? "cpa" : "switchbox"
        let site = self.personal.appendingPathComponent(rootName, isDirectory: true)
            .appendingPathComponent(digest, isDirectory: true)
        self.siteScope = site
        if let memberID {
            self.scope = site.appendingPathComponent("members", isDirectory: true)
                .appendingPathComponent(String(memberID), isDirectory: true)
        } else if cpaScope {
            self.scope = site.appendingPathComponent("shared-profile", isDirectory: true)
        } else {
            self.scope = site
        }
    }

    private func environment(_ home: URL, key: String? = nil) -> [String: String] {
        var env = ProcessInfo.processInfo.environment
        for name in ["CODEX_SQLITE_HOME", "CODEX_API_KEY", "CODEX_ACCESS_TOKEN", "OPENAI_API_KEY",
                     "OPENAI_BASE_URL", "CODEX_ELECTRON_USER_DATA_PATH", "SUB2_CODEX_API_KEY",
                     "CODEX_CLI_PATH", "CODEX_APP_RUNTIME_CLI_PATH", "SWITCHBOX_MODEL_KEY"] {
            env.removeValue(forKey: name)
        }
        env["CODEX_HOME"] = home.path
        if home == personal || home == shared {
            env["CODEX_SQLITE_HOME"] = personalSQLiteHome.path
        }
        if home != shared && home != personal {
            env["SWITCHBOX_MODEL_KEY"] = key
        }
        return env
    }

    public func launchEnvironment(home: URL, key: String) -> [String: String] {
        var env = environment(home, key: key)
        env["CODEX_ELECTRON_USER_DATA_PATH"] = home.appendingPathComponent("desktop").path
        return env
    }

    private static func terminateProcess(_ process: Process) {
        guard process.isRunning else { return }
        process.terminate()
        let deadline = Date().addingTimeInterval(1.5)
        while process.isRunning && Date() < deadline {
            Thread.sleep(forTimeInterval: 0.05)
        }
        if process.isRunning {
            kill(process.processIdentifier, SIGKILL)
        }
    }

    private func runSession(_ home: URL, _ arguments: [String], key: String? = nil,
                            work: ((String, Object, Bool) throws -> Object) throws -> Void) throws {
        let process = Process()
        let input = Pipe(), output = Pipe(), errPipe = Pipe()
        process.executableURL = cli
        process.arguments = arguments
        process.environment = environment(home, key: key)
        process.currentDirectoryURL = home
        process.standardInput = input
        process.standardOutput = output
        process.standardError = errPipe
        try process.run()
        let stderrLock = NSLock()
        var stderrBuffer = Data()
        errPipe.fileHandleForReading.readabilityHandler = { handle in
            let chunk = handle.availableData
            guard !chunk.isEmpty else {
                handle.readabilityHandler = nil
                return
            }
            stderrLock.lock()
            if stderrBuffer.count < 4096 {
                stderrBuffer.append(chunk.prefix(4096 - stderrBuffer.count))
            }
            stderrLock.unlock()
        }
        let timeout = DispatchWorkItem { Self.terminateProcess(process) }
        DispatchQueue.global().asyncAfter(deadline: .now() + 25, execute: timeout)
        defer {
            timeout.cancel()
            errPipe.fileHandleForReading.readabilityHandler = nil
            try? input.fileHandleForWriting.close()
            if process.isRunning { Self.terminateProcess(process) }
            process.waitUntilExit()
        }
        var buffered = Data()
        var nextID = 1
        func captureStderr() -> String {
            stderrLock.lock()
            let text = String(decoding: stderrBuffer, as: UTF8.self)
            stderrLock.unlock()
            return text
        }
        func reply(_ expected: Int, allowRejected: Bool) throws -> Object {
            while true {
                if let newline = buffered.firstIndex(of: 10) {
                    let line = Data(buffered[..<newline])
                    buffered.removeSubrange(...newline)
                    if let frame = try? JSONSerialization.jsonObject(with: line) as? Object,
                       frame["id"] as? Int == expected {
                        if let rpcErr = frame["error"] {
                            if allowRejected && expected != 0 { return ["switchboxRejected": true] }
                            Self.recordDiagnostic("app-server RPC error: \(rpcErr)")
                            throw Failure.history
                        }
                        guard let result = frame["result"] as? Object else { throw Failure.history }
                        return result
                    }
                } else {
                    let chunk = output.fileHandleForReading.availableData
                    guard !chunk.isEmpty else {
                        let detail = captureStderr()
                        if !detail.isEmpty { Self.recordDiagnostic("app-server stderr: \(detail)") }
                        throw Failure.history
                    }
                    buffered.append(chunk)
                }
            }
        }
        try send(["id": 0, "method": "initialize", "params": [
            "clientInfo": ["name": "switchbox_mac_assistant", "version": "1.0"],
            "capabilities": ["experimentalApi": true]
        ]], to: input)
        _ = try reply(0, allowRejected: false)
        try send(["method": "initialized"], to: input)
        try work { method, params, allowRejected in
            let id = nextID
            nextID += 1
            try send(["id": id, "method": method, "params": params], to: input)
            return try reply(id, allowRejected: allowRejected)
        }
    }

    private func run(_ home: URL, _ arguments: [String], key: String? = nil,
                     requests: [(String, Object)] = [], allowRejected: Bool = false) throws -> [Object] {
        if !requests.isEmpty {
            var replies: [Object] = []
            try runSession(home, arguments, key: key) { call in
                replies = try requests.map { try call($0.0, $0.1, allowRejected) }
            }
            return replies
        }
        let process = Process()
        let input = Pipe(), output = Pipe(), errPipe = Pipe()
        process.executableURL = cli
        process.arguments = arguments
        process.environment = environment(home, key: key)
        process.currentDirectoryURL = home
        process.standardInput = input
        process.standardOutput = output
        process.standardError = errPipe
        try process.run()
        let timeout = DispatchWorkItem { Self.terminateProcess(process) }
        DispatchQueue.global().asyncAfter(deadline: .now() + 25, execute: timeout)
        defer { timeout.cancel() }
        try input.fileHandleForWriting.close()
        _ = output.fileHandleForReading.readDataToEndOfFile()
        let errData = errPipe.fileHandleForReading.readDataToEndOfFile()
        process.waitUntilExit()
        guard process.terminationStatus == 0 else {
            let errText = String(decoding: errData.prefix(4096), as: UTF8.self)
            Self.recordDiagnostic("codex exit \(process.terminationStatus): \(errText)")
            throw Failure.history
        }
        return []
    }

    private func send(_ frame: Object, to input: Pipe) throws {
        var data = try JSONSerialization.data(withJSONObject: frame)
        data.append(10)
        try input.fileHandleForWriting.write(contentsOf: data)
    }

    func request(_ home: URL, _ method: String, _ params: Object, key: String? = nil) throws -> Object {
        try run(home, ["-c", "features.plugins=false", "app-server"], key: key, requests: [(method, params)])[0]
    }

    private func list(_ home: URL, archived: Bool, key: String? = nil) throws -> [Object] {
        var rows: [Object] = []
        try runSession(home, ["-c", "features.plugins=false", "app-server"], key: key) { call in
            var cursor: String?
            var seenCursors = Set<String>()
            repeat {
                let page = try call("thread/list", [
                    "modelProviders": [] as [String], "archived": archived, "limit": 100, "cursor": cursor as Any? ?? NSNull()
                ], false)
                rows += page["data"] as? [Object] ?? []
                if let next = page["nextCursor"] as? String, !next.isEmpty, seenCursors.insert(next).inserted {
                    cursor = next
                } else {
                    cursor = nil
                }
            } while cursor != nil
        }
        return rows
    }

    public func chats() throws -> [Chat] {
        guard files.fileExists(atPath: personal.path) else { return [] }
        var names = indexedChatNames(in: personal)
        var previousNames: [UUID: IndexedName] = [:]
        if scope != siteScope {
            names.merge(indexedChatNames(in: shared), uniquingKeysWith: newestName)
            for home in [team, clean] where ownsMemberHome(home) {
                previousNames.merge(indexedChatNames(in: home), uniquingKeysWith: newestName)
            }
        }
        var seen = Set<UUID>()
        return try (list(personal, archived: false) + list(personal, archived: true))
            .compactMap { row -> (Object, Date?)? in
                let ts = Self.parseChatTimestamp(row["updatedAt"])
                return (row, ts)
            }
            .sorted { ($0.1 ?? .distantPast) > ($1.1 ?? .distantPast) }
            .compactMap { pair in
                let row = pair.0
                guard let raw = row["id"] as? String, let id = UUID(uuidString: raw),
                      let path = row["path"] as? String, path.hasPrefix("/"),
                      seen.insert(id).inserted else { return nil }
                let title = names[id]?.title ?? displayTitle(row["name"]) ?? previousNames[id]?.title ??
                    displayTitle(row["preview"]) ?? "未命名聊天"
                return Chat(id: id, title: title,
                            path: URL(fileURLWithPath: path), project: row["cwd"] as? String ?? "",
                            updatedAt: pair.1, provider: row["modelProvider"] as? String)
            }
    }

    private static func parseChatTimestamp(_ value: Any?) -> Date? {
        if let raw = value as? Int64 {
            return raw > 10_000_000_000 ? Date(timeIntervalSince1970: Double(raw) / 1000.0) : Date(timeIntervalSince1970: Double(raw))
        }
        if let raw = value as? NSNumber {
            let d = raw.doubleValue
            return d > 10_000_000_000 ? Date(timeIntervalSince1970: d / 1000.0) : Date(timeIntervalSince1970: d)
        }
        if let raw = value as? String {
            return parseDate(raw)
        }
        return nil
    }

    private struct IndexedName: Codable {
        let id: UUID
        let thread_name: String
        let updated_at: String
        var title: String { thread_name.trimmingCharacters(in: .whitespacesAndNewlines) }
    }

    private func newestName(_ old: IndexedName, _ new: IndexedName) -> IndexedName {
        if let oldDate = parseDate(old.updated_at), let newDate = parseDate(new.updated_at) {
            return oldDate > newDate ? old : new
        }
        return old.updated_at > new.updated_at ? old : new
    }

    private func displayTitle(_ value: Any?) -> String? {
        guard let title = (value as? String)?.trimmingCharacters(in: .whitespacesAndNewlines),
              !title.isEmpty, !(title.hasPrefix("rollout-") && UUID(uuidString: String(title.suffix(36))) != nil) else { return nil }
        return title
    }

    private func indexedChatNames(in home: URL) -> [UUID: IndexedName] {
        indexedChatNames(at: home.appendingPathComponent("session_index.jsonl"))
    }

    private func indexedChatNames(at index: URL) -> [UUID: IndexedName] {
        guard (try? index.resourceValues(forKeys: [.isRegularFileKey]))?.isRegularFile == true,
              let data = try? Data(contentsOf: index, options: .mappedIfSafe) else { return [:] }
        let decoder = JSONDecoder()
        var names: [UUID: IndexedName] = [:]
        for line in data.split(separator: 10) {
            guard let row = try? decoder.decode(IndexedName.self, from: Data(line)),
                  displayTitle(row.title) != nil else { continue }
            names[row.id] = names[row.id].map { newestName($0, row) } ?? row
        }
        return names
    }

    private func syncIndexedName(id: UUID, from sourceHome: URL, to destinationHome: URL) {
        guard let candidate = indexedChatNames(in: sourceHome)[id], displayTitle(candidate.title) != nil else { return }
        let destination = destinationHome.appendingPathComponent("session_index.jsonl")
        let existing = indexedChatNames(at: destination)[id]
        if let existing, newestName(existing, candidate).updated_at == existing.updated_at &&
            newestName(existing, candidate).title == existing.title {
            return
        }
        appendIndexedNames([candidate], to: destination)
    }

    private func appendIndexedNames(_ entries: [IndexedName], to destination: URL) {
        guard !entries.isEmpty else { return }
        let encoder = JSONEncoder()
        var payload = Data()
        for entry in entries {
            guard let encoded = try? encoder.encode(entry) else { continue }
            payload.append(encoded)
            payload.append(10)
        }
        guard !payload.isEmpty else { return }
        try? files.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
        if !files.fileExists(atPath: destination.path) {
            try? payload.write(to: destination, options: .atomic)
            return
        }
        guard let handle = try? FileHandle(forWritingTo: destination) else { return }
        defer { try? handle.close() }
        do {
            try handle.seekToEnd()
            try handle.write(contentsOf: payload)
        } catch {
            // Best-effort title sync must not fail chat migration.
        }
    }

    private func mergeIndexedNames(from source: URL, into target: URL) throws {
        let incoming = indexedChatNames(at: source)
        guard !incoming.isEmpty else { return }
        let existing = indexedChatNames(at: target)
        let toAppend = incoming.values.filter { row in
            guard let current = existing[row.id] else { return true }
            let winner = newestName(current, row)
            return winner.updated_at != current.updated_at || winner.title != current.title
        }
        appendIndexedNames(toAppend.sorted { $0.updated_at < $1.updated_at }, to: target)
    }

    public func legacyChats(in home: URL) throws -> [Chat] {
        guard legacyHomes.contains(home), hasNoSymlinkBelowPersonal(home) else { throw Failure.history }
        var seen = Set<UUID>()
        return try storedChats(in: home).filter { seen.insert($0.id).inserted }
    }

    public func memberChats() throws -> [MemberChat] {
        var rows: [MemberChat] = []
        for home in [team, clean] where ownsMemberHome(home) {
            rows += try storedChats(in: home).map { MemberChat(chat: $0, home: home) }
        }
        var seen = Set<UUID>()
        return rows.sorted { ($0.chat.updatedAt ?? .distantPast) > ($1.chat.updatedAt ?? .distantPast) }
            .filter { seen.insert($0.chat.id).inserted }
    }

    public func ownsMemberHome(_ home: URL) -> Bool {
        scope != siteScope && (home == team || home == clean) && hasNoSymlinkBelowPersonal(home)
    }

    public func copyChatToSharedHistory(id: UUID, from home: URL, confirmedLegacy: Bool = false) throws {
        if confirmedLegacy {
            try validateLegacyRecovery(from: home)
        } else {
            guard ownsMemberHome(home) else { throw Failure.history }
        }
        let source = try storedChats(in: home)
        guard let chat = source.first(where: { $0.id == id }) else { throw Failure.history }
        guard !storedChatIDs(in: personal).contains(id) else { throw Failure.officialConflict }
        var paths = Dictionary(source.map { ($0.id, $0.path) }, uniquingKeysWith: { first, _ in first })
        for extra in (try? storedChats(in: personal)) ?? [] where paths[extra.id] == nil {
            paths[extra.id] = extra.path
        }
        _ = try transfer(chat, source: rollout(chat.path), paths: paths, destinationHome: personal,
                         provider: "openai", preserveDestination: true, preserveArchive: true)
        syncIndexedName(id: id, from: home, to: personal)
    }

    // Verified member history joins the canonical store when switching providers.
    // Previously migrated UUIDs already belong to that store and are left intact.
    @discardableResult
    public func migrateVerifiedChatsToSharedHistory() throws -> Set<UUID> {
        var canonicalIDs = storedChatIDs(in: personal)
        var failed = Set<UUID>()
        var history: [MemberChat] = []
        var allPaths: [UUID: URL] = [:]
        for extra in (try? storedChats(in: personal)) ?? [] {
            allPaths[extra.id] = extra.path
        }
        for home in [team, clean] where ownsMemberHome(home) {
            let source = try storedChats(in: home)
            for item in source where allPaths[item.id] == nil {
                allPaths[item.id] = item.path
            }
            history += source.map { MemberChat(chat: $0, home: home) }
        }
        for row in history.sorted(by: { ($0.chat.updatedAt ?? .distantPast) > ($1.chat.updatedAt ?? .distantPast) }) {
            let chat = row.chat
            guard !canonicalIDs.contains(chat.id) else { continue }
            try Task.checkCancellation()
            do {
                _ = try transfer(chat, source: rollout(chat.path), paths: allPaths,
                                 destinationHome: personal, provider: "openai", preserveDestination: true, preserveArchive: true)
                syncIndexedName(id: chat.id, from: row.home, to: personal)
                canonicalIDs.insert(chat.id)
                failed.remove(chat.id)
            } catch is CancellationError {
                throw CancellationError()
            } catch {
                failed.insert(chat.id)
            }
        }
        return failed
    }

    public func prepareSharedHistory() throws {
        guard scope != siteScope, hasNoSymlinkBelowPersonal(shared) else { throw Failure.sharedDirectory }
        try files.createDirectory(at: shared, withIntermediateDirectories: true)
        for folder in ["sessions", "archived_sessions"] {
            let target = personal.appendingPathComponent(folder, isDirectory: true)
            let link = shared.appendingPathComponent(folder, isDirectory: true)
            let resolvedTarget: URL
            if (try? files.destinationOfSymbolicLink(atPath: target.path)) != nil {
                let candidate = target.resolvingSymlinksInPath()
                var isDir: ObjCBool = false
                guard files.fileExists(atPath: candidate.path, isDirectory: &isDir), isDir.boolValue else {
                    throw Failure.sharedDirectory
                }
                resolvedTarget = candidate
            } else {
                try files.createDirectory(at: target, withIntermediateDirectories: true)
                resolvedTarget = target.resolvingSymlinksInPath()
            }
            if (try? files.destinationOfSymbolicLink(atPath: link.path)) != nil {
                if link.resolvingSymlinksInPath().path != resolvedTarget.path {
                    try files.removeItem(at: link)
                    try files.createSymbolicLink(atPath: link.path, withDestinationPath: resolvedTarget.path)
                }
            } else if files.fileExists(atPath: link.path) {
                var isDir: ObjCBool = false
                if files.fileExists(atPath: link.path, isDirectory: &isDir), isDir.boolValue,
                   let items = try? files.contentsOfDirectory(atPath: link.path), items.isEmpty {
                    try files.removeItem(at: link)
                    try files.createSymbolicLink(atPath: link.path, withDestinationPath: resolvedTarget.path)
                } else {
                    throw Failure.sharedDirectory
                }
            } else {
                try files.createSymbolicLink(atPath: link.path, withDestinationPath: resolvedTarget.path)
            }
        }
        // Share session_index.jsonl so sidebar titles stay unified across official and team Codex.
        let targetIndex = personal.appendingPathComponent("session_index.jsonl")
        let linkIndex = shared.appendingPathComponent("session_index.jsonl")
        try files.createDirectory(at: personal, withIntermediateDirectories: true)
        if !files.fileExists(atPath: targetIndex.path) {
            files.createFile(atPath: targetIndex.path, contents: Data())
        }
        let resolvedIndex = targetIndex.resolvingSymlinksInPath()
        if (try? files.destinationOfSymbolicLink(atPath: linkIndex.path)) != nil {
            if linkIndex.resolvingSymlinksInPath().path != resolvedIndex.path {
                try files.removeItem(at: linkIndex)
                try files.createSymbolicLink(atPath: linkIndex.path, withDestinationPath: resolvedIndex.path)
            }
        } else if files.fileExists(atPath: linkIndex.path) {
            try mergeIndexedNames(from: linkIndex, into: resolvedIndex)
            try files.removeItem(at: linkIndex)
            try files.createSymbolicLink(atPath: linkIndex.path, withDestinationPath: resolvedIndex.path)
        } else {
            try files.createSymbolicLink(atPath: linkIndex.path, withDestinationPath: resolvedIndex.path)
        }
        // Best-effort sharing of personal Codex ecosystem (skills, rules, AGENTS instructions).
        linkOptionalSharedDirectory(relativePath: "skills", createPersonalIfMissing: true)
        linkOptionalSharedDirectory(relativePath: "rules", createPersonalIfMissing: true)
        linkOptionalSharedDirectory(relativePath: "vendor_imports/skills", createPersonalIfMissing: false)
        linkOptionalSharedFile(relativePath: "AGENTS.md")
        linkOptionalSharedFile(relativePath: "AGENTS.override.md")
    }

    private func linkOptionalSharedDirectory(relativePath: String, createPersonalIfMissing: Bool) {
        let target = personal.appendingPathComponent(relativePath, isDirectory: true)
        let link = shared.appendingPathComponent(relativePath, isDirectory: true)
        let targetIsSymlink = (try? files.destinationOfSymbolicLink(atPath: target.path)) != nil
        var isTargetDir: ObjCBool = false
        let targetExists = files.fileExists(atPath: target.path, isDirectory: &isTargetDir)
        if !targetExists && !targetIsSymlink {
            if createPersonalIfMissing {
                do {
                    try files.createDirectory(at: target, withIntermediateDirectories: true)
                    isTargetDir = true
                } catch {
                    Self.recordDiagnostic("optional shared dir create failed (\(relativePath)): \(error.localizedDescription)")
                    return
                }
            } else {
                if (try? files.destinationOfSymbolicLink(atPath: link.path)) != nil {
                    try? files.removeItem(at: link)
                }
                return
            }
        }
        let resolvedTarget = target.resolvingSymlinksInPath()
        var resolvedIsDir: ObjCBool = false
        guard files.fileExists(atPath: resolvedTarget.path, isDirectory: &resolvedIsDir), resolvedIsDir.boolValue else {
            if (try? files.destinationOfSymbolicLink(atPath: link.path)) != nil {
                try? files.removeItem(at: link)
            }
            Self.recordDiagnostic("optional shared dir unavailable (\(relativePath))")
            return
        }
        do {
            try files.createDirectory(at: link.deletingLastPathComponent(), withIntermediateDirectories: true)
            if (try? files.destinationOfSymbolicLink(atPath: link.path)) != nil {
                if link.resolvingSymlinksInPath().path != resolvedTarget.path {
                    try files.removeItem(at: link)
                    try files.createSymbolicLink(atPath: link.path, withDestinationPath: resolvedTarget.path)
                }
            } else if files.fileExists(atPath: link.path) {
                var isLinkDir: ObjCBool = false
                if files.fileExists(atPath: link.path, isDirectory: &isLinkDir), isLinkDir.boolValue,
                   let items = try? files.contentsOfDirectory(atPath: link.path), items.isEmpty {
                    try files.removeItem(at: link)
                    try files.createSymbolicLink(atPath: link.path, withDestinationPath: resolvedTarget.path)
                } else {
                    Self.recordDiagnostic("optional shared dir skipped due to existing content (\(relativePath))")
                }
            } else {
                try files.createSymbolicLink(atPath: link.path, withDestinationPath: resolvedTarget.path)
            }
        } catch {
            Self.recordDiagnostic("optional shared dir link failed (\(relativePath)): \(error.localizedDescription)")
        }
    }

    private func linkOptionalSharedFile(relativePath: String) {
        let target = personal.appendingPathComponent(relativePath)
        let link = shared.appendingPathComponent(relativePath)
        let resolvedTarget = target.resolvingSymlinksInPath()
        var isDir: ObjCBool = false
        guard files.fileExists(atPath: resolvedTarget.path, isDirectory: &isDir), !isDir.boolValue else {
            if (try? files.destinationOfSymbolicLink(atPath: link.path)) != nil {
                try? files.removeItem(at: link)
            }
            return
        }
        do {
            try files.createDirectory(at: link.deletingLastPathComponent(), withIntermediateDirectories: true)
            if (try? files.destinationOfSymbolicLink(atPath: link.path)) != nil {
                if link.resolvingSymlinksInPath().path != resolvedTarget.path {
                    try files.removeItem(at: link)
                    try files.createSymbolicLink(atPath: link.path, withDestinationPath: resolvedTarget.path)
                }
            } else if files.fileExists(atPath: link.path) {
                Self.recordDiagnostic("optional shared file skipped due to existing file (\(relativePath))")
            } else {
                try files.createSymbolicLink(atPath: link.path, withDestinationPath: resolvedTarget.path)
            }
        } catch {
            Self.recordDiagnostic("optional shared file link failed (\(relativePath)): \(error.localizedDescription)")
        }
    }

    public func validateLegacyRecovery(from home: URL) throws {
        guard scope != siteScope, legacyHomes.contains(home),
              hasNoSymlinkBelowPersonal(home), hasNoSymlinkBelowPersonal(team) else { throw Failure.history }
    }

    private func hasNoSymlinkBelowPersonal(_ url: URL) -> Bool {
        let root = personal.standardizedFileURL.pathComponents
        let parts = url.standardizedFileURL.pathComponents
        guard parts.starts(with: root) else { return false }
        var current = personal
        for part in parts.dropFirst(root.count) {
            current.appendPathComponent(part)
            if (try? files.destinationOfSymbolicLink(atPath: current.path)) != nil { return false }
        }
        return true
    }

    static func rolloutUUIDFromFilename(_ filename: String) -> UUID? {
        var stem = filename
        if stem.hasSuffix(".jsonl.zst") {
            stem.removeLast(10)
        } else if stem.hasSuffix(".jsonl") {
            stem.removeLast(6)
        } else {
            return nil
        }
        guard stem.hasPrefix("rollout-") else { return nil }
        let body = stem.dropFirst("rollout-".count)
        if body.count >= 73, body[body.index(body.endIndex, offsetBy: -37)] == "_",
           UUID(uuidString: String(body.suffix(36))) != nil {
            let threadPart = body.dropLast(37)
            if threadPart.count >= 36, let id = UUID(uuidString: String(threadPart.suffix(36))) {
                return id
            }
        }
        guard body.count >= 36 else { return nil }
        return UUID(uuidString: String(body.suffix(36)))
    }

    public func storedChatIDs(in home: URL) -> Set<UUID> {
        var ids = Set<UUID>()
        for folder in ["sessions", "archived_sessions"] {
            let directory = home.appendingPathComponent(folder, isDirectory: true)
            guard let entries = files.enumerator(atPath: directory.path) else { continue }
            for case let relative as String in entries {
                let path = directory.appendingPathComponent(relative)
                let name = path.lastPathComponent
                guard name.hasPrefix("rollout-"),
                      name.hasSuffix(".jsonl") || name.hasSuffix(".jsonl.zst") else { continue }
                if let fromName = Self.rolloutUUIDFromFilename(name) {
                    ids.insert(fromName)
                    continue
                }
                if name.hasSuffix(".jsonl"),
                   let handle = try? FileHandle(forReadingFrom: path) {
                    defer { try? handle.close() }
                    if let head = try? handle.read(upToCount: 256 * 1024),
                       let first = head.split(separator: 10).first,
                       let metadata = try? JSONSerialization.jsonObject(with: Data(first)) as? Object,
                       metadata["type"] as? String == "session_meta",
                       let payload = metadata["payload"] as? Object,
                       let raw = (payload["id"] ?? payload["session_id"]) as? String,
                       let id = UUID(uuidString: raw) {
                        ids.insert(id)
                    }
                }
            }
        }
        return ids
    }

    // Read rollouts directly so listing old chats cannot update an old Codex database.
    private func storedChats(in home: URL) throws -> [Chat] {
        let names = indexedChatNames(in: home)
        let fields: Set<URLResourceKey> = [.isRegularFileKey, .contentModificationDateKey]
        var chats: [Chat] = []
        for folder in ["sessions", "archived_sessions"] {
            let directory = home.appendingPathComponent(folder, isDirectory: true)
            guard hasNoSymlinkBelowPersonal(directory),
                  let entries = files.enumerator(atPath: directory.path) else { continue }
            for case let relative as String in entries {
                try Task.checkCancellation()
                let path = directory.appendingPathComponent(relative)
                guard path.pathExtension == "jsonl", path.lastPathComponent.hasPrefix("rollout-"),
                      hasNoSymlinkBelowPersonal(path),
                      let info = try? path.resourceValues(forKeys: fields), info.isRegularFile == true,
                      let handle = try? FileHandle(forReadingFrom: path) else { continue }
                defer { try? handle.close() }
                guard let head = try? handle.read(upToCount: 1024 * 1024) else { continue }
                let rows = head.split(separator: 10)
                guard let first = rows.first, let metadata = try? JSONSerialization.jsonObject(with: Data(first)) as? Object,
                      metadata["type"] as? String == "session_meta", let payload = metadata["payload"] as? Object,
                      let raw = (payload["id"] ?? payload["session_id"]) as? String,
                      let id = UUID(uuidString: raw) else { continue }
                var title = Self.extractPreviewTitle(from: Array(rows.dropFirst()))
                if title == nil {
                    for _ in 0..<3 {
                        guard let chunk = try? handle.read(upToCount: 1024 * 1024), !chunk.isEmpty else { break }
                        title = Self.extractPreviewTitle(from: chunk.split(separator: 10))
                        if title != nil { break }
                    }
                }
                chats.append(Chat(id: id, title: names[id]?.title ?? displayTitle(payload["thread_name"]) ?? displayTitle(title) ?? "未命名聊天",
                                  path: path, project: payload["cwd"] as? String ?? "",
                                  updatedAt: info.contentModificationDate, provider: payload["model_provider"] as? String))
            }
        }
        return chats.sorted { ($0.updatedAt ?? .distantPast) > ($1.updatedAt ?? .distantPast) }
    }

    private static func extractPreviewTitle(from rows: [Data.SubSequence]) -> String? {
        rows.lazy.compactMap { line -> String? in
            guard let row = try? JSONSerialization.jsonObject(with: Data(line)) as? Object,
                  let event = row["payload"] as? Object,
                  event["type"] as? String == "user_message",
                  let message = event["message"] as? String else { return nil }
            return String(message.prefix(100))
        }.first
    }

    public static func buildDiagnosticReport(
        appVersion: String,
        origin: String,
        steps: [(String, String)],
        failedStep: String?,
        errorMessage: String?,
        logs: [String]
    ) -> String {
        let osVersion = ProcessInfo.processInfo.operatingSystemVersionString
        var lines: [String] = [
            "=== Switchbox macOS Codex 切换诊断报告 ===",
            "助手版本: \(appVersion)",
            "系统版本: \(osVersion)",
            "服务地址: \(origin.isEmpty ? "未配置" : origin)",
            "生成时间: \(ISO8601DateFormatter().string(from: Date()))",
            ""
        ]
        if let failedStep {
            lines.append("失败环节: \(failedStep)")
        }
        if let errorMessage, !errorMessage.isEmpty {
            lines.append("错误摘要: \(errorMessage)")
        }
        if !steps.isEmpty {
            lines.append("")
            lines.append("[执行步骤]")
            for (idx, step) in steps.enumerated() {
                lines.append("\(idx + 1). \(step.0): \(step.1)")
            }
        }
        lines.append("")
        lines.append("[建议排查方向]")
        if let failedStep, failedStep.contains("退出") {
            lines.append("- 请在 Codex Desktop 中按 Command + Q 完全退出后再点击重试。")
        } else if let failedStep, failedStep.contains("密钥") || failedStep.contains("模型") {
            lines.append("- 请在网页「API 密钥」核对是否存在启用中的 GPT 分组密钥，或确认网络连接正常。")
        } else {
            lines.append("- 请确认已安装官方 Codex Desktop（/Applications/Codex.app）并允许应用运行。")
            lines.append("- 如仍失败，可在 /mac 页面查看手动配置 config.toml 步骤。")
        }
        if !logs.isEmpty {
            lines.append("")
            lines.append("[进程日志]")
            lines.append(contentsOf: logs.suffix(40))
        }
        return lines.joined(separator: "\n")
    }

    private static func writeAtomically(_ data: Data, to url: URL, mode: Int) throws {
        let parent = url.deletingLastPathComponent()
        let staged = parent.appendingPathComponent(".\(url.lastPathComponent).tmp.\(UUID().uuidString)")
        let fd = Darwin.open(staged.path, O_WRONLY | O_CREAT | O_EXCL | O_NOFOLLOW, mode_t(mode))
        guard fd >= 0 else {
            throw NSError(domain: NSPOSIXErrorDomain, code: Int(errno))
        }
        var closed = false
        defer {
            if !closed { _ = Darwin.close(fd) }
            try? FileManager.default.removeItem(at: staged)
        }
        guard Darwin.fchmod(fd, mode_t(mode)) == 0 else {
            throw NSError(domain: NSPOSIXErrorDomain, code: Int(errno))
        }
        try data.withUnsafeBytes { raw in
            guard let base = raw.baseAddress else { return }
            var offset = 0
            while offset < raw.count {
                let written = Darwin.write(fd, base.advanced(by: offset), raw.count - offset)
                if written < 0 {
                    if errno == EINTR { continue }
                    throw NSError(domain: NSPOSIXErrorDomain, code: Int(errno))
                }
                offset += written
            }
        }
        closed = true
        guard Darwin.close(fd) == 0 else {
            throw NSError(domain: NSPOSIXErrorDomain, code: Int(errno))
        }
        guard Darwin.rename(staged.path, url.path) == 0 else {
            throw NSError(domain: NSPOSIXErrorDomain, code: Int(errno))
        }
    }

    public struct PreparedConfiguration {
        let home: URL
        let catalog: Data
        let config: Data
        let auth: Data?
        public let effectiveOrigin: String

        public init(home: URL, catalog: Data, config: Data, auth: Data? = nil, effectiveOrigin: String = "") {
            self.home = home
            self.catalog = catalog
            self.config = config
            self.auth = auth
            self.effectiveOrigin = effectiveOrigin
        }

        public func install() throws -> ConfigurationBackup {
            try Task.checkCancellation()
            let files = FileManager.default
            try files.createDirectory(at: home, withIntermediateDirectories: true)
            var targets: [(URL, Data, Int)] = [
                (home.appendingPathComponent("switchbox-models.json"), catalog, 0o644)
            ]
            if let auth {
                targets.append((home.appendingPathComponent("auth.json"), auth, 0o600))
            }
            targets.append((home.appendingPathComponent("config.toml"), config, 0o600))
            let entries = try targets.map { url, contents, mode in
                let previous: Data? = files.fileExists(atPath: url.path) ? try Data(contentsOf: url) : nil
                return ConfigurationBackup.Entry(url: url, installed: contents, previous: previous, mode: mode)
            }
            var written: [ConfigurationBackup.Entry] = []
            do {
                for entry in entries {
                    try CodexHistory.writeAtomically(entry.installed, to: entry.url, mode: entry.mode)
                    written.append(entry)
                }
            } catch {
                try ConfigurationBackup(entries: written).restore()
                throw error
            }
            return ConfigurationBackup(entries: written)
        }
    }

    public struct ConfigurationBackup {
        struct Entry {
            let url: URL
            let installed: Data
            let previous: Data?
            let mode: Int
        }
        let entries: [Entry]

        public func restore() throws {
            var failed = false
            for entry in entries.reversed() {
                do {
                    // Preserve changes written by another process after the install.
                    guard try Data(contentsOf: entry.url) == entry.installed else {
                        failed = true
                        continue
                    }
                    if let previous = entry.previous {
                        try CodexHistory.writeAtomically(previous, to: entry.url, mode: entry.mode)
                    } else {
                        try FileManager.default.removeItem(at: entry.url)
                    }
                } catch {
                    failed = true
                }
            }
            if failed { throw Failure.configurationRecovery }
        }
    }

    public func prepareConfiguration(home: URL, origin: String, key: String) async throws -> PreparedConfiguration {
        guard Endpoint.validKey(key) else { throw APIError.invalidKey }
        let origin = try Endpoint.normalize(origin)
        let cliURL = self.cli
        let versionText: String = try await Task.detached(priority: .userInitiated) {
            let process = Process()
            let output = Pipe()
            process.executableURL = cliURL
            process.arguments = ["--version"]
            process.standardOutput = output
            process.standardError = FileHandle.nullDevice
            do { try process.run() }
            catch { throw CodexIdentity.DesktopFailure.version }
            let timeout = DispatchWorkItem { if process.isRunning { process.terminate() } }
            DispatchQueue.global().asyncAfter(deadline: .now() + 10, execute: timeout)
            defer { timeout.cancel() }
            let data = output.fileHandleForReading.readDataToEndOfFile()
            process.waitUntilExit()
            guard process.terminationStatus == 0 else { throw CodexIdentity.DesktopFailure.version }
            return String(decoding: data, as: UTF8.self)
        }.value
        try Task.checkCancellation()
        guard let version = Self.catalogClientVersion(versionText) else {
            throw CodexIdentity.DesktopFailure.version
        }
        let session = URLSession(configuration: .ephemeral, delegate: NoRedirectDelegate(), delegateQueue: nil)
        defer { session.finishTasksAndInvalidate() }

        let backup = CpaRoutes.alternate(for: origin)
        var candidates: [String]
        if let backup {
            let preferred = CpaRoutes.preferredOrigin(for: origin)
            candidates = preferred == backup ? [backup, origin] : [origin, backup]
        } else {
            candidates = [origin, origin]
        }

        var selectedOrigin = origin
        var catalogData = Data()
        var statusCode = 0
        var lastError: Error?
        var fetched = false
        for (idx, candidate) in candidates.enumerated() {
            if backup != nil {
                let probe = await CpaRoutes.probe(origin: candidate, session: session)
                if !probe.ok {
                    if probe.detail == "证书校验失败" {
                        throw Failure.catalog
                    }
                    continue
                }
            }
            var components = URLComponents(string: candidate + "/v1/models")
            components?.queryItems = [URLQueryItem(name: "client_version", value: version)]
            guard let url = components?.url else { continue }
            var query = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 15)
            query.setValue("no-cache, no-store", forHTTPHeaderField: "Cache-Control")
            query.setValue("Bearer " + key, forHTTPHeaderField: "Authorization")
            do {
                let (data, response) = try await session.data(for: query)
                let code = (response as? HTTPURLResponse)?.statusCode ?? 0
                if code == 200 {
                    catalogData = data
                    statusCode = code
                    selectedOrigin = candidate
                    fetched = true
                    if backup != nil {
                        CpaRoutes.remember(primary: origin, usedAlternate: candidate == backup)
                    }
                    break
                }
                statusCode = code
                catalogData = data
                if idx == 0 && CpaRoutes.isTransientHTTPStatus(code) { continue }
                break
            } catch {
                lastError = error
                if CpaRoutes.isCertificateOrSecurityError(error) { throw error }
                if idx == 0 && CpaRoutes.isTransientNetworkError(error) { continue }
                throw error
            }
        }
        if !fetched {
            if statusCode != 0 {
                throw Self.classifyCatalogFailure(status: statusCode, body: catalogData)
            }
            if let lastError { throw lastError }
            throw Failure.catalog
        }
        let (defaultModel, usableCatalog) = try Self.normalizeCatalog(
            data: catalogData,
            officialCacheURLs: [
                home.appendingPathComponent("models_cache.json"),
                personal.appendingPathComponent("models_cache.json")
            ]
        )
        try Task.checkCancellation()
        let personalConfig: String?
        if home == shared {
            let personalConfigURL = personal.appendingPathComponent("config.toml")
            if let values = try? personalConfigURL.resourceValues(forKeys: [.isRegularFileKey, .fileSizeKey]),
               values.isRegularFile == true, (values.fileSize ?? 0) <= 256 * 1024,
               let data = try? Data(contentsOf: personalConfigURL),
               let text = String(data: data, encoding: .utf8) {
                personalConfig = text
            } else {
                personalConfig = nil
            }
        } else {
            personalConfig = nil
        }
        let chosenModel = Self.resolveActiveModel(defaultModel: defaultModel, catalogData: usableCatalog, personalConfig: personalConfig)
        let config = try Self.renderConfig(home: home, origin: selectedOrigin, defaultModel: chosenModel,
                                           sharedHistory: home == shared, personalConfig: personalConfig)
        let auth = home == shared ? try Self.renderAuth(key: key) : nil
        return PreparedConfiguration(home: home, catalog: usableCatalog, config: config, auth: auth, effectiveOrigin: selectedOrigin)
    }

    static func resolveActiveModel(defaultModel: String, catalogData: Data, personalConfig: String?) -> String {
        guard let personalConfig,
              let active = extractActiveRootModel(from: personalConfig),
              let obj = try? JSONSerialization.jsonObject(with: catalogData) as? Object,
              let models = obj["models"] as? [Object] else {
            return defaultModel
        }
        let slugs = Set(models.compactMap { $0["slug"] as? String })
        return slugs.contains(active) ? active : defaultModel
    }

    static func extractActiveRootModel(from personalConfig: String) -> String? {
        for rawLine in personalConfig.split(whereSeparator: \.isNewline) {
            let trimmed = rawLine.trimmingCharacters(in: .whitespaces)
            if trimmed.hasPrefix("[") { break }
            if trimmed.hasPrefix("#") || trimmed.isEmpty { continue }
            guard let eq = trimmed.firstIndex(of: "=") else { continue }
            let key = trimmed[..<eq].trimmingCharacters(in: .whitespaces)
            guard key == "model" else { continue }
            var val = trimmed[trimmed.index(after: eq)...].trimmingCharacters(in: .whitespaces)
            if let hash = val.firstIndex(of: "#") {
                val = val[..<hash].trimmingCharacters(in: .whitespaces)
            }
            if val.count >= 2, (val.hasPrefix("\"") && val.hasSuffix("\"")) || (val.hasPrefix("'") && val.hasSuffix("'")) {
                let inner = String(val.dropFirst().dropLast())
                if !inner.isEmpty && inner.range(of: #"^[A-Za-z0-9._:/-]{1,128}$"#, options: .regularExpression) != nil {
                    return inner
                }
            }
            return nil
        }
        return nil
    }

    private static func isCodexOpenAISlug(_ id: String) -> Bool {
        let lower = id.lowercased()
        if lower.hasPrefix("codex-auto-") || lower.hasPrefix("gpt-oss") { return false }
        let blocked = ["-image", "image-edit", "-audio", "-realtime", "-tts", "-transcribe",
                       "-search", "whisper", "embedding", "moderation", "dall-e", "sora",
                       "-instruct", "-deep-research", "-chat-"]
        if blocked.contains(where: { lower.contains($0) }) || lower.hasSuffix("-chat") {
            return false
        }
        return lower.range(
            of: #"^(gpt-[5-9](\.[0-9]+)?($|-)|gpt-4(\.[0-9]+|o)($|-)|o[134]($|-)|codex-mini($|-))"#,
            options: .regularExpression
        ) != nil
    }

    private static func isCodexOpenAIModel(_ item: Object, id: String, officialIndex: [String: Object]) -> Bool {
        if let owner = (item["owned_by"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines),
           !owner.isEmpty, owner.lowercased() != "openai" {
            return false
        }
        if let rawType = (item["type"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines),
           !rawType.isEmpty {
            let t = rawType.lowercased()
            if t != "openai" && t != "codex" && !t.hasPrefix("codex-") { return false }
        }
        if officialIndex[id.lowercased()] != nil { return true }
        return isCodexOpenAISlug(id)
    }

    private static func parseOpenAIVersion(_ id: String) -> (major: Int, minor: Int, tier: Int) {
        let lower = id.lowercased()
        if lower.hasPrefix("gpt-") {
            let rest = String(lower.dropFirst(4))
            let dashParts = rest.split(separator: "-", maxSplits: 1, omittingEmptySubsequences: false)
            let verParts = dashParts[0].split(separator: ".")
            if let major = Int(verParts[0]) {
                let minor = verParts.count > 1 ? (Int(verParts[1]) ?? 0) : 0
                let suffix = dashParts.count > 1 ? String(dashParts[1]) : ""
                let tier: Int
                if suffix.isEmpty || suffix == "astra" || suffix == "codex" || suffix == "pro" { tier = 0 }
                else if suffix == "sol" || suffix == "terra" || suffix == "max" || suffix.contains("codex-max") { tier = 1 }
                else if suffix == "luna" || suffix.contains("mini") || suffix.contains("spark") || suffix.contains("nano") { tier = 2 }
                else { tier = 3 }
                return (major, minor, tier)
            }
        }
        if lower.hasPrefix("o4") { return (0, 4, lower.contains("mini") ? 2 : 0) }
        if lower.hasPrefix("o3") { return (0, 3, lower.contains("mini") ? 2 : 0) }
        if lower.hasPrefix("o1") { return (0, 1, lower.contains("mini") ? 2 : 0) }
        if lower.hasPrefix("codex") { return (0, 0, 2) }
        return (0, 0, 3)
    }

    private static func formatOpenAIDisplayName(_ slug: String) -> String {
        guard slug.lowercased().hasPrefix("gpt-") else { return slug }
        return slug.split(separator: "-", omittingEmptySubsequences: false).enumerated().map { idx, part in
            let s = String(part)
            if idx == 0 && s.lowercased() == "gpt" { return "GPT" }
            guard let first = s.first, first >= "a", first <= "z" else { return s }
            return first.uppercased() + s.dropFirst()
        }.joined(separator: "-")
    }

    private static func loadOfficialCatalogIndex(urls: [URL]) -> [String: Object] {
        for url in urls {
            guard let values = try? url.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey, .fileSizeKey]),
                  values.isRegularFile == true, values.isSymbolicLink != true,
                  let size = values.fileSize, size <= 16 * 1024 * 1024,
                  let data = try? Data(contentsOf: url),
                  let doc = try? JSONSerialization.jsonObject(with: data) as? Object,
                  let list = doc["models"] as? [Object] else { continue }
            var index: [String: Object] = [:]
            for entry in list {
                guard let raw = entry["slug"] as? String else { continue }
                let slug = raw.trimmingCharacters(in: .whitespacesAndNewlines)
                guard slug.range(of: #"^[A-Za-z0-9._:/-]{1,128}$"#, options: .regularExpression) != nil else { continue }
                let key = slug.lowercased()
                if index[key] == nil { index[key] = entry }
            }
            if !index.isEmpty { return index }
        }
        return [:]
    }

    public static func normalizeCatalog(data: Data, officialCacheURLs: [URL] = []) throws -> (defaultModel: String, catalog: Data) {
        guard let manifest = try JSONSerialization.jsonObject(with: data) as? Object else { throw Failure.catalog }
        if let models = manifest["models"] as? [Object] {
            let available = models.filter { item in
                guard item["visibility"] == nil || item["visibility"] as? String == "list",
                      item["supported_in_api"] as? Bool != false,
                      let slug = item["slug"] as? String else { return false }
                return slug.range(of: #"^[A-Za-z0-9._:/-]{1,128}$"#, options: .regularExpression) != nil
            }
            guard let defaultModel = available.first?["slug"] as? String else { throw Failure.noUsableModels }
            var usableManifest = manifest
            usableManifest["models"] = available
            let usableCatalog = try JSONSerialization.data(withJSONObject: usableManifest)
            return (defaultModel, usableCatalog)
        }
        guard let list = manifest["data"] as? [Object] else { throw Failure.catalog }
        let officialIndex = loadOfficialCatalogIndex(urls: officialCacheURLs)
        var maxOfficial = (major: 0, minor: 0)
        for officialSlug in officialIndex.keys {
            let v = parseOpenAIVersion(officialSlug)
            if v.major > maxOfficial.major || (v.major == maxOfficial.major && v.minor > maxOfficial.minor) {
                maxOfficial = (v.major, v.minor)
            }
        }
        var seen = Set<String>()
        var items: [(id: String, raw: Object)] = []
        for item in list {
            guard let raw = item["id"] as? String else { continue }
            let id = raw.trimmingCharacters(in: .whitespacesAndNewlines)
            guard id.range(of: #"^[A-Za-z0-9._:/-]{1,128}$"#, options: .regularExpression) != nil else { continue }
            guard seen.insert(id.lowercased()).inserted else { continue }
            guard isCodexOpenAIModel(item, id: id, officialIndex: officialIndex) else { continue }
            items.append((id, item))
        }
        guard !items.isEmpty else { throw Failure.noUsableModels }

        struct Entry {
            var descriptor: Object
            let slug: String
            let isListed: Bool
            let groupRank: Int
            let officialPriority: Int
            let major: Int
            let minor: Int
            let tier: Int
            let index: Int
        }

        var entries: [Entry] = items.enumerated().map { idx, pair in
            let slug = pair.id
            let v = parseOpenAIVersion(slug)
            if var official = officialIndex[slug.lowercased()] {
                official["slug"] = slug
                official["supported_in_api"] = true
                let vis = (official["visibility"] as? String) ?? "list"
                let listed = vis.lowercased() == "list"
                let prio = (official["priority"] as? NSNumber)?.intValue ?? 10000
                return Entry(descriptor: official, slug: slug, isListed: listed, groupRank: 1,
                             officialPriority: prio, major: v.major, minor: v.minor, tier: v.tier, index: idx)
            }
            let displayName: String = {
                if let d = (pair.raw["display_name"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines), !d.isEmpty { return d }
                return formatOpenAIDisplayName(slug)
            }()
            let description: String = {
                if let d = (pair.raw["description"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines), !d.isEmpty { return d }
                return "OpenAI Codex model."
            }()
            let contextWindow: Int = {
                if let n = (pair.raw["context_length"] as? NSNumber)?.intValue, n > 0 { return n }
                return 272000
            }()
            let descriptor: Object = [
                "slug": slug,
                "display_name": displayName,
                "description": description,
                "default_reasoning_level": "medium",
                "supported_reasoning_levels": v.major >= 6 ? [
                    ["effort": "low", "description": "Fast responses with lighter reasoning"],
                    ["effort": "medium", "description": "Balances speed and reasoning depth for everyday tasks"],
                    ["effort": "high", "description": "Greater reasoning depth for complex problems"],
                    ["effort": "xhigh", "description": "Extra high reasoning depth for complex problems"],
                    ["effort": "max", "description": "Maximum reasoning depth for demanding problems"],
                    ["effort": "ultra", "description": "Ultra reasoning depth for extended analysis"],
                    ["effort": "persistent", "description": "Persistent multi-step reasoning for long tasks"]
                ] : [
                    ["effort": "low", "description": "Fast responses with lighter reasoning"],
                    ["effort": "medium", "description": "Balances speed and reasoning depth for everyday tasks"],
                    ["effort": "high", "description": "Greater reasoning depth for complex problems"],
                    ["effort": "xhigh", "description": "Extra high reasoning depth for complex problems"]
                ],
                "shell_type": "shell_command",
                "visibility": "list",
                "supported_in_api": true,
                "priority": idx + 1,
                "base_instructions": "",
                "model_messages": [
                    "instructions_template": "",
                    "instructions_variables": [String: Any]()
                ],
                "supports_reasoning_summaries": true,
                "support_verbosity": true,
                "truncation_policy": ["mode": "bytes", "limit": 10000],
                "supports_parallel_tool_calls": true,
                "experimental_supported_tools": [String](),
                "context_window": contextWindow,
                "effective_context_window_percent": 95,
                "input_modalities": ["text", "image"]
            ]
            let newerThanOfficial = !officialIndex.isEmpty && (v.major > maxOfficial.major || (v.major == maxOfficial.major && v.minor > maxOfficial.minor))
            return Entry(descriptor: descriptor, slug: slug, isListed: true, groupRank: newerThanOfficial ? 0 : 2,
                         officialPriority: 10000, major: v.major, minor: v.minor, tier: v.tier, index: idx)
        }

        entries.sort { a, b in
            if a.groupRank != b.groupRank { return a.groupRank < b.groupRank }
            if a.officialPriority != b.officialPriority { return a.officialPriority < b.officialPriority }
            if a.major != b.major { return a.major > b.major }
            if a.minor != b.minor { return a.minor > b.minor }
            if a.tier != b.tier { return a.tier < b.tier }
            return a.index < b.index
        }

        var chosen: String?
        for i in entries.indices {
            entries[i].descriptor["priority"] = i + 1
            if chosen == nil && entries[i].isListed { chosen = entries[i].slug }
        }
        if chosen == nil {
            for i in entries.indices where !entries[i].slug.lowercased().hasPrefix("codex-auto-") {
                entries[i].descriptor["visibility"] = "list"
                chosen = entries[i].slug
                break
            }
        }
        guard let defaultModel = chosen else { throw Failure.noUsableModels }
        let synthesized = entries.map(\.descriptor)
        let usableCatalog = try JSONSerialization.data(withJSONObject: ["models": synthesized])
        return (defaultModel, usableCatalog)
    }

    static func catalogClientVersion(_ output: String) -> String? {
        let parts = output.split(whereSeparator: \.isWhitespace)
        guard parts.count == 2, parts[0] == "codex-cli",
              parts[1].range(of: #"^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z]+(?:\.[0-9A-Za-z]+)*)?$"#,
                             options: .regularExpression) != nil else { return nil }
        return String(parts[1])
    }

    // Match Cockpit Tools' API-key auth.json format so Codex Desktop authenticates directly
    // from CODEX_HOME/auth.json without showing the "Sign in with an API key" gate.
    public static func renderAuth(key: String) throws -> Data {
        let payload: [String: String] = [
            "auth_mode": "apikey",
            "OPENAI_API_KEY": key
        ]
        var data = try JSONSerialization.data(withJSONObject: payload, options: [.prettyPrinted, .sortedKeys])
        data.append(0x0A)
        return data
    }

    static func extractPreservedPersonalConfig(_ raw: String) -> (rootLines: [String], tableLines: [String])? {
        let managedRootKeys: Set<String> = [
            "model_provider", "model", "model_catalog_json", "model_catalog_url",
            "openai_base_url", "chatgpt_base_url", "forced_login_method",
            "cli_auth_credentials_store", "profile", "model_providers", "shell_environment_policy"
        ]
        func isManagedTablePath(_ path: [String]) -> Bool {
            guard let first = path.first else { return false }
            if first == "shell_environment_policy" { return true }
            if first == "model_providers", path.count >= 2,
               path[1] == "openai" || path[1] == "switchbox-team" {
                return true
            }
            return false
        }
        func parseSegments(_ text: Substring) -> [String]? {
            var segments: [String] = []
            var i = text.startIndex
            while i < text.endIndex {
                while i < text.endIndex && (text[i] == " " || text[i] == "\t") {
                    i = text.index(after: i)
                }
                guard i < text.endIndex else { break }
                let ch = text[i]
                if ch == "\"" || ch == "'" {
                    let quote = ch
                    i = text.index(after: i)
                    var seg = ""
                    var closed = false
                    while i < text.endIndex {
                        let c = text[i]
                        if quote == "\"" && c == "\\" {
                            let next = text.index(after: i)
                            guard next < text.endIndex else { return nil }
                            seg.append(text[next])
                            i = text.index(after: next)
                            continue
                        }
                        if c == quote {
                            closed = true
                            i = text.index(after: i)
                            break
                        }
                        seg.append(c)
                        i = text.index(after: i)
                    }
                    guard closed else { return nil }
                    segments.append(seg)
                } else {
                    let start = i
                    while i < text.endIndex && (text[i].isLetter || text[i].isNumber || text[i] == "_" || text[i] == "-") {
                        i = text.index(after: i)
                    }
                    guard i > start else { return nil }
                    segments.append(String(text[start..<i]))
                }
                while i < text.endIndex && (text[i] == " " || text[i] == "\t") {
                    i = text.index(after: i)
                }
                if i < text.endIndex {
                    guard text[i] == "." else { return nil }
                    i = text.index(after: i)
                    if i == text.endIndex { return nil }
                }
            }
            return segments.isEmpty ? nil : segments
        }
        func parseTableHeader(_ trimmed: Substring) -> [String]? {
            guard trimmed.hasPrefix("[") else { return nil }
            let isArray = trimmed.hasPrefix("[[")
            let openCount = isArray ? 2 : 1
            let closeToken = isArray ? "]]" : "]"
            var i = trimmed.index(trimmed.startIndex, offsetBy: openCount)
            var quote: Character?
            var closeStart: String.Index?
            while i < trimmed.endIndex {
                let c = trimmed[i]
                if let q = quote {
                    if q == "\"" && c == "\\" {
                        let next = trimmed.index(after: i)
                        if next < trimmed.endIndex { i = trimmed.index(after: next); continue }
                    }
                    if c == q { quote = nil }
                } else {
                    if c == "\"" || c == "'" {
                        quote = c
                    } else if c == "]" {
                        if isArray {
                            let next = trimmed.index(after: i)
                            if next < trimmed.endIndex && trimmed[next] == "]" {
                                closeStart = i
                                break
                            }
                            return nil
                        } else {
                            closeStart = i
                            break
                        }
                    } else if c == "#" {
                        return nil
                    }
                }
                i = trimmed.index(after: i)
            }
            guard let end = closeStart else { return nil }
            let after = trimmed.index(end, offsetBy: closeToken.count)
            let trailing = trimmed[after...].drop(while: { $0 == " " || $0 == "\t" })
            guard trailing.isEmpty || trailing.hasPrefix("#") else { return nil }
            return parseSegments(trimmed[trimmed.index(trimmed.startIndex, offsetBy: openCount)..<end])
        }
        func parseAssignmentKey(_ trimmed: Substring) -> [String]? {
            guard !trimmed.isEmpty, !trimmed.hasPrefix("#"), !trimmed.hasPrefix("[") else { return nil }
            var i = trimmed.startIndex
            var quote: Character?
            while i < trimmed.endIndex {
                let c = trimmed[i]
                if let q = quote {
                    if q == "\"" && c == "\\" {
                        let next = trimmed.index(after: i)
                        if next < trimmed.endIndex { i = trimmed.index(after: next); continue }
                    }
                    if c == q { quote = nil }
                } else {
                    if c == "\"" || c == "'" { quote = c }
                    else if c == "=" {
                        return parseSegments(trimmed[..<i])
                    } else if c == "#" {
                        return nil
                    }
                }
                i = trimmed.index(after: i)
            }
            return nil
        }
        func advanceState(_ text: Substring, tripleQuote: inout String?, bracketDepth: inout Int, trackDepth: Bool) {
            var i = text.startIndex
            var singleLineQuote: Character?
            while i < text.endIndex {
                if let tq = tripleQuote {
                    if tq == "\"\"\"" && text[i] == "\\" {
                        let next = text.index(after: i)
                        if next < text.endIndex { i = text.index(after: next); continue }
                    }
                    if text[i...].hasPrefix(tq) {
                        tripleQuote = nil
                        i = text.index(i, offsetBy: 3)
                        continue
                    }
                    i = text.index(after: i)
                    continue
                }
                if let sq = singleLineQuote {
                    if sq == "\"" && text[i] == "\\" {
                        let next = text.index(after: i)
                        if next < text.endIndex { i = text.index(after: next); continue }
                    }
                    if text[i] == sq { singleLineQuote = nil }
                    i = text.index(after: i)
                    continue
                }
                let c = text[i]
                if c == "#" { break }
                if text[i...].hasPrefix("\"\"\"") {
                    tripleQuote = "\"\"\""
                    i = text.index(i, offsetBy: 3)
                    continue
                }
                if text[i...].hasPrefix("'''") {
                    tripleQuote = "'''"
                    i = text.index(i, offsetBy: 3)
                    continue
                }
                if c == "\"" || c == "'" {
                    singleLineQuote = c
                    i = text.index(after: i)
                    continue
                }
                if trackDepth {
                    if c == "[" || c == "{" { bracketDepth += 1 }
                    else if (c == "]" || c == "}") && bracketDepth > 0 { bracketDepth -= 1 }
                }
                i = text.index(after: i)
            }
        }
        func trimBlankLines(_ lines: [String]) -> [String] {
            var start = 0
            var end = lines.count
            while start < end && lines[start].trimmingCharacters(in: .whitespaces).isEmpty { start += 1 }
            while end > start && lines[end - 1].trimmingCharacters(in: .whitespaces).isEmpty { end -= 1 }
            return Array(lines[start..<end])
        }

        let normalized = raw.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n")
        var rootLines: [String] = []
        var tableLines: [String] = []
        var inRoot = true
        var skipTable = false
        var skipRootContinuation = false
        var tripleQuote: String?
        var bracketDepth = 0

        for line in normalized.components(separatedBy: "\n") {
            let trimmed = line.drop(while: { $0 == " " || $0 == "\t" })
            if tripleQuote != nil {
                advanceState(line[...], tripleQuote: &tripleQuote, bracketDepth: &bracketDepth, trackDepth: skipRootContinuation)
                if skipRootContinuation {
                    if tripleQuote == nil && bracketDepth == 0 { skipRootContinuation = false }
                    continue
                }
                if inRoot { rootLines.append(line) }
                else if !skipTable { tableLines.append(line) }
                continue
            }
            if inRoot && skipRootContinuation {
                advanceState(line[...], tripleQuote: &tripleQuote, bracketDepth: &bracketDepth, trackDepth: true)
                if tripleQuote == nil && bracketDepth == 0 { skipRootContinuation = false }
                continue
            }
            if let tablePath = parseTableHeader(trimmed) {
                inRoot = false
                skipTable = isManagedTablePath(tablePath)
                if !skipTable { tableLines.append(line) }
                continue
            }
            if inRoot {
                if let keyPath = parseAssignmentKey(trimmed) {
                    let isManaged = (keyPath.count == 1 && managedRootKeys.contains(keyPath[0]))
                        || isManagedTablePath(keyPath)
                    if isManaged, let eqIndex = line.firstIndex(of: "=") {
                        let rhs = line[line.index(after: eqIndex)...]
                        bracketDepth = 0
                        advanceState(rhs, tripleQuote: &tripleQuote, bracketDepth: &bracketDepth, trackDepth: true)
                        if tripleQuote != nil || bracketDepth > 0 { skipRootContinuation = true }
                        continue
                    }
                }
                advanceState(line[...], tripleQuote: &tripleQuote, bracketDepth: &bracketDepth, trackDepth: false)
                rootLines.append(line)
            } else {
                advanceState(line[...], tripleQuote: &tripleQuote, bracketDepth: &bracketDepth, trackDepth: false)
                if !skipTable { tableLines.append(line) }
            }
        }
        guard tripleQuote == nil && !skipRootContinuation else { return nil }
        return (trimBlankLines(rootLines), trimBlankLines(tableLines))
    }

    public static func renderConfig(home: URL, origin: String, defaultModel: String,
                                    sharedHistory: Bool = false, personalConfig: String? = nil) throws -> Data {
        let catalogURL = home.appendingPathComponent("switchbox-models.json")
        let encoder = JSONEncoder()
        encoder.outputFormatting = .withoutEscapingSlashes
        let catalogPath = String(decoding: try encoder.encode(catalogURL.path), as: UTF8.self)
        if sharedHistory {
            var sections: [String] = [
                """
                model_provider = "openai"
                model = "\(defaultModel)"
                model_catalog_json = \(catalogPath)
                openai_base_url = "\(origin)/v1"
                cli_auth_credentials_store = "file"
                """
            ]
            var preservedTables: [String] = []
            if let personalConfig {
                if let preserved = extractPreservedPersonalConfig(personalConfig) {
                    if !preserved.rootLines.isEmpty {
                        sections.append(preserved.rootLines.joined(separator: "\n"))
                    }
                    preservedTables = preserved.tableLines
                } else {
                    Self.recordDiagnostic("个人 config.toml 无法安全合并，已使用默认团队配置")
                }
            }
            sections.append("""
            [shell_environment_policy]
            exclude = ["CODEX_API_KEY", "OPENAI_API_KEY", "SWITCHBOX_MODEL_KEY"]
            """)
            if !preservedTables.isEmpty {
                sections.append(preservedTables.joined(separator: "\n"))
            }
            return Data((sections.joined(separator: "\n\n") + "\n").utf8)
        }
        // Always point custom providers at the local switchbox-models.json snapshot written on
        // launch; Codex CLI >= 0.173 returns an empty model/list when only model_catalog_url is
        // set with requires_openai_auth = false.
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

        [shell_environment_policy]
        exclude = ["CODEX_API_KEY", "OPENAI_API_KEY", "SWITCHBOX_MODEL_KEY"]
        """
        return Data(config.utf8)
    }

    public func configure(home: URL, origin: String, key: String) async throws {
        _ = try await prepareConfiguration(home: home, origin: origin, key: key).install()
    }

    public struct ImportResult: Sendable {
        public var imported: [UUID] = []
        public var failed: [UUID: String] = [:]
    }

    public func importChats(_ chats: [Chat], key: String, legacyHome: URL? = nil) throws -> ImportResult {
        var result = ImportResult()
        guard !chats.isEmpty else { return result }
        try Task.checkCancellation()
        let personalRows: [Object]
        var storedDestinationIDs = Set<UUID>()
        if let legacyHome {
            try validateLegacyRecovery(from: legacyHome)
            let source = try legacyChats(in: legacyHome)
            personalRows = source.map { ["id": $0.id.uuidString, "path": $0.path.path] }
            storedDestinationIDs = Set(try storedChats(in: team).map(\.id))
        } else {
            personalRows = try list(personal, archived: false) + list(personal, archived: true)
        }
        let saved = try list(team, archived: false, key: key) + list(team, archived: true, key: key)
        let paths = Dictionary(personalRows.compactMap { row -> (UUID, URL)? in
            guard let raw = row["id"] as? String, let id = UUID(uuidString: raw),
                  let path = row["path"] as? String else { return nil }
            return (id, URL(fileURLWithPath: path))
        }, uniquingKeysWith: { first, _ in first })
        let savedByID = Self.savedChatIndex(saved)
        var prepared: [(Chat, UUID, Bool)] = []
        for chat in chats {
            try Task.checkCancellation()
            do {
                let prior = savedByID[chat.id]
                if legacyHome != nil {
                    guard paths[chat.id]?.path == chat.path.path else { throw Failure.history }
                    if prior != nil || storedDestinationIDs.contains(chat.id) {
                        result.failed[chat.id] = "新版已有同一会话 ID，已保留新版记录。"
                        continue
                    }
                }
                let id = prior?.id ?? chat.id
                let migrate: Bool
                if let prior, prior.hasPath {
                    migrate = prior.pending
                } else {
                    migrate = try transfer(chat, source: rollout(chat.path), paths: paths, destinationHome: team,
                                           provider: "switchbox-team", preserveDestination: legacyHome != nil)
                }
                prepared.append((chat, id, migrate))
            } catch { result.failed[chat.id] = error.localizedDescription }
        }
        let requests: [(String, Object)] = prepared.map { item in
            ("thread/name/set", ["threadId": item.1.uuidString.lowercased(),
                                  "name": item.0.title.isEmpty ? "未命名聊天" : item.0.title])
        }
        guard !requests.isEmpty else { return result }
        try Task.checkCancellation()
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
            try Task.checkCancellation()
            do { try migrate(pending.map { $0.1 }, key: key) }
            catch {
                for (chat, id, _) in pending {
                    try Task.checkCancellation()
                    do { try migrate([id], key: key) }
                    catch { result.failed[chat.id] = error.localizedDescription }
                }
            }
        }
        result.imported = indexed.filter { result.failed[$0.0.id] == nil }.map { $0.1 }
        return result
    }

    static func savedChatIndex(_ rows: [Object]) -> [UUID: (id: UUID, hasPath: Bool, pending: Bool)] {
        var index: [UUID: (id: UUID, hasPath: Bool, pending: Bool)] = [:]
        var payloads: [String: Object] = [:]
        for row in rows {
            guard let raw = row["id"] as? String, let id = UUID(uuidString: raw) else { continue }
            let path = row["path"] as? String
            var payload: Object = [:]
            if let path {
                if let cached = payloads[path] {
                    payload = cached
                } else {
                    if let handle = try? FileHandle(forReadingFrom: URL(fileURLWithPath: path)) {
                        defer { try? handle.close() }
                        if let data = try? handle.read(upToCount: 1024 * 1024),
                           let first = data.split(separator: 10).first,
                           let entry = try? JSONSerialization.jsonObject(with: first) as? Object {
                            payload = entry["payload"] as? Object ?? [:]
                        }
                    }
                    payloads[path] = payload
                }
            }
            let chat = (id, path != nil, payload["switchbox_migration_pending"] as? Bool == true)
            if index[id] == nil { index[id] = chat }
            let rawParent = row["forkedFromId"] as? String ?? payload["forked_from_id"] as? String
            if let parent = rawParent.flatMap(UUID.init(uuidString:)), index[parent] == nil { index[parent] = chat }
        }
        return index
    }

    private typealias Rollout = (metadata: Object, payload: Object, lines: [Data])

    private func rollout(_ url: URL) throws -> Rollout {
        let rawData: Data
        if url.pathExtension == "zst" {
            let candidates = ["/usr/bin/zstd", "/opt/homebrew/bin/zstd", "/usr/local/bin/zstd"]
            guard let zstdPath = candidates.first(where: { files.isExecutableFile(atPath: $0) }) else {
                Self.recordDiagnostic("zstd decoder missing for \(url.lastPathComponent)")
                throw Failure.history
            }
            let process = Process()
            let output = Pipe(), errPipe = Pipe()
            process.executableURL = URL(fileURLWithPath: zstdPath)
            process.arguments = ["-dc", "--", url.path]
            process.standardOutput = output
            process.standardError = errPipe
            try process.run()
            let timeout = DispatchWorkItem { Self.terminateProcess(process) }
            DispatchQueue.global().asyncAfter(deadline: .now() + 25, execute: timeout)
            defer { timeout.cancel() }
            let decoded = output.fileHandleForReading.readDataToEndOfFile()
            process.waitUntilExit()
            guard process.terminationStatus == 0 else {
                Self.recordDiagnostic("zstd decode failed (\(process.terminationStatus)) for \(url.lastPathComponent)")
                throw Failure.history
            }
            rawData = decoded
        } else {
            rawData = try Data(contentsOf: url)
        }
        let lines = rawData.split(separator: 10).map { Data($0) }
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

    private func transfer(_ chat: Chat, source: Rollout, paths: [UUID: URL], destinationHome: URL,
                          provider: String, preserveDestination: Bool, preserveArchive: Bool = false) throws -> Bool {
        guard ((source.payload["id"] ?? source.payload["session_id"]) as? String).flatMap(UUID.init(uuidString:)) == chat.id else { throw Failure.history }
        var (metadata, payload, _) = source
        let paginated = payload["history_mode"] as? String == "paginated" || payload["history_base"] != nil
        payload["model_provider"] = provider
        payload["account_scoped"] = false
        payload.removeValue(forKey: "history_base")
        payload.removeValue(forKey: "history_mode")
        if provider == "switchbox-team", paginated {
            payload["switchbox_migration_pending"] = true
        } else {
            payload.removeValue(forKey: "switchbox_migration_pending")
        }
        metadata["payload"] = payload
        var data = try JSONSerialization.data(withJSONObject: metadata)
        data.append(10)
        for var line in try inherited(source, paths: paths, seen: [chat.id], end: Int.max) {
            if line.range(of: Data("\"thread_settings_applied\"".utf8)) != nil,
               var entry = try? JSONSerialization.jsonObject(with: line) as? Object,
               var event = entry["payload"] as? Object, event["type"] as? String == "thread_settings_applied",
               var settings = event["thread_settings"] as? Object {
                settings["model_provider_id"] = provider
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
        let archived = preserveArchive && chat.path.pathComponents.contains("archived_sessions")
        let directory = destinationHome.appendingPathComponent(archived ? "archived_sessions" : "sessions/" + clock.string(from: Date()))
        try Task.checkCancellation()
        if preserveDestination, !hasNoSymlinkBelowPersonal(directory) { throw Failure.history }
        try files.createDirectory(at: directory, withIntermediateDirectories: true)
        let destination = directory.appendingPathComponent(chat.path.lastPathComponent)
        if preserveDestination {
            let staged = directory.appendingPathComponent(".restore-" + UUID().uuidString)
            defer { try? files.removeItem(at: staged) }
            try data.write(to: staged, options: .withoutOverwriting)
            try files.setAttributes([.posixPermissions: 0o600], ofItemAtPath: staged.path)
            do {
                try files.linkItem(at: staged, to: destination)
            } catch let err as NSError where (err.domain == NSCocoaErrorDomain && err.code == NSFileWriteFileExistsError)
                || (err.domain == NSPOSIXErrorDomain && err.code == Int(EEXIST)) {
                if let existing = try? rollout(destination),
                   ((existing.payload["id"] as? String) ?? (existing.payload["session_id"] as? String))
                    .flatMap(UUID.init(uuidString:)) == chat.id {
                    return paginated
                }
                throw err
            }
        } else {
            try data.write(to: destination, options: .atomic)
        }
        return paginated
    }

    private func migrate(_ ids: [UUID], key: String) throws {
        _ = try run(team, ["migrate-rollouts", "--apply"] + ids.flatMap { ["--thread", $0.uuidString.lowercased()] }, key: key)
    }
}

public struct OfficialAccountSlot: Identifiable, Hashable, Sendable {
    public let id: String
    public let label: String
    public let email: String?
    public let plan: String?
    public let updatedAt: Date
    public let isActive: Bool

    public init(id: String, label: String, email: String?, plan: String?, updatedAt: Date, isActive: Bool) {
        self.id = id
        self.label = label
        self.email = email
        self.plan = plan
        self.updatedAt = updatedAt
        self.isActive = isActive
    }
}

public enum OfficialAccountStore {
    public struct ParsedAuth: Equatable, Sendable {
        public let id: String
        public let label: String
        public let email: String?
        public let plan: String?
    }

    public static func defaultPersonalHome() -> URL {
        FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".codex", isDirectory: true)
    }

    public static func directory(in personalHome: URL) -> URL {
        personalHome.resolvingSymlinksInPath().appendingPathComponent("official-accounts", isDirectory: true)
    }

    public static func isValidSlotID(_ id: String) -> Bool {
        id.count == 16 && id.unicodeScalars.allSatisfy {
            ($0 >= "0" && $0 <= "9") || ($0 >= "a" && $0 <= "f")
        }
    }

    private static func decodeJWTPayload(_ jwt: String?) -> [String: Any]? {
        guard let jwt = jwt?.trimmingCharacters(in: .whitespacesAndNewlines), !jwt.isEmpty else { return nil }
        let parts = jwt.split(separator: ".", omittingEmptySubsequences: false)
        guard parts.count >= 2 else { return nil }
        var payload = String(parts[1])
            .replacingOccurrences(of: "-", with: "+")
            .replacingOccurrences(of: "_", with: "/")
        let rem = payload.count % 4
        if rem == 2 { payload += "==" }
        else if rem == 3 { payload += "=" }
        else if rem != 0 { return nil }
        guard let raw = Data(base64Encoded: payload),
              let obj = try? JSONSerialization.jsonObject(with: raw) as? [String: Any] else { return nil }
        return obj
    }

    private static func nonEmptyString(_ dict: [String: Any]?, _ key: String) -> String? {
        guard let raw = dict?[key] as? String else { return nil }
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.isEmpty ? nil : trimmed
    }

    private static func sha256Hex(_ data: Data) -> String {
        SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
    }

    private static func isSymlink(_ url: URL) -> Bool {
        guard let values = try? url.resourceValues(forKeys: [.isSymbolicLinkKey]) else { return false }
        return values.isSymbolicLink == true
    }

    private static func stripUTF8BOM(_ data: Data) -> Data {
        if data.count >= 3, data.starts(with: [0xEF, 0xBB, 0xBF]) {
            return Data(data.dropFirst(3))
        }
        return data
    }

    public static func parseOfficialAuth(_ data: Data) -> ParsedAuth? {
        let data = stripUTF8BOM(data)
        guard !data.isEmpty, data.count <= 1024 * 1024,
              let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return nil }
        if let mode = nonEmptyString(root, "auth_mode"), mode.lowercased() == "apikey" {
            return nil
        }
        let tokens = root["tokens"] as? [String: Any]
        let idToken = nonEmptyString(tokens, "id_token") ?? nonEmptyString(root, "id_token")
        let accessToken = nonEmptyString(tokens, "access_token") ?? nonEmptyString(root, "access_token")
        let refreshToken = nonEmptyString(tokens, "refresh_token") ?? nonEmptyString(root, "refresh_token")
        var accountID = nonEmptyString(tokens, "account_id") ?? nonEmptyString(root, "account_id")
        guard idToken != nil || accessToken != nil || refreshToken != nil else { return nil }

        var email: String?
        var plan: String?
        for jwt in [idToken, accessToken] {
            guard let claims = decodeJWTPayload(jwt) else { continue }
            if email == nil { email = nonEmptyString(claims, "email") }
            if let authClaims = claims["https://api.openai.com/auth"] as? [String: Any] {
                if accountID == nil { accountID = nonEmptyString(authClaims, "chatgpt_account_id") }
                if plan == nil { plan = nonEmptyString(authClaims, "chatgpt_plan_type") }
            }
            if email == nil, let profile = claims["https://api.openai.com/profile"] as? [String: Any] {
                email = nonEmptyString(profile, "email")
            }
        }

        let identityKey: String
        if email != nil || accountID != nil {
            identityKey = (email ?? "").lowercased() + "|" + (accountID ?? "").lowercased()
        } else if let refreshToken {
            identityKey = "rt|" + refreshToken
        } else {
            identityKey = "raw|" + sha256Hex(data)
        }
        let slotID = String(sha256Hex(Data(identityKey.utf8)).prefix(16))

        let planTag: String? = plan.map { raw in
            switch raw.lowercased() {
            case "plus": return "Plus"
            case "pro": return "Pro"
            case "team": return "Team"
            case "enterprise": return "Enterprise"
            case "free": return "Free"
            default: return raw
            }
        }
        let label: String
        if let email {
            label = planTag.map { "\(email) (\($0))" } ?? email
        } else if let accountID {
            let short = String(accountID.prefix(8))
            label = planTag.map { "官方账号 · \(short) (\($0))" } ?? "官方账号 · \(short)"
        } else {
            label = "官方账号 · \(slotID.prefix(6))"
        }
        return ParsedAuth(id: slotID, label: label, email: email, plan: plan)
    }

    @discardableResult
    private static func saveSnapshot(_ data: Data, personalHome: URL, markActive: Bool) -> String? {
        let data = stripUTF8BOM(data)
        guard let parsed = parseOfficialAuth(data) else { return nil }
        let fm = FileManager.default
        let dir = directory(in: personalHome)
        guard !isSymlink(personalHome), !isSymlink(dir) else { return nil }
        do {
            try fm.createDirectory(at: dir, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
            let slotURL = dir.appendingPathComponent(parsed.id + ".auth.json")
            guard !isSymlink(slotURL) else { return nil }
            try data.write(to: slotURL, options: .atomic)
            try? fm.setAttributes([.posixPermissions: 0o600], ofItemAtPath: slotURL.path)
            if markActive {
                let activeURL = dir.appendingPathComponent(".active")
                guard !isSymlink(activeURL) else { return parsed.id }
                try Data((parsed.id + "\n").utf8).write(to: activeURL, options: .atomic)
                try? fm.setAttributes([.posixPermissions: 0o600], ofItemAtPath: activeURL.path)
            }
            return parsed.id
        } catch {
            return nil
        }
    }

    private static func activeSlotID(in personalHome: URL) -> String? {
        let activeURL = directory(in: personalHome).appendingPathComponent(".active")
        guard !isSymlink(activeURL),
              let raw = try? String(contentsOf: activeURL, encoding: .utf8) else { return nil }
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        return isValidSlotID(trimmed) ? trimmed : nil
    }

    public static func sync(personalHome: URL = defaultPersonalHome()) {
        let fm = FileManager.default
        let home = personalHome.resolvingSymlinksInPath()
        guard fm.fileExists(atPath: home.path), !isSymlink(home) else { return }
        let backupURL = home.appendingPathComponent("auth.official.backup.json")
        if fm.fileExists(atPath: backupURL.path), !isSymlink(backupURL),
           let data = try? Data(contentsOf: backupURL) {
            saveSnapshot(data, personalHome: home, markActive: false)
        }
        let authURL = home.appendingPathComponent("auth.json")
        if fm.fileExists(atPath: authURL.path), !isSymlink(authURL),
           let data = try? Data(contentsOf: authURL) {
            saveSnapshot(data, personalHome: home, markActive: true)
        }
    }

    public static func list(personalHome: URL = defaultPersonalHome()) -> [OfficialAccountSlot] {
        let home = personalHome.resolvingSymlinksInPath()
        sync(personalHome: home)
        let dir = directory(in: home)
        let fm = FileManager.default
        guard fm.fileExists(atPath: dir.path), !isSymlink(dir),
              let files = try? fm.contentsOfDirectory(at: dir, includingPropertiesForKeys: [.contentModificationDateKey], options: [.skipsHiddenFiles]) else {
            return []
        }
        let active = activeSlotID(in: home)
        var slots: [OfficialAccountSlot] = []
        for url in files where url.lastPathComponent.hasSuffix(".auth.json") {
            guard !isSymlink(url),
                  let data = try? Data(contentsOf: url),
                  let parsed = parseOfficialAuth(data),
                  url.lastPathComponent == parsed.id + ".auth.json" else { continue }
            let mtime = (try? url.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate) ?? .distantPast
            slots.append(OfficialAccountSlot(
                id: parsed.id,
                label: parsed.label,
                email: parsed.email,
                plan: parsed.plan,
                updatedAt: mtime,
                isActive: parsed.id == active
            ))
        }
        slots.sort { a, b in
            if a.isActive != b.isActive { return a.isActive }
            if a.updatedAt != b.updatedAt { return a.updatedAt > b.updatedAt }
            return a.label.localizedCaseInsensitiveCompare(b.label) == .orderedAscending
        }
        return slots
    }

    private static func ensureFileCredentialStore(in personalHome: URL) throws {
        let fm = FileManager.default
        let configURL = personalHome.appendingPathComponent("config.toml")
        guard !isSymlink(configURL) else { throw CodexHistory.Failure.configurationRecovery }
        let existing = (try? String(contentsOf: configURL, encoding: .utf8)) ?? ""
        var lines = existing.isEmpty ? [String]() : existing.components(separatedBy: .newlines)
        var inRoot = true
        var found = false
        for i in lines.indices {
            let trimmed = lines[i].trimmingCharacters(in: .whitespaces)
            if trimmed.hasPrefix("[") { inRoot = false }
            if inRoot, trimmed.range(of: #"^(?:cli_auth_credentials_store|"cli_auth_credentials_store"|'cli_auth_credentials_store')\s*="#, options: .regularExpression) != nil {
                lines[i] = "cli_auth_credentials_store = \"file\""
                found = true
            }
        }
        if !found {
            lines.insert("cli_auth_credentials_store = \"file\"", at: 0)
        }
        let rendered = lines.joined(separator: "\n").trimmingCharacters(in: .newlines) + "\n"
        try fm.createDirectory(at: personalHome, withIntermediateDirectories: true)
        try Data(rendered.utf8).write(to: configURL, options: .atomic)
    }

    public static func switchTo(slotID: String, personalHome: URL = defaultPersonalHome()) throws {
        guard isValidSlotID(slotID) else { throw CodexHistory.Failure.configurationRecovery }
        let home = personalHome.resolvingSymlinksInPath()
        let fm = FileManager.default
        try fm.createDirectory(at: home, withIntermediateDirectories: true)
        sync(personalHome: home)
        let dir = directory(in: home)
        let slotURL = dir.appendingPathComponent(slotID + ".auth.json")
        guard !isSymlink(dir), !isSymlink(slotURL), fm.fileExists(atPath: slotURL.path) else {
            throw CodexHistory.Failure.configurationRecovery
        }
        let data = try Data(contentsOf: slotURL)
        let authURL = home.appendingPathComponent("auth.json")
        guard !isSymlink(authURL) else { throw CodexHistory.Failure.configurationRecovery }
        try data.write(to: authURL, options: .atomic)
        try? fm.setAttributes([.posixPermissions: 0o600], ofItemAtPath: authURL.path)
        let activeURL = dir.appendingPathComponent(".active")
        try Data((slotID + "\n").utf8).write(to: activeURL, options: .atomic)
        try? fm.setAttributes([.posixPermissions: 0o600], ofItemAtPath: activeURL.path)
        try ensureFileCredentialStore(in: home)
    }

    public static func prepareNewLogin(personalHome: URL = defaultPersonalHome()) throws {
        let home = personalHome.resolvingSymlinksInPath()
        let fm = FileManager.default
        try fm.createDirectory(at: home, withIntermediateDirectories: true)
        sync(personalHome: home)
        let authURL = home.appendingPathComponent("auth.json")
        if fm.fileExists(atPath: authURL.path), !isSymlink(authURL) {
            try fm.removeItem(at: authURL)
        }
        try ensureFileCredentialStore(in: home)
    }

    @discardableResult
    public static func remove(slotID: String, personalHome: URL = defaultPersonalHome()) throws -> Bool {
        guard isValidSlotID(slotID) else { return false }
        let home = personalHome.resolvingSymlinksInPath()
        let dir = directory(in: home)
        let slotURL = dir.appendingPathComponent(slotID + ".auth.json")
        let fm = FileManager.default
        guard !isSymlink(dir), !isSymlink(slotURL), fm.fileExists(atPath: slotURL.path) else { return false }
        try fm.removeItem(at: slotURL)
        if activeSlotID(in: home) == slotID {
            let activeURL = dir.appendingPathComponent(".active")
            if fm.fileExists(atPath: activeURL.path) { try? fm.removeItem(at: activeURL) }
        }
        return true
    }
}
