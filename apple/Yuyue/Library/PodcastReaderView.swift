import CoreText
import SwiftUI
import UniformTypeIdentifiers
import YuyueCore
#if os(macOS)
import AppKit
#else
import UIKit
#endif

/// Podcast Episode Listening-Reading View ("访谈书页"):
/// - Top bar: `返回收听台` back button on the left; right tools with `26pt` recessed
///   segmented track switch (`英文原声` | `原声线中文` | `双语助教`), `盲听` pill (inline `6pt` blur on non-hovered
///   turns), and `原声划线` pill with bookmark glyph.
/// - Right-edge detached floating circular drawer triggers (`原声书摘 · 稍后听` + `声音卡 · 本机整理`,
///   zero layout jump on hover) and floating stationery side drawer (`PodcastDrawerContentView`).
/// - Centered `650pt` editorial sheet: show emblem kicker, `25pt` Songti title, meta bar, rounded
///   inset ad-fold bar (`已静默折叠 1 段赞助口播 · 展开`), and 2-column timestamp + speaker/serif turns with soft sage
///   active highlight (`PodcastStyle.rowTintWash`) and `1.6pt` dotted vocabulary underlines.
/// - Floating inline popover (`310pt` wide, `14pt` radius) anchored directly beneath the
///   clicked dotted word (`word /phonetic/`, Songti contextual definition, `语境释义`, `+ 收进生词本`) or inline book
///   source pill.
struct PodcastReaderView: View {
    let library: Library
    let issueID: String
    var onOpenBook: ((BookSource) -> Void)? = nil
    var onSelectIssue: ((String) -> Void)? = nil
    let onClose: () -> Void

    struct VocabEntry: Equatable, Identifiable {
        var id: String { word.lowercased() }
        let word: String
        let phonetic: String
        let meaning: String
        let zhTerm: String?
    }

    struct BookSource: Equatable {
        let bookID: String
        let position: Position?

        func open(in library: Library) -> Bool {
            if let position { return library.open(bookID, at: position) }
            guard let book = library.book(bookID) else { return false }
            return library.open(book, nil)
        }
    }

    enum InlinePopoverKind: Equatable {
        case vocab(VocabEntry)
        case source(book: BookSource?, bookTitle: String, lockNote: String, quote: String)
    }

    struct InlinePopoverState: Equatable {
        let sentenceID: String
        var anchorRect: CGRect? = nil
        let kind: InlinePopoverKind
    }

    @State private var listenOnly = false
    @State private var importingSubtitle = false
    @State private var subtitleRequest: Task<Void, Never>?
    @State private var readHighlightStyle: ReadHighlightStyle = .text
    @State private var readHighlightColor: String?
    @AppStorage("podcast.stepGuideSeen") private var stepGuideSeen = false
    @State private var stepGuideOpen = false
    @State private var listenCardOpen = false
    @State private var expandedSkipIndices: Set<Int> = []
    @State private var interrupting = false
    @State private var shadowingRequest: ShadowingPracticeRequest?
    @State private var shadowingClipTask: Task<Void, Never>?
    @State private var shadowingSavedRate: Float?
    private var shadowing: Bool { shadowingRequest != nil }
    @State private var interruptQuestion = ""
    @State private var sendingInterrupt = false
    @State private var latestInterruptReply: PodcastInterrupt?
    @State private var edition: PodcastEdition = .full
    @State private var track: PodcastTrack = .original
    @State private var scrubbingValue: Double?
    @State private var hoverScrubSec: Double?
    @State private var hoveringScrub = false
    @State private var hoveredControl: String?
    @State private var hoveredSentenceID: String?
    @State private var hoveredVocabID: String?
    @State private var peekedSentenceID: String?
    @State private var clipFlash = false
    @State private var clipFlashTask: Task<Void, Never>?

    // Right-edge floating circular triggers & stationery side drawer
    @State private var drawerOpen = false
    @State private var drawerTab: PodcastDrawerTab = .clips
    @State private var hasNewClipDot = false
    @State private var hoveredDrawerTrigger: PodcastDrawerTab?

    // Inline vocabulary / book-source popover & geometry tracking
    @State private var activePopover: InlinePopoverState?
    /// Non-observable reference store so per-row `onGeometryChange` during scroll never invalidates `body`.
    @State private var sentenceFrameBox = PodcastSentenceFrameBox()
    @State private var lookedUpPhonetics: [String: String] = [:]
    @State private var wordRectStore = PodcastWordRectStore()
    @State private var sheetWidth: CGFloat = 650
    // Saved vocabulary cache & sheet width
    @State private var savedVocabWords: [VocabWord] = []
    @State private var savedWordsSet: Set<String> = []

    @FocusState private var interruptFocused: Bool
    @Namespace private var readerTrackNS

    @Environment(\.colorScheme) private var scheme
    #if os(macOS)
    @Environment(\.shelfHeaderInset) private var headerInset
    #endif
    @AppStorage("appearance.tint") private var tintID = YYTint.byDefault.id
    private var tint: YYTint { YYTint.resolve(tintID) }

    private static let subtitleContentTypes: [UTType] = {
        var types: [UTType] = [.json, .plainText]
        for ext in ["srt", "vtt", "lrc"] {
            if let t = UTType(filenameExtension: ext) {
                types.append(t)
            }
        }
        return types
    }()

    private var hub: PodcastHub { library.podcastHub }
    private var currentPaper: YYPaper { scheme == .dark ? .kaminight : .kami }
    private var issue: PodcastIssue? { hub.issue(issueID) }
    private var isActive: Bool { hub.activeIssueID == issueID }
    private var allSentences: [MagazineSentence] { hub.sentences(for: issueID) }
    private var highlightIDs: Set<String> { hub.highlightSet(for: issueID) }
    private var issueInterrupts: [PodcastInterrupt] { hub.interrupts(for: issueID) }
    private var issueClips: [PodcastClip] { hub.clips(for: issueID) }

    private var shownSentences: [MagazineSentence] {
        if edition == .highlights, !highlightIDs.isEmpty {
            return allSentences.filter { highlightIDs.contains($0.id) }
        }
        return allSentences
    }

    private var displayedTime: Double {
        if let scrubbingValue { return scrubbingValue }
        return isActive ? hub.currentTime : (issue?.positionSec ?? 0)
    }

    private var totalDuration: Double {
        if isActive, hub.duration > 0 { return hub.duration }
        return Double(issue?.durationSec ?? 0)
    }

    /// Active sentence ID even when paused, without subscribing the whole transcript view to 4Hz `hub.currentTime`.
    private var currentActiveSentenceID: String? {
        let spoken = shownSentences.filter { $0.skipReason == nil }
        if let scrubbingValue {
            return spoken.first(where: { scrubbingValue >= $0.t0 && scrubbingValue <= $0.t1 })?.id
                ?? spoken.last(where: { scrubbingValue >= $0.t0 })?.id
                ?? spoken.first?.id
        }
        if isActive, let liveID = hub.activeSentenceID {
            return liveID
        }
        let pos = issue?.positionSec ?? 0
        if let match = spoken.first(where: { pos >= $0.t0 && pos <= $0.t1 }) {
            return match.id
        }
        if let before = spoken.last(where: { pos >= $0.t0 }) {
            return before.id
        }
        return spoken.first?.id
    }

    var body: some View {
        Group {
            if let issue {
                GeometryReader { geo in
                    let h = geo.size.height
                    ZStack(alignment: .trailing) {
                        VStack(spacing: 0) {
                            topBar(issue)

                            magazineColumn(issue)
                                .overlay(alignment: .bottom) {
                                    LinearGradient(colors: [YYColor.fade0, YYColor.bg], startPoint: .top, endPoint: .bottom)
                                        .frame(height: 14)
                                        .allowsHitTesting(false)
                                }

                            #if os(macOS)
                            if !interrupting && !shadowing && !shownSentences.isEmpty && hub.stepMode && !listenCardOpen && (!stepGuideSeen || stepGuideOpen) {
                                MacStepGuideRibbon(
                                    paper: currentPaper,
                                    tint: tint,
                                    highlightLabel: String(localized: "原声划线")
                                ) {
                                    stepGuideSeen = true
                                    withAnimation(YYMotion.standard) { stepGuideOpen = false }
                                }
                                .padding(.horizontal, 20)
                                .padding(.bottom, 8)
                                .transition(.move(edge: .bottom).combined(with: .opacity))
                            }
                            #endif

                            slimPlayerDock(issue)
                        }
                        .overlay(alignment: .bottom) {
                            interruptOverlay(issue)
                        }
                        .frame(maxWidth: .infinity, maxHeight: .infinity)

                        #if os(iOS)
                        if hub.stepMode && !shownSentences.isEmpty && !interrupting && !shadowing {
                            PhoneStepCapsule(
                                paper: currentPaper,
                                playing: isActive && hub.isPlaying,
                                showsGuide: !stepGuideSeen,
                                onPrevious: { hub.handleStepControl(.previous, for: issue) },
                                onPlayPause: { hub.handleStepControl(.playPause, for: issue) },
                                onNext: { hub.handleStepControl(.next, for: issue) },
                                onReplay: { hub.handleStepControl(.replayCurrent, for: issue) },
                                onExpandChrome: { listenCardOpen = true },
                                onDismissGuide: { stepGuideSeen = true }
                            )
                        }
                        #endif

                        #if os(macOS)
                        // Right-Edge Detached Floating Circular Drawer Triggers (`.index-tabs`)
                        if !drawerOpen {
                            rightEdgeCircularTriggers
                                .padding(.trailing, 12)
                                .offset(y: -h * 0.04)
                                .transition(.move(edge: .trailing).combined(with: .opacity))
                        }

                        // Floating Stationery Side Drawer (`.harbor-drawer`)
                        if drawerOpen {
                            Color.black.opacity(scheme == .dark ? 0.28 : 0.08)
                                .ignoresSafeArea()
                                .onTapGesture { closeDrawer() }
                                .transition(.opacity)

                            PodcastDrawerContentView(
                                library: library,
                                tab: $drawerTab,
                                onOpenIssue: { targetID in
                                    closeDrawer()
                                    if targetID != issue.id {
                                        onSelectIssue?(targetID)
                                    }
                                },
                                onClose: closeDrawer
                            )
                            .frame(width: 386)
                            .clipShape(RoundedRectangle(cornerRadius: 15, style: .continuous))
                            .overlay(
                                RoundedRectangle(cornerRadius: 15, style: .continuous)
                                    .strokeBorder(scheme == .dark ? Color.white.opacity(0.12) : YYColor.line, lineWidth: 0.5)
                            )
                            .shadow(
                                color: scheme == .dark ? Color.black.opacity(0.55) : Color(yy: YYRGBA(30, 26, 20, 0.16)),
                                radius: 26,
                                y: 10
                            )
                            .padding(14)
                            .transition(.move(edge: .trailing).combined(with: .opacity))
                        }
                        #endif
                    }
                }
                .background(YYColor.bg)
                #if os(macOS)
                .ignoresSafeArea(.container, edges: .top)
                #endif
                .animation(YYMotion.standard, value: interrupting)
                .animation(YYMotion.standard, value: drawerOpen)
                .animation(YYMotion.quick, value: clipFlash)
                .animation(YYMotion.quick, value: activePopover)
                .onAppear {
                    edition = issue.edition
                    track = issue.track
                    reloadSavedWords()
                    reloadReadHighlight()
                    #if DEBUG
                    let dbg = UserDefaults.standard.string(forKey: "debugPodcast")
                    if dbg == "reader-coach" { track = .coach }
                    if dbg == "reader-orig" { track = .original }
                    if dbg == "reader-interrupt" { interrupting = true }
                    if dbg == "reader-reply" {
                        interrupting = true
                        latestInterruptReply = issueInterrupts.first
                    }
                    #endif
                }
                .onReceive(NotificationCenter.default.publisher(for: .vocabChanged)) { _ in
                    reloadSavedWords()
                }
                .onReceive(NotificationCenter.default.publisher(for: .readerSettingsChanged)) { _ in
                    reloadReadHighlight()
                }
                .onReceive(NotificationCenter.default.publisher(for: .readHighlightChanged)) { _ in
                    reloadReadHighlight()
                }
                .task(id: "\(issueID):\(allSentences.count)") {
                    await lookupMissingCoachPhonetics()
                }
                .task(id: "\(issueID):\(hub.isTranscribingIssueID == nil ? 1 : 0):\(hub.issue(issueID).map { hub.canAutoTranscribe($0) } == true ? 1 : 0)") {
                    guard allSentences.isEmpty, let cur = hub.issue(issueID) else { return }
                    await hub.ensureTranscriptIfNeeded(for: cur)
                }
                .yyFilePicker(
                    isPresented: $importingSubtitle,
                    contentTypes: Self.subtitleContentTypes,
                    onPick: { url in
                        Task {
                            let count = await hub.importSubtitle(from: url, for: issueID)
                            #if os(iOS)
                            Library.removeInboxCopy(url)
                            #endif
                            if count > 0 {
                                showToast(String(localized: "已导入字幕（共 \(count) 句），支持逐字逐行跟读"))
                            } else if let note = hub.lastNotice {
                                showToast(note)
                            }
                        }
                    },
                    onFailure: { error in
                        showToast(Library.message(for: error))
                    }
                )
                .onChange(of: issueID) { previous, _ in
                    stopSubtitleWork(for: previous)
                }
                .onDisappear {
                    stopSubtitleWork(for: issueID)
                    stopPodcastShadowingPlayback()
                    hub.stopVoiceInterrupt(cancel: true)
                    hub.stopSpeakingInterruptAnswer()
                }
                .shadowingPracticeHost(request: Binding(
                    get: { shadowingRequest },
                    set: { next in
                        if next == nil { stopPodcastShadowingPlayback() }
                        shadowingRequest = next
                    }
                ))
                #if !os(macOS)
                .sheet(isPresented: $listenCardOpen) {
                    PodcastListenCard(
                        hub: hub,
                        issue: issue,
                        hasSentences: !shownSentences.isEmpty,
                        remainingMinutes: remainingMinutesAtRate(displayedTime),
                        listenOnly: listenOnly,
                        readHighlightStyle: readHighlightStyle,
                        readHighlightColor: readHighlightColor,
                        onUpdateHighlight: { applyReadHighlight($0) },
                        onToggleStepMode: { on in
                            hub.setStepMode(on, for: issue.id)
                            if on && shownSentences.isEmpty {
                                showToast(String(localized: "已开启逐句模式 · 字幕生成就绪后自动生效"))
                            }
                        },
                        onToggleBlind: { toggleBlindListen() },
                        onOpenShadowing: {
                            listenCardOpen = false
                            DispatchQueue.main.asyncAfter(deadline: .now() + 0.25) {
                                openPodcastShadowing(issue)
                            }
                        }
                    )
                    .presentationDetents([.medium, .large])
                    .presentationDragIndicator(.visible)
                    .presentationBackground(YYColor.card)
                }
                #endif
            } else {
                ContentUnavailableView(String(localized: "该期节目已不存在或已被移除"), systemImage: "headphones")
            }
        }
        #if os(macOS)
        .background {
            PodcastReaderKeyMonitor { event, inPopover in
                handleMacKey(event, inPopover: inPopover)
            }
        }
        #endif
    }

    #if os(macOS)
    /// Intercepts podcast reader shortcuts at the window / popover level before AppKit/SwiftUI
    /// dispatches arrow keys to `MacShelfView`'s focusable sidebar (`onMoveCommand`).
    private func handleMacKey(_ event: NSEvent, inPopover: Bool) -> Bool {
        guard event.modifierFlags.intersection([.command, .option, .control]).isEmpty else { return false }

        let responder = event.window?.firstResponder
        if responder is NSText {
            // While typing in the inline interrupt bar, allow Esc (when not cancelling IME composition)
            // to close the interrupt bar; pass all other keys through to the text editor.
            if event.keyCode == 53, interrupting, interruptFocused, !inPopover {
                if let textView = responder as? NSTextView, textView.hasMarkedText() {
                    return false
                }
                closeInterrupt()
                return true
            }
            return false
        }

        if inPopover {
            guard listenCardOpen else { return false }
            if event.keyCode == 53 {
                withAnimation(YYMotion.quick) { listenCardOpen = false }
                return true
            }
            if (event.keyCode == 123 || event.keyCode == 124), responder is NSSlider {
                return false
            }
        } else if event.keyCode == 53 {
            if activePopover != nil {
                withAnimation(YYMotion.quick) { activePopover = nil }
                return true
            }
            if listenCardOpen {
                withAnimation(YYMotion.quick) { listenCardOpen = false }
                return true
            }
            if drawerOpen {
                closeDrawer()
                return true
            }
            if interrupting {
                closeInterrupt()
                return true
            }
            return false
        }

        if drawerOpen { return false }
        guard let issue else { return false }

        switch event.keyCode {
        case 126: // ↑ previous sentence
            if !shownSentences.isEmpty && hub.stepMode {
                hub.handleStepControl(.previous, for: issue)
                return true
            }
            // Never let ↑ escape to MacShelfView's sidebar navigation while reading an episode.
            return !inPopover
        case 125: // ↓ next sentence
            if !shownSentences.isEmpty && hub.stepMode {
                hub.handleStepControl(.next, for: issue)
                return true
            }
            // Never let ↓ escape to MacShelfView's sidebar navigation while reading an episode.
            return !inPopover
        case 123: // ← replay current sentence
            if !shownSentences.isEmpty && hub.stepMode {
                hub.handleStepControl(.replayCurrent, for: issue)
                return true
            }
            return false
        case 124: // → finish current sentence
            if !shownSentences.isEmpty && hub.stepMode {
                hub.handleStepControl(.finishCurrent, for: issue)
                return true
            }
            return false
        case 49: // Space play / pause
            if hub.stepMode && !shownSentences.isEmpty {
                hub.handleStepControl(.playPause, for: issue)
            } else {
                hub.selectAndPlay(issue)
            }
            return true
        default:
            break
        }

        guard let key = event.charactersIgnoringModifiers?.lowercased() else { return false }
        switch key {
        case "h":
            if hub.stepMode && !shownSentences.isEmpty {
                triggerClipMoment()
                return true
            }
            return false
        case "[":
            if !shownSentences.isEmpty {
                hub.stepSentence(by: -1, for: issue)
                return true
            }
            return false
        case "]":
            if !shownSentences.isEmpty {
                hub.stepSentence(by: 1, for: issue)
                return true
            }
            return false
        case "i" where !inPopover:
            if interrupting {
                closeInterrupt()
            } else {
                beginInterrupt()
            }
            return true
        case "1" where !inPopover && supportsDub(issue):
            switchTrack(.original, for: issue)
            return true
        case "2" where !inPopover && supportsDub(issue):
            switchTrack(.dub, for: issue)
            return true
        case "3" where !inPopover && supportsDub(issue):
            switchTrack(.coach, for: issue)
            return true
        default:
            return false
        }
    }
    #endif

    private func stopPodcastShadowingPlayback() {
        let wasShadowing = shadowingRequest != nil || shadowingClipTask != nil || shadowingSavedRate != nil
        shadowingClipTask?.cancel()
        shadowingClipTask = nil
        ShadowingSpeaker.shared.stopSpeech()
        if let saved = shadowingSavedRate {
            shadowingSavedRate = nil
            hub.rate = saved
        }
        if wasShadowing && hub.isPlaying {
            hub.pause()
        }
    }

    private func openPodcastShadowing(_ issue: PodcastIssue) {
        let sentences = shownSentences
        guard !sentences.isEmpty else {
            showToast(String(localized: "字幕生成就绪后即可开启跟读"))
            return
        }
        if interrupting { dismissInterruptWithoutResume() }
        hub.pause()
        let startIdx = sentences.firstIndex(where: { $0.id == currentActiveSentenceID }) ?? 0
        let sentenceByID = Dictionary(uniqueKeysWithValues: sentences.map { ($0.id, $0) })
        let items = sentences.map { s in
            let parts = [PodcastFormat.clock(s.t0), s.speaker?.trimmingCharacters(in: .whitespacesAndNewlines)]
                .compactMap { $0?.isEmpty == false ? $0 : nil }
            return ShadowingPracticeItem(
                id: s.id,
                text: s.textOrig,
                durationSec: max(0.0, s.t1 - s.t0),
                subtitle: parts.joined(separator: " · "),
                translation: s.textTrans
            )
        }
        let req = ShadowingPracticeRequest(
            mode: .stream,
            items: items,
            initialIndex: startIdx,
            fullText: items[startIdx].text,
            contextSentence: nil,
            initialWordInfo: nil,
            language: issue.language,
            dataDir: library.dataDir,
            onPlayOriginal: { item, rate, isWordDrill, progress, onFinish in
                shadowingClipTask?.cancel()
                shadowingClipTask = nil
                ShadowingSpeaker.shared.stopSpeech()
                if isWordDrill {
                    if hub.isPlaying { hub.pause() }
                    let lang = ShadowingTextSplitter.effectiveLanguage(language: issue.language, text: item.text)
                    ShadowingSpeaker.shared.speak(text: item.text, language: lang, voice: nil, rate: rate, onProgress: progress, onFinish: onFinish)
                    return
                }
                guard let target = sentenceByID[item.id] else {
                    onFinish(false)
                    return
                }
                if shadowingSavedRate == nil {
                    shadowingSavedRate = hub.rate
                }
                hub.rate = rate
                hub.jump(to: target, in: issue)
                let span = max(0.35, target.t1 - target.t0)
                let maxWaitSec = max(8.0, span / Double(max(0.5, rate)) + 10.0)
                let deadline = Date().addingTimeInterval(maxWaitSec)
                let startedAt = Date()
                shadowingClipTask = Task { @MainActor in
                    var sawPlaying = false
                    while !Task.isCancelled {
                        if hub.activeIssueID != issue.id {
                            onFinish(false)
                            return
                        }
                        if hub.isPlaying {
                            sawPlaying = true
                            if target.t1 > target.t0, (target.t0...target.t1).contains(hub.currentTime) {
                                progress(.fraction((hub.currentTime - target.t0) / (target.t1 - target.t0)))
                            }
                        }
                        if Date().timeIntervalSince(startedAt) >= 0.12 && hub.currentTime >= target.t1 - 0.04 {
                            hub.pause()
                            onFinish(sawPlaying)
                            return
                        }
                        if sawPlaying && !hub.isPlaying && Date().timeIntervalSince(startedAt) > 0.4 {
                            onFinish(false)
                            return
                        }
                        if Date() >= deadline {
                            hub.pause()
                            onFinish(false)
                            return
                        }
                        try? await Task.sleep(for: .milliseconds(50))
                    }
                }
            },
            onStopOriginal: {
                stopPodcastShadowingPlayback()
            },
            onLookupWord: { word in
                let clean = ShadowingTextSplitter.cleanLookupToken(word)
                guard !clean.isEmpty else { return nil }
                if let entry = (try? library.core.lookUp(word: clean)) ?? nil {
                    let sys = SystemDictionary.define(clean)
                    return ShadowingWordInfo(phonetic: sys?.phonetic, meaning: entry.summary)
                }
                if let sys = SystemDictionary.define(clean) {
                    let pos = sys.partOfSpeech.map { "\($0) " } ?? ""
                    return ShadowingWordInfo(phonetic: sys.phonetic, meaning: pos + sys.meaning)
                }
                return nil
            },
            isWordSaved: nil,
            onToggleVocab: nil
        )
        withAnimation(YYMotion.quick) {
            shadowingRequest = req
        }
    }

    // MARK: - Top Bar (`.rd-top` on Mac, `.mob-rd-top` + `.mob-rd-track` on iPhone)

    @ViewBuilder
    private func topBar(_ issue: PodcastIssue) -> some View {
        #if os(macOS)
        HStack(spacing: 16) {
            Button(action: onClose) {
                HStack(spacing: 5) {
                    Image(systemName: "chevron.left")
                        .font(.system(size: 11.5, weight: .semibold))
                    Text("返回收听台")
                        .font(.yy(size: 12.5, weight: .medium))
                }
                .foregroundStyle(hoveredControl == "back" ? YYColor.t1 : YYColor.t2)
                .padding(.leading, 6)
                .padding(.trailing, 10)
                .padding(.vertical, 5)
                .background(
                    RoundedRectangle(cornerRadius: 8, style: .continuous)
                        .fill(hoveredControl == "back" ? YYColor.inset : Color.clear)
                )
                .contentShape(.rect)
            }
            .buttonStyle(.plain)
            .onHover { over in
                hoveredControl = over ? "back" : (hoveredControl == "back" ? nil : hoveredControl)
            }

            Spacer(minLength: 12)

            // `.rd-tools`: document-level controls only (`track switch` + `字幕`);
            // playback modes (`逐句模式` / `盲听`) live inside the bottom player bar.
            HStack(spacing: 8) {
                if supportsDub(issue) {
                    readerTrackSwitch(issue)
                } else {
                    Text(studioAccentNote(issue))
                        .font(.yy(size: 11.5))
                        .foregroundStyle(YYColor.t2)
                        .padding(.horizontal, 6)
                }

                subtitleMenuPill(issue)
            }
        }
        .frame(height: 52)
        .padding(.top, 8)
        .padding(.leading, headerInset > 0 ? 52 : 36)
        .padding(.trailing, 32)
        .background(YYColor.bg)
        .overlay(alignment: .bottom) {
            Rectangle().fill(YYColor.line).frame(height: 0.5)
        }
        #else
        VStack(spacing: 0) {
            // `.mob-rd-top`
            HStack(spacing: 12) {
                Button(action: onClose) {
                    HStack(spacing: 5) {
                        Image(systemName: "chevron.left")
                            .font(.system(size: 12, weight: .semibold))
                        Text("播客")
                            .font(.yy(size: 13, weight: .medium))
                    }
                    .foregroundStyle(YYColor.t2)
                    .padding(.vertical, 5)
                    .contentShape(.rect)
                }
                .buttonStyle(.plain)

                Spacer(minLength: 8)

                subtitleMenuPill(issue)
            }
            .padding(.horizontal, 14)
            .padding(.vertical, 10)
            .background(YYColor.bg)
            .overlay(alignment: .bottom) {
                Rectangle().fill(YYColor.line).frame(height: 0.5)
            }

            // `.mob-rd-track`: only shown for bilingual track switch or studio/empty subtitle status
            if supportsDub(issue) || shownSentences.isEmpty || issue.studioKind != nil {
                HStack(spacing: 8) {
                    if supportsDub(issue) {
                        readerTrackSwitch(issue)
                    } else {
                        Text(studioAccentNote(issue))
                            .font(.yy(size: 11.5))
                            .foregroundStyle(YYColor.t2)
                    }
                    Spacer(minLength: 6)
                    if supportsDub(issue) {
                        Text("同句无缝切轨")
                            .font(.yy(size: 11))
                            .foregroundStyle(YYColor.t3)
                    } else if shownSentences.isEmpty {
                        let subBusy = hub.isTranscribingIssueID == issue.id || hub.fetchingTranscriptIssueID == issue.id
                        Text(subBusy ? String(localized: "正在自动生成字幕…") : String(localized: "无字幕时自动生成"))
                            .font(.yy(size: 11))
                            .foregroundStyle(subBusy ? tint.accent : YYColor.t3)
                    }
                }
                .padding(.horizontal, 14)
                .padding(.vertical, 8)
                .background(YYColor.card)
                .overlay(alignment: .bottom) {
                    Rectangle().fill(YYColor.line).frame(height: 0.5)
                }
            }
        }
        #endif
    }

    private func toggleBlindListen() {
        withAnimation(YYMotion.quick) {
            listenOnly.toggle()
            peekedSentenceID = nil
        }
    }

    private func stopSubtitleWork(for id: String) {
        subtitleRequest?.cancel()
        subtitleRequest = nil
        hub.cancelTranscription(for: id)
    }

    private func generateSubtitles(for id: String) {
        guard let job = hub.startTranscription(issueID: id) else { return }
        subtitleRequest?.cancel()
        subtitleRequest = Task {
            await job.value
            guard !Task.isCancelled, !job.isCancelled else { return }
            if let note = hub.lastNotice { showToast(note) }
        }
    }

    private func subtitleMenuPill(_ issue: PodcastIssue) -> some View {
        let isBusy = hub.isTranscribingIssueID == issue.id || hub.fetchingTranscriptIssueID == issue.id
        let hasAudio = (issue.localAudioPath?.isEmpty == false) || (issue.audioUrl?.isEmpty == false)
        let title = isBusy ? String(localized: "字幕生成中…") : String(localized: "字幕")
        return Menu {
            if hasAudio {
                if hub.isTranscribingIssueID == issue.id {
                    Button(role: .destructive) {
                        hub.cancelTranscription()
                        showToast(String(localized: "已取消生成字幕"))
                    } label: {
                        Label(String(localized: "取消生成字幕"), systemImage: "xmark.circle")
                    }
                } else {
                    Button {
                        generateSubtitles(for: issue.id)
                    } label: {
                        Label(
                            shownSentences.isEmpty
                                ? String(localized: "立即生成逐字字幕")
                                : String(localized: "重新生成逐字字幕"),
                            systemImage: "waveform"
                        )
                    }
                }
            }

            if let remoteURL = issue.transcriptUrl, !remoteURL.isEmpty {
                Button {
                    subtitleRequest?.cancel()
                    subtitleRequest = Task {
                        await hub.fetchRemoteTranscript(
                            for: issue.id,
                            urlString: remoteURL,
                            mime: issue.transcriptMime ?? remoteURL
                        )
                        guard !Task.isCancelled else { return }
                        if let note = hub.lastNotice { showToast(note) }
                    }
                } label: {
                    Label(String(localized: "拉取节目官方字幕"), systemImage: "arrow.down.circle")
                }
            }

            Divider()

            Button {
                importingSubtitle = true
            } label: {
                Label(String(localized: "改用本地字幕文件（SRT / VTT / LRC / JSON）…"), systemImage: "doc.text")
            }
        } label: {
            HStack(spacing: 4.5) {
                PodcastGlyphView(glyph: .transcriptLines, size: 11.5, lineWidth: 1.4)
                Text(title)
                    .font(.yy(size: 11.5, weight: isBusy ? .medium : .regular))
                    .lineLimit(1)
                    .fixedSize(horizontal: true, vertical: false)
            }
            .foregroundStyle(isBusy ? tint.accent : YYColor.t1)
            .padding(.horizontal, 10)
            .frame(height: 26)
            .background(Capsule().fill(YYColor.card))
            .overlay(Capsule().strokeBorder(PodcastStyle.pillBorder(scheme), lineWidth: 0.5))
            .shadow(color: PodcastStyle.pillShadow(scheme), radius: 1.5, y: 1)
            .contentShape(Capsule())
        }
        #if os(macOS)
        .menuStyle(.button)
        #endif
        .buttonStyle(.plain)
    }

    private func reloadReadHighlight() {
        let s = (try? library.core.readerSettings()) ?? .standard
        readHighlightStyle = s.readHighlight ?? .text
        readHighlightColor = s.readHighlightColor
    }

    private func applyReadHighlight(_ edit: (inout ReaderSettings) -> Void) {
        var next = (try? library.core.readerSettings()) ?? .standard
        edit(&next)
        readHighlightStyle = next.readHighlight ?? .text
        readHighlightColor = next.readHighlightColor
        try? library.core.setReaderSettings(settings: next)
        NotificationCenter.default.post(name: .readerSettingsChanged, object: nil)
        NotificationCenter.default.post(name: .readHighlightChanged, object: nil)
    }

    private func remainingMinutesAtRate(_ liveTime: Double) -> Int {
        let leftSec = max(0, totalDuration - liveTime)
        return max(1, Int((leftSec / Double(max(0.5, hub.rate)) / 60.0).rounded()))
    }

    /// Unified bottom-player button that pops up the Book-Reader-identical `PodcastListenCard`
    /// (speed slider, 朗读高亮 visual subpage, 逐句模式 / 盲听 tiles) using Book Reader's quiet
    /// recessed neutral pill styling (no speed number clutter).
    private func listenCardTriggerButton(_ issue: PodcastIssue, liveTime: Double) -> some View {
        let paper = currentPaper
        let isHovered = hoveredControl == "listenCard"
        let stepOn = hub.stepMode && !shownSentences.isEmpty
        let isPlayingNow = isActive && hub.isPlaying
        let accent = paper.isEink ? paper.ink : tint.accent
        let fill: Color = if listenCardOpen {
            paper.line.opacity(0.85)
        } else if isHovered {
            paper.ink.opacity(paper.isDark ? 0.13 : 0.085)
        } else {
            paper.isEink ? paper.bg : paper.ink.opacity(paper.isDark ? 0.07 : 0.045)
        }
        let borderColor: Color = paper.isEink
            ? paper.line
            : paper.ink.opacity(paper.isDark ? 0.10 : 0.06)

        let labelText: String = if stepOn && listenOnly {
            "\(String(localized: "逐句")) · \(String(localized: "盲听"))"
        } else if stepOn {
            String(localized: "逐句模式")
        } else if listenOnly {
            String(localized: "盲听")
        } else {
            String(localized: "播客")
        }

        let btn = Button {
            withAnimation(YYMotion.quick) {
                listenCardOpen.toggle()
            }
        } label: {
            HStack(spacing: 5) {
                if stepOn {
                    Image(systemName: "arrow.down.to.line")
                        .font(.yy(size: 10, weight: .semibold))
                        .foregroundStyle(accent)
                } else if listenOnly {
                    Image(systemName: "eye.slash")
                        .font(.yy(size: 10, weight: .semibold))
                        .foregroundStyle(accent)
                } else if isPlayingNow {
                    SpeakingBars(paused: false)
                        .frame(width: 11, height: 10)
                } else {
                    Image(systemName: "headphones")
                        .font(.yy(size: 10, weight: .semibold))
                        .foregroundStyle(paper.ink2)
                }
                Text(labelText)
                    .font(.yy(size: 11.5, weight: .medium))
                    .foregroundStyle(paper.ink)
                    .lineLimit(1)
                Image(systemName: "chevron.up")
                    .font(.yy(size: 9, weight: .semibold))
                    .foregroundStyle(paper.ink2.opacity(0.85))
                    .rotationEffect(.degrees(listenCardOpen ? 180 : 0))
                    .animation(YYMotion.quick, value: listenCardOpen)
            }
            .padding(.horizontal, 9)
            .frame(height: 28)
            .background(fill, in: RoundedRectangle(cornerRadius: 9, style: .continuous))
            .overlay(
                RoundedRectangle(cornerRadius: 9, style: .continuous)
                    .strokeBorder(borderColor, lineWidth: 0.5)
            )
            .contentShape(RoundedRectangle(cornerRadius: 9, style: .continuous))
        }
        .buttonStyle(.plain)
        .fixedSize()
        #if os(macOS)
        .onHover { over in hoveredControl = over ? "listenCard" : (hoveredControl == "listenCard" ? nil : hoveredControl) }
        .animation(YYMotion.quick, value: isHovered)
        .help(String(localized: "播客：速度、音量、朗读高亮、逐句模式、盲听"))
        .popover(isPresented: $listenCardOpen, arrowEdge: .top) {
            PodcastListenCard(
                hub: hub,
                issue: issue,
                hasSentences: !shownSentences.isEmpty,
                remainingMinutes: remainingMinutesAtRate(liveTime),
                listenOnly: listenOnly,
                readHighlightStyle: readHighlightStyle,
                readHighlightColor: readHighlightColor,
                onUpdateHighlight: { applyReadHighlight($0) },
                onToggleStepMode: { on in
                    hub.setStepMode(on, for: issue.id)
                    if on && shownSentences.isEmpty {
                        showToast(String(localized: "已开启逐句模式 · 字幕生成就绪后自动生效"))
                    }
                },
                onToggleBlind: { toggleBlindListen() },
                onOpenShadowing: {
                    listenCardOpen = false
                    openPodcastShadowing(issue)
                }
            )
            .presentationBackground(YYColor.card)
        }
        #endif
        return btn
    }

    /// `.seg-switch`: `height: 26pt` (`22pt` inner pill + `2pt` padding), exact prototype proportions.
    private func readerTrackSwitch(_ issue: PodcastIssue) -> some View {
        let origTitle = issue.language.lowercased().hasPrefix("en")
            ? String(localized: "英文原声")
            : String(localized: "原声")
        let options: [(PodcastTrack, String)] = [
            (.original, origTitle),
            (.dub, String(localized: "原声线中文")),
            (.coach, String(localized: "双语助教")),
        ]
        return HStack(spacing: 2) {
            ForEach(options, id: \.0) { item, label in
                let isOn = track == item
                Button {
                    switchTrack(item, for: issue)
                } label: {
                    Text(label)
                        .font(.yy(size: 11, weight: isOn ? .semibold : .medium))
                        .foregroundStyle(isOn ? tint.accent : YYColor.t3)
                        .lineLimit(1)
                        .fixedSize(horizontal: true, vertical: false)
                        .padding(.horizontal, 9)
                        .frame(height: 22)
                        .background {
                            if isOn {
                                Capsule()
                                    .fill(YYColor.card)
                                    .overlay(Capsule().strokeBorder(YYColor.line, lineWidth: 0.5))
                                    .shadow(color: PodcastStyle.pillShadow(scheme), radius: 1.5, y: 1)
                                    .matchedGeometryEffect(id: "readerTrackPill", in: readerTrackNS)
                            }
                        }
                        .contentShape(Capsule())
                }
                .buttonStyle(.plain)
            }
        }
        .padding(2)
        .background(YYColor.inset, in: Capsule())
        .overlay(Capsule().strokeBorder(YYColor.line, lineWidth: 0.5))
        .fixedSize(horizontal: true, vertical: false)
    }

    private func switchTrack(_ newTrack: PodcastTrack, for issue: PodcastIssue) {
        withAnimation(YYMotion.quick) {
            track = newTrack
            activePopover = nil
        }
        hub.setViewMode(issueID: issue.id, edition: edition, track: newTrack)
        if let updated = hub.issue(issue.id) {
            hub.setTrack(newTrack, for: updated)
        }
        showToast(String(localized: "同句无缝切换：\(readerTrackLabel(newTrack, for: issue))"))
    }

    private func readerTrackLabel(_ t: PodcastTrack, for issue: PodcastIssue? = nil) -> String {
        switch t {
        case .original:
            if let issue, !issue.language.lowercased().hasPrefix("en") {
                return String(localized: "原声")
            }
            return String(localized: "英文原声")
        case .dub:
            return String(localized: "原声线中文")
        case .coach:
            return String(localized: "双语助教")
        }
    }

    private func supportsDub(_ issue: PodcastIssue) -> Bool {
        #if DEBUG
        if let dbg = UserDefaults.standard.string(forKey: "debugPodcast"),
           dbg == "reader-coach" || dbg == "reader-orig" {
            return true
        }
        #endif
        return hub.supportsTrackSwitch(issue)
    }

    private func studioAccentNote(_ issue: PodcastIssue) -> String {
        if let kind = issue.studioKind {
            return "\(kind.title) · 防剧透锁"
        }
        return shownSentences.isEmpty ? String(localized: "原声播放中") : String(localized: "原声 · 逐字稿对齐")
    }

    private func issueSubMeta(_ issue: PodcastIssue) -> String {
        let mins = max(1, Int(round(totalDuration / 60)))
        if issue.studioKind != nil {
            return String(localized: "\(mins) 分 · 防剧透")
        }
        let speakers = Set(allSentences.filter { $0.skipReason == nil }.compactMap(\.speaker)).count
        if speakers > 0 {
            return String(localized: "\(mins) 分 · 已识 \(max(2, speakers)) 位声纹")
        }
        return shownSentences.isEmpty
            ? String(localized: "\(mins) 分 · 原声播放")
            : String(localized: "\(mins) 分 · 逐字稿就绪")
    }

    // MARK: - Editorial Sheet & Transcript Turns (`.rd-scroll` + `.rd-sheet`)

    private func magazineColumn(_ issue: PodcastIssue) -> some View {
        ScrollViewReader { proxy in
            ScrollView {
                VStack(alignment: .leading, spacing: 0) {
                    // 1. `.rd-kicker`: Show emblem + show name + duration/speaker meta
                    HStack(spacing: 8) {
                        PodcastShowMark(
                            title: issue.studioKind != nil ? String(localized: "书房电台") : issue.showTitle,
                            artworkURL: issue.artworkUrl,
                            isStudio: issue.studioKind != nil,
                            size: 19
                        )
                        Text(issue.showTitle)
                        Text("·")
                        Text(issueSubMeta(issue))
                    }
                    .font(.yy(size: 12))
                    .foregroundStyle(YYColor.t3)
                    .padding(.bottom, 10)

                    // 2. `.rd-title`: 25pt Songti serif title
                    Text(issue.title)
                        .font(PodcastStyle.songti(25))
                        .foregroundStyle(YYColor.t1)
                        .lineSpacing(6)

                    // 3. `.rd-meta-bar`: current track + interaction hint + bottom 0.5pt hairline
                    HStack(spacing: 6) {
                        Text(
                            supportsDub(issue)
                                ? String(localized: "当前声轨：\(readerTrackLabel(track, for: issue))")
                                : studioAccentNote(issue)
                        )
                        Text("·")
                        Text(String(localized: "点任意词跳播跟读，点虚线词查词加入生词本"))
                    }
                    .font(.yy(size: 12))
                    .foregroundStyle(YYColor.t3)
                    .padding(.top, 10)
                    .padding(.bottom, 18)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .overlay(alignment: .bottom) {
                        Rectangle().fill(YYColor.line).frame(height: 0.5)
                    }
                    .padding(.bottom, 12)

                    if hub.isTranscribingIssueID == issue.id && !shownSentences.isEmpty {
                        transcribingProgressBanner(issue)
                            .padding(.bottom, 12)
                    }

                    if shownSentences.isEmpty {
                        l0ShownotesFallback(issue)
                            .padding(.top, 8)
                    } else {
                        transcriptList(issue)
                    }
                }
                .frame(maxWidth: 650, alignment: .leading)
                .coordinateSpace(name: "rdSheetSpace")
                .onGeometryChange(for: CGFloat.self) { geo in
                    geo.size.width
                } action: { newWidth in
                    if newWidth > 0 { sheetWidth = newWidth }
                }
                .overlay(alignment: .topLeading) {
                    if let pop = activePopover,
                       let sentRect = sentenceFrameBox.frames[pop.sentenceID],
                       let sent = shownSentences.first(where: { $0.id == pop.sentenceID }) {
                        let anchor = pop.anchorRect ?? sentRect
                        let popW: CGFloat = min(310, max(240, sheetWidth - 16))
                        let clampedX = max(0, min(sheetWidth - popW, anchor.midX - popW / 2))
                        inlinePopoverCard(pop, sentence: sent, issue: issue)
                            .frame(width: popW)
                            .offset(x: clampedX, y: anchor.maxY + 8)
                            .transition(.opacity.combined(with: .scale(scale: 0.96, anchor: .top)))
                            .zIndex(200)
                    }
                }
                #if os(macOS)
                .padding(.leading, 36)
                .padding(.trailing, 58)
                .padding(.top, 30)
                .padding(.bottom, 150)
                #else
                .padding(.horizontal, 18)
                .padding(.top, 18)
                .padding(.bottom, 140)
                #endif
                .frame(maxWidth: .infinity)
                .background(
                    Color.clear
                        .contentShape(.rect)
                        .onTapGesture {
                            if activePopover != nil {
                                withAnimation(YYMotion.quick) { activePopover = nil }
                            }
                        }
                )
            }
            .scrollIndicators(.never)
            .onChange(of: hub.activeSentenceID) { _, newID in
                if let newID {
                    withAnimation(YYMotion.standard) { proxy.scrollTo(newID, anchor: .center) }
                }
            }
        }
    }

    private func transcriptList(_ issue: PodcastIssue) -> some View {
        let activeID = currentActiveSentenceID
        return LazyVStack(alignment: .leading, spacing: 4) {
            ForEach(Array(shownSentences.enumerated()), id: \.element.id) { idx, sent in
                if sent.skipReason != nil {
                    adFoldRow(sent, index: idx)
                        .id(sent.id)
                } else {
                    turnRow(sent, issue: issue, isAct: activeID == sent.id)
                        .id(sent.id)
                }
            }
        }
    }

    /// `.rd-ad-fold`: Rounded 9pt `YYColor.inset` bar with `已静默折叠 1 段赞助口播（00:48）` on left and `展开` on right.
    private func adFoldRow(_ sent: MagazineSentence, index idx: Int) -> some View {
        let isExpanded = expandedSkipIndices.contains(idx)
        let durText = PodcastFormat.clock(max(1, sent.t1 - sent.t0))
        let summaryText: String = {
            if let trans = sent.textTrans, !trans.isEmpty {
                return trans
            }
            return String(localized: "已静默折叠 1 段赞助口播（\(durText)）")
        }()

        return Button {
            withAnimation(YYMotion.quick) {
                if isExpanded {
                    expandedSkipIndices.remove(idx)
                } else {
                    expandedSkipIndices.insert(idx)
                }
            }
        } label: {
            HStack(alignment: .top, spacing: 12) {
                VStack(alignment: .leading, spacing: 4) {
                    Text(summaryText)
                        .font(.yy(size: 11.5))
                        .foregroundStyle(YYColor.t3)
                    if isExpanded {
                        Text(sent.textOrig)
                            .font(.yy(size: 11.5))
                            .foregroundStyle(YYColor.t3.opacity(0.82))
                            .padding(.top, 2)
                    }
                }
                Spacer(minLength: 8)
                Text(isExpanded ? String(localized: "收起") : String(localized: "展开"))
                    .font(.yy(size: 11.5))
                    .foregroundStyle(YYColor.t3)
            }
            .padding(.horizontal, 12)
            .padding(.vertical, 8.5)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(YYColor.inset, in: RoundedRectangle(cornerRadius: 9, style: .continuous))
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .padding(.vertical, 8)
    }

    /// `.rd-turn`: 2-column row (`50pt` timestamp on left + speaker & serif text on right),
    /// active sage background card (`PodcastStyle.rowTintWash`), inline blind-mode blur,
    /// dotted vocabulary underlines (`.vocab-w`), and inline book source pills (`.src-link`).
    private func turnRow(_ sent: MagazineSentence, issue: PodcastIssue, isAct: Bool) -> some View {
        let isHov = hoveredSentenceID == sent.id
        let isPeeked = isHov || peekedSentenceID == sent.id
        let shouldBlur = listenOnly && !isPeeked
        let spk = speakerMeta(for: sent, issue: issue)
        let disp = turnDisplay(for: sent, issue: issue)

        return HStack(alignment: .top, spacing: 14) {
            #if os(macOS)
            Text(PodcastFormat.clock(sent.t0))
                .font(.yy(size: 11))
                .monospacedDigit()
                .foregroundStyle(YYColor.t3)
                .frame(width: 50, alignment: .leading)
                .padding(.top, 4)
            #endif

            VStack(alignment: .leading, spacing: 0) {
                // `.rd-spk`
                HStack(alignment: .firstTextBaseline, spacing: 8) {
                    Text(spk.name)
                        .font(.yy(size: 11.5, weight: .semibold))
                        .foregroundStyle(YYColor.t2)
                    #if os(macOS)
                    if !spk.tag.isEmpty {
                        Text(spk.tag)
                            .font(.yy(size: 11))
                            .foregroundStyle(YYColor.t3)
                    }
                    #else
                    Text(PodcastFormat.clock(sent.t0))
                        .font(.yy(size: 11))
                        .monospacedDigit()
                        .foregroundStyle(YYColor.t3)
                    #endif
                }
                .padding(.bottom, 5)

                // `.rd-text` + optional `.src-link`
                VStack(alignment: .leading, spacing: 7) {
                    if isAct && !shouldBlur {
                        PodcastActiveWordClock(
                            hub: hub,
                            isActiveIssue: isActive,
                            fallbackTime: issue.positionSec,
                            scrubbingValue: scrubbingValue,
                            words: resolvedSubtitleWords(for: disp.main, sentence: sent),
                            sentenceT0: sent.t0
                        ) { activeWordIdx in
                            decoratedSentenceText(
                                disp.main,
                                sentence: sent,
                                issue: issue,
                                activeWordIndex: activeWordIdx
                            )
                        }
                        .lineSpacing(10)
                        .multilineTextAlignment(.leading)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .onGeometryChange(for: CGRect.self) { geo in
                            geo.frame(in: .named("rdSheetSpace"))
                        } action: { rect in
                            sentenceFrameBox.frames[sent.id] = rect
                        }
                    } else {
                        decoratedSentenceText(
                            disp.main,
                            sentence: sent,
                            issue: issue,
                            activeWordIndex: nil
                        )
                        .lineSpacing(10)
                        .multilineTextAlignment(.leading)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .onGeometryChange(for: CGRect.self) { geo in
                            geo.frame(in: .named("rdSheetSpace"))
                        } action: { rect in
                            sentenceFrameBox.frames[sent.id] = rect
                        }
                    }

                    if let bTitle = sent.bookTitle, !bTitle.isEmpty {
                        sourceLinkPill(sentence: sent, bookTitle: bTitle)
                    }

                    // `.rd-text-sub` (shown in `双语助教` mode)
                    if let sub = disp.sub, !sub.isEmpty {
                        Text(sub)
                            .font(PodcastStyle.songti(13.5))
                            .foregroundStyle(YYColor.t2)
                            .lineSpacing(6)
                            .multilineTextAlignment(.leading)
                            .padding(.top, 2)
                    }
                }
                .blur(radius: shouldBlur ? 6 : 0)
                .opacity(shouldBlur ? 0.4 : (readHighlightStyle == .focus && !isAct ? 0.36 : 1.0))
                .animation(YYMotion.quick, value: shouldBlur)
                .animation(YYMotion.quick, value: isAct)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 13)
        .background(
            RoundedRectangle(cornerRadius: 11, style: .continuous)
                .fill(
                    isAct
                        ? PodcastStyle.rowTintWash(tint, scheme)
                        : (isHov ? YYColor.inset.opacity(0.55) : Color.clear)
                )
        )
        .padding(.horizontal, -12)
        .contentShape(.rect)
        .onTapGesture {
            selectTurn(sent, at: nil, issue: issue)
        }
        #if os(macOS)
        .onHover { over in
            withAnimation(YYMotion.quick) {
                hoveredSentenceID = over ? sent.id : (hoveredSentenceID == sent.id ? nil : hoveredSentenceID)
            }
        }
        #endif
    }

    private func selectTurn(_ sent: MagazineSentence, at time: Double? = nil, issue: PodcastIssue) {
        if listenOnly && peekedSentenceID != sent.id {
            withAnimation(YYMotion.quick) { peekedSentenceID = sent.id }
        }
        if activePopover != nil {
            withAnimation(YYMotion.quick) { activePopover = nil }
        }
        hub.jump(to: sent, at: time, in: issue)
    }

    private func resolvedSubtitleWords(for text: String, sentence sent: MagazineSentence) -> [SubtitleWord] {
        if text == sent.textOrig, !sent.words.isEmpty {
            return sent.words
        }
        if sent.t1 > sent.t0, !text.isEmpty {
            return estimateSubtitleWords(text: text, t0: sent.t0, t1: sent.t1)
        }
        return []
    }

    /// Pre-loads system dictionary phonetics for coachNote words off the main actor.
    private func lookupMissingCoachPhonetics() async {
        var missing: [(key: String, word: String)] = []
        var seen = Set<String>()
        for sent in allSentences {
            guard let note = sent.coachNote?.trimmingCharacters(in: .whitespacesAndNewlines), !note.isEmpty else { continue }
            let parts = note.split(maxSplits: 1, whereSeparator: { $0 == "：" || $0 == ":" })
            guard parts.count == 2 else { continue }
            let rawWord = String(parts[0]).trimmingCharacters(in: .whitespacesAndNewlines)
            let key = rawWord.lowercased()
            guard !key.isEmpty,
                  lookedUpPhonetics[key] == nil,
                  seen.insert(key).inserted else { continue }
            missing.append((key, rawWord))
        }
        guard !missing.isEmpty else { return }
        let found = await Self.resolvePhoneticsOffMain(missing)
        guard !Task.isCancelled, !found.isEmpty else { return }
        lookedUpPhonetics.merge(found) { _, new in new }
    }

    @concurrent nonisolated private static func resolvePhoneticsOffMain(_ pairs: [(key: String, word: String)]) async -> [String: String] {
        var out: [String: String] = [:]
        for (key, word) in pairs {
            if Task.isCancelled { break }
            if let ph = SystemDictionary.define(word)?.phonetic {
                out[key] = ph
            }
        }
        return out
    }

    private func speakerMeta(for sent: MagazineSentence, issue: PodcastIssue) -> (name: String, tag: String) {
        let raw = (sent.speaker ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let name = raw.isEmpty ? issue.showTitle : raw
        if issue.studioKind != nil {
            let tag = issue.language.lowercased().hasPrefix("en")
                ? String(localized: "温和英音")
                : String(localized: "本地声卡")
            return (name, tag)
        }
        if supportsDub(issue) {
            switch track {
            case .original:
                return (name, String(localized: "原声线 · 8.1s 采样"))
            case .dub:
                return (name, String(localized: "原声线克隆 · 保留原本韵律"))
            case .coach:
                return (name, String(localized: "原声线 + 双语助教"))
            }
        }
        return (name, String(localized: "原声"))
    }

    private func turnDisplay(for sent: MagazineSentence, issue: PodcastIssue) -> (main: String, sub: String?) {
        if !supportsDub(issue) {
            return (sent.textTrans ?? sent.textOrig, nil)
        }
        switch track {
        case .original:
            return (sent.textOrig, nil)
        case .dub:
            return (sent.textTrans ?? sent.textOrig, nil)
        case .coach:
            let sub = (sent.textTrans?.isEmpty == false) ? sent.textTrans : nil
            return (sent.textOrig, sub)
        }
    }

    // MARK: - Dotted Vocabulary Underlines (`.vocab-w`) & Book Source Pills (`.src-link`)

    private static func firstTermRange(of term: String, in text: String) -> Range<String.Index>? {
        if term.unicodeScalars.allSatisfy(\.isASCII) {
            let pattern = #"\b"# + NSRegularExpression.escapedPattern(for: term) + #"\b"#
            return text.range(of: pattern, options: [.regularExpression, .caseInsensitive])
        }
        return text.range(of: term, options: [.caseInsensitive])
    }

    private func vocabEntries(for sent: MagazineSentence) -> [VocabEntry] {
        var entries: [VocabEntry] = []
        var seen = Set<String>()

        // 1. Explicit coachNote ("word：meaning")
        if let note = sent.coachNote?.trimmingCharacters(in: .whitespacesAndNewlines), !note.isEmpty {
            let parts = note.split(maxSplits: 1, whereSeparator: { $0 == "：" || $0 == ":" })
            if parts.count == 2 {
                let rawWord = String(parts[0]).trimmingCharacters(in: .whitespacesAndNewlines)
                let key = rawWord.lowercased()
                var meaning = String(parts[1]).trimmingCharacters(in: .whitespacesAndNewlines)
                if meaning.hasSuffix("。") { meaning.removeLast() }
                if !meaning.contains("："), let commaIdx = meaning.firstIndex(of: "，") {
                    meaning.replaceSubrange(commaIdx...commaIdx, with: "：")
                }
                let ph = lookedUpPhonetics[key] ?? "/\(key)/"
                let zhPrefix = meaning.split(separator: "：").first.map(String.init)
                if seen.insert(key).inserted {
                    entries.append(
                        VocabEntry(
                            word: rawWord,
                            phonetic: ph,
                            meaning: meaning,
                            zhTerm: zhPrefix
                        )
                    )
                }
            }
        }

        // 2. User's own 生词本 words appearing in this sentence
        for w in savedVocabWords where !w.known {
            let key = w.word.lowercased()
            guard !seen.contains(key), key.count >= 3, Self.firstTermRange(of: w.word, in: sent.textOrig) != nil else { continue }
            seen.insert(key)
            entries.append(
                VocabEntry(
                    word: w.word,
                    phonetic: w.phonetic ?? "/\(key)/",
                    meaning: w.meaning ?? String(localized: "已加入生词本的词条"),
                    zhTerm: nil
                )
            )
        }

        return entries
    }

    private func decoratedSentenceText(
        _ text: String,
        sentence sent: MagazineSentence,
        issue: PodcastIssue,
        activeWordIndex: Int?
    ) -> some View {
        let entries = vocabEntries(for: sent)
        let isLatinText = text.unicodeScalars.filter { $0.isASCII && CharacterSet.letters.contains($0) }.count > text.count / 3
        let fontSize = 16.5 * TextScale.shared.factor
        let bodyFont: SwiftUI.Font = isLatinText
            ? .custom("Georgia", size: fontSize)
            : PodcastStyle.songti(16.5)
        let words = resolvedSubtitleWords(for: text, sentence: sent)

        struct SpanMatch {
            let range: Range<String.Index>
            let u16Start: Int
            let u16End: Int
            let entry: VocabEntry
        }
        var matches: [SpanMatch] = []
        for entry in entries {
            let candidates = [entry.word, entry.zhTerm].compactMap { $0 }.filter { !$0.isEmpty }
            for term in candidates {
                if let r = Self.firstTermRange(of: term, in: text) {
                    let overlaps = matches.contains { $0.range.overlaps(r) }
                    if !overlaps {
                        let s16 = text.utf16.distance(from: text.startIndex, to: r.lowerBound)
                        let e16 = text.utf16.distance(from: text.startIndex, to: r.upperBound)
                        matches.append(SpanMatch(range: r, u16Start: s16, u16End: e16, entry: entry))
                        break
                    }
                }
            }
        }
        matches.sort { $0.u16Start < $1.u16Start }

        let totalU16 = text.utf16.count
        let activeWordSpan: (start: Int, end: Int)? = {
            guard let idx = activeWordIndex, words.indices.contains(idx) else { return nil }
            let w = words[idx]
            let lo = max(0, min(totalU16, Int(w.startU16)))
            let hi = max(lo, min(totalU16, Int(w.endU16)))
            return hi > lo ? (lo, hi) : nil
        }()
        let spokenBoundaryU16: Int? = {
            guard let idx = activeWordIndex, !words.isEmpty else { return nil }
            if idx < 0 { return 0 }
            if idx >= words.count { return totalU16 }
            return max(0, min(totalU16, Int(words[idx].startU16)))
        }()

        let hlColors = YYHexColor.previewColors(
            spec: readHighlightColor,
            dark: scheme == .dark,
            style: readHighlightStyle,
            paper: currentPaper
        )
        let hasCustomHlColor = readHighlightColor?.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty == false

        // Build partitioned UTF-16 cut points combining vocab spans + spoken/active word spans,
        // strictly matching the Reader's 5 `ReadHighlightStyle` modes (`text` / `fill` / `sweep` / `focus` / `line`).
        let composedText: Text = {
            guard !matches.isEmpty || activeWordIndex != nil else {
                return Text(text)
                    .font(bodyFont)
                    .foregroundStyle(YYColor.t1)
            }
            var cuts = Set<Int>([0, totalU16])
            for m in matches {
                cuts.insert(max(0, min(totalU16, m.u16Start)))
                cuts.insert(max(0, min(totalU16, m.u16End)))
            }
            if let sb = spokenBoundaryU16 { cuts.insert(sb) }
            if let aw = activeWordSpan {
                cuts.insert(aw.start)
                cuts.insert(aw.end)
            }
            let sorted = cuts.sorted()
            var result = Text("")
            for i in 0 ..< max(0, sorted.count - 1) {
                let lo = sorted[i]
                let hi = sorted[i + 1]
                guard hi > lo else { continue }
                let startIdx = text.utf16.index(text.startIndex, offsetBy: lo)
                let endIdx = text.utf16.index(text.startIndex, offsetBy: hi)
                let piece = String(text[startIdx..<endIdx])
                let vocabMatch = matches.first { lo >= $0.u16Start && hi <= $0.u16End }
                let isCurrentWord = activeWordSpan.map { lo >= $0.start && hi <= $0.end } ?? false
                let isSpoken = spokenBoundaryU16.map { hi <= $0 } ?? false
                let isReached = isCurrentWord || isSpoken

                let fg: Color = if vocabMatch != nil {
                    tint.accent
                } else if isReached {
                    switch readHighlightStyle {
                    case .text:
                        hlColors.fg
                    case .focus:
                        hasCustomHlColor ? hlColors.fg : YYColor.t1
                    case .fill, .sweep, .line:
                        YYColor.t1
                    }
                } else {
                    YYColor.t1
                }

                var seg = Text(piece)
                    .font(bodyFont)
                    .foregroundStyle(fg)

                if let m = vocabMatch {
                    let vocabKey = "\(sent.id):\(m.entry.word.lowercased())"
                    let isWordHovered = hoveredVocabID == vocabKey
                    let isWordActive: Bool = {
                        guard let pop = activePopover, pop.sentenceID == sent.id else { return false }
                        if case .vocab(let e) = pop.kind {
                            return e.word.caseInsensitiveCompare(m.entry.word) == .orderedSame
                        }
                        return false
                    }()
                    if #available(macOS 15.0, iOS 18.0, *) {
                        seg = seg.customAttribute(
                            PodcastDottedWordAttribute(
                                key: vocabKey,
                                isHighlighted: isWordHovered || isWordActive,
                                store: wordRectStore
                            )
                        )
                    } else {
                        seg = seg.underline(true, pattern: .dot, color: tint.accent)
                    }
                }

                if isReached {
                    if #available(macOS 15.0, iOS 18.0, *) {
                        switch readHighlightStyle {
                        case .text:
                            break
                        case .fill, .focus:
                            seg = seg.customAttribute(PodcastReadHighlightAttribute(kind: .fillWash))
                        case .sweep:
                            seg = seg.customAttribute(PodcastReadHighlightAttribute(kind: isCurrentWord ? .sweepHead : .sweepTail))
                        case .line:
                            seg = seg.customAttribute(PodcastReadHighlightAttribute(kind: .underline))
                        }
                    } else {
                        switch readHighlightStyle {
                        case .line:
                            seg = seg.underline(true, color: hlColors.fg)
                        case .fill, .sweep, .focus:
                            if isCurrentWord { seg = seg.bold() }
                        case .text:
                            break
                        }
                    }
                }

                result = result + seg
            }
            return result
        }()

        let renderedText = Group {
            if #available(macOS 15.0, iOS 18.0, *) {
                composedText.textRenderer(
                    PodcastDottedTextRenderer(
                        dotColor: tint.accent,
                        readHighlightInk: hlColors.fg,
                        readHighlightFill: hlColors.bg
                    )
                )
            } else {
                composedText
                    .background {
                        ZStack(alignment: .topLeading) {
                            ForEach(matches, id: \.entry.id) { m in
                                let vocabKey = "\(sent.id):\(m.entry.word.lowercased())"
                                let isActive: Bool = {
                                    if hoveredVocabID == vocabKey { return true }
                                    guard let pop = activePopover, pop.sentenceID == sent.id else { return false }
                                    if case .vocab(let e) = pop.kind {
                                        return e.word.caseInsensitiveCompare(m.entry.word) == .orderedSame
                                    }
                                    return false
                                }()
                                if isActive {
                                    ForEach(Array(wordRectStore.hitRects(for: vocabKey).enumerated()), id: \.offset) { _, r in
                                        let bgRect = r.insetBy(dx: -3, dy: -1)
                                        RoundedRectangle(cornerRadius: 4, style: .continuous)
                                            .fill(tint.accent.opacity(0.12))
                                            .frame(width: bgRect.width, height: bgRect.height)
                                            .offset(x: bgRect.minX, y: bgRect.minY)
                                    }
                                }
                            }
                        }
                        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                        .allowsHitTesting(false)
                    }
                    .modifier(
                        PodcastLegacyWordLayoutModifier(
                            text: text,
                            isLatin: isLatinText,
                            fontSize: fontSize,
                            lineSpacing: 10,
                            spans: matches.map { ("\(sent.id):\($0.entry.word.lowercased())", NSRange($0.range, in: text)) },
                            store: wordRectStore
                        )
                    )
            }
        }
        return renderedText
            .contentShape(.rect)
            #if os(macOS)
            .onContinuousHover(coordinateSpace: .local) { phase in
                switch phase {
                case .active(let loc):
                    let hit = matches.first { m in
                        let k = "\(sent.id):\(m.entry.word.lowercased())"
                        return wordRectStore.hitRects(for: k).contains { $0.insetBy(dx: -8, dy: -6).contains(loc) }
                    }
                    let nextID = hit.map { "\(sent.id):\($0.entry.word.lowercased())" }
                    if hoveredVocabID != nextID {
                        hoveredVocabID = nextID
                    }
                case .ended:
                    if hoveredVocabID?.hasPrefix("\(sent.id):") == true {
                        hoveredVocabID = nil
                    }
                }
            }
            #endif
            .highPriorityGesture(
                SpatialTapGesture(coordinateSpace: .local).onEnded { value in
                    let loc = value.location
                    if let hit = matches.first(where: { m in
                        let k = "\(sent.id):\(m.entry.word.lowercased())"
                        return wordRectStore.hitRects(for: k).contains { $0.insetBy(dx: -12, dy: -10).contains(loc) }
                    }) {
                        let k = "\(sent.id):\(hit.entry.word.lowercased())"
                        let localRect = wordRectStore.hitRects(for: k).first(where: { $0.insetBy(dx: -12, dy: -10).contains(loc) })
                            ?? wordRectStore.rects[k]
                            ?? CGRect(x: loc.x - 30, y: loc.y - 10, width: 60, height: 20)
                        let baseRect = sentenceFrameBox.frames[sent.id] ?? .zero
                        let wordSheetRect = CGRect(
                            x: baseRect.minX + localRect.minX,
                            y: baseRect.minY + localRect.minY,
                            width: localRect.width,
                            height: localRect.height
                        )
                        let next = InlinePopoverState(
                            sentenceID: sent.id,
                            anchorRect: wordSheetRect,
                            kind: .vocab(hit.entry)
                        )
                        withAnimation(YYMotion.quick) {
                            if let cur = activePopover, cur.sentenceID == sent.id, cur.kind == .vocab(hit.entry) {
                                activePopover = nil
                            } else {
                                activePopover = next
                            }
                        }
                    } else {
                        let width = sentenceFrameBox.frames[sent.id]?.width ?? max(200, sheetWidth - 76)
                        let tappedTime: Double? = {
                            guard !words.isEmpty,
                                  let u16 = PodcastTextHitTest.utf16Offset(
                                      at: loc,
                                      in: text,
                                      width: width,
                                      isLatin: isLatinText,
                                      fontSize: fontSize,
                                      lineSpacing: 10
                                  )
                            else { return nil }
                            if let exact = words.first(where: { u16 >= Int($0.startU16) && u16 < Int($0.endU16) }) {
                                return exact.t0
                            }
                            return words.min(by: { abs(Int($0.startU16) - u16) < abs(Int($1.startU16) - u16) })?.t0
                        }()
                        selectTurn(sent, at: tappedTime, issue: issue)
                    }
                }
            )
    }

    /// `.src-link`: Compact inline porcelain pill for book source verification (`《红楼梦》· 第二回`).
    private func sourceLinkPill(sentence sent: MagazineSentence, bookTitle: String) -> some View {
        let formatted = formattedBookTitle(bookTitle)
        let lockNote = String(localized: "已读进度内 · 防剧透")
        let quoteText: String = {
            if let q = sent.bookQuote, !q.isEmpty {
                return q.hasPrefix("“") || q.hasPrefix("「") ? q : "“\(q)”"
            }
            return String(localized: "“所有引用均严格锁定在你已读到的章节进度之内。”")
        }()
        let position = sent.bookSection.map { Position(section: $0, sentence: sent.bookSentence ?? 0) }
        let book = sent.bookId.map { BookSource(bookID: $0, position: position) }
        let targetKind = InlinePopoverKind.source(
            book: book,
            bookTitle: formatted,
            lockNote: lockNote,
            quote: quoteText
        )
        let isOpen = activePopover?.sentenceID == sent.id && activePopover?.kind == targetKind

        return Button {
            withAnimation(YYMotion.quick) {
                if isOpen {
                    activePopover = nil
                } else {
                    activePopover = InlinePopoverState(
                        sentenceID: sent.id,
                        anchorRect: sentenceFrameBox.frames[sent.id],
                        kind: targetKind
                    )
                }
            }
        } label: {
            Text(formatted)
                .font(.yy(size: 11, weight: .medium))
                .foregroundStyle(isOpen ? tint.accent : YYColor.t2)
                .padding(.horizontal, 9)
                .padding(.vertical, 3)
                .background(
                    Capsule().fill(isOpen ? PodcastStyle.rowTintWash(tint, scheme) : YYColor.card)
                )
                .overlay(
                    Capsule().strokeBorder(
                        isOpen ? PodcastStyle.accentRing(tint, scheme) : PodcastStyle.pillBorder(scheme),
                        lineWidth: 0.5
                    )
                )
                .shadow(color: PodcastStyle.pillShadow(scheme), radius: 1.5, y: 1)
                .contentShape(Capsule())
        }
        .buttonStyle(.plain)
    }

    private func formattedBookTitle(_ raw: String) -> String {
        if raw.contains("《") { return raw }
        if let dotRange = raw.range(of: " · ") {
            let book = raw[..<dotRange.lowerBound]
            let rest = raw[dotRange.upperBound...]
            return "《\(book)》\(rest)"
        }
        return "《\(raw)》"
    }

    // MARK: - Floating Inline Popover Card

    private func inlinePopoverCard(_ pop: InlinePopoverState, sentence sent: MagazineSentence, issue: PodcastIssue) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            switch pop.kind {
            case .vocab(let entry):
                let saved = isWordSaved(entry.word)
                Text("\(entry.word) \(entry.phonetic)")
                    .font(.yy(size: 12.5, weight: .semibold))
                    .foregroundStyle(YYColor.t1)
                    .padding(.bottom, 6)

                Text(entry.meaning)
                    .font(PodcastStyle.songti(13.5))
                    .foregroundStyle(YYColor.t1)
                    .lineSpacing(5.5)
                    .fixedSize(horizontal: false, vertical: true)

                Rectangle()
                    .fill(PodcastStyle.softDivider(scheme))
                    .frame(height: 0.5)
                    .padding(.top, 10)
                    .padding(.bottom, 9)

                HStack {
                    Text("语境释义")
                        .font(.yy(size: 11.5))
                        .foregroundStyle(YYColor.t3)
                    Spacer()
                    Button {
                        toggleVocabSaved(entry, sentence: sent, issue: issue)
                    } label: {
                        Text(saved ? String(localized: "已在生词本 ✓") : String(localized: "加入生词本"))
                            .font(.yy(size: 11.5, weight: .semibold))
                            .foregroundStyle(tint.accent)
                            .contentShape(.rect)
                    }
                    .buttonStyle(.plain)
                }

            case .source(let source, let bookTitle, let lockNote, let quote):
                Text("原书出处 · \(bookTitle)")
                    .font(.yy(size: 12, weight: .semibold))
                    .foregroundStyle(YYColor.t2)
                    .padding(.bottom, 6)

                Text(quote)
                    .font(PodcastStyle.songti(13.5))
                    .foregroundStyle(YYColor.t1)
                    .lineSpacing(5.5)
                    .fixedSize(horizontal: false, vertical: true)

                Rectangle()
                    .fill(PodcastStyle.softDivider(scheme))
                    .frame(height: 0.5)
                    .padding(.top, 10)
                    .padding(.bottom, 9)

                HStack {
                    Text(lockNote)
                        .font(.yy(size: 11.5))
                        .foregroundStyle(YYColor.t3)
                    Spacer()
                    if let source, let onOpenBook, library.book(source.bookID)?.available == true {
                        Button {
                            withAnimation(YYMotion.quick) { activePopover = nil }
                            onOpenBook(source)
                        } label: {
                            Text(source.position == nil ? String(localized: "打开原书 →") : String(localized: "查看原文 →"))
                                .font(.yy(size: 11.5, weight: .semibold))
                                .foregroundStyle(tint.accent)
                                .contentShape(.rect)
                        }
                        .buttonStyle(.plain)
                    }
                }
                if let source {
                    if library.book(source.bookID)?.available != true {
                        Text("原书尚未导入这台设备。")
                            .font(.yy(size: 11.5)).foregroundStyle(YYColor.t3)
                    } else if source.position == nil {
                        Text("这个引用没有精确位置。")
                            .font(.yy(size: 11.5)).foregroundStyle(YYColor.t3)
                    }
                } else {
                    Text("这个引用没有可打开的原书链接。")
                        .font(.yy(size: 11.5)).foregroundStyle(YYColor.t3)
                }
            }
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 14)
        .background(YYColor.card, in: RoundedRectangle(cornerRadius: 14, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .strokeBorder(PodcastStyle.hairline(scheme), lineWidth: 0.5)
        )
        .shadow(
            color: scheme == .dark ? Color.black.opacity(0.55) : Color(yy: YYRGBA(25, 22, 18, 0.14)),
            radius: 20,
            y: 8
        )
    }

    private func reloadSavedWords() {
        let words = (try? library.core.words()) ?? []
        savedVocabWords = words
        savedWordsSet = Set(words.filter { !$0.known }.map { $0.word.lowercased() })
    }

    private func isWordSaved(_ word: String) -> Bool {
        savedWordsSet.contains(word.lowercased())
    }

    private func toggleVocabSaved(_ entry: VocabEntry, sentence sent: MagazineSentence, issue: PodcastIssue) {
        let key = entry.word.lowercased()
        if savedWordsSet.contains(key) {
            try? library.core.deleteWord(word: entry.word)
            savedWordsSet.remove(key)
            NotificationCenter.default.post(name: .vocabChanged, object: nil)
            showToast(String(localized: "已从生词本移出"))
        } else {
            let targetBookID = sent.bookId
                ?? library.books.first(where: { $0.language.lowercased().hasPrefix("en") })?.id
                ?? library.books.first?.id
                ?? issue.id
            _ = try? library.core.addWord(
                word: entry.word,
                phonetic: entry.phonetic,
                meaning: entry.meaning,
                book: targetBookID,
                section: sent.bookSection ?? 0,
                sentence: sent.bookSentence ?? 0,
                context: sent.textOrig
            )
            savedWordsSet.insert(key)
            NotificationCenter.default.post(name: .vocabChanged, object: nil)
            showToast(String(localized: "已加入生词本 · 下期生词伴听自动融入"))
        }
    }

    private func transcribingProgressBanner(_ issue: PodcastIssue) -> some View {
        HStack(spacing: 10) {
            ProgressView().controlSize(.small)
            Text(hub.transcribeStatus ?? String(localized: "正在本机识别逐字字幕…"))
                .font(.yy(size: 12))
                .foregroundStyle(YYColor.t2)
            Spacer()
            PodcastPaperPill(title: String(localized: "取消"), height: 24, horizontalPadding: 9) {
                hub.cancelTranscription()
            }
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 8)
        .background(PodcastStyle.leafSurface(scheme), in: RoundedRectangle(cornerRadius: 10, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous).strokeBorder(PodcastStyle.hairline(scheme), lineWidth: 0.5))
    }

    private func l0ShownotesFallback(_ issue: PodcastIssue) -> some View {
        let isTranscribing = hub.isTranscribingIssueID == issue.id
        let isFetching = hub.fetchingTranscriptIssueID == issue.id
        let hasAudio = (issue.localAudioPath?.isEmpty == false) || (issue.audioUrl?.isEmpty == false)
        let canAuto = hub.canAutoTranscribe(issue)
        let needsDownload = hub.needsModelDownloadForAutoTranscribe(issue)
        let willAutoStart = hasAudio
            && !isTranscribing
            && !isFetching
            && canAuto
            && !hub.autoTranscribeSkippedIDs.contains(issue.id)
            && hub.isTranscribingIssueID == nil
        let isWorking = isTranscribing || isFetching || willAutoStart

        let headline: String = {
            if isTranscribing {
                return hub.transcribeStatus ?? String(localized: "正在自动生成逐字字幕…")
            }
            if isFetching {
                return String(localized: "正在拉取节目官方字幕…")
            }
            if willAutoStart {
                return String(localized: "正在自动准备字幕…")
            }
            if hasAudio && !canAuto {
                return needsDownload
                    ? String(localized: "准备离线模型后将自动生成字幕")
                    : String(localized: "开启本机识别后将自动生成字幕")
            }
            return hub.autoTranscribeSkippedIDs.contains(issue.id)
                ? String(localized: "已暂停自动生成字幕")
                : String(localized: "原声播放中 · 字幕尚未就绪")
        }()

        let subline: String = {
            if isWorking {
                return String(localized: "无字幕时默认自动生成，首屏片刻即出；如需使用外部字幕可随时替换。")
            }
            if hasAudio && !canAuto {
                return String(localized: "完成一次准备后，打开无字幕节目会自动生成；少数场景也可手动导入替换。")
            }
            return String(localized: "可随时重新生成逐字字幕，或手动导入外部字幕文件（SRT / VTT / LRC / JSON）替换。")
        }()

        return VStack(alignment: .leading, spacing: 14) {
            VStack(alignment: .leading, spacing: 10) {
                HStack(spacing: 10) {
                    if isWorking {
                        ProgressView().controlSize(.small)
                    } else {
                        Image(systemName: "waveform")
                            .font(.system(size: 13))
                            .foregroundStyle(YYColor.t2)
                    }
                    VStack(alignment: .leading, spacing: 2) {
                        Text(headline)
                            .font(.yy(size: 12.5, weight: .semibold))
                            .foregroundStyle(YYColor.t1)
                        Text(subline)
                            .font(.yy(size: 11.5))
                            .foregroundStyle(YYColor.t3)
                    }
                    Spacer()
                }

                HStack(spacing: 10) {
                    if hasAudio {
                        if isTranscribing {
                            PodcastPaperPill(title: String(localized: "取消"), accent: false, height: 26, horizontalPadding: 11) {
                                hub.cancelTranscription()
                            }
                        } else if !isWorking {
                            PodcastPaperPill(
                                title: !canAuto
                                    ? (needsDownload ? String(localized: "下载并生成字幕") : String(localized: "生成字幕"))
                                    : String(localized: "重新生成字幕"),
                                symbol: "waveform",
                                accent: true,
                                height: 26,
                                horizontalPadding: 11
                            ) {
                                generateSubtitles(for: issue.id)
                            }
                        }
                    }
                    Button {
                        importingSubtitle = true
                    } label: {
                        Text(String(localized: "改用导入字幕"))
                            .font(.yy(size: 11.5))
                            .foregroundStyle(YYColor.t3)
                            .padding(.vertical, 4)
                    }
                    .buttonStyle(.plain)
                    Spacer()
                }
            }
            .padding(.horizontal, 14)
            .padding(.vertical, 12)
            .background(YYColor.inset, in: RoundedRectangle(cornerRadius: 10, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous).strokeBorder(YYColor.line, lineWidth: 0.5))

            if !issue.shownotes.isEmpty {
                Text(issue.shownotes)
                    .font(PodcastStyle.songti(14.5))
                    .foregroundStyle(YYColor.t2)
                    .lineSpacing(8)
                    .padding(.top, 4)
            }
        }
    }

    // MARK: - Right-Edge Detached Floating Circular Drawer Buttons (`.index-tabs`)

    #if os(macOS)
    private var rightEdgeCircularTriggers: some View {
        VStack(spacing: 10) {
            edgeTriggerButton(
                tab: .clips,
                glyph: .bookmark,
                tooltip: String(localized: "原声书摘 · 稍后听"),
                showDot: hasNewClipDot
            )
            edgeTriggerButton(
                tab: .voices,
                glyph: .waveform,
                tooltip: String(localized: "声音卡 · 本机整理"),
                showDot: false
            )
        }
    }

    private func edgeTriggerButton(
        tab target: PodcastDrawerTab,
        glyph: PodcastGlyph,
        tooltip: String,
        showDot: Bool
    ) -> some View {
        PodcastCircleIconButton(
            glyph: glyph,
            size: 36,
            iconSize: 15.5,
            showDot: showDot,
            accessibilityLabel: tooltip
        ) {
            openDrawer(target)
        }
        .onHover { over in
            withAnimation(YYMotion.quick) {
                hoveredDrawerTrigger = over ? target : (hoveredDrawerTrigger == target ? nil : hoveredDrawerTrigger)
            }
        }
        .overlay(alignment: .trailing) {
            if hoveredDrawerTrigger == target {
                Text(tooltip)
                    .font(.yy(size: 11, weight: .medium))
                    .foregroundStyle(YYColor.t1)
                    .lineLimit(1)
                    .fixedSize()
                    .padding(.horizontal, 10)
                    .padding(.vertical, 5)
                    .background(YYColor.card, in: Capsule())
                    .overlay(Capsule().strokeBorder(YYColor.line, lineWidth: 0.5))
                    .shadow(color: PodcastStyle.pillShadow(scheme), radius: 8, y: 2)
                    .padding(.trailing, 44)
                    .allowsHitTesting(false)
                    .transition(.opacity.combined(with: .offset(x: 4)))
            }
        }
    }

    private func openDrawer(_ tab: PodcastDrawerTab) {
        withAnimation(YYMotion.standard) {
            drawerTab = tab
            drawerOpen = true
            if tab == .clips || tab == .later { hasNewClipDot = false }
        }
    }

    private func closeDrawer() {
        withAnimation(YYMotion.standard) {
            drawerOpen = false
        }
    }
    #endif

    // MARK: - Bottom Footer Player Bar (`.rd-foot`) & Voice+Text Cut-In Interject

    private struct PlayerSegment: Identifiable {
        let id: Int
        let topicIndex: Int?
        let title: String
        let startSec: Double
        let endSec: Double
        let isAd: Bool
        let hasBookMention: Bool
        let clipTimes: [Double]

        var duration: Double { max(1, endSec - startSec) }
    }

    private func playerSegments(for issue: PodcastIssue) -> [PlayerSegment] {
        let total = max(1, totalDuration)
        let sortedChapters = issue.chapters.sorted { $0.startSec < $1.startSec }

        if !sortedChapters.isEmpty {
            var raw: [(title: String, start: Double, end: Double)] = []
            if sortedChapters[0].startSec > 15 {
                raw.append((String(localized: "开场"), 0, sortedChapters[0].startSec))
            }
            for (idx, ch) in sortedChapters.enumerated() {
                let start = max(0, ch.startSec)
                let nextStart = idx + 1 < sortedChapters.count ? sortedChapters[idx + 1].startSec : total
                let end = min(total, max(start + 1, ch.endSec ?? nextStart))
                raw.append((ch.title, start, end))
            }
            var topicCounter = 0
            return raw.enumerated().map { idx, item in
                let spanSents = allSentences.filter { $0.t0 >= item.start - 1 && $0.t0 < item.end }
                let isAd = !spanSents.isEmpty && spanSents.allSatisfy { $0.skipReason != nil }
                let hasBook = spanSents.contains { $0.bookId != nil }
                let clipsInSpan = issueClips.filter { $0.t0 >= item.start && $0.t0 <= item.end }.map(\.t0)
                let tIdx: Int? = isAd ? nil : { topicCounter += 1; return topicCounter }()
                return PlayerSegment(
                    id: idx,
                    topicIndex: tIdx,
                    title: item.title,
                    startSec: item.start,
                    endSec: item.end,
                    isAd: isAd,
                    hasBookMention: hasBook,
                    clipTimes: clipsInSpan
                )
            }
        }

        if let firstAd = allSentences.first(where: { $0.skipReason != nil }), firstAd.t1 < total - 15 {
            let split = max(12, firstAd.t1)
            let adClips = issueClips.filter { $0.t0 < split }.map(\.t0)
            let mainClips = issueClips.filter { $0.t0 >= split }.map(\.t0)
            let hasBook = allSentences.contains { $0.bookId != nil }
            return [
                PlayerSegment(id: 0, topicIndex: nil, title: String(localized: "寒暄与赞助"), startSec: 0, endSec: split, isAd: true, hasBookMention: false, clipTimes: adClips),
                PlayerSegment(id: 1, topicIndex: 1, title: issue.showTitle, startSec: split, endSec: total, isAd: false, hasBookMention: hasBook, clipTimes: mainClips),
            ]
        }

        let hasBook = allSentences.contains { $0.bookId != nil }
        return [
            PlayerSegment(
                id: 0,
                topicIndex: 1,
                title: issue.showTitle,
                startSec: 0,
                endSec: total,
                isAd: false,
                hasBookMention: hasBook,
                clipTimes: issueClips.map(\.t0)
            )
        ]
    }

    private func activeSegment(in segments: [PlayerSegment], at sec: Double) -> PlayerSegment? {
        segments.last { sec >= $0.startSec } ?? segments.first
    }

    /// Sits cleanly BELOW the transcript scroll view so zero lines of reading text are ever blocked.
    private func slimPlayerDock(_ issue: PodcastIssue) -> some View {
        let segs = playerSegments(for: issue)
        return PodcastLiveTimeScope(
            hub: hub,
            isActive: isActive,
            fallbackTime: issue.positionSec,
            scrubbingValue: scrubbingValue
        ) { liveTime in
            #if os(macOS)
            HStack(spacing: 10) {
                macSlimPlayerBar(issue, segments: segs, liveTime: liveTime)
                if hub.stepMode && !shownSentences.isEmpty {
                    podcastStepGuideOrb
                        .transition(.scale(scale: 0.90).combined(with: .opacity))
                }
            }
            .animation(YYMotion.standard, value: hub.stepMode && !shownSentences.isEmpty)
            .padding(.horizontal, 20)
            .padding(.top, 4)
            .padding(.bottom, 16)
            #else
            phoneFloatingCard(issue, segments: segs, liveTime: liveTime)
                .padding(.horizontal, 14)
                .padding(.top, 4)
                .padding(.bottom, 10)
            #endif
        }
        .frame(maxWidth: .infinity)
    }

    /// Floating Voice+Text Cut-In Card that only appears above the slim player bar when actively interjecting.
    @ViewBuilder
    private func interruptOverlay(_ issue: PodcastIssue) -> some View {
        if interrupting {
            floatingInterruptCard(issue)
                #if os(macOS)
                .padding(.horizontal, 20)
                .padding(.bottom, 68)
                #else
                .padding(.horizontal, 14)
                .padding(.bottom, 96)
                #endif
                .transition(.move(edge: .bottom).combined(with: .opacity))
        }
    }

    /// Floating Voice-First + Text + Quick-Chips Cut-In Q&A Card — shares the exact two-tier
    /// `YYColor.card` + `PodcastStyle.leafSurface` stationery language of the Podcast Homepage.
    private func floatingInterruptCard(_ issue: PodcastIssue) -> some View {
        let canSend = !interruptQuestion.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        let linkedBookTitle = allSentences.first(where: { $0.bookTitle != nil })?.bookTitle
        let showingReply = latestInterruptReply != nil && !hub.isListeningInterrupt && interruptQuestion.isEmpty && !sendingInterrupt

        return VStack(alignment: .leading, spacing: 0) {
            if showingReply, let reply = latestInterruptReply {
                // Upper pure-white answer zone
                VStack(alignment: .leading, spacing: 7) {
                    HStack(spacing: 6) {
                        Circle()
                            .fill(YYColor.ok)
                            .frame(width: 6, height: 6)
                        Text("书伴已答")
                            .font(.yy(size: 11.5, weight: .medium))
                            .foregroundStyle(YYColor.t2)
                        #if os(macOS)
                        Text("· 已存入右侧「插话」")
                            .font(.yy(size: 11))
                            .foregroundStyle(YYColor.t3)
                        #else
                        Text("· 已存入「插话」")
                            .font(.yy(size: 11))
                            .foregroundStyle(YYColor.t3)
                        #endif
                        Spacer()
                        PodcastPaperPill(
                            title: hub.isSpeakingInterruptReply ? String(localized: "停止朗读") : String(localized: "听回答"),
                            symbol: hub.isSpeakingInterruptReply ? "stop.fill" : "speaker.wave.2",
                            accent: hub.isSpeakingInterruptReply,
                            height: 24,
                            horizontalPadding: 9
                        ) {
                            if hub.isSpeakingInterruptReply {
                                hub.stopSpeakingInterruptAnswer()
                            } else {
                                hub.speakInterruptAnswer(reply.answer)
                            }
                        }
                    }

                    Text("你问：\(reply.question)")
                        .font(.yy(size: 11.5))
                        .foregroundStyle(YYColor.t3)
                        .lineLimit(1)

                    Text(reply.answer)
                        .font(PodcastStyle.songti(14))
                        .foregroundStyle(YYColor.t1)
                        .lineSpacing(5)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .padding(.horizontal, 16)
                .padding(.vertical, 12)
                .background(YYColor.card)

                Rectangle().fill(YYColor.line).frame(height: 0.5)

                // Lower warm-leaf action bar
                HStack(spacing: 7) {
                    PodcastPaperPill(title: String(localized: "语音追问"), symbol: "mic.fill", accent: false, height: 26, horizontalPadding: 10) {
                        latestInterruptReply = nil
                        toggleVoiceDictation(issue)
                    }

                    PodcastPaperPill(title: String(localized: "打字追问"), height: 26, horizontalPadding: 10) {
                        latestInterruptReply = nil
                        interruptFocused = true
                    }

                    Spacer()

                    PodcastPaperPill(title: String(localized: "明白了，继续 -3s"), accent: true, height: 26, horizontalPadding: 12) {
                        closeInterrupt()
                    }
                }
                .padding(.horizontal, 16)
                .frame(height: 40)
                .background(PodcastStyle.leafSurface(scheme))
            } else {
                // Upper pure-white voice + text composer row
                HStack(spacing: 9) {
                    Button {
                        toggleVoiceDictation(issue)
                    } label: {
                        let activeInk = YYPillLift.primaryInk(tint: tint, scheme: scheme)
                        HStack(spacing: 5.5) {
                            if hub.isListeningInterrupt {
                                VoiceLevelBars(level: hub.interruptVoiceLevel, tint: activeInk)
                                Text(canSend ? String(localized: "说完发送") : String(localized: "聆听中…"))
                                    .font(.yy(size: 11.5, weight: .semibold))
                            } else {
                                Image(systemName: "mic.fill")
                                    .font(.system(size: 10.5, weight: .medium))
                                Text("语音说")
                                    .font(.yy(size: 11.5, weight: .medium))
                            }
                        }
                        .foregroundStyle(hub.isListeningInterrupt ? activeInk : YYColor.t1)
                        .padding(.horizontal, 10)
                        .frame(height: 26)
                    }
                    .buttonStyle(YYPillChrome(role: hub.isListeningInterrupt ? .primary : .secondary))
                    .help(hub.isListeningInterrupt ? String(localized: "结束收音并发送提问") : String(localized: "用麦克风直接开口提问（本机离线转写）"))

                    TextField(
                        "",
                        text: $interruptQuestion,
                        prompt: Text(
                            hub.isListeningInterrupt
                                ? String(localized: "正在收音，请直接开口说…")
                                : String(localized: "点「语音说」直接开口，或直接打字追问…")
                        )
                        .foregroundStyle(YYColor.t3.opacity(0.82))
                    )
                    .textFieldStyle(.plain)
                    .font(.yy(size: 12.5))
                    .foregroundStyle(YYColor.t1)
                    .focused($interruptFocused)
                    .onSubmit { sendInterrupt(issue) }

                    HStack(spacing: 6) {
                        if sendingInterrupt {
                            ProgressView().controlSize(.small)
                                .frame(width: 40, height: 26)
                        } else {
                            PodcastPaperPill(title: String(localized: "发送"), accent: canSend, height: 26, horizontalPadding: 11) {
                                sendInterrupt(issue)
                            }
                            .disabled(!canSend)
                            .animation(YYMotion.quick, value: canSend)
                        }

                        PodcastPaperPill(title: String(localized: "继续 -3s"), height: 26, horizontalPadding: 10) {
                            closeInterrupt()
                        }
                    }
                    .fixedSize()
                }
                .padding(.horizontal, 14)
                .frame(height: 44)
                .background(YYColor.card)

                Rectangle().fill(YYColor.line).frame(height: 0.5)

                // Lower warm-leaf status & quick-ask strip
                HStack(spacing: 6) {
                    Circle()
                        .fill(hub.isListeningInterrupt ? tint.accent : YYColor.t3.opacity(0.55))
                        .frame(width: 5, height: 5)
                    Text(hub.interruptVoiceHint ?? (hub.isListeningInterrupt ? String(localized: "节目已压低 · 本机实时转写中") : String(localized: "已压低声 · 语音或一键追问")))
                        .font(.yy(size: 11))
                        .foregroundStyle(hub.interruptVoiceHint != nil ? YYColor.t2 : YYColor.t3)
                        .lineLimit(1)

                    Spacer(minLength: 6)

                    if !hub.isListeningInterrupt && interruptQuestion.isEmpty {
                        quickAskChip(String(localized: "用大白话再讲一遍"), issue: issue)
                        if let bookTitle = linkedBookTitle {
                            quickAskChip(String(localized: "和《\(bookTitle)》有何关联？"), issue: issue)
                        } else {
                            quickAskChip(String(localized: "这个观点有什么局限？"), issue: issue)
                        }
                    }
                }
                .padding(.horizontal, 14)
                .frame(height: 34)
                .background(PodcastStyle.leafSurface(scheme))
            }
        }
        .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .strokeBorder(PodcastStyle.hairline(scheme), lineWidth: 0.5)
        )
        .shadow(
            color: scheme == .dark ? Color.black.opacity(0.45) : Color(yy: YYRGBA(51, 46, 41, 0.10)),
            radius: 18,
            y: 6
        )
        .frame(maxWidth: 620)
    }

    private func quickAskChip(_ text: String, issue: PodcastIssue) -> some View {
        PodcastPaperPill(title: text, height: 22, horizontalPadding: 9) {
            interruptQuestion = text
            sendInterrupt(issue)
        }
    }

    /// macOS Ultra-Slim `44pt` Single-Row Stationery Player Bar:
    /// - Shares the Podcast Homepage's exact typography & controls (`-15s · ▶ · +15s`, `1.0×`, `划线 [H]`,
    ///   pure white porcelain `PodcastPaperPill`「插话」) inside a crisp `12pt` stationery card.
    /// - Sits cleanly below the scroll viewport (never covers a single line of text) while keeping the full
    ///   segmented information-density scrubber + clickable chapter index menu + hover chapter preview pill.
    private func macSlimPlayerBar(_ issue: PodcastIssue, segments: [PlayerSegment], liveTime: Double) -> some View {
        let isPlayingNow = isActive && hub.isPlaying
        let curSeg = activeSegment(in: segments, at: liveTime)
        let topicCount = segments.filter { !$0.isAd }.count

        return HStack(spacing: 8) {
            // 1. Homepage-matched typographic transport (`-15s · 28pt ▶ · +15s`)
            HStack(spacing: 2) {
                readerTextControl("-15s", id: "back") { hub.skip(by: -15) }

                Button { hub.selectAndPlay(issue) } label: {
                    Image(systemName: isPlayingNow ? "pause.fill" : "play.fill")
                        .contentTransition(.symbolEffect(.replace))
                        .animation(YYMotion.quick, value: isPlayingNow)
                        .font(.system(size: 10, weight: .semibold))
                        .foregroundStyle(YYColor.card)
                        .offset(x: isPlayingNow ? 0 : 1)
                        .frame(width: 28, height: 28)
                        .background(YYColor.t1, in: Circle())
                        .contentShape(Circle())
                }
                .buttonStyle(YYPressStyle(scale: 0.94))
                .padding(.horizontal, 2)
                #if os(macOS)
                .help(isPlayingNow ? String(localized: "暂停 (空格)") : String(localized: "播放 (空格)"))
                #else
                .help(isPlayingNow ? String(localized: "暂停") : String(localized: "播放"))
                #endif

                readerTextControl("+15s", id: "fwd") { hub.skip(by: 15) }
            }
            .fixedSize()

            // 2. Compact Chapter Menu + Segmented Information-Density Scrubber + Time
            HStack(spacing: 7) {
                if segments.count > 1, let curSeg {
                    Menu {
                        ForEach(segments) { seg in
                            Button {
                                if !isActive { hub.start(issue, from: seg.startSec) }
                                else { hub.seek(to: seg.startSec) }
                            } label: {
                                let prefix = seg.isAd
                                    ? String(localized: "[赞助]")
                                    : (seg.topicIndex.map { String(format: "%02d", $0) } ?? "")
                                let bookMark = seg.hasBookMention ? " · 📖" : ""
                                let curMark = seg.id == curSeg.id ? " ✓" : ""
                                Text("\(PodcastFormat.clock(seg.startSec))  \(prefix) \(seg.title)\(bookMark)\(curMark)")
                            }
                        }
                    } label: {
                        HStack(spacing: 3) {
                            if curSeg.isAd {
                                Text("赞助")
                                    .font(.yy(size: 10, weight: .medium))
                                    .foregroundStyle(YYColor.t3)
                            } else if let tIdx = curSeg.topicIndex, topicCount > 0 {
                                Text(String(format: "%02d/%02d", tIdx, topicCount))
                                    .font(.yy(size: 10.5, weight: .medium))
                                    .monospacedDigit()
                                    .foregroundStyle(YYColor.t2)
                            }
                            PodcastGlyphView(glyph: .chevronDown, size: 9, lineWidth: 1.5)
                                .foregroundStyle(YYColor.t3)
                        }
                        .padding(.horizontal, 5)
                        .frame(height: 24)
                        .background(
                            RoundedRectangle(cornerRadius: 6, style: .continuous)
                                .fill(hoveredControl == "chapter" ? YYColor.inset.opacity(0.65) : Color.clear)
                        )
                        .contentShape(.rect)
                    }
                    .menuStyle(.button)
                    .buttonStyle(.plain)
                    .onHover { over in hoveredControl = over ? "chapter" : (hoveredControl == "chapter" ? nil : hoveredControl) }
                    .help(curSeg.title)
                    .fixedSize()
                }

                segmentedScrubber(issue, segments: segments, liveTime: liveTime)

                Text(PodcastFormat.clock(liveTime))
                    .font(.yy(size: 10.5, weight: .medium))
                    .monospacedDigit()
                    .foregroundStyle(YYColor.t3)
                    .fixedSize()
            }
            .frame(maxWidth: .infinity)
            .opacity(interrupting ? 0.45 : 1)

            // 3. Book-Reader-matched quiet mode/listen popover trigger + `跟读` + `插话`
            //    (`?` step guide orb is detached outside to the right, matching Book Reader 1:1.)
            HStack(spacing: 6) {
                listenCardTriggerButton(issue, liveTime: liveTime)

                if ShadowingFeature.enabled && !shownSentences.isEmpty {
                    PodcastPaperPill(
                        title: shadowing ? String(localized: "跟读中") : String(localized: "跟读"),
                        symbol: "waveform.and.mic",
                        accent: shadowing,
                        selected: shadowing,
                        height: 26,
                        horizontalPadding: 9
                    ) {
                        withAnimation(YYMotion.quick) {
                            if shadowing {
                                stopPodcastShadowingPlayback()
                                shadowingRequest = nil
                            } else {
                                openPodcastShadowing(issue)
                            }
                        }
                    }
                    .help(String(localized: "跟读当前句，离线评估准确度与语速"))
                }

                PodcastPaperPill(
                    title: interrupting ? String(localized: "插话中") : String(localized: "插话"),
                    symbol: interrupting ? "mic.fill" : "mic",
                    accent: true,
                    selected: interrupting,
                    height: 26,
                    horizontalPadding: 10
                ) {
                    stopPodcastShadowingPlayback()
                    shadowingRequest = nil
                    if interrupting { closeInterrupt() } else { beginInterrupt() }
                }
                #if os(macOS)
                .help(String(localized: "压低节目声，语音或打字插话提问 (I)"))
                #else
                .help(String(localized: "压低节目声，语音或打字插话提问"))
                #endif
            }
            .fixedSize()
        }
        .padding(.horizontal, 10)
        .frame(height: 44)
        .frame(maxWidth: 660)
        .background(YYColor.card, in: RoundedRectangle(cornerRadius: 12, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .strokeBorder(PodcastStyle.hairline(scheme), lineWidth: 0.5)
        )
        .shadow(
            color: scheme == .dark ? Color.black.opacity(0.32) : Color(yy: YYRGBA(36, 32, 26, 0.06)),
            radius: 8,
            y: 2
        )
    }

    #if os(macOS)
    /// Detached floating `?` orb matching Book Reader's `MacReaderView.stepGuideToggleOrb` 1:1.
    private var podcastStepGuideOrb: some View {
        let paper = currentPaper
        let accent = paper.isEink ? paper.ink : tint.accent
        let active = !listenCardOpen && (!stepGuideSeen || stepGuideOpen)
        let hovered = hoveredControl == "stepGuide"
        let innerFill: Color = if active {
            paper.isEink ? paper.ink.opacity(0.12) : tint.accentSoft
        } else if hovered {
            paper.ink.opacity(paper.isDark ? 0.12 : 0.07)
        } else {
            .clear
        }
        return Button {
            if listenCardOpen { listenCardOpen = false }
            if active {
                stepGuideSeen = true
                withAnimation(YYMotion.standard) { stepGuideOpen = false }
            } else {
                stepGuideSeen = true
                withAnimation(YYMotion.standard) { stepGuideOpen = true }
            }
        } label: {
            Image(systemName: "questionmark")
                .font(.yy(size: 13, weight: .semibold))
                .foregroundStyle(active ? accent : (hovered ? paper.ink : paper.ink2))
                .frame(width: 30, height: 30)
                .background(innerFill, in: .circle)
                .frame(width: 38, height: 38)
                .contentShape(.circle)
        }
        .buttonStyle(YYPressStyle(scale: 0.94))
        .onHover { over in hoveredControl = over ? "stepGuide" : (hoveredControl == "stepGuide" ? nil : hoveredControl) }
        .animation(YYMotion.quick, value: hovered)
        .animation(YYMotion.quick, value: active)
        .clipShape(Circle())
        .modifier(StepOrbGlass(paper: paper, active: active, accent: accent))
        .help(String(localized: "逐句朗读"))
        .accessibilityLabel(Text("逐句朗读"))
    }
    #endif

    private func readerTextControl(_ label: String, id: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(label)
                .font(.yy(size: 11, weight: .medium))
                .monospacedDigit()
                .foregroundStyle(hoveredControl == id ? YYColor.t1 : YYColor.t2)
                .padding(.horizontal, 6)
                .frame(height: 26)
                .background(
                    RoundedRectangle(cornerRadius: 6, style: .continuous)
                        .fill(hoveredControl == id ? YYColor.inset.opacity(0.6) : Color.clear)
                )
                .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .onHover { over in hoveredControl = over ? id : (hoveredControl == id ? nil : hoveredControl) }
    }

    /// iOS matching floating two-tier stationery podcast card (`YYColor.card` + `PodcastStyle.leafSurface`).
    private func phoneFloatingCard(_ issue: PodcastIssue, segments: [PlayerSegment], liveTime: Double) -> some View {
        let isPlayingNow = isActive && hub.isPlaying
        let curSeg = activeSegment(in: segments, at: liveTime)
        let topicCount = segments.filter { !$0.isAd }.count

        return VStack(spacing: 0) {
            VStack(spacing: 5) {
                HStack(spacing: 6) {
                    if segments.count > 1, let curSeg {
                        Menu {
                            ForEach(segments) { seg in
                                Button {
                                    if !isActive { hub.start(issue, from: seg.startSec) }
                                    else { hub.seek(to: seg.startSec) }
                                } label: {
                                    Text("\(PodcastFormat.clock(seg.startSec))  \(seg.title)")
                                }
                            }
                        } label: {
                            HStack(spacing: 5) {
                                if let tIdx = curSeg.topicIndex, topicCount > 0 {
                                    Text(String(format: "%02d/%02d", tIdx, topicCount))
                                        .font(.yy(size: 10.5, weight: .medium))
                                        .monospacedDigit()
                                        .foregroundStyle(YYColor.t2)
                                }
                                Text(curSeg.title)
                                    .font(.yy(size: 11.5, weight: .medium))
                                    .foregroundStyle(YYColor.t1)
                                    .lineLimit(1)
                                PodcastGlyphView(glyph: .chevronDown, size: 9.5, lineWidth: 1.5)
                                    .foregroundStyle(YYColor.t3)
                            }
                        }
                        .buttonStyle(.plain)
                    } else {
                        Text(issue.showTitle)
                            .font(.yy(size: 11.5, weight: .medium))
                            .foregroundStyle(YYColor.t2)
                            .lineLimit(1)
                    }
                    Spacer(minLength: 6)
                    Text("\(PodcastFormat.clock(liveTime)) / \(PodcastFormat.clock(totalDuration))")
                        .font(.yy(size: 10))
                        .monospacedDigit()
                        .foregroundStyle(YYColor.t3)
                        .fixedSize()
                }
                segmentedScrubber(issue, segments: segments, liveTime: liveTime)
            }
            .padding(.horizontal, 14)
            .padding(.top, 10)
            .padding(.bottom, 7)
            .background(
                UnevenRoundedRectangle(
                    topLeadingRadius: 14,
                    bottomLeadingRadius: 0,
                    bottomTrailingRadius: 0,
                    topTrailingRadius: 14,
                    style: .continuous
                )
                .fill(YYColor.card)
            )

            Rectangle().fill(YYColor.line).frame(height: 0.5)

            HStack(spacing: 6) {
                HStack(spacing: 3) {
                    readerTextControl("-15s", id: "p-back") { hub.skip(by: -15) }

                    Button { hub.selectAndPlay(issue) } label: {
                        Image(systemName: isPlayingNow ? "pause.fill" : "play.fill")
                            .font(.system(size: 11, weight: .semibold))
                            .foregroundStyle(YYColor.card)
                            .offset(x: isPlayingNow ? 0 : 1)
                            .frame(width: 30, height: 30)
                            .background(YYColor.t1, in: Circle())
                    }
                    .buttonStyle(YYPressStyle(scale: 0.94))
                    .padding(.horizontal, 2)

                    readerTextControl("+15s", id: "p-fwd") { hub.skip(by: 15) }
                    listenCardTriggerButton(issue, liveTime: liveTime)
                }
                Spacer(minLength: 4)
                HStack(spacing: 4) {
                    if hub.stepMode && !shownSentences.isEmpty {
                        Button { triggerClipMoment() } label: {
                            PodcastGlyphView(glyph: clipFlash ? .bookmarkFilled : .bookmark, size: 13.5, lineWidth: 1.45)
                                .foregroundStyle(clipFlash ? tint.accent : YYColor.t2)
                                .frame(width: 28, height: 28)
                        }
                        .buttonStyle(.plain)
                        .accessibilityLabel(Text("原声划线"))
                    }

                    if ShadowingFeature.enabled && !shownSentences.isEmpty {
                        PodcastPaperPill(
                            title: shadowing ? String(localized: "跟读中") : String(localized: "跟读"),
                            symbol: "waveform.and.mic",
                            accent: shadowing,
                            selected: shadowing,
                            height: 26,
                            horizontalPadding: 8
                        ) {
                            withAnimation(YYMotion.quick) {
                                if shadowing {
                                    stopPodcastShadowingPlayback()
                                    shadowingRequest = nil
                                } else {
                                    openPodcastShadowing(issue)
                                }
                            }
                        }
                    }

                    PodcastPaperPill(
                        title: interrupting ? String(localized: "插话中") : String(localized: "插话"),
                        symbol: interrupting ? "mic.fill" : "mic",
                        accent: true,
                        selected: interrupting,
                        height: 26,
                        horizontalPadding: 9
                    ) {
                        stopPodcastShadowingPlayback()
                        shadowingRequest = nil
                        if interrupting { closeInterrupt() } else { beginInterrupt() }
                    }
                }
            }
            .padding(.horizontal, 12)
            .frame(height: 44)
            .background(
                UnevenRoundedRectangle(
                    topLeadingRadius: 0,
                    bottomLeadingRadius: 14,
                    bottomTrailingRadius: 14,
                    topTrailingRadius: 0,
                    style: .continuous
                )
                .fill(PodcastStyle.leafSurface(scheme))
            )
        }
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .strokeBorder(PodcastStyle.hairline(scheme), lineWidth: 0.5)
        )
        .shadow(
            color: scheme == .dark ? Color.black.opacity(0.45) : Color(yy: YYRGBA(51, 46, 41, 0.12)),
            radius: 18,
            y: 6
        )
    }

    private struct SegLayout {
        let seg: PlayerSegment
        let x: CGFloat
        let width: CGFloat
    }

    private func computeSegLayouts(segments: [PlayerSegment], totalWidth: CGFloat, gap: CGFloat) -> [SegLayout] {
        guard !segments.isEmpty else { return [] }
        let usable = max(1, totalWidth - gap * CGFloat(max(0, segments.count - 1)))
        let totalDur = max(1, segments.reduce(0) { $0 + $1.duration })
        let minWeight = segments.count > 1 ? totalDur * 0.065 : totalDur
        let weights = segments.map { max($0.duration, minWeight) }
        let weightSum = max(1, weights.reduce(0, +))

        var out: [SegLayout] = []
        var cursor: CGFloat = 0
        for (i, seg) in segments.enumerated() {
            let w = usable * CGFloat(weights[i] / weightSum)
            out.append(SegLayout(seg: seg, x: cursor, width: max(4, w)))
            cursor += w + gap
        }
        return out
    }

    private func xPosition(for sec: Double, layouts: [SegLayout]) -> CGFloat {
        guard let first = layouts.first, let last = layouts.last else { return 0 }
        for item in layouts {
            if sec <= item.seg.endSec || item.seg.id == last.seg.id {
                let frac = min(1, max(0, (sec - item.seg.startSec) / item.seg.duration))
                return item.x + item.width * CGFloat(frac)
            }
        }
        return first.x
    }

    private func time(for x: CGFloat, layouts: [SegLayout]) -> Double {
        guard let first = layouts.first else { return 0 }
        var target = first
        for item in layouts {
            if x >= item.x - 1.5 {
                target = item
            } else {
                break
            }
        }
        let frac = min(1, max(0, Double((x - target.x) / max(1, target.width))))
        return target.seg.startSec + target.seg.duration * frac
    }

    /// Segmented Information-Density Scrubber:
    /// - Visually separates chapters with `3pt` gaps so listeners read structure at a glance.
    /// - Dims ad/intro folds, highlights active topic in `tint.accent`, marks saved clips in warm amber,
    ///   and glides a live floating preview pill (topic + clock) on hover or drag.
    private func segmentedScrubber(_ issue: PodcastIssue, segments: [PlayerSegment], liveTime: Double) -> some View {
        let activeDrag = hoveringScrub || scrubbingValue != nil
        let gap: CGFloat = segments.count > 1 ? 3.5 : 0
        let previewSec = scrubbingValue ?? hoverScrubSec
        let curSegID = activeSegment(in: segments, at: liveTime)?.id
        let previewSeg = previewSec.flatMap { activeSegment(in: segments, at: $0) }
        let clipGold = Color(yy: YYRGBA(201, 154, 59))
        let idleTrack = scheme == .dark
            ? Color.white.opacity(0.14)
            : Color(yy: YYRGBA(38, 34, 28, 0.13))
        let hoverTrack = scheme == .dark
            ? Color.white.opacity(0.22)
            : Color(yy: YYRGBA(38, 34, 28, 0.20))

        return GeometryReader { geo in
            let w = max(1, geo.size.width)
            let layouts = computeSegLayouts(segments: segments, totalWidth: w, gap: gap)
            let knobSize: CGFloat = activeDrag ? 10.5 : 8.5
            let knobX = max(knobSize / 2, min(w - knobSize / 2, xPosition(for: liveTime, layouts: layouts)))

            ZStack(alignment: .leading) {
                ForEach(layouts, id: \.seg.id) { item in
                    let isCurrent = item.seg.id == curSegID
                    let isHoveredSeg = previewSeg?.id == item.seg.id && previewSec != nil
                    let barH: CGFloat = item.seg.isAd
                        ? (isHoveredSeg ? 4.5 : 2.6)
                        : (isHoveredSeg ? 6.2 : (isCurrent ? (activeDrag ? 5.2 : 4.6) : (activeDrag ? 4.2 : 3.6)))
                    let fillFrac: CGFloat = {
                        if liveTime >= item.seg.endSec { return 1 }
                        if liveTime <= item.seg.startSec { return 0 }
                        return CGFloat((liveTime - item.seg.startSec) / item.seg.duration)
                    }()

                    ZStack(alignment: .leading) {
                        Capsule()
                            .fill(isHoveredSeg ? hoverTrack : idleTrack)
                            .frame(width: item.width, height: barH)

                        if fillFrac > 0 {
                            Capsule()
                                .fill(
                                    item.seg.isAd
                                        ? YYColor.t3.opacity(0.55)
                                        : (isCurrent ? tint.accent : YYColor.t1.opacity(0.70))
                                )
                                .frame(width: max(barH, item.width * fillFrac), height: barH)
                        }

                        // Saved clip markers ("原声摘") inside this segment
                        ForEach(Array(item.seg.clipTimes.enumerated()), id: \.offset) { _, clipSec in
                            let cFrac = min(1, max(0, CGFloat((clipSec - item.seg.startSec) / item.seg.duration)))
                            Capsule()
                                .fill(clipGold)
                                .frame(width: 2.5, height: barH + 2.5)
                                .offset(x: max(0, min(item.width - 2.5, item.width * cFrac - 1.25)))
                        }
                    }
                    .opacity(item.seg.isAd ? (isHoveredSeg ? 0.78 : 0.42) : 1.0)
                    .position(x: item.x + item.width / 2, y: geo.size.height / 2)
                }

                // Active playhead knob
                Circle()
                    .fill(scrubbingValue != nil ? tint.accent : YYColor.t1)
                    .frame(width: knobSize, height: knobSize)
                    .overlay(Circle().stroke(YYColor.card, lineWidth: 1.5))
                    .shadow(color: .black.opacity(0.16), radius: 2, y: 1)
                    .position(x: knobX, y: geo.size.height / 2)

                // Floating live hover/drag preview tooltip (`03 · 流体智力与 ARC-AGI · 14:22`)
                if let pSec = previewSec, let pSeg = previewSeg {
                    let rawX = xPosition(for: pSec, layouts: layouts)
                    let clampedX = max(56, min(w - 56, rawX))
                    HStack(spacing: 5) {
                        if pSeg.isAd {
                            Text("赞助")
                                .font(.yy(size: 9.5, weight: .semibold))
                                .foregroundStyle(YYColor.card.opacity(0.72))
                        } else if let tIdx = pSeg.topicIndex, segments.count > 1 {
                            Text(String(format: "%02d", tIdx))
                                .font(.yy(size: 10, weight: .semibold))
                                .monospacedDigit()
                                .foregroundStyle(YYColor.card.opacity(0.75))
                        }
                        if segments.count > 1 {
                            Text(pSeg.title)
                                .font(.yy(size: 10.5, weight: .medium))
                                .lineLimit(1)
                            Text("·")
                                .opacity(0.45)
                        }
                        Text(PodcastFormat.clock(pSec))
                            .font(.yy(size: 10.5, weight: .semibold))
                            .monospacedDigit()
                    }
                    .foregroundStyle(YYColor.card)
                    .padding(.horizontal, 9)
                    .frame(height: 23)
                    .frame(maxWidth: 240)
                    .background(YYColor.t1, in: Capsule())
                    .shadow(color: .black.opacity(0.18), radius: 7, y: 2)
                    .fixedSize()
                    .position(x: clampedX, y: -18)
                    .allowsHitTesting(false)
                }
            }
            .frame(maxHeight: .infinity)
            .contentShape(.rect)
            #if os(macOS)
            .onContinuousHover { phase in
                switch phase {
                case .active(let loc):
                    hoveringScrub = true
                    hoverScrubSec = time(for: loc.x, layouts: layouts)
                case .ended:
                    hoveringScrub = false
                    hoverScrubSec = nil
                }
            }
            #endif
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { v in
                        guard totalDuration > 0 else { return }
                        scrubbingValue = time(for: v.location.x, layouts: layouts)
                    }
                    .onEnded { v in
                        guard totalDuration > 0 else { return }
                        let target = time(for: v.location.x, layouts: layouts)
                        scrubbingValue = nil
                        if !isActive { hub.start(issue, from: target) }
                        else { hub.seek(to: target) }
                    }
            )
        }
        .frame(height: 18)
        .animation(YYMotion.quick, value: hoveringScrub)
    }

    private func triggerClipMoment() {
        Task {
            if let issue, !isActive {
                hub.start(issue, from: displayedTime)
                hub.pause()
            }
            if await hub.markCurrentMoment() != nil {
                if !drawerOpen { hasNewClipDot = true }
                clipFlashTask?.cancel()
                clipFlash = true
                #if os(macOS)
        showToast(String(localized: "已记下原声片段，存入右侧「书摘」"))
        #else
        showToast(String(localized: "已记下原声片段，存入「书摘」"))
        #endif
                clipFlashTask = Task {
                    try? await Task.sleep(for: .seconds(1.5))
                    if !Task.isCancelled { clipFlash = false }
                }
            }
        }
    }

    private func showToast(_ text: String, icon: String = "checkmark") {
        library.note(icon: icon, text, "")
    }

    private func beginInterrupt() {
        latestInterruptReply = nil
        interrupting = true
        hub.setDucking(true)
        interruptFocused = true
    }

    private func closeInterrupt() {
        interrupting = false
        latestInterruptReply = nil
        interruptQuestion = ""
        interruptFocused = false
        hub.resumeAfterInterrupt()
    }

    private func dismissInterruptWithoutResume() {
        interrupting = false
        latestInterruptReply = nil
        interruptQuestion = ""
        interruptFocused = false
        hub.stopVoiceInterrupt(cancel: true)
        hub.stopSpeakingInterruptAnswer()
        hub.setDucking(false)
    }

    private func toggleVoiceDictation(_ issue: PodcastIssue) {
        guard !hub.isStartingVoiceInterrupt else { return }
        if hub.isListeningInterrupt {
            hub.stopVoiceInterrupt(cancel: false)
            let trimmed = interruptQuestion.trimmingCharacters(in: .whitespacesAndNewlines)
            if !trimmed.isEmpty {
                sendInterrupt(issue)
            }
        } else {
            latestInterruptReply = nil
            interruptFocused = false
            let lang = CohereListener.normalizeRequestLanguage(issue.language)
            Task {
                let started = await hub.startVoiceInterrupt(language: lang) { partial in
                    interruptQuestion = partial
                }
                if !started {
                    interruptFocused = true
                }
            }
        }
    }

    private func sendInterrupt(_ issue: PodcastIssue) {
        hub.stopVoiceInterrupt(cancel: true)
        let q = interruptQuestion.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !q.isEmpty else { return }
        sendingInterrupt = true
        Task {
            let saved = await hub.submitInterrupt(issueID: issue.id, question: q)
            interruptQuestion = ""
            sendingInterrupt = false
            if let saved {
                latestInterruptReply = saved
            }
        }
    }
}

/// Shared mutable cache of rendered vocabulary run bounding boxes inside each sentence's `Text` view.
private final class PodcastWordRectStore: @unchecked Sendable {
    var rects: [String: CGRect] = [:]
    /// Per-line bounding boxes for wrapped multi-word phrases (populated on macOS 14 / iOS 17 via CoreText).
    var segments: [String: [CGRect]] = [:]

    func hitRects(for key: String) -> [CGRect] {
        if let segs = segments[key], !segs.isEmpty {
            return segs
        }
        if let rect = rects[key] {
            return [rect]
        }
        return []
    }
}

/// Computes local SwiftUI bounding boxes for matched vocabulary spans via CoreText on macOS 14 / iOS 17
/// where `TextRenderer` is unavailable, so both tap lookup and hover highlighting stay functional.
private struct PodcastLegacyWordLayoutModifier: ViewModifier {
    let text: String
    let isLatin: Bool
    let fontSize: CGFloat
    let lineSpacing: CGFloat
    let spans: [(key: String, range: NSRange)]
    let store: PodcastWordRectStore
    @State private var measuredSize: CGSize = .zero

    private var layoutKey: String {
        "\(text)|\(isLatin)|\(fontSize)|\(spans.map { "\($0.key):\($0.range.location),\($0.range.length)" }.joined(separator: ";"))"
    }

    func body(content: Content) -> some View {
        content
            .onGeometryChange(for: CGSize.self) { $0.size } action: { newSize in
                measuredSize = newSize
                recompute(for: newSize)
            }
            .onChange(of: layoutKey) { _, _ in
                if measuredSize.width > 1 {
                    recompute(for: measuredSize)
                }
            }
    }

    private func recompute(for size: CGSize) {
        guard !spans.isEmpty, size.width > 1 else { return }
        let font = Self.makeCTFont(isLatin: isLatin, size: fontSize)
        var spacing = lineSpacing
        var alignment: CTTextAlignment = .left
        var lineBreak: CTLineBreakMode = .byWordWrapping
        let paraStyle: CTParagraphStyle = withUnsafePointer(to: &spacing) { spPtr in
            withUnsafePointer(to: &alignment) { alignPtr in
                withUnsafePointer(to: &lineBreak) { breakPtr in
                    let settings = [
                        CTParagraphStyleSetting(spec: .lineSpacingAdjustment, valueSize: MemoryLayout<CGFloat>.size, value: spPtr),
                        CTParagraphStyleSetting(spec: .alignment, valueSize: MemoryLayout<CTTextAlignment>.size, value: alignPtr),
                        CTParagraphStyleSetting(spec: .lineBreakMode, valueSize: MemoryLayout<CTLineBreakMode>.size, value: breakPtr),
                    ]
                    return CTParagraphStyleCreate(settings, settings.count)
                }
            }
        }
        let attrString = NSAttributedString(
            string: text,
            attributes: [
                NSAttributedString.Key(kCTFontAttributeName as String): font,
                NSAttributedString.Key(kCTParagraphStyleAttributeName as String): paraStyle,
            ]
        )
        let framesetter = CTFramesetterCreateWithAttributedString(attrString as CFAttributedString)
        let fullRange = CFRange(location: 0, length: attrString.length)
        let suggested = CTFramesetterSuggestFrameSizeWithConstraints(
            framesetter,
            fullRange,
            nil,
            CGSize(width: size.width, height: .greatestFiniteMagnitude),
            nil
        )
        let frameHeight = max(suggested.height, size.height, 1)
        let path = CGPath(rect: CGRect(x: 0, y: 0, width: size.width, height: frameHeight), transform: nil)
        let frame = CTFramesetterCreateFrame(framesetter, fullRange, path, nil)
        guard let lines = CTFrameGetLines(frame) as? [CTLine], !lines.isEmpty else { return }
        var origins = [CGPoint](repeating: .zero, count: lines.count)
        CTFrameGetLineOrigins(frame, CFRange(location: 0, length: 0), &origins)

        for span in spans {
            let matchStart = span.range.location
            let matchEnd = span.range.location + span.range.length
            var rects: [CGRect] = []
            for (i, line) in lines.enumerated() {
                let lineRange = CTLineGetStringRange(line)
                let lineStart = lineRange.location
                let lineEnd = lineRange.location + lineRange.length
                let segStart = max(matchStart, lineStart)
                let segEnd = min(matchEnd, lineEnd)
                guard segStart < segEnd else { continue }
                var ascent: CGFloat = 0
                var descent: CGFloat = 0
                var leading: CGFloat = 0
                CTLineGetTypographicBounds(line, &ascent, &descent, &leading)
                let x1 = CTLineGetOffsetForStringIndex(line, segStart, nil)
                let x2 = CTLineGetOffsetForStringIndex(line, segEnd, nil)
                let minX = origins[i].x + min(x1, x2)
                let maxX = origins[i].x + max(x1, x2)
                let topY = frameHeight - origins[i].y - ascent
                let height = max(1, ascent + descent)
                rects.append(CGRect(x: minX, y: topY, width: max(1, maxX - minX), height: height))
            }
            if let first = rects.first {
                store.segments[span.key] = rects
                store.rects[span.key] = first
            }
        }
    }

    private static func makeCTFont(isLatin: Bool, size: CGFloat) -> CTFont {
        if isLatin {
            #if os(macOS)
            if let f = NSFont(name: "Georgia", size: size) { return f as CTFont }
            #else
            if let f = UIFont(name: "Georgia", size: size) { return f as CTFont }
            #endif
        } else {
            #if os(macOS)
            if let f = NSFont(name: "STSongti-SC-Regular", size: size) ?? NSFont(name: "Songti SC", size: size) {
                return f as CTFont
            }
            #else
            if let f = UIFont(name: "STSongti-SC-Regular", size: size) ?? UIFont(name: "Songti SC", size: size) {
                return f as CTFont
            }
            #endif
        }
        let desc = CTFontDescriptorCreateWithAttributes([kCTFontSizeAttribute: size] as CFDictionary)
        return CTFontCreateWithFontDescriptor(desc, size, nil)
    }
}

/// Custom `TextAttribute` marking inline vocabulary words for `1.6pt` dotted accent underlining (`.vocab-w`).
@available(macOS 15.0, iOS 18.0, *)
private struct PodcastDottedWordAttribute: TextAttribute, Hashable {
    let key: String
    let isHighlighted: Bool
    let store: PodcastWordRectStore

    static func == (lhs: Self, rhs: Self) -> Bool {
        lhs.key == rhs.key && lhs.isHighlighted == rhs.isHighlighted && lhs.store === rhs.store
    }

    func hash(into hasher: inout Hasher) {
        hasher.combine(key)
        hasher.combine(isHighlighted)
        hasher.combine(ObjectIdentifier(store))
    }
}

/// Marker `TextAttribute` rendering the Reader's 5 unified `ReadHighlightStyle` visuals
/// (`fill` / `sweep` / `focus` / `line`; `text` is pure foreground color) per spoken word.
@available(macOS 15.0, iOS 18.0, *)
private struct PodcastReadHighlightAttribute: TextAttribute, Hashable {
    enum Kind: Hashable {
        case fillWash
        case sweepTail
        case sweepHead
        case underline
    }
    let kind: Kind
}

/// Custom `TextRenderer` that records the exact typographic bounding box of each vocabulary word,
/// draws the Reader-unified read-aloud highlight (`fill` / `sweep` / `focus` / `line`) on spoken words,
/// and strokes a `1.6pt` dotted accent line directly beneath vocabulary words.
@available(macOS 15.0, iOS 18.0, *)
private struct PodcastDottedTextRenderer: TextRenderer {
    let dotColor: Color
    var readHighlightInk: Color = .clear
    var readHighlightFill: Color = .clear

    func draw(layout: Text.Layout, in context: inout GraphicsContext) {
        for line in layout {
            for run in line {
                let rect = run.typographicBounds.rect
                if let hl = run[PodcastReadHighlightAttribute.self] {
                    switch hl.kind {
                    case .fillWash:
                        let bgRect = rect.insetBy(dx: -1.5, dy: -1)
                        context.fill(
                            RoundedRectangle(cornerRadius: 4, style: .continuous).path(in: bgRect),
                            with: .color(readHighlightFill)
                        )
                    case .sweepTail:
                        let bgRect = rect.insetBy(dx: -1.5, dy: -1)
                        context.fill(
                            RoundedRectangle(cornerRadius: 4, style: .continuous).path(in: bgRect),
                            with: .color(readHighlightFill.opacity(0.65))
                        )
                    case .sweepHead:
                        let bgRect = rect.insetBy(dx: -2, dy: -1.5)
                        context.fill(
                            RoundedRectangle(cornerRadius: 4, style: .continuous).path(in: bgRect),
                            with: .color(readHighlightFill)
                        )
                    case .underline:
                        var path = Path()
                        let y = rect.maxY + 1.5
                        path.move(to: CGPoint(x: rect.minX, y: y))
                        path.addLine(to: CGPoint(x: rect.maxX, y: y))
                        context.stroke(
                            path,
                            with: .color(readHighlightInk),
                            style: StrokeStyle(lineWidth: 2.0, lineCap: .round)
                        )
                    }
                }
                if let attr = run[PodcastDottedWordAttribute.self] {
                    attr.store.rects[attr.key] = rect
                    if attr.isHighlighted {
                        let bgRect = rect.insetBy(dx: -3, dy: -1)
                        context.fill(
                            RoundedRectangle(cornerRadius: 4, style: .continuous).path(in: bgRect),
                            with: .color(dotColor.opacity(0.12))
                        )
                    }
                    context.draw(run)
                    var path = Path()
                    let y = rect.maxY + 1.5
                    path.move(to: CGPoint(x: rect.minX, y: y))
                    path.addLine(to: CGPoint(x: rect.maxX, y: y))
                    context.stroke(
                        path,
                        with: .color(dotColor),
                        style: StrokeStyle(lineWidth: 1.6, lineCap: .round, dash: [0.5, 3.6])
                    )
                } else {
                    context.draw(run)
                }
            }
        }
    }
}

/// Maps a local tap point inside a transcript `Text` view to its UTF-16 code-unit offset via CoreText,
/// computed lazily only on tap so scrolling incurs zero overhead.
private enum PodcastTextHitTest {
    static func utf16Offset(
        at point: CGPoint,
        in text: String,
        width: CGFloat,
        isLatin: Bool,
        fontSize: CGFloat,
        lineSpacing: CGFloat
    ) -> Int? {
        guard !text.isEmpty, width > 1 else { return nil }
        let font = makeCTFont(isLatin: isLatin, size: fontSize)
        var spacing = lineSpacing
        var alignment: CTTextAlignment = .left
        var lineBreak: CTLineBreakMode = .byWordWrapping
        let paraStyle: CTParagraphStyle = withUnsafePointer(to: &spacing) { spPtr in
            withUnsafePointer(to: &alignment) { alignPtr in
                withUnsafePointer(to: &lineBreak) { breakPtr in
                    let settings = [
                        CTParagraphStyleSetting(spec: .lineSpacingAdjustment, valueSize: MemoryLayout<CGFloat>.size, value: spPtr),
                        CTParagraphStyleSetting(spec: .alignment, valueSize: MemoryLayout<CTTextAlignment>.size, value: alignPtr),
                        CTParagraphStyleSetting(spec: .lineBreakMode, valueSize: MemoryLayout<CTLineBreakMode>.size, value: breakPtr),
                    ]
                    return CTParagraphStyleCreate(settings, settings.count)
                }
            }
        }
        let attr = NSAttributedString(
            string: text,
            attributes: [
                NSAttributedString.Key(kCTFontAttributeName as String): font,
                NSAttributedString.Key(kCTParagraphStyleAttributeName as String): paraStyle,
            ]
        )
        let framesetter = CTFramesetterCreateWithAttributedString(attr as CFAttributedString)
        let fullRange = CFRange(location: 0, length: attr.length)
        let suggested = CTFramesetterSuggestFrameSizeWithConstraints(
            framesetter,
            fullRange,
            nil,
            CGSize(width: width, height: .greatestFiniteMagnitude),
            nil
        )
        let frameHeight = max(suggested.height, 1)
        let path = CGPath(rect: CGRect(x: 0, y: 0, width: width, height: frameHeight), transform: nil)
        let frame = CTFramesetterCreateFrame(framesetter, fullRange, path, nil)
        guard let lines = CTFrameGetLines(frame) as? [CTLine], !lines.isEmpty else { return nil }
        var origins = [CGPoint](repeating: .zero, count: lines.count)
        CTFrameGetLineOrigins(frame, CFRange(location: 0, length: 0), &origins)

        // Pick the line closest vertically to `point.y` (top-down SwiftUI coordinates).
        var bestLineIdx = 0
        var bestDist = CGFloat.greatestFiniteMagnitude
        for (i, line) in lines.enumerated() {
            var ascent: CGFloat = 0
            var descent: CGFloat = 0
            var leading: CGFloat = 0
            CTLineGetTypographicBounds(line, &ascent, &descent, &leading)
            let topY = frameHeight - origins[i].y - ascent
            let bottomY = frameHeight - origins[i].y + descent
            let dist: CGFloat = if point.y < topY {
                topY - point.y
            } else if point.y > bottomY {
                point.y - bottomY
            } else {
                0
            }
            if dist < bestDist {
                bestDist = dist
                bestLineIdx = i
            }
        }
        let line = lines[bestLineIdx]
        let localX = point.x - origins[bestLineIdx].x
        let idx = CTLineGetStringIndexForPosition(line, CGPoint(x: max(0, localX), y: 0))
        guard idx != kCFNotFound else { return nil }
        return max(0, min(attr.length - 1, idx))
    }

    private static func makeCTFont(isLatin: Bool, size: CGFloat) -> CTFont {
        if isLatin {
            #if os(macOS)
            if let f = NSFont(name: "Georgia", size: size) { return f as CTFont }
            #else
            if let f = UIFont(name: "Georgia", size: size) { return f as CTFont }
            #endif
        } else {
            #if os(macOS)
            if let f = NSFont(name: "STSongti-SC-Regular", size: size) ?? NSFont(name: "Songti SC", size: size) {
                return f as CTFont
            }
            #else
            if let f = UIFont(name: "STSongti-SC-Regular", size: size) ?? UIFont(name: "Songti SC", size: size) {
                return f as CTFont
            }
            #endif
        }
        let desc = CTFontDescriptorCreateWithAttributes([kCTFontSizeAttribute: size] as CFDictionary)
        return CTFontCreateWithFontDescriptor(desc, size, nil)
    }
}

/// Isolates 16Hz `hub.currentTime` observation exclusively to the ONE currently active sentence so
/// word-by-word highlight glides smoothly while hundreds of inactive rows perform zero work.
private struct PodcastActiveWordClock<Content: View>: View {
    let hub: PodcastHub
    let isActiveIssue: Bool
    let fallbackTime: Double
    let scrubbingValue: Double?
    let words: [SubtitleWord]
    let sentenceT0: Double
    @ViewBuilder let content: (Int?) -> Content

    var body: some View {
        let t = scrubbingValue ?? (isActiveIssue ? hub.currentTime : fallbackTime)
        let idx = Self.activeWordIndex(in: words, at: t, sentenceT0: sentenceT0)
        content(idx)
    }

    static func activeWordIndex(in words: [SubtitleWord], at time: Double, sentenceT0: Double) -> Int? {
        guard !words.isEmpty else { return nil }
        if time < max(0, sentenceT0 - 0.05) { return -1 }
        var chosen = 0
        for (i, w) in words.enumerated() {
            if time >= w.t0 - 0.02 {
                chosen = i
            } else {
                break
            }
        }
        if let last = words.last, time > last.t1 + 0.08 {
            return words.count
        }
        return chosen
    }
}

/// Non-observable storage for per-sentence frames so scroll geometry updates never re-render `PodcastReaderView.body`.
private final class PodcastSentenceFrameBox {
    var frames: [String: CGRect] = [:]
}

/// Isolates 4Hz `hub.currentTime` observation exclusively to the bottom player dock so the
/// multi-hundred-sentence transcript view is never invalidated on sub-second audio progress ticks.
private struct PodcastLiveTimeScope<Content: View>: View {
    let hub: PodcastHub
    let isActive: Bool
    let fallbackTime: Double
    let scrubbingValue: Double?
    @ViewBuilder let content: (Double) -> Content

    var body: some View {
        let t = scrubbingValue ?? (isActive ? hub.currentTime : fallbackTime)
        content(t)
    }
}

/// Subtle organic 5-bar live acoustic indicator driven by real microphone RMS level during voice interject.
private struct VoiceLevelBars: View {
    let level: CGFloat
    let tint: Color

    private let weights: [CGFloat] = [0.45, 0.85, 1.0, 0.72, 0.40]

    var body: some View {
        HStack(spacing: 1.8) {
            ForEach(Array(weights.enumerated()), id: \.offset) { _, w in
                Capsule()
                    .fill(tint)
                    .frame(width: 2, height: max(4, min(13, 3.5 + 10.5 * level * w)))
            }
        }
        .frame(height: 13)
        .animation(.easeOut(duration: 0.08), value: level)
    }
}

/// Book-Reader-identical Listen popover card (`ListenCard` 1:1) for Podcast playback:
/// speed slider (`0.8× .. 3×` · 不变调), per-episode independent volume (`0%–150%` · 跟随系统),
/// in-card sliding `朗读高亮` visual picker subpage, and `逐句模式` / `盲听` toggle tiles.
private struct PodcastListenCard: View {
    let hub: PodcastHub
    let issue: PodcastIssue
    let hasSentences: Bool
    let remainingMinutes: Int
    let listenOnly: Bool
    let readHighlightStyle: ReadHighlightStyle
    let readHighlightColor: String?
    let onUpdateHighlight: ((inout ReaderSettings) -> Void) -> Void
    let onToggleStepMode: (Bool) -> Void
    let onToggleBlind: () -> Void
    let onOpenShadowing: () -> Void

    @Environment(\.colorScheme) private var scheme
    @State private var highlightOpen = false
    @State private var previewDark = false
    @State private var hoveringHighlightRow = false
    @State private var mainHeight: CGFloat = 0

    private let tint = YYTint.standard
    private let palette = colorPalette()
    private static let rateMarks: [Float] = [0.8, 1.0, 1.5, 2.0, 2.5, 3.0]

    private var activePaper: YYPaper {
        scheme == .dark ? Paper.kamiNight.tokens : Paper.kami.tokens
    }

    var body: some View {
        Group {
            if highlightOpen {
                highlightSubpage
                    .frame(minHeight: mainHeight, alignment: .top)
                    .transition(
                        YYMotion.reduce
                            ? .opacity
                            : .asymmetric(
                                insertion: .move(edge: .trailing).combined(with: .opacity),
                                removal: .move(edge: .trailing).combined(with: .opacity)
                            )
                    )
            } else {
                mainContent
                    .onGeometryChange(for: CGFloat.self, of: \.size.height) { h in
                        if h > 0, !highlightOpen { mainHeight = ceil(h) }
                    }
                    .transition(
                        YYMotion.reduce
                            ? .opacity
                            : .asymmetric(
                                insertion: .move(edge: .leading).combined(with: .opacity),
                                removal: .move(edge: .leading).combined(with: .opacity)
                            )
                    )
            }
        }
        .clipped()
        .animation(YYMotion.standard, value: highlightOpen)
        .padding(.horizontal, 16)
        #if os(iOS)
        .padding(.top, 20)
        .padding(.bottom, 18)
        #else
        .padding(.vertical, 14)
        .frame(width: 460)
        .fixedSize(horizontal: false, vertical: true)
        #endif
        .onAppear { previewDark = scheme == .dark }
    }

    private var mainContent: some View {
        VStack(alignment: .leading, spacing: 12) {
            #if os(macOS)
            HStack(spacing: 6) {
                Text("播客").font(.yy(size: 13.5, weight: .bold)).foregroundStyle(YYColor.t1)
                Spacer()
                if hub.stepMode && hasSentences {
                    HStack(spacing: 4) {
                        keyCap("↑")
                        keyCap("↓")
                        Text("上下句").padding(.trailing, 3)
                        keyCap("←")
                        Text("重播").padding(.trailing, 3)
                        keyCap("→")
                        Text("句末停").padding(.trailing, 3)
                        keyCap("H")
                        Text("原声划线")
                    }
                    .font(.yy(size: 10.5))
                    .foregroundStyle(YYColor.t3)
                } else {
                    HStack(spacing: 4) {
                        keyCap(String(localized: "空格"))
                        Text("播停").padding(.trailing, 4)
                        keyCap("[")
                        keyCap("]")
                        Text("上一句 / 下一句")
                    }
                    .font(.yy(size: 10.5))
                    .foregroundStyle(YYColor.t3)
                }
            }
            #else
            HStack(alignment: .center) {
                Text("播客")
                    .font(.yy(size: 15, weight: .bold))
                    .foregroundStyle(YYColor.t1)
                Spacer()
            }
            .padding(.horizontal, 2)
            #endif

            speedSection

            volumeSection

            if hasSentences {
                highlightRow
            }

            tilesSection
        }
    }

    private var volumeSection: some View {
        let vol = hub.volumeState(for: issue.id)
        return BookVolumeControl(
            followSystem: vol.followSystem,
            volume: vol.clampedVolume,
            onFollowSystemChange: { hub.setFollowSystemVolume($0, for: issue.id) },
            onVolumeChange: { hub.setIssueVolume($0, for: issue.id) },
            onToggleMute: { hub.toggleMute(for: issue.id) }
        )
    }

    private var speedSection: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Text("速度").font(.yy(size: 11.5, weight: .semibold)).foregroundStyle(YYColor.t1)
                Text(rateText(hub.rate) + "×").font(.yy(size: 17, weight: .bold)).foregroundStyle(YYColor.t1)
                Text("不变调")
                    .font(.yy(size: 10, weight: .medium))
                    .foregroundStyle(YYColor.t2)
                    .padding(.horizontal, 6)
                    .padding(.vertical, 3)
                    .background(YYColor.inset, in: .rect(cornerRadius: 5))
                Spacer()
                Text("本集约剩 \(remainingMinutes) 分钟")
                    .font(.yy(size: 10.5))
                    .foregroundStyle(YYColor.t3)
            }
            .monospacedDigit()
            .padding(.horizontal, 2)

            VStack(spacing: 2) {
                Slider(
                    value: Binding(
                        get: { min(3.0, max(0.8, Double(hub.rate))) },
                        set: { hub.rate = Float(($0 * 10).rounded() / 10) }
                    ),
                    in: 0.8 ... 3.0
                )
                .controlSize(.small)
                .accessibilityLabel(Text("速度"))
                .accessibilityValue(Text(String(format: "%.1f×", hub.rate)))
                .tint(YYTint.standard.fill)

                GeometryReader { g in
                    ForEach(Self.rateMarks, id: \.self) { mark in
                        Button { hub.rate = mark } label: {
                            Text(rateText(mark))
                                .font(.yy(size: 10, weight: abs(hub.rate - mark) < 0.05 ? .bold : .regular))
                                .foregroundStyle(abs(hub.rate - mark) < 0.05 ? YYColor.t1 : YYColor.t3)
                                .fixedSize()
                        }
                        .buttonStyle(.plain)
                        .position(x: 8 + (g.size.width - 16) * CGFloat((mark - 0.8) / 2.2), y: 7)
                    }
                }
                .frame(height: 14)
            }
            .padding(.horizontal, 9)
            .padding(.top, 2)
        }
    }

    private var highlightRow: some View {
        let accent = YYHexColor.previewColors(
            spec: readHighlightColor,
            dark: scheme == .dark,
            style: readHighlightStyle,
            paper: activePaper
        ).fg

        return Button {
            previewDark = scheme == .dark
            withAnimation(YYMotion.standard) { highlightOpen = true }
        } label: {
            HStack(spacing: 8) {
                Image(systemName: "highlighter")
                    .font(.yy(size: 12, weight: .medium))
                    .foregroundStyle(YYColor.t2)
                    .frame(width: 18)
                Text("朗读高亮")
                    .font(.yy(size: 12, weight: .medium))
                    .foregroundStyle(YYColor.t1)
                Spacer()
                Circle()
                    .fill(accent)
                    .frame(width: 8.5, height: 8.5)
                Text("\(readHighlightStyle.title) · \(YYHexColor.swatchLabel(for: readHighlightColor, palette: palette))")
                    .font(.yy(size: 11))
                    .foregroundStyle(YYColor.t2)
                Image(systemName: "chevron.right")
                    .font(.yy(size: 9.5, weight: .semibold))
                    .foregroundStyle(YYColor.t3)
            }
            .padding(.vertical, 6)
            .padding(.horizontal, 6)
            .background(hoveringHighlightRow ? YYColor.inset.opacity(0.65) : .clear, in: RoundedRectangle(cornerRadius: 8, style: .continuous))
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        #if os(macOS)
        .onHover { hoveringHighlightRow = $0 }
        #endif
    }

    @ViewBuilder
    private var tilesSection: some View {
        let stepDetail: String = if hasSentences {
            hub.stepMode ? String(localized: "每句停下") : String(localized: "关")
        } else {
            hub.stepMode ? String(localized: "待字幕就绪") : String(localized: "需先有字幕")
        }
        let items = Group {
            modeTile(
                icon: "arrow.down.to.line",
                title: String(localized: "逐句模式"),
                detail: stepDetail,
                on: hub.stepMode
            ) {
                onToggleStepMode(!hub.stepMode)
            }
            .help(String(localized: "每句朗读完毕自动暂停，按下一句继续"))

            modeTile(
                icon: "eye.slash",
                title: String(localized: "盲听"),
                detail: listenOnly ? String(localized: "已隐藏正文") : String(localized: "隐藏正文"),
                on: listenOnly
            ) {
                onToggleBlind()
            }
            #if os(macOS)
            .help(String(localized: "隐藏正文，悬停或点击句子可查看原文"))
            #else
            .help(String(localized: "隐藏正文，轻点句子可查看原文"))
            #endif

            if ShadowingFeature.enabled {
                modeTile(
                    icon: "waveform.and.mic",
                    title: String(localized: "跟读"),
                    detail: hasSentences ? String(localized: "专注练句") : String(localized: "需先有字幕"),
                    on: false
                ) {
                    onOpenShadowing()
                }
                .help(String(localized: "打开专注跟读练习页，逐句听读与评分"))
            }
        }

        #if os(iOS)
        LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 8), count: 2), spacing: 8) {
            items
        }
        #else
        LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 6), count: 2), spacing: 6) {
            items
        }
        #endif
    }

    private var highlightSubpage: some View {
        let previewPaper = previewDark ? Paper.kamiNight.tokens : Paper.kami.tokens
        let accent = YYHexColor.previewColors(
            spec: readHighlightColor,
            dark: previewDark,
            style: readHighlightStyle,
            paper: previewPaper
        ).fg

        return VStack(alignment: .leading, spacing: 12) {
            ZStack {
                Text("朗读高亮")
                    .font(.yy(size: 14, weight: .semibold))
                    .foregroundStyle(YYColor.t1)
                HStack {
                    Button {
                        withAnimation(YYMotion.standard) { highlightOpen = false }
                    } label: {
                        HStack(spacing: 3) {
                            Image(systemName: "chevron.left")
                                .font(.yy(size: 12, weight: .semibold))
                            Text("播客")
                                .font(.yy(size: 13, weight: .medium))
                        }
                        .foregroundStyle(YYColor.t2)
                        .frame(minHeight: 32)
                        .contentShape(Rectangle().inset(by: -6))
                    }
                    .buttonStyle(YYPressStyle(scale: 0.94))
                    Spacer()
                }
            }

            ReadHighlightPreviewCard(
                style: readHighlightStyle,
                colorSpec: readHighlightColor,
                previewDark: $previewDark
            )

            VStack(alignment: .leading, spacing: 6) {
                HStack {
                    Text("高亮方式")
                        .font(.yy(size: 11.5, weight: .medium))
                        .foregroundStyle(YYColor.t1)
                    Spacer()
                    Text(readHighlightStyle.detail)
                        .font(.yy(size: 10))
                        .foregroundStyle(YYColor.t3)
                        .lineLimit(1)
                }
                ReadHighlightStyleRow(selected: readHighlightStyle, accent: accent, compact: true) { style in
                    onUpdateHighlight { $0.readHighlight = style }
                }
            }

            VStack(alignment: .leading, spacing: 6) {
                HStack {
                    Text("高亮颜色")
                        .font(.yy(size: 11.5, weight: .medium))
                        .foregroundStyle(YYColor.t1)
                    Spacer()
                    Text(YYHexColor.swatchLabel(for: readHighlightColor, palette: palette))
                        .font(.yy(size: 10.5, weight: .medium))
                        .foregroundStyle(YYColor.t2)
                }
                ColorSwatchStrip(
                    selectedSpec: readHighlightColor,
                    allowAuto: true,
                    dark: previewDark
                ) { picked in
                    onUpdateHighlight { $0.readHighlightColor = picked }
                }
            }
        }
    }

    private func modeTile(icon: String, title: String, detail: String, on: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            HStack(spacing: 9) {
                Image(systemName: icon)
                    .font(.yy(size: 14, weight: .medium))
                    .frame(width: 16)
                VStack(alignment: .leading, spacing: 1) {
                    Text(title).font(.yy(size: 11.5, weight: .semibold))
                    Text(detail).font(.yy(size: 10)).foregroundStyle(YYColor.t2)
                }
                .lineLimit(1)
                Spacer(minLength: 0)
            }
            .foregroundStyle(on ? tint.accent : YYColor.t1)
            .padding(.horizontal, 10)
            .frame(height: 44)
            .frame(maxWidth: .infinity)
            .background(on ? tint.accentSoft : YYColor.inset, in: .rect(cornerRadius: 12))
            .animation(YYMotion.quick, value: on)
            .contentShape(.rect)
        }
        .buttonStyle(YYPressStyle(scale: 0.97))
    }

    private func keyCap(_ text: String) -> some View {
        Text(text)
            .font(.yy(size: 10, weight: .semibold))
            .foregroundStyle(YYColor.t1)
            .padding(.horizontal, 4)
            .frame(minWidth: 18)
            .frame(height: 17)
            .background(YYColor.inset, in: .rect(cornerRadius: 4))
            .overlay(RoundedRectangle(cornerRadius: 4).strokeBorder(YYColor.line, lineWidth: 0.5))
    }

    private func rateText(_ rate: Float) -> String {
        rate.formatted(.number.precision(.fractionLength(1)))
    }
}

#if os(macOS)
/// Window-scoped local `keyDown` monitor for `PodcastReaderView` (matching `SettingsWindowKeys`
/// and `VoicePickerKeys`) so sentence navigation keys (`↑` / `↓` / `←` / `→` / `Space` / `H` / `[` / `]`)
/// are consumed cleanly before AppKit/SwiftUI sends arrow keys to `MacShelfView`'s sidebar.
private struct PodcastReaderKeyMonitor: NSViewRepresentable {
    var handle: (NSEvent, Bool) -> Bool

    final class Host: NSView {
        var handle: ((NSEvent, Bool) -> Bool)?
        nonisolated(unsafe) private var monitor: Any?

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            monitor.map(NSEvent.removeMonitor)
            monitor = nil
            guard window != nil else { return }
            monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
                let handled = MainActor.assumeIsolated { () -> Bool in
                    guard let self, let window = self.window else { return false }
                    guard NSApp.modalWindow == nil, window.attachedSheet == nil else { return false }
                    let isHostWindow = event.window === window
                    let isChildPopover = event.window?.parent === window
                    guard isHostWindow || isChildPopover else { return false }
                    return self.handle?(event, isChildPopover) ?? false
                }
                return handled ? nil : event
            }
        }

        deinit { monitor.map(NSEvent.removeMonitor) }
    }

    func makeNSView(context: Context) -> Host {
        let host = Host()
        host.handle = handle
        return host
    }

    func updateNSView(_ host: Host, context: Context) {
        host.handle = handle
    }
}
#endif
