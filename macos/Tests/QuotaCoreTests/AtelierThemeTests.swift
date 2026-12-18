import AppKit
import SwiftUI
import XCTest
import QuotaCore
@testable import CPAplusQuota

final class AtelierThemeTests: XCTestCase {
    private func resolveHex(_ color: NSColor, dark: Bool) -> UInt32 {
        let appearance = NSAppearance(named: dark ? .darkAqua : .aqua)!
        var resolved = NSColor.clear
        appearance.performAsCurrentDrawingAppearance {
            resolved = color.usingColorSpace(.sRGB) ?? color
        }
        let r = UInt32((resolved.redComponent * 255.0).rounded())
        let g = UInt32((resolved.greenComponent * 255.0).rounded())
        let b = UInt32((resolved.blueComponent * 255.0).rounded())
        return (r << 16) | (g << 8) | b
    }

    private func relativeLuminance(_ hex: UInt32) -> Double {
        func linear(_ c: Double) -> Double {
            c <= 0.03928 ? c / 12.92 : pow((c + 0.055) / 1.055, 2.4)
        }
        let r = Double((hex >> 16) & 0xFF) / 255.0
        let g = Double((hex >> 8) & 0xFF) / 255.0
        let b = Double(hex & 0xFF) / 255.0
        return 0.2126 * linear(r) + 0.7152 * linear(g) + 0.0722 * linear(b)
    }

    private func contrastRatio(_ a: UInt32, _ b: UInt32) -> Double {
        let la = relativeLuminance(a)
        let lb = relativeLuminance(b)
        return (max(la, lb) + 0.05) / (min(la, lb) + 0.05)
    }

    func testAtelierSpruceLightAndDarkPaletteTokensAndContrast() {
        XCTAssertEqual(resolveHex(AtelierTheme.accentNSColor, dark: false), 0x1B4D3E)
        XCTAssertEqual(resolveHex(AtelierTheme.accentNSColor, dark: true), 0x4DB38F)
        XCTAssertEqual(resolveHex(AtelierTheme.accentControlNSColor, dark: false), 0x1B4D3E)
        XCTAssertEqual(resolveHex(AtelierTheme.accentControlNSColor, dark: true), 0x2D7A60)
        XCTAssertEqual(resolveHex(AtelierTheme.brandMarkBgNSColor, dark: false), 0x1B4D3E)
        XCTAssertEqual(resolveHex(AtelierTheme.brandMarkInkNSColor, dark: false), 0xD8EFAE)

        // Prominent button white text contrast must clear WCAG AA (4.5:1) in both Light and Dark Aqua
        XCTAssertGreaterThanOrEqual(contrastRatio(0xFFFFFF, resolveHex(AtelierTheme.accentControlNSColor, dark: false)), 4.5)
        XCTAssertGreaterThanOrEqual(contrastRatio(0xFFFFFF, resolveHex(AtelierTheme.accentControlNSColor, dark: true)), 4.5)

        // Foreground spruce accent contrast on card surface must clear WCAG AA in both themes
        XCTAssertGreaterThanOrEqual(
            contrastRatio(resolveHex(AtelierTheme.accentNSColor, dark: false), resolveHex(AtelierTheme.cardNSColor, dark: false)),
            4.5
        )
        XCTAssertGreaterThanOrEqual(
            contrastRatio(resolveHex(AtelierTheme.accentNSColor, dark: true), resolveHex(AtelierTheme.cardNSColor, dark: true)),
            4.5
        )

        // All three semantic left-stripe banners must clear WCAG AA in both Light and Dark Aqua
        for tone in [AtelierTheme.BannerTone.info, .warning, .danger] {
            for dark in [false, true] {
                let textHex = resolveHex(tone.textNSColor, dark: dark)
                let fillHex = resolveHex(tone.fillNSColor, dark: dark)
                XCTAssertGreaterThanOrEqual(contrastRatio(textHex, fillHex), 4.5, "Low banner contrast tone=\(tone) dark=\(dark)")
            }
        }
    }

    func testQuotaAndMemberSemanticThresholds() {
        XCTAssertEqual(resolveHex(AtelierTheme.quotaNSColor(percent: 75, usable: true), dark: false), 0x1B4D3E)
        XCTAssertEqual(resolveHex(AtelierTheme.quotaNSColor(percent: 50, usable: true), dark: false), 0xA85D0C)
        XCTAssertEqual(resolveHex(AtelierTheme.quotaNSColor(percent: 20, usable: true), dark: false), 0xB83227)
        XCTAssertEqual(resolveHex(AtelierTheme.quotaNSColor(percent: 90, usable: false), dark: false), 0x5E6660)

        let healthy = MemberBalance(limit: 1_000, available: 700, reserved: 0, frozen: 0, endsAt: "2026-12-14T00:00:00Z")
        let warn = MemberBalance(limit: 1_000, available: 400, reserved: 0, frozen: 0, endsAt: "2026-12-14T00:00:00Z")
        let low = MemberBalance(limit: 1_000, available: 150, reserved: 0, frozen: 0, endsAt: "2026-12-14T00:00:00Z")
        let overdrawn = MemberBalance(limit: 1_000, available: -50, reserved: 0, frozen: 100, endsAt: "2026-12-14T00:00:00Z")
        let unallocated = MemberBalance(limit: 0, available: 0, reserved: 0, frozen: 0, endsAt: "2026-12-14T00:00:00Z")

        XCTAssertEqual(resolveHex(AtelierTheme.memberNSColor(balance: healthy), dark: false), 0x1B4D3E)
        XCTAssertEqual(resolveHex(AtelierTheme.memberNSColor(balance: warn), dark: false), 0xA85D0C)
        XCTAssertEqual(resolveHex(AtelierTheme.memberNSColor(balance: low), dark: false), 0xB83227)
        XCTAssertEqual(resolveHex(AtelierTheme.memberNSColor(balance: overdrawn), dark: false), 0xB83227)
        XCTAssertEqual(resolveHex(AtelierTheme.memberNSColor(balance: unallocated), dark: false), 0x5E6660)
    }

    func testMenuBarTemplateIconAndAppIconRenderCleanly() {
        let barIcon = AtelierIcons.menuBarImage()
        XCTAssertTrue(barIcon.isTemplate)
        XCTAssertEqual(barIcon.size.width, 18, accuracy: 0.1)
        XCTAssertEqual(barIcon.size.height, 18, accuracy: 0.1)
        XCTAssertNotNil(barIcon.tiffRepresentation)

        let appIcon = AtelierIcons.appIconImage(size: 64)
        XCTAssertEqual(appIcon.size.width, 64, accuracy: 0.1)
        XCTAssertNotNil(appIcon.tiffRepresentation)
    }

    @MainActor
    func testMemberQuotaDetailPreservesStableViewport() {
        let balance = MemberBalance(limit: 1_000_000, available: 649_884, reserved: 12_000, frozen: 84_295, endsAt: "2026-12-14T00:00:00Z")
        let store = QuotaStore(previewMemberBalance: balance, origin: "https://sub2.ecanda.top")
        let host = NSHostingController(rootView: QuotaDetail(store: store, openSettings: {}))
        XCTAssertEqual(host.view.fittingSize.width, 350, accuracy: 1)
        XCTAssertEqual(host.view.fittingSize.height, 440, accuracy: 1)
    }
}
