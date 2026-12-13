import Foundation

public struct CodexHandoff: Equatable, Sendable {
    public let deviceID: Int
    public let memberID: Int
    public let origin: String

    public init?(url: URL) {
        guard url.scheme?.lowercased() == "sub2-codex", url.host?.lowercased() == "connect",
              let parts = URLComponents(url: url, resolvingAgainstBaseURL: false) else { return nil }
        let path = parts.path.split(separator: "/")
        let sites = (parts.queryItems ?? []).filter { $0.name == "site" }
        guard path.count == 2,
              let deviceID = Int(path[0]), deviceID > 0,
              let memberID = Int(path[1]), memberID > 0,
              sites.count == 1, let site = sites[0].value,
              let origin = try? Endpoint.normalize(site) else { return nil }
        self.deviceID = deviceID
        self.memberID = memberID
        self.origin = origin
    }
}
