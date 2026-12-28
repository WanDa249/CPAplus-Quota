import AppKit
import SwiftUI
import ServiceManagement
import QuotaCore

@MainActor
final class QuotaStore: ObservableObject {
    enum Activity { case reading, refreshing, selecting }
    enum CodexRunMode: Equatable { case stopped, team, official }
    static let defaultHostedOrigin = Brand.cpaOnly ? "" : Brand.hostedOrigin
    @Published private(set) var memberMode: Bool = {
        if Brand.cpaOnly || Brand.memberOnly { return Brand.memberOnly }
        if Brand.defaults.object(forKey: "memberMode") == nil { return true }
        return Brand.defaults.bool(forKey: "memberMode")
    }()
    @Published private(set) var memberBalance: MemberBalance?
    @Published private(set) var memberLoaded = false
    @Published private(set) var memberUpdatedAt: Date?
    @Published private(set) var memberSigningIn = false
    @Published private(set) var availableUpdateVersion: String?
    @Published private(set) var availableUpdateAsset: MemberAPI.MacReleaseAsset?
    @Published private(set) var availablePublicUpdateAsset: CpaPublicReleaseUpdater.PublicReleaseAsset?
    @Published private(set) var checkingUpdate = false
    @Published private(set) var updatingApp = false
    @Published private(set) var updateFallbackToWeb = false
    @Published private(set) var updateCheckMessage = ""
    @Published private(set) var checkingNetwork = false
    @Published private(set) var networkDiagnosticLines: [String] = []
    @Published private(set) var officialAccounts: [OfficialAccountSlot] = []
    private var lastUpdateCheckAt = Date.distantPast
    private var memberAPI: MemberAPI?
    @Published private(set) var codexSessionID = UUID()
    private var deviceRequestID: UUID?
    private var activeCodexSwitch: UUID?
    private var challengeAPI: MemberAPI?
    private var challenge: String?
    private let memberKeychain = Keychain(service: Brand.memberKeychain)
    private var lastMemberPollAt = Date.distantPast
    private let memberIdlePollInterval: TimeInterval = 90
    @Published var result: QuotaResult?
    @Published var message = ""
    @Published private(set) var activity: Activity?
    @Published var connectionFailed = false
    @Published var codexRunning = false
    @Published var codexRunMode: CodexRunMode = .stopped
    @Published var origin: String = {
        let saved = Brand.defaults.string(forKey: "server")?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        return saved.isEmpty ? defaultHostedOrigin : saved
    }()
    @Published var alwaysShow = QuotaStore.initialAlwaysShow(Brand.defaults) {
        didSet { defaults.set(alwaysShow, forKey: "alwaysShow") }
    }
    @Published var selected = ""
    @Published var notes: [String: String] = [:]
    @Published var gate = RequestGate()
    private var api: QuotaAPI?
    private var key: String?
    private var generation = UUID()
    private var operation: Task<Void, Never>?
    private var receivedAt = Date()
    private var serverAt = Date()
    private let keychain = Keychain(service: Brand.cpaKeychain)
    private var defaults = Brand.defaults

    var account: QuotaAccount? { result?.accounts.first { $0.alias == selected } ?? result?.accounts.first }
    var configured: Bool { memberMode ? memberAPI != nil : api != nil && key != nil }
    var showsMemberSummary: Bool { memberMode && (configured || memberLoaded) }
    var busy: Bool { activity != nil }
    var acting: Bool { activity == .refreshing || activity == .selecting }
    static func initialAlwaysShow(_ defaults: UserDefaults) -> Bool {
        defaults.object(forKey: "alwaysShow") == nil || defaults.bool(forKey: "alwaysShow")
    }
    var shouldShow: Bool { !configured || alwaysShow || codexRunning }
    var canRefresh: Bool { configured && !acting && account?.supported == true && Date() >= gate.refreshAfter }
    var canChangeSelection: Bool { configured && !acting && !connectionFailed && result?.selectionSupported == true && Date() >= gate.readAfter }
    var canPreferAccount: Bool {
        canChangeSelection && account?.usable == true && account?.supported == true &&
        !(result?.selection?.mode == "manual" && result?.selection?.alias == account?.alias)
    }
    var selectionText: String {
        if connectionFailed { return "调用状态待确认，请等待重新读取。" }
        if result?.selection?.mode == "manual", let preferred = result?.accounts.first(where: { $0.alias == result?.selection?.alias }) {
            return "优先调用：" + label(preferred)
        }
        return "调用：按优先级自动排序"
    }
    var serverNow: Date { serverAt.addingTimeInterval(Date().timeIntervalSince(receivedAt)) }
    var expired: Bool { account?.expired(at: serverNow, staleAfter: result?.staleAfterSeconds) ?? false }
    var title: String {
        if memberMode {
            guard showsMemberSummary else { return "Switchbox · 请登录" }
            if let percent = memberBalance?.remainingPercent {
                return "Switchbox · \(percent)%" + (connectionFailed ? " !" : "")
            }
            if connectionFailed { return "Switchbox · 读取失败" }
            return memberLoaded ? "Switchbox · 未分配" : "Switchbox · 同步中"
        }
        let title = account?.menuTitle(expired: expired) ?? (configured ? "CPA · —" : "CPA · 设置")
        return connectionFailed && !title.hasSuffix(" !") ? title + " !" : title
    }
    var loginStatus: String {
        switch SMAppService.mainApp.status {
        case .enabled: return "已开启"
        case .requiresApproval: return "等待系统批准，请在系统设置中允许"
        case .notFound: return "不可用，请先将 App 移入应用程序目录"
        default: return "未开启"
        }
    }

    init() {
        loadPreferences()
        guard !Brand.isFixture else { return }
        refreshOfficialAccounts()
        if !memberMode {
            checkForUpdates(manual: false)
        }
        guard !origin.isEmpty else { return }
        do {
            if memberMode {
                if try memberKeychain.read(origin: origin) != nil { memberAPI = try MemberAPI(origin: origin) }
                return
            }
            key = try keychain.read(origin: origin)
            if key != nil { api = try QuotaAPI(origin: origin) }
        } catch { message = error.localizedDescription }
    }

    func refreshOfficialAccounts() {
        guard !Brand.isFixture else { return }
        officialAccounts = OfficialAccountStore.list()
    }

    func removeOfficialAccount(_ slotID: String) {
        guard !Brand.isFixture else { return }
        if (try? OfficialAccountStore.remove(slotID: slotID)) == true {
            refreshOfficialAccounts()
        }
    }
    // Isolate transport and preferences for app-state tests; never load a user's key.
    init(api: QuotaAPI, key: String, origin: String, defaults: UserDefaults) {
        self.defaults = defaults
        self.memberMode = false
        self.api = api
        self.key = key
        self.origin = origin
        loadPreferences()
    }
    // Pure in-memory synthetic initializer for offscreen UI previews and theme tests.
    init(previewMemberBalance: MemberBalance?, origin: String, message: String = "", connectionFailed: Bool = false) {
        self.defaults = UserDefaults(suiteName: "CPAplusQuota.preview." + UUID().uuidString) ?? .standard
        self.origin = origin
        self.memberMode = true
        self.memberBalance = previewMemberBalance
        self.memberLoaded = true
        self.memberUpdatedAt = previewMemberBalance != nil ? Date() : nil
        self.message = message
        self.connectionFailed = connectionFailed
    }
    init(previewResult: QuotaResult, origin: String, message: String = "", connectionFailed: Bool = false) {
        self.defaults = UserDefaults(suiteName: "CPAplusQuota.preview." + UUID().uuidString) ?? .standard
        self.origin = origin
        self.memberMode = false
        self.result = previewResult
        self.selected = previewResult.accounts.first?.alias ?? ""
        self.message = message
        self.connectionFailed = connectionFailed
    }
    init(previewSignedOutOrigin: String) {
        self.defaults = UserDefaults(suiteName: "CPAplusQuota.preview." + UUID().uuidString) ?? .standard
        self.origin = previewSignedOutOrigin
        self.memberMode = true
        self.memberLoaded = false
    }
    func loadPreferences() {
        selected = defaults.string(forKey: "primary:" + origin) ?? ""
        notes = defaults.dictionary(forKey: "notes:" + origin) as? [String: String] ?? [:]
    }
    func label(_ account: QuotaAccount) -> String {
        if let note = notes[account.alias], !note.isEmpty { return note }
        if let name = account.displayName, !name.trimmingCharacters(in: .whitespaces).isEmpty { return name }
        return "账号 · " + account.alias.replacingOccurrences(of: "账号 ", with: "").prefix(6)
    }
    func select(_ alias: String) {
        selected = alias
        defaults.set(alias, forKey: "primary:" + origin)
    }
    func canSaveNote(alias: String, origin: String) -> Bool {
        self.origin == origin && result?.accounts.contains(where: { $0.alias == alias }) == true
    }
    @discardableResult
    func saveNote(_ note: String, alias: String, origin: String) -> Bool {
        guard canSaveNote(alias: alias, origin: origin) else { return false }
        let value = String(note.trimmingCharacters(in: .whitespacesAndNewlines).prefix(40))
        notes[alias] = value.isEmpty ? nil : value
        defaults.set(notes, forKey: "notes:" + origin)
        return true
    }
    func signInMember(server: String, email: String, secret: String, verification: Bool) async throws -> Bool {
        guard !busy, !memberSigningIn else { throw APIError.invalidResponse }
        memberSigningIn = true
        defer { memberSigningIn = false }
        let next: MemberAPI
        let refresh: String?
        if verification {
            guard let pending = challengeAPI, pending.origin == (try Endpoint.normalize(server)),
                  let challenge else { throw APIError.invalidResponse }
            next = pending
            refresh = try await pending.verify(challenge: challenge, code: secret)
        } else {
            cancelMemberChallenge()
            next = try MemberAPI(origin: server)
            let login = try await next.signIn(email: email, password: secret)
            if let value = login.challenge {
                challengeAPI = next
                challenge = value
                return false
            }
            refresh = login.refresh
        }
        guard let refresh else { throw APIError.invalidResponse }
        try Task.checkCancellation()
        try memberKeychain.save(refresh, origin: next.origin)
        // A device ID is not transferable to another account, including on the same site.
        defaults.removeObject(forKey: "codexDevice:" + next.origin)
        codexSessionID = UUID()
        challengeAPI = nil
        challenge = nil
        api = nil
        key = nil
        if memberAPI !== next { memberAPI?.invalidate() }
        memberAPI = next
        memberMode = true
        memberBalance = nil
        memberLoaded = false
        result = nil
        message = ""
        connectionFailed = false
        availableUpdateVersion = nil
        availableUpdateAsset = nil
        updateFallbackToWeb = false
        updateCheckMessage = ""
        lastUpdateCheckAt = Date.distantPast
        gate = RequestGate()
        origin = next.origin
        defaults.set(origin, forKey: "server")
        defaults.set(true, forKey: "memberMode")
        loadPreferences()
        memberSigningIn = false
        read(force: true)
        return true
    }
    func cancelMemberChallenge() {
        challengeAPI?.invalidate()
        challengeAPI = nil
        challenge = nil
    }
    func signOutMember() async throws {
        guard let memberAPI, !busy, !memberSigningIn else { return }
        memberSigningIn = true
        defer { memberSigningIn = false }
        operation?.cancel()
        generation = UUID()
        let currentOrigin = memberAPI.origin
        let refresh = try memberKeychain.read(origin: currentOrigin)
        try memberKeychain.delete(origin: currentOrigin)
        defaults.removeObject(forKey: "codexDevice:" + currentOrigin)
        self.memberAPI = nil
        codexSessionID = UUID()
        memberBalance = nil
        memberLoaded = false
        availableUpdateVersion = nil
        availableUpdateAsset = nil
        updateFallbackToWeb = false
        updateCheckMessage = ""
        lastUpdateCheckAt = Date.distantPast
        message = ""
        connectionFailed = false
        lastMemberPollAt = Date.distantPast
        if let refresh {
            try? await memberAPI.signOut(refresh: refresh)
        }
        memberAPI.invalidate()
    }

    var codexSwitchInProgress: Bool { activeCodexSwitch != nil }

    var boundCodexDeviceID: Int? {
        let id = defaults.integer(forKey: "codexDevice:" + origin)
        return id > 0 ? id : nil
    }

    func checkCodexSession(_ session: UUID, origin expectedOrigin: String) throws {
        try Task.checkCancellation()
        guard codexSessionID == session, origin == expectedOrigin else { throw CancellationError() }
    }

    func beginCodexSwitch(session: UUID, origin expectedOrigin: String) throws -> UUID {
        try checkCodexSession(session, origin: expectedOrigin)
        guard activeCodexSwitch == nil else { throw CodexHistory.Failure.switchInProgress }
        let operation = UUID()
        activeCodexSwitch = operation
        return operation
    }

    func endCodexSwitch(_ operation: UUID) {
        if activeCodexSwitch == operation { activeCodexSwitch = nil }
    }

    func bindCodexDevice(id: Int, session: UUID, origin expectedOrigin: String) throws {
        try checkCodexSession(session, origin: expectedOrigin)
        guard id > 0, memberAPI?.origin == expectedOrigin else { throw APIError.unauthorized }
        defaults.set(id, forKey: "codexDevice:" + expectedOrigin)
    }

    func readCpaKey(session: UUID, origin expectedOrigin: String) throws -> String {
        try checkCodexSession(session, origin: expectedOrigin)
        guard !memberMode else { throw APIError.unauthorized }
        if let key, Endpoint.validKey(key) { return key }
        if let saved = try keychain.read(origin: expectedOrigin), Endpoint.validKey(saved) {
            self.key = saved
            return saved
        }
        throw APIError.invalidKey
    }

    private func withCodexMember<T>(
        session: UUID, origin expectedOrigin: String,
        _ work: (MemberAPI, () throws -> String?, (String) throws -> Void) async throws -> T
    ) async throws -> T {
        let deadline = Date().addingTimeInterval(15)
        while deviceRequestID != nil {
            try checkCodexSession(session, origin: expectedOrigin)
            guard Date() < deadline else { throw APIError.invalidResponse }
            try await Task.sleep(nanoseconds: 50_000_000)
        }
        try checkCodexSession(session, origin: expectedOrigin)
        guard memberMode, let client = memberAPI, client.origin == expectedOrigin else { throw APIError.unauthorized }
        guard !memberSigningIn else { throw APIError.invalidResponse }
        let requestID = UUID()
        deviceRequestID = requestID
        defer { if deviceRequestID == requestID { deviceRequestID = nil } }
        // Avoid concurrent refresh-token rotation with the balance reader.
        await operation?.value
        try checkCodexSession(session, origin: expectedOrigin)
        guard memberAPI === client, !memberSigningIn else { throw APIError.unauthorized }
        let result = try await work(client, {
            try self.checkCodexSession(session, origin: expectedOrigin)
            guard self.memberAPI === client, !self.memberSigningIn else { throw APIError.unauthorized }
            return try self.memberKeychain.read(origin: expectedOrigin)
        }, { refresh in
            try self.checkCodexSession(session, origin: expectedOrigin)
            guard self.memberAPI === client, !self.memberSigningIn else { throw APIError.unauthorized }
            try self.memberKeychain.save(refresh, origin: expectedOrigin)
        })
        try checkCodexSession(session, origin: expectedOrigin)
        guard memberAPI === client, !memberSigningIn else { throw APIError.unauthorized }
        return result
    }

    func listCodexDeviceOptions(session: UUID, origin: String) async throws -> [MemberAPI.CodexDeviceOption] {
        try await withCodexMember(session: session, origin: origin) { client, load, save in
            try await client.codexDeviceOptions(load: load, save: save)
        }
    }

    func resolveCodexKey(option: MemberAPI.CodexDeviceOption, session: UUID, origin: String) async throws -> (deviceID: Int, key: String) {
        try await withCodexMember(session: session, origin: origin) { client, load, save in
            try await client.resolveCodexKey(option: option, load: load, save: save)
        }
    }

    func codexMemberID(session: UUID, origin: String) async throws -> Int {
        try await withCodexMember(session: session, origin: origin) { client, load, save in
            try await client.accountID(load: load, save: save)
        }
    }

    func validateHandoff(_ handoff: CodexHandoff, session: UUID) async throws {
        let account = try await codexMemberID(session: session, origin: handoff.origin)
        guard account == handoff.memberID else { throw APIError.forbidden }
    }

    func configure(server: String, replacementKey: String) throws {
        guard !memberSigningIn, !(memberMode && busy) else { throw APIError.invalidResponse }
        let normalized = try Endpoint.normalize(server)
        // Changing servers never reuses the old server's secret.
        let nextKey: String
        if replacementKey.isEmpty && normalized == origin, let key { nextKey = key }
        else {
            guard Endpoint.validKey(replacementKey) else { throw APIError.invalidKey }
            nextKey = replacementKey
        }
        let nextAPI = try QuotaAPI(origin: normalized)
        try keychain.save(nextKey, origin: normalized)
        codexSessionID = UUID()
        operation?.cancel()
        generation = UUID()
        result = nil
        activity = nil
        connectionFailed = false
        gate = RequestGate()
        origin = normalized
        memberMode = false
        memberAPI?.invalidate()
        memberAPI = nil
        memberBalance = nil
        memberLoaded = false
        availableUpdateVersion = nil
        availableUpdateAsset = nil
        availablePublicUpdateAsset = nil
        updateFallbackToWeb = false
        updateCheckMessage = ""
        lastUpdateCheckAt = Date.distantPast
        defaults.set(false, forKey: "memberMode")
        key = nextKey
        api = nextAPI
        message = ""
        defaults.set(normalized, forKey: "server")
        loadPreferences()
        read(force: true)
    }
    func forgetKey() throws {
        try keychain.delete(origin: origin)
        codexSessionID = UUID()
        operation?.cancel()
        generation = UUID()
        key = nil
        api = nil
        result = nil
        activity = nil
        connectionFailed = false
        message = "已删除此服务的 Keychain 密钥。"
    }
    func setLogin(_ enabled: Bool) throws {
        if enabled { try SMAppService.mainApp.register() }
        else { try SMAppService.mainApp.unregister() }
        objectWillChange.send()
    }
    func read(force: Bool = false, popoverVisible: Bool = false) {
        guard !memberSigningIn, !busy, Date() >= gate.readAfter, force || shouldShow else { return }
        if memberMode {
            guard deviceRequestID == nil, let client = memberAPI else { return }
            if !force && !popoverVisible && !codexRunning && Date().timeIntervalSince(lastMemberPollAt) < memberIdlePollInterval {
                return
            }
            operation?.cancel()
            generation = UUID()
            let version = generation
            lastMemberPollAt = Date()
            activity = .reading
            operation = Task { [weak self] in
                defer {
                    if let self, version == self.generation {
                        self.activity = nil
                    }
                }
                do {
                    guard let self else { return }
                    let balance = try await client.read(
                        load: { try self.memberKeychain.read(origin: client.origin) },
                        save: { try self.memberKeychain.save($0, origin: client.origin) })
                    guard !Task.isCancelled, version == self.generation else { return }
                    self.memberBalance = balance
                    self.memberLoaded = true
                    self.memberUpdatedAt = Date()
                    self.message = ""
                    self.connectionFailed = false
                    self.gate.success()
                    if Date().timeIntervalSince(self.lastUpdateCheckAt) >= 6 * 3600 {
                        self.checkForUpdates(manual: false)
                    }
                } catch {
                    guard let self, !Task.isCancelled, version == self.generation else { return }
                    let apiError = error as? APIError
                    if apiError == .unauthorized || apiError == .forbidden {
                        self.memberBalance = nil
                        self.memberLoaded = false
                        self.memberAPI?.invalidate()
                        self.memberAPI = nil
                        self.codexSessionID = UUID()
                        self.message = "成员登录已失效，请在设置中重新登录。"
                    } else {
                        self.message = "暂时无法读取 Switchbox 成员额度。"
                    }
                    self.connectionFailed = true
                    self.gate.failure(error, now: Date())
                }
            }
        } else {
            request(refresh: false)
        }
    }
    func checkForUpdates(manual: Bool = false) {
        guard !Brand.isFixture, !checkingUpdate, !updatingApp, !memberSigningIn else { return }
        let publicCpa = !memberMode
        if !publicCpa, memberAPI == nil {
            if manual {
                updateCheckMessage = "请先登录团队账号后再检查更新"
            }
            return
        }
        if !manual && Date().timeIntervalSince(lastUpdateCheckAt) < 6 * 3600 { return }
        lastUpdateCheckAt = Date()
        checkingUpdate = true
        updateFallbackToWeb = false
        if manual { updateCheckMessage = "正在检查更新…" }
        let currentVersion = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.1.24"
        let session = codexSessionID
        let client = memberAPI
        let expectedOrigin = client?.origin ?? origin
        Task { [weak self] in
            defer { self?.checkingUpdate = false }
            do {
                guard let self else { return }
                if publicCpa {
                    let latest = try await CpaPublicReleaseUpdater.fetchLatestMacRelease(userAgentVersion: currentVersion)
                    guard !self.memberMode else { return }
                    if let latest, CpaPublicReleaseUpdater.isNewerVersion(latest.version, than: currentVersion) {
                        self.availableUpdateAsset = nil
                        self.availablePublicUpdateAsset = latest
                        self.availableUpdateVersion = latest.version
                        self.updateCheckMessage = "发现新版本 v\(latest.version)"
                    } else {
                        self.availableUpdateAsset = nil
                        self.availablePublicUpdateAsset = nil
                        self.availableUpdateVersion = nil
                        if manual { self.updateCheckMessage = "已是最新版本（v\(currentVersion)）" }
                    }
                } else if let client {
                    let latest = try await client.latestMacRelease(
                        load: { try self.memberKeychain.read(origin: expectedOrigin) },
                        save: { try self.memberKeychain.save($0, origin: expectedOrigin) }
                    )
                    guard self.codexSessionID == session, self.origin == expectedOrigin else { return }
                    if let latest, MemberAPI.isNewerVersion(latest.version, than: currentVersion) {
                        self.availablePublicUpdateAsset = nil
                        self.availableUpdateAsset = latest
                        self.availableUpdateVersion = latest.version
                        self.updateCheckMessage = "发现新版本 v\(latest.version)"
                    } else {
                        self.availablePublicUpdateAsset = nil
                        self.availableUpdateAsset = nil
                        self.availableUpdateVersion = nil
                        if manual { self.updateCheckMessage = "已是最新版本（v\(currentVersion)）" }
                    }
                }
            } catch {
                guard let self else { return }
                if !publicCpa, self.codexSessionID != session { return }
                if manual { self.updateCheckMessage = "暂时无法检查更新" }
            }
        }
    }
    func installAvailableUpdate() {
        guard !Brand.isFixture, !updatingApp, !checkingUpdate, !memberSigningIn else { return }
        let publicCpa = !memberMode
        let currentVersion = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.1.24"
        if publicCpa {
            guard let asset = availablePublicUpdateAsset else { return }
            updatingApp = true
            updateFallbackToWeb = false
            updateCheckMessage = "准备更新到 v\(asset.version)…"
            Task { [weak self] in
                do {
                    guard let self else { return }
                    try await AppUpdater.downloadExtractAndReplacePublic(
                        asset: asset,
                        userAgentVersion: currentVersion,
                        onStatus: { [weak self] message in
                            self?.updateCheckMessage = message
                        }
                    )
                } catch {
                    guard let self else { return }
                    self.updatingApp = false
                    self.updateFallbackToWeb = true
                    self.updateCheckMessage = error.localizedDescription
                }
            }
            return
        }
        guard let client = memberAPI, let asset = availableUpdateAsset else { return }
        updatingApp = true
        updateFallbackToWeb = false
        updateCheckMessage = "准备更新到 v\(asset.version)…"
        let session = codexSessionID
        let expectedOrigin = client.origin
        Task { [weak self] in
            do {
                guard let self else { return }
                try await AppUpdater.downloadExtractAndReplace(
                    asset: asset,
                    client: client,
                    load: { try self.memberKeychain.read(origin: expectedOrigin) },
                    save: { try self.memberKeychain.save($0, origin: expectedOrigin) },
                    onStatus: { [weak self] message in
                        guard let self, self.codexSessionID == session else { return }
                        self.updateCheckMessage = message
                    }
                )
            } catch {
                guard let self, self.codexSessionID == session else { return }
                self.updatingApp = false
                self.updateFallbackToWeb = true
                self.updateCheckMessage = error.localizedDescription
            }
        }
    }
    func runNetworkSelfCheck() {
        guard !memberMode, !checkingNetwork else { return }
        let targetOrigin = origin.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !targetOrigin.isEmpty else {
            networkDiagnosticLines = ["请先填写服务地址"]
            return
        }
        checkingNetwork = true
        networkDiagnosticLines = ["正在匿名检测线路…"]
        Task { [weak self] in
            let checks = await CpaRoutes.diagnose(origin: targetOrigin)
            guard let self else { return }
            self.networkDiagnosticLines = checks.map { c in
                "\(c.label)（\(c.origin)）：\(c.succeeded)/\(c.attempts) · \(c.detail)"
            }
            self.checkingNetwork = false
        }
    }
    func refresh() {
        guard canRefresh else { return }
        gate.beginRefresh(now: Date())
        request(refresh: true)
    }
    func preferAccount(_ alias: String?) {
        guard canChangeSelection else { return }
        if let alias {
            guard result?.accounts.contains(where: { $0.alias == alias && $0.usable && $0.supported == true }) == true else { return }
        }
        request(refresh: false, changeSelection: true, preferredAlias: alias)
    }
    private func request(refresh: Bool, changeSelection: Bool = false, preferredAlias: String? = nil) {
        guard let api, let key else { return }
        // Explicit actions can replace a passive GET. Its late completion cannot update this operation.
        operation?.cancel()
        generation = UUID()
        let version = generation
        let alias = account?.alias
        activity = changeSelection ? .selecting : refresh ? .refreshing : .reading
        if refresh { message = "正在查询额度…" }
        if changeSelection { message = "正在切换调用账号…" }
        operation = Task { [weak self] in
            do {
                let data: QuotaResult
                if changeSelection { data = try await api.selectAccount(key: key, alias: preferredAlias) }
                else if refresh, let alias { data = try await api.refresh(key: key, alias: alias) }
                else { data = try await api.read(key: key) }
                guard let self, !Task.isCancelled, version == self.generation else { return }
                let previousSelection = self.result?.selection
                self.result = data
                self.connectionFailed = false
                self.receivedAt = Date()
                self.serverAt = parseDate(data.serverTime) ?? self.receivedAt
                self.message = refresh ? data.refreshFeedback : ""
                if changeSelection {
                    let confirmed = preferredAlias == nil ? data.selection?.mode == "auto" :
                        data.selection?.mode == "manual" && data.selection?.alias == preferredAlias
                    self.message = confirmed ? (preferredAlias == nil ? "已恢复按优先级自动排序。" : "已优先使用所选账号。") :
                        "服务器未确认所选账号；已同步当前调用状态。"
                }
                self.gate.success()
                if data.refreshStatus == "deferred" || data.refreshStatus == "error" {
                    self.gate.failure(APIError.http(429, 60), now: Date())
                }
                if Date().timeIntervalSince(self.lastUpdateCheckAt) >= 6 * 3600 {
                    self.checkForUpdates(manual: false)
                }
                if let selection = data.selection, selection.mode == "manual", let alias = selection.alias,
                   changeSelection || previousSelection != selection {
                    self.select(alias)
                } else if data.selection?.mode == "auto", changeSelection || previousSelection?.mode == "manual", let first = data.accounts.first {
                    self.select(first.alias)
                } else if !data.accounts.contains(where: { $0.alias == self.selected }), let first = data.accounts.first {
                    self.select(first.alias)
                }
            } catch {
                guard let self, !Task.isCancelled, version == self.generation else { return }
                // Never show raw server bodies, URLs, or credential-bearing transport errors.
                self.message = (error as? APIError)?.localizedDescription ?? "连接失败，请检查网络、HTTPS 证书与服务地址；显示上次结果。"
                let authorizationError = (error as? APIError) == .unauthorized || (error as? APIError) == .forbidden
                if changeSelection && !authorizationError { self.message = "切换未确认，请等待重新读取调用状态后再试；不会自动重发切换请求。" }
                self.connectionFailed = true
                if let apiError = error as? APIError, apiError == .unauthorized || apiError == .forbidden { self.result = nil }
                self.gate.failure(error, now: Date())
            }
            guard let self, version == self.generation else { return }
            self.activity = nil
        }
    }
}
