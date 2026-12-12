import SwiftUI
import ServiceManagement
import QuotaCore

func localTime(_ value: String?) -> String {
    guard let date = parseDate(value) else { return "未知" }
    return date.formatted(date: .abbreviated, time: .shortened)
}

struct QuotaDetail: View {
    @ObservedObject var store: QuotaStore
    let openSettings: () -> Void
    var openCodex: () -> Void = {}
    var openOfficialCodex: () -> Void = {}
    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack(spacing: 8) {
                SwitchboxBrandMark(size: 20)
                Text(store.memberMode ? "Switchbox 额度" : "CPAplus 额度").font(.headline)
                Spacer()
                ProgressView().controlSize(.small).frame(width: 16, height: 16)
                    .opacity(store.acting ? 1 : 0).accessibilityHidden(!store.acting)
                Button(action: openSettings) { Image(systemName: "gearshape") }
                    .buttonStyle(.borderless)
                    .foregroundStyle(.secondary)
                    .help("设置")
            }
            ScrollView {
                VStack(alignment: .leading, spacing: 12) {
                    if store.memberMode {
                        AtelierCard(accented: true) {
                            if let balance = store.memberBalance, let percent = balance.remainingPercent {
                                HStack(alignment: .firstTextBaseline) {
                                    Text("团队周期额度").font(.subheadline.weight(.semibold))
                                    Spacer()
                                    Text("\(balance.available.formatted(.number)) / \(balance.limit.formatted(.number))")
                                        .font(.caption.monospacedDigit())
                                        .foregroundStyle(.secondary)
                                }
                                HStack(alignment: .firstTextBaseline, spacing: 6) {
                                    Text("\(percent)%")
                                        .font(.system(size: 30, weight: .bold))
                                        .monospacedDigit()
                                        .foregroundStyle(AtelierTheme.memberColor(balance: balance))
                                    Text("本周期剩余")
                                        .font(.caption)
                                        .foregroundStyle(.secondary)
                                }
                                AtelierMemberQuotaRail(balance: balance)
                                Text("下次重置 " + localTime(balance.endsAt))
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                                if balance.available <= 0 {
                                    AtelierBanner(
                                        text: balance.frozen > 0
                                            ? "本周期可用额度不足，含 \(balance.frozen.formatted(.number)) 待核对冻结。请联系团队管理员。"
                                            : "本周期可用额度不足，请联系团队管理员。",
                                        tone: .danger
                                    )
                                } else if balance.frozen > 0 {
                                    AtelierBanner(
                                        text: "有 \(balance.frozen.formatted(.number)) 内部额度单位冻结待核对。",
                                        tone: .warning
                                    )
                                }
                                if balance.reserved > 0 {
                                    AtelierBanner(
                                        text: "有请求正在结算（在途预占 \(balance.reserved.formatted(.number))）。",
                                        tone: .info
                                    )
                                }
                            } else {
                                Text(store.memberLoaded ? "本周期未分配额度。" : store.configured ? "等待额度更新。" : "请在设置中登录 Switchbox 成员账号。")
                                    .foregroundStyle(.secondary)
                                if let balance = store.memberBalance {
                                    if balance.frozen > 0 {
                                        AtelierBanner(text: "部分额度待核对（\(balance.frozen.formatted(.number))）。", tone: .warning)
                                    }
                                    if balance.reserved > 0 {
                                        AtelierBanner(text: "有请求正在结算。", tone: .info)
                                    }
                                }
                            }
                            if !store.connectionFailed, let account = store.memberBalance?.lastUpstreamAccount {
                                VStack(alignment: .leading, spacing: 2) {
                                    Text("最近一次请求使用的账号").foregroundStyle(.secondary)
                                    Text(account.label).lineLimit(1).truncationMode(.tail).help(account.label)
                                }.font(.caption)
                            }
                        }
                    } else if let account = store.account {
                        AtelierCard(accented: true) {
                            HStack(alignment: .center, spacing: 8) {
                                Text(store.label(account)).font(.headline).lineLimit(2).textSelection(.enabled)
                                Spacer(minLength: 4)
                                AtelierStatusBadge(
                                    text: account.state,
                                    tone: account.usable ? .info : (account.disabled == true ? .danger : (account.frozen == true ? .warning : nil))
                                )
                            }
                            if (store.result?.accounts.count ?? 0) > 1 {
                                Picker("查看账号", selection: Binding(get: { store.account?.alias ?? "" }, set: store.select)) {
                                    ForEach(store.result?.accounts ?? []) { Text(store.label($0)).tag($0.alias) }
                                }.controlSize(.small)
                            }
                            if store.result?.selectionSupported == true {
                                VStack(alignment: .leading, spacing: 6) {
                                    Text(store.selectionText).font(.caption).foregroundStyle(.secondary).lineLimit(2)
                                    HStack {
                                        Button(store.activity == .selecting ? "切换中…" : "优先使用并主显示") { store.preferAccount(account.alias) }.disabled(!store.canPreferAccount)
                                            .help("更改当前 API Key 的优先调用账号；同一 Key 的其他设备也会看到此选择。临时失败仍可在授权池内回退。")
                                        Button("恢复自动排序") { store.preferAccount(nil) }
                                            .disabled(!store.canChangeSelection || store.result?.selection?.mode != "manual")
                                    }.controlSize(.small)
                                }
                            }
                            if let window = account.fiveHour { quotaRow("五小时剩余", window: window, account: account) }
                            if let window = account.weekly { quotaRow("周剩余", window: window, account: account) }
                            if account.fiveHour == nil && account.weekly == nil {
                                Text("额度待更新").foregroundStyle(.secondary)
                            }
                            VStack(alignment: .leading, spacing: 4) {
                                if !account.cacheState.isEmpty {
                                    AtelierBanner(
                                        text: account.cacheState,
                                        tone: account.cacheStatus == "error" ? .danger : .warning
                                    )
                                } else if store.expired && account.stale != true {
                                    AtelierBanner(text: "缓存过期 · 非实时额度", tone: .warning)
                                }
                                Text(parseDate(account.lastSuccessAt) == nil ? "额度尚未更新" : "额度更新于 \(localTime(account.lastSuccessAt))")
                                    .font(.caption).foregroundStyle(.secondary)
                            }
                        }
                    } else {
                        AtelierCard(accented: false) {
                            Text(store.configured ? "暂无授权账号或额度缓存" : "请先设置 HTTPS 服务地址与 CPA API Key。")
                                .foregroundStyle(.secondary)
                        }
                    }
                    if !store.message.isEmpty {
                        AtelierBanner(
                            text: store.message,
                            tone: store.connectionFailed ? .danger : .info
                        )
                    }
                }.frame(maxWidth: .infinity, alignment: .leading)
            }
            Button("用 ChatGPT 登录官方 Codex", action: openOfficialCodex)
                .help("打开个人 Codex。已登录时直接进入。")
            HStack {
                if store.memberMode {
                    Button("刷新额度") { store.read(force: true) }.disabled(!store.configured || store.busy || store.memberSigningIn)
                    Button("打开团队 Codex", action: openCodex)
                        .buttonStyle(.borderedProminent)
                        .tint(AtelierTheme.accentControl)
                        .disabled(!store.configured)
                } else {
                    Button(store.activity == .refreshing ? "查询中…" : "刷新额度") { store.refresh() }.disabled(!store.canRefresh)
                }
                if Date() < store.gate.refreshAfter { Text("冷却中").font(.caption).foregroundStyle(.secondary) }
                Spacer()
                Button("退出") { NSApp.terminate(nil) }
            }.controlSize(.small)
        }
        // Stable viewport keeps controls in place during cache updates; AppKit anchors it to the menu bar.
        .padding(18)
        .frame(width: 350, height: 440)
        .background(AtelierTheme.canvas)
        .tint(AtelierTheme.accentControl)
    }
    private func quotaRow(_ title: String, window: QuotaWindow, account: QuotaAccount) -> some View {
        let usable = account.usable && account.supported == true && account.cacheStatus != "error"
        let tintColor = window.remainingPercent.map { AtelierTheme.quotaColor(percent: $0, usable: usable) } ?? AtelierTheme.neutral
        return VStack(alignment: .leading, spacing: 5) {
            HStack {
                Text(title)
                Spacer()
                Text(window.percent)
                    .monospacedDigit()
                    .fontWeight(.semibold)
                    .foregroundStyle(tintColor)
            }
            if let value = window.remainingPercent, value.isFinite, (0...100).contains(value) {
                ProgressView(value: value, total: 100)
                    .tint(tintColor)
                    .accessibilityLabel(title).accessibilityValue(window.percent)
            }
            Text("\(localTime(window.resetAt)) 重置").font(.caption).foregroundStyle(.secondary)
        }
    }
}

struct AtelierMemberQuotaRail: View {
    let balance: MemberBalance

    var body: some View {
        let avail = max(0, balance.remainingPercent ?? 0)
        let reserved = balance.reservedPercent
        let frozen = balance.frozenPercent
        let used = balance.usedPercent
        let availColor = AtelierTheme.memberColor(balance: balance)

        VStack(alignment: .leading, spacing: 6) {
            GeometryReader { geo in
                let totalW = max(1, geo.size.width)
                let availW = totalW * CGFloat(avail) / 100.0
                let reservedW = totalW * CGFloat(reserved) / 100.0
                let frozenW = totalW * CGFloat(frozen) / 100.0
                ZStack(alignment: .leading) {
                    Capsule().fill(AtelierTheme.cardBorder)
                    HStack(spacing: 0) {
                        if avail > 0 {
                            Rectangle().fill(availColor).frame(width: availW)
                        }
                        if reserved > 0 {
                            Rectangle().fill(AtelierTheme.accent.opacity(0.42)).frame(width: reservedW)
                        }
                        if frozen > 0 {
                            Rectangle().fill(AtelierTheme.warning.opacity(0.85)).frame(width: frozenW)
                        }
                        Spacer(minLength: 0)
                    }
                    .clipShape(Capsule())
                }
            }
            .frame(height: 8)
            .accessibilityLabel("团队周期额度")
            .accessibilityValue("\(avail)%")

            if reserved > 0 || frozen > 0 || used > 0 {
                HStack(spacing: 10) {
                    legendDot(color: availColor, text: "可用 \(avail)%")
                    if reserved > 0 { legendDot(color: AtelierTheme.accent.opacity(0.42), text: "预占 \(reserved)%") }
                    if frozen > 0 { legendDot(color: AtelierTheme.warning, text: "待核对 \(frozen)%") }
                    if used > 0 { legendDot(color: AtelierTheme.cardBorder, text: "已用 \(used)%") }
                }
                .font(.caption2)
                .foregroundStyle(.secondary)
            }
        }
    }

    private func legendDot(color: Color, text: String) -> some View {
        HStack(spacing: 4) {
            Circle().fill(color).frame(width: 6, height: 6)
            Text(text).monospacedDigit()
        }
    }
}

struct SettingsView: View {
    @ObservedObject var store: QuotaStore
    let closeSettings: () -> Void
    @AppStorage("confirmCodexLaunch") private var confirmCodexLaunch = true
    @State private var server = ""
    @State private var key = ""
    @State private var member = true
    @State private var email = ""
    @State private var secret = ""
    @State private var verification = false
    @State private var note = ""
    @State private var noteAlias = ""
    @State private var noteOrigin = ""
    @State private var noteName = ""
    @State private var feedback = ""

    private var appVersionLabel: String {
        let short = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.1.11"
        return "macOS \(short)-beta · 未签名测试构建"
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack(spacing: 10) {
                SwitchboxBrandMark(size: 28)
                VStack(alignment: .leading, spacing: 2) {
                    Text("Switchbox 额度助手").font(.title3.bold())
                    Text(appVersionLabel).font(.caption).foregroundStyle(.secondary)
                }
            }
            ScrollView {
                Form {
                    Picker("服务类型", selection: $member) {
                        Text("CPA API Key").tag(false)
                        Text("Switchbox 成员").tag(true)
                    }.disabled(store.memberSigningIn || verification)
                    if member {
                        TextField("HTTPS 服务根地址", text: $server).disabled(verification || store.memberSigningIn)
                        if !verification { TextField("成员邮箱", text: $email).disabled(store.memberSigningIn) }
                        SecureField(verification ? "验证器验证码" : "成员密码", text: $secret).disabled(store.memberSigningIn)
                        HStack {
                            Button(verification ? "验证" : "登录成员账号", action: connectMember)
                                .buttonStyle(.borderedProminent)
                                .tint(AtelierTheme.accentControl)
                                .disabled(store.memberSigningIn || store.busy || secret.isEmpty || (!verification && email.isEmpty))
                            if verification {
                                Button("返回登录") {
                                    store.cancelMemberChallenge()
                                    verification = false
                                    secret = ""
                                }.disabled(store.memberSigningIn)
                            } else if store.memberMode && store.configured {
                                Button("退出 Switchbox") {
                                    Task {
                                        do { try await store.signOutMember(); feedback = "已退出 Switchbox。" }
                                        catch { feedback = "退出操作未能完成，请检查网络和本机钥匙串。" }
                                    }
                                }.disabled(store.memberSigningIn || store.busy)
                            }
                        }
                    } else {
                        TextField("HTTPS 服务根地址", text: $server).textFieldStyle(.roundedBorder)
                        SecureField("CPA API Key", text: $key).textFieldStyle(.roundedBorder)
                        Text("密钥仅存于本机钥匙串。同一服务留空保留密钥；更换服务必须重新输入。")
                            .font(.caption).foregroundStyle(.secondary)
                        HStack {
                            Button("保存并连接") {
                                do { try store.configure(server: server, replacementKey: key); key = ""; server = store.origin; feedback = "已保存。" }
                                catch { feedback = error.localizedDescription }
                            }
                            .buttonStyle(.borderedProminent)
                            .tint(AtelierTheme.accentControl)
                            .keyboardShortcut(.defaultAction)
                            Button("删除当前服务密钥") {
                                do { try store.forgetKey(); key = ""; feedback = "已删除。" }
                                catch { feedback = error.localizedDescription }
                            }.disabled(!store.configured)
                        }
                    }
                    Divider()
                    Toggle("始终显示菜单栏额度", isOn: $store.alwaysShow)
                    Text("关闭时，仅在已验证身份的 Codex 桌面应用运行期间显示。不检测窗口、不需要辅助功能或屏幕录制权限。")
                        .font(.caption).foregroundStyle(.secondary)
                    HStack {
                        Text("随登录启动 · \(store.loginStatus)")
                        Spacer()
                        Button("开启") { changeLogin(true) }
                        Button("关闭") { changeLogin(false) }
                    }
                    if store.loginStatus.contains("批准") {
                        Button("打开系统登录项设置") { SMAppService.openSystemSettingsLoginItems() }
                    }
                    Divider()
                    Toggle("打开官方或团队 Codex 前确认", isOn: $confirmCodexLaunch)
                    if let account = store.account {
                        Picker("主显示账号", selection: Binding(get: { account.alias }, set: { store.select($0); editNote($0) })) {
                            ForEach(store.result?.accounts ?? []) { Text(store.label($0)).tag($0.alias) }
                        }
                        Text("此选择仅切换显示。优先调用及恢复自动排序请在菜单栏详情中操作。")
                            .font(.caption).foregroundStyle(.secondary)
                        Text("备注对象：" + noteName).font(.caption).lineLimit(2)
                        if noteAlias != account.alias {
                            Button("改为编辑当前显示账号") { editNote(account.alias) }.controlSize(.small)
                        }
                        TextField("本地备注（最多40字）", text: $note).textFieldStyle(.roundedBorder).onSubmit(saveNote)
                        Button("保存备注", action: saveNote)
                            .disabled(!store.canSaveNote(alias: noteAlias, origin: noteOrigin))
                    }
                }.frame(maxWidth: .infinity, alignment: .leading)
            }
            let notice = feedback.isEmpty ? store.message : feedback
            if !notice.isEmpty {
                let isErr = store.connectionFailed || notice.contains("失败") || notice.contains("无法") || notice.contains("无效") || notice.contains("不可用")
                AtelierBanner(text: notice, tone: isErr ? .danger : .info)
            }
            Spacer(minLength: 0)
            Text("Switchbox 成员模式在打开面板或运行 Codex 时自动同步，空闲时自动降低刷新频率；CPA 模式每 15 秒读取服务端缓存。菜单栏隐藏后，可从 Finder 再次打开本 App 进入设置。")
                .font(.caption).foregroundStyle(.secondary)
            HStack {
                Button("关闭", action: closeSettings).keyboardShortcut(.cancelAction)
                Spacer()
                Button("退出程序") { NSApp.terminate(nil) }
            }
        }
        .padding(24)
        .frame(width: 500, height: 600)
        .background(AtelierTheme.canvas)
        .tint(AtelierTheme.accentControl)
        .onAppear {
            server = store.origin.isEmpty ? QuotaStore.defaultHostedOrigin : store.origin
            member = store.memberMode
            editNote(store.account?.alias ?? "")
        }
        .onChange(of: store.origin) { _ in editNote(store.account?.alias ?? "") }
        .onChange(of: store.account?.alias) { alias in
            // Initial connection can finish after settings open. Later server changes must not retarget a draft.
            if noteAlias.isEmpty, let alias { editNote(alias) }
        }
    }
    private func connectMember() {
        let value = secret
        secret = ""
        Task {
            do {
                let complete = try await store.signInMember(server: server, email: email, secret: value, verification: verification)
                verification = !complete
                if complete { server = store.origin }
                feedback = complete ? "已登录 Switchbox。" : "请输入验证器生成的 6 位验证码。"
            } catch {
                feedback = (error as? APIError)?.localizedDescription ?? "无法连接，请检查 HTTPS 地址、网络和钥匙串。"
            }
        }
    }
    private func editNote(_ alias: String) {
        noteAlias = alias
        noteOrigin = store.origin
        noteName = store.result?.accounts.first(where: { $0.alias == alias }).map(store.label) ?? "待连接"
        note = store.notes[alias] ?? ""
    }
    private func saveNote() {
        feedback = store.saveNote(note, alias: noteAlias, origin: noteOrigin) ? "备注已保存。" : "备注对象已不可用，请重新选择账号。"
    }
    private func changeLogin(_ value: Bool) {
        do { try store.setLogin(value); feedback = "登录项状态：\(store.loginStatus)" }
        catch { feedback = "登录项设置失败，请将 App 移入应用程序目录后，在系统设置中检查登录项。" }
    }
}
