import Foundation

/// Scoped CPA primary/backup route selection, transient error classification,
/// 15-minute route memory, and anonymous `/healthz` dual-route diagnostics.
/// Only `https://cpa.ecanda.top` maps to `https://cpa-alt.ecanda.top`; all other
/// origins (including Switchbox and custom addresses) stay strictly untouched.
public enum CpaRoutes {
    public static let primaryOrigin = "https://cpa.ecanda.top"
    public static let backupOrigin = "https://cpa-alt.ecanda.top"
    public static let gateHeader = "X-CPA-Maintenance-Gate"
    public static let memoryTTL: TimeInterval = 15 * 60

    private static let lock = NSLock()
    private static var preferBackupUntil: Date?

    public struct RouteCheck: Equatable, Sendable {
        public let origin: String
        public let label: String
        public let succeeded: Int
        public let attempts: Int
        public let medianMs: Int?
        public let detail: String

        public init(origin: String, label: String, succeeded: Int, attempts: Int, medianMs: Int?, detail: String) {
            self.origin = origin
            self.label = label
            self.succeeded = succeeded
            self.attempts = attempts
            self.medianMs = medianMs
            self.detail = detail
        }
    }

    public static func alternate(for origin: String) -> String? {
        let normalized = (try? Endpoint.normalize(origin)) ?? origin.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if normalized == primaryOrigin { return backupOrigin }
        return nil
    }

    public static func preferredOrigin(for origin: String, now: Date = Date()) -> String {
        let normalized = (try? Endpoint.normalize(origin)) ?? origin
        guard let backup = alternate(for: normalized) else { return normalized }
        lock.lock()
        defer { lock.unlock() }
        if let until = preferBackupUntil, now < until { return backup }
        preferBackupUntil = nil
        return normalized
    }

    public static func remember(primary: String, usedAlternate: Bool, now: Date = Date()) {
        guard alternate(for: primary) != nil else { return }
        lock.lock()
        defer { lock.unlock() }
        preferBackupUntil = usedAlternate ? now.addingTimeInterval(memoryTTL) : nil
    }

    public static func reset() {
        lock.lock()
        defer { lock.unlock() }
        preferBackupUntil = nil
    }

    public static func isCertificateOrSecurityError(_ error: Error) -> Bool {
        let nsError = error as NSError
        guard nsError.domain == NSURLErrorDomain else { return false }
        switch nsError.code {
        case NSURLErrorServerCertificateHasBadDate,
             NSURLErrorServerCertificateUntrusted,
             NSURLErrorServerCertificateHasUnknownRoot,
             NSURLErrorServerCertificateNotYetValid,
             NSURLErrorClientCertificateRejected,
             NSURLErrorClientCertificateRequired,
             NSURLErrorAppTransportSecurityRequiresSecureConnection:
            return true
        default:
            return false
        }
    }

    public static func isTransientNetworkError(_ error: Error) -> Bool {
        if error is CancellationError { return false }
        if isCertificateOrSecurityError(error) { return false }
        let nsError = error as NSError
        if nsError.domain == NSURLErrorDomain {
            switch nsError.code {
            case NSURLErrorTimedOut,
                 NSURLErrorCannotFindHost,
                 NSURLErrorCannotConnectToHost,
                 NSURLErrorNetworkConnectionLost,
                 NSURLErrorDNSLookupFailed,
                 NSURLErrorNotConnectedToInternet,
                 NSURLErrorSecureConnectionFailed:
                return true
            default:
                return false
            }
        }
        return false
    }

    public static func isTransientHTTPStatus(_ status: Int) -> Bool {
        return status == 502 || status == 503 || status == 504 || status == 521 || status == 522 || status == 523 || status == 524 || status == 530
    }

    public static func probe(origin: String, session: URLSession? = nil, timeout: TimeInterval = 6) async -> (ok: Bool, elapsedMs: Int, detail: String) {
        let normalized: String
        do { normalized = try Endpoint.normalize(origin) }
        catch { return (false, 0, "地址无效") }
        guard let url = URL(string: normalized + "/healthz") else { return (false, 0, "地址无效") }
        let ownsSession = session == nil
        let activeSession = session ?? URLSession(configuration: .ephemeral, delegate: NoRedirectDelegate(), delegateQueue: nil)
        defer { if ownsSession { activeSession.finishTasksAndInvalidate() } }
        var req = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: timeout)
        req.httpMethod = "GET"
        req.setValue("no-cache, no-store", forHTTPHeaderField: "Cache-Control")
        let started = Date()
        do {
            let (_, response) = try await activeSession.data(for: req)
            let ms = max(0, Int(Date().timeIntervalSince(started) * 1000))
            guard let http = response as? HTTPURLResponse else { return (false, ms, "响应无效") }
            if http.statusCode != 200 { return (false, ms, "HTTP \(http.statusCode)") }
            let header = http.value(forHTTPHeaderField: gateHeader)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            if !header.isEmpty && header.lowercased() != "active" {
                return (false, ms, "网关异常")
            }
            return (true, ms, "HTTP 200")
        } catch {
            let ms = max(0, Int(Date().timeIntervalSince(started) * 1000))
            if isCertificateOrSecurityError(error) { return (false, ms, "证书校验失败") }
            if (error as NSError).code == NSURLErrorTimedOut { return (false, ms, "连接超时") }
            return (false, ms, "连接失败")
        }
    }

    /// Selects a healthy route among primary/backup for scoped CPA origins.
    /// Returns the original normalized origin when both fail or origin is not scoped.
    public static func selectHealthyOrigin(for origin: String, session: URLSession? = nil) async -> String {
        let normalized = (try? Endpoint.normalize(origin)) ?? origin
        guard let backup = alternate(for: normalized) else { return normalized }
        let first = preferredOrigin(for: normalized)
        let second = (first == normalized) ? backup : normalized
        let p1 = await probe(origin: first, session: session)
        if p1.ok {
            remember(primary: normalized, usedAlternate: first == backup)
            return first
        }
        if p1.detail == "证书校验失败" { return normalized }
        let p2 = await probe(origin: second, session: session)
        if p2.ok {
            remember(primary: normalized, usedAlternate: second == backup)
            return second
        }
        return normalized
    }

    public static func diagnose(origin: String, session: URLSession? = nil, attempts: Int = 3) async -> [RouteCheck] {
        let normalized = (try? Endpoint.normalize(origin)) ?? origin
        var targets: [(origin: String, label: String)] = [(normalized, "主线路")]
        if let backup = alternate(for: normalized) {
            targets.append((backup, "备用线路"))
        }
        var results: [RouteCheck] = []
        for target in targets {
            var timings: [Int] = []
            var lastDetail = ""
            for _ in 0..<max(1, attempts) {
                let res = await probe(origin: target.origin, session: session)
                lastDetail = res.detail
                if res.ok { timings.append(res.elapsedMs) }
            }
            timings.sort()
            let median = timings.isEmpty ? nil : timings[timings.count / 2]
            results.append(RouteCheck(
                origin: target.origin,
                label: target.label,
                succeeded: timings.count,
                attempts: max(1, attempts),
                medianMs: median,
                detail: timings.isEmpty ? lastDetail : "中位 \(median ?? 0) ms"
            ))
        }
        return results
    }
}
