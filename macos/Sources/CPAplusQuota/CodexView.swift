import AppKit
import SwiftUI
import QuotaCore

struct CodexView: View {
    enum StepState { case pending, active, done, failed, cancelled }
    struct PipelineStep: Identifiable {
        let id: String
        let title: String
        var state: StepState = .pending
        var detail: String = ""
    }

    let origin: String
    var store: QuotaStore? = nil
    var sessionID: UUID? = nil
    var openOfficial: (() -> Void)? = nil
    var preselectedDeviceID: Int? = nil
    let close: () -> Void

    @State private var chats: [CodexHistory.Chat] = []
    @State private var selected = Set<UUID>()
    @State private var search = ""
    @State private var deviceOptions: [MemberAPI.CodexDeviceOption] = []
    @State private var selectedOptionID: Int?
    @State private var loadingDevices = false
    @State private var manualKeyExpanded = false
    @State private var key = ""
    @State private var busy = false
    @State private var loaded = false
    @State private var status = ""
    @State private var failedStep: String?
    @State private var copied = false
    @State private var imported: UUID?
    @State private var legacyHomes: [URL] = []
    @State private var steps: [PipelineStep] = []
    @State private var logs: [String] = []
    @State private var activeTask: Task<Void, Never>?
    @State private var canReopenOfficial = false

    private var visible: [CodexHistory.Chat] {
        let query = search.trimmingCharacters(in: .whitespacesAndNewlines)
        return query.isEmpty ? chats : chats.filter {
            $0.title.localizedCaseInsensitiveContains(query) || $0.project.localizedCaseInsensitiveContains(query)
        }
    }

    private var selectedOption: MemberAPI.CodexDeviceOption? {
        guard let selectedOptionID else { return nil }
        return deviceOptions.first(where: { $0.id == selectedOptionID })
    }

    private var hasKeyOrDevice: Bool {
        !key.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty || selectedOption != nil
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 11) {
            HStack(spacing: 8) {
                SwitchboxBrandMark(size: 24)
                VStack(alignment: .leading, spacing: 1) {
                    Text("打开团队 Codex").font(.title3.bold())
                    Text("自动绑定成员 GPT 分组密钥 · 可选续接旧聊天").font(.caption).foregroundStyle(.secondary)
                }
            }

            if store?.memberMode == true {
                AtelierCard(accented: false) {
                    if loadingDevices {
                        HStack(spacing: 8) {
                            ProgressView().controlSize(.small)
                            Text("正在自动发现团队 Codex 设备密钥…").font(.caption).foregroundStyle(.secondary)
                        }
                    } else if !deviceOptions.isEmpty {
                        Picker("团队设备 / 分组", selection: Binding(
                            get: { selectedOption?.id ?? 0 },
                            set: { selectedOptionID = $0 }
                        )) {
                            Text("请选择此 Mac 的设备").tag(0)
                            ForEach(deviceOptions) { opt in
                                Text(opt.createsDevice ? "新建设备 · \(opt.name)" : opt.name).tag(opt.id)
                            }
                        }
                        .controlSize(.small)
                        .disabled(busy)
                    } else {
                        Text("未发现可用的自动绑定设备，可在下方手动粘贴 GPT 分组密钥，或刷新重试。")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                    DisclosureGroup("手动输入或覆盖 GPT 分组密钥", isExpanded: $manualKeyExpanded) {
                        VStack(alignment: .leading, spacing: 6) {
                            SecureField("团队 GPT 分组密钥（留空则自动使用上方绑定）", text: $key)
                                .textFieldStyle(.roundedBorder)
                                .disabled(busy)
                            if let address = URL(string: origin + "/keys") {
                                Link("在团队网页查看 API 密钥", destination: address)
                                    .font(.caption)
                                    .foregroundStyle(AtelierTheme.accent)
                            }
                        }
                        .padding(.top, 4)
                    }
                    .font(.caption)
                }
            } else {
                SecureField("团队 GPT 分组密钥", text: $key).textFieldStyle(.roundedBorder).disabled(busy)
                if let address = URL(string: origin + "/keys") {
                    Link("在团队网页查看 API 密钥", destination: address)
                        .font(.caption)
                        .foregroundStyle(AtelierTheme.accent)
                }
            }

            if !steps.isEmpty {
                AtelierCard(accented: failedStep == nil) {
                    VStack(alignment: .leading, spacing: 6) {
                        ForEach(steps) { step in
                            HStack(spacing: 8) {
                                stepIcon(step.state)
                                VStack(alignment: .leading, spacing: 1) {
                                    Text(step.title).font(.caption.weight(.semibold))
                                    if !step.detail.isEmpty {
                                        Text(step.detail).font(.caption2).foregroundStyle(.secondary).lineLimit(2)
                                    }
                                }
                                Spacer()
                            }
                        }
                    }
                }
            }

            TextField("搜索聊天标题或项目目录", text: $search).textFieldStyle(.roundedBorder).disabled(busy)
            HStack {
                Text("当前 \(visible.count) 条 · 已选 \(selected.count) 条").font(.caption).foregroundStyle(.secondary)
                Spacer()
                Button("全选结果") { selected.formUnion(visible.map(\.id)) }.disabled(visible.isEmpty || busy)
                Button("清空选择") { selected.removeAll() }.disabled(selected.isEmpty || busy)
            }.controlSize(.small)

            List(visible) { chat in
                Toggle(isOn: Binding(
                    get: { selected.contains(chat.id) },
                    set: { checked in
                        if checked { selected.insert(chat.id) } else { selected.remove(chat.id) }
                    }
                )) {
                    VStack(alignment: .leading, spacing: 2) {
                        HStack {
                            Text(chat.title).lineLimit(1)
                            Spacer()
                            if let updatedAt = chat.updatedAt {
                                Text(updatedAt.formatted(date: .abbreviated, time: .shortened))
                                    .font(.caption2)
                                    .foregroundStyle(.secondary)
                            }
                        }
                        if !chat.project.isEmpty {
                            Text(chat.project).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                        }
                    }
                }
                .toggleStyle(.checkbox)
                .disabled(busy)
            }.frame(height: 155)

            if !legacyHomes.isEmpty {
                VStack(alignment: .leading, spacing: 4) {
                    Text("旧版团队聊天仍在本机。旧版目录未记录成员归属，当前向导使用此账号的独立目录。")
                        .font(.caption).foregroundStyle(.secondary)
                    Button("在访达中查看旧版团队目录") {
                        NSWorkspace.shared.activateFileViewerSelecting(legacyHomes)
                    }
                    .controlSize(.small)
                }
            }

            Text("续聊时，所选聊天的历史会随请求发送给团队服务。")
                .font(.caption).foregroundStyle(.secondary)

            if !status.isEmpty {
                AtelierBanner(text: status, tone: failedStep != nil ? .danger : .info)
            }

            HStack {
                if failedStep != nil {
                    Button(copied ? "已复制完整排查报告" : "复制完整排查报告") {
                        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.1.12"
                        let summary = steps.map { ($0.title, stepLabel($0.state) + ($0.detail.isEmpty ? "" : " — \($0.detail)")) }
                        let report = CodexHistory.buildDiagnosticReport(
                            appVersion: version,
                            origin: origin,
                            steps: summary,
                            failedStep: failedStep,
                            errorMessage: status,
                            logs: logs
                        )
                        NSPasteboard.general.clearContents()
                        copied = NSPasteboard.general.setString(report, forType: .string)
                    }
                } else if !loaded || store?.memberMode == true {
                    Button("重新读取") { Task { await initialLoad() } }.disabled(busy || loadingDevices)
                }
                Spacer()
                if busy {
                    Button("取消切换") {
                        activeTask?.cancel()
                    }
                } else {
                    if let imported {
                        Button("打开已导入聊天") {
                            activeTask = Task { await open(reopening: imported) }
                        }.disabled(!hasKeyOrDevice)
                    }
                    if canReopenOfficial, let openOfficial {
                        Button("打开个人 Codex", action: openOfficial)
                    }
                    Button("关闭", action: close)
                    Button(selected.isEmpty ? "打开团队 Codex" : "导入并续聊（\(selected.count) 条）") {
                        activeTask = Task { await open() }
                    }
                    .buttonStyle(.borderedProminent)
                    .tint(AtelierTheme.accentControl)
                    .disabled(!hasKeyOrDevice)
                }
            }
        }
        .padding(20)
        .frame(width: 500)
        .background(AtelierTheme.canvas)
        .tint(AtelierTheme.accentControl)
        .task { await initialLoad() }
        .onDisappear { activeTask?.cancel() }
    }

    @ViewBuilder
    private func stepIcon(_ state: StepState) -> some View {
        switch state {
        case .pending:
            Image(systemName: "circle").foregroundStyle(.secondary).font(.caption)
        case .active:
            ProgressView().controlSize(.mini).frame(width: 12, height: 12)
        case .done:
            Image(systemName: "checkmark.circle.fill").foregroundStyle(AtelierTheme.accent).font(.caption)
        case .failed:
            Image(systemName: "xmark.circle.fill").foregroundStyle(AtelierTheme.danger).font(.caption)
        case .cancelled:
            Image(systemName: "minus.circle.fill").foregroundStyle(AtelierTheme.warning).font(.caption)
        }
    }

    private func stepLabel(_ state: StepState) -> String {
        switch state {
        case .pending: return "等待"
        case .active: return "进行中"
        case .done: return "完成"
        case .failed: return "失败"
        case .cancelled: return "已取消"
        }
    }

    private func appendLog(_ tag: String, _ detail: String) {
        let stamp = Date().formatted(date: .omitted, time: .standard)
        logs.append("\(stamp) [\(tag)] \(detail)")
    }

    private func updateStep(_ id: String, state: StepState, detail: String = "") {
        if let idx = steps.firstIndex(where: { $0.id == id }) {
            steps[idx].state = state
            if !detail.isEmpty { steps[idx].detail = detail }
        }
        appendLog(id, detail.isEmpty ? stepLabel(state) : detail)
    }

    @MainActor private func desktop(memberID: Int? = nil) async throws -> (URL, CodexHistory) {
        guard let app = NSWorkspace.shared.urlForApplication(withBundleIdentifier: CodexIdentity.bundleID),
              await CodexIdentity.verifiedBundleAsync(at: app) else { throw CodexHistory.Failure.history }
        try checkSession()
        let cli = app.appendingPathComponent("Contents/Resources/codex")
        guard FileManager.default.isExecutableFile(atPath: cli.path) else { throw CodexHistory.Failure.history }
        let path = ProcessInfo.processInfo.environment["CODEX_HOME"]
        let personal = path.flatMap { $0.hasPrefix("/") ? URL(fileURLWithPath: $0, isDirectory: true) : nil }
            ?? FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".codex", isDirectory: true)
        return (app, CodexHistory(personal: personal, cli: cli, origin: try Endpoint.normalize(origin), memberID: memberID))
    }

    @MainActor private func initialLoad() async {
        await loadDeviceOptions()
        await scan()
    }

    @MainActor private func loadDeviceOptions() async {
        guard let store, let sessionID, store.memberMode, !loadingDevices else { return }
        loadingDevices = true
        defer { loadingDevices = false }
        do {
            let options = try await store.listCodexDeviceOptions(session: sessionID, origin: origin)
            try checkSession()
            deviceOptions = options
            let preferred = preselectedDeviceID ?? store.boundCodexDeviceID
            if let preferred, options.contains(where: { $0.id == preferred && !$0.createsDevice }) {
                selectedOptionID = preferred
            } else if preferred == nil, options.count == 1 {
                selectedOptionID = options.first?.id
            } else {
                selectedOptionID = nil
            }
            if preselectedDeviceID != nil && selectedOptionID == nil {
                appendLog("devices", "链接指定的密钥不可用，请核对后选择当前设备。")
            }
            if options.isEmpty { manualKeyExpanded = true }
        } catch is CancellationError {
            return
        } catch {
            deviceOptions = []
            selectedOptionID = nil
            appendLog("devices", "自动拉取设备失败：\(error.localizedDescription)")
            manualKeyExpanded = true
        }
    }

    @MainActor private func scan() async {
        if busy { return }
        busy = true
        failedStep = nil
        copied = false
        status = "正在读取本机聊天…"
        defer { busy = false }
        do {
            try checkSession()
            let (_, history) = try await desktop()
            let found = try await Task.detached { try history.chats() }.value
            try checkSession()
            chats = found
            if store?.memberMode == true { legacyHomes = history.legacyHomes }
            loaded = true
            status = chats.isEmpty ? "这台 Mac 暂无可导入的本机聊天。" : ""
        } catch {
            failedStep = "读取本机聊天"
            status = error.localizedDescription
            appendLog("scan", error.localizedDescription)
        }
    }

    @MainActor private func checkSession() throws {
        try Task.checkCancellation()
        if let store, let sessionID {
            try store.checkCodexSession(sessionID, origin: origin)
        }
    }

    @MainActor private func resolveActiveKey() async throws -> (id: Int?, key: String) {
        try checkSession()
        let manual = key.trimmingCharacters(in: .whitespacesAndNewlines)
        if !manual.isEmpty { return (nil, manual) }
        guard let store, let sessionID, let option = selectedOption else { throw APIError.invalidKey }
        let resolved = try await store.resolveCodexKey(option: option, session: sessionID, origin: origin)
        return (resolved.deviceID, resolved.key)
    }

    @MainActor private func open(reopening: UUID? = nil) async {
        guard !busy else { return }
        let choices = reopening == nil ? chats.filter { selected.contains($0.id) } : []
        busy = true
        failedStep = nil
        copied = false
        canReopenOfficial = false
        logs.removeAll()
        steps = [
            PipelineStep(id: "key", title: "校验设备密钥和模型目录"),
            PipelineStep(id: "quit", title: "检查并优雅退出旧 Codex 窗口"),
            PipelineStep(id: "config", title: choices.isEmpty ? "写入团队配置" : "写入配置并导入 \(choices.count) 条聊天"),
            PipelineStep(id: "launch", title: "启动团队 Codex Desktop")
        ]
        var currentStepId = "key"
        var backup: CodexHistory.ConfigurationBackup?
        var operation: UUID?
        defer {
            if let operation { store?.endCodexSwitch(operation) }
            busy = false
            activeTask = nil
        }
        do {
            if let store, let sessionID {
                operation = try store.beginCodexSwitch(session: sessionID, origin: origin)
            }
            updateStep("key", state: .active, detail: "检查设备密钥和可用模型")
            let memberID: Int?
            if let store, store.memberMode {
                guard let sessionID else { throw APIError.unauthorized }
                memberID = try await store.codexMemberID(session: sessionID, origin: origin)
            } else {
                memberID = nil
            }
            let connection = try await resolveActiveKey()
            let (app, history) = try await desktop(memberID: memberID)
            let home = choices.isEmpty && reopening == nil ? history.clean : history.team
            let configuration = try await history.prepareConfiguration(home: home, origin: origin, key: connection.key)
            try checkSession()
            updateStep("key", state: .done, detail: "设备密钥、模型目录和官方 Codex 已校验")

            currentStepId = "quit"
            updateStep("quit", state: .active, detail: "请求运行中的旧 Codex 正常退出")
            canReopenOfficial = true
            try await CodexIdentity.requestGracefulQuitOfRunningCodex()
            try checkSession()
            updateStep("quit", state: .done, detail: "旧窗口已退出")

            currentStepId = "config"
            updateStep("config", state: .active, detail: "在独立目录写入团队配置")
            backup = try configuration.install()
            let importTask = Task.detached { try history.importChats(choices, key: connection.key) }
            let result = try await withTaskCancellationHandler(operation: {
                try await importTask.value
            }, onCancel: {
                importTask.cancel()
            })
            try checkSession()
            if let first = result.imported.first { imported = first }
            if !result.failed.isEmpty {
                let previous = backup
                backup = nil
                try previous?.restore()
                updateStep("config", state: .failed, detail: "\(result.failed.count) 条聊天导入未完成")
                failedStep = "写入团队配置与导入聊天"
                selected = Set(result.failed.keys)
                status = "已导入 \(result.imported.count) 条，\(result.failed.count) 条未完成。" +
                    (result.failed.values.sorted().first.map { " " + $0 } ?? "")
                return
            }
            updateStep("config", state: .done, detail: choices.isEmpty ? "团队配置已写入" : "已导入 \(result.imported.count) 条聊天")

            currentStepId = "launch"
            updateStep("launch", state: .active, detail: "拉起团队 Codex 桌面应用")
            try await launch(app, history: history, home: home, key: connection.key, target: reopening ?? result.imported.first)
            backup = nil
            if let id = connection.id, let store, let sessionID {
                try store.bindCodexDevice(id: id, session: sessionID, origin: origin)
            }
            updateStep("launch", state: .done, detail: "已启动")
            key = ""
            close()
        } catch {
            let failure = error
            do {
                try backup?.restore()
            } catch {
                updateStep(currentStepId, state: .failed, detail: error.localizedDescription)
                failedStep = "恢复团队配置"
                status = error.localizedDescription
                return
            }
            if failure is CancellationError {
                updateStep(currentStepId, state: .cancelled, detail: "切换已取消")
                status = "已取消切换团队 Codex。"
            } else {
                updateStep(currentStepId, state: .failed, detail: failure.localizedDescription)
                failedStep = steps.first(where: { $0.id == currentStepId })?.title
                status = failure.localizedDescription
            }
        }
    }

    @MainActor private func launch(_ app: URL, history: CodexHistory, home: URL, key: String, target: UUID?) async throws {
        try checkSession()
        let target = target?.uuidString.lowercased() ?? "new"
        let configuration = NSWorkspace.OpenConfiguration()
        configuration.createsNewApplicationInstance = true
        configuration.environment = history.launchEnvironment(home: home, key: key)
        configuration.arguments = ["--user-data-dir=" + home.appendingPathComponent("desktop").path,
                                   "codex://threads/" + target]
        let existingPIDs = Set(NSWorkspace.shared.runningApplications.map(\.processIdentifier))
        let started = try await NSWorkspace.shared.openApplication(at: app, configuration: configuration)
        do {
            try checkSession()
            guard !existingPIDs.contains(started.processIdentifier) else { throw CodexIdentity.QuitFailure.refused }
            guard !started.isTerminated else { throw CodexHistory.Failure.launch }
        } catch {
            if !existingPIDs.contains(started.processIdentifier) { _ = started.terminate() }
            throw error
        }
    }
}
