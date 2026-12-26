import AppKit
import SwiftUI

/// Vector brand mark and native macOS template menu bar / app icons in Atelier Spruce.
struct SwitchboxBrandMark: View {
    var size: CGFloat = 20

    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: size * 0.24, style: .continuous)
                .fill(AtelierTheme.brandMarkBg)
            SwitchboxRelayShape()
                .stroke(
                    AtelierTheme.brandMarkInk,
                    style: StrokeStyle(lineWidth: max(1.3, size * (4.6 / 64.0)), lineCap: .round, lineJoin: .round)
                )
            GeometryReader { geo in
                let s = min(geo.size.width, geo.size.height) / 64.0
                let d = max(2.2, 7.4 * s)
                ForEach(Array(SwitchboxRelayGeometry.nodes.enumerated()), id: \.offset) { _, pt in
                    Circle()
                        .fill(AtelierTheme.brandMarkInk)
                        .frame(width: d, height: d)
                        .position(x: pt.x * s, y: pt.y * s)
                }
            }
        }
        .frame(width: size, height: size)
        .accessibilityHidden(true)
    }
}

/// Layered frosted Fluent glass card + dual blue/teal quota bars matching cpa-quota.ico.
struct CpaBrandMark: View {
    var size: CGFloat = 22

    var body: some View {
        ZStack {
            // Back sky-blue tilted layer
            RoundedRectangle(cornerRadius: size * 0.22, style: .continuous)
                .fill(
                    LinearGradient(
                        colors: [Color(red: 0.28, green: 0.67, blue: 0.98), Color(red: 0.14, green: 0.49, blue: 0.86)],
                        startPoint: .topLeading,
                        endPoint: .bottomTrailing
                    )
                )
                .frame(width: size * 0.72, height: size * 0.72)
                .offset(x: size * 0.13, y: -size * 0.10)

            // Front frosted glass quota card
            RoundedRectangle(cornerRadius: size * 0.22, style: .continuous)
                .fill(
                    LinearGradient(
                        colors: [Color.white.opacity(0.96), Color(red: 0.89, green: 0.95, blue: 1.0)],
                        startPoint: .topLeading,
                        endPoint: .bottomTrailing
                    )
                )
                .overlay(
                    RoundedRectangle(cornerRadius: size * 0.22, style: .continuous)
                        .stroke(Color(red: 0.73, green: 0.85, blue: 0.98), lineWidth: max(0.75, size * 0.03))
                )
                .overlay(
                    VStack(alignment: .leading, spacing: size * 0.10) {
                        ZStack(alignment: .leading) {
                            Capsule().fill(Color(red: 0.80, green: 0.88, blue: 0.97))
                            Capsule().fill(Color(red: 0.15, green: 0.48, blue: 0.86)).frame(width: size * 0.36)
                        }
                        .frame(width: size * 0.50, height: max(2.2, size * 0.12))
                        ZStack(alignment: .leading) {
                            Capsule().fill(Color(red: 0.80, green: 0.88, blue: 0.97))
                            Capsule().fill(Color(red: 0.12, green: 0.64, blue: 0.75)).frame(width: size * 0.26)
                        }
                        .frame(width: size * 0.50, height: max(2.2, size * 0.12))
                    }
                    .padding(.top, size * 0.06)
                )
                .frame(width: size * 0.76, height: size * 0.72)
                .offset(x: -size * 0.08, y: size * 0.08)
                .shadow(color: Color(red: 0.12, green: 0.40, blue: 0.76).opacity(0.18), radius: size * 0.08, y: size * 0.04)
        }
        .frame(width: size, height: size)
        .accessibilityHidden(true)
    }
}

enum SwitchboxRelayGeometry {
    static let nodes: [CGPoint] = [
        CGPoint(x: 44, y: 16),
        CGPoint(x: 47, y: 27),
        CGPoint(x: 20, y: 46)
    ]

    /// Adds the Switchbox S-relay path using exact cubic Beziers (y-down 64x64 coordinate space).
    static func addRelay(to path: inout Path, scale s: CGFloat, originX ox: CGFloat = 0, originY oy: CGFloat = 0) {
        func p(_ x: CGFloat, _ y: CGFloat) -> CGPoint { CGPoint(x: ox + x * s, y: oy + y * s) }
        path.move(to: p(44, 16))
        path.addLine(to: p(26, 16))
        path.addCurve(to: p(18.5, 23.5), control1: p(21.858, 16), control2: p(18.5, 19.358))
        path.addCurve(to: p(26, 31), control1: p(18.5, 27.642), control2: p(21.858, 31))
        path.addLine(to: p(38, 31))
        path.addCurve(to: p(45.5, 38.5), control1: p(42.142, 31), control2: p(45.5, 34.358))
        path.addCurve(to: p(38, 46), control1: p(45.5, 42.642), control2: p(42.142, 46))
        path.addLine(to: p(20, 46))
        path.move(to: p(38, 31))
        path.addLine(to: p(47, 27))
    }

    static func bezierPath(scale s: CGFloat, originX ox: CGFloat, originY oy: CGFloat) -> NSBezierPath {
        func p(_ x: CGFloat, _ y: CGFloat) -> NSPoint { NSPoint(x: ox + x * s, y: oy + y * s) }
        let path = NSBezierPath()
        path.move(to: p(44, 16))
        path.line(to: p(26, 16))
        path.curve(to: p(18.5, 23.5), controlPoint1: p(21.858, 16), controlPoint2: p(18.5, 19.358))
        path.curve(to: p(26, 31), controlPoint1: p(18.5, 27.642), controlPoint2: p(21.858, 31))
        path.line(to: p(38, 31))
        path.curve(to: p(45.5, 38.5), controlPoint1: p(42.142, 31), controlPoint2: p(45.5, 34.358))
        path.curve(to: p(38, 46), controlPoint1: p(45.5, 42.642), controlPoint2: p(42.142, 46))
        path.line(to: p(20, 46))
        path.move(to: p(38, 31))
        path.line(to: p(47, 27))
        path.lineCapStyle = .round
        path.lineJoinStyle = .round
        return path
    }
}

struct SwitchboxRelayShape: Shape {
    func path(in rect: CGRect) -> Path {
        var path = Path()
        let s = min(rect.width, rect.height) / 64.0
        let ox = rect.minX + (rect.width - 64.0 * s) / 2.0
        let oy = rect.minY + (rect.height - 64.0 * s) / 2.0
        SwitchboxRelayGeometry.addRelay(to: &path, scale: s, originX: ox, originY: oy)
        return path
    }
}

enum AtelierIcons {
    /// Native monochrome template icon (18x18pt) for NSStatusBar; macOS adapts it to light/dark menu bars automatically.
    static func menuBarImage() -> NSImage {
        let size = NSSize(width: 18, height: 18)
        let image = NSImage(size: size, flipped: true) { rect in
            // Map active glyph bounds (14..52, 12..50 => 38x38) cleanly into 14x14pt centered in 18x18pt.
            let targetSpan: CGFloat = 14.0
            let scale = targetSpan / 38.0
            let ox = rect.minX + (rect.width - targetSpan) / 2.0 - 14.0 * scale
            let oy = rect.minY + (rect.height - targetSpan) / 2.0 - 12.0 * scale

            let ink = NSColor.black
            ink.setStroke()
            ink.setFill()

            let path = SwitchboxRelayGeometry.bezierPath(scale: scale, originX: ox, originY: oy)
            path.lineWidth = 1.65
            path.stroke()

            let dotR: CGFloat = 1.5
            for node in SwitchboxRelayGeometry.nodes {
                let cx = ox + node.x * scale
                let cy = oy + node.y * scale
                NSBezierPath(ovalIn: NSRect(x: cx - dotR, y: cy - dotR, width: dotR * 2, height: dotR * 2)).fill()
            }
            return true
        }
        image.isTemplate = true
        return image
    }

    /// Full-color Atelier Spruce macOS squircle icon fallback (used when launched outside a bundled .icns context).
    static func appIconImage(size dimension: CGFloat = 256) -> NSImage {
        let size = NSSize(width: dimension, height: dimension)
        return NSImage(size: size, flipped: true) { _ in
            let margin = dimension * (100.0 / 1024.0)
            let tile = dimension - margin * 2.0
            let radius = tile * (185.0 / 824.0)
            let tileRect = NSRect(x: margin, y: margin, width: tile, height: tile)
            let bgPath = NSBezierPath(roundedRect: tileRect, xRadius: radius, yRadius: radius)

            if let gradient = NSGradient(
                starting: NSColor(srgbRed: 32.0 / 255.0, green: 91.0 / 255.0, blue: 73.0 / 255.0, alpha: 1),
                ending: NSColor(srgbRed: 22.0 / 255.0, green: 62.0 / 255.0, blue: 50.0 / 255.0, alpha: 1)
            ) {
                gradient.draw(in: bgPath, angle: 90)
            } else {
                NSColor(srgbRed: 27.0 / 255.0, green: 77.0 / 255.0, blue: 62.0 / 255.0, alpha: 1).setFill()
                bgPath.fill()
            }

            let fg = NSColor(srgbRed: 216.0 / 255.0, green: 239.0 / 255.0, blue: 174.0 / 255.0, alpha: 1)
            fg.setStroke()
            fg.setFill()

            let s = tile / 64.0
            let relay = SwitchboxRelayGeometry.bezierPath(scale: s, originX: margin, originY: margin)
            relay.lineWidth = 4.6 * s
            relay.stroke()

            let dotR = 3.7 * s
            for node in SwitchboxRelayGeometry.nodes {
                let cx = margin + node.x * s
                let cy = margin + node.y * s
                NSBezierPath(ovalIn: NSRect(x: cx - dotR, y: cy - dotR, width: dotR * 2, height: dotR * 2)).fill()
            }
            return true
        }
    }
}
