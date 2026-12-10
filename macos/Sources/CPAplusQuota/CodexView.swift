import AppKit
import SwiftUI
import QuotaCore

struct CodexView: View {
    let origin: String
    let close: () -> Void
    @State private var chats: [CodexHistory.Chat] = []
    @State private var selected = Set<UUID>()
    @State private var search = ""
    @State private var key = ""
    @State private var busy = false
    @State private var loaded = false
    @State private var status = ""
    @State private var failedStep: String?
    @State private var copied = false
    @State private var imported: UUID?

    private var visible: [CodexHistory.Chat] {
        let query = search.trimmingCharacters(in: .whitespacesAndNewlines)
        return query.isEmpty ? chats : chats.filter {
            $0.title.localizedCaseInsensitiveContains(query) || $0.project.localizedCaseInsensitiveContains(query)
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 8) {
                SwitchboxBrandMark(size: 24)
                Text("打开团队 Codex").font(.title3.bold())
            }
            Text("勾选要接着聊的记录。留空将打开独立的新窗口。").foregroundStyle(.secondary)
            SecureField("团队 GPT 分组密钥", text: $key).textFieldStyle(.roundedBorder)
            if let address = URL(string: origin + "/keys") {
                Link("在团队网页查看 API 密钥", destination: address)
                    .font(.caption)
                    .foregroundStyle(AtelierTheme.accent)
            }
            TextField("搜索聊天标题或项目目录", text: $search).textFieldStyle(.roundedBorder)
            HStack {
                Text("当前 \(visible.count) 条 · 已选 \(selected.count) 条").foregroundStyle(.secondary)
                Spacer()
                Button("全选结果") { selected.formUnion(visible.map(\.id)) }.disabled(visible.isEmpty)
                Button("清空选择") { selected.removeAll() }.disabled(selected.isEmpty)
            }.controlSize(.small)
            List(visible) { chat in
                Toggle(isOn: Binding(
                    get: { selected.contains(chat.id) },
                    set: { checked in
                        if checked { selected.insert(chat.id) } else { selected.remove(chat.id) }
                    }
                )) {
                    VStack(alignment: .leading) {
                        Text(chat.title).lineLimit(1)
                        if !chat.project.isEmpty {
                            Text(chat.project).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                        }
                    }
                }.toggleStyle(.checkbox)
            }.frame(height: 210)
            Text("续聊时，所选聊天的历史会随请求发送给团队服务。")
                .font(.caption).foregroundStyle(.secondary)
            if !status.isEmpty {
                let isErr = failedStep != nil
                AtelierBanner(text: status, tone: isErr ? .danger : .info)
            }
            if let failedStep {
                Button(copied ? "已复制排查信息" : "复制排查信息") {
                    let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "未知"
                    let report = "Switchbox macOS " + version + "\n操作环节：" + failedStep
                    NSPasteboard.general.clearContents()
                    copied = NSPasteboard.general.setString(report, forType: .string)
                }
            }
            HStack {
                if !loaded { Button("重新读取聊天") { Task { await scan() } }.disabled(busy) }
                Spacer()
                if let imported {
                    Button("打开已导入聊天") {
                        Task { @MainActor in
                            guard !busy else { return }
                            busy = true
                            failedStep = nil
                            copied = false
                            defer { busy = false }
                            do {
                                let (app, history) = try desktop()
                                try await launch(app, history: history, home: history.team, key: key.trimmingCharacters(in: .whitespacesAndNewlines), target: imported)
                                key = ""
                                close()
                            } catch { failedStep = "打开已导入聊天"; status = error.localizedDescription }
                        }
                    }.disabled(busy || key.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                }
                Button("关闭", action: close).disabled(busy)
                Button(selected.isEmpty ? "打开新窗口" : "导入并续聊（\(selected.count) 条）") {
                    Task { await open() }
                }
                .buttonStyle(.borderedProminent)
                .tint(AtelierTheme.accentControl)
                .disabled(busy || key.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
        }
        .padding(20)
        .frame(width: 490)
        .background(AtelierTheme.canvas)
        .tint(AtelierTheme.accentControl)
        .task { await scan() }
    }

    private func desktop() throws -> (URL, CodexHistory) {
        guard let app = NSWorkspace.shared.urlForApplication(withBundleIdentifier: CodexIdentity.bundleID),
              CodexIdentity.verifiedBundle(at: app) else { throw CodexHistory.Failure.history }
        let cli = app.appendingPathComponent("Contents/Resources/codex")
        guard FileManager.default.isExecutableFile(atPath: cli.path) else { throw CodexHistory.Failure.history }
        let path = ProcessInfo.processInfo.environment["CODEX_HOME"]
        let personal = path.flatMap { $0.hasPrefix("/") ? URL(fileURLWithPath: $0, isDirectory: true) : nil }
            ?? FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".codex", isDirectory: true)
        return (app, CodexHistory(personal: personal, cli: cli, origin: try Endpoint.normalize(origin)))
    }

    @MainActor private func scan() async {
        if busy { return }
        busy = true
        failedStep = nil
        copied = false
        status = "正在读取本机聊天…"
        defer { busy = false }
        do {
            let (_, history) = try desktop()
            chats = try await Task.detached { try history.chats() }.value
            loaded = true
            status = chats.isEmpty ? "这台 Mac 暂无可导入的本机聊天。" : ""
        } catch { failedStep = "读取本机聊天"; status = error.localizedDescription }
    }

    @MainActor private func open() async {
        if busy { return }
        let choices = chats.filter { selected.contains($0.id) }
        let key = self.key.trimmingCharacters(in: .whitespacesAndNewlines)
        busy = true
        failedStep = nil
        copied = false
        var step = "定位 Codex Desktop"
        status = step
        defer { busy = false }
        do {
            let (app, history) = try desktop()
            let home = choices.isEmpty ? history.clean : history.team
            step = "准备团队配置"
            status = step
            try await history.configure(home: home, origin: origin, key: key)
            step = choices.isEmpty ? "准备新窗口" : "导入所选聊天"
            status = step
            let result = try await Task.detached { try history.importChats(choices, key: key) }.value
            if !result.failed.isEmpty {
                failedStep = step
                selected = Set(result.failed.keys)
                status = "已导入 \(result.imported.count) 条，\(result.failed.count) 条未完成。" +
                    (result.failed.values.sorted().first.map { " " + $0 } ?? "")
                if let first = result.imported.first { imported = first }
                return
            }
            if let first = result.imported.first { imported = first }
            step = "启动 Codex Desktop"
            status = step
            try await launch(app, history: history, home: home, key: key, target: result.imported.first)
            self.key = ""
            close()
        } catch { failedStep = step; status = error.localizedDescription }
    }

    @MainActor private func launch(_ app: URL, history: CodexHistory, home: URL, key: String, target: UUID?) async throws {
            let target = target?.uuidString.lowercased() ?? "new"
            let configuration = NSWorkspace.OpenConfiguration()
            configuration.createsNewApplicationInstance = true
            configuration.environment = history.launchEnvironment(home: home, key: key)
            configuration.arguments = ["--user-data-dir=" + home.appendingPathComponent("desktop").path,
                                       "codex://threads/" + target]
            _ = try await NSWorkspace.shared.openApplication(at: app, configuration: configuration)
    }
}
