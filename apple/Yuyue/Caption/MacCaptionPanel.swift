#if os(macOS)
import AppKit
import SwiftUI
import YuyueCore

@MainActor
private func openCaptionSettingsWindow() {
    CaptionEngine.shared.openCaptionSettings()
}

// MARK: - Borderless Non-Activating Transparent Floating Panel

private final class FloatingCaptionPanel: NSPanel {
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }

    init(contentRect: NSRect) {
        super.init(
            contentRect: contentRect,
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        level = .floating
        isOpaque = false
        backgroundColor = .clear
        hasShadow = false
        hidesOnDeactivate = false
        isMovable = false
        isFloatingPanel = true
        isReleasedWhenClosed = false
        ignoresMouseEvents = false
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
    }
}

/// Plain container `NSView` wrapping `NSHostingView` so AppKit never triggers
/// `NSHostingView.updateAnimatedWindowSize(_:)` recursion on the borderless `NSPanel`,
/// and so all transparent shadow padding / Quick Sheet headroom passes clicks straight through.
private final class CaptionPanelContainerView: NSView {
    weak var controller: MacCaptionPanelController?
    weak var engine: CaptionEngine?

    override func hitTest(_ point: NSPoint) -> NSView? {
        guard let controller, let engine else { return super.hitTest(point) }
        if engine.locked { return nil }
        if !controller.quickSheetOpen {
            let cardSize = MacCaptionPanelController.cardSize(for: engine.settings, showCover: engine.showCover)
            let resizeMargin: CGFloat = engine.settings.style.isVertical ? 0 : 14
            let cardX = (bounds.width - cardSize.width) * 0.5 - resizeMargin
            let cardRect = NSRect(
                x: cardX,
                y: MacCaptionPanelController.shadowPadBottom,
                width: cardSize.width + resizeMargin * 2,
                height: cardSize.height
            )
            if !cardRect.contains(point) {
                return nil
            }
        }
        return super.hitTest(point)
    }
}

/// Manages the macOS floating desktop book-lyrics `NSPanel`, drag/snap positioning,
/// click-through lock, Cursor Dodge (16% fade), Option-key bilingual peek, and hotkeys.
@Observable
final class MacCaptionPanelController {
    static let shared = MacCaptionPanelController()

    static let shadowPadH: CGFloat = 20
    static let shadowPadTop: CGFloat = 16
    static let shadowPadBottom: CGFloat = 24
    static let quickSheetWidth: CGFloat = 432
    /// Fallback before the sheet reports its real height.
    static let quickSheetExtraHeight: CGFloat = 468
    /// Transparent room kept above the quick sheet for its soft shadow.
    static let quickSheetTopPad: CGFloat = 20
    static let quickSheetGap: CGFloat = 10

    /// Real height of the quick sheet, reported by SwiftUI layout.
    @ObservationIgnored var quickSheetHeight: CGFloat = 0

    func noteQuickSheetHeight(_ h: CGFloat) {
        guard h > 0, abs(h - quickSheetHeight) > 0.5 else { return }
        quickSheetHeight = h
        if quickSheetOpen { schedulePanelGeometrySync() }
    }

    private var quickSheetExtra: Double {
        guard quickSheetHeight > 0 else { return Double(Self.quickSheetExtraHeight) }
        return Double(quickSheetHeight + Self.quickSheetGap + Self.quickSheetTopPad - Self.shadowPadTop)
    }

    @ObservationIgnored private weak var engine: CaptionEngine?
    @ObservationIgnored private var panel: FloatingCaptionPanel?
    @ObservationIgnored private var hostingView: NSHostingView<MacCaptionOverlayRoot>?

    // Monitors
    @ObservationIgnored private var mouseMoveMonitor: Any?
    @ObservationIgnored private var flagsGlobalMonitor: Any?
    @ObservationIgnored private var flagsLocalMonitor: Any?
    @ObservationIgnored private var keyLocalMonitor: Any?
    @ObservationIgnored private var keyGlobalMonitor: Any?
    @ObservationIgnored private var appObservers: [NSObjectProtocol] = []

    var isHovered = false
    var quickSheetOpen = false
    var isCoverFlipped = false
    var cursorDodging = false
    var snapGuideX = false
    var snapGuideY = false

    @ObservationIgnored private var dragOriginPanelFrame: NSRect = .zero
    @ObservationIgnored private var dragOriginScreenPoint: NSPoint = .zero
    @ObservationIgnored private var resizeStartWidth: Double = 576
    @ObservationIgnored private var resizeStartScreenX: CGFloat = 0
    @ObservationIgnored private var geometrySyncScheduled = false

    private init() {}

    func attach(engine: CaptionEngine) {
        self.engine = engine
        engine.appIsActive = NSApp?.isActive ?? true
        engine.onVisibilityChanged = { [weak self] visible in
            self?.applyVisibility(visible)
        }
        engine.onLockStateChanged = { [weak self] locked in
            self?.applyLock(locked)
        }
        engine.onLineOrSettingsChanged = { [weak self] _ in
            self?.schedulePanelGeometrySync()
            self?.syncCollectionBehavior()
        }
        installObservers()
        if NSApp != nil {
            installMonitors()
            applyVisibility(engine.shouldDisplayOverlay)
        }
    }

    private func installObservers() {
        guard appObservers.isEmpty else { return }
        let nc = NotificationCenter.default
        appObservers = [
            nc.addObserver(forName: NSApplication.didFinishLaunchingNotification, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated {
                    guard let self else { return }
                    self.engine?.appIsActive = NSApp?.isActive ?? true
                    self.installMonitors()
                    if let engine = self.engine {
                        self.applyVisibility(engine.shouldDisplayOverlay)
                    }
                }
            },
            nc.addObserver(forName: NSApplication.didBecomeActiveNotification, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.engine?.appIsActive = true }
            },
            nc.addObserver(forName: NSApplication.didResignActiveNotification, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.engine?.appIsActive = false }
            },
            nc.addObserver(forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.schedulePanelGeometrySync() }
            },
        ]
    }

    private func installMonitors() {
        if mouseMoveMonitor == nil {
            mouseMoveMonitor = NSEvent.addGlobalMonitorForEvents(matching: .mouseMoved) { [weak self] _ in
                MainActor.assumeIsolated { self?.handleGlobalMouseMoved() }
            }
        }
        if flagsGlobalMonitor == nil {
            flagsGlobalMonitor = NSEvent.addGlobalMonitorForEvents(matching: .flagsChanged) { [weak self] event in
                let opt = event.modifierFlags.contains(.option)
                MainActor.assumeIsolated { self?.engine?.altPeek = opt }
            }
        }
        if flagsLocalMonitor == nil {
            flagsLocalMonitor = NSEvent.addLocalMonitorForEvents(matching: .flagsChanged) { [weak self] event in
                let opt = event.modifierFlags.contains(.option)
                MainActor.assumeIsolated { self?.engine?.altPeek = opt }
                return event
            }
        }
        if keyLocalMonitor == nil {
            keyLocalMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
                let handled = MainActor.assumeIsolated {
                    self?.handleShortcut(event) == true
                }
                return handled ? nil : event
            }
        }
        if keyGlobalMonitor == nil {
            keyGlobalMonitor = NSEvent.addGlobalMonitorForEvents(matching: .keyDown) { [weak self] event in
                MainActor.assumeIsolated {
                    _ = self?.handleShortcut(event)
                }
            }
        }
    }

    private func handleShortcut(_ event: NSEvent) -> Bool {
        let mods = event.modifierFlags.intersection(.deviceIndependentFlagsMask)
        guard mods == [.option, .shift] else { return false }
        guard let chars = event.charactersIgnoringModifiers?.lowercased(), let engine else { return false }
        switch chars {
        case "d":
            engine.toggleEnabledFromUI()
            return true
        case "l":
            engine.locked.toggle()
            engine.showToast(engine.locked ? String(localized: "已锁定穿透 · ⌥⇧L 解锁") : String(localized: "已解锁交互"))
            return true
        case "m":
            if engine.isSessionActive {
                engine.triggerMarkHeard()
                return true
            }
            return false
        case "b":
            if engine.isSessionActive {
                engine.onJumpToSource?()
                return true
            }
            return false
        default:
            return false
        }
    }

    private func handleGlobalMouseMoved() {
        guard let engine, let panel, panel.isVisible else {
            if cursorDodging { setCursorDodging(false) }
            return
        }
        guard engine.locked, engine.settings.cursorDodge else {
            if cursorDodging { setCursorDodging(false) }
            return
        }
        let loc = NSEvent.mouseLocation
        let cardSize = Self.cardSize(for: engine.settings, showCover: engine.showCover)
        let cardFrame = NSRect(
            x: panel.frame.midX - cardSize.width * 0.5,
            y: panel.frame.minY + Self.shadowPadBottom,
            width: cardSize.width,
            height: cardSize.height
        ).insetBy(dx: -8, dy: -8)
        setCursorDodging(cardFrame.contains(loc))
    }

    private func setCursorDodging(_ dodging: Bool) {
        guard cursorDodging != dodging else { return }
        cursorDodging = dodging
        guard let panel else { return }
        NSAnimationContext.runAnimationGroup { ctx in
            ctx.duration = 0.20
            ctx.timingFunction = CAMediaTimingFunction(controlPoints: 0.22, 1, 0.36, 1)
            panel.animator().alphaValue = dodging ? 0.16 : 1.0
        }
    }

    private func ensurePanel() -> FloatingCaptionPanel? {
        guard let engine else { return nil }
        if let panel { return panel }
        let frame = computePanelNSRect()
        let p = FloatingCaptionPanel(contentRect: frame)

        let container = CaptionPanelContainerView(frame: NSRect(origin: .zero, size: frame.size))
        container.controller = self
        container.engine = engine
        container.wantsLayer = true
        container.layer?.backgroundColor = NSColor.clear.cgColor
        container.autoresizingMask = [.width, .height]

        let root = MacCaptionOverlayRoot(engine: engine, controller: self)
        let hv = NSHostingView(rootView: root)
        hv.sizingOptions = []
        hv.safeAreaRegions = []
        hv.wantsLayer = true
        hv.layer?.backgroundColor = NSColor.clear.cgColor
        hv.translatesAutoresizingMaskIntoConstraints = true
        hv.autoresizingMask = [.width, .height]
        hv.frame = container.bounds
        container.addSubview(hv)

        p.contentView = container
        panel = p
        hostingView = hv
        syncCollectionBehavior()
        applyLock(engine.locked)
        return p
    }

    private func syncCollectionBehavior() {
        guard let engine, let panel else { return }
        panel.collectionBehavior = engine.settings.allSpaces
            ? [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
            : [.fullScreenAuxiliary, .ignoresCycle]
    }

    private func applyLock(_ locked: Bool) {
        if locked {
            quickSheetOpen = false
            isHovered = false
            isCoverFlipped = false
        }
        panel?.ignoresMouseEvents = locked
        if !locked {
            setCursorDodging(false)
        }
        schedulePanelGeometrySync()
    }

    private func applyVisibility(_ visible: Bool) {
        if visible {
            guard let panel = ensurePanel() else { return }
            schedulePanelGeometrySync()
            if !panel.isVisible {
                panel.alphaValue = 0
                panel.orderFrontRegardless()
            }
            NSAnimationContext.runAnimationGroup { ctx in
                ctx.duration = 0.18
                ctx.timingFunction = CAMediaTimingFunction(controlPoints: 0.22, 1, 0.36, 1)
                panel.animator().alphaValue = cursorDodging ? 0.16 : 1.0
            }
        } else if let panel, panel.isVisible {
            quickSheetOpen = false
            isCoverFlipped = false
            NSAnimationContext.runAnimationGroup { ctx in
                ctx.duration = 0.16
                panel.animator().alphaValue = 0
            } completionHandler: {
                MainActor.assumeIsolated {
                    if self.engine?.shouldDisplayOverlay != true {
                        panel.orderOut(nil)
                    }
                }
            }
        }
    }

    // MARK: - Geometry & Magnetic Snap (Core `caption_clamp_frame`)

    /// Visual overlay bounds (excluding minimal transparent outer padding).
    static func cardSize(for settings: CaptionSettings, showCover: Bool = true) -> CGSize {
        let style = settings.style
        if style.isVertical {
            return CGSize(width: showCover ? 176 : 116, height: 428)
        }
        let w = CGFloat(max(556, min(860, Int(settings.widthPx))))
        if showCover {
            let h: CGFloat = switch style {
            case .stage: 244
            case .depth: 228
            default: 210
            }
            return CGSize(width: w, height: h)
        }
        let h: CGFloat = switch style {
        case .stage: 204
        case .depth: 184
        default: settings.rows <= 1 ? 142 : 162
        }
        return CGSize(width: w, height: h)
    }

    private func basePanelDimensions() -> (width: Double, height: Double) {
        let card = engine.map { Self.cardSize(for: $0.settings, showCover: $0.showCover) } ?? CGSize(width: 576, height: 210)
        let w = Double(card.width + Self.shadowPadH * 2)
        let h = Double(card.height + Self.shadowPadTop + Self.shadowPadBottom)
        return (w, h)
    }

    private func activeScreen() -> NSScreen {
        if let panel, let s = panel.screen { return s }
        return NSScreen.main ?? NSScreen.screens.first ?? NSScreen()
    }

    private func computePanelNSRect(snap: Bool = false) -> NSRect {
        let screen = activeScreen()
        let full = screen.frame
        let vis = screen.visibleFrame
        let insetTop = max(0, Double(full.maxY - vis.maxY))
        let insetBottom = max(0, Double(vis.minY - full.minY))
        let base = basePanelDimensions()

        let clamped = engine?.clampedFrame(
            width: base.width,
            height: base.height,
            screenWidth: Double(full.width),
            screenHeight: Double(full.height),
            insetTop: insetTop,
            insetBottom: insetBottom,
            snapCenter: snap
        ) ?? CaptionFrame(
            xRatio: 0.5, yRatio: 0.78,
            left: Double(full.width - base.width) * 0.5,
            top: Double(full.height - base.height) * 0.78,
            width: base.width, height: base.height,
            snappedX: false, snappedY: false
        )

        snapGuideX = snap && clamped.snappedX
        snapGuideY = snap && clamped.snappedY

        let nsX = full.minX + clamped.left
        let nsY = full.maxY - clamped.top - clamped.height

        if quickSheetOpen {
            let neededW = max(clamped.width, Double(Self.quickSheetWidth + Self.shadowPadH * 2))
            let centeredX = nsX - (neededW - clamped.width) * 0.5
            let minX = Double(vis.minX)
            let maxX = max(minX, Double(vis.maxX) - neededW)
            let finalX = max(minX, min(maxX, centeredX))
            let wantedH = clamped.height + quickSheetExtra
            var finalY = nsY
            var expandedH = wantedH
            // Keep the sheet's top inside the visible screen: first grow upward, then slide the
            // whole panel down (card included) if the menu bar / screen top is in the way.
            let topLimit = Double(vis.maxY) - 4.0
            if finalY + expandedH > topLimit {
                finalY -= (finalY + expandedH) - topLimit
                finalY = max(finalY, Double(vis.minY))
                expandedH = min(expandedH, topLimit - finalY)
            }
            return NSRect(x: finalX, y: finalY, width: neededW, height: max(expandedH, clamped.height))
        }
        return NSRect(x: nsX, y: nsY, width: clamped.width, height: clamped.height)
    }

    /// Defers non-drag window frame updates to the next run-loop turn so `setFrame` never runs
    /// synchronously inside an active SwiftUI / AppKit display-cycle layout pass.
    func schedulePanelGeometrySync() {
        guard panel != nil, !geometrySyncScheduled else { return }
        geometrySyncScheduled = true
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            self.geometrySyncScheduled = false
            self.syncPanelGeometry(snap: false)
        }
    }

    func syncPanelGeometry(snap: Bool) {
        guard let panel else { return }
        let target = computePanelNSRect(snap: snap)
        let sizeChanged = abs(panel.frame.size.width - target.size.width) > 0.5
            || abs(panel.frame.size.height - target.size.height) > 0.5
        let originChanged = abs(panel.frame.origin.x - target.origin.x) > 0.5
            || abs(panel.frame.origin.y - target.origin.y) > 0.5
        if sizeChanged {
            panel.setFrame(target, display: true, animate: false)
        } else if originChanged {
            panel.setFrameOrigin(target.origin)
        }
    }

    func beginDrag() {
        guard let panel else { return }
        dragOriginPanelFrame = panel.frame
        dragOriginScreenPoint = NSEvent.mouseLocation
    }

    func updateDrag() {
        guard let engine else { return }
        let cur = NSEvent.mouseLocation
        let dx = cur.x - dragOriginScreenPoint.x
        let dy = cur.y - dragOriginScreenPoint.y
        let screen = activeScreen()
        let full = screen.frame
        let vis = screen.visibleFrame
        let insetTop = max(0, Double(full.maxY - vis.maxY))
        let insetBottom = max(0, Double(vis.minY - full.minY))
        let edgePad = min(12.0, Double(full.width) * 0.05)

        let base = basePanelDimensions()
        // The visual card sits horizontally centered at the bottom of `panel.frame`, even when
        // QuickSheet widens or expands the panel upward. Recover the card's own origin before
        // inverting `caption_clamp_frame`, and clamp vertical travel so `yRatio` never drifts
        // past the QuickSheet top limit.
        let cardOriginX = dragOriginPanelFrame.origin.x + (dragOriginPanelFrame.width - CGFloat(base.width)) * 0.5
        let rawX = Double(cardOriginX + dx)
        var rawY = Double(dragOriginPanelFrame.origin.y + dy)
        if quickSheetOpen {
            let maxY = Double(vis.maxY) - 4.0 - (base.height + quickSheetExtra)
            rawY = min(rawY, max(Double(vis.minY), maxY))
        }

        let usableW = max(160.0, Double(full.width) - edgePad * 2.0)
        let usableH = max(64.0, Double(full.height) - insetTop - insetBottom)
        let clampedW = min(base.width, usableW)
        let clampedH = min(base.height, usableH)
        let rawTop = Double(full.maxY) - (rawY + clampedH)
        let rawLeft = rawX - Double(full.minX)
        let spanX = max(1.0, usableW - clampedW)
        let spanY = max(1.0, usableH - clampedH)

        engine.xRatio = max(0, min(1, (rawLeft - edgePad) / spanX))
        engine.yRatio = max(0, min(1, (rawTop - insetTop) / spanY))
        syncPanelGeometry(snap: true)
    }

    func endDrag() {
        snapGuideX = false
        snapGuideY = false
    }

    func beginResize() {
        guard let engine else { return }
        resizeStartWidth = Double(Self.cardSize(for: engine.settings, showCover: engine.showCover).width)
        resizeStartScreenX = NSEvent.mouseLocation.x
    }

    func updateResize(isRightEdge: Bool) {
        guard let engine else { return }
        let delta = Double(NSEvent.mouseLocation.x - resizeStartScreenX) * (isRightEdge ? 2.0 : -2.0)
        let next = UInt16(max(556, min(860, Int((resizeStartWidth + delta).rounded()))))
        if next != engine.settings.widthPx {
            engine.updateSettings { $0.widthPx = next }
        }
    }

    func toggleQuickSheet() {
        withAnimation(.spring(response: 0.26, dampingFraction: 0.88)) {
            quickSheetOpen.toggle()
        }
        schedulePanelGeometrySync()
    }

    func toggleCoverFlip() {
        withAnimation(.spring(response: 0.42, dampingFraction: 0.86)) {
            isCoverFlipped.toggle()
        }
    }
}

// MARK: - Curated Frosted Glass Backdrop (5 Presets · Behind-Window Vibrancy)

private struct CaptionFrostedBackdrop: NSViewRepresentable {
    let dark: Bool

    func makeNSView(context: Context) -> NSVisualEffectView {
        let v = NSVisualEffectView()
        v.blendingMode = .behindWindow
        v.state = .active
        v.isEmphasized = false
        v.material = dark ? .hudWindow : .popover
        v.appearance = NSAppearance(named: dark ? .darkAqua : .aqua)
        return v
    }

    func updateNSView(_ nsView: NSVisualEffectView, context: Context) {
        let target: NSVisualEffectView.Material = dark ? .hudWindow : .popover
        if nsView.material != target {
            nsView.material = target
        }
        let targetApp = NSAppearance(named: dark ? .darkAqua : .aqua)
        if nsView.appearance?.name != targetApp?.name {
            nsView.appearance = targetApp
        }
        nsView.state = .active
    }
}

private struct CaptionBackdropPalette {
    let darkSurface: Bool
    let fillColor: Color
    let borderColor: Color
    let specularColor: Color
    let primaryInk: Color
    let mutedInk: Color
    let defaultAccent: Color
    let shadowColor: Color

    static func resolve(
        preset: CaptionBackdropPreset,
        systemDark: Bool,
        opacity: Double,
        hovered: Bool
    ) -> CaptionBackdropPalette {
        let base = min(0.96, max(0.45, opacity))
        let alpha = min(0.96, hovered ? base + 0.12 : base)

        switch preset {
        case .frost:
            if systemDark {
                return CaptionBackdropPalette(
                    darkSurface: true,
                    fillColor: Color(red: 26 / 255, green: 28 / 255, blue: 35 / 255).opacity(alpha),
                    borderColor: Color.white.opacity(hovered ? 0.17 : 0.11),
                    specularColor: Color.white.opacity(hovered ? 0.10 : 0.07),
                    primaryInk: Color(red: 244 / 255, green: 244 / 255, blue: 245 / 255),
                    mutedInk: Color(red: 244 / 255, green: 244 / 255, blue: 245 / 255).opacity(0.66),
                    defaultAccent: Color(red: 92 / 255, green: 232 / 255, blue: 167 / 255),
                    shadowColor: .black.opacity(hovered ? 0.34 : 0.24)
                )
            }
            return CaptionBackdropPalette(
                darkSurface: false,
                fillColor: Color(red: 246 / 255, green: 246 / 255, blue: 249 / 255).opacity(alpha),
                borderColor: Color(red: 24 / 255, green: 24 / 255, blue: 27 / 255).opacity(hovered ? 0.13 : 0.08),
                specularColor: Color.white.opacity(hovered ? 0.88 : 0.78),
                primaryInk: Color(red: 20 / 255, green: 23 / 255, blue: 31 / 255),
                mutedInk: Color(red: 30 / 255, green: 31 / 255, blue: 34 / 255).opacity(0.62),
                defaultAccent: Color(red: 5 / 255, green: 150 / 255, blue: 105 / 255),
                shadowColor: .black.opacity(hovered ? 0.11 : 0.07)
            )
        case .obsidian:
            return CaptionBackdropPalette(
                darkSurface: true,
                fillColor: Color(red: 18 / 255, green: 20 / 255, blue: 26 / 255).opacity(alpha),
                borderColor: Color.white.opacity(hovered ? 0.17 : 0.11),
                specularColor: Color.white.opacity(hovered ? 0.10 : 0.07),
                primaryInk: Color(red: 248 / 255, green: 250 / 255, blue: 252 / 255),
                mutedInk: Color(red: 244 / 255, green: 244 / 255, blue: 245 / 255).opacity(0.66),
                defaultAccent: Color(red: 243 / 255, green: 201 / 255, blue: 105 / 255),
                shadowColor: .black.opacity(hovered ? 0.34 : 0.22)
            )
        case .paper:
            return CaptionBackdropPalette(
                darkSurface: false,
                fillColor: Color(red: 248 / 255, green: 243 / 255, blue: 233 / 255).opacity(alpha),
                borderColor: Color(red: 124 / 255, green: 90 / 255, blue: 56 / 255).opacity(hovered ? 0.24 : 0.15),
                specularColor: Color(red: 1, green: 253 / 255, blue: 248 / 255).opacity(hovered ? 0.92 : 0.82),
                primaryInk: Color(red: 38 / 255, green: 32 / 255, blue: 25 / 255),
                mutedInk: Color(red: 58 / 255, green: 47 / 255, blue: 36 / 255).opacity(0.62),
                defaultAccent: Color(red: 140 / 255, green: 94 / 255, blue: 52 / 255),
                shadowColor: Color(red: 56 / 255, green: 38 / 255, blue: 18 / 255).opacity(hovered ? 0.14 : 0.09)
            )
        case .pine:
            return CaptionBackdropPalette(
                darkSurface: true,
                fillColor: Color(red: 21 / 255, green: 35 / 255, blue: 29 / 255).opacity(alpha),
                borderColor: Color(red: 214 / 255, green: 236 / 255, blue: 224 / 255).opacity(hovered ? 0.22 : 0.14),
                specularColor: Color(red: 214 / 255, green: 236 / 255, blue: 224 / 255).opacity(hovered ? 0.12 : 0.08),
                primaryInk: Color(red: 241 / 255, green: 240 / 255, blue: 232 / 255),
                mutedInk: Color(red: 226 / 255, green: 232 / 255, blue: 224 / 255).opacity(0.66),
                defaultAccent: Color(red: 110 / 255, green: 231 / 255, blue: 183 / 255),
                shadowColor: Color(red: 8 / 255, green: 18 / 255, blue: 14 / 255).opacity(hovered ? 0.36 : 0.24)
            )
        case .indigo:
            return CaptionBackdropPalette(
                darkSurface: true,
                fillColor: Color(red: 22 / 255, green: 31 / 255, blue: 47 / 255).opacity(alpha),
                borderColor: Color(red: 186 / 255, green: 216 / 255, blue: 255 / 255).opacity(hovered ? 0.22 : 0.14),
                specularColor: Color(red: 186 / 255, green: 216 / 255, blue: 255 / 255).opacity(hovered ? 0.12 : 0.08),
                primaryInk: Color(red: 238 / 255, green: 245 / 255, blue: 255 / 255),
                mutedInk: Color(red: 206 / 255, green: 222 / 255, blue: 245 / 255).opacity(0.66),
                defaultAccent: Color(red: 125 / 255, green: 211 / 255, blue: 252 / 255),
                shadowColor: Color(red: 8 / 255, green: 14 / 255, blue: 28 / 255).opacity(hovered ? 0.38 : 0.26)
            )
        }
    }

    static func swatchGradient(for preset: CaptionBackdropPreset) -> LinearGradient {
        switch preset {
        case .frost:
            LinearGradient(
                colors: [Color(red: 246 / 255, green: 247 / 255, blue: 250 / 255), Color(red: 223 / 255, green: 228 / 255, blue: 236 / 255)],
                startPoint: .topLeading, endPoint: .bottomTrailing
            )
        case .obsidian:
            LinearGradient(
                colors: [Color(red: 34 / 255, green: 37 / 255, blue: 48 / 255), Color(red: 17 / 255, green: 19 / 255, blue: 26 / 255)],
                startPoint: .topLeading, endPoint: .bottomTrailing
            )
        case .paper:
            LinearGradient(
                colors: [Color(red: 249 / 255, green: 244 / 255, blue: 235 / 255), Color(red: 237 / 255, green: 228 / 255, blue: 210 / 255)],
                startPoint: .topLeading, endPoint: .bottomTrailing
            )
        case .pine:
            LinearGradient(
                colors: [Color(red: 33 / 255, green: 54 / 255, blue: 44 / 255), Color(red: 19 / 255, green: 33 / 255, blue: 26 / 255)],
                startPoint: .topLeading, endPoint: .bottomTrailing
            )
        case .indigo:
            LinearGradient(
                colors: [Color(red: 32 / 255, green: 45 / 255, blue: 66 / 255), Color(red: 20 / 255, green: 28 / 255, blue: 44 / 255)],
                startPoint: .topLeading, endPoint: .bottomTrailing
            )
        }
    }
}

// MARK: - SwiftUI Overlay Root (Frosted Glass Desktop Lyrics + Spotless Standing Hardcover)

private struct MacCaptionOverlayRoot: View {
    let engine: CaptionEngine
    let controller: MacCaptionPanelController
    @Environment(\.colorScheme) private var scheme

    @State private var hoverLeaveTask: Task<Void, Never>?
    @State private var isDragging = false
    @State private var isResizing = false
    @State private var coverImage: CGImage?

    private var activeLine: CaptionLiveLine {
        engine.line.text.isEmpty
            ? CaptionEngine.sampleLine(for: engine.settings.style, index: engine.sampleIndex)
            : engine.line
    }

    private var effectivePlaying: Bool {
        engine.isSessionActive ? engine.isPlaying : engine.previewPlaying
    }

    private var showQuietActions: Bool {
        !engine.locked && (controller.isHovered || controller.quickSheetOpen || controller.isCoverFlipped)
    }

    private var palette: CaptionBackdropPalette {
        CaptionBackdropPalette.resolve(
            preset: engine.backdrop,
            systemDark: scheme == .dark,
            opacity: engine.backdropOpacity,
            hovered: showQuietActions
        )
    }

    private func ruleInk(for p: CaptionBackdropPalette) -> Color {
        let custom = engine.settings.accentHex.trimmingCharacters(in: .whitespacesAndNewlines)
        return custom.isEmpty ? p.defaultAccent : Color(hexCaption: custom)
    }

    var body: some View {
        let _ = engine.stateRevision
        let _ = engine.progressTick
        let style = engine.settings.style
        let showCover = engine.showCover
        let p = palette
        let cardSize = MacCaptionPanelController.cardSize(for: engine.settings, showCover: showCover)
        let live = activeLine
        let visual = engine.resolvedBookVisual(for: live)
        let tone = CaptionClothTone.forKey(live.bookTitle.isEmpty ? "yuyue" : live.bookTitle)
        let accent = ruleInk(for: p)
        let displayCover = coverImage ?? Thumbnail.cached(visual.coverPath, maxPixels: 380)
        let isDemoPreview = !engine.isSessionActive
        let progress = isDemoPreview ? 0.45 : engine.progress
        let json = engine.structuralBridgeJSON(
            lightBg: !p.darkSurface,
            centered: !showCover && !style.isVertical
        )
        let cardShape = RoundedRectangle(cornerRadius: 20, style: .continuous)

        ZStack(alignment: .bottom) {
            VStack(spacing: 0) {
                Spacer(minLength: 0)

                if controller.quickSheetOpen && !engine.locked {
                    MacCaptionQuickSheet(engine: engine, onClose: {
                        controller.toggleQuickSheet()
                    })
                    .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { h in
                        controller.noteQuickSheetHeight(h)
                    }
                    .padding(.bottom, 10)
                    .transition(.opacity.combined(with: .scale(scale: 0.96, anchor: .bottom)))
                }

                ZStack {
                    Group {
                        if style.isVertical {
                            verticalMarginCard(
                                live: live,
                                author: visual.author,
                                cover: displayCover,
                                tone: tone,
                                accent: accent,
                                palette: p,
                                json: json,
                                progress: progress,
                                showCover: showCover,
                                isDemoPreview: isDemoPreview
                            )
                        } else {
                            horizontalBookCard(
                                live: live,
                                author: visual.author,
                                cover: displayCover,
                                tone: tone,
                                accent: accent,
                                palette: p,
                                json: json,
                                progress: progress,
                                showCover: showCover,
                                isDemoPreview: isDemoPreview
                            )
                        }
                    }
                    .frame(width: cardSize.width, height: cardSize.height)
                    // Liquid frosted glass backdrop: blurs underlying dense UI text cleanly while staying airy;
                    // seamlessly deepens slightly on hover as original fine-line controls fade in.
                    .background {
                        ZStack {
                            CaptionFrostedBackdrop(dark: p.darkSurface)
                            p.fillColor
                        }
                        .clipShape(cardShape)
                        .shadow(color: p.shadowColor, radius: showQuietActions ? 15 : 11, y: showQuietActions ? 7 : 5)
                        .animation(.easeOut(duration: 0.18), value: showQuietActions)
                    }
                    .overlay(
                        cardShape
                            .strokeBorder(p.borderColor, lineWidth: 0.9)
                            .animation(.easeOut(duration: 0.18), value: showQuietActions)
                    )
                    .overlay(
                        cardShape
                            .inset(by: 0.75)
                            .strokeBorder(
                                LinearGradient(
                                    colors: [p.specularColor, .clear],
                                    startPoint: .top,
                                    endPoint: .center
                                ),
                                lineWidth: 0.75
                            )
                            .allowsHitTesting(false)
                    )
                    .contentShape(cardShape)
                    .gesture(
                        DragGesture(minimumDistance: 3, coordinateSpace: .global)
                            .onChanged { _ in
                                guard !engine.locked else { return }
                                if !isDragging {
                                    isDragging = true
                                    controller.beginDrag()
                                }
                                controller.updateDrag()
                            }
                            .onEnded { _ in
                                isDragging = false
                                controller.endDrag()
                            }
                    )
                    .onTapGesture(count: 2) {
                        engine.triggerDoubleClick()
                    }
                    .contextMenu {
                        captionContextMenu(isVertical: style.isVertical)
                    }
                    .overlay {
                        if controller.snapGuideX {
                            Rectangle()
                                .fill(p.primaryInk.opacity(0.28))
                                .frame(width: 1)
                                .allowsHitTesting(false)
                        }
                    }

                    if showQuietActions && !style.isVertical {
                        HStack {
                            CaptionEdgeResizeHandle(isRight: false, mutedInk: p.mutedInk, isResizing: $isResizing, controller: controller)
                            Spacer()
                            CaptionEdgeResizeHandle(isRight: true, mutedInk: p.mutedInk, isResizing: $isResizing, controller: controller)
                        }
                        .frame(width: cardSize.width + 18, height: 58)
                    }
                }
            }
            .padding(.bottom, MacCaptionPanelController.shadowPadBottom)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .onHover { inside in
            guard !engine.locked else { return }
            hoverLeaveTask?.cancel()
            if inside {
                withAnimation(.easeOut(duration: 0.14)) {
                    controller.isHovered = true
                }
            } else {
                hoverLeaveTask = Task {
                    try? await Task.sleep(for: .milliseconds(220))
                    guard !Task.isCancelled else { return }
                    if !controller.quickSheetOpen && !controller.isCoverFlipped && !isDragging && !isResizing {
                        withAnimation(.easeOut(duration: 0.16)) {
                            controller.isHovered = false
                        }
                    }
                }
            }
        }
        .task(id: visual.coverPath) {
            guard let path = visual.coverPath, !path.isEmpty else {
                coverImage = nil
                return
            }
            if let hit = Thumbnail.cached(path, maxPixels: 380) {
                coverImage = hit
            } else {
                let loaded = await Thumbnail.load(path, maxPixels: 380)
                guard !Task.isCancelled else { return }
                coverImage = loaded
            }
        }
    }

    // MARK: - Horizontal Desktop Lyrics + Optional Floating Standing Hardcover

    private func horizontalBookCard(
        live: CaptionLiveLine,
        author: String,
        cover: CGImage?,
        tone: CaptionClothTone,
        accent: Color,
        palette p: CaptionBackdropPalette,
        json: String,
        progress: Double,
        showCover: Bool,
        isDemoPreview: Bool
    ) -> some View {
        let kickerText = [live.bookTitle, live.chapterTitle]
            .filter { !$0.isEmpty }
            .joined(separator: " · ")
        let hasTime = !live.timeLabel.isEmpty
        let underBookLabel = hasTime ? live.timeLabel : (live.seqLabel.isEmpty ? "\(Int((progress * 100).rounded()))%" : live.seqLabel)
        let hasToast = engine.toastText != nil

        return HStack(alignment: .center, spacing: showCover ? 26 : 0) {
            if showCover {
                VStack(spacing: 0) {
                    StandingHardcoverView(
                        title: live.bookTitle,
                        author: author,
                        cover: cover,
                        tone: tone,
                        accent: accent,
                        darkSurface: p.darkSurface,
                        isFlipped: controller.isCoverFlipped,
                        isMarked: engine.isMarkedHeard,
                        isLocked: engine.locked,
                        quickSheetOpen: controller.quickSheetOpen,
                        onToggleFlip: { controller.toggleCoverFlip() },
                        onHideCover: {
                            withAnimation(.spring(response: 0.24, dampingFraction: 0.88)) {
                                controller.isCoverFlipped = false
                                engine.showCover = false
                            }
                        },
                        onMark: { engine.triggerMarkHeard() },
                        onLock: {
                            engine.locked.toggle()
                            engine.showToast(String(localized: "已锁定穿透 · ⌥⇧L 解锁"))
                        },
                        onJump: { engine.onJumpToSource?() },
                        onStyle: { controller.toggleQuickSheet() }
                    )

                    // Yuyue single-ink horizon progress rule + timestamp (fades in on hover)
                    VStack(spacing: 0) {
                        CaptionReadingRule(progress: progress, inkColor: accent, darkSurface: p.darkSurface)
                            .frame(width: 112)
                            .padding(.top, 7)

                        Text(underBookLabel)
                            .font(.system(size: 10.5, weight: .medium).monospacedDigit())
                            .foregroundStyle(p.mutedInk)
                            .lineLimit(1)
                            .padding(.top, 4)
                    }
                    .opacity(showQuietActions ? 1 : 0)
                    .animation(.easeOut(duration: 0.14), value: showQuietActions)
                }
                .frame(width: 118)
                .transition(.opacity.combined(with: .scale(scale: 0.94)))
            }

            VStack(alignment: showCover ? .leading : .center, spacing: 0) {
                HStack(alignment: .center, spacing: 8) {
                    if let toast = engine.toastText {
                        Text(toast)
                            .font(.yy(size: 11.5, weight: .medium))
                            .foregroundStyle(p.primaryInk)
                            .padding(.horizontal, 8)
                            .padding(.vertical, 2)
                            .background(
                                (p.darkSurface ? Color.black.opacity(0.42) : Color.white.opacity(0.84)),
                                in: Capsule()
                            )
                            .lineLimit(1)
                            .transition(.opacity)
                    } else {
                        Text(kickerText.isEmpty ? String(localized: "桌面书词") : kickerText)
                            .font(.yy(size: 12, weight: .regular))
                            .foregroundStyle(p.mutedInk)
                            .lineLimit(1)
                            .truncationMode(.tail)
                            .opacity(showQuietActions ? 1 : 0)
                    }

                    Spacer(minLength: 6)

                    if engine.settings.style == .prism && showQuietActions {
                        Text("按住 ⌥ 看译文")
                            .font(.yy(size: 10, weight: .medium))
                            .foregroundStyle(p.primaryInk.opacity(0.76))
                            .padding(.horizontal, 6)
                            .padding(.vertical, 1.5)
                            .overlay(Capsule().strokeBorder(p.borderColor, lineWidth: 0.75))
                            .transition(.opacity)
                    }

                    HStack(spacing: 2) {
                        quietCornerButton(
                            "slider.horizontal.3",
                            active: controller.quickSheetOpen,
                            palette: p,
                            help: String(localized: "样式与背景调校")
                        ) {
                            controller.toggleQuickSheet()
                        }
                        quietCornerButton(
                            "xmark",
                            active: false,
                            palette: p,
                            help: String(localized: "隐藏桌面书词")
                        ) {
                            engine.hideTemporarily()
                        }
                    }
                    .opacity(showQuietActions ? 1 : 0)
                    .allowsHitTesting(showQuietActions)
                }
                .frame(height: 22)
                .opacity(showQuietActions || hasToast ? 1 : 0)
                .animation(.easeOut(duration: 0.14), value: showQuietActions)

                CaptionWebCanvasView(
                    stateJSON: json,
                    playing: effectivePlaying,
                    progress: progress,
                    lit: showQuietActions,
                    altPeek: engine.altPeek,
                    demoLoop: isDemoPreview && engine.previewPlaying
                )
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .padding(.vertical, 2)

                ZStack {
                    HStack(spacing: 4) {
                        CaptionTransportButton(systemName: "backward.end", size: 29, iconSize: 12, darkSurface: p.darkSurface, help: String(localized: "上一句")) {
                            engine.stepPreviewOrLive(delta: -1)
                        }
                        CaptionPlayPillButton(isPlaying: effectivePlaying, size: 31, iconSize: 11, darkSurface: p.darkSurface) {
                            engine.togglePreviewOrLivePlay()
                        }
                        CaptionTransportButton(systemName: "forward.end", size: 29, iconSize: 12, darkSurface: p.darkSurface, help: String(localized: "下一句")) {
                            engine.stepPreviewOrLive(delta: 1)
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: showCover ? .leading : .center)
                    .offset(x: showCover ? -6 : 0)

                    HStack {
                        Spacer(minLength: 8)
                        CaptionSpeedPillButton(rate: engine.playbackRate, darkSurface: p.darkSurface) { engine.setRate($0) }
                    }
                }
                .frame(height: 32)
                .opacity(showQuietActions ? 1 : 0)
                .allowsHitTesting(showQuietActions)
                .animation(.easeOut(duration: 0.14), value: showQuietActions)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
        .padding(.leading, showCover ? 22 : 24)
        .padding(.trailing, 24)
        .padding(.top, showCover ? 14 : 12)
        .padding(.bottom, showCover ? 12 : 10)
    }

    // MARK: - Dedicated Vertical 竖笺 (margin) Side Ribbon

    private func verticalMarginCard(
        live: CaptionLiveLine,
        author: String,
        cover: CGImage?,
        tone: CaptionClothTone,
        accent: Color,
        palette p: CaptionBackdropPalette,
        json: String,
        progress: Double,
        showCover: Bool,
        isDemoPreview: Bool
    ) -> some View {
        let hairline = p.borderColor
        let subMeta = engine.toastText ?? (!live.timeLabel.isEmpty ? live.timeLabel : live.seqLabel)
        let isLeftDock = (engine.styleParamsDict()["dockSide"] as? String) == "left"

        return VStack(spacing: 0) {
            Group {
                if controller.isCoverFlipped {
                    HStack(spacing: 0) {
                        miniToolButton(
                            engine.isMarkedHeard ? "bookmark.fill" : "bookmark",
                            active: engine.isMarkedHeard,
                            palette: p,
                            help: String(localized: "金句划线 (⌥⇧M)")
                        ) { engine.triggerMarkHeard() }
                        Spacer(minLength: 0)
                        miniToolButton(
                            engine.locked ? "lock.fill" : "lock",
                            active: engine.locked,
                            palette: p,
                            help: String(localized: "锁定穿透 (⌥⇧L)")
                        ) {
                            engine.locked.toggle()
                            engine.showToast(String(localized: "已锁定穿透"))
                        }
                        Spacer(minLength: 0)
                        miniToolButton(
                            "arrow.left.arrow.right",
                            active: false,
                            palette: p,
                            help: String(localized: "切换进度丝左右侧")
                        ) {
                            engine.updateStyleParam("dockSide", value: isLeftDock ? "right" : "left")
                        }
                        Spacer(minLength: 0)
                        miniToolButton(
                            "slider.horizontal.3",
                            active: controller.quickSheetOpen,
                            palette: p,
                            help: String(localized: "样式与背景调校")
                        ) { controller.toggleQuickSheet() }
                        Spacer(minLength: 0)
                        miniToolButton(
                            "xmark",
                            active: false,
                            palette: p,
                            help: String(localized: "返回封面")
                        ) { controller.toggleCoverFlip() }
                    }
                    .frame(height: 44)
                    .transition(.opacity)
                } else if showCover {
                    HStack(alignment: .center, spacing: 8) {
                        MiniStandingCoverButton(
                            title: live.bookTitle,
                            author: author,
                            cover: cover,
                            tone: tone,
                            action: { controller.toggleCoverFlip() }
                        )

                        VStack(alignment: .leading, spacing: 2) {
                            Text(live.bookTitle.isEmpty ? String(localized: "桌面书词") : live.bookTitle)
                                .font(.yy(size: 11.5, weight: .semibold))
                                .foregroundStyle(p.primaryInk)
                                .lineLimit(1)
                            Text(subMeta.isEmpty ? String(localized: "竖笺") : subMeta)
                                .font(.yy(size: 10, weight: engine.toastText != nil ? .medium : .regular).monospacedDigit())
                                .foregroundStyle(engine.toastText != nil ? p.primaryInk : p.mutedInk)
                                .lineLimit(1)
                        }
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .opacity(showQuietActions ? 1 : 0)

                        if showQuietActions {
                            quietCornerButton("xmark", active: false, palette: p, help: String(localized: "隐藏桌面书词")) {
                                engine.hideTemporarily()
                            }
                            .transition(.opacity)
                        }
                    }
                    .frame(height: 44)
                    .transition(.opacity)
                } else {
                    HStack(spacing: 2) {
                        quietCornerButton(
                            "slider.horizontal.3",
                            active: controller.quickSheetOpen,
                            palette: p,
                            help: String(localized: "样式与背景调校")
                        ) { controller.toggleQuickSheet() }
                        quietCornerButton("xmark", active: false, palette: p, help: String(localized: "隐藏桌面书词")) {
                            engine.hideTemporarily()
                        }
                    }
                    .frame(height: 26)
                    .opacity(showQuietActions ? 1 : 0)
                    .allowsHitTesting(showQuietActions)
                }
            }
            .padding(.bottom, 8)
            .animation(.easeOut(duration: 0.14), value: showQuietActions)

            CaptionReadingRule(progress: progress, inkColor: accent, darkSurface: p.darkSurface)
                .opacity(showQuietActions ? 1 : 0)
                .animation(.easeOut(duration: 0.14), value: showQuietActions)

            CaptionWebCanvasView(
                stateJSON: json,
                playing: effectivePlaying,
                progress: progress,
                lit: showQuietActions,
                altPeek: engine.altPeek,
                demoLoop: isDemoPreview && engine.previewPlaying
            )
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .padding(.vertical, 6)

            Rectangle().fill(hairline).frame(height: 0.75)
                .opacity(showQuietActions ? 1 : 0)

            HStack(spacing: 1) {
                CaptionTransportButton(systemName: "backward.end", size: 24, iconSize: 10.5, darkSurface: p.darkSurface, help: String(localized: "上一句")) {
                    engine.stepPreviewOrLive(delta: -1)
                }
                CaptionPlayPillButton(isPlaying: effectivePlaying, size: 26, iconSize: 9.5, darkSurface: p.darkSurface) {
                    engine.togglePreviewOrLivePlay()
                }
                CaptionTransportButton(systemName: "forward.end", size: 24, iconSize: 10.5, darkSurface: p.darkSurface, help: String(localized: "下一句")) {
                    engine.stepPreviewOrLive(delta: 1)
                }
                if showCover {
                    Spacer(minLength: 2)
                    CaptionSpeedPillButton(rate: engine.playbackRate, compact: true, darkSurface: p.darkSurface) { engine.setRate($0) }
                }
            }
            .padding(.top, 8)
            .opacity(showQuietActions ? 1 : 0)
            .allowsHitTesting(showQuietActions)
            .animation(.easeOut(duration: 0.14), value: showQuietActions)
        }
        .padding(.horizontal, showCover ? 14 : 10)
        .padding(.top, 12)
        .padding(.bottom, 10)
    }

    private func quietCornerButton(_ symbol: String, active: Bool, palette p: CaptionBackdropPalette, help: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 11, weight: .light))
                .foregroundStyle(active ? p.primaryInk : p.mutedInk)
                .frame(width: 24, height: 24)
                .background(
                    active ? p.primaryInk.opacity(p.darkSurface ? 0.14 : 0.08) : .clear,
                    in: RoundedRectangle(cornerRadius: 7, style: .continuous)
                )
                .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .help(help)
    }

    private func miniToolButton(_ symbol: String, active: Bool, palette p: CaptionBackdropPalette, help: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 12.5, weight: .light))
                .foregroundStyle(active ? p.primaryInk : p.primaryInk.opacity(0.76))
                .frame(width: 28, height: 28)
                .background(
                    active ? p.primaryInk.opacity(p.darkSurface ? 0.14 : 0.08) : .clear,
                    in: RoundedRectangle(cornerRadius: 7, style: .continuous)
                )
                .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .help(help)
    }

    @ViewBuilder
    private func captionContextMenu(isVertical: Bool) -> some View {
        Button(effectivePlaying ? String(localized: "暂停朗读") : String(localized: "继续朗读")) {
            engine.togglePreviewOrLivePlay()
        }
        Button(String(localized: "翻转伴听工具")) {
            controller.toggleCoverFlip()
        }
        Button(String(localized: "一键金句划线 (⌥⇧M)")) {
            engine.triggerMarkHeard()
        }
        Button(String(localized: "跳回原书定位 (⌥⇧B)")) {
            engine.onJumpToSource?()
        }
        Divider()
        if isVertical {
            let isLeftDock = (engine.styleParamsDict()["dockSide"] as? String) == "left"
            Button(isLeftDock ? String(localized: "进度丝放右侧") : String(localized: "进度丝放左侧")) {
                engine.updateStyleParam("dockSide", value: isLeftDock ? "right" : "left")
            }
        }
        Button(String(localized: "切换样式与调校…")) {
            controller.toggleQuickSheet()
        }
        Button(engine.locked ? String(localized: "解锁交互 (⌥⇧L)") : String(localized: "锁定鼠标穿透 (⌥⇧L)")) {
            engine.locked.toggle()
        }
        Button(String(localized: "桌面书词完整设置…")) {
            openCaptionSettingsWindow()
        }
        Divider()
        Button(String(localized: "隐藏桌面书词")) {
            engine.hideTemporarily()
        }
    }
}

/// Edge resize handle with balanced `NSCursor.push()` / `pop()` tracking across hover and disappear.
private struct CaptionEdgeResizeHandle: View {
    let isRight: Bool
    let mutedInk: Color
    @Binding var isResizing: Bool
    let controller: MacCaptionPanelController
    @State private var cursorPushed = false

    var body: some View {
        Capsule()
            .fill(mutedInk.opacity(0.35))
            .frame(width: 2.5, height: 30)
            .padding(.horizontal, 5)
            .contentShape(.rect)
            .gesture(
                DragGesture(minimumDistance: 1, coordinateSpace: .global)
                    .onChanged { _ in
                        if !isResizing {
                            isResizing = true
                            controller.beginResize()
                        }
                        controller.updateResize(isRightEdge: isRight)
                    }
                    .onEnded { _ in
                        isResizing = false
                    }
            )
            .onHover { inside in
                if inside, !cursorPushed {
                    cursorPushed = true
                    NSCursor.resizeLeftRight.push()
                } else if !inside, cursorPushed {
                    cursorPushed = false
                    NSCursor.pop()
                }
            }
            .onDisappear {
                if cursorPushed {
                    cursorPushed = false
                    NSCursor.pop()
                }
            }
            .help(String(localized: "拖拽调整卡片宽度"))
    }
}

// MARK: - Option 2: Clean Standing Hardcover (1px Blind-Deboss Crease + Tight White Edge + Bottom Floor Line)

private struct CaptionFlipFaceModifier: ViewModifier, @preconcurrency Animatable {
    var angle: Double
    let isBack: Bool

    var animatableData: Double {
        get { angle }
        set { angle = newValue }
    }

    func body(content: Content) -> some View {
        let visible = isBack ? angle > 90 : angle <= 90
        content
            .rotation3DEffect(.degrees(isBack ? 180 : 0), axis: (x: 0, y: 1, z: 0))
            .opacity(visible ? 1 : 0)
            .allowsHitTesting(visible)
            .rotation3DEffect(.degrees(angle), axis: (x: 0, y: 1, z: 0), perspective: 0.46)
    }
}

private struct StandingHardcoverView: View {
    let title: String
    let author: String
    let cover: CGImage?
    let tone: CaptionClothTone
    let accent: Color
    let darkSurface: Bool
    let isFlipped: Bool
    let isMarked: Bool
    let isLocked: Bool
    let quickSheetOpen: Bool
    let onToggleFlip: () -> Void
    let onHideCover: () -> Void
    let onMark: () -> Void
    let onLock: () -> Void
    let onJump: () -> Void
    let onStyle: () -> Void

    @State private var hovering = false

    var body: some View {
        let angle = isFlipped ? 180.0 : 0.0
        VStack(spacing: 0) {
            ZStack {
                frontFace
                    .modifier(CaptionFlipFaceModifier(angle: angle, isBack: false))
                backFace
                    .modifier(CaptionFlipFaceModifier(angle: angle, isBack: true))
            }
            .frame(width: 113, height: 152)
            .shadow(
                color: .black.opacity(darkSurface ? 0.38 : 0.18),
                radius: 9,
                y: 4
            )
            .offset(y: hovering && !isFlipped ? -2 : 0)
            .animation(.timingCurve(0.22, 1, 0.36, 1, duration: 0.24), value: hovering)

            // Pinpoint bottom shelf contact shadow ONLY
            Ellipse()
                .fill(
                    RadialGradient(
                        colors: darkSurface
                            ? [.black.opacity(0.55), .clear]
                            : [.black.opacity(0.18), .black.opacity(0.04), .clear],
                        center: .center,
                        startRadius: 1,
                        endRadius: 52
                    )
                )
                .frame(width: 102, height: 4)
                .blur(radius: 1.5)
                .opacity(hovering && !isFlipped ? 0.65 : 1.0)
                .offset(y: -0.5)
                .allowsHitTesting(false)
        }
        .onHover { hovering = $0 }
    }

    private var frontFace: some View {
        let coverShape = UnevenRoundedRectangle(
            topLeadingRadius: 2.5,
            bottomLeadingRadius: 2.5,
            bottomTrailingRadius: 6,
            topTrailingRadius: 6,
            style: .continuous
        )
        let edgeShape = UnevenRoundedRectangle(
            topLeadingRadius: 0,
            bottomLeadingRadius: 0,
            bottomTrailingRadius: 2,
            topTrailingRadius: 2,
            style: .continuous
        )
        let coverBorder = darkSurface
            ? Color.white.opacity(0.14)
            : Color(red: 24 / 255, green: 24 / 255, blue: 27 / 255).opacity(0.10)
        let pageFill = darkSurface
            ? Color(red: 44 / 255, green: 47 / 255, blue: 54 / 255)
            : Color(red: 248 / 255, green: 247 / 255, blue: 244 / 255)
        let pageBorder = darkSurface
            ? Color.white.opacity(0.16)
            : Color(red: 24 / 255, green: 24 / 255, blue: 27 / 255).opacity(0.14)

        return ZStack(alignment: .leading) {
            // Clean tight 3.5pt solid recessed paper fore-edge (zero dark detached overhang bracket)
            edgeShape
                .fill(pageFill)
                .overlay(edgeShape.strokeBorder(pageBorder, lineWidth: 0.6))
                .frame(width: 4.5, height: 147)
                .offset(x: 108.5)

            ZStack(alignment: .leading) {
                if let cover {
                    Image(decorative: cover, scale: 1)
                        .resizable()
                        .scaledToFill()
                } else {
                    CaptionFallbackCoverView(title: title, author: author, tone: tone, mini: false)
                }

                // Single whisper-fine 1px blind-deboss spine crease (zero glossy plastic band)
                HStack(spacing: 0) {
                    Rectangle().fill(.black.opacity(0.16)).frame(width: 0.9)
                    Rectangle().fill(.white.opacity(0.18)).frame(width: 0.75)
                }
                .padding(.leading, 6.5)
                .allowsHitTesting(false)
            }
            .frame(width: 110, height: 152)
            .clipShape(coverShape)
            .overlay(coverShape.strokeBorder(coverBorder, lineWidth: 0.75))
            .overlay(alignment: .bottomTrailing) {
                Image(systemName: "arrow.2.squarepath")
                    .font(.system(size: 9.5, weight: .medium))
                    .foregroundStyle(.white)
                    .frame(width: 22, height: 22)
                    .background(Color.black.opacity(0.48), in: .circle)
                    .padding(7)
                    .opacity(hovering ? 1 : 0)
                    .animation(.easeOut(duration: 0.14), value: hovering)
                    .allowsHitTesting(false)
            }
        }
        .contentShape(coverShape)
        .onTapGesture { onToggleFlip() }
        .help(String(localized: "点击翻转查看伴听工具"))
    }

    private var backFace: some View {
        let shape = UnevenRoundedRectangle(
            topLeadingRadius: 6,
            bottomLeadingRadius: 6,
            bottomTrailingRadius: 2.5,
            topTrailingRadius: 2.5,
            style: .continuous
        )
        let trayBg = darkSurface
            ? Color(red: 28 / 255, green: 30 / 255, blue: 37 / 255).opacity(0.94)
            : Color(red: 250 / 255, green: 250 / 255, blue: 252 / 255).opacity(0.96)
        let trayBorder = darkSurface
            ? Color.white.opacity(0.12)
            : Color(red: 24 / 255, green: 24 / 255, blue: 27 / 255).opacity(0.09)
        let muted = darkSurface
            ? Color(red: 226 / 255, green: 232 / 255, blue: 240 / 255).opacity(0.66)
            : Color(red: 30 / 255, green: 31 / 255, blue: 34 / 255).opacity(0.60)

        return VStack(spacing: 0) {
            HStack {
                Text("伴听工具")
                    .font(.yy(size: 9, weight: .medium))
                    .foregroundStyle(muted)
                Spacer()
                Button(action: onToggleFlip) {
                    Image(systemName: "xmark")
                        .font(.system(size: 8.5, weight: .medium))
                        .foregroundStyle(muted)
                        .frame(width: 16, height: 16)
                        .contentShape(.circle)
                }
                .buttonStyle(.plain)
                .help(String(localized: "翻回封面"))
            }
            .padding(.horizontal, 1)

            let cols = [GridItem(.flexible(), spacing: 5), GridItem(.flexible(), spacing: 5)]
            LazyVGrid(columns: cols, spacing: 5) {
                trayTile(icon: isMarked ? "bookmark.fill" : "bookmark", label: String(localized: "摘录"), active: isMarked, action: onMark)
                trayTile(icon: isLocked ? "lock.fill" : "lock", label: String(localized: "穿透"), active: isLocked, action: onLock)
                trayTile(icon: "book", label: String(localized: "原书"), active: false, action: onJump)
                trayTile(icon: "slider.horizontal.3", label: String(localized: "样式"), active: quickSheetOpen, action: onStyle)
            }
            .padding(.top, 5)
            .padding(.bottom, 3)

            Spacer(minLength: 0)

            Button(action: onHideCover) {
                HStack(spacing: 3) {
                    Image(systemName: "eye.slash")
                        .font(.system(size: 8.5, weight: .regular))
                    Text("隐藏封面")
                        .font(.yy(size: 9.5, weight: .regular))
                }
                .foregroundStyle(muted)
                .frame(maxWidth: .infinity)
                .padding(.vertical, 2)
                .contentShape(.rect)
            }
            .buttonStyle(.plain)
            .help(String(localized: "隐藏封面（可在调校面板恢复）"))
        }
        .padding(.horizontal, 8)
        .padding(.top, 7)
        .padding(.bottom, 5)
        .frame(width: 110, height: 152)
        .background(trayBg, in: shape)
        .overlay(shape.strokeBorder(trayBorder, lineWidth: 0.75))
    }

    private func trayTile(icon: String, label: String, active: Bool, action: @escaping () -> Void) -> some View {
        let baseInk = darkSurface
            ? Color(red: 244 / 255, green: 244 / 255, blue: 245 / 255)
            : Color(red: 30 / 255, green: 31 / 255, blue: 34 / 255)
        let tileBg = active
            ? baseInk.opacity(darkSurface ? 0.16 : 0.08)
            : (darkSurface ? Color.white.opacity(0.07) : Color(red: 24 / 255, green: 24 / 255, blue: 27 / 255).opacity(0.045))
        let tileBorder = active
            ? baseInk.opacity(0.28)
            : (darkSurface ? Color.white.opacity(0.09) : Color(red: 24 / 255, green: 24 / 255, blue: 27 / 255).opacity(0.08))

        return Button(action: action) {
            VStack(spacing: 3.5) {
                Image(systemName: icon)
                    .font(.system(size: 12, weight: .light))
                Text(label)
                    .font(.yy(size: 9.5, weight: active ? .medium : .regular))
                    .lineLimit(1)
            }
            .foregroundStyle(active ? accent : baseInk)
            .frame(maxWidth: .infinity)
            .frame(height: 44)
            .background(tileBg, in: RoundedRectangle(cornerRadius: 8, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(tileBorder, lineWidth: 0.6))
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
    }
}

private struct MiniStandingCoverButton: View {
    let title: String
    let author: String
    let cover: CGImage?
    let tone: CaptionClothTone
    let action: () -> Void
    @Environment(\.colorScheme) private var scheme
    @State private var hovering = false

    var body: some View {
        let shape = UnevenRoundedRectangle(
            topLeadingRadius: 1.5,
            bottomLeadingRadius: 1.5,
            bottomTrailingRadius: 4,
            topTrailingRadius: 4,
            style: .continuous
        )
        let border = scheme == .dark
            ? Color.white.opacity(0.12)
            : Color(red: 24 / 255, green: 24 / 255, blue: 27 / 255).opacity(0.10)
        let pageFill = scheme == .dark
            ? Color(red: 44 / 255, green: 47 / 255, blue: 54 / 255)
            : Color(red: 248 / 255, green: 247 / 255, blue: 244 / 255)

        Button(action: action) {
            ZStack(alignment: .leading) {
                RoundedRectangle(cornerRadius: 1.5)
                    .fill(pageFill)
                    .overlay(RoundedRectangle(cornerRadius: 1.5).strokeBorder(border, lineWidth: 0.5))
                    .frame(width: 3, height: 42)
                    .offset(x: 30.5)

                Group {
                    if let cover {
                        Image(decorative: cover, scale: 1)
                            .resizable()
                            .scaledToFill()
                    } else {
                        CaptionFallbackCoverView(title: title, author: author, tone: tone, mini: true)
                    }
                }
                .frame(width: 32, height: 46)
                .clipShape(shape)
                .overlay(shape.strokeBorder(border, lineWidth: 0.6))
            }
            .frame(width: 34, height: 46, alignment: .leading)
            .offset(y: hovering ? -1 : 0)
            .animation(.easeOut(duration: 0.14), value: hovering)
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
        .help(String(localized: "点击展开伴听工具"))
    }
}

/// Matte editorial fallback cover matching the quiet inset-rule book jackets on Yuyue's shelf.
private struct CaptionFallbackCoverView: View {
    let title: String
    let author: String
    let tone: CaptionClothTone
    let mini: Bool

    private var isShortCJK: Bool {
        let trimmed = title.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, trimmed.count <= 6 else { return false }
        return trimmed.unicodeScalars.allSatisfy { scalar in
            (0x4E00...0x9FFF).contains(scalar.value) || (0x3400...0x4DBF).contains(scalar.value)
        }
    }

    var body: some View {
        let bg = Color(red: tone.midRGB.0, green: tone.midRGB.1, blue: tone.midRGB.2)
        let ink = Color(red: tone.inkRGB.0, green: tone.inkRGB.1, blue: tone.inkRGB.2)
        let label = title.isEmpty ? String(localized: "语阅") : title

        ZStack {
            bg
            if mini {
                Text(String(label.prefix(2)))
                    .font(YYFontFamily.serif.font(size: 9.5, weight: .medium))
                    .foregroundStyle(ink.opacity(0.92))
            } else {
                RoundedRectangle(cornerRadius: 1.5, style: .continuous)
                    .strokeBorder(ink.opacity(0.22), lineWidth: 0.65)
                    .padding(7.5)

                VStack(spacing: 0) {
                    Spacer(minLength: 10)
                    if isShortCJK {
                        VStack(spacing: 3) {
                            ForEach(Array(label.enumerated()), id: \.offset) { _, ch in
                                Text(String(ch))
                                    .font(YYFontFamily.serif.font(size: 14, weight: .medium))
                                    .foregroundStyle(ink.opacity(0.94))
                            }
                        }
                    } else {
                        Text(label)
                            .font(YYFontFamily.serif.font(size: label.count > 9 ? 11.5 : 13.5, weight: .medium))
                            .foregroundStyle(ink.opacity(0.94))
                            .multilineTextAlignment(.center)
                            .lineSpacing(3)
                            .lineLimit(4)
                            .padding(.horizontal, 14)
                    }
                    Spacer(minLength: 8)
                    if !author.isEmpty {
                        Text(author)
                            .font(YYFontFamily.serif.font(size: 7.5, weight: .regular))
                            .foregroundStyle(ink.opacity(0.68))
                            .lineLimit(1)
                            .padding(.horizontal, 12)
                            .padding(.bottom, 13)
                    } else {
                        Spacer().frame(height: 10)
                    }
                }
            }
        }
    }
}

// MARK: - Yuyue Signature Single-Ink Horizon Progress Rule & Fine-Line Controls

private struct CaptionReadingRule: View {
    let progress: Double
    let inkColor: Color
    let darkSurface: Bool

    var body: some View {
        let clamped = max(0, min(1, progress))
        let track = darkSurface ? Color.white.opacity(0.18) : Color(red: 24 / 255, green: 24 / 255, blue: 27 / 255).opacity(0.14)
        GeometryReader { g in
            ZStack(alignment: .leading) {
                Capsule().fill(track).frame(height: 1)
                Capsule().fill(inkColor).frame(width: max(2, g.size.width * clamped), height: 1.85)
            }
            .frame(maxHeight: .infinity)
        }
        .frame(height: 2)
    }
}

private struct CaptionTransportButton: View {
    let systemName: String
    let size: CGFloat
    let iconSize: CGFloat
    let darkSurface: Bool
    let help: String
    let action: () -> Void
    @State private var hovering = false

    var body: some View {
        let primary = darkSurface
            ? Color(red: 244 / 255, green: 244 / 255, blue: 245 / 255)
            : Color(red: 30 / 255, green: 31 / 255, blue: 34 / 255)
        let hoverBg = darkSurface
            ? Color.white.opacity(0.14)
            : Color(red: 24 / 255, green: 24 / 255, blue: 27 / 255).opacity(0.08)

        Button(action: action) {
            Image(systemName: systemName)
                .font(.system(size: iconSize, weight: .light))
                .foregroundStyle(hovering ? primary : primary.opacity(0.76))
                .frame(width: size, height: size)
                .background(hovering ? hoverBg : .clear, in: RoundedRectangle(cornerRadius: 8, style: .continuous))
                .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
        .help(help)
    }
}

private struct CaptionPlayPillButton: View {
    let isPlaying: Bool
    let size: CGFloat
    let iconSize: CGFloat
    let darkSurface: Bool
    let action: () -> Void
    @State private var hovering = false

    var body: some View {
        let fg = darkSurface
            ? Color(red: 244 / 255, green: 244 / 255, blue: 245 / 255)
            : Color(red: 30 / 255, green: 31 / 255, blue: 34 / 255)
        let bg = darkSurface
            ? Color.white.opacity(hovering ? 0.20 : 0.14)
            : Color(red: 24 / 255, green: 24 / 255, blue: 27 / 255).opacity(hovering ? 0.14 : 0.085)

        Button(action: action) {
            Image(systemName: isPlaying ? "pause" : "play")
                .font(.system(size: iconSize, weight: .regular))
                .foregroundStyle(fg)
                .offset(x: isPlaying ? 0 : 0.7)
                .frame(width: size, height: size)
                .background(bg, in: .circle)
                .contentShape(.circle)
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
        .help(isPlaying ? String(localized: "暂停") : String(localized: "继续播放"))
    }
}

/// The caption's only speed control: tap → preset menu (`YYSpeedMenu`), the rate in use ticked.
private struct CaptionSpeedPillButton: View {
    let rate: Double
    var compact = false
    let darkSurface: Bool
    let choose: (Double) -> Void
    @State private var hovering = false

    var body: some View {
        let fg = darkSurface
            ? Color(red: 244 / 255, green: 244 / 255, blue: 245 / 255)
            : Color(red: 30 / 255, green: 31 / 255, blue: 34 / 255)
        let border = darkSurface
            ? Color.white.opacity(0.18)
            : Color(red: 24 / 255, green: 24 / 255, blue: 27 / 255).opacity(0.15)
        let hoverBg = darkSurface
            ? Color.white.opacity(0.14)
            : Color(red: 24 / 255, green: 24 / 255, blue: 27 / 255).opacity(0.08)

        YYSpeedMenu(rate: rate, choose: choose) {
            Text(YYPlaybackRate.label(rate))
                .font(.system(size: compact ? 10.5 : 11.5, weight: .medium).monospacedDigit())
                .foregroundStyle(fg)
                .padding(.horizontal, compact ? 7 : 9)
                .frame(height: compact ? 24 : 26)
                .background(hovering ? hoverBg : .clear, in: RoundedRectangle(cornerRadius: 7, style: .continuous))
                .overlay(RoundedRectangle(cornerRadius: 7, style: .continuous).strokeBorder(border, lineWidth: 0.75))
                .contentShape(.rect)
        }
        .onHover { hovering = $0 }
    }
}

// MARK: - On-Demand Quick Sheet Popover (shared style cards)

private struct MacCaptionQuickSheet: View {
    let engine: CaptionEngine
    let onClose: () -> Void
    @Environment(\.colorScheme) private var scheme


    var body: some View {
        let activeLine = engine.line.text.isEmpty
            ? CaptionEngine.sampleLine(for: engine.settings.style, index: engine.sampleIndex)
            : engine.line
        let titleText = activeLine.chapterTitle.isEmpty
            ? "《\(activeLine.bookTitle)》"
            : "《\(activeLine.bookTitle)》· \(activeLine.chapterTitle)"
        let border = YYColor.line

        VStack(alignment: .leading, spacing: 11) {
            HStack(alignment: .center, spacing: 8) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(titleText)
                        .font(.yy(size: 12.5, weight: .semibold))
                        .foregroundStyle(YYColor.t1)
                        .lineLimit(1)
                    Text("点击书封翻转伴听工具 · 双击卡片回原书")
                        .font(.yy(size: 10.5))
                        .foregroundStyle(YYColor.t2)
                        .lineLimit(1)
                }
                Spacer(minLength: 6)
                Button {
                    onClose()
                    engine.onJumpToSource?()
                } label: {
                    HStack(spacing: 3) {
                        Text("回原书")
                        Image(systemName: "arrow.up.right")
                            .font(.system(size: 9.5, weight: .medium))
                    }
                    .font(.yy(size: 11.5, weight: .medium))
                    .foregroundStyle(YYColor.t1)
                    .padding(.horizontal, 10)
                    .padding(.vertical, 5)
                    .overlay(RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(border, lineWidth: 0.75))
                }
                .buttonStyle(.plain)
            }

            CaptionStylePicker(columns: 4)

            Rectangle().fill(border).frame(height: 0.5)

            backdropSection(border: border)

            Rectangle().fill(border).frame(height: 0.5)

            HStack(spacing: 8) {
                HStack(spacing: 2) {
                    sheetMiniBtn("A-") { engine.adjustFontSize(delta: -2) }
                    Text("\(engine.settings.fontSize)px")
                        .font(.yy(size: 11.5, weight: .medium).monospacedDigit())
                        .foregroundStyle(YYColor.t2)
                        .frame(minWidth: 34)
                    sheetMiniBtn("A+") { engine.adjustFontSize(delta: 2) }
                }
                .padding(2)
                .overlay(RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(border, lineWidth: 0.75))

                let coverBg: Color = engine.showCover
                    ? YYColor.t1.opacity(scheme == .dark ? 0.10 : 0.05)
                    : .clear
                Button {
                    withAnimation(.spring(response: 0.24, dampingFraction: 0.88)) {
                        engine.showCover.toggle()
                    }
                } label: {
                    Text(engine.showCover ? String(localized: "封面：开") : String(localized: "封面：关"))
                        .font(.yy(size: 11.5, weight: .medium))
                        .foregroundStyle(YYColor.t1)
                        .padding(.horizontal, 9)
                        .padding(.vertical, 5)
                        .background(
                            coverBg,
                            in: RoundedRectangle(cornerRadius: 8, style: .continuous)
                        )
                        .overlay(RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(border, lineWidth: 0.75))
                }
                .buttonStyle(.plain)

                Spacer(minLength: 4)

                Button {
                    onClose()
                    openCaptionSettingsWindow()
                } label: {
                    HStack(spacing: 3) {
                        Text("完整设置与字样册")
                        Image(systemName: "arrow.right")
                            .font(.system(size: 9.5, weight: .medium))
                    }
                    .font(.yy(size: 11.5, weight: .medium))
                    .foregroundStyle(YYColor.t1)
                }
                .buttonStyle(.plain)
            }
        }
        .padding(14)
        .frame(width: MacCaptionPanelController.quickSheetWidth)
        .overlay(RoundedRectangle(cornerRadius: YYUI.sheetRadius, style: .continuous).strokeBorder(border, lineWidth: 1))
        // The outer shadow lives on the sheet's own background shape only. A `.shadow` on the
        // whole sheet would also be cast by every opaque child, giving each style card a big
        // soft shadow that the settings grid does not have.
        .background(
            RoundedRectangle(cornerRadius: YYUI.sheetRadius, style: .continuous)
                .fill(YYColor.card)
                .shadow(color: .black.opacity(scheme == .dark ? 0.42 : 0.10), radius: 16, y: 7)
        )
    }

    private func backdropSection(border: Color) -> some View {
        VStack(alignment: .leading, spacing: 7) {
            HStack {
                Text("背景材质")
                    .font(.yy(size: 11, weight: .medium))
                    .foregroundStyle(YYColor.t2)
                Spacer()
                Text("透度 \(Int((engine.backdropOpacity * 100).rounded()))%")
                    .font(.yy(size: 11).monospacedDigit())
                    .foregroundStyle(YYColor.t2)
            }

            HStack(spacing: 6) {
                ForEach(CaptionBackdropPreset.allCases) { preset in
                    backdropSwatchButton(preset: preset, border: border)
                }
            }

            HStack(spacing: 8) {
                Text("清透")
                    .font(.yy(size: 10.5))
                    .foregroundStyle(YYColor.t2)
                Slider(
                    value: Binding(
                        get: { engine.backdropOpacity },
                        set: { engine.backdropOpacity = $0 }
                    ),
                    in: 0.45...0.96
                )
                .controlSize(.small)
                Text("凝实")
                    .font(.yy(size: 10.5))
                    .foregroundStyle(YYColor.t2)
            }
        }
    }

    private func backdropSwatchButton(preset: CaptionBackdropPreset, border: Color) -> some View {
        let selected = engine.backdrop == preset
        let strokeColor: Color = selected ? Color.accentColor : border
        let bgFill: Color = selected ? YYColor.t1.opacity(scheme == .dark ? 0.11 : 0.055) : .clear
        return Button {
            withAnimation(.easeOut(duration: 0.16)) {
                engine.backdrop = preset
            }
        } label: {
            VStack(spacing: 4) {
                RoundedRectangle(cornerRadius: 5, style: .continuous)
                    .fill(CaptionBackdropPalette.swatchGradient(for: preset))
                    .frame(width: 28, height: 17)
                    .overlay(
                        RoundedRectangle(cornerRadius: 5, style: .continuous)
                            .strokeBorder(Color.primary.opacity(0.14), lineWidth: 0.6)
                    )
                Text(preset.displayName)
                    .font(.yy(size: 10.5, weight: selected ? .semibold : .regular))
                    .foregroundStyle(selected ? YYColor.t1 : YYColor.t2)
            }
            .frame(maxWidth: .infinity)
            .padding(.vertical, 5)
            .background(bgFill, in: RoundedRectangle(cornerRadius: 8, style: .continuous))
            .overlay(
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .strokeBorder(strokeColor, lineWidth: selected ? 1.15 : 0.75)
            )
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
    }

    private func sheetMiniBtn(_ title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.yy(size: 11.5, weight: .medium))
                .foregroundStyle(YYColor.t1)
                .padding(.horizontal, 8)
                .padding(.vertical, 4)
                .contentShape(.rect)
        }
        .buttonStyle(.plain)
    }
}
#endif
