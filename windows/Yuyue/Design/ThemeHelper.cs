using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;
using WinRT.Interop;
using Yuyue.Core;

namespace Yuyue.Design;

/// <summary>
/// Theme, Fluent 2 Warm Mica backdrop, brush, shadow &amp; paper-matched titlebar helpers
/// backed by <see cref="YYColors"/>, <see cref="YYTints"/>, and <see cref="YYPapers"/>.
/// </summary>
public static class ThemeHelper
{
    public static readonly IReadOnlyList<YYTint> AllTints = [.. YYTints.All];

    public readonly record struct YYButtonPalette(
        Color Ink,
        Color InkSoft,
        Color Stroke,
        Color StrokeHi,
        Color StrokeSoft,
        Color StrokeFaint,
        Color WashSoft,
        Color WashHover,
        Color WashPress,
        Color DryFill,
        Color Stone,
        Color StoneHover,
        Color NeutralStroke,
        Color NeutralStrokeSoft,
        Color DangerInk,
        Color DangerStroke,
        double MainBorderWidth);

    private static Color WithAlpha(Color c, double a) =>
        Color.FromArgb((byte)Math.Clamp((int)Math.Round(a * 255), 0, 255), c.R, c.G, c.B);

    /// <summary>
    /// High-contrast foreground color (white, or deep ink if a custom fill is unusually bright)
    /// for solid Windows 11 Fluent 2 accent buttons.
    /// </summary>
    public static Color OnAccentFill(Color fill)
    {
        static double Lin(byte ch)
        {
            double s = ch / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        double lum = 0.2126 * Lin(fill.R) + 0.7152 * Lin(fill.G) + 0.0722 * Lin(fill.B);
        return lum > 0.45 ? Color.FromArgb(255, 28, 27, 26) : Colors.White;
    }

    /// <summary>
    /// Exact matte palette tokens for the 「细笔清框」 button system across all 4 tints
    /// (暖纸 / 草木 / 烟雨 / 海棠).
    /// </summary>
    public static YYButtonPalette ButtonPalette(string? tintId, bool dark)
    {
        string id = (tintId ?? "").ToLowerInvariant();
        Color dryFill = dark ? WithAlpha(Colors.White, 0.02) : WithAlpha(Colors.White, 0.68);
        Color stone = dark ? WithAlpha(Colors.White, 0.06) : Color.FromArgb(255, 240, 236, 228);
        Color stoneHover = dark ? WithAlpha(Colors.White, 0.095) : Color.FromArgb(255, 232, 226, 215);
        var warmBase = Color.FromArgb(255, 80, 68, 54);
        Color neutralStroke = dark ? WithAlpha(Colors.White, 0.14) : WithAlpha(warmBase, 0.17);
        Color neutralStrokeSoft = dark ? WithAlpha(Colors.White, 0.10) : WithAlpha(warmBase, 0.13);
        Color dangerInk = dark ? Color.FromArgb(255, 228, 141, 126) : Color.FromArgb(255, 180, 75, 64);
        Color dangerStroke = WithAlpha(dangerInk, dark ? 0.38 : 0.35);
        double mainBw = 1.0;

        if (dark)
        {
            (Color b, Color soft) = id switch
            {
                "sage" => (Color.FromArgb(255, 164, 207, 175), Color.FromArgb(255, 137, 178, 148)),
                "mist" => (Color.FromArgb(255, 168, 198, 220), Color.FromArgb(255, 142, 170, 192)),
                "blush" => (Color.FromArgb(255, 226, 180, 187), Color.FromArgb(255, 198, 153, 160)),
                "camel" => (Color.FromArgb(255, 219, 183, 144), Color.FromArgb(255, 190, 160, 126)),
                _ when IsCustomTint(id) => ResolveCustomDarkButton(id),
                _ => (Color.FromArgb(255, 219, 183, 144), Color.FromArgb(255, 190, 160, 126)),
            };
            return new YYButtonPalette(
                b, soft,
                WithAlpha(b, 0.44),
                WithAlpha(b, 0.78),
                WithAlpha(b, 0.28),
                WithAlpha(b, 0.22),
                WithAlpha(b, 0.11),
                WithAlpha(b, 0.115),
                WithAlpha(b, 0.18),
                dryFill, stone, stoneHover,
                neutralStroke, neutralStrokeSoft,
                dangerInk, dangerStroke,
                mainBw);
        }

        (Color ink, Color inkSoft, Color stroke, Color strokeHi, Color washBase, double ws, double wh, double wp) = id switch
        {
            "sage" => (Color.FromArgb(255, 68, 106, 77), Color.FromArgb(255, 93, 128, 101), Color.FromArgb(255, 143, 176, 151), Color.FromArgb(255, 79, 118, 87), Color.FromArgb(255, 79, 118, 87), 0.08, 0.09, 0.15),
            "mist" => (Color.FromArgb(255, 68, 98, 124), Color.FromArgb(255, 95, 122, 146), Color.FromArgb(255, 143, 169, 191), Color.FromArgb(255, 79, 109, 136), Color.FromArgb(255, 79, 109, 136), 0.08, 0.09, 0.15),
            "blush" => (Color.FromArgb(255, 140, 78, 89), Color.FromArgb(255, 155, 101, 111), Color.FromArgb(255, 190, 137, 146), Color.FromArgb(255, 149, 86, 97), Color.FromArgb(255, 165, 101, 111), 0.078, 0.085, 0.145),
            "camel" => (Color.FromArgb(255, 123, 89, 55), Color.FromArgb(255, 142, 111, 78), Color.FromArgb(255, 191, 160, 126), Color.FromArgb(255, 138, 101, 63), Color.FromArgb(255, 138, 101, 63), 0.08, 0.09, 0.15),
            _ when IsCustomTint(id) => ResolveCustomLightButton(id),
            _ => (Color.FromArgb(255, 123, 89, 55), Color.FromArgb(255, 142, 111, 78), Color.FromArgb(255, 191, 160, 126), Color.FromArgb(255, 138, 101, 63), Color.FromArgb(255, 138, 101, 63), 0.08, 0.09, 0.15),
        };
        return new YYButtonPalette(
            ink, inkSoft, stroke, strokeHi, WithAlpha(strokeHi, 0.36), WithAlpha(strokeHi, 0.22),
            WithAlpha(washBase, ws), WithAlpha(washBase, wh), WithAlpha(washBase, wp),
            dryFill, stone, stoneHover,
            neutralStroke, neutralStrokeSoft,
            dangerInk, dangerStroke,
            mainBw);
    }

    private static readonly object s_customTintLock = new();
    private static readonly Dictionary<string, (YYTint Tint, TintPalette Palette)> s_customTintCache = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsCustomTint(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        string s = id.Trim();
        if (s.Length != 7 || s[0] != '#') return false;
        for (int i = 1; i < 7; i++)
        {
            char c = s[i];
            bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!hex) return false;
        }
        return true;
    }

    public static Color ParseTintHex(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        string s = hex.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length != 6) return fallback;
        if (byte.TryParse(s[..2], System.Globalization.NumberStyles.HexNumber, null, out byte r)
            && byte.TryParse(s.Substring(2, 2), System.Globalization.NumberStyles.HexNumber, null, out byte g)
            && byte.TryParse(s.Substring(4, 2), System.Globalization.NumberStyles.HexNumber, null, out byte b))
        {
            return Color.FromArgb(255, r, g, b);
        }
        return fallback;
    }

    private static (YYTint Tint, TintPalette Palette) GetOrResolveTintEntry(string spec)
    {
        string trimmed = spec.Trim();
        string key = trimmed.ToUpperInvariant();
        lock (s_customTintLock)
        {
            if (s_customTintCache.TryGetValue(key, out var hit))
                return hit;
        }

        var pal = YuyueCoreMethods.ResolveTint(trimmed);
        YYTint tint;
        if (!pal.IsCustom)
        {
            tint = YYTints.All.FirstOrDefault(t => string.Equals(t.Id, pal.Id, StringComparison.OrdinalIgnoreCase)) ?? YYTints.Default;
        }
        else
        {
            var light = new YYTintColors(
                Black: ParseTintHex(pal.Light.Black, YYTints.Default.Light.Black),
                OnBlack: ParseTintHex(pal.Light.OnBlack, YYTints.Default.Light.OnBlack),
                Accent: ParseTintHex(pal.Light.Accent, YYTints.Default.Light.Accent),
                AccentSoft: ParseTintHex(pal.Light.AccentSoft, YYTints.Default.Light.AccentSoft),
                Edge: ParseTintHex(pal.Light.Edge, YYTints.Default.Light.Edge),
                Fill: ParseTintHex(pal.Light.Fill, YYTints.Default.Light.Fill),
                Soft: ParseTintHex(pal.Light.Soft, YYTints.Default.Light.Soft),
                OnSoft: ParseTintHex(pal.Light.OnSoft, YYTints.Default.Light.OnSoft));
            var dark = new YYTintColors(
                Black: ParseTintHex(pal.Dark.Black, YYTints.Default.Dark.Black),
                OnBlack: ParseTintHex(pal.Dark.OnBlack, YYTints.Default.Dark.OnBlack),
                Accent: ParseTintHex(pal.Dark.Accent, YYTints.Default.Dark.Accent),
                AccentSoft: ParseTintHex(pal.Dark.AccentSoft, YYTints.Default.Dark.AccentSoft),
                Edge: ParseTintHex(pal.Dark.Edge, YYTints.Default.Dark.Edge),
                Fill: ParseTintHex(pal.Dark.Fill, YYTints.Default.Dark.Fill),
                Soft: ParseTintHex(pal.Dark.Soft, YYTints.Default.Dark.Soft),
                OnSoft: ParseTintHex(pal.Dark.OnSoft, YYTints.Default.Dark.OnSoft));
            Color playLight = ParseTintHex(pal.PlayLight, light.Accent);
            Color playDark = ParseTintHex(pal.PlayDark, dark.Fill);
            tint = new YYTint(
                Id: pal.Id,
                Name: "自选",
                Light: light,
                Dark: dark,
                PaperAccentLight: ParseTintHex(pal.PaperAccentLight, light.Accent),
                PaperAccentDark: ParseTintHex(pal.PaperAccentDark, dark.Fill),
                PlayPlain: playLight,
                PlayKami: playLight,
                PlayDark: playDark,
                PlayKaminight: playDark,
                PlaySage: playLight);
        }

        var entry = (tint, pal);
        lock (s_customTintLock)
        {
            if (s_customTintCache.Count > 64) s_customTintCache.Clear();
            s_customTintCache[key] = entry;
        }
        return entry;
    }

    private static (Color B, Color Soft) ResolveCustomDarkButton(string id)
    {
        var p = GetOrResolveTintEntry(id).Palette.Dark;
        return (
            ParseTintHex(p.ButtonInk, Color.FromArgb(255, 219, 183, 144)),
            ParseTintHex(p.ButtonInkSoft, Color.FromArgb(255, 190, 160, 126)));
    }

    private static (Color Ink, Color InkSoft, Color Stroke, Color StrokeHi, Color WashBase, double Ws, double Wh, double Wp) ResolveCustomLightButton(string id)
    {
        var p = GetOrResolveTintEntry(id).Palette.Light;
        return (
            ParseTintHex(p.ButtonInk, Color.FromArgb(255, 123, 89, 55)),
            ParseTintHex(p.ButtonInkSoft, Color.FromArgb(255, 142, 111, 78)),
            ParseTintHex(p.ButtonStroke, Color.FromArgb(255, 191, 160, 126)),
            ParseTintHex(p.ButtonStrokeHi, Color.FromArgb(255, 138, 101, 63)),
            ParseTintHex(p.ButtonWashBase, Color.FromArgb(255, 138, 101, 63)),
            0.08, 0.09, 0.15);
    }

    public static TintPalette ResolveTintPalette(string? id) =>
        GetOrResolveTintEntry(id ?? "").Palette;

    public static (string TintAttr, string? TintStyle) TintReaderArgs(string? id)
    {
        string trimmed = (id ?? "").Trim();
        var preset = YYTints.All.FirstOrDefault(t => string.Equals(t.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        if (preset is not null) return (preset.Id, null);
        if (!IsCustomTint(trimmed)) return (YYTints.Default.Id, null);
        var pal = GetOrResolveTintEntry(trimmed).Palette;
        return pal.IsCustom ? ("custom", pal.ReaderStyle) : (pal.Id, null);
    }

    public static string FormatTintName(string? id)
    {
        string trimmed = (id ?? "").Trim();
        var preset = YYTints.All.FirstOrDefault(t => string.Equals(t.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        if (preset is not null) return L10n.T(preset.Name);
        if (IsCustomTint(trimmed)) return $"{L10n.T("自选")} {trimmed.ToUpperInvariant()}";
        return L10n.T(YYTints.Default.Name);
    }

    public static YYTint ResolveTint(string? id)
    {
        // 旧版「系统蓝」(winblue) 已移除，存过它的设置在这里和其他未知值一样回到默认主题色。
        string trimmed = (id ?? "").Trim();
        var preset = YYTints.All.FirstOrDefault(t => string.Equals(t.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        if (preset is not null) return preset;
        if (IsCustomTint(trimmed)) return GetOrResolveTintEntry(trimmed).Tint;
        return YYTints.Default;
    }

    public static void ConfigureWindowBackdrop(Window window, bool useWarmMica)
    {
        try
        {
            if (useWarmMica && MicaController.IsSupported())
            {
                if (window.SystemBackdrop is not MicaBackdrop mb || mb.Kind != MicaKind.BaseAlt)
                    window.SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
            }
            else
            {
                if (window.SystemBackdrop is not null)
                    window.SystemBackdrop = null;
            }
        }
        catch
        {
            // Fallback cleanly on Windows 10 builds without Mica
        }
    }

    private static readonly object s_uiSettingsLock = new();
    private static Windows.UI.ViewManagement.UISettings? s_uiSettings;
    private static bool? s_cachedSystemDark;

    [ThreadStatic]
    private static Dictionary<uint, SolidColorBrush>? s_brushCache;

    public static bool IsSystemDark()
    {
        if (s_cachedSystemDark is bool cached) return cached;
        try
        {
            lock (s_uiSettingsLock)
            {
                if (s_cachedSystemDark is bool lockedCached) return lockedCached;
                if (s_uiSettings is null)
                {
                    var settings = new Windows.UI.ViewManagement.UISettings();
                    settings.ColorValuesChanged += (_, _) => s_cachedSystemDark = null;
                    s_uiSettings = settings;
                }
                var bg = s_uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
                bool dark = (bg.R + bg.G + bg.B) < 384;
                s_cachedSystemDark = dark;
                return dark;
            }
        }
        catch
        {
            return Application.Current.RequestedTheme == ApplicationTheme.Dark;
        }
    }

    public static bool IsDark(ElementTheme theme) => theme switch
    {
        ElementTheme.Dark => true,
        ElementTheme.Light => false,
        _ => IsSystemDark(),
    };

    public static YYPalette Palette(bool dark) => dark ? YYColors.Dark : YYColors.Light;

    public static YYTintColors TintColors(YYTint tint, bool dark) => dark ? tint.Dark : tint.Light;

    public static SolidColorBrush Brush(Color color)
    {
        uint key = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        var cache = s_brushCache;
        if (cache is not null && cache.TryGetValue(key, out var existing))
            return existing;

        var brush = new SolidColorBrush(color);
        cache ??= s_brushCache = new Dictionary<uint, SolidColorBrush>(64);
        if (cache.Count < 512)
            cache[key] = brush;
        return brush;
    }

    /// <summary>
    /// Writes WinUI 3 control theme resources (<c>Slider</c>, <c>ToggleSwitch</c>, <c>TextBox</c>, accent fills)
    /// directly onto a <see cref="ResourceDictionary"/> (app root or window <c>RootGrid.Resources</c>) so they
    /// cleanly override <c>XamlControlsResources</c> in both Light and Dark themes without shadowing one another.
    /// </summary>
    public static void ApplyControlThemeResources(ResourceDictionary target, bool dark, YYTint tint)
    {
        var tc = TintColors(tint, dark);
        static Color Shift(Color c, int delta) => Color.FromArgb(
            c.A,
            (byte)Math.Clamp(c.R + delta, 0, 255),
            (byte)Math.Clamp(c.G + delta, 0, 255),
            (byte)Math.Clamp(c.B + delta, 0, 255));

        Color accent = tc.Fill;
        Color accentHover = Shift(accent, dark ? 14 : -12);
        Color accentPress = Shift(accent, dark ? -10 : -24);

        void SetBrush(string key, Color color)
        {
            if (target.TryGetValue(key, out var existing) && existing is SolidColorBrush sb)
            {
                try
                {
                    sb.Color = color;
                    return;
                }
                catch
                {
                    // System/ThemeDictionaries brushes can be frozen/immutable; replace with a mutable brush in target.
                }
            }
            target[key] = new SolidColorBrush(color);
        }

        void SetColor(string key, Color color) => target[key] = color;

        // Accent (override Light1/2/3 & Dark1/2/3 too so WinUI 3 system templates never fall back to Windows blue)
        SetColor("SystemAccentColor", accent);
        SetColor("SystemAccentColorLight1", Shift(accent, 12));
        SetColor("SystemAccentColorLight2", Shift(accent, 22));
        SetColor("SystemAccentColorLight3", Shift(accent, 34));
        SetColor("SystemAccentColorDark1", Shift(accent, -12));
        SetColor("SystemAccentColorDark2", Shift(accent, -24));
        SetColor("SystemAccentColorDark3", Shift(accent, -36));
        SetBrush("AccentFillColorDefaultBrush", accent);
        SetBrush("AccentFillColorSecondaryBrush", accentHover);
        SetBrush("AccentFillColorTertiaryBrush", accentPress);
        SetBrush("TextOnAccentFillColorPrimaryBrush", Colors.White);
        SetBrush("TextOnAccentFillColorSecondaryBrush", Color.FromArgb(230, 255, 255, 255));

        // Slider (Native Windows 11 Fluent 2: crisp warm accent center dot inside white/surface ring)
        SetBrush("SliderTrackFill", dark ? Color.FromArgb(255, 52, 50, 47) : Color.FromArgb(255, 224, 220, 213));
        SetBrush("SliderTrackFillPointerOver", dark ? Color.FromArgb(255, 62, 60, 56) : Color.FromArgb(255, 214, 209, 201));
        SetBrush("SliderTrackFillPressed", dark ? Color.FromArgb(255, 72, 69, 65) : Color.FromArgb(255, 204, 198, 190));
        SetBrush("SliderTrackValueFill", accent);
        SetBrush("SliderTrackValueFillPointerOver", accentHover);
        SetBrush("SliderTrackValueFillPressed", accentPress);
        SetBrush("SliderThumbBackground", accent);
        SetBrush("SliderThumbBackgroundPointerOver", accentHover);
        SetBrush("SliderThumbBackgroundPressed", accentPress);
        SetBrush("SliderOuterThumbBackground", dark ? Color.FromArgb(255, 58, 55, 52) : Colors.White);
        SetBrush("SliderThumbBorderBrush", dark ? Color.FromArgb(255, 84, 80, 75) : Color.FromArgb(255, 202, 196, 188));

        // TextBox clean 1px warm border
        SetBrush("TextControlBorderBrush", dark ? Color.FromArgb(255, 56, 53, 50) : Color.FromArgb(255, 220, 215, 207));
        SetBrush("TextControlBorderBrushPointerOver", dark ? Color.FromArgb(255, 74, 70, 66) : Color.FromArgb(255, 201, 195, 186));
        SetBrush("TextControlBorderBrushFocused", accent);
        target["TextControlBorderThemeThickness"] = new Thickness(1);
        target["TextControlBorderThemeThicknessFocused"] = new Thickness(1, 1, 1, 2);

        // ToggleSwitch (Fluent 2 warm pill with subtle off-stroke + warm accent on-fill)
        Color transparent = Colors.Transparent;
        Color offStroke = dark ? Color.FromArgb(88, 255, 255, 255) : Color.FromArgb(132, 114, 109, 103);
        SetBrush("ToggleSwitchFillOn", accent);
        SetBrush("ToggleSwitchFillOnPointerOver", accentHover);
        SetBrush("ToggleSwitchFillOnPressed", accentPress);
        SetBrush("ToggleSwitchFillOnDisabled", dark ? Color.FromArgb(255, 44, 45, 48) : Color.FromArgb(255, 227, 224, 218));
        SetBrush("ToggleSwitchStrokeOn", transparent);
        SetBrush("ToggleSwitchStrokeOnPointerOver", transparent);
        SetBrush("ToggleSwitchStrokeOnPressed", transparent);
        SetBrush("ToggleSwitchStrokeOnDisabled", transparent);
        SetBrush("ToggleSwitchKnobFillOn", Colors.White);
        SetBrush("ToggleSwitchKnobFillOnPointerOver", Colors.White);
        SetBrush("ToggleSwitchKnobFillOnPressed", Colors.White);
        SetBrush("ToggleSwitchKnobFillOnDisabled", dark ? Color.FromArgb(255, 126, 124, 121) : Colors.White);

        SetBrush("ToggleSwitchFillOff", dark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(14, 42, 43, 46));
        SetBrush("ToggleSwitchFillOffPointerOver", dark ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(24, 42, 43, 46));
        SetBrush("ToggleSwitchFillOffPressed", dark ? Color.FromArgb(48, 255, 255, 255) : Color.FromArgb(34, 42, 43, 46));
        SetBrush("ToggleSwitchFillOffDisabled", dark ? Color.FromArgb(255, 44, 45, 48) : Color.FromArgb(255, 228, 226, 220));
        SetBrush("ToggleSwitchStrokeOff", offStroke);
        SetBrush("ToggleSwitchStrokeOffPointerOver", offStroke);
        SetBrush("ToggleSwitchStrokeOffPressed", offStroke);
        SetBrush("ToggleSwitchStrokeOffDisabled", dark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(50, 42, 43, 46));
        SetBrush("ToggleSwitchKnobFillOff", dark ? Color.FromArgb(220, 237, 237, 238) : Color.FromArgb(200, 90, 86, 82));
        SetBrush("ToggleSwitchKnobFillOffPointerOver", dark ? Colors.White : Color.FromArgb(230, 56, 54, 52));
        SetBrush("ToggleSwitchKnobFillOffPressed", dark ? Colors.White : Color.FromArgb(255, 42, 43, 46));
        SetBrush("ToggleSwitchKnobFillOffDisabled", dark ? Color.FromArgb(255, 126, 124, 121) : Color.FromArgb(120, 110, 107, 104));

        // CheckBox & RadioButton warm accent alignment
        SetBrush("CheckBoxCheckBackgroundFillChecked", accent);
        SetBrush("CheckBoxCheckBackgroundFillCheckedPointerOver", accentHover);
        SetBrush("CheckBoxCheckBackgroundFillCheckedPressed", accentPress);
        SetBrush("CheckBoxCheckBackgroundStrokeChecked", accent);
        SetBrush("CheckBoxCheckBackgroundStrokeCheckedPointerOver", accentHover);
        SetBrush("CheckBoxCheckBackgroundStrokeCheckedPressed", accentPress);
        SetBrush("CheckBoxCheckBackgroundFillIndeterminate", accent);
        SetBrush("CheckBoxCheckBackgroundFillIndeterminatePointerOver", accentHover);
        SetBrush("CheckBoxCheckBackgroundFillIndeterminatePressed", accentPress);
        SetBrush("CheckBoxCheckBackgroundStrokeIndeterminate", accent);
        SetBrush("CheckBoxCheckBackgroundStrokeIndeterminatePointerOver", accentHover);
        SetBrush("CheckBoxCheckBackgroundStrokeIndeterminatePressed", accentPress);
        SetBrush("CheckBoxCheckGlyphForegroundChecked", Colors.White);
        SetBrush("CheckBoxCheckGlyphForegroundCheckedPointerOver", Colors.White);
        SetBrush("CheckBoxCheckGlyphForegroundCheckedPressed", Colors.White);
        SetBrush("CheckBoxCheckGlyphForegroundIndeterminate", Colors.White);
        SetBrush("CheckBoxCheckBackgroundFillUncheckedPointerOver", dark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(14, 42, 43, 46));
        SetBrush("CheckBoxCheckBackgroundFillUncheckedPressed", dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(24, 42, 43, 46));

        // Button warm paper fallback states (defense-in-depth alongside custom App.xaml ControlTemplates)
        SetBrush("ButtonBackground", dark ? Color.FromArgb(255, 36, 34, 32) : Colors.White);
        SetBrush("ButtonBackgroundPointerOver", dark ? Color.FromArgb(255, 47, 44, 41) : Color.FromArgb(255, 245, 242, 236));
        SetBrush("ButtonBackgroundPressed", dark ? Color.FromArgb(255, 32, 30, 28) : Color.FromArgb(255, 236, 232, 224));
        SetBrush("ButtonBackgroundDisabled", dark ? Color.FromArgb(128, 36, 34, 32) : Color.FromArgb(128, 255, 255, 255));
        SetBrush("ButtonBorderBrush", dark ? Color.FromArgb(255, 52, 49, 46) : Color.FromArgb(255, 228, 223, 216));
        SetBrush("ButtonBorderBrushPointerOver", dark ? Color.FromArgb(255, 75, 71, 66) : Color.FromArgb(255, 207, 200, 189));
        SetBrush("ButtonBorderBrushPressed", dark ? Color.FromArgb(255, 64, 61, 57) : Color.FromArgb(255, 196, 189, 178));
        SetBrush("ButtonForeground", dark ? Color.FromArgb(255, 240, 237, 232) : Color.FromArgb(255, 35, 36, 39));
        SetBrush("ButtonForegroundPointerOver", dark ? Color.FromArgb(255, 240, 237, 232) : Color.FromArgb(255, 35, 36, 39));
        SetBrush("ButtonForegroundPressed", dark ? Color.FromArgb(255, 166, 160, 153) : Color.FromArgb(255, 99, 95, 91));

        // TextBox & PasswordBox warm background hover/focus
        SetBrush("TextControlBackground", dark ? Color.FromArgb(255, 36, 34, 32) : Colors.White);
        SetBrush("TextControlBackgroundPointerOver", dark ? Color.FromArgb(255, 43, 40, 37) : Color.FromArgb(255, 250, 248, 245));
        SetBrush("TextControlBackgroundFocused", dark ? Color.FromArgb(255, 32, 30, 28) : Colors.White);
        SetBrush("TextControlBackgroundDisabled", dark ? Color.FromArgb(128, 36, 34, 32) : Color.FromArgb(128, 242, 239, 234));

        // ComboBox warm paper surface, hover, and dropdown accent indicator
        SetBrush("ComboBoxBackground", dark ? Color.FromArgb(255, 36, 34, 32) : Colors.White);
        SetBrush("ComboBoxBackgroundPointerOver", dark ? Color.FromArgb(255, 47, 44, 41) : Color.FromArgb(255, 245, 242, 236));
        SetBrush("ComboBoxBackgroundPressed", dark ? Color.FromArgb(255, 32, 30, 28) : Color.FromArgb(255, 236, 232, 224));
        SetBrush("ComboBoxBackgroundDisabled", dark ? Color.FromArgb(128, 36, 34, 32) : Color.FromArgb(128, 255, 255, 255));
        SetBrush("ComboBoxBorderBrush", dark ? Color.FromArgb(255, 57, 54, 50) : Color.FromArgb(255, 220, 215, 207));
        SetBrush("ComboBoxBorderBrushPointerOver", dark ? Color.FromArgb(255, 78, 74, 69) : Color.FromArgb(255, 201, 195, 186));
        SetBrush("ComboBoxBorderBrushPressed", dark ? Color.FromArgb(255, 69, 65, 60) : Color.FromArgb(255, 192, 185, 175));
        SetBrush("ComboBoxDropDownBackground", dark ? Color.FromArgb(255, 37, 35, 33) : Color.FromArgb(255, 252, 251, 249));
        SetBrush("ComboBoxDropDownBorderBrush", dark ? Color.FromArgb(255, 59, 56, 52) : Color.FromArgb(255, 221, 216, 208));
        SetBrush("ComboBoxItemBackgroundPointerOver", dark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(13, 42, 43, 46));
        SetBrush("ComboBoxItemBackgroundPressed", dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(22, 42, 43, 46));
        SetBrush("ComboBoxItemBackgroundSelected", dark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(17, 42, 43, 46));
        SetBrush("ComboBoxItemBackgroundSelectedPointerOver", dark ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(24, 42, 43, 46));
        SetBrush("ComboBoxItemBackgroundSelectedPressed", dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(32, 42, 43, 46));
        SetBrush("ComboBoxItemPillFillBrush", accent);

        // MenuFlyout & ToolTip warm hover states
        SetBrush("MenuFlyoutPresenterBackground", dark ? Color.FromArgb(255, 38, 36, 34) : Color.FromArgb(255, 252, 251, 249));
        SetBrush("MenuFlyoutPresenterBorderBrush", dark ? Color.FromArgb(255, 59, 56, 52) : Color.FromArgb(255, 224, 219, 211));
        SetBrush("MenuFlyoutItemBackgroundPointerOver", dark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(14, 42, 43, 46));
        SetBrush("MenuFlyoutItemBackgroundPressed", dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(24, 42, 43, 46));
        SetBrush("MenuFlyoutSubItemBackgroundPointerOver", dark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(14, 42, 43, 46));
        SetBrush("MenuFlyoutSubItemBackgroundPressed", dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(24, 42, 43, 46));
        SetBrush("ToggleMenuFlyoutItemBackgroundPointerOver", dark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(14, 42, 43, 46));
        SetBrush("ToggleMenuFlyoutItemBackgroundPressed", dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(24, 42, 43, 46));
        SetBrush("MenuFlyoutItemForeground", dark ? Color.FromArgb(255, 240, 237, 232) : Color.FromArgb(255, 35, 36, 39));
        SetBrush("MenuFlyoutItemForegroundPointerOver", dark ? Color.FromArgb(255, 240, 237, 232) : Color.FromArgb(255, 35, 36, 39));
        SetBrush("ToolTipBackground", dark ? Color.FromArgb(255, 40, 38, 35) : Color.FromArgb(255, 252, 251, 249));
        SetBrush("ToolTipBorderBrush", dark ? Color.FromArgb(255, 61, 58, 54) : Color.FromArgb(255, 221, 216, 208));
        SetBrush("ToolTipForeground", dark ? Color.FromArgb(255, 240, 237, 232) : Color.FromArgb(255, 35, 36, 39));

        // HyperlinkButton warm accent hover
        SetBrush("HyperlinkButtonForeground", accent);
        SetBrush("HyperlinkButtonForegroundPointerOver", accentHover);
        SetBrush("HyperlinkButtonForegroundPressed", accentPress);
        SetBrush("HyperlinkButtonBackgroundPointerOver", dark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(12, 42, 43, 46));
    }

    /// <summary>
    /// Elevates an element above a receiver using WinUI 3's native <see cref="ThemeShadow"/>.
    /// </summary>
    public static void ApplyElevation(UIElement target, UIElement receiver, float z = 16f)
    {
        try
        {
            var shadow = new ThemeShadow();
            shadow.Receivers.Add(receiver);
            target.Shadow = shadow;
            target.Translation = new Vector3(0, 0, z);
        }
        catch
        {
            // Best effort on older builds
        }
    }

    public const string DefaultAppIconId = "fish";

    public static readonly (string Id, string Title)[] AppIcons =
    [
        (DefaultAppIconId, "蓝鱼"),
        ("default", "宣纸"),
        ("night", "暗夜"),
        ("camel", "暖纸"),
        ("sage", "草木"),
        ("mist", "烟雨"),
        ("blush", "海棠"),
    ];

    public static string NormalizeAppIconId(string? id) =>
        AppIcons.Any(x => x.Id == id) ? id! : DefaultAppIconId;

    public static string GetAppIconTitle(string? id)
    {
        string norm = NormalizeAppIconId(id);
        return AppIcons.First(x => x.Id == norm).Title;
    }

    public static string ResolveAppIconAssetPath(string? iconId, bool dark, bool ico)
    {
        string norm = NormalizeAppIconId(iconId);
        string variant = dark ? "dark" : "light";
        string ext = ico ? "ico" : "png";
        string candidate = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcons", $"{norm}-{variant}.{ext}");
        if (File.Exists(candidate)) return candidate;
        return Path.Combine(AppContext.BaseDirectory, "Assets", ico ? "AppIcon.ico" : "AppIcon.png");
    }

    [ThreadStatic]
    private static Dictionary<(string Path, int DecodeW, int DecodeH), BitmapImage>? s_assetBitmapCache;

    private static readonly ConditionalWeakTable<Window, AppliedWindowIconState> s_appliedWindowIcons = new();

    private sealed class AppliedWindowIconState
    {
        public string? Path;
    }

    internal static bool ShouldApplyWindowIcon(string? appliedPath, string? nextPath) =>
        !string.IsNullOrWhiteSpace(nextPath)
        && !string.Equals(appliedPath, nextPath, StringComparison.OrdinalIgnoreCase);

    public static bool ApplyWindowIcon(Window window, string? iconId, bool dark)
    {
        var appWindow = window.AppWindow;
        if (appWindow is null) return false;
        try
        {
            string iconPath = ResolveAppIconAssetPath(iconId, dark, ico: true);
            if (!File.Exists(iconPath)) return false;
            var state = s_appliedWindowIcons.GetOrCreateValue(window);
            if (!ShouldApplyWindowIcon(state.Path, iconPath)) return false;
            appWindow.SetIcon(iconPath);
            state.Path = iconPath;
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static BitmapImage? GetCachedAssetBitmap(string path, int decodeWidth = 0, int decodeHeight = 0)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            string fullPath = Path.GetFullPath(path);
            var key = (fullPath, decodeWidth, decodeHeight);
            s_assetBitmapCache ??= new Dictionary<(string Path, int DecodeW, int DecodeH), BitmapImage>();
            if (s_assetBitmapCache.TryGetValue(key, out var cached))
                return cached;

            var bmp = new BitmapImage();
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            if (decodeHeight > 0) bmp.DecodePixelHeight = decodeHeight;
            var cacheRef = s_assetBitmapCache;
            bmp.ImageFailed += (_, _) => cacheRef.Remove(key);
            bmp.UriSource = new Uri(fullPath);
            s_assetBitmapCache[key] = bmp;
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public static Image? CreateAppIconPreviewImage(string? iconId, bool dark, double size = 36)
    {
        string path = ResolveAppIconAssetPath(iconId, dark, ico: false);
        int decodePx = (int)Math.Ceiling(size * 2);
        var bmp = GetCachedAssetBitmap(path, decodePx, decodePx);
        if (bmp is null) return null;
        return new Image
        {
            Source = bmp,
            Width = size,
            Height = size,
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public static string? ResolveBrandLogoAssetPath(string? brandId, bool dark)
    {
        if (string.IsNullOrWhiteSpace(brandId)) return null;
        string id = brandId.Trim().ToLowerInvariant();
        string brandsDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Brands");
        if (dark)
        {
            string darkCand = Path.Combine(brandsDir, $"{id}-dark.png");
            if (File.Exists(darkCand)) return darkCand;
        }
        string lightCand = Path.Combine(brandsDir, $"{id}.png");
        return File.Exists(lightCand) ? lightCand : null;
    }

    public static Image? CreateBrandLogoImage(string? brandId, bool dark, double size = 18)
    {
        string? path = ResolveBrandLogoAssetPath(brandId, dark);
        if (string.IsNullOrEmpty(path)) return null;
        int decodePx = (int)Math.Ceiling(size * 2);
        var bmp = GetCachedAssetBitmap(path, decodePx, decodePx);
        if (bmp is null) return null;
        return new Image
        {
            Source = bmp,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// <summary>
    /// Uniform rounded-square brand tile for note export targets (Obsidian, flomo, Notion, 新枝),
    /// matching macOS <c>ExportTile</c> (<c>MacNoteExportSettings.swift</c>) so full-bleed app icons
    /// (flomo / 新枝) and transparent symbol marks (Obsidian / Notion) share one cohesive framed silhouette
    /// in both Light and Dark themes.
    /// </summary>
    public static UIElement? CreateExportBrandTile(string brandId, bool dark, double size = 28)
    {
        if (string.IsNullOrWhiteSpace(brandId)) return null;
        string id = brandId.Trim().ToLowerInvariant();
        bool fullBleed = id is "flomo" or "xinzhi";
        double radius = Math.Round(size * 0.25);
        Color borderColor = dark
            ? Color.FromArgb(46, 255, 255, 255)
            : Color.FromArgb(30, 0, 0, 0);

        if (fullBleed)
        {
            string? path = ResolveBrandLogoAssetPath(id, dark: false);
            if (string.IsNullOrEmpty(path)) return null;
            int decodePx = (int)Math.Ceiling(size * 3);
            var bmp = GetCachedAssetBitmap(path, decodePx, decodePx);
            if (bmp is null) return null;
            return new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(radius),
                BorderThickness = new Thickness(1),
                BorderBrush = Brush(borderColor),
                Background = new ImageBrush
                {
                    ImageSource = bmp,
                    Stretch = Stretch.UniformToFill,
                },
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        var inner = CreateBrandLogoImage(id, dark: false, size: Math.Round(size * 0.62));
        if (inner is null) return null;
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(radius),
            BorderThickness = new Thickness(1),
            BorderBrush = Brush(borderColor),
            Background = Brush(Colors.White),
            Child = inner,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public static void ConfigureTitleBar(Window window, bool dark, Color? buttonHoverBg = null)
    {
        // IMPORTANT: Use ONLY Window.ExtendsContentIntoTitleBar + Window.SetTitleBar(dragElement).
        // Never also set AppWindow.TitleBar.ExtendsContentIntoTitleBar = true, because in Windows App SDK
        // that overrides Window.SetTitleBar's Passthrough regions and swallows physical mouse clicks on
        // top-bar buttons/inputs as HTCAPTION window drags (microsoft/microsoft-ui-xaml#8456).
        if (!window.ExtendsContentIntoTitleBar)
            window.ExtendsContentIntoTitleBar = true;

        var appWindow = window.AppWindow;
        if (appWindow is null) return;

        string iconId = App.CurrentApp?.Library?.Prefs.AppIconId ?? DefaultAppIconId;
        ApplyWindowIcon(window, iconId, dark);

        if (!AppWindowTitleBar.IsCustomizationSupported()) return;

        var titleBar = appWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        var palette = Palette(dark);
        titleBar.ButtonForegroundColor = palette.T2;
        titleBar.ButtonInactiveForegroundColor = palette.T3;
        titleBar.ButtonHoverForegroundColor = palette.T1;
        titleBar.ButtonPressedForegroundColor = palette.T1;
        titleBar.ButtonHoverBackgroundColor = buttonHoverBg ?? (dark
            ? Color.FromArgb(20, 255, 255, 255)
            : Color.FromArgb(14, 42, 43, 46));
        titleBar.ButtonPressedBackgroundColor = dark
            ? Color.FromArgb(36, 255, 255, 255)
            : Color.FromArgb(24, 42, 43, 46);
    }

    /// <summary>
    /// Tints the native Windows 11 titlebar caption buttons to harmonize with the active Reader tab's paper color.
    /// </summary>
    public static void ConfigureTitleBarForPaper(Window window, Color? ink1, Color? ink2, bool paperDark)
    {
        var appWindow = window.AppWindow;
        if (appWindow is null || !AppWindowTitleBar.IsCustomizationSupported()) return;

        var titleBar = appWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        var palette = Palette(paperDark);
        Color fg1 = ink1 ?? palette.T1;
        Color fg2 = ink2 ?? palette.T2;
        titleBar.ButtonForegroundColor = fg2;
        titleBar.ButtonInactiveForegroundColor = Color.FromArgb(140, fg2.R, fg2.G, fg2.B);
        titleBar.ButtonHoverForegroundColor = fg1;
        titleBar.ButtonPressedForegroundColor = fg1;
        titleBar.ButtonHoverBackgroundColor = paperDark
            ? Color.FromArgb(22, 255, 255, 255)
            : Color.FromArgb(16, fg1.R, fg1.G, fg1.B);
        titleBar.ButtonPressedBackgroundColor = paperDark
            ? Color.FromArgb(38, 255, 255, 255)
            : Color.FromArgb(28, fg1.R, fg1.G, fg1.B);
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref RECT_WIN32 lprc, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT_WIN32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int MDT_EFFECTIVE_DPI = 0;

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, nuint uIdSubclass, nuint dwRefData);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT_WIN32
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT_WIN32 ptReserved;
        public POINT_WIN32 ptMaxSize;
        public POINT_WIN32 ptMaxPosition;
        public POINT_WIN32 ptMinTrackSize;
        public POINT_WIN32 ptMaxTrackSize;
    }

    private const uint WM_GETMINMAXINFO = 0x0024;
    private const uint WM_NCDESTROY = 0x0082;
    private const nuint MinSizeSubclassId = 0x5959_4D49;
    private static readonly SubclassProc s_minSizeSubclassDelegate = MinSizeSubclassWndProc;
    private static readonly Dictionary<IntPtr, (int MinWidthDip, int MinHeightDip)> s_windowMinBounds = new();

    private static IntPtr MinSizeSubclassWndProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, nuint uIdSubclass, nuint dwRefData)
    {
        if (uMsg == WM_GETMINMAXINFO && lParam != IntPtr.Zero)
        {
            IntPtr res = DefSubclassProc(hWnd, uMsg, wParam, lParam);
            (int minWDip, int minHDip) bounds;
            bool found;
            lock (s_windowMinBounds) found = s_windowMinBounds.TryGetValue(hWnd, out bounds);
            if (found)
            {
                uint dpi = GetDpiForWindow(hWnd);
                double scale = dpi >= 96 ? dpi / 96.0 : 1.0;
                var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                mmi.ptMinTrackSize.X = Math.Max(mmi.ptMinTrackSize.X, (int)Math.Round(bounds.minWDip * scale));
                mmi.ptMinTrackSize.Y = Math.Max(mmi.ptMinTrackSize.Y, (int)Math.Round(bounds.minHDip * scale));
                Marshal.StructureToPtr(mmi, lParam, fDeleteOld: false);
                return IntPtr.Zero;
            }
            return res;
        }
        else if (uMsg == WM_NCDESTROY)
        {
            lock (s_windowMinBounds) s_windowMinBounds.Remove(hWnd);
            RemoveWindowSubclass(hWnd, s_minSizeSubclassDelegate, uIdSubclass);
        }
        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    public static void SetWindowMinimumSize(Window window, int minWidthDip, int minHeightDip)
    {
        if (minWidthDip <= 0 || minHeightDip <= 0) return;
        try
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(window);
            if (hwnd == IntPtr.Zero) return;
            bool isNew;
            lock (s_windowMinBounds)
            {
                isNew = !s_windowMinBounds.ContainsKey(hwnd);
                s_windowMinBounds[hwnd] = (minWidthDip, minHeightDip);
            }
            if (isNew)
            {
                SetWindowSubclass(hwnd, s_minSizeSubclassDelegate, MinSizeSubclassId, 0);
            }
        }
        catch { }
    }

    public static uint GetWindowDpi(Window window)
    {
        try
        {
            uint dpi = GetDpiForWindow(WindowNative.GetWindowHandle(window));
            if (dpi >= 96) return dpi;
        }
        catch { }
        return 96;
    }

    public static double GetWindowScale(Window window) => GetWindowDpi(window) / 96.0;

    public static uint GetDpiForWorkArea(Windows.Graphics.RectInt32 workArea, uint fallbackDpi = 96)
    {
        uint safeFallback = fallbackDpi >= 96 ? fallbackDpi : 96;
        try
        {
            var rect = new RECT_WIN32
            {
                Left = workArea.X,
                Top = workArea.Y,
                Right = workArea.X + Math.Max(1, workArea.Width),
                Bottom = workArea.Y + Math.Max(1, workArea.Height),
            };
            IntPtr hMonitor = MonitorFromRect(ref rect, MONITOR_DEFAULTTONEAREST);
            if (hMonitor != IntPtr.Zero
                && GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0
                && dpiX >= 96)
            {
                return dpiX;
            }
        }
        catch { }
        return safeFallback;
    }

    public static IReadOnlyList<MonitorWorkArea> QueryMonitorWorkAreas(Window? preferredWindow = null)
    {
        uint fallbackDpi = preferredWindow is not null ? GetWindowDpi(preferredWindow) : 96;
        var list = new List<MonitorWorkArea>();
        try
        {
            var all = DisplayArea.FindAll();
            int count = all.Count;
            for (int i = 0; i < count; i++)
            {
                var d = all[i];
                if (d is null || d.WorkArea.Width <= 0 || d.WorkArea.Height <= 0) continue;
                uint dpi = GetDpiForWorkArea(d.WorkArea, fallbackDpi);
                list.Add(new MonitorWorkArea(
                    new ScreenRect(d.WorkArea.X, d.WorkArea.Y, d.WorkArea.Width, d.WorkArea.Height),
                    dpi,
                    d.IsPrimary));
            }
        }
        catch { }

        if (list.Count == 0)
        {
            try
            {
                var fallback = preferredWindow?.AppWindow is { } appWin
                    ? DisplayArea.GetFromWindowId(appWin.Id, DisplayAreaFallback.Primary)
                    : DisplayArea.Primary;
                if (fallback is not null && fallback.WorkArea.Width > 0 && fallback.WorkArea.Height > 0)
                {
                    uint dpi = GetDpiForWorkArea(fallback.WorkArea, fallbackDpi);
                    list.Add(new MonitorWorkArea(
                        new ScreenRect(fallback.WorkArea.X, fallback.WorkArea.Y, fallback.WorkArea.Width, fallback.WorkArea.Height),
                        dpi,
                        fallback.IsPrimary));
                }
            }
            catch { }
        }

        return list;
    }

    public static bool TryGetWindowMonitorWorkArea(Window window, out MonitorWorkArea monitor)
    {
        monitor = default;
        var appWindow = window.AppWindow;
        if (appWindow is null) return false;
        try
        {
            var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Nearest)
                ?? DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
            if (area is null || area.WorkArea.Width <= 0 || area.WorkArea.Height <= 0)
                return false;
            uint dpi = GetDpiForWorkArea(area.WorkArea, GetWindowDpi(window));
            monitor = new MonitorWorkArea(
                new ScreenRect(area.WorkArea.X, area.WorkArea.Y, area.WorkArea.Width, area.WorkArea.Height),
                dpi,
                area.IsPrimary);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsWindowMinimized(Window window)
    {
        var appWindow = window.AppWindow;
        if (appWindow?.Presenter is OverlappedPresenter op && op.State == OverlappedPresenterState.Minimized)
            return true;
        try
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(window);
            if (hwnd != IntPtr.Zero && IsIconic(hwnd))
                return true;
        }
        catch { }
        return false;
    }

    internal static (int WidthDip, int HeightDip) PhysicalSizeToDip(int physicalWidth, int physicalHeight, uint dpi)
    {
        double scale = dpi >= 96 ? dpi / 96.0 : 1.0;
        return (
            Math.Max(320, (int)Math.Round(physicalWidth / scale)),
            Math.Max(240, (int)Math.Round(physicalHeight / scale)));
    }

    public static bool TryGetRestoredWindowSnapshot(
        Window window,
        out ScreenRect physicalRect,
        out int widthDip,
        out int heightDip,
        out uint dpi)
    {
        physicalRect = default;
        widthDip = 0;
        heightDip = 0;
        dpi = 96;

        var appWindow = window.AppWindow;
        if (appWindow is null || !appWindow.IsVisible) return false;
        if (IsWindowMinimized(window)) return false;
        if (appWindow.Presenter is OverlappedPresenter op && op.State != OverlappedPresenterState.Restored)
            return false;
        if (appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen)
            return false;

        var pos = appWindow.Position;
        var sz = appWindow.Size;
        var rect = new ScreenRect(pos.X, pos.Y, sz.Width, sz.Height);
        if (!WindowPlacementMath.IsValidLiveWindowRect(rect))
            return false;

        dpi = GetWindowDpi(window);
        (widthDip, heightDip) = PhysicalSizeToDip(sz.Width, sz.Height, dpi);
        physicalRect = rect;
        return true;
    }

    public static bool TryGetRestoredDipSize(Window window, out int widthDip, out int heightDip)
    {
        widthDip = 0;
        heightDip = 0;
        var appWindow = window.AppWindow;
        if (appWindow is null) return false;

        if (IsWindowMinimized(window)) return false;
        if (appWindow.Presenter is OverlappedPresenter op && op.State != OverlappedPresenterState.Restored)
            return false;
        if (appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen)
            return false;

        uint dpi = GetWindowDpi(window);
        var sz = appWindow.Size;
        if (sz.Width <= 200 || sz.Height <= 200) return false;
        (widthDip, heightDip) = PhysicalSizeToDip(sz.Width, sz.Height, dpi);
        return true;
    }

    public static void MoveAndResizeExact(AppWindow appWindow, ScreenRect bounds)
    {
        if (!bounds.IsValid) return;
        var target = new Windows.Graphics.RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        appWindow.MoveAndResize(target);

        // Moving across mixed-DPI monitors can trigger a synchronous WM_DPICHANGED rescale inside WinUI 3;
        // re-applying once after the window has landed on the target monitor restores exact target pixels.
        var afterPos = appWindow.Position;
        var afterSz = appWindow.Size;
        if (afterPos.X != target.X
            || afterPos.Y != target.Y
            || afterSz.Width != target.Width
            || afterSz.Height != target.Height)
        {
            appWindow.MoveAndResize(target);
        }
    }

    public static void ApplyResolvedWindowBounds(
        Window window,
        ResolvedWindowBounds resolved,
        int minWidthDip = 0,
        int minHeightDip = 0)
    {
        var appWindow = window.AppWindow;
        if (appWindow is null) return;

        if (minWidthDip > 0 && minHeightDip > 0)
        {
            double scale = resolved.TargetMonitor.Scale;
            int effMinW = WindowPlacementMath.ComputeEffectiveMinDip(minWidthDip, scale, resolved.TargetMonitor.WorkArea.Width, floorDip: 320);
            int effMinH = WindowPlacementMath.ComputeEffectiveMinDip(minHeightDip, scale, resolved.TargetMonitor.WorkArea.Height, floorDip: 240);
            SetWindowMinimumSize(window, effMinW, effMinH);
        }

        try
        {
            MoveAndResizeExact(appWindow, resolved.Bounds);
        }
        catch
        {
            try { appWindow.Resize(new Windows.Graphics.SizeInt32(resolved.Bounds.Width, resolved.Bounds.Height)); } catch { }
        }

        if (resolved.ShouldMaximize && appWindow.Presenter is OverlappedPresenter op)
        {
            try { op.Maximize(); } catch { }
        }
    }

    public static void ResizeWindow(Window window, int widthDip, int heightDip, int minWidthDip = 0, int minHeightDip = 0)
    {
        var appWindow = window.AppWindow;
        if (appWindow is null) return;

        double scale = GetWindowScale(window);

        DisplayArea? area = null;
        try { area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary); } catch { }

        if (minWidthDip > 0 && minHeightDip > 0)
        {
            if (area is not null)
            {
                int maxWorkWDip = Math.Max(320, (int)Math.Floor(area.WorkArea.Width / scale));
                int maxWorkHDip = Math.Max(240, (int)Math.Floor(area.WorkArea.Height / scale));
                minWidthDip = Math.Min(minWidthDip, maxWorkWDip);
                minHeightDip = Math.Min(minHeightDip, maxWorkHDip);
            }
            widthDip = Math.Max(widthDip, minWidthDip);
            heightDip = Math.Max(heightDip, minHeightDip);
            SetWindowMinimumSize(window, minWidthDip, minHeightDip);
        }

        if (appWindow.Presenter is OverlappedPresenter curOp && curOp.State == OverlappedPresenterState.Maximized)
            return;

        int pw = (int)Math.Round(widthDip * scale);
        int ph = (int)Math.Round(heightDip * scale);

        try
        {
            if (area is not null)
            {
                int maxInitialW = (int)(area.WorkArea.Width * 0.90);
                int maxInitialH = (int)(area.WorkArea.Height * 0.88);
                int minPhysW = minWidthDip > 0 ? Math.Min(area.WorkArea.Width, (int)Math.Round(minWidthDip * scale)) : 0;
                int minPhysH = minHeightDip > 0 ? Math.Min(area.WorkArea.Height, (int)Math.Round(minHeightDip * scale)) : 0;
                pw = Math.Clamp(pw, minPhysW, Math.Max(minPhysW, maxInitialW));
                ph = Math.Clamp(ph, minPhysH, Math.Max(minPhysH, maxInitialH));
                int cx = area.WorkArea.X + Math.Max(0, (area.WorkArea.Width - pw) / 2);
                int cy = area.WorkArea.Y + Math.Max(0, (area.WorkArea.Height - ph) / 2);
                appWindow.MoveAndResize(new Windows.Graphics.RectInt32(cx, cy, pw, ph));
                return;
            }
        }
        catch { }

        appWindow.Resize(new Windows.Graphics.SizeInt32(pw, ph));
    }
}
