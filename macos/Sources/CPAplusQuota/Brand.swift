import Foundation
import Darwin

enum Brand {
    static let legacyDomain = "io.github.WanDa249.CPAplusQuota"
    static let hostedOrigin = "https://sub2.ecanda.top"
#if CPA_BRAND
    static let name = "CPAplus"
    static let memberOnly = false
    static let cpaOnly = true
    static let defaultsDomain = legacyDomain + ".Settings"
#elseif SWITCHBOX_BRAND
    static let name = "Switchbox"
    static let memberOnly = true
    static let cpaOnly = false
    static let defaultsDomain = "io.github.WanDa249.SwitchboxQuota"
#else
    static let name = "Switchbox"
    static let memberOnly = false
    static let cpaOnly = false
    static let defaultsDomain = legacyDomain
#endif
    static let title = name + " 额度助手"
    static let isFixture = CommandLine.arguments.contains("--smoke-test") ||
        CommandLine.arguments.contains("--render-previews")
    static let defaults: UserDefaults = {
        if isFixture {
            return UserDefaults(suiteName: defaultsDomain + ".test." + UUID().uuidString)!
        }
        if Bundle.main.bundleIdentifier == defaultsDomain {
            return .standard
        }
        return UserDefaults(suiteName: defaultsDomain)!
    }()
    // The legacy services already separate API keys from member refresh tokens.
    static let cpaKeychain = legacyDomain
    static let memberKeychain = legacyDomain + ".Sub2"

    static func acquireInstance() throws -> Int32? {
        let location = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent(defaultsDomain, isDirectory: true)
        try FileManager.default.createDirectory(at: location, withIntermediateDirectories: true)
        let descriptor = open(location.appendingPathComponent("instance.lock").path,
                              O_CREAT | O_RDWR | O_CLOEXEC | O_NOFOLLOW, 0o600)
        guard descriptor >= 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        if flock(descriptor, LOCK_EX | LOCK_NB) == 0 { return descriptor }
        let reason = errno
        close(descriptor)
        if reason == EWOULDBLOCK { return nil }
        throw POSIXError(POSIXErrorCode(rawValue: reason) ?? .EIO)
    }

    static func migrate() {
        guard !isFixture, defaultsDomain != legacyDomain,
              defaults.object(forKey: "LegacyImported") == nil,
              defaults.object(forKey: "server") == nil,
              let old = defaults.persistentDomain(forName: legacyDomain),
              let values = legacyPreferences(old, member: memberOnly) else { return }
        var result = defaults.persistentDomain(forName: defaultsDomain) ?? [:]
        result.merge(values) { current, _ in current }
        result["LegacyImported"] = true
        defaults.setPersistentDomain(result, forName: defaultsDomain)
    }

    static func legacyPreferences(_ old: [String: Any], member: Bool) -> [String: Any]? {
        // CPA releases predating member login did not write memberMode.
        // Member login has always recorded an explicit true with the server.
        let oldMember = old["memberMode"] as? Bool
        guard (oldMember ?? false) == member, let server = old["server"] as? String,
              let url = URLComponents(string: server), url.scheme == "https", url.host != nil,
              url.user == nil, url.password == nil, url.query == nil, url.fragment == nil,
              url.path.isEmpty || url.path == "/" else { return nil }
        let names = ["server", "alwaysShow", "confirmCodexLaunch"] +
            (member ? ["codexDevice:" + server] : ["primary:" + server, "notes:" + server])
        return old.filter { names.contains($0.key) }
    }
}
