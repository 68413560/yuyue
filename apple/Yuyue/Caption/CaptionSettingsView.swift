import SwiftUI
import YuyueCore

// MARK: - Compact Entry Row inside 设置 → 朗读 (macOS & iOS)

struct CaptionSettingsNavRow: View {
    var macCardStyle: Bool = false
    var onOpen: (() -> Void)? = nil
    @Environment(\.colorScheme) private var scheme
    @AppStorage("appearance.tint") private var tintID = YYTint.byDefault.id
    private var engine: CaptionEngine { .shared }

    var body: some View {
        let _ = engine.stateRevision
        let s = engine.settings
        let leadContent = HStack(spacing: 12) {
            ZStack {
                RoundedRectangle(cornerRadius: 8)
                    .fill(CaptionChromePalette.accentWash(scheme))
                    .frame(width: 30, height: 30)
                Text("词")
                    .font(.yy(size: 13.5, weight: .semibold))
                    .foregroundStyle(CaptionChromePalette.accent(scheme))
            }

            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text("桌面书词")
                        .font(.yy(size: macCardStyle ? 13 : 14, weight: .medium))
                        .foregroundStyle(YYColor.t1)
                    Text(s.style.displayName)
                        .font(.yy(size: 10.5, weight: .medium))
                        .foregroundStyle(CaptionChromePalette.accent(scheme))
                        .padding(.horizontal, 6)
                        .padding(.vertical, 1.5)
                        .background(CaptionChromePalette.accentWash(scheme), in: .capsule)
                }
                Text(s.enabled ? "\(s.style.shortTag) · \(s.triggerMode.displayName)" : String(localized: "17 款悬浮书词样式、字样册、锁定穿透与金句划线"))
                    .font(.yy(size: 11))
                    .foregroundStyle(YYColor.t3)
                    .lineLimit(1)
            }

            Spacer(minLength: 8)
        }
        .contentShape(.rect)

        HStack(spacing: 10) {
            if let onOpen {
                Button(action: onOpen) {
                    leadContent
                }
                .buttonStyle(.plain)
            } else {
                leadContent
            }

            Toggle("", isOn: Binding(
                get: { engine.settings.enabled },
                set: { on in engine.setEnabledFromUI(on) }
            ))
            .labelsHidden()
            .toggleStyle(.switch)
            #if os(macOS)
            .controlSize(.small)
            #endif
            .tint(CaptionChromePalette.fill)

            if let onOpen {
                Button(action: onOpen) {
                    Image(systemName: "chevron.right")
                        .font(.system(size: 11, weight: .semibold))
                        .foregroundStyle(YYColor.t3)
                        .frame(width: 16, height: 24)
                        .contentShape(.rect)
                }
                .buttonStyle(.plain)
            } else {
                Image(systemName: "chevron.right")
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundStyle(YYColor.t3)
            }
        }
        .padding(.horizontal, macCardStyle ? 12 : 4)
        .padding(.vertical, macCardStyle ? 10 : 8)
    }
}

// MARK: - Live 样张 Preview Card (macOS Right-Column Inspector & iOS Top Preview)

struct CaptionLivePreviewCard: View {
    /// iPhone pins the sample card above the scrolling settings and keeps the notes in the list.
    enum Part { case all, sample, notes }
    var part: Part = .all
    @State private var lightSceneOverride: Bool? = nil
    @State private var demoPlaying = true
    @Environment(\.colorScheme) private var scheme
    @AppStorage("appearance.tint") private var tintID = YYTint.byDefault.id
    private var engine: CaptionEngine { .shared }

    private var lightScene: Bool {
        lightSceneOverride ?? (scheme == .light)
    }

    var body: some View {
        let _ = engine.stateRevision
        let s = engine.settings
        let sample = engine.line.text.isEmpty
            ? CaptionEngine.sampleLine(for: s.style, index: engine.sampleIndex)
            : engine.line
        let json = engine.buildBridgeJSON(
            lightBg: lightScene,
            animateLine: false,
            previewMode: true,
            compact: false,
            overrideLine: sample
        )
        let cardSurface = lightScene
            ? Color.white
            : Color(red: 22 / 255, green: 23 / 255, blue: 26 / 255)
        let cardBorder = lightScene
            ? Color(red: 24 / 255, green: 24 / 255, blue: 27 / 255).opacity(0.08)
            : Color.white.opacity(0.09)
        let cardShape = RoundedRectangle(cornerRadius: 14, style: .continuous)

        VStack(alignment: .leading, spacing: 12) {
            if part != .notes {
            // Unified rounded sample card (preview canvas + attached bottom bar)
            VStack(spacing: 0) {
                ZStack {
                    previewBackdrop(light: lightScene)
                    CaptionWebCanvasView(
                        stateJSON: json,
                        playing: demoPlaying,
                        progress: 0.44,
                        lit: false,
                        altPeek: false,
                        demoLoop: demoPlaying
                    )
                    .padding(.horizontal, 10)
                    .padding(.vertical, 8)
                    .frame(maxWidth: s.style.isVertical ? 148 : .infinity, maxHeight: .infinity)
                    .background(cardSurface, in: cardShape)
                    .clipShape(cardShape)
                    .overlay(cardShape.strokeBorder(cardBorder, lineWidth: 1))
                    .shadow(
                        color: .black.opacity(lightScene ? 0.08 : 0.36),
                        radius: lightScene ? 8 : 10,
                        y: lightScene ? 3 : 4
                    )
                    .padding(10)
                    // 横排 ↔ 竖排 changes the canvas height; a fresh canvas lays the style out at
                    // the new size instead of rescaling the old layout.
                    .id(s.style.isVertical)
                }
                .frame(height: s.style.isVertical ? 236 : 164)

                Rectangle()
                    .fill(YYColor.line)
                    .frame(height: 0.5)

                HStack(spacing: 8) {
                    Button {
                        demoPlaying.toggle()
                    } label: {
                        Image(systemName: demoPlaying ? "pause.fill" : "play.fill")
                            .font(.system(size: 9.5, weight: .semibold))
                            .foregroundStyle(YYColor.t1)
                            .frame(width: 24, height: 24)
                            .background(YYColor.inset, in: .circle)
                    }
                    .buttonStyle(.plain)
                    .help(demoPlaying ? String(localized: "暂停样张") : String(localized: "播放样张"))

                    Button {
                        engine.cycleSampleLine(delta: 1)
                    } label: {
                        Text("换一句")
                            .font(.yy(size: 11, weight: .medium))
                            .foregroundStyle(YYColor.t2)
                            .padding(.horizontal, 4)
                            .padding(.vertical, 3)
                    }
                    .buttonStyle(.plain)

                    Spacer(minLength: 4)

                    Button {
                        withAnimation(YYMotion.quick) {
                            lightSceneOverride = !lightScene
                        }
                    } label: {
                        Text(lightScene ? String(localized: "日间桌面") : String(localized: "夜间桌面"))
                            .font(.yy(size: 11, weight: .medium))
                            .foregroundStyle(YYColor.t1)
                            .padding(.horizontal, 10)
                            .padding(.vertical, 4)
                            .background(YYColor.inset, in: .capsule)
                    }
                    .buttonStyle(.plain)
                }
                .padding(.horizontal, 10)
                .padding(.vertical, 8)
                .background(YYColor.card)
            }
            .clipShape(.rect(cornerRadius: 13))
            .overlay(
                RoundedRectangle(cornerRadius: 13)
                    .strokeBorder(YYColor.line, lineWidth: 0.5)
            )
            }

            if part != .sample {
            // Separate style craft note card
            VStack(alignment: .leading, spacing: 5) {
                HStack(alignment: .firstTextBaseline, spacing: 6) {
                    Text(s.style.displayName)
                        .font(.yy(size: 12.5, weight: .semibold))
                        .foregroundStyle(YYColor.t1)
                    Spacer(minLength: 4)
                    Text(s.style.shortTag)
                        .font(.yy(size: 10.5))
                        .foregroundStyle(YYColor.t3)
                }
                Text(s.style.craftNote)
                    .font(.yy(size: 11))
                    .lineSpacing(3)
                    .foregroundStyle(YYColor.t2)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .padding(12)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(YYColor.card, in: .rect(cornerRadius: 11))
            .overlay(
                RoundedRectangle(cornerRadius: 11)
                    .strokeBorder(YYColor.line, lineWidth: 0.5)
            )

            // Quiet text actions (authentic to Yuyue right inspector)
            VStack(alignment: .leading, spacing: 6) {
                Rectangle()
                    .fill(YYColor.line)
                    .frame(height: 0.5)
                    .padding(.bottom, 2)

                #if os(macOS)
                Button {
                    engine.toggleEnabledFromUI()
                } label: {
                    HStack(spacing: 4) {
                        Text(engine.shouldDisplayOverlay ? String(localized: "隐藏桌面浮窗") : String(localized: "在桌面查看完整大小"))
                            .foregroundStyle(YYColor.t1)
                        Image(systemName: engine.shouldDisplayOverlay ? "eye.slash" : "arrow.up.right")
                            .font(.system(size: 10, weight: .medium))
                            .foregroundStyle(YYColor.t3)
                    }
                    .font(.yy(size: 11.5, weight: .medium))
                }
                .buttonStyle(.plain)
                #elseif os(iOS)
                if IOSCaptionPiPController.shared.isSupported {
                    Button {
                        IOSCaptionPiPController.shared.togglePiP()
                    } label: {
                        HStack(spacing: 5) {
                            Image(systemName: "pip")
                                .font(.system(size: 11, weight: .medium))
                                .foregroundStyle(YYColor.t2)
                            Text(IOSCaptionPiPController.shared.isPiPActive ? String(localized: "关闭画中画悬浮窗") : String(localized: "开启画中画悬浮窗"))
                                .foregroundStyle(YYColor.t1)
                        }
                        .font(.yy(size: 11.5, weight: .medium))
                    }
                    .buttonStyle(.plain)
                }
                #endif

                Button {
                    engine.resetCurrentStyleDefaults()
                } label: {
                    Text("恢复本样式默认参数")
                        .font(.yy(size: 11.5, weight: .medium))
                        .foregroundStyle(YYColor.t2)
                }
                .buttonStyle(.plain)
            }
            }
        }
    }

    @ViewBuilder
    private func previewBackdrop(light: Bool) -> some View {
        if light {
            ZStack {
                LinearGradient(
                    colors: [
                        Color(red: 233 / 255, green: 238 / 255, blue: 244 / 255),
                        Color(red: 243 / 255, green: 245 / 255, blue: 248 / 255),
                    ],
                    startPoint: .topLeading,
                    endPoint: .bottomTrailing
                )
                RadialGradient(
                    colors: [Color(red: 190 / 255, green: 212 / 255, blue: 234 / 255).opacity(0.38), .clear],
                    center: .topLeading,
                    startRadius: 8,
                    endRadius: 180
                )
            }
        } else {
            ZStack {
                LinearGradient(
                    colors: [
                        Color(red: 19 / 255, green: 22 / 255, blue: 29 / 255),
                        Color(red: 26 / 255, green: 31 / 255, blue: 41 / 255),
                    ],
                    startPoint: .topLeading,
                    endPoint: .bottomTrailing
                )
                RadialGradient(
                    colors: [Color(red: 64 / 255, green: 96 / 255, blue: 132 / 255).opacity(0.28), .clear],
                    center: .topLeading,
                    startRadius: 8,
                    endRadius: 180
                )
            }
        }
    }
}

#if os(macOS)
/// Sticky Right-Column Inspector shown in `SettingsInspector` when `ListeningFocus.shared.captionOpen == true`.
struct MacCaptionSettingsInspector: View {
    @Environment(\.colorScheme) private var scheme
    @AppStorage("appearance.tint") private var tintID = YYTint.byDefault.id
    private var engine: CaptionEngine { .shared }

    var body: some View {
        let _ = engine.stateRevision
        let s = engine.settings
        VStack(alignment: .leading, spacing: 12) {
            HStack(alignment: .firstTextBaseline, spacing: 6) {
                Text("样张")
                    .font(.yy(size: 11.5, weight: .semibold))
                    .foregroundStyle(YYColor.t2)
                Spacer(minLength: 4)
                if engine.savedPulse {
                    HStack(spacing: 3) {
                        Image(systemName: "checkmark")
                            .font(.system(size: 9, weight: .bold))
                        Text("已保存")
                    }
                    .font(.yy(size: 10.5, weight: .medium))
                    .foregroundStyle(YYColor.ok)
                    .transition(.opacity)
                } else {
                    Text("\(s.style.displayName) · \(s.fontSize)px · \(s.rows == 1 ? String(localized: "单行") : String(localized: "双行"))")
                        .font(.yy(size: 10.5).monospacedDigit())
                        .foregroundStyle(YYColor.t3)
                        .lineLimit(1)
                }
            }

            CaptionLivePreviewCard()
        }
        .padding(.horizontal, 16)
        .padding(.top, 4)
        .padding(.bottom, 16)
        .animation(.easeOut(duration: 0.18), value: engine.savedPulse)
    }
}
#endif

// MARK: - 4-Tab Configuration Form (Matches Approved v3 Design on macOS & iOS)

private enum CaptionSettingsTab: String, CaseIterable, Hashable {
    case style
    case typography
    case behavior
    case presets

    var title: String {
        switch self {
        case .style: String(localized: "样式 (17)")
        case .typography: String(localized: "字形与光学")
        case .behavior: String(localized: "伴听与穿透")
        case .presets: String(localized: "预设与快捷键")
        }
    }
}

struct CaptionSettingsSections: View {
    var isMac: Bool
    @State private var tab: CaptionSettingsTab = .style
    @Namespace private var tabSpace
    @Environment(\.colorScheme) private var scheme
    @AppStorage("appearance.tint") private var tintID = YYTint.byDefault.id
    private var engine: CaptionEngine { .shared }
    #if os(macOS)
    @State private var fontRow = FontRow.ids()
    @State private var fontBookOpen = false
    #endif

    private var accent: Color { CaptionChromePalette.accent(scheme) }

    var body: some View {
        let _ = engine.stateRevision
        let s = engine.settings
        VStack(alignment: .leading, spacing: 14) {
            // 4-Tab Segmented Switcher + Quick Desktop Preview Link
            HStack(spacing: 10) {
                #if os(macOS)
                if isMac {
                    macTabSegments
                } else {
                    YYSegments(
                        items: CaptionSettingsTab.allCases.map { ($0, $0.title) },
                        selection: $tab,
                        small: true
                    )
                    .frame(maxWidth: .infinity)
                }
                #else
                YYSegments(
                    items: CaptionSettingsTab.allCases.map { ($0, $0.title) },
                    selection: $tab,
                    small: true
                )
                .frame(maxWidth: .infinity)
                #endif

                #if os(macOS)
                Spacer(minLength: 6)
                Button {
                    engine.toggleEnabledFromUI()
                } label: {
                    HStack(spacing: 4) {
                        Text(engine.shouldDisplayOverlay ? String(localized: "隐藏浮窗") : String(localized: "去桌面试拖"))
                        Image(systemName: engine.shouldDisplayOverlay ? "eye.slash" : "arrow.up.right")
                            .font(.system(size: 9.5, weight: .medium))
                            .foregroundStyle(YYColor.t2)
                    }
                    .fixedSize()
                }
                .buttonStyle(YYButtonStyle(kind: .raised, size: .small, height: 24))
                #endif
            }

            switch tab {
            case .style:
                styleTabContent(s)
            case .typography:
                typographyTabContent(s)
            case .behavior:
                behaviorTabContent(s)
            case .presets:
                presetsTabContent(s)
            }
        }
        #if os(macOS)
        .sheet(isPresented: $fontBookOpen) {
            FontBook(
                choose: { id in
                    FontRow.add(id)
                    fontRow = FontRow.ids()
                    FontShelf.shared.ensure(id)
                    engine.updateSettings { $0.fontId = id }
                },
                current: engine.settings.fontId
            )
            .paperWindow()
        }
        .onReceive(NotificationCenter.default.publisher(for: FontRow.changed)) { _ in
            fontRow = FontRow.ids()
        }
        #endif
    }

    // MARK: - Tab 1: 样式 (17) + 当前样式专属微调

    @ViewBuilder
    private func styleTabContent(_ s: CaptionSettings) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            sectionHeader(String(localized: "播放样式"), note: String(localized: "完整保留 17 款书词特效，右侧样张实时预览"))
            plainCard {
                CaptionStylePicker(columns: 4)
                    .padding(12)
            }

            sectionHeader(String(localized: "当前样式微调"), note: "\(s.style.displayName) · \(s.style.shortTag)")
            dividedCard {
                styleTweaksRows(for: s.style)
            }
        }
    }

    // MARK: - Tab 2: 字形与光学

    @ViewBuilder
    private func typographyTabContent(_ s: CaptionSettings) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(alignment: .firstTextBaseline) {
                sectionHeader(
                    String(localized: "书词字体"),
                    note: isMac ? String(localized: "单行永字选卡 + 点「更多字体」开字样册") : nil
                )
                Spacer(minLength: 8)
                #if os(macOS)
                Button {
                    fontBookOpen = true
                } label: {
                    HStack(spacing: 3) {
                        Text("打开字样册")
                            .foregroundStyle(YYColor.t2)
                        Image(systemName: "arrow.up.right")
                            .font(.system(size: 9.5, weight: .medium))
                            .foregroundStyle(YYColor.t3)
                    }
                    .font(.yy(size: 11, weight: .medium))
                }
                .buttonStyle(.plain)
                #endif
            }

            plainCard {
                fontPickerSection(selectedId: s.fontId)
                    .padding(12)
            }

            sectionHeader(String(localized: "字号与排印"), note: nil)
            dividedCard {
                captionRow(
                    String(localized: "主行字号"),
                    stackWhenNarrow: true
                ) {
                    sliderControl(
                        value: Binding(
                            get: { Double(engine.settings.fontSize) },
                            set: { v in engine.updateSettings { $0.fontSize = UInt16(v.rounded()) } }
                        ),
                        range: 14 ... 56,
                        step: 1,
                        valueText: "\(s.fontSize) px"
                    )
                }

                captionRow(
                    String(localized: "字重"),
                    detail: String(localized: "自动遵循各样式最佳视觉权重"),
                    stackWhenNarrow: true
                ) {
                    YYSegments(
                        items: [
                            (CaptionWeightMode.auto, String(localized: "自动")),
                            (.regular, String(localized: "常规")),
                            (.medium, String(localized: "中等")),
                            (.semibold, String(localized: "半粗")),
                            (.bold, String(localized: "粗体")),
                        ],
                        selection: Binding(
                            get: { engine.settings.weightMode },
                            set: { v in engine.updateSettings { $0.weightMode = v } }
                        ),
                        small: true
                    )
                    .frame(width: isMac ? 248 : 260)
                }

                captionRow(String(localized: "字距"), stackWhenNarrow: true) {
                    sliderControl(
                        value: Binding(
                            get: { Double(engine.settings.tracking) },
                            set: { v in engine.updateSettings { $0.tracking = Int16(v.rounded()) } }
                        ),
                        range: -4 ... 24,
                        step: 1,
                        valueText: trackingLabel(s.tracking)
                    )
                }

                if isMac && !s.style.isVertical {
                    captionRow(
                        String(localized: "书词宽度"),
                        detail: String(localized: "亦可在桌面直接拖拽左右边缘调宽"),
                        stackWhenNarrow: true
                    ) {
                        sliderControl(
                            value: Binding(
                                get: { Double(engine.settings.widthPx) },
                                set: { v in engine.updateSettings { $0.widthPx = UInt16(v.rounded()) } }
                            ),
                            range: 556 ... 860,
                            step: 10,
                            valueText: "\(s.widthPx) px"
                        )
                    }
                }
            }

            sectionHeader(String(localized: "双行与光学反差"), note: nil)
            dividedCard {
                captionRow(String(localized: "显示行数")) {
                    YYSegments(
                        items: [(1, String(localized: "单行")), (2, String(localized: "双行"))],
                        selection: Binding(
                            get: { Int(engine.settings.rows) },
                            set: { v in engine.updateSettings { $0.rows = UInt8(v) } }
                        ),
                        small: true
                    )
                    .frame(width: 112)
                }

                if s.rows >= 2 {
                    captionRow(
                        String(localized: "副行内容"),
                        detail: String(localized: "「智能」优先展示外文译文，无译文时预告下句"),
                        stackWhenNarrow: true
                    ) {
                        YYSegments(
                            items: [
                                (CaptionSubMode.auto, String(localized: "智能")),
                                (.translation, String(localized: "译文")),
                                (.nextLine, String(localized: "下句")),
                                (.meta, String(localized: "出处")),
                            ],
                            selection: Binding(
                                get: { engine.settings.subMode },
                                set: { v in engine.updateSettings { $0.subMode = v } }
                            ),
                            small: true
                        )
                        .frame(width: isMac ? 210 : 240)
                    }
                }

                captionRow(String(localized: "未读文字淡化"), stackWhenNarrow: true) {
                    sliderControl(
                        value: Binding(
                            get: { Double(engine.settings.unreadOpacity) },
                            set: { v in engine.updateSettings { $0.unreadOpacity = UInt8(v.rounded()) } }
                        ),
                        range: 15 ... 88,
                        step: 1,
                        valueText: "\(s.unreadOpacity)%"
                    )
                }

                captionRow(
                    String(localized: "高亮色"),
                    detail: String(localized: "默认跟随各样式专属配色，也可手动统一高亮色"),
                    stackWhenNarrow: true
                ) {
                    accentSwatchRow(currentHex: s.accentHex)
                }
            }
        }
    }

    // MARK: - Tab 3: 伴听与穿透

    @ViewBuilder
    private func behaviorTabContent(_ s: CaptionSettings) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            sectionHeader(String(localized: "唤起时机"), note: String(localized: "看书不重影，切出即伴听"))
            dividedCard {
                captionRow(
                    String(localized: "何时浮现桌面书词"),
                    detail: String(localized: "默认切离阅读窗后自动出现，回到书页自动让路"),
                    stackWhenNarrow: true
                ) {
                    YYSegments(
                        items: [
                            (CaptionTriggerMode.whenReaderBackground, String(localized: "切出阅读窗")),
                            (.alwaysWhilePlaying, String(localized: "始终显示")),
                            (.manualOnly, String(localized: "仅手动")),
                        ],
                        selection: Binding(
                            get: { engine.settings.triggerMode },
                            set: { v in engine.updateSettings { $0.triggerMode = v } }
                        ),
                        small: true
                    )
                    .frame(width: isMac ? 234 : 260)
                }

                captionRow(
                    String(localized: "暂停朗读 8 秒后静默淡隐"),
                    detail: String(localized: "避免暂停后文字停留在其他窗口上；恢复播放自动重现")
                ) {
                    captionSwitch(Binding(
                        get: { engine.settings.hideOnPause },
                        set: { v in engine.updateSettings { $0.hideOnPause = v } }
                    ))
                }

                if isMac {
                    captionRow(
                        String(localized: "跨桌面空间与全屏应用置顶"),
                        detail: String(localized: "切到全屏文稿或视频时依然安静陪伴，且不抢焦点")
                    ) {
                        captionSwitch(Binding(
                            get: { engine.settings.allSpaces },
                            set: { v in engine.updateSettings { $0.allSpaces = v } }
                        ))
                    }
                }
            }

            if isMac {
                sectionHeader(String(localized: "防打扰与点击穿透"), note: nil)
                dividedCard {
                    captionRow(
                        String(localized: "锁定鼠标穿透"),
                        detail: String(localized: "点击与滚轮直接透传至底层软件，按 ⌥⇧L 随时解锁")
                    ) {
                        captionSwitch(Binding(
                            get: { engine.locked },
                            set: { v in engine.locked = v }
                        ))
                    }

                    captionRow(
                        String(localized: "穿透时鼠标经过自动淡隐避让"),
                        detail: String(localized: "光标掠过书词区域时柔和退至 16%，绝不遮挡正文")
                    ) {
                        captionSwitch(Binding(
                            get: { engine.settings.cursorDodge },
                            set: { v in engine.updateSettings { $0.cursorDodge = v } }
                        ))
                    }

                    captionRow(String(localized: "双击书词（未锁定时）"), stackWhenNarrow: true) {
                        YYSegments(
                            items: [
                                (CaptionDoubleClickAction.jumpToBook, String(localized: "回原书")),
                                (.markHeard, String(localized: "金句划线")),
                                (.playPause, String(localized: "播/停")),
                            ],
                            selection: Binding(
                                get: { engine.settings.doubleClick },
                                set: { v in engine.updateSettings { $0.doubleClick = v } }
                            ),
                            small: true
                        )
                        .frame(width: 204)
                    }
                }
            }

            sectionHeader(String(localized: "适用音源"), note: nil)
            dividedCard {
                captionRow(
                    String(localized: "电子书朗读与分角色声剧"),
                    detail: String(localized: "支持句长推进、角色头像与逐句模式")
                ) {
                    captionSwitch(Binding(
                        get: { engine.settings.sourceBook },
                        set: { v in engine.updateSettings { $0.sourceBook = v } }
                    ))
                }

                captionRow(String(localized: "有声书（对齐原文时间轴）")) {
                    captionSwitch(Binding(
                        get: { engine.settings.sourceAudiobook },
                        set: { v in engine.updateSettings { $0.sourceAudiobook = v } }
                    ))
                }

                captionRow(String(localized: "播客（词级字幕）")) {
                    captionSwitch(Binding(
                        get: { engine.settings.sourcePodcast },
                        set: { v in engine.updateSettings { $0.sourcePodcast = v } }
                    ))
                }

                captionRow(String(localized: "PDF 朗读")) {
                    captionSwitch(Binding(
                        get: { engine.settings.sourcePdf },
                        set: { v in engine.updateSettings { $0.sourcePdf = v } }
                    ))
                }
            }
        }
    }

    // MARK: - Tab 4: 预设与快捷键

    @ViewBuilder
    private func presetsTabContent(_ s: CaptionSettings) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            sectionHeader(String(localized: "书斋场景预设"), note: String(localized: "一键组合样式、行数与穿透策略"))
            plainCard {
                LazyVGrid(
                    columns: [GridItem(.flexible(), spacing: 8), GridItem(.flexible(), spacing: 8)],
                    spacing: 8
                ) {
                    ForEach(CaptionPreset.all) { preset in
                        Button {
                            engine.applyPreset(preset)
                        } label: {
                            VStack(alignment: .leading, spacing: 4) {
                                Text(preset.name)
                                    .font(.yy(size: 12.5, weight: .semibold))
                                    .foregroundStyle(YYColor.t1)
                                Text(preset.subtitle)
                                    .font(.yy(size: 11))
                                    .lineSpacing(2)
                                    .foregroundStyle(YYColor.t3)
                                    .fixedSize(horizontal: false, vertical: true)
                            }
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .padding(.horizontal, 12)
                            .padding(.vertical, 10)
                            .background(YYColor.bg, in: .rect(cornerRadius: 10))
                            .overlay(
                                RoundedRectangle(cornerRadius: 10)
                                    .strokeBorder(YYColor.line, lineWidth: 0.5)
                            )
                        }
                        .buttonStyle(.plain)
                    }
                }
                .padding(12)
            }

            if isMac {
                sectionHeader(String(localized: "全局快捷键"), note: String(localized: "在任何应用前台均可触发"))
                dividedCard {
                    shortcutRow(String(localized: "显示 / 隐藏桌面书词"), keys: "⌥ ⇧ D")
                    shortcutRow(String(localized: "锁定 / 解锁鼠标穿透"), keys: "⌥ ⇧ L")
                    shortcutRow(
                        String(localized: "一键金句划线当前句"),
                        detail: String(localized: "不切回语阅，直接存入本书笔记"),
                        keys: "⌥ ⇧ M"
                    )
                    shortcutRow(String(localized: "跳回原书定位当前句"), keys: "⌥ ⇧ B")
                    shortcutRow(String(localized: "按住临时清晰查看译文"), keys: String(localized: "按住 ⌥"))
                }
            }
        }
    }

    // MARK: - Complete Per-Style Tweaks (All 17 Styles, Native Full-Width Rows)

    @ViewBuilder
    private func styleTweaksRows(for style: CaptionStyleId) -> some View {
        let params = engine.styleParamsDict()
        switch style {
        case .classic:
            let curPal = (params["palette"] as? String) ?? "jade"
            captionRow(
                String(localized: "渐变配色"),
                detail: String(localized: "内置 5 套经典双色渐层"),
                stackWhenNarrow: true
            ) {
                HStack(spacing: 5) {
                    ForEach([
                        ("jade", String(localized: "清翠"), "#10B981"),
                        ("sky", String(localized: "天际"), "#38BDF8"),
                        ("sunset", String(localized: "落日"), "#F59E0B"),
                        ("sakura", String(localized: "樱雾"), "#FB7185"),
                        ("frost", String(localized: "霜白"), "#CBD5E1"),
                    ], id: \.0) { key, label, dotHex in
                        let on = curPal == key
                        Button {
                            engine.updateStyleParam("palette", value: key)
                        } label: {
                            HStack(spacing: 4) {
                                Circle()
                                    .fill(Color(hexCaption: dotHex))
                                    .frame(width: 7, height: 7)
                                Text(label)
                                    .font(.yy(size: 11, weight: on ? .semibold : .regular))
                                    .foregroundStyle(on ? YYColor.t1 : YYColor.t2)
                            }
                            .padding(.horizontal, 8)
                            .padding(.vertical, 4)
                            .background(on ? YYColor.card : YYColor.inset, in: .rect(cornerRadius: 7))
                            .overlay(
                                RoundedRectangle(cornerRadius: 7)
                                    .strokeBorder(on ? accent.opacity(0.65) : YYColor.line, lineWidth: on ? 1 : 0.5)
                            )
                        }
                        .buttonStyle(.plain)
                    }
                }
            }
            boolParamRow("staggered", defaultOn: false, title: String(localized: "左右错落双行"), detail: String(localized: "经典左起右落接力排版"), params: params)

        case .glow:
            boolParamRow("floatLift", defaultOn: true, title: String(localized: "当前字呼吸上浮"), detail: String(localized: "读到的字轻抬并泛起柔晕"), params: params)

        case .depth:
            boolParamRow("depthBlur", defaultOn: true, title: String(localized: "前后句景深柔焦"), detail: String(localized: "上句与下句自然失焦，焦点停在当前句"), params: params)
            boolParamRow("centered", defaultOn: false, title: String(localized: "居中对齐"), detail: String(localized: "关闭时保持书页左侧齐头"), params: params)

        case .stagger:
            boolParamRow("beam", defaultOn: true, title: String(localized: "底部流光进度线"), detail: String(localized: "随当前句朗读进度平滑划过"), params: params)
            boolParamRow("softStandby", defaultOn: true, title: String(localized: "待读行轻雾柔和"), detail: String(localized: "降低次行视觉干扰"), params: params)

        case .quote:
            boolParamRow("mistReveal", defaultOn: true, title: String(localized: "未读字薄雾凝实"), detail: String(localized: "随朗读逐字从柔焦中显影"), params: params)
            boolParamRow("eyebrow", defaultOn: true, title: String(localized: "顶部书名与角色眉标"), detail: String(localized: "显示书名与当前说话人"), params: params)

        case .cinema:
            boolParamRow("filmStamp", defaultOn: true, title: String(localized: "胶卷复古时间戳"), detail: String(localized: "显示年份、进度时间与章节号"), params: params)
            boolParamRow("warmTint", defaultOn: true, title: String(localized: "胶片微暖象牙字色"), detail: String(localized: "关闭时恢复纯白 / 纯墨字色"), params: params)

        case .typewriter:
            boolParamRow("stamp", defaultOn: true, title: String(localized: "顶部等宽章节印戳"), detail: String(localized: "显示书名、说话人与时间"), params: params)
            boolParamRow("paperSlip", defaultOn: false, title: String(localized: "半透明素宣 / 松烟底衬"), detail: String(localized: "无暖黄偏色的中性柔和托底"), params: params)

        case .marker:
            boolParamRow("underlineOnly", defaultOn: false, title: String(localized: "改为底线划读模式"), detail: String(localized: "关闭时为柔和淡彩荧光笔底色"), params: params)

        case .wave:
            let curBars = (params["bars"] as? Int) ?? Int((params["bars"] as? Double) ?? 28)
            captionRow(String(localized: "声纹柱数量"), detail: String(localized: "控制底部律动声波轨数")) {
                YYSegments(
                    items: [(16, String(localized: "16 轨")), (22, String(localized: "22 轨")), (28, String(localized: "28 轨"))],
                    selection: Binding(
                        get: { [16, 22, 28].contains(curBars) ? curBars : 28 },
                        set: { engine.updateStyleParam("bars", value: $0) }
                    ),
                    small: true
                )
                .frame(width: 174)
            }

        case .swiss:
            boolParamRow("indexTag", defaultOn: true, title: String(localized: "句序编号眉标"), detail: String(localized: "左上显示 01 / 04 与书名"), params: params)

        case .matrix:
            boolParamRow("ledDot", defaultOn: true, title: String(localized: "状态指示点与时间读数"), detail: String(localized: "极简工业状态点"), params: params)
            boolParamRow("pixelBar", defaultOn: true, title: String(localized: "像素分段进度点阵"), detail: String(localized: "底部极简分段点阵进度条"), params: params)

        case .mist:
            let fog = (params["fogAmount"] as? Double) ?? 3.4
            captionRow(String(localized: "破雾模糊强度"), stackWhenNarrow: true) {
                sliderControl(
                    value: Binding(
                        get: { fog },
                        set: { engine.updateStyleParam("fogAmount", value: ($0 * 10).rounded() / 10) }
                    ),
                    range: 1.2 ... 5.5,
                    step: 0.2,
                    valueText: String(format: "%.1f px", fog)
                )
            }

        case .verse:
            boolParamRow("ornament", defaultOn: true, title: String(localized: "微光原点与渐隐细线"), detail: String(localized: "诗集式上下留白饰线"), params: params)

        case .ink:
            let glow = (params["glow"] as? Double) ?? Double((params["glow"] as? Int) ?? 16)
            boolParamRow("progressThread", defaultOn: true, title: String(localized: "底部极细流光丝"), detail: String(localized: "随声音推进的细丝进度"), params: params)
            captionRow(String(localized: "柔光半径"), stackWhenNarrow: true) {
                sliderControl(
                    value: Binding(
                        get: { glow },
                        set: { engine.updateStyleParam("glow", value: Int($0.rounded())) }
                    ),
                    range: 6 ... 28,
                    step: 2,
                    valueText: "\(Int(glow.rounded())) px"
                )
            }

        case .prism:
            boolParamRow("blurPeek", defaultOn: true, title: String(localized: "译文默认柔焦磨耳"), detail: String(localized: "鼠标悬停或按住 ⌥ 键瞬间清晰对照"), params: params)
            boolParamRow("slantSub", defaultOn: true, title: String(localized: "译文斜体区分"), detail: String(localized: "增强原文与译文视觉层级"), params: params)

        case .stage:
            boolParamRow("waveform", defaultOn: true, title: String(localized: "角色实时 4 轨声纹"), detail: String(localized: "说话人姓名旁跳动音频声纹"), params: params)
            boolParamRow("shimmer", defaultOn: true, title: String(localized: "气泡玻璃微光扫掠"), detail: String(localized: "激活气泡表面轻柔高光流动"), params: params)

        case .margin:
            let dock = (params["dockSide"] as? String) ?? "right"
            captionRow(
                String(localized: "贴边方向"),
                detail: String(localized: "贴于屏幕左 / 右侧留白区")
            ) {
                YYSegments(
                    items: [("left", String(localized: "贴左屏边")), ("right", String(localized: "贴右屏边"))],
                    selection: Binding(
                        get: { dock == "left" ? "left" : "right" },
                        set: { side in
                            engine.updateStyleParam("dockSide", value: side)
                            engine.xRatio = side == "left" ? 0.03 : 0.97
                            engine.yRatio = 0.5
                        }
                    ),
                    small: true
                )
                .frame(width: 156)
            }
            boolParamRow("metaTag", defaultOn: true, title: String(localized: "竖排书签角标"), detail: String(localized: "顶部显示角色 / 章节竖排小标"), params: params)
            boolParamRow("progressThread", defaultOn: true, title: String(localized: "侧边竖向进度光丝"), detail: String(localized: "沿屏边垂直生长的流光细丝"), params: params)
        }
    }

    private func boolParamRow(_ key: String, defaultOn: Bool, title: String, detail: String, params: [String: Any]) -> some View {
        let cur = (params[key] as? Bool) ?? defaultOn
        return captionRow(title, detail: detail) {
            captionSwitch(Binding(
                get: { cur },
                set: { engine.updateStyleParam(key, value: $0) }
            ))
        }
    }

    // MARK: - Native Font Picker Reuse (单行 永 字卡 + 扇形 更多字体 → 字样册)

    @ViewBuilder
    private func fontPickerSection(selectedId: String) -> some View {
        #if os(macOS)
        let builtIn = ["system", "serif", "kai"]
        let extra = fontRow.filter { !builtIn.contains($0) && $0 != "publisher" }
        let shownIds = builtIn + (extra.contains(selectedId) || builtIn.contains(selectedId) ? extra : extra + [selectedId])
        let cols = Array(repeating: GridItem(.flexible(), spacing: 8), count: 5)
        LazyVGrid(columns: cols, spacing: 8) {
            ForEach(shownIds, id: \.self) { id in
                FontTile(
                    id: id,
                    selected: selectedId == id,
                    pick: {
                        FontShelf.shared.ensure(id)
                        engine.updateSettings { $0.fontId = id }
                    },
                    remove: builtIn.contains(id) ? nil : {
                        FontRow.remove(id)
                        fontRow = FontRow.ids()
                        if selectedId == id {
                            engine.updateSettings { $0.fontId = "system" }
                        }
                    }
                )
            }
            MoreFontsTile(open: { fontBookOpen = true })
        }
        #elseif os(iOS)
        PhoneFontTiles(
            selected: selectedId,
            titled: false,
            title: String(localized: "书词字体"),
            fallbackID: "system",
            strip: true
        ) { id in
            FontShelf.shared.ensure(id)
            engine.updateSettings { $0.fontId = id }
        }
        #endif
    }

    // MARK: - Shared Native Card & Row Primitives

    #if os(macOS)
    /// Compact desktop segmented bar aligned with `BookSegments` in `设置 → 朗读` (`23pt` pill, `27pt` track).
    private var macTabSegments: some View {
        HStack(spacing: 0) {
            ForEach(CaptionSettingsTab.allCases, id: \.self) { item in
                let on = tab == item
                Button {
                    withAnimation(YYMotion.layout) { tab = item }
                } label: {
                    Text(item.title)
                        .font(.yy(size: 11.5, weight: on ? .medium : .regular))
                        .foregroundStyle(on ? YYColor.t1 : YYColor.t2)
                        .lineLimit(1)
                        .minimumScaleFactor(0.85)
                        .padding(.horizontal, 10)
                        .frame(height: 23)
                        .background {
                            if on {
                                RoundedRectangle(cornerRadius: 6)
                                    .fill(YYColor.card)
                                    .shadow(color: .black.opacity(0.08), radius: 1, y: 1)
                                    .matchedGeometryEffect(id: "captionTab", in: tabSpace)
                            }
                        }
                        .contentShape(.rect)
                }
                .buttonStyle(.plain)
                .accessibilityLabel(item.title)
                .accessibilityAddTraits(on ? .isSelected : [])
            }
        }
        .padding(2)
        .background(YYColor.inset, in: .rect(cornerRadius: 8))
        .fixedSize(horizontal: true, vertical: true)
    }
    #endif

    private func sectionHeader(_ title: String, note: String?) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            Text(title)
                .font(.yy(size: 11.5, weight: .semibold))
                .foregroundStyle(YYColor.t2)
            if let note {
                Text(note)
                    .font(.yy(size: 10.5))
                    .foregroundStyle(YYColor.t3)
                    .lineLimit(1)
            }
        }
        .padding(.leading, 4)
        .padding(.top, 2)
        .padding(.bottom, -4)
    }

    private func plainCard<Content: View>(@ViewBuilder content: () -> Content) -> some View {
        content()
            .background(YYColor.card, in: .rect(cornerRadius: 12))
            .overlay(
                RoundedRectangle(cornerRadius: 12)
                    .strokeBorder(scheme == .dark ? Color.white.opacity(0.06) : YYColor.line, lineWidth: 0.5)
            )
            .shadow(color: scheme == .dark ? .clear : Color.black.opacity(0.03), radius: 2, y: 1)
    }

    private func dividedCard<Content: View>(@ViewBuilder content: () -> Content) -> some View {
        YYDividedVStack(inset: 16) { content() }
            .background(YYColor.card, in: .rect(cornerRadius: 12))
            .overlay(
                RoundedRectangle(cornerRadius: 12)
                    .strokeBorder(scheme == .dark ? Color.white.opacity(0.06) : YYColor.line, lineWidth: 0.5)
            )
            .shadow(color: scheme == .dark ? .clear : Color.black.opacity(0.03), radius: 2, y: 1)
    }

    private func captionRow<Trailing: View>(
        _ title: String,
        detail: String? = nil,
        stackWhenNarrow: Bool = false,
        @ViewBuilder trailing: () -> Trailing
    ) -> some View {
        let header = VStack(alignment: .leading, spacing: 2) {
            Text(title)
                .font(.yy(size: 12.5, weight: .medium))
                .foregroundStyle(YYColor.t1)
                .fixedSize(horizontal: false, vertical: true)
            if let detail {
                Text(detail)
                    .font(.yy(size: 10.5))
                    .lineSpacing(2)
                    .foregroundStyle(YYColor.t3)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }

        let horizontal = HStack(alignment: .center, spacing: 0) {
            header
            Spacer(minLength: 14)
            trailing()
        }

        let vertical = VStack(alignment: .leading, spacing: 8) {
            header.frame(maxWidth: .infinity, alignment: .leading)
            trailing()
        }

        return Group {
            if stackWhenNarrow {
                ViewThatFits(in: .horizontal) {
                    horizontal
                    vertical
                }
            } else {
                horizontal
            }
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 10)
        .frame(minHeight: 44)
    }

    private func captionSwitch(_ binding: Binding<Bool>) -> some View {
        Toggle("", isOn: binding)
            .labelsHidden()
            .toggleStyle(.switch)
            #if os(macOS)
            .controlSize(.small)
            #endif
            .tint(CaptionChromePalette.fill)
    }

    private func sliderControl(
        value: Binding<Double>,
        range: ClosedRange<Double>,
        step: Double,
        valueText: String
    ) -> some View {
        HStack(spacing: 10) {
            Slider(value: value, in: range, step: step)
                .frame(width: isMac ? 156 : 148)
                .tint(CaptionChromePalette.fill)
            Text(valueText)
                .font(.yy(size: 11.5).monospacedDigit())
                .foregroundStyle(YYColor.t2)
                .frame(width: 48, alignment: .trailing)
        }
    }

    private func trackingLabel(_ tracking: Int16) -> String {
        if tracking == 2 || tracking == 0 { return String(localized: "标准") }
        return tracking > 0 ? "+\(tracking)" : "\(tracking)"
    }

    private func accentSwatchRow(currentHex: String) -> some View {
        HStack(spacing: 7) {
            ForEach(CaptionChromePalette.literaryAccents, id: \.hex) { item in
                let selected = currentHex.uppercased() == item.hex.uppercased()
                Button {
                    engine.updateSettings { $0.accentHex = item.hex }
                } label: {
                    if item.hex.isEmpty {
                        ZStack {
                            Circle()
                                .fill(
                                    AngularGradient(
                                        colors: [
                                            Color(hexCaption: "#31C27C"),
                                            Color(hexCaption: "#5B9BD5"),
                                            Color(hexCaption: "#F3C969"),
                                            Color(hexCaption: "#E16B7D"),
                                            Color(hexCaption: "#31C27C"),
                                        ],
                                        center: .center
                                    )
                                )
                                .frame(width: 19, height: 19)
                            Circle()
                                .fill(YYColor.card)
                                .frame(width: 9, height: 9)
                        }
                        .padding(2)
                        .overlay(
                            Circle()
                                .strokeBorder(selected ? accent : Color.clear, lineWidth: 1.75)
                        )
                    } else {
                        Circle()
                            .fill(Color(hexCaption: item.hex))
                            .frame(width: 19, height: 19)
                            .overlay(
                                Circle()
                                    .strokeBorder(Color.black.opacity(0.12), lineWidth: 0.5)
                            )
                            .padding(2)
                            .overlay(
                                Circle()
                                    .strokeBorder(selected ? accent : Color.clear, lineWidth: 1.75)
                            )
                    }
                }
                .buttonStyle(.plain)
                .help(item.name)
            }
        }
    }

    private func shortcutRow(_ label: String, detail: String? = nil, keys: String) -> some View {
        captionRow(label, detail: detail) {
            Text(keys)
                .font(.yy(size: 11, weight: .medium).monospaced())
                .foregroundStyle(YYColor.t2)
                .padding(.horizontal, 8)
                .padding(.vertical, 3)
                .background(YYColor.bg, in: .rect(cornerRadius: 6))
                .overlay(
                    RoundedRectangle(cornerRadius: 6)
                        .strokeBorder(YYColor.line, lineWidth: 0.5)
                )
        }
    }
}

#if os(iOS)
/// Full iOS push destination inside `设置 → 朗读 → 桌面书词`.
struct PhoneCaptionSettingsPage: View {
    var body: some View {
        // The sample stays on screen while the styles below scroll, so picking 竖排 shows at once.
        YYPage {
            CaptionLivePreviewCard(part: .notes)
                .padding(.top, 10)
            CaptionSettingsSections(isMac: false)
        }
        .safeAreaInset(edge: .top, spacing: 0) {
            CaptionLivePreviewCard(part: .sample)
                .padding(.horizontal, 16)
                .padding(.vertical, 8)
                .background(YYColor.bg)
        }
        .navigationTitle("桌面书词")
        .navigationBarTitleDisplayMode(.inline)
    }
}
#endif

// MARK: - Helpers

extension Color {
    init(hexCaption: String) {
        let clean = hexCaption.trimmingCharacters(in: CharacterSet(charactersIn: "#"))
        var val: UInt64 = 0
        Scanner(string: clean).scanHexInt64(&val)
        let r = Double((val >> 16) & 0xFF) / 255.0
        let g = Double((val >> 8) & 0xFF) / 255.0
        let b = Double(val & 0xFF) / 255.0
        self.init(red: r, green: g, blue: b)
    }
}

// MARK: - Shared style picker (书词弹窗 + 设置页)

/// All the styles in one grid, 竖笺 last like any other card. The popup on the desktop
/// caption and the settings page both use this, so a style card only ever has one look.
struct CaptionStylePicker: View {
    var columns: Int = 4
    private var engine: CaptionEngine { .shared }

    var body: some View {
        let _ = engine.stateRevision
        let selected = engine.settings.style
        LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 6), count: columns), spacing: 6) {
            ForEach(CaptionStyleId.allOrdered, id: \.self) { style in
                CaptionStyleCard(style: style, selected: style == selected) {
                    engine.updateSettings { $0.style = style }
                }
            }
        }
    }
}

/// One style tile: name + signature dot, short tag below. Selected = the app tint, 1.5pt.
struct CaptionStyleCard: View {
    let style: CaptionStyleId
    let selected: Bool
    let action: () -> Void
    @AppStorage("appearance.tint") private var tintID = YYTint.byDefault.id
    private var accent: Color { (YYTint.all.first { $0.id == tintID } ?? .byDefault).accent }

    var body: some View {
        Button(action: action) {
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 4) {
                    Text(style.displayName)
                        .font(.yy(size: 12, weight: selected ? .semibold : .medium))
                        .foregroundStyle(YYColor.t1)
                        .lineLimit(1)
                    Spacer(minLength: 2)
                    Circle()
                        .fill(Color(hexCaption: style.signatureHex))
                        .frame(width: 6, height: 6)
                }
                Text(style.shortTag)
                    .font(.yy(size: 10))
                    .foregroundStyle(YYColor.t3)
                    .lineLimit(1)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.horizontal, 9)
            .padding(.vertical, 7)
            // Flat: a soft fill, no shadow and no hairline. Selected is the tint's 1.5pt stroke.
            .background(selected ? accent.opacity(0.06) : YYColor.inset, in: .rect(cornerRadius: 10))
            .overlay {
                if selected {
                    RoundedRectangle(cornerRadius: 10).strokeBorder(accent, lineWidth: 1.5)
                }
            }
            .contentShape(.rect(cornerRadius: 10))
            .animation(.easeOut(duration: 0.15), value: selected)
        }
        .buttonStyle(.plain)
    }
}
