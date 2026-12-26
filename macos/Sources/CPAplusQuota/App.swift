import AppKit
import Darwin
import SwiftUI
import Combine
import QuotaCore

@main
struct CPAplusQuotaApp {
    @MainActor static func main() {
        let app = NSApplication.shared
        var instance: Int32?
        if !Brand.isFixture {
            do {
                instance = try Brand.acquireInstance()
                guard instance != nil else { return }
            } catch {
                let alert = NSAlert(error: error)
                alert.runModal()
                return
            }
        }
        defer { if let instance { close(instance) } }
        Brand.migrate()
        let delegate = AppDelegate()
        app.delegate = delegate
        app.setActivationPolicy(.accessory)
        withExtendedLifetime(delegate) { app.run() }
    }
}

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    private let store = QuotaStore()
    private var item: NSStatusItem!
    private let popover = NSPopover()
    private var settings: NSWindow?
    private var codex: NSWindow?
    private var codexWindowSession: UUID?
    private var codexWindowDevice: Int?
    private var handoffTask: Task<Void, Never>?
    private var timer: Timer?
    private var changes: AnyCancellable?
    private var workspaceObservation: NSKeyValueObservation?
    // Cache signature checks for the lifetime of a running process, verified off-main-thread.
    private var identities: [pid_t: (Date?, Bool)] = [:]
    private var verifyingPids: Set<pid_t> = []
    private lazy var menuBarIcon: NSImage = Brand.cpaOnly ? Self.cpaMenuBarIcon() : AtelierIcons.menuBarImage()
    private var lastMenuBarSignature: (Bool, String, String)?

    private static func cpaMenuBarIcon() -> NSImage {
        let image = NSImage(systemSymbolName: "gauge.with.dots.needle.50percent", accessibilityDescription: Brand.name)
            ?? NSImage(size: NSSize(width: 16, height: 16))
        image.isTemplate = true
        return image
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.applicationIconImage = NSImage(named: "AppIcon") ?? AtelierIcons.appIconImage(size: 256)
        if let idx = CommandLine.arguments.firstIndex(of: "--render-previews"),
           idx + 1 < CommandLine.arguments.count {
            let outputDir = URL(fileURLWithPath: CommandLine.arguments[idx + 1], isDirectory: true)
            PreviewRenderer.renderAll(to: outputDir)
            NSApp.terminate(nil)
            return
        }
        item = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        item.button?.target = self
        item.button?.action = #selector(togglePopover)
        item.button?.image = menuBarIcon
        item.button?.imagePosition = .imageLeading
        item.button?.font = NSFont.monospacedDigitSystemFont(ofSize: 12, weight: .regular)
        popover.behavior = .transient
        popover.animates = true
        popover.contentViewController = NSHostingController(rootView: QuotaDetail(
            store: store, openSettings: { [weak self] in self?.showSettings() },
            openCodex: { [weak self] in self?.showCodex() },
            openOfficialCodex: { [weak self] in self?.openOfficialCodex() },
            openOfficialAccount: { [weak self] slotID, prepareNew in self?.openOfficialCodex(slotID: slotID, prepareNewLogin: prepareNew) }))
        changes = store.objectWillChange.sink { [weak self] _ in
            DispatchQueue.main.async {
                guard let self else { return }
                self.updateItem()
                if let session = self.codexWindowSession, session != self.store.codexSessionID {
                    self.codex?.close()
                    self.codex = nil
                    self.codexWindowSession = nil
                    self.codexWindowDevice = nil
                }
            }
        }
        let center = NSWorkspace.shared.notificationCenter
        for name in [NSWorkspace.didLaunchApplicationNotification, NSWorkspace.didTerminateApplicationNotification, NSWorkspace.didWakeNotification] {
            center.addObserver(self, selector: #selector(workspaceChanged), name: name, object: nil)
        }
        workspaceObservation = NSWorkspace.shared.observe(\.runningApplications, options: [.new]) { [weak self] _, _ in
            DispatchQueue.main.async { self?.scanCodex() }
        }
        scanCodex()
        updateItem()
        store.read()
        if Brand.memberOnly && !Brand.isFixture {
            warnIfLegacyMemberAppRunning()
        }
        if !store.configured { showSettings() }
        if CommandLine.arguments.contains("--smoke-test") {
            // CI verifies launch/exit only. This is not desktop interaction acceptance.
            DispatchQueue.main.asyncAfter(deadline: .now() + 4) { NSApp.terminate(nil) }
        }
    }
    private func warnIfLegacyMemberAppRunning() {
        let legacyApps = NSWorkspace.shared.runningApplications.filter {
            $0.bundleIdentifier == Brand.legacyDomain && !$0.isTerminated
        }
        guard !legacyApps.isEmpty,
              let old = Brand.defaults.persistentDomain(forName: Brand.legacyDomain),
              (old["memberMode"] as? Bool) == true else { return }
        let alert = NSAlert()
        alert.messageText = "检测到旧版 CPAplus 仍在运行"
        alert.informativeText = "旧版未拆分应用与当前 Switchbox 共用成员登录凭据，同时运行可能导致登录状态互踢。请退出旧版 CPAplusQuota 并在系统登录项中停用旧版。"
        alert.addButton(withTitle: "知道了")
        NSApp.activate(ignoringOtherApps: true)
        alert.runModal()
    }
    func application(_ application: NSApplication, open urls: [URL]) {
        guard !Brand.cpaOnly, let handoff = urls.lazy.compactMap({ CodexHandoff(url: $0) }).first else { return }
        guard store.configured, store.memberMode else { showSettings(); return }
        handoffTask?.cancel()
        let session = store.codexSessionID
        handoffTask = Task { [weak self] in
            guard let self else { return }
            do {
                try await self.store.validateHandoff(handoff, session: session)
                self.showCodex(preselectedDeviceID: handoff.deviceID)
            } catch is CancellationError {
                return
            } catch {
                let alert = NSAlert()
                alert.messageText = "无法打开此设备链接"
                alert.informativeText = "请使用当前登录的团队站点和成员账号，返回网页重新复制设备链接。"
                NSApp.activate(ignoringOtherApps: true)
                alert.runModal()
            }
        }
    }
    @objc private func workspaceChanged() { scanCodex() }
    private func scanCodex() {
        let candidates = NSWorkspace.shared.runningApplications.filter { $0.bundleIdentifier == CodexIdentity.bundleID && !$0.isTerminated }
        let pids = Set(candidates.map(\.processIdentifier))
        identities = identities.filter { pids.contains($0.key) }
        verifyingPids = verifyingPids.intersection(pids)

        var verifiedCandidates: [NSRunningApplication] = []
        for app in candidates {
            let pid = app.processIdentifier
            if let cached = identities[pid], cached.0 == app.launchDate {
                if cached.1 { verifiedCandidates.append(app) }
            } else if let url = app.bundleURL, !verifyingPids.contains(pid) {
                verifyingPids.insert(pid)
                let launchDate = app.launchDate
                Task { @MainActor [weak self] in
                    let verified = await CodexIdentity.verifiedBundleAsync(at: url)
                    guard let self else { return }
                    self.verifyingPids.remove(pid)
                    self.identities[pid] = (launchDate, verified)
                    self.applyCodexRunningState()
                }
            }
        }
        applyCodexRunningState(knownCandidates: verifiedCandidates)
    }
    private func isRecordedTeamCodex(_ app: NSRunningApplication) -> Bool {
        guard let launchDate = app.launchDate else { return false }
        for (key, value) in Brand.defaults.dictionaryRepresentation() where key.hasPrefix("teamProcess:") {
            guard let record = value as? [String: Any],
                  (record["pid"] as? Int) == Int(app.processIdentifier),
                  let saved = record["started"] as? Date,
                  abs(saved.timeIntervalSince(launchDate)) < 2.0 else { continue }
            return true
        }
        return false
    }
    private func applyCodexRunningState(knownCandidates: [NSRunningApplication]? = nil) {
        let verifiedApps = knownCandidates ?? NSWorkspace.shared.runningApplications.filter { app in
            guard app.bundleIdentifier == CodexIdentity.bundleID, !app.isTerminated,
                  let cached = identities[app.processIdentifier], cached.0 == app.launchDate else { return false }
            return cached.1
        }
        let running = !verifiedApps.isEmpty
        let mode: QuotaStore.CodexRunMode
        if !running {
            mode = .stopped
        } else if verifiedApps.contains(where: { isRecordedTeamCodex($0) }) {
            mode = .team
        } else {
            mode = .official
        }
        let becameVisible = running && !store.codexRunning
        if running != store.codexRunning { store.codexRunning = running }
        if mode != store.codexRunMode { store.codexRunMode = mode }
        updateItem()
        if becameVisible { store.read(force: true) }
    }
    private func updateItem() {
        guard item != nil else { return }
        let visible = store.shouldShow
        if !visible {
            timer?.invalidate()
            timer = nil
        } else if timer == nil {
            timer = Timer.scheduledTimer(withTimeInterval: 15, repeats: true) { [weak self] _ in
                Task { @MainActor in
                    guard let self, self.store.shouldShow else { return }
                    self.scanCodex()
                    self.store.read(popoverVisible: self.popover.isShown)
                }
            }
        }
        let title = " " + store.title
        let brand = store.memberMode ? "Switchbox" : "CPAplus"
        let modeSuffix: String
        switch store.codexRunMode {
        case .team: modeSuffix = store.memberMode ? " · 团队 Codex 运行中" : " · CPA Codex 运行中"
        case .official: modeSuffix = " · 个人 Codex 运行中"
        case .stopped: modeSuffix = ""
        }
        let tip = brand + " · " + (store.memberMode ? store.title : (store.account.map(store.label) ?? "设置")) + modeSuffix
        let nextSig = (visible, title, tip)
        if let prev = lastMenuBarSignature, prev == nextSig {
            return
        }
        lastMenuBarSignature = nextSig
        item.isVisible = visible
        if item.button?.image !== menuBarIcon {
            item.button?.image = menuBarIcon
            item.button?.imagePosition = .imageLeading
        }
        item.button?.title = title
        item.button?.toolTip = tip
        item.button?.setAccessibilityLabel("\(brand) 额度，" + store.title)
        if !visible { popover.performClose(nil) }
    }
    @objc private func togglePopover() {
        if let settings, settings.isVisible, !store.showsMemberSummary {
            NSApp.activate(ignoringOtherApps: true)
            settings.makeKeyAndOrderFront(nil)
            return
        }
        if popover.isShown { popover.performClose(nil) }
        else { showQuota() }
    }
    private func showQuota() {
        guard let button = item.button else { return }
        popover.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)
        store.read(force: false, popoverVisible: true)
    }
    private func showSettings() {
        popover.performClose(nil)
        if settings == nil {
            let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 500, height: 628),
                                  styleMask: [.titled, .closable, .miniaturizable, .fullSizeContentView], backing: .buffered, defer: false)
            window.title = Brand.title + "设置"
            window.titlebarAppearsTransparent = true
            window.titleVisibility = .hidden
            window.isMovableByWindowBackground = true
            window.isReleasedWhenClosed = false
            window.contentViewController = NSHostingController(rootView: SettingsView(
                store: store, closeSettings: { [weak window] in window?.performClose(nil) },
                openQuota: { [weak self] in self?.showQuota() },
                openOfficialAccount: { [weak self] slotID, prepareNew in self?.openOfficialCodex(slotID: slotID, prepareNewLogin: prepareNew) }))
            window.center()
            settings = window
        }
        NSApp.activate(ignoringOtherApps: true)
        settings?.makeKeyAndOrderFront(nil)
        store.refreshOfficialAccounts()
        store.read(force: true)
    }
    private func confirmLaunch(title: String, detail: String) -> Bool {
        if Brand.defaults.object(forKey: "confirmCodexLaunch") as? Bool == false { return true }
        let alert = NSAlert()
        alert.messageText = title
        alert.informativeText = detail
        alert.addButton(withTitle: "继续")
        alert.addButton(withTitle: "取消").keyEquivalent = "\u{1b}"
        alert.showsSuppressionButton = true
        alert.suppressionButton?.title = "以后不再询问"
        NSApp.activate(ignoringOtherApps: true)
        guard alert.runModal() == .alertFirstButtonReturn else { return false }
        if alert.suppressionButton?.state == .on {
            Brand.defaults.set(false, forKey: "confirmCodexLaunch")
        }
        return true
    }
    private func openOfficialCodex(slotID: String? = nil, prepareNewLogin: Bool = false) {
        popover.performClose(nil)
        let runningCodex = NSWorkspace.shared.runningApplications.contains {
            $0.bundleIdentifier == CodexIdentity.bundleID && !$0.isTerminated
        }
        let runningProxy = NSWorkspace.shared.runningApplications.contains {
            $0.bundleIdentifier == CodexIdentity.bundleID && !$0.isTerminated && isRecordedTeamCodex($0)
        }
        let needsQuit = runningProxy || (runningCodex && (slotID != nil || prepareNewLogin))
        let targetSlot = slotID.flatMap { id in store.officialAccounts.first { $0.id == id } }
        let title: String
        let detail: String
        if prepareNewLogin {
            title = "登录新的官方 ChatGPT 账号？"
            detail = needsQuit
                ? "将先保存当前官方账号并退出 Codex 窗口，随后打开官方 Codex 供新账号登录（聊天记录共用）。"
                : "将先保存当前官方账号，清空活动登录并打开官方 Codex 供新账号登录（聊天记录共用）。"
        } else if let targetSlot {
            title = "切换到官方账号 \(targetSlot.label)？"
            detail = needsQuit
                ? "将先退出当前运行的 Codex 窗口，恢复该账号本地登录态免重登启动（聊天记录共用）。"
                : "将直接恢复该账号本地登录态免重登启动官方 Codex（聊天记录共用）。"
        } else {
            title = "打开官方 Codex？"
            detail = runningProxy
                ? "将先退出当前运行的 \(store.memberMode ? "团队" : "CPA") Codex 窗口，再以官方个人配置启动（聊天记录共用）。"
                : "聊天记录共用，将使用官方 Codex 的登录与连接。"
        }
        guard confirmLaunch(title: title, detail: detail) else { return }
        Task {
            do {
                let app = try await CodexIdentity.verifiedDesktop()
                if needsQuit {
                    try await CodexIdentity.requestGracefulQuitOfRunningCodex(ownsWindow: { [weak self] app in
                        guard let self else { return false }
                        return (slotID != nil || prepareNewLogin) ? true : self.isRecordedTeamCodex(app)
                    }, confirm: { true })
                }
                if prepareNewLogin {
                    try OfficialAccountStore.prepareNewLogin()
                } else if let slotID {
                    try OfficialAccountStore.switchTo(slotID: slotID)
                } else {
                    OfficialAccountStore.sync()
                }
                store.refreshOfficialAccounts()
                try await launchOfficialCodex(app)
            } catch {
                let alert = NSAlert()
                alert.messageText = "无法打开官方 Codex"
                alert.informativeText = error.localizedDescription
                NSApp.activate(ignoringOtherApps: true)
                alert.runModal()
            }
        }
    }

    private func launchOfficialCodex(_ app: URL, thread: UUID? = nil) async throws {
        let runningOfficial = NSWorkspace.shared.runningApplications.contains {
            $0.bundleIdentifier == CodexIdentity.bundleID && !$0.isTerminated && !isRecordedTeamCodex($0)
        }
        if runningOfficial {
            if let thread, let deepLink = URL(string: "codex://threads/" + thread.uuidString.lowercased()) {
                NSWorkspace.shared.open(deepLink)
                return
            }
            let configuration = NSWorkspace.OpenConfiguration()
            configuration.createsNewApplicationInstance = false
            _ = try await NSWorkspace.shared.openApplication(at: app, configuration: configuration)
            return
        }
        let configuration = NSWorkspace.OpenConfiguration()
        configuration.createsNewApplicationInstance = true
        let teamEnvironment: Set<String> = [
            "CODEX_HOME", "CODEX_SQLITE_HOME", "CODEX_API_KEY", "CODEX_ACCESS_TOKEN",
            "OPENAI_API_KEY", "OPENAI_BASE_URL", "CODEX_ELECTRON_USER_DATA_PATH",
            "SUB2_CODEX_API_KEY", "CODEX_CLI_PATH", "CODEX_APP_RUNTIME_CLI_PATH",
            "SWITCHBOX_MODEL_KEY"
        ]
        configuration.environment = ProcessInfo.processInfo.environment.filter {
            !teamEnvironment.contains($0.key)
        }
        if let thread { configuration.arguments = ["codex://threads/" + thread.uuidString.lowercased()] }
        let started = try await NSWorkspace.shared.openApplication(at: app, configuration: configuration)
        guard !started.isTerminated else { throw CodexHistory.Failure.officialLaunch }
        scanCodex()
    }

    private func showCodex(preselectedDeviceID: Int? = nil) {
        popover.performClose(nil)
        if let codex, codex.isVisible, codexWindowSession == store.codexSessionID,
           preselectedDeviceID == nil || codexWindowDevice == preselectedDeviceID || store.codexSwitchInProgress {
            codex.makeKeyAndOrderFront(nil)
            NSApp.activate(ignoringOtherApps: true)
            return
        }
        codex?.close()
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 540, height: 420),
                              styleMask: [.titled, .closable, .resizable, .fullSizeContentView], backing: .buffered, defer: false)
        window.minSize = NSSize(width: 492, height: 360)
        window.title = store.memberMode ? "Switchbox" : "CPAplus"
        window.titlebarAppearsTransparent = true
        window.titleVisibility = .hidden
        window.isMovableByWindowBackground = true
        window.isReleasedWhenClosed = false
        let proxyLabel = store.memberMode ? "团队 Codex" : "CPA Codex"
        window.contentViewController = NSHostingController(rootView: CodexView(
            origin: store.origin,
            store: store,
            sessionID: store.codexSessionID,
            openOfficial: { [weak self] in self?.openOfficialCodex() },
            continueInOfficial: { [weak self] app, thread in
                guard let self else { throw CancellationError() }
                try await self.launchOfficialCodex(app, thread: thread)
            },
            preselectedDeviceID: preselectedDeviceID,
            confirmQuit: { [weak self] in
                guard let self else { return false }
                let detail: String
                switch self.store.codexRunMode {
                case .team:
                    detail = "将重启当前\(proxyLabel)窗口。若仍有回答正在生成，请等待完成后再切换并保存工作。"
                case .official:
                    detail = "将关闭正在运行的个人 Codex 窗口。若仍有回答正在生成，请等待完成后再切换并保存工作。"
                case .stopped:
                    detail = "将关闭当前 Codex 窗口。若仍有回答正在生成，请等待完成后再切换并保存工作。"
                }
                return self.confirmLaunch(title: "切换到\(proxyLabel)？", detail: detail)
            },
            close: { [weak window] in window?.performClose(nil) }
        ))
        window.center()
        codex = window
        codexWindowSession = store.codexSessionID
        codexWindowDevice = preselectedDeviceID
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
    }
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        showSettings()
        return true
    }
    func applicationWillTerminate(_ notification: Notification) {
        timer?.invalidate()
        handoffTask?.cancel()
        NSWorkspace.shared.notificationCenter.removeObserver(self)
        workspaceObservation?.invalidate()
    }
}
