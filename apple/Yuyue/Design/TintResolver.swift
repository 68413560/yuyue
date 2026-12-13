import SwiftUI
import YuyueCore

public extension YYRGBA {
    init(hex: String, alpha: Double = 1) {
        let s = hex.trimmingCharacters(in: .whitespacesAndNewlines).replacingOccurrences(of: "#", with: "")
        guard s.count == 6, let v = UInt64(s, radix: 16) else {
            self.init(138, 101, 63, alpha)
            return
        }
        self.init(Double((v >> 16) & 0xFF), Double((v >> 8) & 0xFF), Double(v & 0xFF), alpha)
    }
}

/// Core-backed resolution for the 4 built-in tints and any user-picked custom `#RRGGBB` theme color.
public extension YYTint {
    static let customTintLastKey = "appearance.tint.custom"
    static let defaultCustomHex = "#3B6EA5"
    private static var customCache: [String: (YYTint, TintPalette)] = [:]

    var isCustom: Bool { id.hasPrefix("#") }

    /// Value passed to `yy.applySettings({ tint })` (`"custom"` for user hex, preset id otherwise).
    var readerTintID: String { isCustom ? "custom" : id }

    /// Inline `--yy-tc-*` CSS custom properties for custom theme colors, or `nil` for built-in presets.
    var readerStyle: String? {
        guard isCustom else { return nil }
        return Self.palette(for: id).readerStyle
    }

    /// Resolves a built-in tint id (`camel`/`sage`/`mist`/`blush`) or custom `#RRGGBB` hex via Core.
    static func resolve(_ raw: String?) -> YYTint {
        let trimmed = (raw ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        if let preset = all.first(where: { $0.id.caseInsensitiveCompare(trimmed) == .orderedSame }) {
            return preset
        }
        guard trimmed.hasPrefix("#") else { return byDefault }
        return cachedEntry(for: trimmed).0
    }

    /// Returns the Core `TintPalette` for a preset or custom `#RRGGBB` tint.
    static func palette(for raw: String?) -> TintPalette {
        cachedEntry(for: raw ?? "").1
    }

    private static func cachedEntry(for raw: String) -> (YYTint, TintPalette) {
        let key = raw.trimmingCharacters(in: .whitespacesAndNewlines).uppercased()
        if let hit = customCache[key] { return hit }
        let p = resolveTint(spec: raw)
        let tint: YYTint
        if !p.isCustom, let preset = all.first(where: { $0.id == p.id }) {
            tint = preset
        } else {
            tint = YYTint(
                id: p.id,
                name: String(localized: "自选"),
                black: .yyDynamic(light: YYRGBA(hex: p.light.black), dark: YYRGBA(hex: p.dark.black)),
                onBlack: .yyDynamic(light: YYRGBA(hex: p.light.onBlack), dark: YYRGBA(hex: p.dark.onBlack)),
                accent: .yyDynamic(light: YYRGBA(hex: p.light.accent), dark: YYRGBA(hex: p.dark.accent)),
                accentSoft: .yyDynamic(light: YYRGBA(hex: p.light.accentSoft), dark: YYRGBA(hex: p.dark.accentSoft)),
                edge: .yyDynamic(light: YYRGBA(hex: p.light.edge), dark: YYRGBA(hex: p.dark.edge)),
                fill: .yyDynamic(light: YYRGBA(hex: p.light.fill), dark: YYRGBA(hex: p.dark.fill)),
                soft: .yyDynamic(light: YYRGBA(hex: p.light.soft), dark: YYRGBA(hex: p.dark.soft)),
                onSoft: .yyDynamic(light: YYRGBA(hex: p.light.onSoft), dark: YYRGBA(hex: p.dark.onSoft)),
                paperAccentLight: Color(yy: YYRGBA(hex: p.paperAccentLight)),
                paperAccentDark: Color(yy: YYRGBA(hex: p.paperAccentDark)),
                playPlain: Color(yy: YYRGBA(hex: p.playLight)),
                playKami: Color(yy: YYRGBA(hex: p.playLight)),
                playDark: Color(yy: YYRGBA(hex: p.playDark)),
                playKaminight: Color(yy: YYRGBA(hex: p.playDark)),
                playSage: Color(yy: YYRGBA(hex: p.playLight))
            )
        }
        if customCache.count > 64 { customCache.removeAll() }
        let entry = (tint, p)
        customCache[key] = entry
        return entry
    }
}
