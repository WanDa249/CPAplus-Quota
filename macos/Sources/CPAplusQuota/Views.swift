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
        VStack(alignment: .leading, spacing: 7) {
            HStack(spacing: 8) {
                SwitchboxBrandMark(size: 20)
                VStack(alignment: .leading, spacing: 0) {
                    Text(store.memberMode ? "Switchbox 额度" : "CPAplus 额度")
                        .font(.system(size: 13, weight: .semibold))
                    if store.memberMode, let host = URL(string: store.origin)?.host, !host.isEmpty {
                        Text(host).font(.caption2).foregroundStyle(.secondary).lineLimit(1)
                    }
                }
                Spacer()
                let loading = store.memberMode ? store.busy : store.acting
                if loading {
                    ProgressView().controlSize(.small).frame(width: 16, height: 16)
                }
                Button(action: openSettings) {
                    Image(systemName: "gearshape")
                        .font(.system(size: 13, weight: .medium))
                        .foregroundStyle(.secondary)
                }
                .buttonStyle(MacIconButtonStyle())
                .help("设置")
            }
            ScrollView(.vertical, showsIndicators: false) {
                VStack(alignment: .leading, spacing: 6) {
                    if store.memberMode {
                        AtelierCard(accented: true, spacing: 6, padding: 10) {
                            if let balance = store.memberBalance, let percent = balance.remainingPercent {
                                HStack(alignment: .center) {
                                    Text("团队周期额度")
                                        .font(.caption.weight(.semibold))
                                        .foregroundStyle(.secondary)
                                    Spacer()
                                    memberStatusPill(balance)
                                }
                                HStack(alignment: .bottom) {
                                    HStack(alignment: .firstTextBaseline, spacing: 5) {
                                        Text("\(percent)%")
                                            .font(.system(size: 25, weight: .bold, design: .rounded))
                                            .monospacedDigit()
                                            .foregroundStyle(AtelierTheme.memberColor(balance: balance))
                                        Text("本周期剩余")
                                            .font(.caption)
                                            .foregroundStyle(.secondary)
                                    }
                                    Spacer(minLength: 6)
                                    VStack(alignment: .trailing, spacing: 1) {
                                        Text("当前可用 token")
                                            .font(.caption2)
                                            .foregroundStyle(.secondary)
                                        Text(balance.available.formatted(.number))
                                            .font(.callout.weight(.semibold).monospacedDigit())
                                            .foregroundStyle(AtelierTheme.memberColor(balance: balance))
                                    }
                                }
                                AtelierMemberQuotaRail(balance: balance)
                                HStack(spacing: 4) {
                                    Image(systemName: "clock")
                                        .font(.caption2)
                                        .foregroundStyle(.secondary)
                                    Text("下次重置 " + localTime(balance.endsAt))
                                        .font(.caption)
                                        .foregroundStyle(.secondary)
                                }
                                if !store.connectionFailed, let account = balance.lastUpstreamAccount {
                                    HStack(spacing: 6) {
                                        Text("最近一次请求使用的账号")
                                            .font(.caption)
                                            .foregroundStyle(.secondary)
                                        Spacer(minLength: 4)
                                        Text(account.label)
                                            .font(.caption2.weight(.medium))
                                            .lineLimit(1)
                                            .truncationMode(.tail)
                                            .padding(.horizontal, 6)
                                            .padding(.vertical, 2)
                                            .background(Color.primary.opacity(0.05))
                                            .clipShape(Capsule())
                                            .help(account.label)
                                    }
                                }
                                Divider().opacity(0.6)
                                VStack(alignment: .leading, spacing: 4) {
                                    HStack(spacing: 6) {
                                        ledgerCell("本周期总额", value: balance.limit.formatted(.number))
                                        ledgerCell("已用", value: balance.effectiveUsed.formatted(.number))
                                    }
                                    HStack(spacing: 6) {
                                        ledgerCell(
                                            balance.inflight.map { "在途预占（\($0) 笔）" } ?? "在途预占",
                                            value: balance.reserved.formatted(.number),
                                            tint: balance.reserved > 0 ? AtelierTheme.accent : nil
                                        )
                                        ledgerCell(
                                            "冻结待核对",
                                            value: balance.frozen.formatted(.number),
                                            tint: balance.frozen > 0 ? AtelierTheme.warning : nil
                                        )
                                    }
                                    if balance.available > 0 && balance.frozen == 0 && balance.reserved == 0 {
                                        Text("团队 token 预算 · 已用按输入与输出计量")
                                            .font(.caption2)
                                            .foregroundStyle(.secondary)
                                    }
                                }
                                if balance.available <= 0 {
                                    AtelierBanner(
                                        text: balance.frozen > 0
                                            ? "可用额度不足，含 \(balance.frozen.formatted(.number)) 待核对冻结，请联系管理员。"
                                            : "本周期可用额度不足，请联系团队管理员。",
                                        tone: .danger
                                    )
                                } else if balance.frozen > 0 {
                                    AtelierBanner(
                                        text: "有 \(balance.frozen.formatted(.number)) 单位冻结待核对。",
                                        tone: .warning
                                    )
                                }
                                if balance.reserved > 0 {
                                    AtelierBanner(
                                        text: "有请求结算中（在途预占 \(balance.reserved.formatted(.number))）。",
                                        tone: .info
                                    )
                                }
                            } else {
                                if !store.connectionFailed {
                                    if store.memberLoaded {
                                        Label("本周期未分配额度", systemImage: "calendar.badge.clock").font(.headline)
                                        Text("请联系团队管理员分配额度，完成后点「刷新额度」。")
                                            .foregroundStyle(.secondary)
                                    } else {
                                        Text(store.configured ? "等待额度更新。" : "请在设置中登录 Switchbox 成员账号。")
                                            .foregroundStyle(.secondary)
                                    }
                                }
                                if let balance = store.memberBalance {
                                    if balance.frozen > 0 {
                                        AtelierBanner(text: "部分额度待核对（\(balance.frozen.formatted(.number))）。", tone: .warning)
                                    }
                                    if balance.reserved > 0 {
                                        AtelierBanner(text: "有请求正在结算。", tone: .info)
                                    }
                                }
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
            if store.memberMode {
                if store.showsMemberSummary {
                    HStack(spacing: 6) {
                        Circle()
                            .fill(store.connectionFailed ? AtelierTheme.danger : AtelierTheme.accent)
                            .frame(width: 5.5, height: 5.5)
                        if let updated = store.memberUpdatedAt {
                            Text("更新于 " + updated.formatted(date: .omitted, time: .shortened))
                                .font(.caption2)
                                .foregroundStyle(.secondary)
                        } else {
                            Text(store.busy ? "正在同步额度…" : "等待额度更新")
                                .font(.caption2)
                                .foregroundStyle(.secondary)
                        }
                        Spacer()
                        Button {
                            store.read(force: true)
                        } label: {
                            Label("刷新", systemImage: "arrow.clockwise")
                                .font(.caption2.weight(.medium))
                                .foregroundStyle(AtelierTheme.accent)
                        }
                        .buttonStyle(MacHoverMenuButtonStyle())
                        .disabled(!store.configured || store.busy || store.memberSigningIn)
                    }
                }
                Button(action: store.showsMemberSummary ? openCodex : openSettings) {
                    Label(store.showsMemberSummary ? "打开团队 Codex" : "登录 Switchbox", systemImage: "arrow.up.right.square")
                        .frame(maxWidth: .infinity)
                }
                .controlSize(.large)
                .buttonStyle(AtelierPrimaryButton())
                .disabled(store.memberSigningIn)
            }
            Divider().opacity(0.6)
            HStack(spacing: 8) {
                Button(action: openOfficialCodex) {
                    Label("个人 Codex", systemImage: "macwindow")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                .buttonStyle(MacHoverMenuButtonStyle())
                .help("用 ChatGPT 登录官方 Codex。已登录时直接进入。")
                Spacer()
                if !store.memberMode {
                    Button(store.activity == .refreshing ? "查询中…" : "刷新额度") { store.refresh() }
                        .font(.caption)
                        .foregroundStyle(AtelierTheme.accent)
                        .buttonStyle(MacHoverMenuButtonStyle())
                        .disabled(!store.canRefresh)
                }
                if Date() < store.gate.refreshAfter { Text("冷却中").font(.caption2).foregroundStyle(.secondary) }
                Button {
                    NSApp.terminate(nil)
                } label: {
                    Text("退出")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                .buttonStyle(MacHoverMenuButtonStyle())
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 12)
        .frame(width: 350, height: 440)
        .background(NativeMacSurface(material: .popover))
        .tint(AtelierTheme.accentControl)
    }

    private func ledgerCell(_ label: String, value: String, tint: Color? = nil) -> some View {
        VStack(alignment: .leading, spacing: 1) {
            Text(label).font(.caption2).foregroundStyle(.secondary).lineLimit(1)
            Text(value)
                .font(.caption.weight(.semibold).monospacedDigit())
                .foregroundStyle(tint ?? Color.primary)
                .lineLimit(1)
        }
        .padding(.horizontal, 8)
        .padding(.vertical, 3.5)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Color.primary.opacity(0.04))
        .clipShape(RoundedRectangle(cornerRadius: 7, style: .continuous))
    }

    private func memberStatusPill(_ balance: MemberBalance) -> some View {
        let tone: AtelierTheme.BannerTone? = {
            guard balance.limit > 0 else { return nil }
            if balance.available <= 0 { return .danger }
            let pct = balance.remainingPercent ?? 0
            if pct <= 20 { return .danger }
            if pct <= 50 { return .warning }
            return .info
        }()
        return HStack(spacing: 4) {
            Circle()
                .fill(tone?.border ?? AtelierTheme.neutral)
                .frame(width: 5.5, height: 5.5)
            Text(balance.statusLabel)
                .font(.caption2.weight(.medium))
                .foregroundStyle(tone?.text ?? AtelierTheme.neutral)
        }
        .padding(.horizontal, 7)
        .padding(.vertical, 2)
        .background(tone?.fill ?? Color(nsColor: AtelierTheme.dynamicNSColor(light: 0xEFEFEA, dark: 0x232825)))
        .clipShape(Capsule())
    }
    private func quotaRow(_ title: String, window: QuotaWindow, account: QuotaAccount) -> some View {
        let usable = account.usable && account.supported == true && account.cacheStatus != "error"
        let tintColor = window.remainingPercent.map { AtelierTheme.quotaColor(percent: $0, usable: usable) } ?? AtelierTheme.neutral
        return VStack(alignment: .leading, spacing: 5) {
            HStack {
                Text(title).font(.subheadline)
                Spacer()
                Text(window.percent)
                    .monospacedDigit()
                    .fontWeight(.semibold)
                    .foregroundStyle(tintColor)
            }
            if let value = window.remainingPercent, value.isFinite, (0...100).contains(value) {
                GeometryReader { geo in
                    let fillW = max(0, geo.size.width * CGFloat(value) / 100.0)
                    ZStack(alignment: .leading) {
                        Capsule().fill(AtelierTheme.cardBorder)
                        Capsule().fill(tintColor).frame(width: fillW)
                    }
                }
                .frame(height: 6)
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

        VStack(alignment: .leading, spacing: 5) {
            GeometryReader { geo in
                let totalW = max(1, geo.size.width)
                let availW = totalW * CGFloat(avail) / 100.0
                let reservedW = totalW * CGFloat(reserved) / 100.0
                let frozenW = totalW * CGFloat(frozen) / 100.0
                ZStack(alignment: .leading) {
                    Capsule().fill(Color.primary.opacity(0.09))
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
            .frame(height: 7)
            .accessibilityLabel("团队周期额度")
            .accessibilityValue("\(avail)%")

            HStack(spacing: 10) {
                legendDot(color: availColor, text: "可用 \(avail)%")
                if reserved > 0 { legendDot(color: AtelierTheme.accent.opacity(0.42), text: "预占 \(reserved)%") }
                if frozen > 0 { legendDot(color: AtelierTheme.warning, text: "待核对 \(frozen)%") }
                legendDot(color: AtelierTheme.cardBorder, text: "已用 \(used)%")
            }
            .font(.caption2)
            .foregroundStyle(.secondary)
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
    var openQuota: () -> Void = {}
    @AppStorage("confirmCodexLaunch") private var confirmCodexLaunch = true
    @State private var server = ""
    @State private var key = ""
    @State private var member = true
    @State private var email = ""
    @State private var secret = ""
    @State private var verification = false
    @State private var memberError = ""
    @State private var note = ""
    @State private var noteAlias = ""
    @State private var noteOrigin = ""
    @State private var noteName = ""
    @State private var feedback = ""

    private var appVersionLabel: String {
        let short = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.1.16"
        return "macOS \(short)-beta · 未签名测试构建"
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 10) {
                SwitchboxBrandMark(size: 30)
                VStack(alignment: .leading, spacing: 2) {
                    Text("Switchbox 额度助手").font(.title3.weight(.semibold))
                    Text(appVersionLabel).font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
            }
            .padding(.top, 12)
            .padding(.horizontal, 20)
            Form {
                Section("账号") {
                    Picker("服务类型", selection: $member) {
                        Text("Switchbox 成员").tag(true)
                        Text("CPA API Key").tag(false)
                    }.pickerStyle(.segmented).labelsHidden().disabled(store.memberSigningIn || verification)
                    if member {
                        memberSettings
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
                            .buttonStyle(AtelierPrimaryButton())
                            .keyboardShortcut(.defaultAction)
                            Button("删除当前服务密钥") {
                                do { try store.forgetKey(); key = ""; feedback = "已删除。" }
                                catch { feedback = error.localizedDescription }
                            }.disabled(!store.configured)
                        }
                    }
                }
                Section("偏好设置") {
                    Toggle("始终显示菜单栏额度", isOn: $store.alwaysShow)
                    if !store.alwaysShow {
                        Text("仅在 Codex 运行时显示。隐藏后可从访达重新打开设置。")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                    HStack(alignment: .center) {
                        VStack(alignment: .leading, spacing: 2) {
                            Text("随登录启动")
                            Text(store.loginStatus).font(.caption).foregroundStyle(.secondary)
                        }
                        Spacer()
                        HStack(spacing: 6) {
                            Button("启用") { changeLogin(true) }
                            Button("停用") { changeLogin(false) }
                        }.controlSize(.small)
                    }
                    if store.loginStatus.contains("批准") {
                        Button("打开系统登录项设置") { SMAppService.openSystemSettingsLoginItems() }
                    }
                    Toggle("打开个人 Codex 或关闭已有 Codex 窗口前确认", isOn: $confirmCodexLaunch)
                }
                Section {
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
                }
            }
            .formStyle(.grouped)
            .scrollContentBackground(.hidden)
            let notice = feedback.isEmpty || (member && store.memberMode && store.connectionFailed) ? store.message : feedback
            if !notice.isEmpty && (!member || memberError.isEmpty) {
                let isErr = store.connectionFailed || notice.contains("失败") || notice.contains("无法") || notice.contains("无效") || notice.contains("不可用")
                AtelierBanner(text: notice, tone: isErr ? .danger : .info)
                    .padding(.horizontal, 20)
            }
            Divider().opacity(0.6)
            HStack {
                Button("退出程序") { NSApp.terminate(nil) }
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .buttonStyle(MacHoverMenuButtonStyle())
                Spacer()
                Button("关闭设置", action: closeSettings).keyboardShortcut(.cancelAction)
            }
            .padding(.horizontal, 20)
            .padding(.bottom, 14)
        }
        .padding(.top, 10)
        .frame(width: 500, height: 600)
        .background(NativeMacSurface(material: .windowBackground))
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
    @ViewBuilder private var memberSettings: some View {
        if store.showsMemberSummary {
            LabeledContent("服务地址", value: store.origin)
            if store.connectionFailed {
                Text("额度读取失败，请在额度面板查看详情。")
            } else if store.memberLoaded {
                if let percent = store.memberBalance?.remainingPercent {
                    Text("已登录 Switchbox · 本周期剩余 \(percent)%")
                } else {
                    Text("已登录 Switchbox · 本周期未分配额度")
                }
            } else {
                Text("正在同步成员额度…")
            }
            HStack {
                if store.shouldShow {
                    Button("查看额度") { closeSettings(); openQuota() }
                        .buttonStyle(AtelierPrimaryButton())
                } else {
                    Text("菜单栏已隐藏，开启下方「始终显示」即可查看额度。").font(.caption)
                }
                Button("退出 Switchbox") {
                    Task {
                        do { try await store.signOutMember(); feedback = "已退出 Switchbox。" }
                        catch { feedback = "退出操作未能完成，请检查网络和本机钥匙串。" }
                    }
                }.disabled(store.memberSigningIn || store.busy)
            }
        } else {
            TextField("服务地址", text: $server).disabled(verification || store.memberSigningIn)
            if verification {
                Text("请输入验证器生成的 6 位验证码。")
            } else {
                TextField("成员邮箱", text: $email).disabled(store.memberSigningIn)
            }
            SecureField(verification ? "验证器验证码" : "成员密码", text: $secret).disabled(store.memberSigningIn)
            HStack {
                Button(store.memberSigningIn ? "处理中…" : verification ? "验证" : "登录成员账号", action: connectMember)
                    .buttonStyle(AtelierPrimaryButton())
                    .keyboardShortcut(.defaultAction)
                    .disabled(store.memberSigningIn || store.busy || secret.isEmpty || (!verification && email.isEmpty))
                if verification {
                    Button("返回登录") {
                        store.cancelMemberChallenge()
                        verification = false
                        secret = ""
                        memberError = ""
                    }.disabled(store.memberSigningIn)
                }
            }
            if !memberError.isEmpty {
                AtelierBanner(text: memberError, tone: .danger)
            }
        }
    }
    static func loginError(_ error: Error, verification: Bool) -> String {
        if let keychain = error as? KeychainError { return keychain.localizedDescription }
        guard let api = error as? APIError else { return "无法连接，请检查 HTTPS 地址和网络。" }
        switch api {
        case .unauthorized, .http(400, _):
            if verification { return "验证码错误或已过期，请重试或返回登录。" }
            return api == .unauthorized ? "成员邮箱或密码错误，请重新输入。" : "登录请求无效，请检查邮箱和服务地址。"
        case .forbidden: return "服务拒绝登录，请联系管理员。"
        case .http(429, _): return "登录过于频繁，请稍后重试。"
        case .http(let code, _): return "登录失败（HTTP \(code)），请稍后重试。"
        case .invalidEndpoint, .redirect: return api.localizedDescription
        case .invalidKey, .invalidResponse: return "登录响应无效，请核对服务地址。"
        }
    }
    private func connectMember() {
        let value = secret
        secret = ""
        feedback = ""
        memberError = ""
        Task {
            do {
                let complete = try await store.signInMember(server: server, email: email, secret: value, verification: verification)
                verification = !complete
                if complete { server = store.origin }
            } catch {
                memberError = Self.loginError(error, verification: verification)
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
