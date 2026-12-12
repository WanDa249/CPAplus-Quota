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

    @MainActor
    public static func requestGracefulQuitOfRunningCodex(timeoutSeconds: Double = 6.0) async -> Bool {
        let running = NSWorkspace.shared.runningApplications.filter {
            $0.bundleIdentifier == bundleID && !$0.isTerminated
        }
        guard !running.isEmpty else { return true }
        var targets: [NSRunningApplication] = []
        for app in running {
            guard let url = app.bundleURL else { continue }
            if await verifiedBundleAsync(at: url) {
                targets.append(app)
            }
        }
        guard !targets.isEmpty else { return true }
        for app in targets where !app.isTerminated {
            _ = app.terminate()
        }
        let deadline = Date().addingTimeInterval(max(0.5, timeoutSeconds))
        while Date() < deadline {
            if targets.allSatisfy(\.isTerminated) { return true }
            try? await Task.sleep(nanoseconds: 150_000_000)
        }
        return targets.allSatisfy(\.isTerminated)
    }
}
