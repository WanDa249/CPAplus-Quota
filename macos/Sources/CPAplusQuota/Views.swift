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
    var openOfficialAccount: (_ slotID: String?, _ prepareNewLogin: Bool) -> Void = { _, _ in }

    var body: some View {
        VStack(alignment: .leading, spacing: 6.5) {
            HStack(spacing: 8) {
                if Brand.cpaOnly {
                    CpaBrandMark(size: 22)
                } else { SwitchboxBrandMark(size: 22) }
                VStack(alignment: .leading, spacing: 0.5) {
                    Text(store.memberMode ? "Switchbox 额度" : "CPAplus 额度")
                        .font(.system(size: 13, weight: .semibold))
                    if store.memberMode, let host = URL(string: store.origin)?.host, !host.isEmpty {
                        Text(host)
                            .font(.system(size: 10.5))
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                    }
                }
                Spacer()
                if store.codexRunMode != .stopped {
                    let isTeam = store.codexRunMode == .team
                    let proxyLabel = store.memberMode ? "团队 Codex" : "CPA Codex"
                    HStack(spacing: 4) {
                        Circle()
                            .fill(isTeam ? AtelierTheme.accent : Color(nsColor: .systemOrange))
                            .frame(width: 5.5, height: 5.5)
                        Text(isTeam ? proxyLabel : "个人 Codex")
                            .font(.system(size: 10, weight: .medium))
                            .foregroundStyle(isTeam ? AtelierTheme.accent : .secondary)
                    }
                    .padding(.horizontal, 6.5)
                    .padding(.vertical, 2.5)
                    .background(isTeam ? AtelierTheme.BannerTone.info.fill : Color.primary.opacity(0.06))
                    .clipShape(Capsule())
                    .help(isTeam ? "当前运行的 Codex 桌面应用正在使用\(store.memberMode ? "团队" : "CPA 代理")连接" : "当前运行的 Codex 桌面应用正在使用个人官方连接")
                }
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
                    if let newer = store.availableUpdateVersion {
                        Button {
                            store.installAvailableUpdate()
                        } label: {
                            HStack(spacing: 6) {
                                if store.updatingApp {
                                    ProgressView().controlSize(.small)
                                } else {
                                    Image(systemName: "arrow.down.circle.fill")
                                        .font(.caption)
                                        .foregroundStyle(AtelierTheme.accent)
                                }
                                Text(store.updatingApp ? store.updateCheckMessage : "发现新版本 v\(newer)，点击立即更新")
                                    .font(.caption.weight(.medium))
                                    .foregroundStyle(AtelierTheme.BannerTone.info.text)
                                Spacer()
                                if !store.updatingApp {
                                    Image(systemName: "arrow.clockwise.circle")
                                        .font(.caption2)
                                        .foregroundStyle(AtelierTheme.accent)
                                }
                            }
                            .padding(.horizontal, 9)
                            .padding(.vertical, 6)
                            .background(AtelierTheme.BannerTone.info.fill)
                            .clipShape(RoundedRectangle(cornerRadius: 7, style: .continuous))
                        }
                        .buttonStyle(.plain)
                        .disabled(store.updatingApp)
                    }
                    if store.memberMode {
                        AtelierCard(accented: true, spacing: 5.5, padding: 10) {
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
                                        Text("最近一次请求账号")
                                            .font(.caption)
                                            .foregroundStyle(.secondary)
                                        Spacer(minLength: 4)
                                        Text(account.label)
                                            .font(.caption2.weight(.medium))
                                            .lineLimit(1)
                                            .truncationMode(.tail)
                                            .padding(.horizontal, 6.5)
                                            .padding(.vertical, 2)
                                            .background(Color.primary.opacity(0.055))
                                            .clipShape(Capsule())
                                            .help(account.label)
                                    }
                                }
                                MacHairlineDivider()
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
                                        tone: .danger,
                                        compact: true
                                    )
                                } else if balance.frozen > 0 {
                                    AtelierBanner(
                                        text: "有 \(balance.frozen.formatted(.number)) 单位冻结待核对。",
                                        tone: .warning,
                                        compact: true
                                    )
                                }
                                if balance.reserved > 0 {
                                    AtelierBanner(
                                        text: "有请求结算中（在途预占 \(balance.reserved.formatted(.number))）。",
                                        tone: .info,
                                        compact: true
                                    )
                                }
                            } else {
                                memberEmptyState
                                if let balance = store.memberBalance {
                                    if balance.frozen > 0 {
                                        AtelierBanner(text: "部分额度待核对（\(balance.frozen.formatted(.number))）。", tone: .warning, compact: true)
                                    }
                                    if balance.reserved > 0 {
                                        AtelierBanner(text: "有请求正在结算。", tone: .info, compact: true)
                                    }
                                }
                            }
                        }
                    } else if let account = store.account {
                        let isManual = store.result?.selection?.mode == "manual"
                        let pinnedAlias = isManual ? store.result?.selection?.alias : nil
                        let isViewingPinned = pinnedAlias == account.alias
                        AtelierCard(accented: true, spacing: 8, padding: 12) {
                            HStack(alignment: .center, spacing: 8) {
                                Text(store.label(account)).font(.headline).lineLimit(2).textSelection(.enabled)
                                Spacer(minLength: 4)
                                AtelierStatusBadge(
                                    text: account.state,
                                    tone: account.usable ? .info : (account.disabled == true ? .danger : (account.frozen == true ? .warning : nil))
                                )
                            }
                            if (store.result?.accounts.count ?? 0) > 1 {
                                Picker("账号池", selection: Binding(get: { store.account?.alias ?? "" }, set: store.select)) {
                                    ForEach(store.result?.accounts ?? []) { item in
                                        let prefix = (pinnedAlias == item.alias) ? "★ " : ""
                                        Text("\(prefix)\(store.label(item))").tag(item.alias)
                                    }
                                }.controlSize(.small)
                            }
                            if store.result?.selectionSupported == true {
                                HStack(spacing: 6) {
                                    HStack(spacing: 4) {
                                        Image(systemName: isViewingPinned ? "star.fill" : (isManual ? "star" : "arrow.triangle.branch"))
                                            .font(.caption2)
                                        Text(isViewingPinned ? "当前优先调用" : store.selectionText)
                                            .font(.caption2.weight(.medium))
                                            .lineLimit(1)
                                    }
                                    .foregroundStyle(isViewingPinned ? AtelierTheme.accent : .secondary)
                                    .padding(.horizontal, 7)
                                    .padding(.vertical, 3)
                                    .background(isViewingPinned ? AtelierTheme.BannerTone.info.fill : Color.primary.opacity(0.055))
                                    .clipShape(Capsule())
                                    Spacer(minLength: 4)
                                    if isViewingPinned {
                                        Button(store.activity == .selecting ? "切换中…" : "恢复自动") {
                                            store.preferAccount(nil)
                                        }
                                        .controlSize(.small)
                                        .disabled(!store.canChangeSelection)
                                    } else {
                                        Button(store.activity == .selecting ? "切换中…" : "设为优先") {
                                            store.preferAccount(account.alias)
                                        }
                                        .buttonStyle(AtelierPrimaryButton())
                                        .controlSize(.small)
                                        .disabled(!store.canPreferAccount)
                                        .help("更改当前 API Key 的优先调用账号；同一 Key 的其他设备也会看到此选择。")
                                    }
                                }
                            }
                            MacHairlineDivider()
                            if let window = account.fiveHour { quotaRow("五小时剩余", window: window, account: account) }
                            if let window = account.weekly { quotaRow("周剩余", window: window, account: account) }
                            if account.fiveHour == nil && account.weekly == nil {
                                Text("额度待更新").font(.callout).foregroundStyle(.secondary)
                            }
                            VStack(alignment: .leading, spacing: 4) {
                                if !account.cacheState.isEmpty {
                                    AtelierBanner(
                                        text: account.cacheState,
                                        tone: account.cacheStatus == "error" ? .danger : .warning,
                                        compact: true
                                    )
                                } else if store.expired && account.stale != true {
                                    AtelierBanner(text: "缓存过期 · 非实时额度", tone: .warning, compact: true)
                                }
                                HStack(spacing: 4) {
                                    Image(systemName: "clock")
                                        .font(.caption2)
                                        .foregroundStyle(.secondary)
                                    Text(parseDate(account.lastSuccessAt) == nil ? "额度尚未更新" : "额度更新于 \(localTime(account.lastSuccessAt))")
                                        .font(.caption).foregroundStyle(.secondary)
                                }
                            }
                        }
                    } else {
                        AtelierCard(accented: false, spacing: 10, padding: 18) {
                            VStack(spacing: 10) {
                                MacHeroIconBadge(systemName: "key.fill", color: AtelierTheme.accentControl, size: 40)
                                Text(store.configured ? "暂无授权账号或额度缓存" : "尚未连接 CPA 服务")
                                    .font(.headline)
                                    .multilineTextAlignment(.center)
                                Text(store.configured ? "请稍后点击下方「刷新额度」，或在设置中核对服务地址。" : "请前往设置填写 HTTPS 服务地址与 CPA API Key。")
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                                    .multilineTextAlignment(.center)
                                    .fixedSize(horizontal: false, vertical: true)
                            }
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 12)
                        }
                    }
                    if !store.message.isEmpty {
                        AtelierBanner(
                            text: store.message,
                            tone: store.connectionFailed ? .danger : .info,
                            compact: true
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
                    Label(store.showsMemberSummary ? "打开团队 Codex" : "登录 Switchbox", systemImage: store.showsMemberSummary ? "arrow.up.right.square" : "person.crop.circle")
                        .frame(maxWidth: .infinity)
                }
                .controlSize(.large)
                .buttonStyle(AtelierPrimaryButton())
                .disabled(store.memberSigningIn)
            } else if store.configured {
                Button(action: openCodex) {
                    Label("打开 CPA Codex", systemImage: "arrow.up.right.square")
                        .frame(maxWidth: .infinity)
                }
                .controlSize(.large)
                .buttonStyle(AtelierPrimaryButton())
            }
            MacHairlineDivider()
            HStack(spacing: 8) {
                if store.officialAccounts.isEmpty {
                    Button(action: openOfficialCodex) {
                        Label("个人 Codex", systemImage: "macwindow")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                    .buttonStyle(MacHoverMenuButtonStyle())
                    .help("用 ChatGPT 登录官方 Codex。已登录时直接进入。")
                } else {
                    Menu {
                        ForEach(store.officialAccounts) { slot in
                            Button {
                                openOfficialAccount(slot.id, false)
                            } label: {
                                Text(slot.isActive ? "★ \(slot.label)（上次使用）" : slot.label)
                            }
                        }
                        Divider()
                        Button("登录新官方账号…") {
                            openOfficialAccount(nil, true)
                        }
                    } label: {
                        Label("个人 Codex", systemImage: "macwindow")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                    .menuStyle(.borderlessButton)
                    .fixedSize()
                    .help("一键切回已保存的官方 ChatGPT 账号（免重登），或登录新账号。")
                }
                Spacer()
                if !store.memberMode {
                    Button {
                        store.refresh()
                    } label: {
                        Label(store.activity == .refreshing ? "查询中…" : "刷新额度", systemImage: "arrow.clockwise")
                            .font(.caption)
                            .foregroundStyle(AtelierTheme.accent)
                    }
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
        .padding(.vertical, 11)
        .frame(width: 350, height: 440)
        .background(NativeMacSurface(material: .popover))
        .tint(AtelierTheme.accentControl)
    }

    @ViewBuilder
    private var memberEmptyState: some View {
        if !store.connectionFailed {
            VStack(spacing: 10) {
                if store.memberLoaded {
                    MacHeroIconBadge(systemName: "calendar.badge.clock", color: AtelierTheme.warning, size: 40)
                    Text("本周期未分配额度")
                        .font(.headline)
                    Text("请联系团队管理员分配周期预算，完成后点击下方「刷新」。")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .multilineTextAlignment(.center)
                        .fixedSize(horizontal: false, vertical: true)
                } else if store.configured {
                    ProgressView().controlSize(.regular)
                    Text("正在同步团队额度…")
                        .font(.headline)
                    if let host = URL(string: store.origin)?.host, !host.isEmpty {
                        Text(host)
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                } else {
                    MacHeroIconBadge(systemName: "person.crop.circle.badge.checkmark", color: AtelierTheme.accentControl, size: 42)
                    Text("登录 Switchbox 成员账号")
                        .font(.headline)
                    Text("连接团队站点后，即可实时查看周期额度，并一键启动团队 Codex。")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .multilineTextAlignment(.center)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            .frame(maxWidth: .infinity)
            .padding(.vertical, 22)
            .padding(.horizontal, 6)
        }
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
        .overlay(
            RoundedRectangle(cornerRadius: 7, style: .continuous)
                .stroke(Color.primary.opacity(0.05), lineWidth: 0.5)
        )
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
        .padding(.horizontal, 7.5)
        .padding(.vertical, 2.5)
        .background(tone?.fill ?? Color(nsColor: AtelierTheme.dynamicNSColor(light: 0xEFEFEA, dark: 0x232825)))
        .clipShape(Capsule())
    }

    private func quotaRow(_ title: String, window: QuotaWindow, account: QuotaAccount) -> some View {
        let usable = account.usable && account.supported == true && account.cacheStatus != "error"
        let tintColor = window.remainingPercent.map { AtelierTheme.quotaColor(percent: $0, usable: usable) } ?? AtelierTheme.neutral
        return VStack(alignment: .leading, spacing: 5) {
            HStack {
                Text(title).font(.subheadline.weight(.medium))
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
                        Capsule().fill(Color.primary.opacity(0.09))
                        Capsule().fill(tintColor).frame(width: fillW)
                    }
                }
                .frame(height: 6.5)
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
    var openOfficialAccount: (_ slotID: String?, _ prepareNewLogin: Bool) -> Void = { _, _ in }
    @AppStorage("confirmCodexLaunch", store: Brand.defaults) private var confirmCodexLaunch = true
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

    private var appVersionNumber: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.1.23"
    }

    static func previewLogin(store: QuotaStore) -> SettingsView {
        var view = SettingsView(store: store, closeSettings: {})
        view._server = State(initialValue: store.origin)
        view._email = State(initialValue: "member@team.example")
        return view
    }

    static func previewVerification(store: QuotaStore) -> SettingsView {
        var view = SettingsView(store: store, closeSettings: {})
        view._server = State(initialValue: store.origin)
        view._verification = State(initialValue: true)
        return view
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 12) {
                if Brand.cpaOnly {
                    CpaBrandMark(size: 36)
                } else { SwitchboxBrandMark(size: 36) }
                VStack(alignment: .leading, spacing: 3) {
                    HStack(spacing: 7) {
                        Text(Brand.title)
                            .font(.title3.weight(.semibold))
                        Text("v\(appVersionNumber) Beta")
                            .font(.caption2.weight(.medium))
                            .foregroundStyle(.secondary)
                            .padding(.horizontal, 7)
                            .padding(.vertical, 2)
                            .background(Color.primary.opacity(0.06))
                            .clipShape(Capsule())
                    }
                    Text("macOS 原生测试构建 · 未签名")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                Spacer()
            }
            .padding(.top, 24)
            .padding(.horizontal, 22)
            .padding(.bottom, 12)

            MacHairlineDivider()

            Form {
                Section("账号与连接") {
                    if !Brand.cpaOnly && !Brand.memberOnly { HStack(spacing: 10) {
                        MacSettingsIconBadge(systemName: "person.2.fill", color: AtelierTheme.accentControl)
                        Text("服务类型")
                        Spacer()
                        Picker("服务类型", selection: $member) {
                            Text("Switchbox 成员").tag(true)
                            Text("CPA API Key").tag(false)
                        }
                        .pickerStyle(.segmented)
                        .labelsHidden()
                        .frame(width: 224)
                        .disabled(store.memberSigningIn || verification)
                    } }
                    if Brand.memberOnly || (!Brand.cpaOnly && member) {
                        memberSettings
                    } else {
                        TextField("服务地址", text: $server, prompt: Text(verbatim: "https://quota.example.invalid"))
                            .textFieldStyle(.roundedBorder)
                        SecureField("CPA API Key", text: $key, prompt: Text("输入 CPA API Key"))
                            .textFieldStyle(.roundedBorder)
                        HStack(spacing: 6) {
                            Image(systemName: "lock.fill")
                                .font(.caption2)
                                .foregroundStyle(.secondary)
                            Text("密钥仅存于本机钥匙串。同一服务留空保留密钥；更换服务需重新输入。")
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                        HStack(spacing: 8) {
                            Button("删除密钥") {
                                do { try store.forgetKey(); key = ""; feedback = "已删除。" }
                                catch { feedback = error.localizedDescription }
                            }
                            .disabled(!store.configured)
                            Spacer()
                            Button("保存并连接") {
                                do { try store.configure(server: server, replacementKey: key); key = ""; server = store.origin; feedback = "已保存。" }
                                catch { feedback = error.localizedDescription }
                            }
                            .buttonStyle(AtelierPrimaryButton())
                            .keyboardShortcut(.defaultAction)
                        }
                    }
                }

                Section("偏好设置") {
                    HStack(alignment: .center, spacing: 10) {
                        MacSettingsIconBadge(systemName: "menubar.rectangle", color: Color(nsColor: .systemBlue))
                        VStack(alignment: .leading, spacing: 1.5) {
                            Text("始终显示菜单栏额度")
                            Text(store.alwaysShow ? "在菜单栏常驻显示当前周期剩余比例" : "仅在 Codex 运行时显示；隐藏后可从访达打开设置")
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                        Spacer()
                        Toggle("始终显示菜单栏额度", isOn: $store.alwaysShow)
                            .labelsHidden()
                            .toggleStyle(.switch)
                    }

                    HStack(alignment: .center, spacing: 10) {
                        MacSettingsIconBadge(systemName: "power", color: Color(nsColor: .systemGreen))
                        VStack(alignment: .leading, spacing: 1.5) {
                            Text("随登录启动")
                            Text(store.loginStatus)
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                        Spacer()
                        HStack(spacing: 6) {
                            Button("启用") { changeLogin(true) }
                            Button("停用") { changeLogin(false) }
                        }
                        .controlSize(.small)
                    }
                    if store.loginStatus.contains("批准") {
                        Button {
                            SMAppService.openSystemSettingsLoginItems()
                        } label: {
                            Label("打开系统登录项设置", systemImage: "arrow.up.right.square")
                                .font(.callout)
                        }
                    }

                    HStack(alignment: .center, spacing: 10) {
                        MacSettingsIconBadge(systemName: "checkmark.shield.fill", color: Color(nsColor: .systemOrange))
                        VStack(alignment: .leading, spacing: 1.5) {
                            Text("启动或切换 Codex 前确认")
                            Text("打开个人 Codex 或关闭已有窗口前提醒保存工作")
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                        Spacer()
                        Toggle("打开个人 Codex 或关闭已有 Codex 窗口前确认", isOn: $confirmCodexLaunch)
                            .labelsHidden()
                            .toggleStyle(.switch)
                    }
                }

                Section("官方 ChatGPT 账号（免重登切换）") {
                    if store.officialAccounts.isEmpty {
                        HStack(spacing: 10) {
                            MacSettingsIconBadge(systemName: "person.crop.circle.badge.plus", color: AtelierTheme.accentControl)
                            VStack(alignment: .leading, spacing: 1.5) {
                                Text("暂无已保存的官方账号")
                                Text("登录官方 Codex 后自动归档登录态，切回时无需重新浏览器登录")
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                            Spacer()
                            Button("打开官方") {
                                openOfficialAccount(nil, false)
                            }
                            .controlSize(.small)
                        }
                    } else {
                        ForEach(store.officialAccounts) { slot in
                            HStack(spacing: 10) {
                                MacSettingsIconBadge(systemName: slot.isActive ? "person.crop.circle.fill.badge.checkmark" : "person.crop.circle", color: AtelierTheme.accentControl)
                                VStack(alignment: .leading, spacing: 1.5) {
                                    Text(slot.label).lineLimit(1)
                                    Text(slot.isActive ? "最近使用的官方账号" : "已保存登录态 · 点击一键切回")
                                        .font(.caption)
                                        .foregroundStyle(.secondary)
                                }
                                Spacer()
                                Button("切回打开") {
                                    openOfficialAccount(slot.id, false)
                                }
                                .buttonStyle(AtelierPrimaryButton())
                                .controlSize(.small)
                                Button {
                                    store.removeOfficialAccount(slot.id)
                                } label: {
                                    Image(systemName: "trash")
                                }
                                .buttonStyle(.borderless)
                                .help("移除本地保存的登录态")
                            }
                        }
                        HStack {
                            Spacer()
                            Button("+ 登录新官方账号") {
                                openOfficialAccount(nil, true)
                            }
                            .controlSize(.small)
                        }
                    }
                }

                Section("版本与更新") {
                    HStack(alignment: .center, spacing: 10) {
                        MacSettingsIconBadge(systemName: "arrow.triangle.2.circlepath.circle.fill", color: AtelierTheme.accentControl)
                        VStack(alignment: .leading, spacing: 1.5) {
                            Text("当前版本 v\(appVersionNumber) Beta")
                            Group {
                                if !store.updateCheckMessage.isEmpty {
                                    Text(store.updateCheckMessage)
                                } else if let newer = store.availableUpdateVersion {
                                    Text("发现新版本 v\(newer)，点击立即更新并重启")
                                } else {
                                    Text("检查 \(Brand.name) 额度助手新版本")
                                }
                            }
                            .font(.caption)
                            .foregroundStyle(.secondary)
                        }
                        Spacer()
                        if store.updatingApp {
                            HStack(spacing: 6) {
                                ProgressView().controlSize(.small)
                                Text("更新中…")
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                        } else if store.availableUpdateVersion != nil {
                            Button("立即更新") {
                                store.installAvailableUpdate()
                            }
                            .buttonStyle(AtelierPrimaryButton())
                            .controlSize(.small)
                            .disabled(store.checkingUpdate || store.memberSigningIn)
                        } else {
                            Button {
                                store.checkForUpdates(manual: true)
                            } label: {
                                if store.checkingUpdate {
                                    ProgressView().controlSize(.small)
                                } else {
                                    Text("检查更新")
                                }
                            }
                            .controlSize(.small)
                            .disabled(store.checkingUpdate || store.memberSigningIn)
                        }
                    }
                    if store.updateFallbackToWeb {
                        let fallbackURL = store.memberMode ? URL(string: store.origin + "/mac") : CpaPublicReleaseUpdater.releasesWebURL
                        if let url = fallbackURL {
                            Link(destination: url) {
                                Label("无法原地替换，前往网页手动下载", systemImage: "arrow.up.right.square")
                                    .font(.callout)
                            }
                        }
                    }
                }

                if !member, let account = store.account {
                    let isManual = store.result?.selection?.mode == "manual"
                    let pinnedAlias = isManual ? store.result?.selection?.alias : nil
                    let isViewingPinned = pinnedAlias == account.alias
                    Section("账号调用与备注") {
                        Picker("主显示账号", selection: Binding(get: { account.alias }, set: { store.select($0); editNote($0) })) {
                            ForEach(store.result?.accounts ?? []) { item in
                                Text((pinnedAlias == item.alias ? "★ " : "") + store.label(item)).tag(item.alias)
                            }
                        }
                        if store.result?.selectionSupported == true {
                            HStack(spacing: 8) {
                                Text(store.selectionText)
                                    .font(.caption)
                                    .foregroundStyle(isManual ? AtelierTheme.accent : .secondary)
                                Spacer()
                                if isViewingPinned {
                                    Button("恢复自动排序") { store.preferAccount(nil) }
                                        .controlSize(.small)
                                        .disabled(!store.canChangeSelection)
                                } else {
                                    Button("优先使用此账号") { store.preferAccount(account.alias) }
                                        .buttonStyle(AtelierPrimaryButton())
                                        .controlSize(.small)
                                        .disabled(!store.canPreferAccount)
                                    if isManual {
                                        Button("恢复自动") { store.preferAccount(nil) }
                                            .controlSize(.small)
                                            .disabled(!store.canChangeSelection)
                                    }
                                }
                            }
                        }
                        LabeledContent("备注对象") {
                            HStack(spacing: 8) {
                                Text(noteName).font(.callout).foregroundStyle(.secondary).lineLimit(1)
                                if noteAlias != account.alias {
                                    Button("切换至当前") { editNote(account.alias) }.controlSize(.small)
                                }
                            }
                        }
                        LabeledContent("本地备注") {
                            HStack(spacing: 8) {
                                TextField("", text: $note, prompt: Text("最多 40 字"))
                                    .labelsHidden()
                                    .textFieldStyle(.roundedBorder)
                                    .onSubmit(saveNote)
                                Button("保存", action: saveNote)
                                    .disabled(!store.canSaveNote(alias: noteAlias, origin: noteOrigin))
                            }
                        }
                    }
                    Section("网络自检") {
                        HStack {
                            Text("匿名检测主备线路（不带密钥、不改系统代理）")
                                .font(.caption)
                                .foregroundStyle(.secondary)
                            Spacer()
                            Button(store.checkingNetwork ? "检测中…" : "运行自检") {
                                store.runNetworkSelfCheck()
                            }
                            .controlSize(.small)
                            .disabled(store.checkingNetwork || store.origin.isEmpty)
                        }
                        ForEach(Array(store.networkDiagnosticLines.enumerated()), id: \.offset) { _, line in
                            Text(line)
                                .font(.caption2)
                                .foregroundStyle(.secondary)
                                .textSelection(.enabled)
                        }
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
                    .padding(.bottom, 10)
            }

            MacHairlineDivider()

            HStack {
                Button {
                    NSApp.terminate(nil)
                } label: {
                    Label("退出程序", systemImage: "power")
                        .font(.callout)
                        .foregroundStyle(.secondary)
                }
                .buttonStyle(MacHoverMenuButtonStyle())
                Spacer()
                Button("关闭设置", action: closeSettings)
                    .keyboardShortcut(.cancelAction)
            }
            .padding(.horizontal, 20)
            .padding(.vertical, 12)
        }
        .frame(width: 500, height: 628)
        .background(NativeMacSurface(material: .windowBackground))
        .tint(AtelierTheme.accentControl)
        .onAppear {
            if server.isEmpty {
                server = store.origin.isEmpty ? QuotaStore.defaultHostedOrigin : store.origin
            }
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
            HStack(spacing: 12) {
                MacSettingsIconBadge(systemName: "checkmark.seal.fill", color: AtelierTheme.accentControl, size: 30)
                VStack(alignment: .leading, spacing: 2) {
                    Text("已登录 Switchbox 成员")
                        .font(.headline)
                    Text(URL(string: store.origin)?.host ?? store.origin)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                Spacer()
                if store.connectionFailed {
                    AtelierStatusBadge(text: "读取失败", tone: .danger)
                } else if store.memberLoaded {
                    if let percent = store.memberBalance?.remainingPercent {
                        AtelierStatusBadge(text: "剩余 \(percent)%", tone: percent <= 20 ? .danger : (percent <= 50 ? .warning : .info))
                    } else {
                        AtelierStatusBadge(text: "未分配额度", tone: .warning)
                    }
                } else {
                    AtelierStatusBadge(text: "同步中…", tone: nil)
                }
            }
            .padding(.vertical, 2)

            LabeledContent("服务地址") {
                Text(store.origin)
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .textSelection(.enabled)
            }

            HStack(spacing: 8) {
                if !store.shouldShow {
                    Text("菜单栏已隐藏，开启下方「始终显示」即可查看。")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                Spacer()
                Button("退出登录") {
                    Task {
                        do { try await store.signOutMember(); feedback = "已退出 Switchbox。" }
                        catch { feedback = "退出操作未能完成，请检查网络和本机钥匙串。" }
                    }
                }
                .disabled(store.memberSigningIn || store.busy)
                if store.shouldShow {
                    Button("查看额度") { closeSettings(); openQuota() }
                        .buttonStyle(AtelierPrimaryButton())
                }
            }
        } else {
            if verification {
                HStack(spacing: 10) {
                    MacSettingsIconBadge(systemName: "lock.shield.fill", color: Color(nsColor: .systemBlue), size: 26)
                    VStack(alignment: .leading, spacing: 1) {
                        Text("双重身份验证")
                            .font(.headline)
                        Text("请输入身份验证器生成的 6 位动态验证码")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                }
                .padding(.vertical, 1)
                LabeledContent("服务地址") {
                    Text(verbatim: server)
                        .foregroundStyle(.secondary)
                }
                SecureField("动态验证码", text: $secret, prompt: Text("6 位数字验证码"))
                    .textFieldStyle(.roundedBorder)
                    .monospacedDigit()
                    .disabled(store.memberSigningIn)
            } else {
                TextField("服务地址", text: $server, prompt: Text(verbatim: "https://sub2.ecanda.top"))
                    .textFieldStyle(.roundedBorder)
                    .disabled(store.memberSigningIn)
                TextField("成员邮箱", text: $email, prompt: Text(verbatim: "name@example.com"))
                    .textFieldStyle(.roundedBorder)
                    .disabled(store.memberSigningIn)
                SecureField("成员密码", text: $secret, prompt: Text("输入成员密码"))
                    .textFieldStyle(.roundedBorder)
                    .disabled(store.memberSigningIn)
            }
            HStack(spacing: 8) {
                if verification {
                    Button("返回登录") {
                        store.cancelMemberChallenge()
                        verification = false
                        secret = ""
                        memberError = ""
                    }
                    .disabled(store.memberSigningIn)
                } else {
                    HStack(spacing: 5) {
                        Image(systemName: "lock.fill")
                            .font(.caption2)
                            .foregroundStyle(.secondary)
                        Text("凭据仅保存于本机钥匙串")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                }
                Spacer()
                Button(store.memberSigningIn ? "处理中…" : verification ? "验证并登录" : "登录成员账号", action: connectMember)
                    .buttonStyle(AtelierPrimaryButton())
                    .keyboardShortcut(.defaultAction)
                    .disabled(store.memberSigningIn || store.busy || secret.isEmpty || (!verification && email.isEmpty))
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
