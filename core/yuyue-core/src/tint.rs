//! 主题色 (theme accent tint): resolves the 4 built-in matte tints (`camel`, `sage`, `mist`,
//! `blush`) and any user-picked custom `#RRGGBB` hex color into a complete, WCAG-checked
//! light/dark UI, button (`细笔清框`), paper-accent, and reader-CSS palette — identical on
//! macOS, iOS, Android, and Windows.

use crate::i18n::tr;

/// Theme tint colour tokens for one UI appearance (light or dark).
/// All fields are opaque `#RRGGBB` strings.
#[derive(Clone, Debug, PartialEq, Eq, uniffi::Record)]
pub struct TintModeColors {
    pub black: String,
    pub on_black: String,
    pub accent: String,
    pub accent_soft: String,
    pub edge: String,
    pub fill: String,
    pub soft: String,
    pub on_soft: String,
    /// 「细笔清框」 primary button text/icon ink.
    pub button_ink: String,
    /// 「细笔清框」 quieter accent ink.
    pub button_ink_soft: String,
    /// 「细笔清框」 default hairline stroke RGB.
    pub button_stroke: String,
    /// 「细笔清框」 emphasized/hover stroke RGB.
    pub button_stroke_hi: String,
    /// 「细笔清框」 translucent wash base RGB.
    pub button_wash_base: String,
}

/// Complete resolved theme tint palette shared across all four native shells and the reader WebView.
#[derive(Clone, Debug, PartialEq, Eq, uniffi::Record)]
pub struct TintPalette {
    /// Canonical id: `"camel"` | `"sage"` | `"mist"` | `"blush"` or normalized uppercase `"#RRGGBB"`.
    pub id: String,
    /// `true` when resolved from a user custom `#RRGGBB` hex rather than a built-in preset.
    pub is_custom: bool,
    /// Localized display name (`暖纸`/`草木`/`烟雨`/`海棠`, or `自选`/`Custom` for custom hex).
    pub name: String,
    /// Swatch preview `#RRGGBB` (exact user-chosen hex for custom, light accent for built-ins).
    pub seed: String,
    pub light: TintModeColors,
    pub dark: TintModeColors,
    /// Accent drawn on light papers (素白、纸本、芦苇) and dark papers (暗黑、纸本 · 夜).
    pub paper_accent_light: String,
    pub paper_accent_dark: String,
    /// Play button fill on light and dark papers (铅纸 never follows tint).
    pub play_light: String,
    pub play_dark: String,
    /// Inline `--yy-tc-*` CSS custom property declarations for `yy.applySettings({ tintStyle })`.
    /// `None` for built-in presets (handled by static `tokens.css` / `reader.css`).
    pub reader_style: Option<String>,
}

#[derive(Clone, Copy, Debug)]
struct Rgb(f64, f64, f64);

const LIGHT_PAPER_BG: Rgb = Rgb(248.0, 245.0, 240.0); // #F8F5F0
const DARK_CARD_BG: Rgb = Rgb(27.0, 28.0, 30.0); // #1B1C1E

impl Rgb {
    fn parse_hash_hex(s: &str) -> Option<Rgb> {
        let h = s.trim().strip_prefix('#')?;
        if h.len() != 6 || !h.bytes().all(|b| b.is_ascii_hexdigit()) {
            return None;
        }
        let at = |i: usize| u8::from_str_radix(&h[i..i + 2], 16).ok().map(f64::from);
        Some(Rgb(at(0)?, at(2)?, at(4)?))
    }

    fn hex(self) -> String {
        let c = |v: f64| v.round().clamp(0.0, 255.0) as u8;
        format!("#{:02X}{:02X}{:02X}", c(self.0), c(self.1), c(self.2))
    }

    fn rgba(self, alpha: f64) -> String {
        let c = |v: f64| v.round().clamp(0.0, 255.0) as u8;
        format!("rgba({},{},{},{alpha:.2})", c(self.0), c(self.1), c(self.2))
    }

    fn mix(self, other: Rgb, t: f64) -> Rgb {
        let t = t.clamp(0.0, 1.0);
        Rgb(
            self.0 + (other.0 - self.0) * t,
            self.1 + (other.1 - self.1) * t,
            self.2 + (other.2 - self.2) * t,
        )
    }

    fn luminance(self) -> f64 {
        let ch = |v: f64| {
            let v = (v / 255.0).clamp(0.0, 1.0);
            if v <= 0.03928 {
                v / 12.92
            } else {
                ((v + 0.055) / 1.055).powf(2.4)
            }
        };
        0.2126 * ch(self.0) + 0.7152 * ch(self.1) + 0.0722 * ch(self.2)
    }

    fn to_hsl(self) -> (f64, f64, f64) {
        let (r, g, b) = (self.0 / 255.0, self.1 / 255.0, self.2 / 255.0);
        let (max, min) = (r.max(g).max(b), r.min(g).min(b));
        let l = (max + min) / 2.0;
        let d = max - min;
        if d < 1e-9 {
            return (0.0, 0.0, l * 100.0);
        }
        let s = d / (1.0 - (2.0 * l - 1.0).abs());
        let h = if max == r {
            60.0 * ((g - b) / d).rem_euclid(6.0)
        } else if max == g {
            60.0 * ((b - r) / d + 2.0)
        } else {
            60.0 * ((r - g) / d + 4.0)
        };
        (h, s * 100.0, l * 100.0)
    }

    fn from_hsl(h: f64, s: f64, l: f64) -> Rgb {
        let (s, l) = (s.clamp(0.0, 100.0) / 100.0, l.clamp(0.0, 100.0) / 100.0);
        let a = s * l.min(1.0 - l);
        let f = |n: f64| {
            let k = (n + h.rem_euclid(360.0) / 30.0) % 12.0;
            (l - a * (k - 3.0).min(9.0 - k).clamp(-1.0, 1.0)) * 255.0
        };
        Rgb(f(0.0), f(8.0), f(4.0))
    }
}

/// Binary-searches HSL lightness at fixed `(h, s)` so the resulting sRGB color hits `target_lum`.
fn rgb_at_luminance(h: f64, s: f64, target_lum: f64) -> Rgb {
    let target = target_lum.clamp(0.0, 1.0);
    let mut lo = 0.0_f64;
    let mut hi = 100.0_f64;
    for _ in 0..24 {
        let mid = 0.5 * (lo + hi);
        if Rgb::from_hsl(h, s, mid).luminance() < target {
            lo = mid;
        } else {
            hi = mid;
        }
    }
    Rgb::from_hsl(h, s, 0.5 * (lo + hi))
}

fn preset_camel() -> TintPalette {
    TintPalette {
        id: "camel".to_string(),
        is_custom: false,
        name: tr("暖纸", "Warm Paper"),
        seed: "#8A653F".to_string(),
        light: TintModeColors {
            black: "#F1E7DB".to_string(),
            on_black: "#7B5937".to_string(),
            accent: "#8A653F".to_string(),
            accent_soft: "#F3ECE3".to_string(),
            edge: "#BFA07E".to_string(),
            fill: "#8A653F".to_string(),
            soft: "#F3ECE3".to_string(),
            on_soft: "#7B5937".to_string(),
            button_ink: "#7B5937".to_string(),
            button_ink_soft: "#8E6F4E".to_string(),
            button_stroke: "#BFA07E".to_string(),
            button_stroke_hi: "#8A653F".to_string(),
            button_wash_base: "#8A653F".to_string(),
        },
        dark: TintModeColors {
            black: "#2D2722".to_string(),
            on_black: "#DBB790".to_string(),
            accent: "#C89B70".to_string(),
            accent_soft: "#2D2722".to_string(),
            edge: "#6B5B4A".to_string(),
            fill: "#A0754F".to_string(),
            soft: "#2D2722".to_string(),
            on_soft: "#DBB790".to_string(),
            button_ink: "#DBB790".to_string(),
            button_ink_soft: "#BEA07E".to_string(),
            button_stroke: "#DBB790".to_string(),
            button_stroke_hi: "#DBB790".to_string(),
            button_wash_base: "#DBB790".to_string(),
        },
        paper_accent_light: "#8A653F".to_string(),
        paper_accent_dark: "#A0754F".to_string(),
        play_light: "#8A653F".to_string(),
        play_dark: "#A0754F".to_string(),
        reader_style: None,
    }
}

fn preset_sage() -> TintPalette {
    TintPalette {
        id: "sage".to_string(),
        is_custom: false,
        name: tr("草木", "Sage"),
        seed: "#4F7657".to_string(),
        light: TintModeColors {
            black: "#E2EDE4".to_string(),
            on_black: "#446A4D".to_string(),
            accent: "#4F7657".to_string(),
            accent_soft: "#EAF0EB".to_string(),
            edge: "#8FB097".to_string(),
            fill: "#4F7657".to_string(),
            soft: "#EAF0EB".to_string(),
            on_soft: "#446A4D".to_string(),
            button_ink: "#446A4D".to_string(),
            button_ink_soft: "#5D8065".to_string(),
            button_stroke: "#8FB097".to_string(),
            button_stroke_hi: "#4F7657".to_string(),
            button_wash_base: "#4F7657".to_string(),
        },
        dark: TintModeColors {
            black: "#252D25".to_string(),
            on_black: "#A4CFAF".to_string(),
            accent: "#82B492".to_string(),
            accent_soft: "#252D25".to_string(),
            edge: "#4E6254".to_string(),
            fill: "#5A8A6A".to_string(),
            soft: "#252D25".to_string(),
            on_soft: "#A4CFAF".to_string(),
            button_ink: "#A4CFAF".to_string(),
            button_ink_soft: "#89B294".to_string(),
            button_stroke: "#A4CFAF".to_string(),
            button_stroke_hi: "#A4CFAF".to_string(),
            button_wash_base: "#A4CFAF".to_string(),
        },
        paper_accent_light: "#4F7657".to_string(),
        paper_accent_dark: "#5A8A6A".to_string(),
        play_light: "#4F7657".to_string(),
        play_dark: "#5A8A6A".to_string(),
        reader_style: None,
    }
}

fn preset_mist() -> TintPalette {
    TintPalette {
        id: "mist".to_string(),
        is_custom: false,
        name: tr("烟雨", "Mist"),
        seed: "#4F6D88".to_string(),
        light: TintModeColors {
            black: "#E1E9F0".to_string(),
            on_black: "#44627C".to_string(),
            accent: "#4F6D88".to_string(),
            accent_soft: "#EAEFF3".to_string(),
            edge: "#8FA9BF".to_string(),
            fill: "#4F6D88".to_string(),
            soft: "#EAEFF3".to_string(),
            on_soft: "#44627C".to_string(),
            button_ink: "#44627C".to_string(),
            button_ink_soft: "#5F7A92".to_string(),
            button_stroke: "#8FA9BF".to_string(),
            button_stroke_hi: "#4F6D88".to_string(),
            button_wash_base: "#4F6D88".to_string(),
        },
        dark: TintModeColors {
            black: "#252D35".to_string(),
            on_black: "#A8C6DC".to_string(),
            accent: "#8CAEC2".to_string(),
            accent_soft: "#252D35".to_string(),
            edge: "#505F6B".to_string(),
            fill: "#6A8A9A".to_string(),
            soft: "#252D35".to_string(),
            on_soft: "#A8C6DC".to_string(),
            button_ink: "#A8C6DC".to_string(),
            button_ink_soft: "#8EAAC0".to_string(),
            button_stroke: "#A8C6DC".to_string(),
            button_stroke_hi: "#A8C6DC".to_string(),
            button_wash_base: "#A8C6DC".to_string(),
        },
        paper_accent_light: "#4F6D88".to_string(),
        paper_accent_dark: "#6A8A9A".to_string(),
        play_light: "#4F6D88".to_string(),
        play_dark: "#6A8A9A".to_string(),
        reader_style: None,
    }
}

fn preset_blush() -> TintPalette {
    TintPalette {
        id: "blush".to_string(),
        is_custom: false,
        name: tr("海棠", "Blush"),
        seed: "#A5656F".to_string(),
        light: TintModeColors {
            black: "#F3E3E5".to_string(),
            on_black: "#8C4E59".to_string(),
            accent: "#A5656F".to_string(),
            accent_soft: "#F5ECEE".to_string(),
            edge: "#BE8992".to_string(),
            fill: "#A5656F".to_string(),
            soft: "#F5ECEE".to_string(),
            on_soft: "#8C4E59".to_string(),
            button_ink: "#8C4E59".to_string(),
            button_ink_soft: "#9B656F".to_string(),
            button_stroke: "#BE8992".to_string(),
            button_stroke_hi: "#955661".to_string(),
            button_wash_base: "#A5656F".to_string(),
        },
        dark: TintModeColors {
            black: "#332A2A".to_string(),
            on_black: "#E2B4BB".to_string(),
            accent: "#D28F99".to_string(),
            accent_soft: "#332A2A".to_string(),
            edge: "#6E585B".to_string(),
            fill: "#A5656F".to_string(),
            soft: "#332A2A".to_string(),
            on_soft: "#E2B4BB".to_string(),
            button_ink: "#E2B4BB".to_string(),
            button_ink_soft: "#C699A0".to_string(),
            button_stroke: "#E2B4BB".to_string(),
            button_stroke_hi: "#E2B4BB".to_string(),
            button_wash_base: "#E2B4BB".to_string(),
        },
        paper_accent_light: "#A5656F".to_string(),
        paper_accent_dark: "#D28F99".to_string(),
        play_light: "#A5656F".to_string(),
        play_dark: "#D28F99".to_string(),
        reader_style: None,
    }
}

fn derive_custom(seed: Rgb) -> TintPalette {
    let seed_hex = seed.hex();
    let (h, s, _) = seed.to_hsl();
    let achromatic = s < 6.0;
    let seed_lum = seed.luminance();

    // Light mode: preserve the user's chosen color when it already reads cleanly on warm paper,
    // clamping only extreme lightness (pure white / neon yellow / pure black) into a crisp band.
    let s_light = if achromatic { s } else { s.clamp(16.0, 86.0) };
    let light_accent = if (0.018..=0.205).contains(&seed_lum) && (achromatic || s <= 88.0) {
        seed
    } else if seed_lum > 0.205 {
        rgb_at_luminance(h, s_light, 0.18)
    } else {
        rgb_at_luminance(h, s_light, 0.022)
    };
    let light_accent_lum = light_accent.luminance();
    let light_on_black = if light_accent_lum <= 0.135 {
        light_accent
    } else {
        rgb_at_luminance(h, s_light, (light_accent_lum * 0.72).clamp(0.018, 0.132))
    };
    let light_button_ink_soft = light_on_black.mix(light_accent, 0.55).mix(LIGHT_PAPER_BG, 0.08);
    let light_edge = light_accent.mix(LIGHT_PAPER_BG, 0.44);
    let light_stroke_hi = if light_accent_lum > 0.17 {
        rgb_at_luminance(h, s_light, 0.155)
    } else {
        light_accent
    };
    let light_black = light_accent.mix(LIGHT_PAPER_BG, 0.87);
    let light_soft = light_accent.mix(LIGHT_PAPER_BG, 0.91);

    // Dark mode: lift hue onto dark paper (#1A1613 / #1B1C1E) with gentle saturation to avoid halation,
    // keeping switch/button fills in a balanced mid-band so white thumbs and icons stay crisp.
    let s_dark = if achromatic { s } else { (s * 0.86).clamp(18.0, 68.0) };
    let dark_accent = rgb_at_luminance(h, s_dark, 0.38);
    let dark_on_black = rgb_at_luminance(h, if achromatic { s } else { (s_dark * 1.06).min(72.0) }, 0.53);
    let dark_button_ink_soft = dark_on_black.mix(DARK_CARD_BG, 0.16);
    let dark_fill = rgb_at_luminance(h, if achromatic { s } else { (s_dark * 0.85).clamp(16.0, 62.0) }, 0.21);
    let dark_edge = dark_accent.mix(DARK_CARD_BG, 0.55);
    let dark_black = dark_accent.mix(DARK_CARD_BG, 0.89);

    let light_accent_hex = light_accent.hex();
    let dark_accent_hex = dark_accent.hex();
    let light_soft_hex = light_soft.hex();
    let dark_black_hex = dark_black.hex();
    let light_edge_hex = light_edge.hex();
    let dark_edge_hex = dark_edge.hex();
    let dark_fill_hex = dark_fill.hex();

    let reader_style = format!(
        "--yy-tc-accent-l:{light_accent_hex};--yy-tc-accent-d:{dark_accent_hex};\
         --yy-tc-accent-soft-l:{light_soft_hex};--yy-tc-accent-soft-d:{dark_black_hex};\
         --yy-tc-edge-l:{light_edge_hex};--yy-tc-edge-d:{dark_edge_hex};\
         --yy-tc-fill-l:{light_accent_hex};--yy-tc-fill-d:{dark_fill_hex};\
         --yy-tc-main-l:{light_accent_hex};--yy-tc-main-d:{dark_fill_hex};\
         --yy-tc-mk-line-l:{};--yy-tc-mk-dot-l:{};\
         --yy-tc-mk-line-d:{};--yy-tc-mk-dot-d:{}",
        light_accent.rgba(0.88),
        light_accent.rgba(0.82),
        dark_accent.rgba(0.90),
        dark_accent.rgba(0.84),
    );

    TintPalette {
        id: seed_hex.clone(),
        is_custom: true,
        name: tr("自选", "Custom"),
        seed: seed_hex,
        light: TintModeColors {
            black: light_black.hex(),
            on_black: light_on_black.hex(),
            accent: light_accent_hex.clone(),
            accent_soft: light_soft_hex.clone(),
            edge: light_edge_hex.clone(),
            fill: light_accent_hex.clone(),
            soft: light_soft_hex,
            on_soft: light_on_black.hex(),
            button_ink: light_on_black.hex(),
            button_ink_soft: light_button_ink_soft.hex(),
            button_stroke: light_edge_hex,
            button_stroke_hi: light_stroke_hi.hex(),
            button_wash_base: light_accent_hex.clone(),
        },
        dark: TintModeColors {
            black: dark_black_hex.clone(),
            on_black: dark_on_black.hex(),
            accent: dark_accent_hex,
            accent_soft: dark_black_hex.clone(),
            edge: dark_edge_hex,
            fill: dark_fill_hex.clone(),
            soft: dark_black_hex,
            on_soft: dark_on_black.hex(),
            button_ink: dark_on_black.hex(),
            button_ink_soft: dark_button_ink_soft.hex(),
            button_stroke: dark_on_black.hex(),
            button_stroke_hi: dark_on_black.hex(),
            button_wash_base: dark_on_black.hex(),
        },
        paper_accent_light: light_accent_hex.clone(),
        paper_accent_dark: dark_fill_hex.clone(),
        play_light: light_accent_hex,
        play_dark: dark_fill_hex,
        reader_style: Some(reader_style),
    }
}

/// Resolves a built-in theme tint id (`"camel"`, `"sage"`, `"mist"`, `"blush"`) or custom
/// `"#RRGGBB"` hex string into a full light/dark UI, button, and reader palette.
/// Unknown or legacy values (such as `"winblue"`) fall back to `"camel"`.
#[uniffi::export]
pub fn resolve_tint(spec: String) -> TintPalette {
    let trimmed = spec.trim();
    if trimmed.eq_ignore_ascii_case("camel") {
        return preset_camel();
    }
    if trimmed.eq_ignore_ascii_case("sage") {
        return preset_sage();
    }
    if trimmed.eq_ignore_ascii_case("mist") {
        return preset_mist();
    }
    if trimmed.eq_ignore_ascii_case("blush") {
        return preset_blush();
    }
    if let Some(rgb) = Rgb::parse_hash_hex(trimmed) {
        return derive_custom(rgb);
    }
    preset_camel()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn contrast(a: &str, b: &str) -> f64 {
        let la = Rgb::parse_hash_hex(a).unwrap().luminance();
        let lb = Rgb::parse_hash_hex(b).unwrap().luminance();
        let (hi, lo) = if la > lb { (la, lb) } else { (lb, la) };
        (hi + 0.05) / (lo + 0.05)
    }

    #[test]
    fn built_in_presets_preserve_exact_tokens() {
        let camel = resolve_tint("camel".into());
        assert_eq!(camel.id, "camel");
        assert!(!camel.is_custom);
        assert_eq!(camel.light.accent, "#8A653F");
        assert_eq!(camel.light.button_ink, "#7B5937");
        assert_eq!(camel.dark.accent, "#C89B70");
        assert_eq!(camel.dark.fill, "#A0754F");
        assert!(camel.reader_style.is_none());

        let sage = resolve_tint("SAGE".into());
        assert_eq!(sage.id, "sage");
        assert_eq!(sage.light.accent, "#4F7657");
        assert_eq!(sage.dark.button_ink, "#A4CFAF");

        let mist = resolve_tint("mist".into());
        assert_eq!(mist.id, "mist");
        assert_eq!(mist.light.accent, "#4F6D88");
        assert_eq!(mist.dark.button_ink, "#A8C6DC");

        let blush = resolve_tint("blush".into());
        assert_eq!(blush.id, "blush");
        assert_eq!(blush.light.button_stroke_hi, "#955661");
        assert_eq!(blush.paper_accent_dark, "#D28F99");
    }

    #[test]
    fn unknown_and_legacy_ids_fall_back_to_camel() {
        for raw in ["", "winblue", "unknown-id", "#GGGGGG", "2563EB", "#123"] {
            let p = resolve_tint(raw.into());
            assert_eq!(p.id, "camel", "raw={raw}");
            assert!(!p.is_custom, "raw={raw}");
            assert!(p.reader_style.is_none(), "raw={raw}");
        }
    }

    #[test]
    fn custom_hex_normalizes_and_meets_contrast_bounds_across_extremes() {
        let samples = [
            "#2563eb", // royal blue (already readable in light)
            "#7C3AED", // vivid violet
            "#F59E0B", // bright amber
            "#FFFF00", // pure neon yellow
            "#00FF00", // pure neon green
            "#FF00FF", // magenta
            "#FFFFFF", // pure white
            "#000000", // pure black
            "#808080", // neutral mid grey
            "#C2473A", // cinnabar red
            "#157980", // teal
        ];

        for hex in samples {
            let p = resolve_tint(hex.into());
            assert_eq!(p.id, hex.to_ascii_uppercase());
            assert!(p.is_custom);
            assert_eq!(p.seed, hex.to_ascii_uppercase());

            let rs = p.reader_style.as_deref().expect("custom tint must emit reader_style");
            assert!(rs.contains("--yy-tc-accent-l:"), "{hex}: {rs}");
            assert!(rs.contains("--yy-tc-mk-line-d:"), "{hex}: {rs}");

            // Light readability: on_black vs white card and vs soft wash, fill vs white knob
            assert!(contrast(&p.light.on_black, "#FFFFFF") >= 5.0, "{hex} light.on_black={}", p.light.on_black);
            assert!(contrast(&p.light.on_black, &p.light.black) >= 4.2, "{hex} on_black/black");
            assert!(contrast(&p.light.fill, "#FFFFFF") >= 3.8, "{hex} light.fill={}", p.light.fill);

            // Dark readability: accent & on_black on dark card, fill vs both dark card and white knob
            assert!(contrast(&p.dark.accent, "#1B1C1E") >= 6.5, "{hex} dark.accent={}", p.dark.accent);
            assert!(contrast(&p.dark.on_black, "#1B1C1E") >= 8.5, "{hex} dark.on_black={}", p.dark.on_black);
            assert!(contrast(&p.dark.fill, "#1B1C1E") >= 3.8, "{hex} dark.fill vs bg");
            assert!(contrast(&p.dark.fill, "#FFFFFF") >= 3.5, "{hex} dark.fill vs white");
        }

        // Readable chosen hex stays faithful in light mode
        let royal = resolve_tint("#2563eb".into());
        assert_eq!(royal.light.accent, "#2563EB");
        assert_eq!(royal.light.fill, "#2563EB");
    }
}
