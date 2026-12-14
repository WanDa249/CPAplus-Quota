import AppKit
import SwiftUI
import QuotaCore

/// Direction B (Atelier Spruce / 暖纸松墨) adaptive palette for native macOS SwiftUI & AppKit controls.
enum AtelierTheme {
    enum BannerTone {
        case info
        case warning
        case danger

        var borderNSColor: NSColor {
            switch self {
            case .info: return AtelierTheme.accentNSColor
            case .warning: return AtelierTheme.warningNSColor
            case .danger: return AtelierTheme.dangerNSColor
            }
        }

        var fillNSColor: NSColor {
            switch self {
            case .info: return AtelierTheme.dynamicNSColor(light: 0xEAF2ED, dark: 0x1A2A23)
            case .warning: return AtelierTheme.dynamicNSColor(light: 0xFBF5EB, dark: 0x2B2214)
            case .danger: return AtelierTheme.dynamicNSColor(light: 0xFCF3F2, dark: 0x2B1B19)
            }
        }

        var textNSColor: NSColor {
            switch self {
            case .info: return AtelierTheme.dynamicNSColor(light: 0x143A2F, dark: 0xC6E6D7)
            case .warning: return AtelierTheme.dynamicNSColor(light: 0x7D4508, dark: 0xF5CFA0)
            case .danger: return AtelierTheme.dynamicNSColor(light: 0x9B261C, dark: 0xF7BDB7)
            }
        }

        var border: Color { Color(nsColor: borderNSColor) }
        var fill: Color { Color(nsColor: fillNSColor) }
        var text: Color { Color(nsColor: textNSColor) }
    }

    static func dynamicNSColor(
        light: UInt32,
        dark: UInt32,
        lightAlpha: CGFloat = 1,
        darkAlpha: CGFloat = 1
    ) -> NSColor {
        NSColor(name: nil) { appearance in
            let isDark = appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            let hex = isDark ? dark : light
            let alpha = isDark ? darkAlpha : lightAlpha
            return NSColor(
                srgbRed: CGFloat((hex >> 16) & 0xFF) / 255.0,
                green: CGFloat((hex >> 8) & 0xFF) / 255.0,
                blue: CGFloat(hex & 0xFF) / 255.0,
                alpha: alpha
            )
        }
    }

    // Core Atelier Spruce dynamic AppKit colors
    /// Prominent control tint (white text on .borderedProminent clears WCAG AA in both Aqua and Dark Aqua).
    static let accentControlNSColor = dynamicNSColor(light: 0x1B4D3E, dark: 0x2D7A60)
    /// Foreground spruce accent for tabular figures, healthy progress bars, links, and top keylines.
    static let accentNSColor = dynamicNSColor(light: 0x1B4D3E, dark: 0x4DB38F)
    /// Mid-range quota (21-50%), frozen待核对, and stale cache warning.
    static let warningNSColor = dynamicNSColor(light: 0xA85D0C, dark: 0xE8AE4F)
    /// Low quota (<=20%), exhausted balance, and connection/auth errors.
    static let dangerNSColor = dynamicNSColor(light: 0xB83227, dark: 0xF28A80)
    /// Unavailable, unsupported, or neutral caption accent.
    static let neutralNSColor = dynamicNSColor(light: 0x5E6660, dark: 0x9AA39D)

    static let canvasNSColor = dynamicNSColor(light: 0xF7F7F5, dark: 0x111312, lightAlpha: 0.96, darkAlpha: 0.94)
    static let cardNSColor = dynamicNSColor(light: 0xFFFFFF, dark: 0x1A1E1C)
    static let cardBorderNSColor = dynamicNSColor(light: 0xE3E4DF, dark: 0x2C322E)
    static let brandMarkBgNSColor = dynamicNSColor(light: 0x1B4D3E, dark: 0x215342)
    static let brandMarkInkNSColor = dynamicNSColor(light: 0xD8EFAE, dark: 0xD8EFAE)

    // SwiftUI Color wrappers
    static let accentControl = Color(nsColor: accentControlNSColor)
    static let accent = Color(nsColor: accentNSColor)
    static let warning = Color(nsColor: warningNSColor)
    static let danger = Color(nsColor: dangerNSColor)
    static let neutral = Color(nsColor: neutralNSColor)
    static let canvas = Color(nsColor: canvasNSColor)
    static let card = Color(nsColor: cardNSColor)
    static let cardBorder = Color(nsColor: cardBorderNSColor)
    static let brandMarkBg = Color(nsColor: brandMarkBgNSColor)
    static let brandMarkInk = Color(nsColor: brandMarkInkNSColor)

    static func quotaNSColor(percent: Double, usable: Bool) -> NSColor {
        guard usable, percent.isFinite else { return neutralNSColor }
        let rounded = percent.rounded(.toNearestOrAwayFromZero)
        if rounded <= 20 { return dangerNSColor }
        if rounded <= 50 { return warningNSColor }
        return accentNSColor
    }

    static func quotaColor(percent: Double, usable: Bool) -> Color {
        Color(nsColor: quotaNSColor(percent: percent, usable: usable))
    }

    static func memberNSColor(balance: MemberBalance) -> NSColor {
        guard balance.limit > 0 else { return neutralNSColor }
        if balance.available <= 0 { return dangerNSColor }
        guard let pct = balance.remainingPercent else { return neutralNSColor }
        if pct <= 20 { return dangerNSColor }
        if pct <= 50 { return warningNSColor }
        return accentNSColor
    }

    static func memberColor(balance: MemberBalance) -> Color {
        Color(nsColor: memberNSColor(balance: balance))
    }
}

// Menu bar windows can be inactive even while visible. Keep label and fill paired.
struct AtelierPrimaryButton: ButtonStyle {
    @Environment(\.isEnabled) private var enabled
    @Environment(\.controlSize) private var size

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.body.weight(.semibold))
            .padding(.horizontal, 12)
            .padding(.vertical, size == .large ? 9 : 6)
            .foregroundStyle(.white)
            .background(enabled ? AtelierTheme.accentControl : Color(nsColor: .darkGray))
            .clipShape(RoundedRectangle(cornerRadius: 7, style: .continuous))
            .opacity(configuration.isPressed ? 0.8 : enabled ? 1 : 0.65)
    }
}

struct AtelierCard<Content: View>: View {
    var accented: Bool = true
    var spacing: CGFloat = 10
    var padding: CGFloat = 14
    @ViewBuilder let content: () -> Content

    var body: some View {
        VStack(alignment: .leading, spacing: spacing, content: content)
            .padding(padding)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(AtelierTheme.card)
            .overlay(alignment: .top) {
                if accented {
                    Rectangle()
                        .fill(AtelierTheme.accent)
                        .frame(height: 2)
                }
            }
            .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
            .overlay(
                RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .stroke(AtelierTheme.cardBorder, lineWidth: 1)
            )
    }
}

struct AtelierBanner: View {
    let text: String
    let tone: AtelierTheme.BannerTone

    var body: some View {
        Text(text)
            .font(.caption)
            .foregroundStyle(tone.text)
            .fixedSize(horizontal: false, vertical: true)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.leading, 11)
            .padding(.trailing, 9)
            .padding(.vertical, 6)
            .background(tone.fill)
            .overlay(alignment: .leading) {
                Rectangle()
                    .fill(tone.border)
                    .frame(width: 3)
            }
            .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
    }
}

struct AtelierStatusBadge: View {
    let text: String
    let tone: AtelierTheme.BannerTone?

    var body: some View {
        Text(text)
            .font(.caption2.weight(.medium))
            .foregroundStyle(tone?.text ?? AtelierTheme.neutral)
            .padding(.horizontal, 7)
            .padding(.vertical, 2)
            .background(tone?.fill ?? Color(nsColor: AtelierTheme.dynamicNSColor(light: 0xEFEFEA, dark: 0x232825)))
            .clipShape(RoundedRectangle(cornerRadius: 5, style: .continuous))
    }
}
