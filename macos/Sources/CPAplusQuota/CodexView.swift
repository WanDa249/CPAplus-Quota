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
    var confirmQuit: () -> Bool = { true }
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
    @State private var checkingDesktop = true
    @State private var desktopIssue: CodexIdentity.DesktopFailure?
    @State private var showHistory = false
    @State private var scanning = false
    @State private var loaded = false
    @State private var scanError = ""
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

    static func preview(store: QuotaStore) -> CodexView {
        var view = CodexView(origin: "https://team.example.invalid", store: store, close: {})
        view._checkingDesktop = State(initialValue: false)
        view._deviceOptions = State(initialValue: [.init(id: 1, name: "MacBook Pro", createsDevice: false)])
        view._selectedOptionID = State(initialValue: 1)
        return view
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack(alignment: .center, spacing: 12) {
                SwitchboxBrandMark(size: 34)
                VStack(alignment: .leading, spacing: 2) {
                    Text("团队 Codex").font(.title3.bold())
                    Text(URL(string: origin)?.host ?? origin).font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
                if !checkingDesktop && desktopIssue == nil && !busy {
                    HStack(spacing: 4) {
                        Image(systemName: "checkmark.seal.fill")
                        Text("桌面应用已验证")
                    }
                    .font(.caption2.weight(.medium))
                    .foregroundStyle(AtelierTheme.BannerTone.info.text)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 4)
                    .background(AtelierTheme.BannerTone.info.fill)
                    .clipShape(Capsule())
                }
            }

            if checkingDesktop {
                AtelierCard(accented: false) {
                    HStack(spacing: 8) {
                        ProgressView().controlSize(.small)
                        Text("正在检查桌面应用…").font(.callout).foregroundStyle(.secondary)
                    }
                }
            } else if let issue = desktopIssue {
                AtelierCard(accented: false) {
                    Label(issue == .missing ? "请先安装桌面应用" : "需要检查桌面应用", systemImage: "macwindow")
                        .font(.headline)
                    Text(issue.localizedDescription).fixedSize(horizontal: false, vertical: true)
                    Link("查看官方下载页面", destination: URL(string: "https://developers.openai.com/codex/app/")!)
                }
            } else if busy {
                AtelierCard(accented: true) {
                    ForEach(steps) { step in
                        HStack(spacing: 10) {
                            stepIcon(step.state)
                            Text(step.title).foregroundStyle(step.state == .pending ? Color.secondary : Color.primary)
                        }
                    }
                }
            } else {
                devicePicker
                historyPicker
                if !status.isEmpty {
                    AtelierBanner(text: status, tone: failedStep != nil ? .danger : .info)
                }
            }
            Divider().opacity(0.6)
            actions
        }
        .padding(.top, 26)
        .padding(.horizontal, 18)
        .padding(.bottom, 16)
        .frame(width: 480)
        .fixedSize(horizontal: false, vertical: true)
        .background(NativeMacSurface(material: .windowBackground))
        .tint(AtelierTheme.accentControl)
        .task { if checkingDesktop { await initialLoad() } }
        .onDisappear { activeTask?.cancel() }
    }

    @ViewBuilder private var devicePicker: some View {
        if store?.memberMode == true {
            AtelierCard(accented: true) {
                if loadingDevices {
                    HStack(spacing: 8) {
                        ProgressView().controlSize(.small)
                        Text("正在查找团队设备…").font(.caption).foregroundStyle(.secondary)
                    }
                } else if !deviceOptions.isEmpty {
                    HStack(alignment: .center, spacing: 12) {
                        Text("团队设备")
                            .font(.subheadline.weight(.medium))
                        Spacer(minLength: 8)
                        Picker("团队设备", selection: Binding(
                            get: { selectedOption?.id ?? 0 },
                            set: { selectedOptionID = $0 }
                        )) {
                            Text("请选择此 Mac 的设备").tag(0)
                            ForEach(deviceOptions) { opt in
                                Text(opt.createsDevice ? "新建设备 · \(opt.name)" : opt.name).tag(opt.id)
                            }
                        }
                        .labelsHidden()
                        .frame(minWidth: 190, maxWidth: 250)
                        .disabled(!key.isEmpty)
                    }
                } else {
                    Text("未发现可用的自动绑定设备，可在下方手动粘贴 GPT 分组密钥，或刷新重试。")
                        .font(.caption).foregroundStyle(.secondary)
                }
                Divider()
                DisclosureGroup("手动输入密钥", isExpanded: $manualKeyExpanded) {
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
                .foregroundStyle(.secondary)
                .onChange(of: manualKeyExpanded) { expanded in
                    if !expanded { key = "" }
                }
            }
        } else {
            AtelierCard(accented: true) {
                SecureField("团队 GPT 分组密钥", text: $key).textFieldStyle(.roundedBorder).disabled(busy)
                if let address = URL(string: origin + "/keys") {
                    Link("在团队网页查看 API 密钥", destination: address)
                        .font(.caption)
                        .foregroundStyle(AtelierTheme.accent)
                }
            }
        }
    }

    private var historyPicker: some View {
        AtelierCard(accented: false) {
            VStack(alignment: .leading, spacing: 10) {
                HStack {
                    Text("启动方式").font(.subheadline.weight(.medium))
                    Spacer(minLength: 8)
                    Picker("启动方式", selection: $showHistory) {
                        Text("新建对话").tag(false)
                        Text("导入旧聊天").tag(true)
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    .frame(width: 210)
                }
                if showHistory {
                    VStack(alignment: .leading, spacing: 8) {
                        if scanning {
                            HStack(spacing: 8) {
                                ProgressView().controlSize(.small)
                                Text("正在读取本机聊天…").font(.caption).foregroundStyle(.secondary)
                            }
                        } else if !scanError.isEmpty || chats.isEmpty {
                            Text(scanError.isEmpty ? "这台 Mac 暂无可导入的聊天，可以直接新建对话。" : scanError)
                                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                        } else {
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
                            }.frame(height: 134)
                            Text("续聊时，所选聊天记录会随请求发送给团队服务。")
                                .font(.caption).foregroundStyle(.secondary)
                        }
                    }
                    .task { if !loaded { await scan() } }
                } else {
                    HStack(alignment: .top, spacing: 8) {
                        Image(systemName: "sparkles")
                            .font(.subheadline)
                            .foregroundStyle(AtelierTheme.accent)
                            .padding(.top, 1)
                        VStack(alignment: .leading, spacing: 2) {
                            Text("独立团队空间").font(.callout.weight(.medium))
                            Text("启动全新团队会话，不读取也不修改本机个人聊天记录。")
                                .font(.caption).foregroundStyle(.secondary)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                }
                if !legacyHomes.isEmpty {
                    Divider()
                    VStack(alignment: .leading, spacing: 4) {
                        Text("旧版团队聊天仍在本机。旧版目录未记录成员归属，当前向导使用此账号的独立目录。")
                            .font(.caption).foregroundStyle(.secondary)
                        Button("在访达中查看旧版团队目录") {
                            NSWorkspace.shared.activateFileViewerSelecting(legacyHomes)
                        }
                        .controlSize(.small)
                    }
                }
            }
        }
        .onChange(of: showHistory) { enabled in
            if !enabled { selected.removeAll() }
            status = ""
            failedStep = nil
        }
    }

    private var actions: some View {
        HStack(spacing: 10) {
            if busy {
                Spacer()
                Button("取消切换") { activeTask?.cancel() }.keyboardShortcut(.cancelAction)
            } else {
                if failedStep != nil {
                    Button(copied ? "已复制" : "复制诊断") {
                        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.1.16"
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
                } else if !checkingDesktop && desktopIssue == nil {
                    Button("刷新") { Task { await initialLoad() } }.disabled(loadingDevices || scanning)
                }
                Spacer()
                if imported != nil || canReopenOfficial {
                    Menu("更多") {
                        if let imported {
                            Button("打开已导入聊天") {
                                activeTask = Task { await open(reopening: imported) }
                            }.disabled(!hasKeyOrDevice || desktopIssue != nil || checkingDesktop)
                        }
                        if canReopenOfficial, let openOfficial {
                            Button("打开个人 Codex", action: openOfficial)
                        }
                    }.fixedSize()
                }
                Button("关闭", action: close).keyboardShortcut(.cancelAction)
                if desktopIssue != nil {
                    Button("重新检测") { Task { await initialLoad() } }
                        .buttonStyle(AtelierPrimaryButton()).keyboardShortcut(.defaultAction)
                } else {
                    Button(selected.isEmpty ? "新建团队对话" : "导入并续聊（\(selected.count) 条）") {
                        activeTask = Task { await open() }
                    }
                    .buttonStyle(AtelierPrimaryButton())
                    .keyboardShortcut(.defaultAction)
                    .disabled(checkingDesktop || !hasKeyOrDevice || loadingDevices)
                }
            }
        }
        .frame(maxWidth: .infinity)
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

    private func makeHistory(cli: URL, memberID: Int? = nil) throws -> CodexHistory {
        let path = ProcessInfo.processInfo.environment["CODEX_HOME"]
        let personal = path.flatMap { $0.hasPrefix("/") ? URL(fileURLWithPath: $0, isDirectory: true) : nil }
            ?? FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".codex", isDirectory: true)
        return CodexHistory(personal: personal, cli: cli, origin: try Endpoint.normalize(origin), memberID: memberID)
    }

    @MainActor private func initialLoad() async {
        checkingDesktop = true
        desktopIssue = nil
        failedStep = nil
        status = ""
        loaded = false
        do {
            let app = try await CodexIdentity.verifiedDesktop()
            let cli = try CodexIdentity.bundledCLI(in: app)
            try checkSession()
            if store?.memberMode == true { legacyHomes = try makeHistory(cli: cli).legacyHomes }
        } catch let issue as CodexIdentity.DesktopFailure {
            desktopIssue = issue
            checkingDesktop = false
            return
        } catch is CancellationError {
            checkingDesktop = false
            return
        } catch {
            checkingDesktop = false
            status = error.localizedDescription
            return
        }
        checkingDesktop = false
        await loadDeviceOptions()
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
        guard !scanning else { return }
        scanning = true
        scanError = ""
        defer { scanning = false }
        do {
            try checkSession()
            let app = try await CodexIdentity.verifiedDesktop()
            let history = try makeHistory(cli: CodexIdentity.bundledCLI(in: app))
            try checkSession()
            let found = try await Task.detached { try history.chats() }.value
            try checkSession()
            chats = found
            selected.formIntersection(found.map(\.id))
            loaded = true
        } catch is CancellationError {
            return
        } catch {
            chats = []
            selected.removeAll()
            scanError = "无法读取旧聊天。你仍可新建对话，或点「刷新」重试。"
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
        let choices = showHistory && reopening == nil ? chats.filter { selected.contains($0.id) } : []
        busy = true
        failedStep = nil
        copied = false
        canReopenOfficial = false
        status = ""
        logs.removeAll()
        steps = [
            PipelineStep(id: "desktop", title: "检查桌面应用"),
            PipelineStep(id: "key", title: "连接团队设备并获取模型"),
            PipelineStep(id: "quit", title: "检查已有 Codex 窗口"),
            PipelineStep(id: "config", title: choices.isEmpty ? "写入团队配置" : "写入配置并导入 \(choices.count) 条聊天"),
            PipelineStep(id: "launch", title: "启动团队 Codex Desktop")
        ]
        var currentStepId = "desktop"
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
            updateStep("desktop", state: .active)
            let app = try await CodexIdentity.verifiedDesktop()
            let cli = try CodexIdentity.bundledCLI(in: app)
            try checkSession()
            updateStep("desktop", state: .done)
            currentStepId = "key"
            updateStep("key", state: .active, detail: "检查设备密钥和可用模型")
            let memberID: Int?
            if let store, store.memberMode {
                guard let sessionID else { throw APIError.unauthorized }
                memberID = try await store.codexMemberID(session: sessionID, origin: origin)
            } else {
                memberID = nil
            }
            let connection = try await resolveActiveKey()
            let history = try makeHistory(cli: cli, memberID: memberID)
            let home = choices.isEmpty && reopening == nil ? history.clean : history.team
            let configuration = try await history.prepareConfiguration(home: home, origin: origin, key: connection.key)
            try checkSession()
            updateStep("key", state: .done, detail: "设备密钥、模型目录和官方 Codex 已校验")

            currentStepId = "quit"
            updateStep("quit", state: .active, detail: "请求运行中的旧 Codex 正常退出")
            try await CodexIdentity.requestGracefulQuitOfRunningCodex {
                guard confirmQuit() else { return false }
                canReopenOfficial = true
                return true
            }
            try checkSession()
            updateStep("quit", state: .done, detail: "旧窗口已退出")

            currentStepId = "config"
            updateStep("config", state: .active, detail: "在独立目录写入团队配置")
            backup = try configuration.install()
            var importedIDs: [UUID] = []
            if !choices.isEmpty {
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
                importedIDs = result.imported
            }
            try checkSession()
            updateStep("config", state: .done, detail: choices.isEmpty ? "团队配置已写入" : "已导入 \(importedIDs.count) 条聊天")

            currentStepId = "launch"
            updateStep("launch", state: .active, detail: "拉起团队 Codex 桌面应用")
            try await launch(app, history: history, home: home, key: connection.key, target: reopening ?? importedIDs.first)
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
            if let issue = failure as? CodexIdentity.DesktopFailure {
                desktopIssue = issue
                currentStepId = "desktop"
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
