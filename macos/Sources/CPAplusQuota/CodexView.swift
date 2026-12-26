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
    var continueInOfficial: ((URL, UUID) async throws -> Void)? = nil
    var preselectedDeviceID: Int? = nil
    var confirmQuit: () -> Bool = { true }
    let close: () -> Void

    @State private var chats: [CodexHistory.Chat] = []
    @State private var memberChatHomes: [UUID: URL] = [:]
    @State private var memberHistoryUnavailable = false
    @State private var reloadHistory = UUID()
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
    @State private var legacySource: URL?
    @State private var steps: [PipelineStep] = []
    @State private var logs: [String] = []
    @State private var activeTask: Task<Void, Never>?
    @State private var canReopenOfficial = false
    @State private var noUsableModels = false

    private var visible: [CodexHistory.Chat] {
        let query = search.trimmingCharacters(in: .whitespacesAndNewlines)
        return query.isEmpty ? chats : chats.filter {
            $0.title.localizedCaseInsensitiveContains(query) || $0.project.localizedCaseInsensitiveContains(query)
        }
    }

    private var isCpaMode: Bool { store != nil && store?.memberMode == false }
    private var proxyLabel: String { isCpaMode ? "CPA Codex" : "团队 Codex" }
    private var usesSharedHistory: Bool { store?.memberMode == true || isCpaMode }

    private var selectedOption: MemberAPI.CodexDeviceOption? {
        guard let selectedOptionID else { return nil }
        return deviceOptions.first(where: { $0.id == selectedOptionID })
    }

    private var hasKeyOrDevice: Bool {
        !key.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ||
            selectedOption != nil ||
            (isCpaMode && store?.configured == true)
    }

    static func preview(store: QuotaStore) -> CodexView {
        var view = CodexView(origin: "https://sub2.ecanda.top", store: store, close: {})
        view._checkingDesktop = State(initialValue: false)
        view._deviceOptions = State(initialValue: [.init(id: 1, name: "MacBook Pro #15", createsDevice: false)])
        view._selectedOptionID = State(initialValue: 1)
        return view
    }

    static func previewBusy(store: QuotaStore) -> CodexView {
        var view = CodexView(origin: "https://sub2.ecanda.top", store: store, close: {})
        view._checkingDesktop = State(initialValue: false)
        view._busy = State(initialValue: true)
        view._steps = State(initialValue: [
            PipelineStep(id: "desktop", title: "检查桌面应用", state: .done, detail: "官方 OpenAI 签名已验证"),
            PipelineStep(id: "key", title: "连接团队设备并获取模型", state: .done, detail: "设备密钥与模型目录已校验"),
            PipelineStep(id: "quit", title: "检查已有 Codex 窗口", state: .active, detail: "等待运行中的旧 Codex 正常退出…"),
            PipelineStep(id: "config", title: "写入团队配置", state: .pending),
            PipelineStep(id: "launch", title: "启动团队 Codex Desktop", state: .pending)
        ])
        return view
    }

    static func previewHistory(store: QuotaStore) -> CodexView {
        let firstID = UUID(uuidString: "11111111-2222-3333-4444-555555555555") ?? UUID()
        let secondID = UUID(uuidString: "66666666-7777-8888-9999-aaaaaaaaaaaa") ?? UUID()
        let thirdID = UUID(uuidString: "bbbbbbbb-cccc-dddd-eeee-ffffffffffff") ?? UUID()
        let now = Date()
        var view = CodexView(origin: "https://sub2.ecanda.top", store: store, close: {})
        view._checkingDesktop = State(initialValue: false)
        view._deviceOptions = State(initialValue: [.init(id: 1, name: "MacBook Pro #15", createsDevice: false)])
        view._selectedOptionID = State(initialValue: 1)
        view._showHistory = State(initialValue: true)
        view._loaded = State(initialValue: true)
        view._chats = State(initialValue: [
            CodexHistory.Chat(id: firstID, title: "重构 macOS 额度助手界面布局", path: URL(fileURLWithPath: "/tmp/1"), project: "/Users/dev/Projects/sub2-plus", updatedAt: now.addingTimeInterval(-900)),
            CodexHistory.Chat(id: secondID, title: "排查 OpenAI 5 小时限额 429 返回文案", path: URL(fileURLWithPath: "/tmp/2"), project: "/Users/dev/Projects/sub2-backend", updatedAt: now.addingTimeInterval(-7200)),
            CodexHistory.Chat(id: thirdID, title: "编写 SwiftUI 原生组件单元测试", path: URL(fileURLWithPath: "/tmp/3"), project: "/Users/dev/Projects/CPAplus-Quota", updatedAt: now.addingTimeInterval(-86400))
        ])
        view._selected = State(initialValue: [firstID])
        return view
    }

    static func previewMissingDesktop(store: QuotaStore) -> CodexView {
        var view = CodexView(origin: "https://sub2.ecanda.top", store: store, close: {})
        view._checkingDesktop = State(initialValue: false)
        view._desktopIssue = State(initialValue: .missing)
        return view
    }

    private var completedStepCount: Int {
        steps.filter { $0.state == .done }.count
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack(alignment: .center, spacing: 12) {
                if isCpaMode {
                    MacHeroIconBadge(systemName: "gauge.with.dots.needle.50percent", color: AtelierTheme.accentControl, size: 34)
                } else {
                    SwitchboxBrandMark(size: 34)
                }
                VStack(alignment: .leading, spacing: 2) {
                    Text(proxyLabel).font(.title3.weight(.semibold))
                    Text(URL(string: origin)?.host ?? origin).font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
                headerStatusBadge
            }

            if checkingDesktop {
                checkingDesktopCard
            } else if let issue = desktopIssue {
                desktopIssueCard(issue)
            } else if busy {
                pipelineCard
            } else {
                devicePicker
                historyPicker
                if !status.isEmpty {
                    AtelierBanner(text: status, tone: failedStep != nil ? .danger : .info)
                }
            }

            MacHairlineDivider()
            actions
        }
        .padding(.top, 28)
        .padding(.horizontal, 18)
        .padding(.bottom, 16)
        .frame(minWidth: 492, idealWidth: 540, maxWidth: .infinity)
        .fixedSize(horizontal: false, vertical: true)
        .background(NativeMacSurface(material: .windowBackground))
        .tint(AtelierTheme.accentControl)
        .task { if checkingDesktop { await initialLoad() } }
        .onDisappear { activeTask?.cancel() }
    }

    @ViewBuilder
    private var headerStatusBadge: some View {
        if checkingDesktop {
            HStack(spacing: 5) {
                ProgressView().controlSize(.mini).scaleEffect(0.85)
                Text("正在检测")
            }
            .font(.caption2.weight(.medium))
            .foregroundStyle(.secondary)
            .padding(.horizontal, 8)
            .padding(.vertical, 4)
            .background(Color.primary.opacity(0.06))
            .clipShape(Capsule())
        } else if desktopIssue != nil {
            HStack(spacing: 4) {
                Image(systemName: "exclamationmark.triangle.fill")
                Text("需要处理")
            }
            .font(.caption2.weight(.medium))
            .foregroundStyle(AtelierTheme.BannerTone.warning.text)
            .padding(.horizontal, 8)
            .padding(.vertical, 4)
            .background(AtelierTheme.BannerTone.warning.fill)
            .clipShape(Capsule())
        } else if busy {
            HStack(spacing: 5) {
                ProgressView().controlSize(.mini).scaleEffect(0.85)
                Text("切换中")
            }
            .font(.caption2.weight(.medium))
            .foregroundStyle(AtelierTheme.BannerTone.info.text)
            .padding(.horizontal, 8)
            .padding(.vertical, 4)
            .background(AtelierTheme.BannerTone.info.fill)
            .clipShape(Capsule())
        } else {
            let mode = store?.codexRunMode ?? .stopped
            let isTeam = mode == .team
            let label = mode == .team ? "\(proxyLabel)运行中" : (mode == .official ? "个人 Codex 运行中" : "桌面应用已验证")
            let icon = mode == .stopped ? "checkmark.seal.fill" : "circle.fill"
            HStack(spacing: 4) {
                Image(systemName: icon)
                    .font(mode == .stopped ? .caption2.weight(.medium) : .system(size: 6.5))
                    .foregroundStyle(isTeam ? AtelierTheme.accent : (mode == .official ? Color(nsColor: .systemOrange) : AtelierTheme.BannerTone.info.text))
                Text(label)
            }
            .font(.caption2.weight(.medium))
            .foregroundStyle(mode == .official ? .secondary : AtelierTheme.BannerTone.info.text)
            .padding(.horizontal, 8)
            .padding(.vertical, 4)
            .background(mode == .official ? Color.primary.opacity(0.06) : AtelierTheme.BannerTone.info.fill)
            .clipShape(Capsule())
        }
    }

    private var checkingDesktopCard: some View {
        AtelierCard(accented: false, spacing: 10, padding: 24) {
            VStack(spacing: 10) {
                ProgressView().controlSize(.regular)
                Text("正在检查官方 Codex 桌面应用…")
                    .font(.headline)
                Text("校验应用标识、OpenAI 代码签名与内置 CLI 组件")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
            }
            .frame(maxWidth: .infinity)
        }
    }

    private func desktopIssueCard(_ issue: CodexIdentity.DesktopFailure) -> some View {
        AtelierCard(accented: false, spacing: 12, padding: 18) {
            HStack(alignment: .top, spacing: 14) {
                MacHeroIconBadge(
                    systemName: issue == .missing ? "arrow.down.app.fill" : "exclamationmark.shield.fill",
                    color: issue == .missing ? Color(nsColor: .systemBlue) : AtelierTheme.warning,
                    size: 40
                )
                VStack(alignment: .leading, spacing: 6) {
                    Text(issue == .missing ? "请先安装官方 Codex 桌面应用" : "需要检查官方 Codex 桌面应用")
                        .font(.headline)
                    Text(issue.localizedDescription)
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    let mirrorURL = (!isCpaMode && !origin.isEmpty) ? URL(string: origin + "/mac") : nil
                    HStack(spacing: 14) {
                        if let mirrorURL {
                            Link(destination: mirrorURL) {
                                Label("前往团队镜像页下载 Codex（免梯子）", systemImage: "arrow.down.circle.fill")
                                    .font(.callout.weight(.medium))
                                    .foregroundStyle(AtelierTheme.accent)
                            }
                            Link(destination: URL(string: "https://developers.openai.com/codex/app/")!) {
                                Text("OpenAI 官网下载")
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                        } else {
                            Link(destination: URL(string: "https://developers.openai.com/codex/app/")!) {
                                Label("前往 OpenAI 官方下载页面", systemImage: "arrow.up.right.square")
                                    .font(.callout.weight(.medium))
                                    .foregroundStyle(AtelierTheme.accent)
                            }
                        }
                    }
                    .padding(.top, 2)
                }
            }
        }
    }

    private var pipelineCard: some View {
        AtelierCard(accented: true, spacing: 0, padding: 16) {
            HStack(spacing: 10) {
                MacSettingsIconBadge(systemName: "arrow.triangle.2.circlepath", color: AtelierTheme.accentControl, size: 24)
                VStack(alignment: .leading, spacing: 1) {
                    Text("正在切换到\(proxyLabel)")
                        .font(.subheadline.weight(.semibold))
                    Text("请勿强制关闭窗口，完成后将自动拉起桌面应用")
                        .font(.caption2)
                        .foregroundStyle(.secondary)
                }
                Spacer()
                Text("\(completedStepCount)/\(max(1, steps.count))")
                    .font(.caption.weight(.semibold).monospacedDigit())
                    .foregroundStyle(AtelierTheme.accent)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 3)
                    .background(AtelierTheme.BannerTone.info.fill)
                    .clipShape(Capsule())
            }
            MacHairlineDivider()
                .padding(.vertical, 12)
            VStack(alignment: .leading, spacing: 0) {
                ForEach(Array(steps.enumerated()), id: \.element.id) { index, step in
                    let isLast = index == steps.count - 1
                    HStack(alignment: .top, spacing: 11) {
                        VStack(spacing: 0) {
                            stepTimelineNode(step.state)
                            if !isLast {
                                Rectangle()
                                    .fill(step.state == .done ? AtelierTheme.accent.opacity(0.45) : Color.primary.opacity(0.12))
                                    .frame(width: 1.5)
                                    .frame(minHeight: step.detail.isEmpty ? 14 : 24)
                            }
                        }
                        .frame(width: 20)

                        VStack(alignment: .leading, spacing: 2) {
                            Text(step.title)
                                .font(.callout.weight(step.state == .active ? .semibold : .regular))
                                .foregroundStyle(step.state == .pending ? Color.secondary : Color.primary)
                            if !step.detail.isEmpty {
                                Text(step.detail)
                                    .font(.caption)
                                    .foregroundStyle(step.state == .failed ? AtelierTheme.danger : Color.secondary)
                                    .fixedSize(horizontal: false, vertical: true)
                            }
                        }
                        .padding(.top, 1)
                        .padding(.bottom, isLast ? 0 : 10)
                    }
                }
            }
        }
    }

    @ViewBuilder private var devicePicker: some View {
        if store?.memberMode == true {
            AtelierCard(accented: true, spacing: 10, padding: 14) {
                if loadingDevices {
                    HStack(spacing: 10) {
                        MacSettingsIconBadge(systemName: "laptopcomputer", color: AtelierTheme.accentControl)
                        ProgressView().controlSize(.small)
                        Text("正在查找团队设备…").font(.callout).foregroundStyle(.secondary)
                    }
                } else if !deviceOptions.isEmpty {
                    HStack(alignment: .center, spacing: 10) {
                        MacSettingsIconBadge(systemName: "laptopcomputer", color: AtelierTheme.accentControl)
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
                        .frame(minWidth: 196, maxWidth: 256)
                        .disabled(!key.isEmpty)
                    }
                } else {
                    HStack(alignment: .top, spacing: 10) {
                        MacSettingsIconBadge(systemName: "laptopcomputer", color: AtelierTheme.neutral)
                        Text("未发现可用的自动绑定设备，可在下方手动粘贴 GPT 分组密钥，或点击刷新重试。")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                MacHairlineDivider()
                DisclosureGroup(isExpanded: $manualKeyExpanded) {
                    VStack(alignment: .leading, spacing: 7) {
                        SecureField("团队 GPT 分组密钥（留空则自动使用上方绑定）", text: $key)
                            .textFieldStyle(.roundedBorder)
                            .disabled(busy)
                        if let address = URL(string: origin + "/keys") {
                            Link(destination: address) {
                                Label("在团队网页查看 API 密钥", systemImage: "arrow.up.right")
                                    .font(.caption)
                                    .foregroundStyle(AtelierTheme.accent)
                            }
                        }
                    }
                    .padding(.top, 6)
                } label: {
                    Label("手动输入密钥", systemImage: "key.horizontal")
                        .font(.caption.weight(.medium))
                        .foregroundStyle(.secondary)
                }
                .onChange(of: manualKeyExpanded) { expanded in
                    if !expanded { key = "" }
                }
            }
        } else if isCpaMode {
            AtelierCard(accented: true, spacing: 10, padding: 14) {
                HStack(spacing: 10) {
                    MacSettingsIconBadge(systemName: "key.fill", color: AtelierTheme.accentControl)
                    VStack(alignment: .leading, spacing: 2) {
                        Text("已连接 CPA 服务").font(.subheadline.weight(.medium))
                        Text("自动使用已保存的 CPA 密钥并动态拉取模型，个人官方配置保持不变。")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                MacHairlineDivider()
                DisclosureGroup(isExpanded: $manualKeyExpanded) {
                    SecureField("临时 CPA API Key（留空则使用已保存密钥）", text: $key)
                        .textFieldStyle(.roundedBorder)
                        .disabled(busy)
                        .padding(.top, 6)
                } label: {
                    Label("手动覆盖密钥", systemImage: "key.horizontal")
                        .font(.caption.weight(.medium))
                        .foregroundStyle(.secondary)
                }
                .onChange(of: manualKeyExpanded) { expanded in
                    if !expanded { key = "" }
                }
            }
        } else {
            AtelierCard(accented: true, spacing: 8, padding: 14) {
                HStack(spacing: 10) {
                    MacSettingsIconBadge(systemName: "key.fill", color: AtelierTheme.accentControl)
                    Text("团队 GPT 分组密钥").font(.subheadline.weight(.medium))
                }
                SecureField("粘贴团队 GPT 分组密钥", text: $key).textFieldStyle(.roundedBorder).disabled(busy)
                if let address = URL(string: origin + "/keys") {
                    Link(destination: address) {
                        Label("在团队网页查看 API 密钥", systemImage: "arrow.up.right")
                            .font(.caption)
                            .foregroundStyle(AtelierTheme.accent)
                    }
                }
            }
        }
    }

    private var historyPicker: some View {
        AtelierCard(accented: false, spacing: 12, padding: 14) {
            VStack(alignment: .leading, spacing: 11) {
                HStack(spacing: 10) {
                    MacSettingsIconBadge(
                        systemName: showHistory ? "clock.arrow.circlepath" : "sparkles",
                        color: showHistory ? Color(nsColor: .systemIndigo) : AtelierTheme.accentControl
                    )
                    Text("启动方式").font(.subheadline.weight(.medium))
                    Spacer(minLength: 8)
                    Picker("启动方式", selection: $showHistory) {
                        Text("新建对话").tag(false)
                        Text("历史聊天").tag(true)
                    }
                    .pickerStyle(.segmented)
                    .disabled(scanning || busy || checkingDesktop || loadingDevices)
                    .labelsHidden()
                    .frame(width: 214)
                }
                if showHistory {
                    VStack(alignment: .leading, spacing: 9) {
                        if !legacyHomes.isEmpty {
                            Picker("聊天来源", selection: Binding(get: { legacySource }, set: { source in
                                selected.removeAll()
                                chats = []
                                memberChatHomes = [:]
                                search = ""
                                loaded = false
                                legacySource = source
                                reloadHistory = UUID()
                            })) {
                                Text("聊天记录").tag(Optional<URL>.none)
                                ForEach(legacyHomes, id: \.self) { home in
                                    Text(home.lastPathComponent == "clean" ? "恢复旧版新建对话" : "恢复旧版导入记录")
                                        .tag(Optional(home))
                                }
                            }
                            .disabled(scanning || busy)
                        }
                        if memberHistoryUnavailable && legacySource == nil {
                            Text("暂时无法验证旧会话归属，已显示共用的本机聊天记录。")
                                .font(.caption).foregroundStyle(.secondary)
                        }
                        if scanning {
                            HStack(spacing: 8) {
                                ProgressView().controlSize(.small)
                                Text("正在扫描本机 Codex 聊天记录…").font(.callout).foregroundStyle(.secondary)
                            }
                            .frame(maxWidth: .infinity, alignment: .center)
                            .padding(.vertical, 18)
                        } else if !scanError.isEmpty || chats.isEmpty {
                            HStack(spacing: 10) {
                                Image(systemName: scanError.isEmpty ? "tray" : "exclamationmark.triangle")
                                    .font(.title3)
                                    .foregroundStyle(scanError.isEmpty ? Color.secondary : AtelierTheme.warning)
                                Text(scanError.isEmpty ? "当前来源没有找到聊天，可以切换来源或新建对话。" : scanError)
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                                    .fixedSize(horizontal: false, vertical: true)
                            }
                            .padding(10)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .background(Color.primary.opacity(0.035))
                            .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
                        } else {
                            MacSearchField(placeholder: "搜索聊天标题或项目目录", text: $search, disabled: busy)
                            HStack(spacing: 8) {
                                Text(usesSharedHistory
                                     ? (selected.isEmpty ? "请选择 1 条聊天（共 \(visible.count) 条）" : "已选 1 条（共 \(visible.count) 条）")
                                     : "已选 \(selected.count) / \(visible.count)")
                                    .font(.caption2.weight(.medium).monospacedDigit())
                                    .foregroundStyle(selected.isEmpty ? Color.secondary : AtelierTheme.accent)
                                    .padding(.horizontal, 7.5)
                                    .padding(.vertical, 2.5)
                                    .background(selected.isEmpty ? Color.primary.opacity(0.055) : AtelierTheme.BannerTone.info.fill)
                                    .clipShape(Capsule())
                                Spacer()
                                if !usesSharedHistory {
                                    Button("全选结果") { selected.formUnion(visible.map(\.id)) }
                                        .font(.caption)
                                        .buttonStyle(MacHoverMenuButtonStyle())
                                        .disabled(visible.isEmpty || busy)
                                }
                                Button("清空") { selected.removeAll() }
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                                    .buttonStyle(MacHoverMenuButtonStyle())
                                    .disabled(selected.isEmpty || busy)
                            }

                            ScrollView(.vertical, showsIndicators: true) {
                                LazyVStack(spacing: 0) {
                                    ForEach(Array(visible.enumerated()), id: \.element.id) { index, chat in
                                        let isSelected = selected.contains(chat.id)
                                        MacSelectableRow(selected: isSelected, disabled: busy) {
                                            if isSelected {
                                                selected.remove(chat.id)
                                            } else if usesSharedHistory {
                                                selected = [chat.id]
                                            } else {
                                                selected.insert(chat.id)
                                            }
                                        } content: {
                                            HStack(alignment: .top, spacing: 9) {
                                                Image(systemName: usesSharedHistory
                                                      ? (isSelected ? "checkmark.circle.fill" : "circle")
                                                      : (isSelected ? "checkmark.square.fill" : "square"))
                                                    .font(.system(size: 14, weight: .medium))
                                                    .foregroundStyle(isSelected ? AtelierTheme.accentControl : Color.secondary.opacity(0.65))
                                                    .padding(.top, 1)
                                                VStack(alignment: .leading, spacing: 2.5) {
                                                    HStack(alignment: .firstTextBaseline, spacing: 8) {
                                                        Text(chat.title)
                                                            .font(.callout.weight(isSelected ? .medium : .regular))
                                                            .foregroundStyle(.primary)
                                                            .lineLimit(1)
                                                        Spacer(minLength: 4)
                                                        if let updatedAt = chat.updatedAt {
                                                            Text(updatedAt.formatted(date: .abbreviated, time: .shortened))
                                                                .font(.caption2.monospacedDigit())
                                                                .foregroundStyle(.secondary)
                                                        }
                                                    }
                                                    if !chat.project.isEmpty {
                                                        HStack(spacing: 4) {
                                                            Image(systemName: "folder")
                                                                .font(.system(size: 10))
                                                                .foregroundStyle(.secondary)
                                                            Text(chat.project)
                                                                .font(.caption2)
                                                                .foregroundStyle(.secondary)
                                                                .lineLimit(1)
                                                                .truncationMode(.middle)
                                                        }
                                                    }
                                                }
                                            }
                                        }
                                        if index < visible.count - 1 {
                                            MacHairlineDivider().padding(.leading, 32)
                                        }
                                    }
                                }
                            }
                            .frame(height: 232)
                            .background(Color.primary.opacity(0.025))
                            .clipShape(RoundedRectangle(cornerRadius: 8.5, style: .continuous))
                            .overlay(
                                RoundedRectangle(cornerRadius: 8.5, style: .continuous)
                                    .stroke(Color.primary.opacity(0.09), lineWidth: 0.75)
                            )

                            HStack(spacing: 5) {
                                Image(systemName: "info.circle")
                                    .font(.caption2)
                                    .foregroundStyle(.secondary)
                                Text("续聊时，所选聊天的上下文会发给当前连接的服务。")
                                    .font(.caption2)
                                    .foregroundStyle(.secondary)
                            }
                        }
                    }
                    .task(id: reloadHistory) { if !loaded && !checkingDesktop && !loadingDevices { await scan() } }
                } else {
                    HStack(alignment: .top, spacing: 10) {
                        Image(systemName: "lock.shield")
                            .font(.system(size: 14, weight: .medium))
                            .foregroundStyle(AtelierTheme.accent)
                            .padding(.top, 1.5)
                        VStack(alignment: .leading, spacing: 2.5) {
                            Text("新建对话").font(.callout.weight(.medium))
                            Text(usesSharedHistory ? "对话保存在 Codex 的本机历史中。" : "启动全新会话。")
                                .font(.caption)
                                .foregroundStyle(.secondary)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    .padding(.horizontal, 10)
                    .padding(.vertical, 8.5)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .background(Color.primary.opacity(0.035))
                    .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
                }
                if !legacyHomes.isEmpty {
                    MacHairlineDivider()
                    VStack(alignment: .leading, spacing: 5) {
                        Text("旧版目录未记录成员归属。确认源聊天属于当前账号后，可在「历史聊天」中恢复到共用的聊天记录。")
                            .font(.caption).foregroundStyle(.secondary)
                        Button {
                            NSWorkspace.shared.activateFileViewerSelecting(legacyHomes)
                        } label: {
                            Label("在访达中查看旧版团队目录", systemImage: "folder")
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
            noUsableModels = false
        }
        .onChange(of: selected) { _ in noUsableModels = false }
        .onChange(of: selectedOptionID) { _ in noUsableModels = false }
        .onChange(of: legacySource) { _ in noUsableModels = false }
    }

    private var actions: some View {
        HStack(spacing: 10) {
            if busy {
                Spacer()
                Button("取消切换") { activeTask?.cancel() }.keyboardShortcut(.cancelAction)
            } else {
                if failedStep != nil {
                    Button {
                        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.1.23"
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
                    } label: {
                        Label(copied ? "已复制诊断" : "复制诊断", systemImage: copied ? "checkmark" : "doc.on.doc")
                    }
                } else if !checkingDesktop && desktopIssue == nil {
                    Button {
                        Task { await initialLoad() }
                    } label: {
                        Label("刷新", systemImage: "arrow.clockwise")
                            .font(.callout)
                            .foregroundStyle(.secondary)
                    }
                    .buttonStyle(MacHoverMenuButtonStyle())
                    .disabled(loadingDevices || scanning)
                }
                Spacer()
                if noUsableModels && usesSharedHistory && showHistory && selected.count == 1 && continueInOfficial != nil {
                    Button("用官方连接打开") { activeTask = Task { await open(useOfficialConnection: true) } }
                        .disabled(busy || scanning)
                }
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
                    Button(selected.isEmpty ? "新建对话" :
                           (usesSharedHistory ? "继续对话" : "导入并续聊（\(selected.count) 条）")) {
                        activeTask = Task { await open() }
                    }
                    .buttonStyle(AtelierPrimaryButton())
                    .keyboardShortcut(.defaultAction)
                    .disabled(checkingDesktop || !hasKeyOrDevice || loadingDevices || scanning)
                }
            }
        }
        .frame(maxWidth: .infinity)
    }

    @ViewBuilder
    private func stepTimelineNode(_ state: StepState) -> some View {
        ZStack {
            switch state {
            case .pending:
                Circle()
                    .stroke(Color.primary.opacity(0.22), lineWidth: 1.5)
                    .frame(width: 15, height: 15)
            case .active:
                Circle()
                    .fill(AtelierTheme.BannerTone.info.fill)
                    .overlay(
                        Circle()
                            .stroke(AtelierTheme.accent.opacity(0.45), lineWidth: 1)
                    )
                    .frame(width: 20, height: 20)
                ProgressView()
                    .controlSize(.mini)
                    .scaleEffect(0.85)
            case .done:
                Image(systemName: "checkmark.circle.fill")
                    .font(.system(size: 16, weight: .medium))
                    .foregroundStyle(AtelierTheme.accent)
            case .failed:
                Image(systemName: "xmark.circle.fill")
                    .font(.system(size: 16, weight: .medium))
                    .foregroundStyle(AtelierTheme.danger)
            case .cancelled:
                Image(systemName: "minus.circle.fill")
                    .font(.system(size: 16, weight: .medium))
                    .foregroundStyle(AtelierTheme.warning)
            }
        }
        .frame(width: 20, height: 20)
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
        let environment = ProcessInfo.processInfo.environment
        let path = environment["CODEX_HOME"]
        let personal = path.flatMap { $0.hasPrefix("/") ? URL(fileURLWithPath: $0, isDirectory: true) : nil }
            ?? FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".codex", isDirectory: true)
        let sqlite = environment["CODEX_SQLITE_HOME"].flatMap { $0.hasPrefix("/") ? URL(fileURLWithPath: $0, isDirectory: true) : nil }
        return CodexHistory(personal: personal, cli: cli, origin: try Endpoint.normalize(origin),
                            memberID: memberID, personalSQLiteHome: sqlite, cpaScope: isCpaMode)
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
            if store?.memberMode == true {
                legacyHomes = try makeHistory(cli: cli).legacyHomes
                if let legacySource, !legacyHomes.contains(legacySource) {
                    self.legacySource = nil
                    chats = []
                    selected.removeAll()
                }
            }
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
        reloadHistory = UUID()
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
            let cli = try CodexIdentity.bundledCLI(in: app)
            try checkSession()
            let source = legacySource
            var memberID: Int?
            if source == nil, let store, store.memberMode, let sessionID {
                memberID = try? await store.codexMemberID(session: sessionID, origin: origin)
            }
            try checkSession()
            memberHistoryUnavailable = source == nil && store?.memberMode == true && memberID == nil
            let history = try makeHistory(cli: cli, memberID: memberID)
            let (found, memberRows) = try await Task.detached {
                if let source { return (try history.legacyChats(in: source), [CodexHistory.MemberChat]()) }
                let memberRows = try history.memberChats()
                let personal = try history.chats()
                let personalIDs = Set(personal.map(\.id))
                let displayedMember = memberRows.filter { !personalIDs.contains($0.chat.id) }
                return ((displayedMember.map(\.chat) + personal)
                    .sorted { ($0.updatedAt ?? .distantPast) > ($1.updatedAt ?? .distantPast) }, displayedMember)
            }.value
            try checkSession()
            guard source == legacySource else { return }
            memberChatHomes = Dictionary(uniqueKeysWithValues: memberRows.map { ($0.chat.id, $0.home) })
            chats = found
            selected.formIntersection(found.map(\.id))
            loaded = true
        } catch is CancellationError {
            return
        } catch {
            chats = []
            memberChatHomes = [:]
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
        if isCpaMode, let store, let sessionID {
            let saved = try store.readCpaKey(session: sessionID, origin: origin)
            return (nil, saved)
        }
        guard let store, let sessionID, let option = selectedOption else { throw APIError.invalidKey }
        let resolved = try await store.resolveCodexKey(option: option, session: sessionID, origin: origin)
        return (resolved.deviceID, resolved.key)
    }

    @MainActor private func open(reopening: UUID? = nil, useOfficialConnection: Bool = false) async {
        guard !busy else { return }
        let useShared = usesSharedHistory
        let choices = showHistory && reopening == nil ? chats.filter { selected.contains($0.id) } : []
        let sharedChat = useShared ? choices.first : nil
        guard !useOfficialConnection || (sharedChat != nil && continueInOfficial != nil) else { return }
        let existingHome = sharedChat.flatMap { memberChatHomes[$0.id] }
        let recoverySource = choices.isEmpty ? nil : legacySource
        if recoverySource != nil {
            let alert = NSAlert()
            alert.messageText = "确认旧团队聊天归属"
            alert.informativeText = "旧版目录没有成员标记。请确认所选聊天属于当前站点及成员。恢复只复制选中聊天，并保留旧目录和新版已有记录。"
            alert.addButton(withTitle: "复制并续聊")
            alert.addButton(withTitle: "取消")
            guard alert.runModal() == .alertFirstButtonReturn else { return }
        }
        busy = true
        failedStep = nil
        copied = false
        canReopenOfficial = false
        noUsableModels = false
        status = ""
        logs.removeAll()
        let isCpa = isCpaMode
        steps = [
            PipelineStep(id: "desktop", title: "检查桌面应用"),
            PipelineStep(id: "key", title: useOfficialConnection ? "确认历史归属" : (isCpa ? "校验 CPA 密钥并拉取模型" : "连接团队设备并获取模型")),
            PipelineStep(id: "quit", title: "检查已有 Codex 窗口"),
            PipelineStep(id: "config", title: choices.isEmpty ? (isCpa ? "写入 CPA 配置" : "写入团队配置") : "写入配置并导入 \(choices.count) 条聊天"),
            PipelineStep(id: "launch", title: useOfficialConnection ? "打开官方 Codex Desktop" : (isCpa ? "启动 CPA Codex Desktop" : "启动团队 Codex Desktop"))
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
            updateStep("key", state: .active, detail: isCpa ? "校验 CPA 密钥并同步 /v1/models" : "检查设备密钥和可用模型")
            let memberID: Int?
            let hasManualKey = !key.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
            if let store, store.memberMode {
                if let sessionID {
                    if hasManualKey {
                        memberID = try? await store.codexMemberID(session: sessionID, origin: origin)
                    } else {
                        memberID = try await store.codexMemberID(session: sessionID, origin: origin)
                    }
                } else if hasManualKey {
                    memberID = nil
                } else {
                    throw APIError.unauthorized
                }
            } else {
                memberID = nil
            }
            let effectiveShared = useShared && (isCpa || memberID != nil)
            let history = try makeHistory(cli: cli, memberID: memberID)
            if useShared && !isCpa && !hasManualKey && memberID == nil { throw APIError.unauthorized }
            if let existingHome {
                guard history.ownsMemberHome(existingHome) else { throw CodexHistory.Failure.history }
            }
            let home = effectiveShared ? history.shared : (choices.isEmpty && reopening == nil ? history.clean : history.team)
            if let recoverySource {
                try history.validateLegacyRecovery(from: recoverySource)
            }
            let connection: (id: Int?, key: String)?
            let configuration: CodexHistory.PreparedConfiguration?
            if useOfficialConnection {
                connection = nil
                configuration = nil
            } else {
                let resolved = try await resolveActiveKey()
                connection = resolved
                configuration = try await history.prepareConfiguration(home: home, origin: origin, key: resolved.key)
            }
            try checkSession()
            updateStep("key", state: .done, detail: useOfficialConnection ? "已核对历史归属" : "设备密钥、模型目录和官方 Codex 已校验")

            currentStepId = "quit"
            updateStep("quit", state: .active, detail: "请求运行中的旧 Codex 正常退出")
            let recorded = [history.clean, history.team, history.shared].compactMap {
                Brand.defaults.dictionary(forKey: "teamProcess:" + $0.path)
            }
            try await CodexIdentity.requestGracefulQuitOfRunningCodex(ownsWindow: { running in
                // Switching to team Codex must close ALL running Codex instances (including official)
                // so two processes never write the shared SQLite/rollouts concurrently.
                if !useOfficialConnection { return true }
                // Switching to official only closes recorded team Codex windows (tolerant launchDate match).
                guard let launchDate = running.launchDate else { return false }
                return recorded.contains {
                    guard ($0["pid"] as? Int) == Int(running.processIdentifier),
                          let saved = $0["started"] as? Date else { return false }
                    return abs(saved.timeIntervalSince(launchDate)) < 2.0
                }
            }) {
                if useOfficialConnection {
                    let alert = NSAlert()
                    alert.messageText = "用官方连接打开这条聊天？"
                    alert.informativeText = "将使用官方 Codex 登录。切换前会请求当前团队 Codex 窗口正常退出。"
                    alert.addButton(withTitle: "打开")
                    alert.addButton(withTitle: "取消")
                    return alert.runModal() == .alertFirstButtonReturn
                }
                guard confirmQuit() else { return false }
                canReopenOfficial = !Brand.memberOnly
                return true
            }
            try checkSession()
            updateStep("quit", state: .done, detail: "旧窗口已退出")

            currentStepId = "config"
            updateStep("config", state: .active, detail: useOfficialConnection ? "准备所选聊天" : "在独立目录写入团队配置")
            var pendingRecovery = 0
            if effectiveShared {
                if !useOfficialConnection { try history.prepareSharedHistory() }
                let recover = Task.detached {
                    if let chat = sharedChat, let source = recoverySource {
                        do {
                            try history.copyChatToSharedHistory(id: chat.id, from: source, confirmedLegacy: true)
                        } catch CodexHistory.Failure.officialConflict {
                            // If a previous attempt already copied this UUID without overwriting personal history,
                            // allow retrying resume directly against the existing canonical copy.
                        }
                    } else if useOfficialConnection, let chat = sharedChat, let source = existingHome {
                        do {
                            try history.copyChatToSharedHistory(id: chat.id, from: source)
                        } catch CodexHistory.Failure.officialConflict {
                            // Keep existing canonical copy and proceed to open it.
                        }
                    }
                    if useOfficialConnection || isCpa { return 0 }
                    let failed = try history.migrateVerifiedChatsToSharedHistory()
                    if let chat = sharedChat, failed.contains(chat.id) {
                        throw CodexHistory.Failure.selectedChatRecovery
                    }
                    return failed.count
                }
                pendingRecovery = try await withTaskCancellationHandler(operation: { try await recover.value }, onCancel: { recover.cancel() })
                try checkSession()
            }
            backup = try configuration?.install()
            var importedIDs: [UUID] = []
            if !effectiveShared && !choices.isEmpty, let connection {
                let importTask = Task.detached { try history.importChats(choices, key: connection.key, legacyHome: recoverySource) }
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
            let sharedDetail = pendingRecovery == 0 ? "共用聊天记录已就绪" :
                "共用历史已就绪，\(pendingRecovery) 条待恢复的旧记录已保留"
            updateStep("config", state: .done, detail: effectiveShared ? sharedDetail :
                (choices.isEmpty ? "团队配置已写入" : "已导入 \(importedIDs.count) 条聊天"))

            currentStepId = "launch"
            updateStep("launch", state: .active, detail: useOfficialConnection ? "用官方连接打开所选聊天" : "拉起团队 Codex 桌面应用")
            if let connection {
                try await launch(app, history: history, home: home, key: connection.key,
                                 target: reopening ?? sharedChat?.id ?? importedIDs.first)
            } else if let sharedChat, let continueInOfficial {
                try await continueInOfficial(app, sharedChat.id)
            }
            backup = nil
            updateStep("launch", state: .done, detail: "已启动")
            if let id = connection?.id, let store, let sessionID {
                try? store.bindCodexDevice(id: id, session: sessionID, origin: origin)
            }
            key = ""
            close()
        } catch {
            let failure = error
            if let diag = CodexHistory.takeLastDiagnostic() {
                appendLog("detail", diag)
            }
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
            if let issue = failure as? CodexHistory.Failure {
                switch issue {
                case .noUsableModels, .budgetExhausted, .keyBudgetExhausted, .permissionDenied:
                    noUsableModels = true
                default:
                    break
                }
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
            if !Brand.isFixture, let startedAt = started.launchDate {
                Brand.defaults.set(["pid": Int(started.processIdentifier), "started": startedAt],
                                   forKey: "teamProcess:" + home.path)
            }
            store?.codexRunMode = .team
            store?.codexRunning = true
        } catch {
            if !existingPIDs.contains(started.processIdentifier) { _ = started.terminate() }
            throw error
        }
    }
}
