import AppKit
import SwiftUI
import Combine
import QuotaCore

@main
struct CPAplusQuotaApp {
    @MainActor static func main() {
        let app = NSApplication.shared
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
    private var timer: Timer?
    private var changes: AnyCancellable?
    private var workspaceObservation: NSKeyValueObservation?
    // Cache signature checks for the lifetime of a running process, not every 15-second tick.
    private var identities: [pid_t: (Date?, Bool)] = [:]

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
        item.button?.image = AtelierIcons.menuBarImage()
        item.button?.imagePosition = .imageLeading
        item.button?.font = NSFont.monospacedDigitSystemFont(ofSize: 12, weight: .regular)
        popover.behavior = .transient
        popover.animates = false
        popover.contentViewController = NSHostingController(rootView: QuotaDetail(
            store: store, openSettings: { [weak self] in self?.showSettings() },
            openCodex: { [weak self] in self?.showCodex() },
            openOfficialCodex: { [weak self] in self?.openOfficialCodex() }))
        changes = store.objectWillChange.sink { [weak self] _ in
            DispatchQueue.main.async { self?.updateItem() }
        }
        let center = NSWorkspace.shared.notificationCenter
        for name in [NSWorkspace.didLaunchApplicationNotification, NSWorkspace.didTerminateApplicationNotification, NSWorkspace.didWakeNotification] {
            center.addObserver(self, selector: #selector(workspaceChanged), name: name, object: nil)
        }
        workspaceObservation = NSWorkspace.shared.observe(\.runningApplications, options: [.new]) { [weak self] _, _ in
            DispatchQueue.main.async { self?.scanCodex() }
        }
        timer = Timer.scheduledTimer(withTimeInterval: 15, repeats: true) { [weak self] _ in
            Task { @MainActor in
                self?.scanCodex()
                self?.store.read()
                self?.store.objectWillChange.send()
            }
        }
        scanCodex()
        updateItem()
        store.read()
        if !store.configured { showSettings() }
        if CommandLine.arguments.contains("--smoke-test") {
            // CI verifies launch/exit only. This is not desktop interaction acceptance.
            DispatchQueue.main.asyncAfter(deadline: .now() + 4) { NSApp.terminate(nil) }
        }
    }
    @objc private func workspaceChanged() { scanCodex() }
    private func scanCodex() {
        let candidates = NSWorkspace.shared.runningApplications.filter { $0.bundleIdentifier == CodexIdentity.bundleID && !$0.isTerminated }
        let pids = Set(candidates.map(\.processIdentifier))
        identities = identities.filter { pids.contains($0.key) }
        let running = candidates.contains { app in
            if let cached = identities[app.processIdentifier], cached.0 == app.launchDate { return cached.1 }
            let verified = CodexIdentity.verified(app)
            identities[app.processIdentifier] = (app.launchDate, verified)
            return verified
        }
        let becameVisible = running && !store.codexRunning
        if running != store.codexRunning { store.codexRunning = running }
        updateItem()
        if becameVisible { store.read() }
    }
    private func updateItem() {
        guard item != nil else { return }
        item.isVisible = store.shouldShow
        item.button?.image = AtelierIcons.menuBarImage()
        item.button?.imagePosition = .imageLeading
        item.button?.title = " " + store.title
        let brand = store.memberMode ? "Switchbox" : "CPAplus"
        item.button?.toolTip = brand + " · " + (store.memberMode ? store.title : (store.account.map(store.label) ?? "设置"))
        item.button?.setAccessibilityLabel("\(brand) 额度，" + store.title)
        if !store.shouldShow { popover.performClose(nil) }
    }
    @objc private func togglePopover() {
        if let settings, settings.isVisible {
            NSApp.activate(ignoringOtherApps: true)
            settings.makeKeyAndOrderFront(nil)
            return
        }
        guard let button = item.button else { return }
        if popover.isShown { popover.performClose(nil) }
        else { popover.show(relativeTo: button.bounds, of: button, preferredEdge: .minY) }
    }
    private func showSettings() {
        popover.performClose(nil)
        if settings == nil {
            let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 500, height: 600),
                                  styleMask: [.titled, .closable, .miniaturizable], backing: .buffered, defer: false)
            window.title = "Switchbox 额度助手设置"
            window.isReleasedWhenClosed = false
            window.contentViewController = NSHostingController(rootView: SettingsView(store: store, closeSettings: { [weak window] in window?.performClose(nil) }))
            window.center()
            settings = window
        }
        NSApp.activate(ignoringOtherApps: true)
        settings?.makeKeyAndOrderFront(nil)
        store.read(force: true)
    }
    private func confirmLaunch(title: String, detail: String) -> Bool {
        if UserDefaults.standard.object(forKey: "confirmCodexLaunch") as? Bool == false { return true }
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
            UserDefaults.standard.set(false, forKey: "confirmCodexLaunch")
        }
        return true
    }
    private func openOfficialCodex() {
        popover.performClose(nil)
        guard confirmLaunch(title: "打开官方 Codex？", detail: "将使用个人 Codex 环境。") else { return }
        Task {
            do {
                guard let app = NSWorkspace.shared.urlForApplication(withBundleIdentifier: CodexIdentity.bundleID),
                      CodexIdentity.verifiedBundle(at: app) else { throw CodexHistory.Failure.history }
                let configuration = NSWorkspace.OpenConfiguration()
                configuration.createsNewApplicationInstance = true
                let teamEnvironment = ["SWITCHBOX_MODEL_KEY", "SUB2_CODEX_API_KEY", "CODEX_ELECTRON_USER_DATA_PATH",
                                       "CODEX_CLI_PATH", "CODEX_APP_RUNTIME_CLI_PATH"]
                configuration.environment = ProcessInfo.processInfo.environment.filter {
                    !teamEnvironment.contains($0.key)
                }
                _ = try await NSWorkspace.shared.openApplication(at: app, configuration: configuration)
            } catch {
                let alert = NSAlert()
                alert.messageText = "无法打开官方 Codex"
                alert.informativeText = "请确认已安装官方桌面应用，然后重试。"
                NSApp.activate(ignoringOtherApps: true)
                alert.runModal()
            }
        }
    }

    private func showCodex() {
        popover.performClose(nil)
        if let codex, codex.isVisible {
            codex.makeKeyAndOrderFront(nil)
            NSApp.activate(ignoringOtherApps: true)
            return
        }
        guard confirmLaunch(title: "打开团队 Codex？", detail: "下一步可选择新窗口或勾选要带入团队服务的聊天。") else { return }
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 490, height: 445),
                              styleMask: [.titled, .closable], backing: .buffered, defer: false)
        window.title = "打开团队 Codex"
        window.isReleasedWhenClosed = false
        window.contentViewController = NSHostingController(rootView: CodexView(origin: store.origin, close: { [weak window] in
            window?.performClose(nil)
        }))
        window.standardWindowButton(.closeButton)?.isHidden = true
        window.center()
        codex = window
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
    }
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        showSettings()
        return true
    }
    func applicationWillTerminate(_ notification: Notification) {
        timer?.invalidate()
        NSWorkspace.shared.notificationCenter.removeObserver(self)
        workspaceObservation?.invalidate()
    }
}
