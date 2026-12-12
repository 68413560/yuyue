import Foundation
import Observation
import SwiftUI
import YuyueCore
#if os(macOS)
import AppKit
#elseif os(iOS)
import UIKit
#endif

extension Notification.Name {
    static let openCaptionSettings = Notification.Name("yuyue.openCaptionSettings")
}

// MARK: - Style Metadata (17 Curated Playback Styles)

extension CaptionStyleId {
    static let allOrdered: [CaptionStyleId] = [
        .classic, .glow, .depth, .stagger, .quote,
        .cinema, .typewriter, .marker, .wave,
        .swiss, .matrix, .mist, .verse,
        .ink, .prism, .stage, .margin,
    ]

    var jsKey: String {
        switch self {
        case .classic: "classic"
        case .glow: "glow"
        case .depth: "depth"
        case .stagger: "stagger"
        case .quote: "quote"
        case .cinema: "cinema"
        case .typewriter: "typewriter"
        case .marker: "marker"
        case .wave: "wave"
        case .swiss: "swiss"
        case .matrix: "matrix"
        case .mist: "mist"
        case .verse: "verse"
        case .ink: "ink"
        case .prism: "prism"
        case .stage: "stage"
        case .margin: "margin"
        }
    }

    var displayName: String {
        switch self {
        case .classic: String(localized: "歌行")
        case .glow: String(localized: "浮光")
        case .depth: String(localized: "景深")
        case .stagger: String(localized: "对行")
        case .quote: String(localized: "留白")
        case .cinema: String(localized: "胶片")
        case .typewriter: String(localized: "打字机")
        case .marker: String(localized: "荧光")
        case .wave: String(localized: "声潮")
        case .swiss: String(localized: "焦段")
        case .matrix: String(localized: "点阵")
        case .mist: String(localized: "雾现")
        case .verse: String(localized: "诗行")
        case .ink: String(localized: "墨光")
        case .prism: String(localized: "双语镜")
        case .stage: String(localized: "声剧")
        case .margin: String(localized: "竖笺")
        }
    }

    var shortTag: String {
        switch self {
        case .classic: String(localized: "渐层扫色")
        case .glow: String(localized: "流体辉光")
        case .depth: String(localized: "景深三行")
        case .stagger: String(localized: "左右双行")
        case .quote: String(localized: "书页引语")
        case .cinema: String(localized: "35mm 电影")
        case .typewriter: String(localized: "复古光标")
        case .marker: String(localized: "书页荧光笔")
        case .wave: String(localized: "声波基线")
        case .swiss: String(localized: "粗细对比")
        case .matrix: String(localized: "像素点阵")
        case .mist: String(localized: "日系破雾")
        case .verse: String(localized: "宽距诗笺")
        case .ink: String(localized: "书卷柔光")
        case .prism: String(localized: "悬停破雾")
        case .stage: String(localized: "角色声纹")
        case .margin: String(localized: "侧边竖排")
        }
    }

    var signatureHex: String {
        switch self {
        case .classic: "#31C27C"
        case .glow: "#F3C969"
        case .depth: "#94A3B8"
        case .stagger: "#7DD3FC"
        case .quote: "#5B7E9E"
        case .cinema: "#FB923C"
        case .typewriter: "#5B7E9E"
        case .marker: "#F3C969"
        case .wave: "#7DD3FC"
        case .swiss: "#5B7E9E"
        case .matrix: "#4ADE80"
        case .mist: "#94A3B8"
        case .verse: "#F3C969"
        case .ink: "#F3C969"
        case .prism: "#5B7E9E"
        case .stage: "#7DD3FC"
        case .margin: "#5B7E9E"
        }
    }

    var defaultFontId: String {
        switch self {
        case .quote: "kai"
        case .cinema, .typewriter, .mist, .verse, .ink, .margin: "serif"
        default: "system"
        }
    }

    var defaultFontSize: UInt16 {
        switch self {
        case .classic: 26
        case .glow: 26
        case .depth, .swiss, .mist, .ink: 24
        case .cinema, .marker: 23
        case .stagger, .quote, .wave, .prism: 22
        case .typewriter, .matrix, .verse: 21
        case .margin: 20
        case .stage: 16
        }
    }

    var defaultTracking: Int16 {
        switch self {
        case .verse: 14
        case .margin: 6
        case .cinema, .mist: 5
        case .matrix, .ink: 4
        case .quote, .typewriter: 3
        case .depth, .swiss, .stage: 1
        default: 2
        }
    }

    var craftNote: String {
        switch self {
        case .classic: String(localized: "平滑像素级双色渐层逐字扫色与锐利光学描边，内置 5 套经典渐变配色。")
        case .glow: String(localized: "无框现代逐字辉光轻抬，当前字如呼吸般泛起柔晕，日常伴听百搭耐看。")
        case .depth: String(localized: "上句柔焦退隐、当前句锐利逐字点亮、下句轻雾预告，走神一眼接上。")
        case .stagger: String(localized: "左右交替双行接力不跳眼，当前行底部一束柔光随朗读划过。")
        case .quote: String(localized: "无框角落书页引语配左侧竖向光丝，字句从薄雾中逐字凝实显影。")
        case .cinema: String(localized: "35mm 胶片字幕风格，微暖象牙字色与胶卷时间戳。")
        case .typewriter: String(localized: "随朗读节奏逐字敲出、尾随呼吸闪烁光标与极简章节印戳。")
        case .marker: String(localized: "读到的词句背后如柔和淡彩荧光笔缓缓划过，浅色文档下清晰温和。")
        case .wave: String(localized: "极细声纹在文字下方随语流律动，已读与未读自然分界。")
        case .swiss: String(localized: "粗细字重对比突出当前字，左上附句序编号与书名。")
        case .matrix: String(localized: "极简状态点与像素分段进度点阵，无框克制不挡屏。")
        case .mist: String(localized: "未读字笼在柔焦水雾中，随朗读逐字清晰显影。")
        case .verse: String(localized: "宽字距细宋体配居中微点与渐隐细线，适合深夜专注伴听。")
        case .ink: String(localized: "书卷宋体配光学柔光随字游走，底部一条极细流光进度线。")
        case .prism: String(localized: "外语原著磨耳专用：译文默认柔焦隐藏，悬停或按住 ⌥ 瞬间清晰对照。")
        case .stage: String(localized: "多角色对话气泡与确定性角色头像色，配合实时四轨声纹。")
        case .margin: String(localized: "无框竖排书笺贴靠屏幕左右留白边缘，避开底部 Dock 与工作区。")
        }
    }

    var isVertical: Bool { self == .margin }
}

/// Curated frosted-glass backdrop presets for the floating Desktop Book-Lyrics overlay.
enum CaptionBackdropPreset: String, CaseIterable, Identifiable {
    case frost
    case obsidian
    case paper
    case pine
    case indigo

    var id: String { rawValue }

    var displayName: String {
        switch self {
        case .frost: String(localized: "冰雾")
        case .obsidian: String(localized: "墨玻")
        case .paper: String(localized: "素笺")
        case .pine: String(localized: "松烟")
        case .indigo: String(localized: "暮靛")
        }
    }

    func isDarkSurface(systemDark: Bool) -> Bool {
        switch self {
        case .frost: systemDark
        case .paper: false
        case .obsidian, .pine, .indigo: true
        }
    }
}

extension CaptionSubMode {
    var jsKey: String {
        switch self {
        case .auto: "auto"
        case .translation: "translation"
        case .nextLine: "next_line"
        case .meta: "meta"
        }
    }

    var displayName: String {
        switch self {
        case .auto: String(localized: "智能（外文译文 / 下句）")
        case .translation: String(localized: "双语译文")
        case .nextLine: String(localized: "下一句预告")
        case .meta: String(localized: "书名与章节")
        }
    }
}

extension CaptionWeightMode {
    var jsKey: String {
        switch self {
        case .auto: "auto"
        case .regular: "regular"
        case .medium: "medium"
        case .semibold: "semibold"
        case .bold: "bold"
        }
    }

    var displayName: String {
        switch self {
        case .auto: String(localized: "跟随样式")
        case .regular: String(localized: "常规")
        case .medium: String(localized: "中等")
        case .semibold: String(localized: "偏粗")
        case .bold: String(localized: "粗体")
        }
    }
}

extension CaptionTriggerMode {
    var displayName: String {
        switch self {
        case .whenReaderBackground: String(localized: "切出阅读窗时自动浮现")
        case .alwaysWhilePlaying: String(localized: "朗读即始终显示")
        case .manualOnly: String(localized: "仅手动开启")
        }
    }
}

extension CaptionDoubleClickAction {
    var displayName: String {
        switch self {
        case .jumpToBook: String(localized: "跳回原书定位")
        case .markHeard: String(localized: "一键金句划线")
        case .playPause: String(localized: "播放 / 暂停")
        }
    }
}

/// Curated calm literary presets (zero warm-paper yellow).
struct CaptionPreset: Identifiable {
    let id: String
    let name: String
    let subtitle: String
    let apply: (inout CaptionSettings) -> Void

    static let all: [CaptionPreset] = [
        CaptionPreset(
            id: "quiet-desk",
            name: String(localized: "案头静听"),
            subtitle: String(localized: "留白引语 · 楷体单行 · 切出浮现，静静伴读"),
            apply: { s in
                s.style = .quote
                s.fontId = "kai"
                s.fontSize = 24
                s.tracking = 3
                s.rows = 1
                s.subMode = .auto
                s.accentHex = ""
                s.autoContrast = true
                s.triggerMode = .whenReaderBackground
                s.styleParamsJson = #"{"mistReveal":true,"eyebrow":true}"#
            }
        ),
        CaptionPreset(
            id: "bilingual-ear",
            name: String(localized: "外语磨耳"),
            subtitle: String(localized: "双语镜 · 译文柔焦 · 按住 ⌥ 键瞬间清晰对照"),
            apply: { s in
                s.style = .prism
                s.fontId = "system"
                s.fontSize = 24
                s.tracking = 2
                s.rows = 2
                s.subMode = .translation
                s.accentHex = ""
                s.autoContrast = true
                s.styleParamsJson = #"{"blurPeek":true,"slantSub":true,"langBadge":true}"#
            }
        ),
        CaptionPreset(
            id: "night-drama",
            name: String(localized: "深夜声剧"),
            subtitle: String(localized: "声剧气泡 · 角色头像与实时 4 轨声纹 · 贴角不挡屏"),
            apply: { s in
                s.style = .stage
                s.fontId = "system"
                s.fontSize = 16
                s.tracking = 1
                s.rows = 2
                s.subMode = .auto
                s.accentHex = ""
                s.styleParamsJson = #"{"waveform":true,"shimmer":true}"#
            }
        ),
        CaptionPreset(
            id: "vertical-margin",
            name: String(localized: "屏边竖笺"),
            subtitle: String(localized: "竖笺 · 贴右侧屏幕留白 · 避开底部程序坞与任务栏"),
            apply: { s in
                s.style = .margin
                s.fontId = "serif"
                s.fontSize = 21
                s.tracking = 6
                s.rows = 2
                s.subMode = .meta
                s.accentHex = ""
                s.styleParamsJson = #"{"dockSide":"right","metaTag":true,"progressThread":true}"#
            }
        ),
    ]
}

// MARK: - Caption chrome colours (follow the app 主题色)

enum CaptionChromePalette {

    /// Chrome follows the app's 主题色 (设置 · 外观), like the rest of settings; `scheme` is kept for callers.
    static func accent(_ scheme: ColorScheme) -> Color {
        YYTint.standard.accent
    }

    /// Switch and slider fill of the app's 主题色.
    static var fill: Color { YYTint.standard.fill }

    static func accentWash(_ scheme: ColorScheme) -> Color {
        YYTint.standard.accent.opacity(scheme == .dark ? 0.16 : 0.10)
    }

    static let literaryAccents: [(name: String, hex: String)] = [
        (String(localized: "跟随样式"), ""),
        (String(localized: "清翠"), "#31C27C"),
        (String(localized: "烟青"), "#3D566E"),
        (String(localized: "天青"), "#5B9BD5"),
        (String(localized: "琉璃金"), "#F3C969"),
        (String(localized: "樱雾"), "#E16B7D"),
        (String(localized: "暖橙"), "#FB923C"),
        (String(localized: "萤绿"), "#4ADE80"),
        (String(localized: "霜白"), "#ECEEF2"),
    ]
}

// MARK: - Live Audio Source Descriptor

enum CaptionSourceKind: String {
    case book
    case audiobook
    case podcast
    case pdf
}

struct CaptionLiveLine: Equatable {
    var source: CaptionSourceKind = .book
    var bookID: String?
    var bookTitle: String = ""
    var author: String = ""
    var coverPath: String?
    var chapterTitle: String = ""
    var text: String = ""
    var prevText: String = ""
    var nextText: String = ""
    var translation: String = ""
    var speaker: String = ""
    var speakerSide: String = "left"
    var timeLabel: String = ""
    var seqLabel: String = ""
    var lineIndex: Int = 0
}

/// Deterministic literary cloth-bound hardcover tones shared by macOS card and iOS PiP
/// when a book has no cover image file (FNV-1a 64-bit, never process-random `hashValue`).
struct CaptionClothTone: Sendable {
    let midRGB: (Double, Double, Double)
    let inkRGB: (Double, Double, Double)

    nonisolated private static let palette: [CaptionClothTone] = [
        // 墨松 Deep forest charcoal (呼兰河传风格)
        CaptionClothTone(
            midRGB: (26/255, 36/255, 29/255),
            inkRGB: (236/255, 234/255, 225/255)
        ),
        // 素石 Warm stone paper (志摩的诗风格，深墨字)
        CaptionClothTone(
            midRGB: (207/255, 196/255, 182/255),
            inkRGB: (30/255, 26/255, 22/255)
        ),
        // 黛蓝 Matte slate cloth
        CaptionClothTone(
            midRGB: (39/255, 50/255, 61/255),
            inkRGB: (238/255, 240/255, 243/255)
        ),
        // 绛褐 Matte claret cloth
        CaptionClothTone(
            midRGB: (66/255, 30/255, 34/255),
            inkRGB: (242/255, 235/255, 224/255)
        ),
        // 松烟 Matte charcoal cloth
        CaptionClothTone(
            midRGB: (38/255, 40/255, 45/255),
            inkRGB: (238/255, 239/255, 242/255)
        ),
    ]

    nonisolated static func forKey(_ key: String) -> CaptionClothTone {
        var hash: UInt64 = 14_695_981_039_346_656_037
        for byte in key.utf8 {
            hash ^= UInt64(byte)
            hash &*= 1_099_511_628_211
        }
        return palette[Int(hash % UInt64(palette.count))]
    }
}

// MARK: - Shared Desktop & Mobile Book-Lyrics Coordinator

@Observable
final class CaptionEngine {
    static let shared = CaptionEngine()

    private(set) var settings: CaptionSettings = captionDefaultSettings()
    @ObservationIgnored private weak var core: YuyueCore?

    // Live playback state
    private(set) var isSessionActive = false
    private(set) var isPlaying = false
    private(set) var line = CaptionLiveLine()
    private(set) var tokenSpans: [CaptionTokenSpan] = []
    private(set) var speakerColorHex: String = "#3D566E"
    private(set) var progress: Double = 0
    private(set) var playbackRate: Double = 1.0
    private(set) var isMarkedHeard = false
    private(set) var savedPulse = false
    private(set) var toastText: String?
    /// Live sample controls when previewing without an active book session.
    var sampleIndex: Int = 0
    var previewPlaying: Bool = true

    // Local device window / overlay state (never synced across devices)
    private static let xRatioKey = "caption.local.xRatio"
    private static let yRatioKey = "caption.local.yRatio"
    private static let lockedKey = "caption.local.locked"
    private static let showCoverKey = "caption.local.showCover"
    private static let backdropKey = "caption.local.backdrop"
    private static let backdropOpacityKey = "caption.local.backdropOpacity"

    var xRatio: Double = UserDefaults.standard.object(forKey: CaptionEngine.xRatioKey) as? Double ?? 0.5 {
        didSet { UserDefaults.standard.set(xRatio, forKey: Self.xRatioKey) }
    }
    var yRatio: Double = UserDefaults.standard.object(forKey: CaptionEngine.yRatioKey) as? Double ?? 0.78 {
        didSet { UserDefaults.standard.set(yRatio, forKey: Self.yRatioKey) }
    }
    var locked: Bool = UserDefaults.standard.bool(forKey: CaptionEngine.lockedKey) {
        didSet {
            UserDefaults.standard.set(locked, forKey: Self.lockedKey)
            onLockStateChanged?(locked)
        }
    }
    var showCover: Bool = UserDefaults.standard.object(forKey: CaptionEngine.showCoverKey) as? Bool ?? true {
        didSet {
            UserDefaults.standard.set(showCover, forKey: Self.showCoverKey)
            stateRevision &+= 1
            onLineOrSettingsChanged?(false)
        }
    }
    var backdrop: CaptionBackdropPreset = {
        let raw = UserDefaults.standard.string(forKey: CaptionEngine.backdropKey) ?? ""
        return CaptionBackdropPreset(rawValue: raw) ?? .frost
    }() {
        didSet {
            UserDefaults.standard.set(backdrop.rawValue, forKey: Self.backdropKey)
            stateRevision &+= 1
            onLineOrSettingsChanged?(false)
        }
    }
    var backdropOpacity: Double = {
        let saved = UserDefaults.standard.object(forKey: CaptionEngine.backdropOpacityKey) as? Double ?? 0.72
        return min(0.96, max(0.45, saved))
    }() {
        didSet {
            let clamped = min(0.96, max(0.45, backdropOpacity))
            if clamped != backdropOpacity {
                backdropOpacity = clamped
                return
            }
            UserDefaults.standard.set(clamped, forKey: Self.backdropOpacityKey)
        }
    }

    /// True while user explicitly toggled desktop lyrics visible in the current session.
    var manuallyShown = false {
        didSet {
            if manuallyShown { manuallyHidden = false }
            syncOverlayVisibility()
        }
    }
    /// Local-only temporary dismiss for this Mac (never mutates synced `settings.enabled`).
    var manuallyHidden = false {
        didSet { syncOverlayVisibility() }
    }
    /// True while an external presenter (e.g. iOS Picture-in-Picture) needs live progress ticks.
    var isExternallyPresented = false {
        didSet { updateTickTimer() }
    }
    /// True when the main app is foregrounded (used for `.whenReaderBackground` smart lifecycle).
    var appIsActive = true {
        didSet { syncOverlayVisibility() }
    }
    /// True once playback has been paused continuously for > 8s with `hideOnPause` enabled.
    private(set) var pausedAutoFaded = false {
        didSet { syncOverlayVisibility() }
    }
    /// True while user holds Option (`⌥`) for bilingual blur-peek.
    var altPeek = false
    /// Incremented whenever live line content or style settings change so WebViews refresh.
    private(set) var stateRevision: Int = 0
    /// True when the latest `stateRevision` came from advancing to a new line (triggers CSS `line-in`).
    private(set) var lastLineAnimated: Bool = false
    /// Incremented at ~30Hz while playing & visible for lightweight `setProgress` updates.
    private(set) var progressTick: Int = 0

    // Callbacks wired by active playback host
    @ObservationIgnored var onTogglePlay: (() -> Void)?
    @ObservationIgnored var onPrevious: (() -> Void)?
    @ObservationIgnored var onNext: (() -> Void)?
    @ObservationIgnored var onMarkHeard: (() -> Void)?
    @ObservationIgnored var onJumpToSource: (() -> Void)?
    @ObservationIgnored var onChangeRate: ((Double) -> Void)?

    #if os(macOS)
    /// Pending deep-link flag consumed by `MacSettings` on appear / receive so opening
    /// Desktop Book-Lyrics settings works even before any reader or settings window exists.
    @ObservationIgnored private var pendingOpenSettings = false

    func openCaptionSettings() {
        pendingOpenSettings = true
        if let open = MacMenuBar.openSettings {
            open()
        } else {
            NSApp.sendAction(Selector(("showSettingsWindow:")), to: nil, from: nil)
        }
        NotificationCenter.default.post(name: .openCaptionSettings, object: nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    func consumePendingOpenSettings() -> Bool {
        guard pendingOpenSettings else { return false }
        pendingOpenSettings = false
        return true
    }
    #endif

    // Platform presentation hooks
    @ObservationIgnored var onVisibilityChanged: ((Bool) -> Void)?
    @ObservationIgnored var onLockStateChanged: ((Bool) -> Void)?
    @ObservationIgnored var onProgressUpdated: ((Double) -> Void)?
    @ObservationIgnored var onLineOrSettingsChanged: ((Bool) -> Void)?
    @ObservationIgnored private var cachedStructuralJSON: (revision: Int, lightBg: Bool, sampleIndex: Int, centered: Bool, json: String)?

    // Internal timing interpolation
    @ObservationIgnored private var durationMs: Double = 4500
    @ObservationIgnored private var baseElapsedMs: Double = 0
    @ObservationIgnored private var anchorDate: Date = Date()
    @ObservationIgnored private var tickTimer: Timer?
    @ObservationIgnored private var pauseFadeTask: Task<Void, Never>?
    @ObservationIgnored private var toastTask: Task<Void, Never>?
    @ObservationIgnored private var savedPulseTask: Task<Void, Never>?
    @ObservationIgnored private var lastSpeaker: String = ""
    @ObservationIgnored private var lastSide: String = "left"
    @ObservationIgnored private var bookVisualCache: [String: (coverPath: String?, author: String)] = [:]

    private init() {}

    /// Returns real cover path and primary author for the displayed line, memoizing `core.book(id:)`
    /// once per book ID so callers that omit cover metadata (e.g. PDF) still display the actual jacket.
    func resolvedBookVisual(for activeLine: CaptionLiveLine) -> (coverPath: String?, author: String) {
        let directCover = (activeLine.coverPath?.isEmpty == false) ? activeLine.coverPath : nil
        let directAuthor = activeLine.author
        if directCover != nil && !directAuthor.isEmpty {
            return (directCover, directAuthor)
        }
        guard let bookID = activeLine.bookID, !bookID.isEmpty else {
            return (directCover, directAuthor)
        }
        if let cached = bookVisualCache[bookID] {
            return (directCover ?? cached.coverPath, directAuthor.isEmpty ? cached.author : directAuthor)
        }
        let summary = try? core?.book(id: bookID).summary
        let entry = (
            coverPath: (summary?.coverPath?.isEmpty == false) ? summary?.coverPath : nil,
            author: summary?.authors.first ?? ""
        )
        bookVisualCache[bookID] = entry
        return (directCover ?? entry.coverPath, directAuthor.isEmpty ? entry.author : directAuthor)
    }

    func attach(core: YuyueCore) {
        self.core = core
        reloadSettings()
        #if os(macOS)
        MacCaptionPanelController.shared.attach(engine: self)
        #elseif os(iOS)
        IOSCaptionPiPController.shared.attach(engine: self)
        #endif
    }

    /// v2 card-hosted caption width bounds (matching `core/yuyue-core/src/caption.rs`).
    static let minWidthPx: UInt16 = 556
    static let maxWidthPx: UInt16 = 860
    /// Retired v1 frameless style parameter keys stripped on load/save/bridge export.
    static let retiredStyleParamKeys: Set<String> = ["outline", "cloud"]

    static func sanitizeSettings(_ raw: CaptionSettings) -> CaptionSettings {
        var clean = raw
        clean.widthPx = min(maxWidthPx, max(minWidthPx, raw.widthPx))
        if let data = raw.styleParamsJson.data(using: .utf8),
           var dict = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
            var changed = false
            for key in retiredStyleParamKeys where dict.removeValue(forKey: key) != nil {
                changed = true
            }
            if changed,
               let out = try? JSONSerialization.data(withJSONObject: dict, options: [.sortedKeys]),
               let json = String(data: out, encoding: .utf8) {
                clean.styleParamsJson = json
            }
        }
        return clean
    }

    func reloadSettings() {
        guard let core else { return }
        if let loaded = try? core.captionSettings() {
            settings = Self.sanitizeSettings(loaded)
            lastLineAnimated = false
            stateRevision &+= 1
            onLineOrSettingsChanged?(false)
            syncOverlayVisibility()
        }
    }

    func updateSettings(_ mutate: (inout CaptionSettings) -> Void) {
        let wasEnabled = settings.enabled
        var next = settings
        mutate(&next)
        next = Self.sanitizeSettings(next)
        settings = next
        if let core {
            try? core.setCaptionSettings(settings: next)
            if let sanitized = try? core.captionSettings() {
                settings = Self.sanitizeSettings(sanitized)
            }
        }
        if settings.enabled && !wasEnabled {
            manuallyHidden = false
        } else if !settings.enabled && wasEnabled {
            manuallyShown = false
        }
        lastLineAnimated = false
        stateRevision &+= 1
        onLineOrSettingsChanged?(false)
        syncOverlayVisibility()
        pulseSaved()
    }

    func applyPreset(_ preset: CaptionPreset) {
        updateSettings { preset.apply(&$0) }
    }

    func resetCurrentStyleDefaults() {
        let style = settings.style
        updateSettings { s in
            s.fontId = style.defaultFontId
            s.fontSize = style.defaultFontSize
            s.weightMode = .auto
            s.tracking = style.defaultTracking
            s.rows = 2
            s.subMode = style == .prism ? .translation : .auto
            s.unreadOpacity = 55
            s.accentHex = ""
            s.autoContrast = true
            s.styleParamsJson = "{}"
        }
        showToast(String(localized: "已恢复「\(style.displayName)」默认参数"))
    }

    func cycleSampleLine(delta: Int = 1) {
        let count = Self.samplePool.count
        guard count > 0 else { return }
        sampleIndex = ((sampleIndex + delta) % count + count) % count
        lastLineAnimated = true
        stateRevision &+= 1
        onLineOrSettingsChanged?(true)
    }

    func togglePreviewOrLivePlay() {
        if isSessionActive {
            onTogglePlay?()
        } else {
            previewPlaying.toggle()
        }
    }

    func stepPreviewOrLive(delta: Int) {
        if isSessionActive {
            if delta < 0 { onPrevious?() } else { onNext?() }
        } else {
            cycleSampleLine(delta: delta)
        }
    }

    func styleParamsDict() -> [String: Any] {
        guard let data = settings.styleParamsJson.data(using: .utf8),
              var obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            return [:]
        }
        for key in Self.retiredStyleParamKeys {
            obj.removeValue(forKey: key)
        }
        return obj
    }

    func updateStyleParam(_ key: String, value: Any) {
        var dict = styleParamsDict()
        dict[key] = value
        guard let data = try? JSONSerialization.data(withJSONObject: dict, options: [.sortedKeys]),
              let json = String(data: data, encoding: .utf8) else { return }
        updateSettings { $0.styleParamsJson = json }
    }

    /// Computes display-safe clamped frame using Rust `caption_clamp_frame`.
    func clampedFrame(
        width: Double,
        height: Double,
        screenWidth: Double,
        screenHeight: Double,
        insetTop: Double,
        insetBottom: Double,
        snapCenter: Bool
    ) -> CaptionFrame {
        captionClampFrame(
            xRatio: xRatio,
            yRatio: yRatio,
            width: width,
            height: height,
            screenW: screenWidth,
            screenH: screenHeight,
            insetTop: insetTop,
            insetBottom: insetBottom,
            snapCenter: snapCenter
        )
    }

    // MARK: - Playback Ingestion (Unified across Books, Audiobooks, Podcasts, PDF)

    func updatePlayback(
        line nextLine: CaptionLiveLine,
        durationMs: Double,
        elapsedMs: Double,
        playing: Bool,
        rate: Double
    ) {
        guard isSourceAllowed(nextLine.source) else { return }
        let wasActive = isSessionActive
        let lineChanged = nextLine.text != line.text || nextLine.lineIndex != line.lineIndex || nextLine.bookID != line.bookID

        var resolved = nextLine
        if !resolved.speaker.isEmpty {
            if resolved.speaker != lastSpeaker {
                lastSide = (lastSide == "left") ? "right" : "left"
                lastSpeaker = resolved.speaker
            }
            resolved.speakerSide = lastSide
            speakerColorHex = captionSpeakerColorHex(speaker: resolved.speaker)
        } else {
            speakerColorHex = captionSpeakerColorHex(speaker: resolved.chapterTitle.isEmpty ? resolved.bookTitle : resolved.chapterTitle)
        }

        if !wasActive {
            manuallyHidden = false
        }
        isSessionActive = true
        isPlaying = playing
        playbackRate = max(0.5, min(3.0, rate))
        self.durationMs = max(600, durationMs)
        baseElapsedMs = max(0, elapsedMs)
        anchorDate = Date()
        progress = max(0, min(1, baseElapsedMs / self.durationMs))

        if lineChanged {
            line = resolved
            isMarkedHeard = false
            tokenSpans = captionTokenTimings(text: resolved.text)
            lastLineAnimated = true
            stateRevision &+= 1
            onLineOrSettingsChanged?(true)
        } else if resolved.translation != line.translation || resolved.nextText != line.nextText || resolved.coverPath != line.coverPath {
            line = resolved
            lastLineAnimated = false
            stateRevision &+= 1
            onLineOrSettingsChanged?(false)
        }

        handlePauseAutoFade(playing: playing)
        updateTickTimer()
        onProgressUpdated?(progress)
        syncOverlayVisibility()
    }

    func endPlayback(source: CaptionSourceKind? = nil) {
        if let source, line.source != source { return }
        isSessionActive = false
        isPlaying = false
        pausedAutoFaded = false
        pauseFadeTask?.cancel()
        pauseFadeTask = nil
        updateTickTimer()
        syncOverlayVisibility()
    }

    /// Subtitle describing when the floating caption appears under the active `triggerMode`.
    var triggerModeSubtitle: String {
        switch settings.triggerMode {
        case .whenReaderBackground: String(localized: "切出阅读窗时在桌面伴听显示当前朗读句")
        case .alwaysWhilePlaying: String(localized: "朗读时始终在桌面显示当前朗读句")
        case .manualOnly: String(localized: "仅在手动开启浮窗时显示当前朗读句")
        }
    }

    /// Toggles Desktop Book-Lyrics from a Settings master switch.
    /// Turning it ON immediately shows the floating overlay (matching Windows) so the user
    /// sees instant feedback without needing to click a separate preview link; turning it OFF hides it.
    func setEnabledFromUI(_ on: Bool) {
        updateSettings { $0.enabled = on }
        if on {
            manuallyHidden = false
            pausedAutoFaded = false
            manuallyShown = true
        } else {
            manuallyShown = false
            manuallyHidden = false
        }
        syncOverlayVisibility()
        #if os(iOS)
        if on {
            if IOSCaptionPiPController.shared.isSupported && !IOSCaptionPiPController.shared.isPiPActive {
                IOSCaptionPiPController.shared.startPiP()
            }
        } else {
            IOSCaptionPiPController.shared.stopPiP()
        }
        #endif
    }

    func toggleEnabledFromUI() {
        let next = !shouldDisplayOverlay
        if next {
            if !settings.enabled {
                updateSettings { $0.enabled = true }
            }
            manuallyHidden = false
            manuallyShown = true
            pausedAutoFaded = false
        } else {
            hideTemporarily()
        }
        syncOverlayVisibility()
    }

    /// Closes the overlay on this device only without mutating synced `settings.enabled`.
    func hideTemporarily() {
        manuallyShown = false
        manuallyHidden = true
        syncOverlayVisibility()
    }

    func triggerMarkHeard() {
        onMarkHeard?()
        isMarkedHeard = true
        showToast(String(localized: "已加入金句划线"))
    }

    func triggerDoubleClick() {
        switch settings.doubleClick {
        case .jumpToBook: onJumpToSource?()
        case .markHeard: triggerMarkHeard()
        case .playPause: onTogglePlay?()
        }
    }

    /// Sets the read-aloud rate from the caption's speed menu (`YYPlaybackRate.presets`).
    func setRate(_ rate: Double) {
        let next = max(0.5, min(3.0, rate))
        playbackRate = next
        onChangeRate?(next)
        showToast(YYPlaybackRate.label(next))
    }

    func adjustFontSize(delta: Int) {
        let clamped = max(14, min(56, Int(settings.fontSize) + delta))
        updateSettings { $0.fontSize = UInt16(clamped) }
    }

    func showToast(_ message: String) {
        toastText = message
        toastTask?.cancel()
        toastTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(2.4))
            guard !Task.isCancelled else { return }
            self?.toastText = nil
        }
    }

    // MARK: - Smart Lifecycle Visibility

    var shouldDisplayOverlay: Bool {
        if manuallyHidden { return false }
        if pausedAutoFaded { return false }
        if manuallyShown { return true }
        guard settings.enabled else { return false }
        guard isSessionActive else { return false }
        switch settings.triggerMode {
        case .whenReaderBackground:
            return !appIsActive
        case .alwaysWhilePlaying:
            return true
        case .manualOnly:
            return false
        }
    }

    private func isSourceAllowed(_ source: CaptionSourceKind) -> Bool {
        switch source {
        case .book: settings.sourceBook
        case .audiobook: settings.sourceAudiobook
        case .podcast: settings.sourcePodcast
        case .pdf: settings.sourcePdf
        }
    }

    private func handlePauseAutoFade(playing: Bool) {
        pauseFadeTask?.cancel()
        pauseFadeTask = nil
        if playing {
            if pausedAutoFaded { pausedAutoFaded = false }
            return
        }
        guard settings.hideOnPause else { return }
        pauseFadeTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(8))
            guard !Task.isCancelled, let self, !self.isPlaying else { return }
            self.pausedAutoFaded = true
        }
    }

    private func updateTickTimer() {
        if isPlaying && (shouldDisplayOverlay || isExternallyPresented) {
            stepProgress()
            if tickTimer == nil {
                let timer = Timer(timeInterval: 1.0 / 30.0, repeats: true) { [weak self] _ in
                    MainActor.assumeIsolated { self?.stepProgress() }
                }
                RunLoop.main.add(timer, forMode: .common)
                tickTimer = timer
            }
        } else {
            tickTimer?.invalidate()
            tickTimer = nil
        }
    }

    private func stepProgress() {
        guard isPlaying, durationMs > 0 else { return }
        let elapsed = baseElapsedMs + Date().timeIntervalSince(anchorDate) * 1000.0
        let next = max(0, min(1, elapsed / durationMs))
        if abs(next - progress) > 0.002 {
            progress = next
            progressTick &+= 1
            onProgressUpdated?(next)
        }
    }

    private func syncOverlayVisibility() {
        onVisibilityChanged?(shouldDisplayOverlay)
        updateTickTimer()
    }

    private func pulseSaved() {
        savedPulse = true
        savedPulseTask?.cancel()
        savedPulseTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(1.5))
            guard !Task.isCancelled else { return }
            self?.savedPulse = false
        }
    }

    // MARK: - JSON Serialization for `window.yyCaption.updateState`

    /// Memoized structural JSON for the live overlay: excludes `progress`, `lit`, `altPeek`, and `playing`
    /// so 30Hz playback ticks, hover, Option peek, and play/pause never rebuild the WebView DOM.
    func structuralBridgeJSON(lightBg: Bool, centered: Bool = false) -> String {
        if let cached = cachedStructuralJSON,
           cached.revision == stateRevision,
           cached.lightBg == lightBg,
           cached.sampleIndex == sampleIndex,
           cached.centered == centered {
            return cached.json
        }
        let json = buildBridgeJSON(
            lightBg: lightBg,
            animateLine: lastLineAnimated,
            centered: centered
        )
        cachedStructuralJSON = (stateRevision, lightBg, sampleIndex, centered, json)
        return json
    }

    func buildBridgeJSON(
        lightBg: Bool,
        lit: Bool? = nil,
        altPeek: Bool? = nil,
        animateLine: Bool,
        previewMode: Bool = false,
        compact: Bool = false,
        centered: Bool = false,
        overrideLine: CaptionLiveLine? = nil,
        overridePlaying: Bool? = nil
    ) -> String {
        let activeLine = overrideLine ?? (line.text.isEmpty ? Self.sampleLine(for: settings.style, index: sampleIndex) : line)
        let spans = activeLine.text == line.text && !tokenSpans.isEmpty
            ? tokenSpans
            : captionTokenTimings(text: activeLine.text)
        let colorHex = activeLine.speaker.isEmpty
            ? captionSpeakerColorHex(speaker: activeLine.chapterTitle.isEmpty ? activeLine.bookTitle : activeLine.chapterTitle)
            : captionSpeakerColorHex(speaker: activeLine.speaker)
        let customFamily = FontShelf.shared.family(settings.fontId)

        var payload: [String: Any] = [
            "style": settings.style.jsKey,
            "lightBg": lightBg,
            "animateLine": animateLine,
            "previewMode": previewMode,
            "compact": compact,
            "centered": centered,
            "labels": [
                "prismPeek": String(localized: "译 · 悬停破雾"),
                "prismBilingual": String(localized: "双语对照"),
                "nextLine": String(localized: "下句预告"),
                "reading": String(localized: "朗读"),
                "prevLine": String(localized: "上一句"),
                "brand": String(localized: "语阅"),
            ],
            "config": [
                "fontId": settings.fontId,
                "customFontFamily": customFamily ?? "",
                "fontSize": Int(settings.fontSize),
                "weightMode": settings.weightMode.jsKey,
                "tracking": Int(settings.tracking),
                "rows": Int(settings.rows),
                "subMode": settings.subMode.jsKey,
                "unreadOpacity": Int(settings.unreadOpacity),
                "accentHex": settings.accentHex,
                "styleParams": styleParamsDict(),
            ],
            "line": [
                "text": activeLine.text,
                "prevText": activeLine.prevText,
                "nextText": activeLine.nextText,
                "trans": activeLine.translation,
                "speaker": activeLine.speaker,
                "speakerSide": activeLine.speakerSide,
                "speakerAvatar": activeLine.speaker.first.map(String.init) ?? "",
                "speakerColor": colorHex,
                "bookTitle": activeLine.bookTitle,
                "chapter": activeLine.chapterTitle,
                "timeLabel": activeLine.timeLabel,
                "seqLabel": activeLine.seqLabel,
                "lineIndex": activeLine.lineIndex,
                "tokens": spans.map { s -> [String: Any] in
                    [
                        "text": s.text,
                        "startRatio": s.startRatio,
                        "endRatio": s.endRatio,
                        "isWhitespace": s.isWhitespace,
                    ]
                },
            ],
        ]
        if let overridePlaying {
            payload["playing"] = overridePlaying
        }
        if let lit {
            payload["lit"] = lit
        }
        if let altPeek {
            payload["altPeek"] = altPeek
        }
        guard let data = try? JSONSerialization.data(withJSONObject: payload),
              let str = String(data: data, encoding: .utf8) else {
            return "{}"
        }
        return str
    }

    static let samplePool: [CaptionLiveLine] = [
        CaptionLiveLine(
            source: .book,
            bookTitle: "红楼梦",
            author: "曹雪芹",
            chapterTitle: "第三回",
            text: "我来迟了，不曾迎接远客！",
            prevText: "你们听听，这可是咱们家有名的“凤辣子”来了。",
            nextText: "黛玉纳罕道：“这些人个个敛声屏气，这来者系谁？”",
            translation: "",
            speaker: "王熙凤",
            speakerSide: "right",
            timeLabel: "01:30",
            seqLabel: "01 / 04",
            lineIndex: 0
        ),
        CaptionLiveLine(
            source: .book,
            bookTitle: "红楼梦",
            author: "曹雪芹",
            chapterTitle: "第三回",
            text: "天下真有这样标致的人物，我今儿才算见了！",
            prevText: "我来迟了，不曾迎接远客！",
            nextText: "况且这通身的气派，竟不像老祖宗的外孙女儿。",
            translation: "",
            speaker: "王熙凤",
            speakerSide: "right",
            timeLabel: "01:42",
            seqLabel: "02 / 04",
            lineIndex: 1
        ),
        CaptionLiveLine(
            source: .book,
            bookTitle: "The Little Prince",
            author: "Saint-Exupéry",
            chapterTitle: "Ch. XXI",
            text: "It is only with the heart that one can see rightly.",
            prevText: "Here is my secret. It is very simple.",
            nextText: "What is essential is invisible to the eye.",
            translation: "只有用心才能看得清。",
            speaker: "The Fox",
            speakerSide: "left",
            timeLabel: "02:04",
            seqLabel: "03 / 04",
            lineIndex: 2
        ),
        CaptionLiveLine(
            source: .book,
            bookTitle: "三体 · 黑暗森林",
            author: "刘慈欣",
            chapterTitle: "宇宙社会学",
            text: "给岁月以文明，而不是给文明以岁月。",
            prevText: "弱小和无知不是生存的障碍，傲慢才是。",
            nextText: "宇宙就是一座黑暗森林，每个文明都是带枪的猎人。",
            translation: "",
            speaker: "大史",
            speakerSide: "left",
            timeLabel: "04:08",
            seqLabel: "04 / 04",
            lineIndex: 3
        ),
    ]

    static func sampleLine(for style: CaptionStyleId, index: Int = 0) -> CaptionLiveLine {
        if style == .prism {
            return samplePool[2]
        }
        let safeIdx = ((index % samplePool.count) + samplePool.count) % samplePool.count
        return samplePool[safeIdx]
    }
}
