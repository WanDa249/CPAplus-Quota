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
            case .info:
                return Brand.cpaOnly
                    ? AtelierTheme.dynamicNSColor(light: 0xF0F6FE, dark: 0x1C2E42)
                    : AtelierTheme.dynamicNSColor(light: 0xEAF2ED, dark: 0x1A2A23)
            case .warning: return AtelierTheme.dynamicNSColor(light: 0xFBF5EB, dark: 0x2B2214)
            case .danger: return AtelierTheme.dynamicNSColor(light: 0xFCF3F2, dark: 0x2B1B19)
            }
        }

        var textNSColor: NSColor {
            switch self {
            case .info:
                return Brand.cpaOnly
                    ? AtelierTheme.dynamicNSColor(light: 0x2365A8, dark: 0xBDE2FF)
                    : AtelierTheme.dynamicNSColor(light: 0x143A2F, dark: 0xC6E6D7)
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

    // Core adaptive palette: Switchbox uses Atelier Spruce; CPAplus uses airy Microsoft Fluent Mist Blue.
    /// Prominent control tint (white text on .borderedProminent clears WCAG AA in both Aqua and Dark Aqua).
    static let accentControlNSColor = Brand.cpaOnly
        ? dynamicNSColor(light: 0x2B79C2, dark: 0x2E78C2)
        : dynamicNSColor(light: 0x1B4D3E, dark: 0x2D7A60)
    /// Foreground accent for tabular figures, healthy progress bars, links, and top keylines.
    static let accentNSColor = Brand.cpaOnly
        ? dynamicNSColor(light: 0x2B79C2, dark: 0x7CC4FA)
        : dynamicNSColor(light: 0x1B4D3E, dark: 0x4DB38F)
    /// Mid-range quota (21-50%), frozen待核对, and stale cache warning.
    static let warningNSColor = dynamicNSColor(light: 0xA85D0C, dark: 0xE8AE4F)
    /// Low quota (<=20%), exhausted balance, and connection/auth errors.
    static let dangerNSColor = dynamicNSColor(light: 0xB83227, dark: 0xF28A80)
    /// Unavailable, unsupported, or neutral caption accent.
    static let neutralNSColor = Brand.cpaOnly
        ? dynamicNSColor(light: 0x64748B, dark: 0x9AA8B8)
        : dynamicNSColor(light: 0x5E6660, dark: 0x9AA39D)

    static let canvasNSColor = Brand.cpaOnly
        ? dynamicNSColor(light: 0xF6F8FB, dark: 0x1E2228, lightAlpha: 0.96, darkAlpha: 0.94)
        : dynamicNSColor(light: 0xF7F7F5, dark: 0x111312, lightAlpha: 0.96, darkAlpha: 0.94)
    static let cardNSColor = Brand.cpaOnly
        ? dynamicNSColor(light: 0xFFFFFF, dark: 0x262B33)
        : dynamicNSColor(light: 0xFFFFFF, dark: 0x1A1E1C)
    static let cardBorderNSColor = Brand.cpaOnly
        ? dynamicNSColor(light: 0xDCE7F3, dark: 0x36404F)
        : dynamicNSColor(light: 0xE3E4DF, dark: 0x2C322E)
    static let brandMarkBgNSColor = Brand.cpaOnly
        ? dynamicNSColor(light: 0x2B79C2, dark: 0x2E78C2)
        : dynamicNSColor(light: 0x1B4D3E, dark: 0x215342)
    static let brandMarkInkNSColor = Brand.cpaOnly
        ? dynamicNSColor(light: 0xFFFFFF, dark: 0xFFFFFF)
        : dynamicNSColor(light: 0xD8EFAE, dark: 0xD8EFAE)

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

// Native macOS NSVisualEffectView wrapper for authentic popover & window vibrancy.
struct NativeMacSurface: NSViewRepresentable {
    var material: NSVisualEffectView.Material = .popover
    var blendingMode: NSVisualEffectView.BlendingMode = .behindWindow

    func makeNSView(context: Context) -> NSVisualEffectView {
        let view = NSVisualEffectView()
        view.material = material
        view.blendingMode = blendingMode
        view.state = .active
        return view
    }

    func updateNSView(_ nsView: NSVisualEffectView, context: Context) {
        nsView.material = material
        nsView.blendingMode = blendingMode
        nsView.state = .active
    }
}

// Menu bar windows can be inactive even while visible. Keep label and fill paired,
// with macOS-native hover highlight, subtle top sheen, and continuous squircle corners.
struct AtelierPrimaryButton: ButtonStyle {
    @Environment(\.isEnabled) private var enabled
    @Environment(\.controlSize) private var size
    @State private var hovering = false

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.callout.weight(.semibold))
            .padding(.horizontal, 14)
            .padding(.vertical, size == .large ? 8 : 5.5)
            .foregroundStyle(.white)
            .background(
                ZStack {
                    RoundedRectangle(cornerRadius: 8, style: .continuous)
                        .fill(enabled ? AtelierTheme.accentControl : Color(nsColor: .darkGray))
                    RoundedRectangle(cornerRadius: 8, style: .continuous)
                        .fill(Color.white.opacity(configuration.isPressed ? 0.0 : (hovering && enabled ? 0.09 : 0.03)))
                    RoundedRectangle(cornerRadius: 8, style: .continuous)
                        .stroke(
                            LinearGradient(
                                colors: [Color.white.opacity(0.28), Color.white.opacity(0.04)],
                                startPoint: .top,
                                endPoint: .bottom
                            ),
                            lineWidth: 0.75
                        )
                }
            )
            .shadow(color: Color.black.opacity(enabled ? 0.10 : 0), radius: 2, y: 1)
            .scaleEffect(configuration.isPressed ? 0.985 : 1.0)
            .opacity(configuration.isPressed ? 0.88 : enabled ? 1 : 0.6)
            .onHover { hovering = $0 }
            .animation(.easeOut(duration: 0.12), value: hovering)
    }
}

struct MacHoverMenuButtonStyle: ButtonStyle {
    @Environment(\.isEnabled) private var enabled
    @State private var hovering = false

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .padding(.horizontal, 7)
            .padding(.vertical, 4)
            .background(
                RoundedRectangle(cornerRadius: 6, style: .continuous)
                    .fill(hovering && enabled ? Color.primary.opacity(0.08) : Color.clear)
            )
            .opacity(configuration.isPressed ? 0.7 : enabled ? 1 : 0.45)
            .onHover { hovering = $0 }
    }
}

struct MacIconButtonStyle: ButtonStyle {
    @Environment(\.isEnabled) private var enabled
    @State private var hovering = false

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .frame(width: 24, height: 24)
            .background(
                Circle()
                    .fill(hovering && enabled ? Color.primary.opacity(0.09) : Color.clear)
            )
            .opacity(configuration.isPressed ? 0.7 : enabled ? 1 : 0.45)
            .onHover { hovering = $0 }
    }
}

struct AtelierCard<Content: View>: View {
    @Environment(\.colorScheme) private var colorScheme
    var accented: Bool = true
    var spacing: CGFloat = 10
    var padding: CGFloat = 14
    @ViewBuilder let content: () -> Content

    var body: some View {
        let fill = colorScheme == .dark
            ? Color.white.opacity(0.068)
            : Color.white.opacity(0.78)
        let stroke = colorScheme == .dark
            ? Color.white.opacity(accented ? 0.14 : 0.095)
            : Color.black.opacity(accented ? 0.085 : 0.06)
        VStack(alignment: .leading, spacing: spacing, content: content)
            .padding(padding)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(fill)
            .clipShape(RoundedRectangle(cornerRadius: 11, style: .continuous))
            .overlay(
                RoundedRectangle(cornerRadius: 11, style: .continuous)
                    .stroke(stroke, lineWidth: 0.75)
            )
            .shadow(
                color: Color.black.opacity(colorScheme == .dark ? 0.24 : 0.045),
                radius: colorScheme == .dark ? 4 : 3,
                y: 1
            )
    }
}

struct MacHairlineDivider: View {
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        Rectangle()
            .fill(Color.primary.opacity(colorScheme == .dark ? 0.14 : 0.11))
            .frame(height: 0.75)
    }
}

/// Apple System Settings-style rounded-square SF Symbol badge.
struct MacSettingsIconBadge: View {
    let systemName: String
    let color: Color
    var size: CGFloat = 22

    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: size * 0.25, style: .continuous)
                .fill(
                    LinearGradient(
                        colors: [color.opacity(0.92), color],
                        startPoint: .top,
                        endPoint: .bottom
                    )
                )
            RoundedRectangle(cornerRadius: size * 0.25, style: .continuous)
                .stroke(Color.white.opacity(0.22), lineWidth: 0.5)
            Image(systemName: systemName)
                .font(.system(size: size * 0.52, weight: .semibold))
                .foregroundStyle(.white)
        }
        .frame(width: size, height: size)
        .shadow(color: color.opacity(0.24), radius: 2, y: 1)
    }
}

/// Larger macOS-native icon badge for empty, onboarding, and verification states.
struct MacHeroIconBadge: View {
    let systemName: String
    let color: Color
    var size: CGFloat = 38

    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: size * 0.26, style: .continuous)
                .fill(color.opacity(0.14))
            RoundedRectangle(cornerRadius: size * 0.26, style: .continuous)
                .stroke(color.opacity(0.24), lineWidth: 0.75)
            Image(systemName: systemName)
                .font(.system(size: size * 0.46, weight: .semibold))
                .foregroundStyle(color)
        }
        .frame(width: size, height: size)
    }
}

/// Native macOS Finder/Spotlight-style rounded search field.
struct MacSearchField: View {
    @Environment(\.colorScheme) private var colorScheme
    let placeholder: String
    @Binding var text: String
    var disabled: Bool = false

    var body: some View {
        HStack(spacing: 6) {
            Image(systemName: "magnifyingglass")
                .font(.system(size: 12, weight: .medium))
                .foregroundStyle(.secondary)
            TextField(placeholder, text: $text)
                .textFieldStyle(.plain)
                .font(.callout)
                .disabled(disabled)
            if !text.isEmpty {
                Button {
                    text = ""
                } label: {
                    Image(systemName: "xmark.circle.fill")
                        .font(.system(size: 12))
                        .foregroundStyle(.secondary)
                }
                .buttonStyle(.plain)
                .disabled(disabled)
            }
        }
        .padding(.horizontal, 9)
        .padding(.vertical, 5.5)
        .background(
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .fill(colorScheme == .dark ? Color.white.opacity(0.07) : Color.black.opacity(0.045))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .stroke(Color.primary.opacity(colorScheme == .dark ? 0.14 : 0.10), lineWidth: 0.75)
        )
    }
}

/// Native macOS hover/selection-highlighted row container for inset lists.
struct MacSelectableRow<Content: View>: View {
    let selected: Bool
    let disabled: Bool
    let action: () -> Void
    @ViewBuilder let content: () -> Content
    @State private var hovering = false

    var body: some View {
        Button(action: action) {
            content()
                .padding(.horizontal, 10)
                .padding(.vertical, 7)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(
                    selected
                        ? AtelierTheme.accent.opacity(0.11)
                        : (hovering && !disabled ? Color.primary.opacity(0.045) : Color.clear)
                )
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .disabled(disabled)
        .onHover { hovering = $0 }
    }
}

struct AtelierBanner: View {
    let text: String
    let tone: AtelierTheme.BannerTone
    var compact: Bool = false

    private var symbolName: String {
        switch tone {
        case .info: return "info.circle.fill"
        case .warning: return "exclamationmark.triangle.fill"
        case .danger: return "exclamationmark.circle.fill"
        }
    }

    var body: some View {
        HStack(alignment: .top, spacing: 6) {
            Image(systemName: symbolName)
                .font(.system(size: compact ? 10.5 : 11.5, weight: .semibold))
                .foregroundStyle(tone.border)
                .padding(.top, 1.5)
            Text(text)
                .font(.caption)
                .foregroundStyle(tone.text)
                .fixedSize(horizontal: false, vertical: true)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.leading, 9)
        .padding(.trailing, 8)
        .padding(.vertical, compact ? 4 : 6)
        .background(tone.fill)
        .overlay(alignment: .leading) {
            Rectangle()
                .fill(tone.border)
                .frame(width: 2.5)
        }
        .clipShape(RoundedRectangle(cornerRadius: 7.5, style: .continuous))
    }
}

struct AtelierStatusBadge: View {
    let text: String
    let tone: AtelierTheme.BannerTone?

    var body: some View {
        Text(text)
            .font(.caption2.weight(.medium))
            .foregroundStyle(tone?.text ?? AtelierTheme.neutral)
            .padding(.horizontal, 7.5)
            .padding(.vertical, 2.5)
            .background(tone?.fill ?? Color.primary.opacity(0.06))
            .clipShape(Capsule())
    }
}
