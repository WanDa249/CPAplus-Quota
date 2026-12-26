import AppKit
import Foundation
import QuotaCore

enum AppUpdateError: LocalizedError {
    case notAppBundle
    case notWritable
    case unzipFailed
    case missingAppBundle
    case bundleIdentifierMismatch

    var errorDescription: String? {
        switch self {
        case .notAppBundle:
            return "当前不是 .app 应用包，请前往网页下载新版。"
        case .notWritable:
            return "当前应用目录无写入权限，请前往网页下载新版。"
        case .unzipFailed:
            return "解压更新包失败，请重试。"
        case .missingAppBundle:
            return "更新包中未找到有效的应用。"
        case .bundleIdentifierMismatch:
            return "更新包应用标识不匹配，已取消安装。"
        }
    }
}

enum AppUpdater {
    static func validateInstallTarget(_ bundleURL: URL = Bundle.main.bundleURL) throws -> URL {
        guard bundleURL.pathExtension == "app" else {
            throw AppUpdateError.notAppBundle
        }
        let parent = bundleURL.deletingLastPathComponent()
        guard FileManager.default.isWritableFile(atPath: parent.path) else {
            throw AppUpdateError.notWritable
        }
        return bundleURL
    }

    static func downloadExtractAndReplace(
        asset: MemberAPI.MacReleaseAsset,
        client: MemberAPI,
        load: () throws -> String?,
        save: (String) throws -> Void,
        onStatus: @MainActor @escaping (String) -> Void
    ) async throws {
        try await runUpdateFlow(filename: asset.filename, version: asset.version, onStatus: onStatus) { zipURL in
            try await client.downloadMacRelease(asset, to: zipURL, load: load, save: save)
        }
    }

    static func downloadExtractAndReplacePublic(
        asset: CpaPublicReleaseUpdater.PublicReleaseAsset,
        userAgentVersion: String,
        onStatus: @MainActor @escaping (String) -> Void
    ) async throws {
        try await runUpdateFlow(filename: asset.filename, version: asset.version, onStatus: onStatus) { zipURL in
            try await CpaPublicReleaseUpdater.downloadRelease(asset, to: zipURL, userAgentVersion: userAgentVersion)
        }
    }

    private static func runUpdateFlow(
        filename: String,
        version: String,
        onStatus: @MainActor @escaping (String) -> Void,
        download: (URL) async throws -> Void
    ) async throws {
        let targetURL = try validateInstallTarget()
        let fileManager = FileManager.default
        let tempRoot = fileManager.temporaryDirectory.appendingPathComponent("switchbox-update-" + UUID().uuidString, isDirectory: true)
        try fileManager.createDirectory(at: tempRoot, withIntermediateDirectories: true)
        var handedOff = false
        defer {
            if !handedOff {
                try? fileManager.removeItem(at: tempRoot)
            }
        }

        let zipURL = tempRoot.appendingPathComponent(filename)
        let extractDir = tempRoot.appendingPathComponent("extract", isDirectory: true)
        try fileManager.createDirectory(at: extractDir, withIntermediateDirectories: true)

        await onStatus("正在下载并校验 v\(version)…")
        try await download(zipURL)

        await onStatus("正在解压并验证安装包…")
        try runTool("/usr/bin/ditto", arguments: ["-xk", zipURL.path, extractDir.path], failure: .unzipFailed)

        guard let newAppURL = findAppBundle(in: extractDir) else {
            throw AppUpdateError.missingAppBundle
        }
        let currentBundleID = Bundle.main.bundleIdentifier ?? "io.github.WanDa249.CPAplusQuota"
        let newBundle = Bundle(url: newAppURL)
        guard let newBundleID = newBundle?.bundleIdentifier, newBundleID == currentBundleID else {
            throw AppUpdateError.bundleIdentifierMismatch
        }
        // Best-effort clear quarantine attribute on freshly extracted update bundle.
        try? runTool("/usr/bin/xattr", arguments: ["-dr", "com.apple.quarantine", newAppURL.path], failure: .unzipFailed)

        await onStatus("正在安装更新并重启…")
        let parentDir = targetURL.deletingLastPathComponent()
        let stagedAppURL = parentDir.appendingPathComponent(".\(targetURL.lastPathComponent).update-\(UUID().uuidString)")
        let backupAppURL = parentDir.appendingPathComponent(".\(targetURL.lastPathComponent).old-\(ProcessInfo.processInfo.processIdentifier)")
        try fileManager.copyItem(at: newAppURL, to: stagedAppURL)

        let pid = ProcessInfo.processInfo.processIdentifier
        let script = """
        #!/bin/sh
        PID="$1"
        TARGET="$2"
        STAGED="$3"
        BACKUP="$4"
        TMPDIR_ROOT="$5"
        i=0
        while kill -0 "$PID" 2>/dev/null && [ "$i" -lt 40 ]; do
          sleep 0.25
          i=$((i + 1))
        done
        rm -rf "$BACKUP"
        if mv "$TARGET" "$BACKUP"; then
          if mv "$STAGED" "$TARGET"; then
            rm -rf "$BACKUP" "$TMPDIR_ROOT"
            /usr/bin/open -n "$TARGET"
          else
            mv "$BACKUP" "$TARGET"
            rm -rf "$STAGED" "$TMPDIR_ROOT"
          fi
        else
          rm -rf "$STAGED" "$TMPDIR_ROOT"
        fi
        """
        let helper = Process()
        helper.executableURL = URL(fileURLWithPath: "/bin/sh")
        helper.arguments = ["-c", script, "switchbox-updater", "\(pid)", targetURL.path, stagedAppURL.path, backupAppURL.path, tempRoot.path]
        helper.standardOutput = Pipe()
        helper.standardError = Pipe()
        try helper.run()
        handedOff = true

        await MainActor.run {
            NSApp.terminate(nil)
        }
    }

    private static func findAppBundle(in directory: URL) -> URL? {
        guard let enumerator = FileManager.default.enumerator(
            at: directory,
            includingPropertiesForKeys: [.isDirectoryKey],
            options: [.skipsHiddenFiles]
        ) else {
            return nil
        }
        for case let url as URL in enumerator {
            if url.pathExtension == "app" {
                return url
            }
        }
        return nil
    }

    private static func runTool(_ path: String, arguments: [String], failure: AppUpdateError) throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: path)
        process.arguments = arguments
        process.standardOutput = Pipe()
        process.standardError = Pipe()
        try process.run()
        process.waitUntilExit()
        guard process.terminationStatus == 0 else {
            throw failure
        }
    }
}
