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

    public enum QuitFailure: LocalizedError {
        case refused
        public var errorDescription: String? {
            "旧 Codex 未退出。请保存工作并使用 Command + Q 退出，随后重试。"
        }
    }

    @MainActor
    public static func requestGracefulQuitOfRunningCodex(timeoutSeconds: Double = 6.0) async throws {
        let running = NSWorkspace.shared.runningApplications.filter {
            $0.bundleIdentifier == bundleID && !$0.isTerminated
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
        var refused = false
        for app in targets where !app.isTerminated {
            if !app.terminate() && !app.isTerminated { refused = true }
        }
        if refused { throw QuitFailure.refused }
        let deadline = Date().addingTimeInterval(max(0.5, timeoutSeconds))
        while Date() < deadline {
            if targets.allSatisfy(\.isTerminated) { return }
            try await Task.sleep(nanoseconds: 150_000_000)
        }
        guard targets.allSatisfy(\.isTerminated) else { throw QuitFailure.refused }
    }
}
