#if os(iOS)
import AVFoundation
import AVKit
import CoreMedia
import CoreVideo
import Foundation
import os
import UIKit
import YuyueCore

/// Cross-app floating Book-Lyrics on iOS / iPadOS via Picture-in-Picture (`AVPictureInPictureController`
/// backed by `AVSampleBufferDisplayLayer`). Renders crisp typography frames reflecting the active
/// `CaptionSettings` (style colour, font, size, accent, secondary line, speaker) and connects PiP play/pause/skip controls.
///
/// The 17 styles themselves are drawn by the WebView renderer, but PiP runs while 语阅 is in the
/// background, where WebKit stops painting, so a snapshot-fed PiP would freeze. The frame is drawn
/// here instead: each style tints the card and the sung word with its signature colour, and 竖排
/// switches the frame to a portrait card with vertical columns (PiP follows the frame's shape).
@Observable
final class IOSCaptionPiPController: NSObject, AVPictureInPictureControllerDelegate, AVPictureInPictureSampleBufferPlaybackDelegate {
    static let shared = IOSCaptionPiPController()

    private(set) var isPiPActive = false
    private(set) var isSupported = AVPictureInPictureController.isPictureInPictureSupported()

    @ObservationIgnored private weak var engine: CaptionEngine?
    @ObservationIgnored private var displayLayer: AVSampleBufferDisplayLayer?
    @ObservationIgnored private var pipController: AVPictureInPictureController?
    @ObservationIgnored private var hostView: UIView?
    @ObservationIgnored private var renderTimer: Timer?
    @ObservationIgnored private var lastRenderedProgress: Double = -1
    @ObservationIgnored private var lastVertical = false
    /// Thread-safe mirror of `engine.isPlaying` for synchronous `nonisolated` AVKit playback queries.
    @ObservationIgnored nonisolated private let playingLock = OSAllocatedUnfairLock(initialState: false)

    private override init() {
        super.init()
    }

    func attach(engine: CaptionEngine) {
        self.engine = engine
        let playing = engine.isPlaying
        playingLock.withLock { $0 = playing }
        engine.onVisibilityChanged = { [weak self] visible in
            guard let self else { return }
            self.syncPiPConfiguration()
            if !visible, self.isPiPActive {
                self.stopPiP()
            }
        }
        engine.onLineOrSettingsChanged = { [weak self] _ in
            guard let self else { return }
            self.syncPiPConfiguration()
            self.syncRenderTimerForPlayback()
            self.enqueueCurrentFrame(force: true)
            self.pipController?.invalidatePlaybackState()
        }
        engine.onProgressUpdated = { [weak self] _ in
            guard let self else { return }
            self.syncPlayingSnapshot()
            self.syncRenderTimerForPlayback()
            self.enqueueCurrentFrame(force: false)
        }
    }

    /// Starts or stops system Picture-in-Picture floating lyrics.
    func togglePiP() {
        if isPiPActive {
            stopPiP()
        } else {
            startPiP()
        }
    }

    func startPiP() {
        guard AVPictureInPictureController.isPictureInPictureSupported() else { return }
        if let engine, !engine.isSessionActive {
            engine.refreshCatalog()
        }
        setupPiPIfNeeded()
        syncPiPConfiguration()
        enqueueCurrentFrame(force: true)
        pipController?.invalidatePlaybackState()
        pipController?.startPictureInPicture()
    }

    func stopPiP() {
        pipController?.stopPictureInPicture()
        isPiPActive = false
        engine?.isExternallyPresented = false
        stopRenderTimer()
    }

    private func syncPlayingSnapshot() {
        let playing = engine?.isPlaying ?? false
        playingLock.withLock { $0 = playing }
    }

    private func syncPiPConfiguration() {
        syncPlayingSnapshot()
        pipController?.canStartPictureInPictureAutomaticallyFromInline = engine?.settings.enabled ?? false
    }

    private func syncRenderTimerForPlayback() {
        if isPiPActive, engine?.isPlaying == true {
            startRenderTimer()
        } else {
            stopRenderTimer()
        }
    }

    private func setupPiPIfNeeded() {
        guard pipController == nil else { return }
        let layer = AVSampleBufferDisplayLayer()
        layer.frame = CGRect(x: 0, y: 0, width: 320, height: 112)
        layer.videoGravity = .resizeAspect

        let view = UIView(frame: CGRect(x: -400, y: -200, width: 320, height: 112))
        view.isHidden = false
        view.alpha = 0.01
        view.isUserInteractionEnabled = false
        view.layer.addSublayer(layer)

        if let windowScene = UIApplication.shared.connectedScenes.compactMap({ $0 as? UIWindowScene }).first,
           let window = windowScene.windows.first(where: \.isKeyWindow) ?? windowScene.windows.first {
            window.addSubview(view)
        }

        let contentSource = AVPictureInPictureController.ContentSource(
            sampleBufferDisplayLayer: layer,
            playbackDelegate: self
        )
        let controller = AVPictureInPictureController(contentSource: contentSource)
        controller.delegate = self
        controller.canStartPictureInPictureAutomaticallyFromInline = engine?.settings.enabled ?? false

        self.displayLayer = layer
        self.hostView = view
        self.pipController = controller
    }

    private func startRenderTimer() {
        guard renderTimer == nil else { return }
        let t = Timer(timeInterval: 0.12, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.enqueueCurrentFrame(force: false) }
        }
        RunLoop.main.add(t, forMode: .common)
        renderTimer = t
    }

    private func stopRenderTimer() {
        renderTimer?.invalidate()
        renderTimer = nil
    }

    private func enqueueCurrentFrame(force: Bool) {
        guard let displayLayer, let engine else { return }
        if !force, !isPiPActive { return }
        if !force, abs(engine.progress - lastRenderedProgress) < 0.015 { return }
        lastRenderedProgress = engine.progress
        let vertical = engine.settings.style.isVertical
        if vertical != lastVertical {
            lastVertical = vertical
            let size = vertical ? CGSize(width: 112, height: 268) : CGSize(width: 320, height: 112)
            hostView?.frame.size = size
            displayLayer.frame = CGRect(origin: .zero, size: size)
            displayLayer.flush()
        }

        guard let sample = Self.renderLyricSampleBuffer(engine: engine) else { return }
        if displayLayer.status == .failed {
            displayLayer.flush()
        }
        displayLayer.sampleBufferRenderer.enqueue(sample)
    }

    // MARK: - AVPictureInPictureControllerDelegate

    func pictureInPictureControllerDidStartPictureInPicture(_ pictureInPictureController: AVPictureInPictureController) {
        isPiPActive = true
        engine?.isExternallyPresented = true
        syncPiPConfiguration()
        syncRenderTimerForPlayback()
        enqueueCurrentFrame(force: true)
    }

    func pictureInPictureControllerDidStopPictureInPicture(_ pictureInPictureController: AVPictureInPictureController) {
        isPiPActive = false
        engine?.isExternallyPresented = false
        stopRenderTimer()
    }

    func pictureInPictureController(
        _ pictureInPictureController: AVPictureInPictureController,
        restoreUserInterfaceForPictureInPictureStopWithCompletionHandler completionHandler: @escaping (Bool) -> Void
    ) {
        engine?.triggerJumpToSource()
        completionHandler(true)
    }

    // MARK: - AVPictureInPictureSampleBufferPlaybackDelegate

    nonisolated func pictureInPictureController(_ pictureInPictureController: AVPictureInPictureController, setPlaying playing: Bool) {
        playingLock.withLock { $0 = playing }
        Task { @MainActor [weak self] in
            guard let self, let engine = self.engine else { return }
            if engine.isPlaying != playing {
                engine.onTogglePlay?()
            }
            self.syncPlayingSnapshot()
            self.syncRenderTimerForPlayback()
            self.pipController?.invalidatePlaybackState()
        }
    }

    nonisolated func pictureInPictureControllerTimeRangeForPlayback(_ pictureInPictureController: AVPictureInPictureController) -> CMTimeRange {
        CMTimeRange(start: .zero, duration: CMTime(seconds: 60, preferredTimescale: 600))
    }

    nonisolated func pictureInPictureControllerIsPlaybackPaused(_ pictureInPictureController: AVPictureInPictureController) -> Bool {
        !playingLock.withLock { $0 }
    }

    nonisolated func pictureInPictureController(_ pictureInPictureController: AVPictureInPictureController, didTransitionToRenderSize newRenderSize: CMVideoDimensions) {
        Task { @MainActor [weak self] in
            self?.enqueueCurrentFrame(force: true)
        }
    }

    nonisolated func pictureInPictureController(_ pictureInPictureController: AVPictureInPictureController, skipByInterval skipInterval: CMTime, completion completionHandler: @escaping () -> Void) {
        let forward = skipInterval.seconds >= 0
        Task { @MainActor [weak self] in
            if forward {
                self?.engine?.onNext?()
            } else {
                self?.engine?.onPrevious?()
            }
        }
        completionHandler()
    }

    // MARK: - Frame Rendering (松烟深色高辨识画中画帧)

    private static func renderLyricSampleBuffer(engine: CaptionEngine) -> CMSampleBuffer? {
        let vertical = engine.settings.style.isVertical
        let width = vertical ? 320 : 768
        let height = vertical ? 768 : 256
        let attrs: [CFString: Any] = [
            kCVPixelBufferCGImageCompatibilityKey: true,
            kCVPixelBufferCGBitmapContextCompatibilityKey: true,
            kCVPixelBufferIOSurfacePropertiesKey: [:],
        ]
        var pbOpt: CVPixelBuffer?
        guard CVPixelBufferCreate(kCFAllocatorDefault, width, height, kCVPixelFormatType_32BGRA, attrs as CFDictionary, &pbOpt) == kCVReturnSuccess,
              let pb = pbOpt else { return nil }

        CVPixelBufferLockBaseAddress(pb, [])
        defer { CVPixelBufferUnlockBaseAddress(pb, []) }

        guard let ctx = CGContext(
            data: CVPixelBufferGetBaseAddress(pb),
            width: width,
            height: height,
            bitsPerComponent: 8,
            bytesPerRow: CVPixelBufferGetBytesPerRow(pb),
            space: CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGBitmapInfo.byteOrder32Little.rawValue | CGImageAlphaInfo.premultipliedFirst.rawValue
        ) else { return nil }

        UIGraphicsPushContext(ctx)
        defer { UIGraphicsPopContext() }

        // Flip to UIKit top-down coordinates
        ctx.translateBy(x: 0, y: CGFloat(height))
        ctx.scaleBy(x: 1, y: -1)

        // Backdrop surface matching the user's chosen `CaptionBackdropPreset` (冰雾 / 墨玻 / 素笺 / 松烟 / 暮靛).
        let windowStyle = UIApplication.shared.connectedScenes
            .compactMap { $0 as? UIWindowScene }
            .first?
            .windows
            .first?
            .traitCollection
            .userInterfaceStyle
        let systemDark = (windowStyle ?? UITraitCollection.current.userInterfaceStyle) == .dark
        let pal = CaptionBackdropPalette.resolve(
            preset: engine.backdrop,
            systemDark: systemDark,
            opacity: 1.0,
            hovered: false,
            customHex: engine.customBgColorHex,
            textTheme: engine.bgTextTheme
        )
        let darkSurface = pal.darkSurface
        let fullRect = CGRect(x: 0, y: 0, width: width, height: height)
        UIColor(red: pal.fillRGB.0, green: pal.fillRGB.1, blue: pal.fillRGB.2, alpha: 1).setFill()
        UIRectFill(fullRect)
        if let file = engine.bgImage,
           let path = Papers.shared.imagePath(for: file),
           let uiImg = UIImage(contentsOfFile: path) {
            ctx.saveGState()
            let alpha = CGFloat(min(1.0, max(0.10, engine.bgImageOpacity)))
            switch engine.bgImageMode {
            case .stretch:
                uiImg.draw(in: fullRect, blendMode: .normal, alpha: alpha)
            case .tile:
                ctx.setAlpha(alpha)
                uiImg.drawAsPattern(in: fullRect)
            case .cover:
                let imgSize = uiImg.size
                if imgSize.width > 0, imgSize.height > 0 {
                    let scale = max(fullRect.width / imgSize.width, fullRect.height / imgSize.height)
                    let dw = imgSize.width * scale
                    let dh = imgSize.height * scale
                    let drawRect = CGRect(
                        x: (fullRect.width - dw) * 0.5,
                        y: (fullRect.height - dh) * 0.5,
                        width: dw,
                        height: dh
                    )
                    uiImg.draw(in: drawRect, blendMode: .normal, alpha: alpha)
                }
            }
            ctx.restoreGState()
            (darkSurface ? UIColor(red: 12 / 255, green: 14 / 255, blue: 18 / 255, alpha: 0.28)
                         : UIColor(red: 252 / 255, green: 250 / 255, blue: 246 / 255, alpha: 0.28)).setFill()
            UIRectFillUsingBlendMode(fullRect, .normal)
        }
        let signature = uiColor(hex: engine.settings.style.signatureHex)
        // Use `.normal` blend mode — `UIRectFill` defaults to `.copy`, which would replace the
        // opaque backdrop with a 5–8% alpha wash over black.
        signature.withAlphaComponent(darkSurface ? 0.08 : 0.04).setFill()
        UIRectFillUsingBlendMode(fullRect, .normal)

        let live = engine.displayLine
        let visual = engine.resolvedBookVisual(for: live)
        let tone = CaptionClothTone.forKey(live.bookTitle.isEmpty ? "yuyue" : live.bookTitle)
        let spans = live.text == engine.line.text && !engine.tokenSpans.isEmpty
            ? engine.tokenSpans
            : captionTokenTimings(text: live.text)

        let family = FontShelf.shared.family(engine.settings.fontId)
        let mainFont = family.flatMap { UIFont(name: $0, size: 32) } ?? UIFont.systemFont(ofSize: 32, weight: .semibold)
        let subFont = family.flatMap { UIFont(name: $0, size: 20) } ?? UIFont.systemFont(ofSize: 20, weight: .regular)
        let readColor = UIColor(red: pal.primaryInkRGB.0, green: pal.primaryInkRGB.1, blue: pal.primaryInkRGB.2, alpha: 1)
        let customAccent = engine.settings.accentHex.trimmingCharacters(in: .whitespacesAndNewlines)
        let accentUI = customAccent.isEmpty
            ? UIColor(red: pal.defaultAccentRGB.0, green: pal.defaultAccentRGB.1, blue: pal.defaultAccentRGB.2, alpha: 1)
            : uiColor(hex: customAccent)
        let unreadAlpha = max(darkSurface ? 0.56 : 0.52, min(0.88, CGFloat(engine.settings.unreadOpacity) / 100.0 + (darkSurface ? 0.08 : 0.04)))
        let unreadColor = readColor.withAlphaComponent(unreadAlpha)
        let mutedColor = readColor.withAlphaComponent(darkSurface ? 0.62 : 0.58)
        let trackColor = readColor.withAlphaComponent(darkSurface ? 0.18 : 0.15)
        let p = engine.isSessionActive ? engine.progress : 0.0

        if !engine.isSessionActive {
            drawIdleCard(
                size: CGSize(width: width, height: height),
                vertical: vertical,
                hasBooks: engine.hasPlayableBooks,
                read: readColor,
                muted: mutedColor,
                accent: accentUI
            )
            return makeSample(pb)
        }

        if vertical {
            drawVerticalCard(
                engine: engine, live: live, spans: spans, family: family,
                size: CGSize(width: width, height: height),
                progress: p,
                accent: accentUI, read: readColor, unread: unreadColor, muted: mutedColor, track: trackColor
            )
            return makeSample(pb)
        }

        let showCover = engine.effectiveShowCover
        let textX: CGFloat
        if showCover {
            // Left clean standing hardcover (114×158px) with tight recessed paper edge & 1px blind-deboss spine crease
            let bookRect = CGRect(x: 38, y: 34, width: 114, height: 158)
            let edgeRect = CGRect(x: bookRect.maxX - 1, y: bookRect.minY + 3, width: 4.5, height: bookRect.height - 6)
            (darkSurface ? UIColor(red: 44 / 255, green: 47 / 255, blue: 54 / 255, alpha: 1)
                         : UIColor(red: 248 / 255, green: 247 / 255, blue: 244 / 255, alpha: 1)).setFill()
            UIBezierPath(roundedRect: edgeRect, cornerRadius: 2).fill()

            let coverPath = UIBezierPath(
                roundedRect: bookRect,
                byRoundingCorners: [.topRight, .bottomRight],
                cornerRadii: CGSize(width: 7, height: 7)
            )
            ctx.saveGState()
            coverPath.addClip()
            if let cgCover = Thumbnail.cached(visual.coverPath, maxPixels: 240)
                ?? visual.coverPath.flatMap({ UIImage(contentsOfFile: $0)?.cgImage })
            {
                UIImage(cgImage: cgCover).draw(in: bookRect)
            } else {
                UIColor(red: tone.midRGB.0, green: tone.midRGB.1, blue: tone.midRGB.2, alpha: 1).setFill()
                UIRectFill(bookRect)
                let inkUI = UIColor(red: tone.inkRGB.0, green: tone.inkRGB.1, blue: tone.inkRGB.2, alpha: 0.94)
                inkUI.withAlphaComponent(0.24).setStroke()
                let insetFrame = UIBezierPath(roundedRect: bookRect.insetBy(dx: 8, dy: 8), cornerRadius: 1.5)
                insetFrame.lineWidth = 1
                insetFrame.stroke()
                let titlePara = NSMutableParagraphStyle()
                titlePara.alignment = .center
                titlePara.lineBreakMode = .byTruncatingTail
                NSAttributedString(string: live.bookTitle.isEmpty ? "语阅" : live.bookTitle, attributes: [
                    .font: UIFont(name: "Songti SC", size: 17) ?? UIFont.systemFont(ofSize: 16, weight: .medium),
                    .foregroundColor: inkUI,
                    .paragraphStyle: titlePara,
                ]).draw(in: bookRect.insetBy(dx: 14, dy: 42))
            }
            // Single fine blind-deboss spine crease
            UIColor(white: 0, alpha: 0.18).setFill()
            UIRectFillUsingBlendMode(CGRect(x: bookRect.minX + 7, y: bookRect.minY, width: 1.2, height: bookRect.height), .normal)
            UIColor(white: 1, alpha: 0.18).setFill()
            UIRectFillUsingBlendMode(CGRect(x: bookRect.minX + 8.2, y: bookRect.minY, width: 1.0, height: bookRect.height), .normal)
            ctx.restoreGState()

            (darkSurface ? UIColor(white: 1, alpha: 0.14) : UIColor(white: 0, alpha: 0.12)).setStroke()
            coverPath.lineWidth = 1
            coverPath.stroke()

            // Single-ink ReadingRule progress line beneath the standing cover
            let trackRect = CGRect(x: bookRect.minX, y: bookRect.maxY + 18, width: bookRect.width + 2, height: 1.5)
            trackColor.setFill()
            UIRectFillUsingBlendMode(trackRect, .normal)
            let fillRect = CGRect(x: trackRect.minX, y: bookRect.maxY + 17.4, width: max(4, trackRect.width * CGFloat(p)), height: 2.6)
            accentUI.setFill()
            UIBezierPath(roundedRect: fillRect, cornerRadius: 1.3).fill()

            textX = bookRect.maxX + 34
        } else {
            textX = 38
        }

        // Right editorial lyric column (full width when cover is hidden or in empty standby)
        let textW: CGFloat = CGFloat(width) - textX - 34
        let para = NSMutableParagraphStyle()
        para.alignment = showCover ? .left : .center
        para.lineBreakMode = .byTruncatingTail
        para.lineSpacing = 4

        let drawOpts: NSStringDrawingOptions = [.usesLineFragmentOrigin, .truncatesLastVisibleLine]

        let eyebrow = [live.bookTitle, live.chapterTitle].filter { !$0.isEmpty }.joined(separator: " · ")
        if !eyebrow.isEmpty {
            NSAttributedString(string: eyebrow, attributes: [
                .font: UIFont.systemFont(ofSize: 17, weight: .regular),
                .foregroundColor: mutedColor,
                .paragraphStyle: para,
            ]).draw(with: CGRect(x: textX, y: 28, width: textW, height: 24), options: drawOpts, context: nil)
        }

        let attrMain = NSMutableAttributedString()
        for sp in spans {
            let color: UIColor
            if p > 0 && p >= sp.startRatio && p <= sp.endRatio {
                color = accentUI
            } else if p > 0 && p > sp.endRatio {
                color = readColor
            } else if p == 0 {
                color = readColor
            } else {
                color = unreadColor
            }
            attrMain.append(NSAttributedString(string: sp.text, attributes: [
                .font: mainFont,
                .foregroundColor: color,
                .paragraphStyle: para,
            ]))
        }
        attrMain.draw(with: CGRect(x: textX, y: 64, width: textW, height: 94), options: drawOpts, context: nil)

        let sub = !live.translation.isEmpty ? live.translation : live.nextText
        if engine.settings.rows >= 2 && !sub.isEmpty {
            let subPara = NSMutableParagraphStyle()
            subPara.alignment = para.alignment
            subPara.lineBreakMode = .byTruncatingTail
            NSAttributedString(string: sub, attributes: [
                .font: subFont,
                .foregroundColor: readColor.withAlphaComponent(darkSurface ? 0.68 : 0.64),
                .paragraphStyle: subPara,
            ]).draw(with: CGRect(x: textX, y: 168, width: textW, height: 28), options: drawOpts, context: nil)
        }

        let metaLine = [live.seqLabel, live.speaker].filter { !$0.isEmpty }.joined(separator: "  ")
        if !metaLine.isEmpty {
            NSAttributedString(string: metaLine, attributes: [
                .font: UIFont.monospacedDigitSystemFont(ofSize: 16, weight: .medium),
                .foregroundColor: mutedColor,
                .paragraphStyle: para,
            ]).draw(with: CGRect(x: textX, y: 206, width: textW, height: 24), options: drawOpts, context: nil)
        }

        return makeSample(pb)
    }

    /// 竖笺 in PiP: title along the top, the line in right-to-left vertical columns, progress hairline at the side.
    private static func drawVerticalCard(
        engine: CaptionEngine,
        live: CaptionLiveLine,
        spans: [CaptionTokenSpan],
        family: String?,
        size: CGSize,
        progress p: Double,
        accent: UIColor,
        read: UIColor,
        unread: UIColor,
        muted: UIColor,
        track: UIColor
    ) {
        let title = live.bookTitle.isEmpty ? String(localized: "悬浮书词") : live.bookTitle
        let para = NSMutableParagraphStyle()
        para.alignment = .center
        para.lineBreakMode = .byTruncatingTail
        NSAttributedString(string: title, attributes: [
            .font: UIFont.systemFont(ofSize: 22, weight: .semibold),
            .foregroundColor: muted,
            .paragraphStyle: para,
        ]).draw(in: CGRect(x: 20, y: 28, width: size.width - 40, height: 30))

        // Progress hairline under the title.
        let trackRect = CGRect(x: 28, y: 72, width: size.width - 56, height: 1.5)
        track.setFill()
        UIRectFillUsingBlendMode(trackRect, .normal)
        accent.setFill()
        UIBezierPath(roundedRect: CGRect(x: trackRect.minX, y: trackRect.minY - 0.6, width: max(4, trackRect.width * CGFloat(p)), height: 2.6), cornerRadius: 1.3).fill()

        // Vertical columns, right to left.
        let fontSize: CGFloat = 34
        let font = family.flatMap { UIFont(name: $0, size: fontSize) } ?? UIFont.systemFont(ofSize: fontSize, weight: .semibold)
        let step = fontSize * 1.18
        let colGap = fontSize * 1.5
        let top: CGFloat = 104
        let bottom = size.height - 36
        let perColumn = max(1, Int((bottom - top) / step))
        var x = size.width - 40 - fontSize
        var row = 0
        for sp in spans {
            let color: UIColor = p == 0 ? read : (p >= sp.startRatio && p <= sp.endRatio ? accent : (p > sp.endRatio ? read : unread))
            for ch in sp.text {
                if ch == " " || ch == "\n" { continue }
                if row == perColumn {
                    row = 0
                    x -= colGap
                    if x < 8 { return }
                }
                let glyph = NSAttributedString(string: String(ch), attributes: [.font: font, .foregroundColor: color])
                let g = glyph.size()
                glyph.draw(at: CGPoint(x: x + (fontSize - g.width) / 2, y: top + CGFloat(row) * step))
                row += 1
            }
        }
    }

    /// Honest idle PiP frame when nothing is playing (never forces an arbitrary book from the library).
    private static func drawIdleCard(
        size: CGSize,
        vertical: Bool,
        hasBooks: Bool,
        read: UIColor,
        muted: UIColor,
        accent: UIColor
    ) {
        let para = NSMutableParagraphStyle()
        para.alignment = .center
        para.lineBreakMode = .byTruncatingTail

        let eyebrow = String(localized: "语阅 · 悬浮书词")
        let title = hasBooks ? String(localized: "暂未朗读") : String(localized: "书架暂无可朗读的书")
        let subtitle = hasBooks
            ? String(localized: "回到语阅选一本书，即可开始伴听")
            : String(localized: "导入书籍后，即可在画中画伴听")

        if vertical {
            NSAttributedString(string: eyebrow, attributes: [
                .font: UIFont.systemFont(ofSize: 18, weight: .medium),
                .foregroundColor: muted,
                .paragraphStyle: para,
            ]).draw(in: CGRect(x: 20, y: 240, width: size.width - 40, height: 28))
            NSAttributedString(string: title, attributes: [
                .font: UIFont.systemFont(ofSize: 30, weight: .semibold),
                .foregroundColor: read,
                .paragraphStyle: para,
            ]).draw(in: CGRect(x: 20, y: 310, width: size.width - 40, height: 80))
            NSAttributedString(string: subtitle, attributes: [
                .font: UIFont.systemFont(ofSize: 19, weight: .regular),
                .foregroundColor: accent,
                .paragraphStyle: para,
            ]).draw(in: CGRect(x: 24, y: 410, width: size.width - 48, height: 84))
            return
        }

        NSAttributedString(string: eyebrow, attributes: [
            .font: UIFont.systemFont(ofSize: 18, weight: .medium),
            .foregroundColor: muted,
            .paragraphStyle: para,
        ]).draw(in: CGRect(x: 40, y: 52, width: size.width - 80, height: 26))
        NSAttributedString(string: title, attributes: [
            .font: UIFont.systemFont(ofSize: 32, weight: .semibold),
            .foregroundColor: read,
            .paragraphStyle: para,
        ]).draw(in: CGRect(x: 40, y: 96, width: size.width - 80, height: 46))
        NSAttributedString(string: subtitle, attributes: [
            .font: UIFont.systemFont(ofSize: 21, weight: .regular),
            .foregroundColor: accent,
            .paragraphStyle: para,
        ]).draw(in: CGRect(x: 40, y: 158, width: size.width - 80, height: 34))
    }

    private static func makeSample(_ pb: CVPixelBuffer) -> CMSampleBuffer? {
        var formatDescOpt: CMVideoFormatDescription?
        guard CMVideoFormatDescriptionCreateForImageBuffer(allocator: kCFAllocatorDefault, imageBuffer: pb, formatDescriptionOut: &formatDescOpt) == noErr,
              let formatDesc = formatDescOpt else { return nil }

        var timing = CMSampleTimingInfo(
            duration: CMTime(value: 1, timescale: 10),
            presentationTimeStamp: CMClockGetTime(CMClockGetHostTimeClock()),
            decodeTimeStamp: .invalid
        )
        var sampleOpt: CMSampleBuffer?
        guard CMSampleBufferCreateReadyWithImageBuffer(
            allocator: kCFAllocatorDefault,
            imageBuffer: pb,
            formatDescription: formatDesc,
            sampleTiming: &timing,
            sampleBufferOut: &sampleOpt
        ) == noErr, let sample = sampleOpt else { return nil }

        if let attachments = CMSampleBufferGetSampleAttachmentsArray(sample, createIfNecessary: true) {
            let dict = unsafeBitCast(CFArrayGetValueAtIndex(attachments, 0), to: CFMutableDictionary.self)
            CFDictionarySetValue(
                dict,
                Unmanaged.passUnretained(kCMSampleAttachmentKey_DisplayImmediately).toOpaque(),
                Unmanaged.passUnretained(kCFBooleanTrue).toOpaque()
            )
        }
        return sample
    }

    private static func uiColor(hex: String) -> UIColor {
        let clean = hex.trimmingCharacters(in: CharacterSet(charactersIn: "#"))
        guard clean.count == 6, let val = UInt32(clean, radix: 16) else {
            return UIColor(red: 143 / 255, green: 169 / 255, blue: 194 / 255, alpha: 1)
        }
        return UIColor(
            red: CGFloat((val >> 16) & 0xFF) / 255.0,
            green: CGFloat((val >> 8) & 0xFF) / 255.0,
            blue: CGFloat(val & 0xFF) / 255.0,
            alpha: 1
        )
    }
}
#endif
