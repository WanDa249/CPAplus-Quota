import AppKit
import SwiftUI
import QuotaCore

/// Offscreen synthetic preview renderer for CI visual verification (--render-previews <dir>).
/// Never reads Keychain or network; uses strictly synthetic in-memory fixtures.
@MainActor
enum PreviewRenderer {
    static func renderAll(to directory: URL) {
        try? FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)

        let healthyBalance = MemberBalance(
            limit: 1_000_000,
            available: 649_884,
            reserved: 12_000,
            frozen: 84_295,
            endsAt: "2026-12-14T00:00:00Z"
        )
        let healthyStore = QuotaStore(previewMemberBalance: healthyBalance, origin: "https://sub2.ecanda.top")

        let overdrawnBalance = MemberBalance(
            limit: 300_000,
            available: -38_116,
            reserved: 0,
            frozen: 84_295,
            endsAt: "2026-12-14T00:00:00Z"
        )
        let overdrawnStore = QuotaStore(
            previewMemberBalance: overdrawnBalance,
            origin: "https://sub2.ecanda.top",
            message: "暂时无法读取最新额度，当前显示上次结果。",
            connectionFailed: true
        )

        let signedOutStore = QuotaStore(previewSignedOutOrigin: "https://sub2.ecanda.top")

        let cpaJSON = """
        {"accounts":[{"alias":"账号 plus-a","displayName":"团队 Plus 主号","supported":true,"frozen":false,"disabled":false,"available":true,"availabilityKnown":true,"cacheStatus":"fresh","stale":false,"lastSuccessAt":"2026-12-09T02:00:00Z","fiveHour":{"remainingPercent":74,"resetAt":"2026-12-09T07:00:00Z"},"weekly":{"remainingPercent":36,"resetAt":"2026-12-14T00:00:00Z"}}],"serverTime":"2026-12-09T02:01:00Z","staleAfterSeconds":300,"selection":{"mode":"auto"}}
        """
        let cpaStore: QuotaStore? = (try? QuotaResult.decode(Data(cpaJSON.utf8))).map {
            QuotaStore(previewResult: $0, origin: "https://sub2.ecanda.top")
        }

        for isDark in [false, true] {
            let suffix = isDark ? "dark" : "light"
            snapshot(
                QuotaDetail(store: healthyStore, openSettings: {}),
                size: NSSize(width: 350, height: 440),
                isDark: isDark,
                to: directory.appendingPathComponent("quota-member-\(suffix).png")
            )
            snapshot(
                QuotaDetail(store: overdrawnStore, openSettings: {}),
                size: NSSize(width: 350, height: 440),
                isDark: isDark,
                to: directory.appendingPathComponent("quota-exhausted-\(suffix).png")
            )
            snapshot(
                QuotaDetail(store: signedOutStore, openSettings: {}),
                size: NSSize(width: 350, height: 440),
                isDark: isDark,
                to: directory.appendingPathComponent("quota-signedout-\(suffix).png")
            )
            if let cpaStore {
                snapshot(
                    QuotaDetail(store: cpaStore, openSettings: {}),
                    size: NSSize(width: 350, height: 440),
                    isDark: isDark,
                    to: directory.appendingPathComponent("quota-cpa-\(suffix).png")
                )
            }
            snapshot(
                SettingsView(store: healthyStore, closeSettings: {}),
                size: NSSize(width: 500, height: 628),
                isDark: isDark,
                to: directory.appendingPathComponent("settings-\(suffix).png")
            )
            snapshot(
                SettingsView.previewLogin(store: signedOutStore),
                size: NSSize(width: 500, height: 628),
                isDark: isDark,
                to: directory.appendingPathComponent("settings-login-\(suffix).png")
            )
            snapshot(
                SettingsView.previewVerification(store: signedOutStore),
                size: NSSize(width: 500, height: 628),
                isDark: isDark,
                to: directory.appendingPathComponent("settings-2fa-\(suffix).png")
            )
            snapshot(
                CodexView.preview(store: healthyStore),
                size: NSSize(width: 540, height: 0),
                isDark: isDark,
                to: directory.appendingPathComponent("codex-\(suffix).png")
            )
            snapshot(
                CodexView.previewBusy(store: healthyStore),
                size: NSSize(width: 540, height: 0),
                isDark: isDark,
                to: directory.appendingPathComponent("codex-busy-\(suffix).png")
            )
            snapshot(
                CodexView.previewHistory(store: healthyStore),
                size: NSSize(width: 540, height: 0),
                isDark: isDark,
                to: directory.appendingPathComponent("codex-history-\(suffix).png")
            )
            snapshot(
                CodexView.previewMissingDesktop(store: healthyStore),
                size: NSSize(width: 540, height: 0),
                isDark: isDark,
                to: directory.appendingPathComponent("codex-missing-\(suffix).png")
            )
        }

        renderMenuBarStrip(to: directory.appendingPathComponent("menubar-icons.png"))
        renderIconPreview(to: directory.appendingPathComponent("app-icon.png"))
    }

    private static func snapshot<V: View>(_ view: V, size: NSSize, isDark: Bool, to url: URL) {
        let appearance = NSAppearance(named: isDark ? .darkAqua : .aqua)
        let host = NSHostingView(rootView: AnyView(view.environment(\.colorScheme, isDark ? .dark : .light)))
        host.appearance = appearance
        let resolvedHeight: CGFloat
        if size.height > 0 {
            resolvedHeight = size.height
        } else {
            host.frame = NSRect(x: 0, y: 0, width: size.width, height: 800)
            host.layoutSubtreeIfNeeded()
            resolvedHeight = max(220, ceil(host.fittingSize.height))
        }
        let finalSize = NSSize(width: size.width, height: resolvedHeight)
        let window = NSWindow(
            contentRect: NSRect(origin: .zero, size: finalSize),
            styleMask: [.borderless],
            backing: .buffered,
            defer: false
        )
        window.appearance = appearance
        window.backgroundColor = isDark
            ? NSColor(srgbRed: 17.0 / 255.0, green: 19.0 / 255.0, blue: 18.0 / 255.0, alpha: 1)
            : NSColor(srgbRed: 247.0 / 255.0, green: 247.0 / 255.0, blue: 245.0 / 255.0, alpha: 1)
        host.frame = NSRect(origin: .zero, size: finalSize)
        window.contentView = host
        host.layoutSubtreeIfNeeded()
        window.displayIfNeeded()
        guard let rep = host.bitmapImageRepForCachingDisplay(in: host.bounds) else {
            window.orderOut(nil)
            return
        }
        host.cacheDisplay(in: host.bounds, to: rep)
        if let data = rep.representation(using: .png, properties: [:]) {
            try? data.write(to: url)
        }
        window.orderOut(nil)
    }

    private static func renderMenuBarStrip(to url: URL) {
        let size = NSSize(width: 360, height: 96)
        let image = NSImage(size: size, flipped: true) { rect in
            let icon = AtelierIcons.menuBarImage()
            let font = NSFont.monospacedDigitSystemFont(ofSize: 13, weight: .medium)
            let rows: [(NSRect, NSColor, NSColor, String)] = [
                (
                    NSRect(x: 0, y: 0, width: rect.width, height: 48),
                    NSColor(srgbRed: 244.0 / 255.0, green: 244.0 / 255.0, blue: 241.0 / 255.0, alpha: 1),
                    NSColor(srgbRed: 20.0 / 255.0, green: 23.0 / 255.0, blue: 21.0 / 255.0, alpha: 1),
                    "Switchbox · 65%   (Light Menu Bar)"
                ),
                (
                    NSRect(x: 0, y: 48, width: rect.width, height: 48),
                    NSColor(srgbRed: 24.0 / 255.0, green: 27.0 / 255.0, blue: 25.0 / 255.0, alpha: 1),
                    NSColor(srgbRed: 241.0 / 255.0, green: 243.0 / 255.0, blue: 241.0 / 255.0, alpha: 1),
                    "Switchbox · 65%   (Dark Menu Bar)"
                )
            ]
            for (rowRect, bg, fg, label) in rows {
                bg.setFill()
                rowRect.fill()
                let tinted = icon.copy() as? NSImage ?? icon
                tinted.isTemplate = false
                let iconRect = NSRect(x: 18, y: rowRect.minY + 15, width: 18, height: 18)
                if let cg = tinted.cgImage(forProposedRect: nil, context: nil, hints: nil),
                   let ctx = NSGraphicsContext.current?.cgContext {
                    ctx.saveGState()
                    ctx.translateBy(x: iconRect.minX, y: iconRect.maxY)
                    ctx.scaleBy(x: 1, y: -1)
                    ctx.clip(to: CGRect(origin: .zero, size: iconRect.size), mask: cg)
                    ctx.setFillColor(fg.cgColor)
                    ctx.fill(CGRect(origin: .zero, size: iconRect.size))
                    ctx.restoreGState()
                }
                let attrs: [NSAttributedString.Key: Any] = [.font: font, .foregroundColor: fg]
                (label as NSString).draw(at: NSPoint(x: 42, y: rowRect.minY + 16), withAttributes: attrs)
            }
            return true
        }
        if let tiff = image.tiffRepresentation,
           let rep = NSBitmapImageRep(data: tiff),
           let png = rep.representation(using: .png, properties: [:]) {
            try? png.write(to: url)
        }
    }

    private static func renderIconPreview(to url: URL) {
        let icon = NSImage(named: "AppIcon") ?? AtelierIcons.appIconImage(size: 256)
        icon.size = NSSize(width: 256, height: 256)
        if let tiff = icon.tiffRepresentation,
           let rep = NSBitmapImageRep(data: tiff),
           let png = rep.representation(using: .png, properties: [:]) {
            try? png.write(to: url)
        }
    }
}
