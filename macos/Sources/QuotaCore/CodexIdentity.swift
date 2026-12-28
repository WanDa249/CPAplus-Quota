import AppKit
import Security

public enum CodexIdentity {
    public static let bundleID = "com.openai.codex"
    public static let teamID = "2DC432GLL2"

    public static func verified(_ app: NSRunningApplication) -> Bool {
        guard app.bundleIdentifier == bundleID, let url = app.bundleURL else { return false }
        return verifiedBundle(at: url)
    }
    public static func verifiedBundle(at url: URL) -> Bool {
        guard Bundle(url: url)?.bundleIdentifier == bundleID else { return false }
        var code: SecStaticCode?
        guard SecStaticCodeCreateWithPath(url as CFURL, [], &code) == errSecSuccess, let code else { return false }
        // Constants verified against OpenAI's codex-rs/cli/src/desktop_app/mac.rs.
        let expression = "anchor apple generic and identifier \"\(bundleID)\" and certificate leaf[subject.OU] = \"\(teamID)\""
        var requirement: SecRequirement?
        guard SecRequirementCreateWithString(expression as CFString, [], &requirement) == errSecSuccess else { return false }
        return SecStaticCodeCheckValidity(code, [], requirement) == errSecSuccess
    }

    public static func verifiedBundleAsync(at url: URL) async -> Bool {
        await Task.detached(priority: .utility) {
            verifiedBundle(at: url)
        }.value
    }

    public enum DesktopFailure: LocalizedError, Equatable {
        case missing, untrusted, missingCLI, version
        public var errorDescription: String? {
            switch self {
            case .missing: return "未找到 Codex 桌面应用。请下载后拖入「应用程序」，然后重新检测。"
            case .untrusted: return "无法验证桌面应用的 OpenAI 签名。请从官方渠道重新安装。"
            case .missingCLI: return "桌面应用缺少可执行的内置 Codex 组件。请更新或重新安装。"
            case .version: return "无法运行内置 Codex 组件或读取版本。请检查应用是否适用于这台 Mac。"
            }
        }
    }

    @MainActor public static func verifiedDesktop() async throws -> URL {
        // Launch Services may not have registered a newly copied app yet.
        var candidates = FileManager.default.urls(for: .applicationDirectory, in: [.localDomainMask, .userDomainMask])
            .flatMap { dir in ["Codex.app", "ChatGPT.app"].map { dir.appendingPathComponent($0) } }
            .filter { Bundle(url: $0)?.bundleIdentifier == bundleID }
        if let registered = NSWorkspace.shared.urlForApplication(withBundleIdentifier: bundleID),
           !candidates.contains(registered) { candidates.append(registered) }
        guard !candidates.isEmpty else { throw DesktopFailure.missing }
        for url in candidates {
            try Task.checkCancellation()
            if await verifiedBundleAsync(at: url) { return url }
        }
        throw DesktopFailure.untrusted
    }

    public static func bundledCLI(in app: URL) throws -> URL {
        let bundle = app.resolvingSymlinksInPath()
        let resources = bundle.appendingPathComponent("Contents/Resources")
        for path in ["codex-cli/bin/codex", "codex-cli/CodexCLI.app/Contents/MacOS/codex", "codex"] {
            let cli = resources.appendingPathComponent(path).resolvingSymlinksInPath()
            guard cli.path.hasPrefix(bundle.path + "/"),
                  (try? cli.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile) == true,
                  FileManager.default.isExecutableFile(atPath: cli.path) else { continue }
            return cli
        }
        throw DesktopFailure.missingCLI
    }

    public enum QuitFailure: LocalizedError {
        case refused
        public var errorDescription: String? {
            "旧 Codex 未退出。请保存工作并使用 Command + Q 退出，随后重试。"
        }
    }

    @MainActor
    public static func requestGracefulQuitOfRunningCodex(timeoutSeconds: Double = 6.0, ownsWindow: (NSRunningApplication) -> Bool = { _ in true }, confirm: () -> Bool) async throws {
        let running = NSWorkspace.shared.runningApplications.filter {
            $0.bundleIdentifier == bundleID && !$0.isTerminated && ownsWindow($0)
        }
        guard !running.isEmpty else { return }
        var targets: [NSRunningApplication] = []
        for app in running {
            guard let url = app.bundleURL else {
                if app.isTerminated { continue }
                throw QuitFailure.refused
            }
            let trusted = await verifiedBundleAsync(at: url)
            try Task.checkCancellation()
            if app.isTerminated { continue }
            guard trusted else { throw QuitFailure.refused }
            targets.append(app)
        }
        try Task.checkCancellation()
        guard !targets.isEmpty else { return }
        guard confirm() else { throw CancellationError() }
        try Task.checkCancellation()
        var refused = false
        for app in targets where !app.isTerminated {
            if !app.terminate() && !app.isTerminated { refused = true }
        }
        if refused { throw QuitFailure.refused }
        let deadline = Date().addingTimeInterval(max(0.5, timeoutSeconds))
        while Date() < deadline {
            if targets.allSatisfy(\.isTerminated) {
                terminateLingeringBundledCLI(for: targets)
                return
            }
            try await Task.sleep(nanoseconds: 150_000_000)
        }
        guard targets.allSatisfy(\.isTerminated) else { throw QuitFailure.refused }
        terminateLingeringBundledCLI(for: targets)
    }

    /// Terminate any lingering bundled `codex` helper processes owned by the just-exited Codex.app bundle.
    private static func terminateLingeringBundledCLI(for apps: [NSRunningApplication]) {
        let bundlePrefixes = apps.compactMap { $0.bundleURL?.resolvingSymlinksInPath().path }.map { $0 + "/" }
        guard !bundlePrefixes.isEmpty else { return }
        let proc = Process()
        let out = Pipe()
        proc.executableURL = URL(fileURLWithPath: "/bin/ps")
        proc.arguments = ["-ax", "-o", "pid=,command="]
        proc.standardOutput = out
        proc.standardError = FileHandle.nullDevice
        guard (try? proc.run()) != nil else { return }
        let data = out.fileHandleForReading.readDataToEndOfFile()
        proc.waitUntilExit()
        let text = String(decoding: data, as: UTF8.self)
        for line in text.split(separator: "\n") {
            let trimmed = line.trimmingCharacters(in: .whitespaces)
            guard let spaceIdx = trimmed.firstIndex(where: { $0.isWhitespace }),
                  let pid = Int32(trimmed[..<spaceIdx]), pid > 1 else { continue }
            let cmd = trimmed[spaceIdx...].trimmingCharacters(in: .whitespaces)
            if bundlePrefixes.contains(where: { cmd.hasPrefix($0) && (cmd.contains("/codex") || cmd.contains("app-server")) }) {
                _ = kill(pid, SIGTERM)
            }
        }
    }
}
