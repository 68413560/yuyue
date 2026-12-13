@preconcurrency import AVFoundation
import Speech
import SwiftUI
import YuyueCore

/// 离线语音听写按钮（Clean 纯净模式）：用于「写想法」与「书伴提问」输入框，
/// 录音结束后自动用本机 Cohere 2.0（Clean 去除“嗯、啊”与重复）或系统听写转为书面文字插入。
struct OfflineVoiceMicButton: View {
    var dataDir: URL? = nil
    var language: String = "auto"
    var compact: Bool = false
    var onInsert: (String) -> Void

    @State private var recorder = SampleRecorder()
    @State private var processing = false
    @State private var hint: String?
    @State private var hintTask: Task<Void, Never>?

    private func showHint(_ message: String) {
        hint = message
        hintTask?.cancel()
        hintTask = Task { @MainActor in
            try? await Task.sleep(for: .seconds(2.8))
            guard !Task.isCancelled else { return }
            if hint == message { hint = nil }
        }
    }

    var body: some View {
        Button {
            toggle()
        } label: {
            Group {
                if processing || recorder.starting {
                    ProgressView().controlSize(.mini)
                } else {
                    Image(systemName: recorder.recording ? "stop.fill" : "mic.fill")
                        .font(.system(size: compact ? 11.5 : 12.5, weight: .semibold))
                        .foregroundStyle(recorder.recording ? Color.white : YYColor.t2)
                }
            }
            .frame(width: compact ? 28 : 30, height: compact ? 28 : 30)
            .background(
                recorder.recording ? YYColor.danger : (compact ? Color.clear : YYColor.inset),
                in: RoundedRectangle(cornerRadius: compact ? 9 : 15, style: .continuous)
            )
            .overlay {
                if recorder.recording {
                    RoundedRectangle(cornerRadius: compact ? 9 : 15, style: .continuous)
                        .strokeBorder(YYColor.danger.opacity(0.4), lineWidth: 2)
                }
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(YYPressStyle(scale: 0.92))
        .disabled(processing || recorder.starting)
        .help(hint ?? (recorder.recording ? String(localized: "点击停止并转为文字") : String(localized: "离线语音输入（自动去除口头禅）")))
        .accessibilityLabel(recorder.recording ? String(localized: "停止语音输入") : String(localized: "语音输入"))
        #if os(iOS)
        .popover(
            isPresented: Binding(
                get: { hint != nil },
                set: { if !$0 { hint = nil } }
            ),
            arrowEdge: .bottom
        ) {
            if let hint {
                Text(hint)
                    .font(YYUI.font(11.5))
                    .foregroundStyle(YYColor.t1)
                    .padding(.horizontal, 12)
                    .padding(.vertical, 8)
                    .fixedSize(horizontal: false, vertical: true)
                    .presentationCompactAdaptation(.popover)
            }
        }
        #endif
        .onDisappear {
            hintTask?.cancel()
            hintTask = nil
            if recorder.recording || recorder.starting {
                let rec = recorder
                Task { await rec.discardAsync() }
            }
        }
    }

    private func toggle() {
        guard !processing, !recorder.starting else { return }
        if recorder.recording {
            finish()
            return
        }
        hint = nil
        hintTask?.cancel()
        Task {
            guard await SampleRecorder.allowed() else {
                #if os(macOS)
                showHint(String(localized: "请在「系统设置」中允许语阅使用麦克风"))
                #else
                showHint(String(localized: "请在「设置」中允许语阅使用麦克风"))
                #endif
                return
            }
            recorder.onSilenceStop = { finish() }
            if !(await recorder.startAsync()) {
                showHint(String(localized: "麦克风启动失败"))
            }
        }
    }

    private func finish() {
        guard recorder.recording else { return }
        processing = true
        let recordedSeconds = recorder.seconds
        let lang = CohereListener.normalizeRequestLanguage(language)
        let dir = dataDir ?? LiveVoiceModel.context?.dataDir
        Task {
            guard let wav = await recorder.stopAsync() else {
                processing = false
                return
            }
            defer {
                try? FileManager.default.removeItem(at: wav)
                processing = false
            }
            var recognized = ""
            var attemptedCohere = false
            if let dir,
               CohereListener.shouldUse(dataDir: dir, lang: lang),
               let decoded = await Task.detached(priority: .userInitiated, operation: { ClonedVoices.decodeAudioFile(wav) }).value {
                attemptedCohere = true
                if let res = try? await CohereListener.transcribeBuffer(
                    dir,
                    samples: decoded.samples,
                    sampleRate: decoded.rate,
                    lang: lang,
                    styleOverride: .clean,
                    wordTimestamps: false,
                    vadSplit: true
                ) {
                    let unspaced = (res.detectedLanguage == "zh" || res.detectedLanguage == "ja" || lang == "zh" || lang == "ja")
                    recognized = res.words.map(\.text).joined(separator: unspaced ? "" : " ")
                }
            }
            if recognized.isEmpty {
                let dur = max(1.0, recordedSeconds)
                let res = await Transcriber.words(
                    url: wav,
                    spans: [TimeSpan(t0: 0, t1: dur + 0.5)],
                    lang: lang == "auto" ? "zh" : lang,
                    offset: 0,
                    punctuated: true,
                    allowPrompt: true,
                    dataDir: dir,
                    vadSplit: true,
                    allowCohere: !attemptedCohere
                )
                if case let .transcribe(words) = res {
                    let unspaced = (lang == "zh" || lang == "ja" || lang == "yue" || lang == "auto")
                    recognized = words.map(\.text).joined(separator: unspaced ? "" : " ")
                }
            }
            let clean = recognized.trimmingCharacters(in: .whitespacesAndNewlines)
            if !clean.isEmpty {
                onInsert(clean)
            } else {
                showHint(String(localized: "未识别到清晰人声，请重试"))
            }
        }
    }
}

// MARK: - Unified Shadowing Practice Sheet (专注练习页)

/// Central entry-point switch for the oral shadowing UI (temporarily hidden until redesigned).
enum ShadowingFeature {
    static let enabled = false
}

enum ShadowingPracticeMode: Equatable {
    case word
    case phrase
    case para
    case stream
}

struct ShadowingPracticeItem: Identifiable, Equatable {
    let id: String
    let text: String
    let durationSec: Double?
    let subtitle: String?

    init(id: String, text: String, durationSec: Double? = nil, subtitle: String? = nil) {
        self.id = id
        self.text = text
        self.durationSec = durationSec
        self.subtitle = subtitle
    }
}

struct ShadowingWordInfo: Equatable {
    let phonetic: String?
    let meaning: String?
}

struct ShadowingPracticeRequest: Identifiable {
    let id = UUID()
    let mode: ShadowingPracticeMode
    let items: [ShadowingPracticeItem]
    let initialIndex: Int
    let fullText: String
    let contextSentence: String?
    let initialWordInfo: ShadowingWordInfo?
    let language: String
    let dataDir: URL?
    let onPlayOriginal: @MainActor (_ item: ShadowingPracticeItem, _ rate: Float, _ isWordDrill: Bool, _ onFinish: @escaping @MainActor () -> Void) -> Void
    let onStopOriginal: @MainActor () -> Void
    let onLookupWord: (@MainActor (_ word: String) -> ShadowingWordInfo?)?
    let isWordSaved: (@MainActor (_ word: String) -> Bool)?
    let onToggleVocab: (@MainActor (_ word: String, _ info: ShadowingWordInfo?, _ context: String?, _ save: Bool) -> Bool)?

    @MainActor
    static func forBookStream(model: ReaderModel, speaker: ShadowingSpeaker = .shared) -> ShadowingPracticeRequest? {
        let section = model.player?.spot?.section ?? model.section ?? 0
        let raw = (try? model.core.spokenSentences(bookId: model.bookID, section: section)) ?? []
        var items: [ShadowingPracticeItem] = []
        var mappedIndex = 0
        let targetRaw = Int(model.player?.spot?.sentence ?? 0)
        for (idx, line) in raw.enumerated() {
            let trimmed = line.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty, trimmed.unicodeScalars.contains(where: { CharacterSet.alphanumerics.contains($0) }) else { continue }
            if idx <= targetRaw { mappedIndex = items.count }
            items.append(ShadowingPracticeItem(id: "sec-\(section)-\(idx)", text: trimmed))
        }
        guard !items.isEmpty else { return nil }
        model.player?.pause()
        let lang = model.player?.language ?? model.detail?.summary.language ?? "auto"
        return makeBookRequest(
            model: model,
            mode: .stream,
            items: items,
            initialIndex: min(mappedIndex, items.count - 1),
            fullText: items[min(mappedIndex, items.count - 1)].text,
            contextSentence: nil,
            initialWordInfo: nil,
            language: lang,
            section: section,
            speaker: speaker
        )
    }

    @MainActor
    static func forBookSelection(
        model: ReaderModel,
        rawText: String,
        contextSentence: String? = nil,
        initialWordInfo: ShadowingWordInfo? = nil,
        forceWord: Bool = false,
        section: UInt32? = nil,
        speaker: ShadowingSpeaker = .shared
    ) -> ShadowingPracticeRequest? {
        let classified = ShadowingTextSplitter.classify(rawText, forceWord: forceWord)
        guard !classified.items.isEmpty else { return nil }
        model.player?.pause()
        let sec = section ?? model.player?.spot?.section ?? model.section ?? 0
        let lang = model.player?.language ?? model.detail?.summary.language ?? "auto"
        let trimmedCtx = contextSentence?.trimmingCharacters(in: .whitespacesAndNewlines)
        let usableCtx: String? = (trimmedCtx != nil && trimmedCtx != classified.fullText && !(trimmedCtx?.isEmpty ?? true)) ? trimmedCtx : nil
        return makeBookRequest(
            model: model,
            mode: classified.mode,
            items: classified.items,
            initialIndex: 0,
            fullText: classified.fullText,
            contextSentence: usableCtx,
            initialWordInfo: initialWordInfo,
            language: lang,
            section: sec,
            speaker: speaker
        )
    }

    @MainActor
    private static func makeBookRequest(
        model: ReaderModel,
        mode: ShadowingPracticeMode,
        items: [ShadowingPracticeItem],
        initialIndex: Int,
        fullText: String,
        contextSentence: String?,
        initialWordInfo: ShadowingWordInfo?,
        language: String,
        section: UInt32,
        speaker: ShadowingSpeaker
    ) -> ShadowingPracticeRequest {
        ShadowingPracticeRequest(
            mode: mode,
            items: items,
            initialIndex: initialIndex,
            fullText: fullText,
            contextSentence: contextSentence,
            initialWordInfo: initialWordInfo,
            language: language,
            dataDir: model.library?.dataDir ?? LiveVoiceModel.context?.dataDir,
            onPlayOriginal: { item, rate, _, onFinish in
                model.player?.pause()
                let resolvedLang = ShadowingTextSplitter.effectiveLanguage(language: language, text: item.text)
                let voice = model.player?.currentVoice(for: resolvedLang)
                speaker.speak(text: item.text, language: resolvedLang, voice: voice, rate: rate, onFinish: onFinish)
            },
            onStopOriginal: {
                speaker.stopSpeech()
            },
            onLookupWord: { word in
                let clean = ShadowingTextSplitter.cleanLookupToken(word)
                guard !clean.isEmpty else { return nil }
                if let entry = (try? model.core.lookUp(word: clean)) ?? nil {
                    let sys = SystemDictionary.define(clean)
                    return ShadowingWordInfo(phonetic: sys?.phonetic, meaning: entry.summary)
                }
                if let sys = SystemDictionary.define(clean) {
                    let pos = sys.partOfSpeech.map { "\($0) " } ?? ""
                    return ShadowingWordInfo(phonetic: sys.phonetic, meaning: pos + sys.meaning)
                }
                return nil
            },
            isWordSaved: { word in
                let clean = ShadowingTextSplitter.cleanLookupToken(word).lowercased()
                guard !clean.isEmpty else { return false }
                let words = (try? model.core.words()) ?? []
                return words.contains { $0.word.lowercased() == clean }
            },
            onToggleVocab: { word, info, context, save in
                let clean = ShadowingTextSplitter.cleanLookupToken(word)
                guard !clean.isEmpty else { return false }
                do {
                    if save {
                        _ = try model.core.addWord(
                            word: clean,
                            phonetic: info?.phonetic,
                            meaning: info?.meaning,
                            book: model.bookID,
                            section: section,
                            sentence: UInt32(model.player?.spot?.sentence ?? 0),
                            context: context ?? ""
                        )
                    } else {
                        try model.core.deleteWord(word: clean)
                    }
                    NotificationCenter.default.post(name: .vocabChanged, object: nil)
                    return save
                } catch {
                    return !save
                }
            }
        )
    }
}

enum ShadowingTextSplitter {
    static func containsHan(_ text: String) -> Bool {
        text.unicodeScalars.contains { scalar in
            (0x4E00...0x9FFF).contains(scalar.value)
                || (0x3400...0x4DBF).contains(scalar.value)
                || (0xF900...0xFAFF).contains(scalar.value)
                || (0x20000...0x2CEAF).contains(scalar.value)
        }
    }

    static func containsKana(_ text: String) -> Bool {
        text.unicodeScalars.contains { scalar in
            (0x3040...0x30FF).contains(scalar.value)
        }
    }

    static func containsHangul(_ text: String) -> Bool {
        text.unicodeScalars.contains { scalar in
            (0xAC00...0xD7AF).contains(scalar.value)
                || (0x1100...0x11FF).contains(scalar.value)
                || (0x3130...0x318F).contains(scalar.value)
        }
    }

    /// Unspaced CJK scripts (Chinese Hanzi & Japanese Kana). Korean Hangul is space-delimited and excluded.
    static func containsCJK(_ text: String) -> Bool {
        !containsHangul(text) && (containsHan(text) || containsKana(text))
    }

    static func isUnspacedLanguage(_ lang: String, text: String) -> Bool {
        let primary = lang.lowercased().split(whereSeparator: { $0 == "-" || $0 == "_" }).first.map(String.init) ?? ""
        if primary == "zh" || primary == "ja" || primary == "yue" { return true }
        if primary == "ko" { return false }
        return (primary.isEmpty || primary == "auto") ? containsCJK(text) : false
    }

    static func effectiveLanguage(language: String, text: String) -> String {
        let norm = CohereListener.normalizeRequestLanguage(language)
        if norm != "auto" { return norm }
        if containsHangul(text) { return "ko" }
        if containsKana(text) { return "ja" }
        if containsHan(text) { return "zh" }
        return "en"
    }

    static func cleanLookupToken(_ raw: String) -> String {
        raw.trimmingCharacters(in: .whitespacesAndNewlines.union(.punctuationCharacters).union(.symbols))
    }

    static func isSingleWord(_ text: String) -> Bool {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return false }
        let terminalSet = CharacterSet(charactersIn: "。！？.!?;；，,：:\n\r")
        if trimmed.unicodeScalars.dropLast().contains(where: { terminalSet.contains($0) }) {
            return false
        }
        let core = cleanLookupToken(trimmed)
        guard !core.isEmpty else { return false }
        if containsCJK(core) {
            return core.count <= 4 && !core.contains(where: { $0.isWhitespace })
        }
        let parts = core.split(whereSeparator: { $0.isWhitespace })
        return parts.count == 1 && core.count <= 32
    }

    static func splitSentences(_ raw: String) -> [String] {
        let normalized = raw
            .replacingOccurrences(of: "\r\n", with: "\n")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        guard !normalized.isEmpty else { return [] }
        let terminators: Set<Character> = ["。", "！", "？", "!", "?", ";", "；"]
        let closers: Set<Character> = ["”", "’", "\"", "'", "」", "』", ")", "）", "】", "]"]
        var results: [String] = []
        var buffer = ""
        let chars = Array(normalized)
        var i = 0
        func flush() {
            let clean = buffer.trimmingCharacters(in: .whitespacesAndNewlines)
            if !clean.isEmpty { results.append(clean) }
            buffer = ""
        }
        while i < chars.count {
            let ch = chars[i]
            if ch == "\n" {
                flush()
                i += 1
                continue
            }
            buffer.append(ch)
            let isPeriodEnd = ch == "." && (i + 1 == chars.count || chars[i + 1].isWhitespace || closers.contains(chars[i + 1]))
            if terminators.contains(ch) || isPeriodEnd {
                while i + 1 < chars.count && closers.contains(chars[i + 1]) {
                    i += 1
                    buffer.append(chars[i])
                }
                flush()
            }
            i += 1
        }
        flush()
        return results
    }

    static func classify(_ raw: String, forceWord: Bool = false) -> (mode: ShadowingPracticeMode, items: [ShadowingPracticeItem], fullText: String) {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return (.phrase, [], "") }
        if forceWord || isSingleWord(trimmed) {
            let clean = forceWord ? (cleanLookupToken(trimmed).isEmpty ? trimmed : cleanLookupToken(trimmed)) : trimmed
            return (.word, [ShadowingPracticeItem(id: "word-0", text: clean)], clean)
        }
        let segments = splitSentences(trimmed)
        if segments.count >= 2 {
            let items = segments.enumerated().map { ShadowingPracticeItem(id: "seg-\($0.offset)", text: $0.element) }
            return (.para, items, trimmed)
        }
        let single = segments.first ?? trimmed
        return (.phrase, [ShadowingPracticeItem(id: "phrase-0", text: single)], single)
    }

    static func displayWords(_ text: String) -> [String] {
        text.split(whereSeparator: { $0.isWhitespace }).map(String.init)
    }
}

/// Self-contained pitch-preserving short-text speaker (rendered Voice or AVSpeechSynthesizer fallback)
/// and local WAV clip replayer used by `ShadowingPracticeSheet`.
@MainActor
final class ShadowingSpeaker: NSObject, AVAudioPlayerDelegate, AVSpeechSynthesizerDelegate {
    static let shared = ShadowingSpeaker()

    private let engine = AVAudioEngine()
    private let playerNode = AVAudioPlayerNode()
    private let timePitch = AVAudioUnitTimePitch()
    private var engineWired = false
    private let synthesizer = AVSpeechSynthesizer()
    private var renderTask: Task<Void, Never>?
    private var speechGen = 0
    private var speechFinish: (@MainActor () -> Void)?
    private var activeUtterance: (id: ObjectIdentifier, gen: Int)?

    private var clipPlayer: AVAudioPlayer?
    private var clipFinish: (@MainActor () -> Void)?

    override init() {
        super.init()
        synthesizer.delegate = self
    }

    func speak(text: String, language: String, voice: (any Voice)?, rate: Float, onFinish: @escaping @MainActor () -> Void) {
        stopSpeech()
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else {
            onFinish()
            return
        }
        let clampedRate = max(0.5, min(1.5, rate))
        speechGen += 1
        let gen = speechGen
        speechFinish = onFinish
        Voices.stopPreview()
        Voices.claimPreviewAudio()

        if let sysVoice = voice as? SystemVoice {
            speakSystem(trimmed, language: language, preferredVoiceID: sysVoice.id, rate: clampedRate, gen: gen)
        } else if let voice {
            renderTask = Task {
                do {
                    guard let speech = try await voice.render(trimmed, language: language), !Task.isCancelled, self.speechGen == gen else {
                        if self.speechGen == gen { self.completeSpeech(gen: gen) }
                        return
                    }
                    self.playBuffer(speech.buffer, rate: clampedRate, gen: gen)
                } catch {
                    guard !Task.isCancelled, self.speechGen == gen else { return }
                    self.speakSystem(trimmed, language: language, preferredVoiceID: nil, rate: clampedRate, gen: gen)
                }
            }
        } else {
            speakSystem(trimmed, language: language, preferredVoiceID: nil, rate: clampedRate, gen: gen)
        }
    }

    private func playBuffer(_ buffer: AVAudioPCMBuffer, rate: Float, gen: Int) {
        #if os(iOS)
        let session = AVAudioSession.sharedInstance()
        try? session.setCategory(.playback, mode: .spokenAudio, options: [.duckOthers])
        try? session.setActive(true)
        #endif
        if !engineWired {
            engine.attach(playerNode)
            engine.attach(timePitch)
            engine.connect(playerNode, to: timePitch, format: Speech.format)
            engine.connect(timePitch, to: engine.mainMixerNode, format: Speech.format)
            engineWired = true
        }
        playerNode.stop()
        timePitch.rate = rate
        timePitch.pitch = 0
        if !engine.isRunning {
            do {
                try engine.start()
            } catch {
                completeSpeech(gen: gen)
                return
            }
        }
        playerNode.scheduleBuffer(buffer, completionCallbackType: .dataPlayedBack) { [weak self] _ in
            Task { @MainActor [weak self] in
                self?.completeSpeech(gen: gen)
            }
        }
        playerNode.play()
    }

    private func speakSystem(_ text: String, language: String, preferredVoiceID: String?, rate: Float, gen: Int) {
        #if os(iOS)
        let session = AVAudioSession.sharedInstance()
        try? session.setCategory(.playback, mode: .spokenAudio, options: [.duckOthers])
        try? session.setActive(true)
        #endif
        let utterance = AVSpeechUtterance(string: text)
        let bcp47: String = switch language.lowercased() {
        case "zh": "zh-CN"
        case "yue": "zh-HK"
        case "en": "en-US"
        case "ja": "ja-JP"
        case "ko": "ko-KR"
        default: language
        }
        utterance.voice = preferredVoiceID.flatMap(AVSpeechSynthesisVoice.init(identifier:))
            ?? ForeignPrefs.voice(for: bcp47)
            ?? AVSpeechSynthesisVoice(language: bcp47)
        let target = AVSpeechUtteranceDefaultSpeechRate * rate
        utterance.rate = max(AVSpeechUtteranceMinimumSpeechRate, min(AVSpeechUtteranceMaximumSpeechRate, target))
        activeUtterance = (ObjectIdentifier(utterance), gen)
        synthesizer.speak(utterance)
    }

    func stopSpeech() {
        speechGen += 1
        renderTask?.cancel()
        renderTask = nil
        speechFinish = nil
        activeUtterance = nil
        if engineWired {
            playerNode.stop()
            if engine.isRunning { engine.stop() }
        }
        if synthesizer.isSpeaking { synthesizer.stopSpeaking(at: .immediate) }
    }

    func playClip(url: URL, onFinish: @escaping @MainActor () -> Void) -> Bool {
        stopClip()
        #if os(iOS)
        let session = AVAudioSession.sharedInstance()
        try? session.setCategory(.playback, mode: .default)
        try? session.setActive(true)
        #endif
        guard let player = try? AVAudioPlayer(contentsOf: url) else { return false }
        clipPlayer = player
        clipFinish = onFinish
        player.delegate = self
        player.prepareToPlay()
        if !player.play() {
            clipPlayer = nil
            clipFinish = nil
            return false
        }
        return true
    }

    func stopClip() {
        clipFinish = nil
        clipPlayer?.stop()
        clipPlayer?.delegate = nil
        clipPlayer = nil
    }

    private func completeSpeech(gen: Int) {
        guard speechGen == gen else { return }
        if engineWired && engine.isRunning && !playerNode.isPlaying {
            engine.stop()
        }
        let cb = speechFinish
        speechFinish = nil
        cb?()
    }

    nonisolated func speechSynthesizer(_ synthesizer: AVSpeechSynthesizer, didFinish utterance: AVSpeechUtterance) {
        let uid = ObjectIdentifier(utterance)
        Task { @MainActor [weak self] in
            guard let self, let active = self.activeUtterance, active.id == uid else { return }
            self.activeUtterance = nil
            self.completeSpeech(gen: active.gen)
        }
    }

    nonisolated func speechSynthesizer(_ synthesizer: AVSpeechSynthesizer, didCancel utterance: AVSpeechUtterance) {
        let uid = ObjectIdentifier(utterance)
        Task { @MainActor [weak self] in
            guard let self, self.activeUtterance?.id == uid else { return }
            self.activeUtterance = nil
        }
    }

    nonisolated func audioPlayerDidFinishPlaying(_ player: AVAudioPlayer, successfully flag: Bool) {
        Task { @MainActor [weak self] in
            guard let self, self.clipPlayer === player else { return }
            let cb = self.clipFinish
            self.clipPlayer = nil
            self.clipFinish = nil
            cb?()
        }
    }
}

private struct ShadowingPalette {
    let dark: Bool
    var surface: Color { dark ? Color(yy: YYRGBA(28, 29, 33)) : Color(yy: YYRGBA(255, 255, 255)) }
    var inset: Color { dark ? Color(yy: YYRGBA(38, 40, 47)) : Color(yy: YYRGBA(241, 241, 243)) }
    var chipBg: Color { dark ? Color(yy: YYRGBA(35, 37, 43)) : Color(yy: YYRGBA(245, 245, 247)) }
    var hairline: Color { dark ? Color(yy: YYRGBA(255, 255, 255, 0.10)) : Color(yy: YYRGBA(18, 20, 24, 0.085)) }
    var ink: Color { dark ? Color(yy: YYRGBA(242, 243, 245)) : Color(yy: YYRGBA(24, 25, 29)) }
    var secondary: Color { dark ? Color(yy: YYRGBA(169, 172, 184)) : Color(yy: YYRGBA(91, 94, 104)) }
    var muted: Color { dark ? Color(yy: YYRGBA(120, 123, 135)) : Color(yy: YYRGBA(138, 141, 152)) }
    var ok: Color { dark ? Color(yy: YYRGBA(78, 194, 141)) : Color(yy: YYRGBA(31, 122, 82)) }
    var okSoft: Color { dark ? Color(yy: YYRGBA(78, 194, 141, 0.14)) : Color(yy: YYRGBA(31, 122, 82, 0.09)) }
    var warn: Color { dark ? Color(yy: YYRGBA(223, 173, 91)) : Color(yy: YYRGBA(158, 107, 30)) }
    var coral: Color { dark ? Color(yy: YYRGBA(239, 123, 112)) : Color(yy: YYRGBA(194, 65, 54)) }
    var coralSoft: Color { dark ? Color(yy: YYRGBA(239, 123, 112, 0.12)) : Color(yy: YYRGBA(194, 65, 54, 0.065)) }
    var coralEdge: Color { dark ? Color(yy: YYRGBA(239, 123, 112, 0.26)) : Color(yy: YYRGBA(194, 65, 54, 0.18)) }
    var orbFill: Color { dark ? Color(yy: YYRGBA(42, 44, 51)) : Color(yy: YYRGBA(239, 239, 242)) }
    var orbHover: Color { dark ? Color(yy: YYRGBA(52, 55, 64)) : Color(yy: YYRGBA(229, 230, 235)) }
    var orbEdge: Color { dark ? Color(yy: YYRGBA(255, 255, 255, 0.12)) : Color(yy: YYRGBA(18, 20, 24, 0.095)) }
    var orbRec: Color { dark ? Color(yy: YYRGBA(214, 90, 77)) : Color(yy: YYRGBA(201, 75, 62)) }
    var scrim: Color { dark ? Color(yy: YYRGBA(0, 0, 0, 0.52)) : Color(yy: YYRGBA(18, 20, 24, 0.16)) }
}

private struct ShadowingErrorChipData: Identifiable {
    let id: String
    let expected: String
    let heard: String?
    let missed: Bool
}

private struct ShadowingFlowLayout: Layout {
    var horizontalSpacing: CGFloat = 6
    var verticalSpacing: CGFloat = 6
    var centered: Bool = false

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let maxWidth = proposal.width ?? .infinity
        var x: CGFloat = 0
        var y: CGFloat = 0
        var rowHeight: CGFloat = 0
        var usedWidth: CGFloat = 0
        for subview in subviews {
            let size = subview.sizeThatFits(ProposedViewSize(width: maxWidth.isFinite ? maxWidth : nil, height: nil))
            if x > 0 && x + size.width > maxWidth {
                x = 0
                y += rowHeight + verticalSpacing
                rowHeight = 0
            }
            usedWidth = max(usedWidth, x + size.width)
            rowHeight = max(rowHeight, size.height)
            x += size.width + horizontalSpacing
        }
        return CGSize(width: maxWidth.isFinite ? maxWidth : usedWidth, height: y + rowHeight)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        var rows: [[(LayoutSubview, CGSize)]] = []
        var current: [(LayoutSubview, CGSize)] = []
        var rowWidth: CGFloat = 0
        for subview in subviews {
            let size = subview.sizeThatFits(ProposedViewSize(width: bounds.width, height: nil))
            let added = current.isEmpty ? size.width : horizontalSpacing + size.width
            if !current.isEmpty && rowWidth + added > bounds.width + 0.5 {
                rows.append(current)
                current = [(subview, size)]
                rowWidth = size.width
            } else {
                current.append((subview, size))
                rowWidth += added
            }
        }
        if !current.isEmpty { rows.append(current) }

        var y = bounds.minY
        for row in rows {
            let totalW = row.reduce(CGFloat(0)) { $0 + $1.1.width } + horizontalSpacing * CGFloat(max(0, row.count - 1))
            let rowH = row.map(\.1.height).max() ?? 0
            var x = centered ? bounds.minX + max(0, (bounds.width - totalW) / 2) : bounds.minX
            for (subview, size) in row {
                subview.place(at: CGPoint(x: x, y: y + (rowH - size.height) / 2), proposal: ProposedViewSize(size))
                x += size.width + horizontalSpacing
            }
            y += rowH + verticalSpacing
        }
    }
}

private struct ShadowingDrillState {
    let word: String
    let info: ShadowingWordInfo?
    let saved: Bool
}

/// 跨场景统一专注跟读练习页：支持单词 / 片段 / 多句段落（逐句练 ↔ 整段连读）/ 连续跟读（书页与播客），
/// 采用中性素白 / 炭灰浮动层与瓷灰麦克风主钮，绝不修改底栏导航或使用暖纸重色块。
struct ShadowingPracticeSheet: View {
    let request: ShadowingPracticeRequest
    let onClose: () -> Void
    var onCompactChanged: ((Bool) -> Void)? = nil

    @Environment(\.colorScheme) private var scheme
    @State private var baseMode: ShadowingPracticeMode
    @State private var items: [ShadowingPracticeItem]
    @State private var fullText: String
    @State private var currentIndex: Int
    @State private var paraWhole = false
    @State private var drill: ShadowingDrillState?
    @State private var wordInfo: ShadowingWordInfo?
    @State private var wordSaved = false

    @State private var speed: Float = 1.0
    @State private var blindListen = false
    @State private var peekRevealed = false

    @State private var recorder = SampleRecorder()
    @State private var analyzing = false
    @State private var playingOriginal = false
    @State private var playingMine = false
    @State private var reports: [String: ShadowingReport] = [:]
    @State private var drillReport: ShadowingReport?
    @State private var lastRecordingURL: URL?
    @State private var drillRecordingURL: URL?
    @State private var errorHint: String?
    @State private var hoveringOrb = false
    @State private var hoveredWordKey: String?
    @State private var attemptToken = UUID()

    init(request: ShadowingPracticeRequest, onClose: @escaping () -> Void, onCompactChanged: ((Bool) -> Void)? = nil) {
        self.request = request
        self.onClose = onClose
        self.onCompactChanged = onCompactChanged
        _baseMode = State(initialValue: request.mode)
        _items = State(initialValue: request.items)
        _fullText = State(initialValue: request.fullText)
        _currentIndex = State(initialValue: max(0, min(request.initialIndex, max(0, request.items.count - 1))))
        _wordInfo = State(initialValue: request.initialWordInfo)
    }

    private var pal: ShadowingPalette { ShadowingPalette(dark: scheme == .dark) }
    private var isWordView: Bool { drill != nil || baseMode == .word }
    private var canStep: Bool {
        guard drill == nil else { return false }
        switch baseMode {
        case .stream: return items.count > 1
        case .para: return !paraWhole && items.count > 1
        case .word, .phrase: return false
        }
    }

    private var activeItem: ShadowingPracticeItem {
        if let drill {
            return ShadowingPracticeItem(id: "drill-\(drill.word)", text: drill.word)
        }
        if baseMode == .para && paraWhole {
            return ShadowingPracticeItem(id: "para-whole", text: fullText)
        }
        let safe = max(0, min(currentIndex, max(0, items.count - 1)))
        return items.isEmpty ? ShadowingPracticeItem(id: "empty", text: fullText) : items[safe]
    }

    private var activeReport: ShadowingReport? {
        drill != nil ? drillReport : reports[activeItem.id]
    }

    private var activeRecordingURL: URL? {
        drill != nil ? drillRecordingURL : lastRecordingURL
    }

    private var effectiveLanguage: String {
        ShadowingTextSplitter.effectiveLanguage(language: request.language, text: activeItem.text)
    }

    private var activeWordInfo: ShadowingWordInfo? {
        drill?.info ?? wordInfo
    }

    private var activeWordSaved: Bool {
        drill?.saved ?? wordSaved
    }

    var body: some View {
        VStack(spacing: 0) {
            headerBar
            if baseMode == .para && drill == nil && items.count > 1 {
                paragraphStrip
            }
            Rectangle().fill(pal.hairline).frame(height: 0.5)

            ScrollView(.vertical, showsIndicators: true) {
                VStack(alignment: isWordView ? .center : .leading, spacing: 16) {
                    if isWordView {
                        wordBody
                    } else {
                        passageBody
                    }
                }
                .frame(maxWidth: .infinity, alignment: isWordView ? .center : .leading)
                .padding(.horizontal, isWordView ? 24 : 22)
                .padding(.top, isWordView ? 26 : 22)
                .padding(.bottom, 18)
            }
            .frame(maxHeight: .infinity)

            statusStrip
            Rectangle().fill(pal.hairline).frame(height: 0.5)
            bottomThumbBar
        }
        .background(pal.surface)
        .onAppear {
            onCompactChanged?(isWordView)
            if baseMode == .word {
                let text = activeItem.text
                if wordInfo == nil { wordInfo = request.onLookupWord?(text) }
                wordSaved = request.isWordSaved?(text) ?? false
            }
        }
        .onChange(of: isWordView) { _, compact in
            onCompactChanged?(compact)
        }
        .onDisappear {
            cleanupAllMedia()
        }
    }

    // MARK: - Header

    private var headerBar: some View {
        HStack(spacing: 8) {
            if drill != nil {
                Button { exitDrill() } label: {
                    HStack(spacing: 3) {
                        Image(systemName: "chevron.left")
                            .font(.system(size: 10.5, weight: .semibold))
                        Text(String(localized: "返回句中"))
                            .font(.yy(size: 12, weight: .medium))
                    }
                    .foregroundStyle(pal.secondary)
                    .padding(.horizontal, 9)
                    .frame(height: 27)
                    .background(pal.inset, in: Capsule())
                }
                .buttonStyle(YYPressStyle(scale: 0.96))

                Text(String(localized: "单词精练"))
                    .font(.yy(size: 13.5, weight: .semibold))
                    .foregroundStyle(pal.ink)
                    .lineLimit(1)
            } else {
                Text(headerTitle)
                    .font(.yy(size: 13.5, weight: .semibold).monospacedDigit())
                    .foregroundStyle(pal.ink)
                    .lineLimit(1)

                if let tag = headerTag {
                    Text(tag)
                        .font(.yy(size: 10.5, weight: .medium).monospacedDigit())
                        .foregroundStyle(pal.secondary)
                        .padding(.horizontal, 7)
                        .padding(.vertical, 2.5)
                        .background(pal.inset, in: Capsule())
                }

                if let sub = activeItem.subtitle, !sub.isEmpty, baseMode == .stream {
                    Text(sub)
                        .font(.yy(size: 11).monospacedDigit())
                        .foregroundStyle(pal.muted)
                        .lineLimit(1)
                }
            }

            Spacer(minLength: 6)

            YYSpeedMenu(rate: Double(speed), presets: YYPlaybackRate.practice, choose: { speed = Float($0) }) {
                Text(YYPlaybackRate.label(Double(speed)))
                    .font(.yy(size: 11.5, weight: speed < 0.99 ? .semibold : .medium).monospacedDigit())
                    .foregroundStyle(speed < 0.99 ? pal.ink : pal.secondary)
                    .padding(.horizontal, 9)
                    .frame(height: 27)
                    .background(speed < 0.99 ? pal.inset : Color.clear, in: Capsule())
                    .overlay(Capsule().strokeBorder(pal.hairline, lineWidth: 0.75))
            }
            .help(String(localized: "原句跟读倍速"))

            if !isWordView {
                Button {
                    withAnimation(YYMotion.quick) {
                        blindListen.toggle()
                        peekRevealed = false
                    }
                } label: {
                    Text(blindListen ? String(localized: "显文") : String(localized: "盲听"))
                        .font(.yy(size: 11.5, weight: blindListen ? .semibold : .medium))
                        .foregroundStyle(blindListen ? pal.ink : pal.secondary)
                        .padding(.horizontal, 9)
                        .frame(height: 27)
                        .background(blindListen ? pal.inset : Color.clear, in: Capsule())
                        .overlay(Capsule().strokeBorder(pal.hairline, lineWidth: 0.75))
                }
                .buttonStyle(YYPressStyle(scale: 0.95))
            }

            Button {
                cleanupAllMedia()
                onClose()
            } label: {
                // Same size and glyph as every sheet's ×; the practice palette keeps its own ink.
                Image(systemName: "xmark")
                    .font(YYUI.font(10, .bold))
                    .foregroundStyle(pal.secondary)
                    .frame(width: YYUI.sheetCloseSize, height: YYUI.sheetCloseSize)
                    .background(pal.inset, in: Circle())
            }
            .buttonStyle(YYPressStyle(scale: 0.92))
            .accessibilityLabel(String(localized: "关闭跟读"))
        }
        .padding(.horizontal, 18)
        .padding(.vertical, 13)
    }

    private var headerTitle: String {
        switch baseMode {
        case .word: return String(localized: "单词跟读")
        case .phrase, .para: return String(localized: "选段跟读")
        case .stream: return String(localized: "跟读 · \(currentIndex + 1) / \(max(1, items.count))")
        }
    }

    private var headerTag: String? {
        switch baseMode {
        case .phrase: return String(localized: "片段")
        case .para: return String(localized: "\(items.count) 句")
        case .word, .stream: return nil
        }
    }

    // MARK: - Paragraph Sub-strip

    private var paragraphStrip: some View {
        VStack(spacing: 9) {
            HStack(spacing: 2) {
                segmentPill(
                    title: String(localized: "逐句练 (\(currentIndex + 1)/\(items.count))"),
                    selected: !paraWhole
                ) {
                    if paraWhole {
                        stopPlaybackAndDiscardRecording()
                        withAnimation(YYMotion.quick) { paraWhole = false }
                    }
                }
                segmentPill(
                    title: String(localized: "整段连读"),
                    selected: paraWhole
                ) {
                    if !paraWhole {
                        stopPlaybackAndDiscardRecording()
                        withAnimation(YYMotion.quick) { paraWhole = true }
                    }
                }
            }
            .padding(2.5)
            .background(pal.inset, in: Capsule())
            .frame(maxWidth: .infinity, alignment: .leading)

            if !paraWhole {
                HStack(spacing: 4) {
                    ForEach(Array(items.enumerated()), id: \.element.id) { idx, item in
                        let r = reports[item.id]
                        let color: Color = if idx == currentIndex {
                            pal.ink
                        } else if let r {
                            r.accuracyPct >= 80 ? pal.ok.opacity(0.75) : (r.accuracyPct >= 60 ? pal.warn.opacity(0.75) : pal.coral.opacity(0.72))
                        } else {
                            pal.hairline
                        }
                        Button {
                            guard idx != currentIndex else { return }
                            jumpToIndex(idx)
                        } label: {
                            Capsule()
                                .fill(color)
                                .frame(height: 3.5)
                                .frame(maxWidth: .infinity)
                                .padding(.vertical, 4)
                                .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                    }
                }
            }
        }
        .padding(.horizontal, 18)
        .padding(.bottom, 11)
    }

    private func segmentPill(title: String, selected: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.yy(size: 11.5, weight: selected ? .semibold : .medium).monospacedDigit())
                .foregroundStyle(selected ? pal.ink : pal.secondary)
                .padding(.horizontal, 11)
                .frame(height: 25)
                .background(selected ? pal.surface : Color.clear, in: Capsule())
                .shadow(color: selected ? Color.black.opacity(scheme == .dark ? 0.25 : 0.06) : .clear, radius: 2, y: 1)
        }
        .buttonStyle(.plain)
    }

    // MARK: - Word Body

    private var wordBody: some View {
        let word = activeItem.text
        let isCjk = ShadowingTextSplitter.containsCJK(word)
        let font: SwiftUI.Font = isCjk
            ? PodcastStyle.songti(40)
            : .custom("Georgia", size: word.count > 16 ? 28 : 36)

        return VStack(spacing: 12) {
            Spacer(minLength: 4)
            Button {
                playOriginal(at: speed)
            } label: {
                Text(word)
                    .font(font)
                    .foregroundStyle(wordHeadlineColor)
                    .multilineTextAlignment(.center)
                    .fixedSize(horizontal: false, vertical: true)
                    .padding(.horizontal, 10)
                    .padding(.vertical, 4)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .disabled(recorder.recording || recorder.starting)

            if let phonetic = activeWordInfo?.phonetic, !phonetic.isEmpty {
                Text(phonetic)
                    .font(.system(size: 13.5, design: .monospaced))
                    .foregroundStyle(pal.muted)
            }

            if let meaning = activeWordInfo?.meaning, !meaning.isEmpty {
                Text(meaning)
                    .font(.yy(size: 13))
                    .foregroundStyle(pal.secondary)
                    .multilineTextAlignment(.center)
                    .lineLimit(3)
                    .fixedSize(horizontal: false, vertical: true)
                    .frame(maxWidth: 320)
            }

            if let report = activeReport {
                wordVerdictPill(report)
                    .padding(.top, 4)
            }

            wordActionChips
                .padding(.top, 6)
            Spacer(minLength: 4)
        }
    }

    private var wordHeadlineColor: Color {
        guard let report = activeReport else { return pal.ink }
        let matched = report.accuracyPct >= 95 || (report.tokens.count == 1 && report.tokens[0].kind == .matched)
        return matched ? pal.ok : pal.ink
    }

    @ViewBuilder
    private func wordVerdictPill(_ report: ShadowingReport) -> some View {
        let matched = report.accuracyPct >= 95 || (report.tokens.count == 1 && report.tokens[0].kind == .matched)
        let heardText = report.tokens.compactMap { $0.heard?.trimmingCharacters(in: .whitespacesAndNewlines) }.first(where: { !$0.isEmpty })
        HStack(spacing: 6) {
            Circle()
                .fill(matched ? pal.ok : pal.coral)
                .frame(width: 6, height: 6)
            if matched {
                Text(String(localized: "读准了"))
                    .font(.yy(size: 12.5, weight: .semibold))
                    .foregroundStyle(pal.ok)
            } else if let heardText {
                Text(String(localized: "听起来像「\(heardText)」，再试一次"))
                    .font(.yy(size: 12.5, weight: .medium))
                    .foregroundStyle(pal.coral)
            } else {
                Text(String(localized: "未识别到清晰发音，再试一次"))
                    .font(.yy(size: 12.5, weight: .medium))
                    .foregroundStyle(pal.coral)
            }
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 6)
        .background(matched ? pal.okSoft : pal.coralSoft, in: Capsule())
        .overlay(Capsule().strokeBorder(matched ? pal.ok.opacity(0.22) : pal.coralEdge, lineWidth: 0.5))
    }

    private var wordActionChips: some View {
        let report = activeReport
        let missed = report.map { !($0.accuracyPct >= 95 || ($0.tokens.count == 1 && $0.tokens[0].kind == .matched)) } ?? false
        let showContext = drill == nil && request.contextSentence != nil
        let showVocab = request.onToggleVocab != nil && !ShadowingTextSplitter.cleanLookupToken(activeItem.text).isEmpty
        return ShadowingFlowLayout(horizontalSpacing: 8, verticalSpacing: 8, centered: true) {
            if activeRecordingURL != nil {
                neutralChip(
                    symbol: playingMine ? "stop.fill" : "play.fill",
                    title: playingMine ? String(localized: "停止回听") : String(localized: "回听我的")
                ) {
                    togglePlayMine()
                }
            }
            if missed {
                neutralChip(symbol: "tortoise", title: String(localized: "0.75× 慢读")) {
                    speed = 0.75
                    playOriginal(at: 0.75)
                }
            }
            if showVocab {
                neutralChip(
                    symbol: activeWordSaved ? "checkmark" : "plus",
                    title: activeWordSaved ? String(localized: "已收生词本") : String(localized: "生词本"),
                    highlighted: activeWordSaved
                ) {
                    toggleSaveCurrentWord()
                }
            }
            if showContext, let ctx = request.contextSentence {
                neutralChip(symbol: "text.quote", title: String(localized: "在原句中练"), trailingChevron: true) {
                    stopPlaybackAndDiscardRecording()
                    withAnimation(YYMotion.quick) {
                        baseMode = .phrase
                        items = [ShadowingPracticeItem(id: "ctx-0", text: ctx)]
                        fullText = ctx
                        currentIndex = 0
                        clearRecording(&lastRecordingURL)
                        errorHint = nil
                    }
                }
            }
        }
    }

    // MARK: - Passage Body (`phrase` / `para` / `stream`)

    @ViewBuilder
    private var passageBody: some View {
        let report = activeReport
        let text = activeItem.text
        let dense = (baseMode == .para && paraWhole) || text.count > 140
        let isUnspaced = ShadowingTextSplitter.isUnspacedLanguage(effectiveLanguage, text: text)

        if blindListen && !peekRevealed && report == nil {
            VStack(spacing: 12) {
                Image(systemName: "ear")
                    .font(.system(size: 22, weight: .light))
                    .foregroundStyle(pal.muted)
                Text(String(localized: "盲听中 · 先听原句再开口跟读"))
                    .font(.yy(size: 13))
                    .foregroundStyle(pal.secondary)
                neutralChip(symbol: "eye", title: String(localized: "查看原文")) {
                    withAnimation(YYMotion.quick) { peekRevealed = true }
                }
            }
            .frame(maxWidth: .infinity, minHeight: 148)
            .padding(20)
            .background(pal.chipBg, in: RoundedRectangle(cornerRadius: 14, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 14, style: .continuous).strokeBorder(pal.hairline, lineWidth: 0.5))
        } else if let report {
            if isUnspaced {
                Text(attributedUnspacedDiff(for: report))
                    .font(PodcastStyle.songti(dense ? 17.5 : 21))
                    .lineSpacing(dense ? 8 : 10)
                    .fixedSize(horizontal: false, vertical: true)
            } else {
                interactiveScoredWords(report: report, fontSize: dense ? 17 : 20.5)
            }
            scoredFeedbackSection(report)
        } else {
            if isUnspaced {
                Text(text)
                    .font(PodcastStyle.songti(dense ? 17.5 : 21))
                    .foregroundStyle(pal.ink)
                    .lineSpacing(dense ? 8 : 10)
                    .fixedSize(horizontal: false, vertical: true)
            } else {
                interactivePlainWords(text: text, fontSize: dense ? 17.5 : 21.5)
            }
        }
    }

    private func interactivePlainWords(text: String, fontSize: CGFloat) -> some View {
        let words = ShadowingTextSplitter.displayWords(text)
        return ShadowingFlowLayout(horizontalSpacing: 4.5, verticalSpacing: 6) {
            ForEach(Array(words.enumerated()), id: \.offset) { idx, word in
                let key = "plain-\(idx)"
                let hovered = hoveredWordKey == key
                let clean = ShadowingTextSplitter.cleanLookupToken(word)
                Button {
                    if !clean.isEmpty { enterDrill(word: clean) }
                } label: {
                    Text(word)
                        .font(.custom("Georgia", size: fontSize))
                        .foregroundStyle(pal.ink)
                        .padding(.horizontal, 2)
                        .padding(.vertical, 1)
                        .background(hovered ? pal.inset : Color.clear, in: RoundedRectangle(cornerRadius: 5, style: .continuous))
                }
                .buttonStyle(.plain)
                #if os(macOS)
                .onHover { over in hoveredWordKey = over ? key : (hoveredWordKey == key ? nil : hoveredWordKey) }
                #endif
            }
        }
    }

    private func interactiveScoredWords(report: ShadowingReport, fontSize: CGFloat) -> some View {
        ShadowingFlowLayout(horizontalSpacing: 5, verticalSpacing: 7) {
            ForEach(Array(report.tokens.enumerated()), id: \.offset) { idx, tok in
                let key = "diff-\(idx)"
                let hovered = hoveredWordKey == key
                let clean = ShadowingTextSplitter.cleanLookupToken(tok.expected)
                Button {
                    if !clean.isEmpty { enterDrill(word: clean) }
                } label: {
                    HStack(alignment: .firstTextBaseline, spacing: 2) {
                        switch tok.kind {
                        case .matched:
                            Text(tok.expected)
                                .font(.custom("Georgia", size: fontSize))
                                .foregroundStyle(pal.ok)
                        case .missed:
                            Text(tok.expected)
                                .font(.custom("Georgia", size: fontSize))
                                .foregroundStyle(pal.coral)
                                .strikethrough(true, color: pal.coral.opacity(0.85))
                        case .substituted:
                            Text(tok.expected)
                                .font(.custom("Georgia", size: fontSize))
                                .foregroundStyle(pal.coral)
                                .underline(true, pattern: .dot, color: pal.coral.opacity(0.9))
                            if let heard = tok.heard, !heard.isEmpty {
                                Text("(\(heard))")
                                    .font(.yy(size: max(11, fontSize * 0.6)))
                                    .foregroundStyle(pal.muted)
                            }
                        }
                    }
                    .padding(.horizontal, 2)
                    .padding(.vertical, 1)
                    .background(hovered ? pal.inset : Color.clear, in: RoundedRectangle(cornerRadius: 5, style: .continuous))
                }
                .buttonStyle(.plain)
                #if os(macOS)
                .onHover { over in hoveredWordKey = over ? key : (hoveredWordKey == key ? nil : hoveredWordKey) }
                #endif
            }
        }
    }

    private func attributedUnspacedDiff(for report: ShadowingReport) -> AttributedString {
        var out = AttributedString()
        for tok in report.tokens {
            var piece = AttributedString(tok.expected)
            switch tok.kind {
            case .matched:
                piece.foregroundColor = pal.ok
            case .missed:
                piece.foregroundColor = pal.coral
                piece.strikethroughStyle = .single
            case .substituted:
                piece.foregroundColor = pal.coral
                piece.underlineStyle = .single
                if let heard = tok.heard, !heard.isEmpty {
                    var note = AttributedString("(\(heard))")
                    note.foregroundColor = pal.muted
                    note.font = .yy(size: 12)
                    piece.append(note)
                }
            }
            out.append(piece)
        }
        return out
    }

    @ViewBuilder
    private func scoredFeedbackSection(_ report: ShadowingReport) -> some View {
        let pct = Int(report.accuracyPct)
        let scoreColor = pct >= 80 ? pal.ok : (pct >= 60 ? pal.warn : pal.coral)
        let issues = errorChips(for: report)

        VStack(alignment: .leading, spacing: 12) {
            Rectangle().fill(pal.hairline).frame(height: 0.5)

            HStack(spacing: 8) {
                HStack(spacing: 5) {
                    Circle().fill(scoreColor).frame(width: 6, height: 6)
                    Text("\(pct)%")
                        .font(.yy(size: 14, weight: .semibold).monospacedDigit())
                        .foregroundStyle(scoreColor)
                }
                if let pace = report.paceRatio {
                    Text(String(format: "· %.2f× 语速", pace))
                        .font(.yy(size: 12).monospacedDigit())
                        .foregroundStyle(pal.secondary)
                }
                if issues.isEmpty {
                    Text(String(localized: "· 全句准确"))
                        .font(.yy(size: 12))
                        .foregroundStyle(pal.muted)
                } else {
                    Text(String(localized: "· \(issues.count) 处待纠正"))
                        .font(.yy(size: 12).monospacedDigit())
                        .foregroundStyle(pal.muted)
                }
                if report.hesitationCount > 0 {
                    Text(String(localized: "· 卡顿 \(report.hesitationCount)"))
                        .font(.yy(size: 12).monospacedDigit())
                        .foregroundStyle(pal.muted)
                }
                Spacer(minLength: 6)
                if activeRecordingURL != nil {
                    neutralChip(
                        symbol: playingMine ? "stop.fill" : "play.fill",
                        title: playingMine ? String(localized: "停止") : String(localized: "回听我的"),
                        compact: true
                    ) {
                        togglePlayMine()
                    }
                }
            }

            if pct < 60 {
                HStack(spacing: 8) {
                    Text(baseMode == .para && paraWhole
                        ? String(localized: "整段偏差较多，可切「逐句练」或先慢听")
                        : String(localized: "偏差较多，先慢放听一遍会更轻松"))
                        .font(.yy(size: 12))
                        .foregroundStyle(pal.coral)
                        .fixedSize(horizontal: false, vertical: true)
                    Spacer(minLength: 6)
                    if baseMode == .para && paraWhole && items.count > 1 {
                        Button(String(localized: "切逐句练")) {
                            stopPlaybackAndDiscardRecording()
                            withAnimation(YYMotion.quick) { paraWhole = false }
                        }
                        .font(.yy(size: 11.5, weight: .semibold))
                        .foregroundStyle(pal.coral)
                        .padding(.horizontal, 9)
                        .padding(.vertical, 4.5)
                        .background(pal.surface, in: Capsule())
                        .overlay(Capsule().strokeBorder(pal.coralEdge, lineWidth: 0.75))
                        .buttonStyle(.plain)
                    }
                    Button(String(localized: "0.75× 慢听")) {
                        speed = 0.75
                        playOriginal(at: 0.75)
                    }
                    .font(.yy(size: 11.5, weight: .semibold))
                    .foregroundStyle(pal.coral)
                    .padding(.horizontal, 9)
                    .padding(.vertical, 4.5)
                    .background(pal.surface, in: Capsule())
                    .overlay(Capsule().strokeBorder(pal.coralEdge, lineWidth: 0.75))
                    .buttonStyle(.plain)
                }
                .padding(.horizontal, 12)
                .padding(.vertical, 9)
                .background(pal.coralSoft, in: RoundedRectangle(cornerRadius: 10, style: .continuous))
                .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous).strokeBorder(pal.coralEdge, lineWidth: 0.5))
            }

            if !issues.isEmpty {
                VStack(alignment: .leading, spacing: 7) {
                    HStack {
                        Text(String(localized: "待纠正词"))
                            .font(.yy(size: 11, weight: .medium))
                            .foregroundStyle(pal.muted)
                        Spacer()
                        Text(String(localized: "点一下可单独精练该词"))
                            .font(.yy(size: 11))
                            .foregroundStyle(pal.muted)
                    }
                    ShadowingFlowLayout(horizontalSpacing: 6, verticalSpacing: 6) {
                        ForEach(issues) { chip in
                            Button {
                                enterDrill(word: chip.expected)
                            } label: {
                                HStack(spacing: 5) {
                                    Circle().fill(pal.coral).frame(width: 4.5, height: 4.5)
                                    Text(chip.expected)
                                        .font(.yy(size: 12, weight: .medium))
                                        .foregroundStyle(pal.ink)
                                    Text(chip.missed ? String(localized: "漏读") : "→ \(chip.heard ?? "")")
                                        .font(.yy(size: 11))
                                        .foregroundStyle(pal.muted)
                                }
                                .padding(.horizontal, 10)
                                .padding(.vertical, 5.5)
                                .background(pal.chipBg, in: Capsule())
                                .overlay(Capsule().strokeBorder(pal.hairline, lineWidth: 0.6))
                            }
                            .buttonStyle(YYPressStyle(scale: 0.96))
                        }
                    }
                }
            }

            if !report.extraWords.isEmpty {
                Text(String(localized: "多出/语气词：\(report.extraWords.joined(separator: "、"))"))
                    .font(.yy(size: 11.5))
                    .foregroundStyle(pal.muted)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private func errorChips(for report: ShadowingReport) -> [ShadowingErrorChipData] {
        var seen = Set<String>()
        var out: [ShadowingErrorChipData] = []
        for tok in report.tokens where tok.kind != .matched {
            let clean = ShadowingTextSplitter.cleanLookupToken(tok.expected)
            let label = clean.isEmpty ? tok.expected : clean
            let key = "\(label.lowercased())|\(tok.kind == .missed ? "m" : (tok.heard ?? ""))"
            guard seen.insert(key).inserted else { continue }
            out.append(ShadowingErrorChipData(
                id: key,
                expected: label,
                heard: tok.heard?.trimmingCharacters(in: .whitespacesAndNewlines),
                missed: tok.kind == .missed || (tok.heard?.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ?? true)
            ))
        }
        return out
    }

    // MARK: - Status Strip & Bottom Thumb Bar

    @ViewBuilder
    private var statusStrip: some View {
        HStack(spacing: 7) {
            if recorder.starting {
                ProgressView().controlSize(.mini)
                Text(String(localized: "正在准备麦克风…"))
                    .font(.yy(size: 11.5))
                    .foregroundStyle(pal.muted)
            } else if analyzing {
                ProgressView().controlSize(.mini)
                Text(String(localized: "正在比对逐词发音与语速…"))
                    .font(.yy(size: 11.5))
                    .foregroundStyle(pal.muted)
            } else if recorder.recording {
                ShadowingLevelBars(level: CGFloat(recorder.levels.last ?? 0.16), tint: pal.orbRec)
                Text(String(localized: "正在收音 · \(PodcastFormat.clock(recorder.seconds))"))
                    .font(.yy(size: 11.5, weight: .medium).monospacedDigit())
                    .foregroundStyle(pal.secondary)
            } else if let errorHint {
                Circle().fill(pal.coral).frame(width: 5.5, height: 5.5)
                Text(errorHint)
                    .font(.yy(size: 11.5))
                    .foregroundStyle(pal.secondary)
                    .lineLimit(2)
            } else if activeReport == nil {
                Text(isWordView
                    ? String(localized: "点单词或左侧按钮听读音，再点麦克风跟读")
                    : String(localized: "点下方麦克风开口，或先听一遍原句"))
                    .font(.yy(size: 11.5))
                    .foregroundStyle(pal.muted)
            }
        }
        .frame(maxWidth: .infinity)
        .frame(minHeight: 28)
        .padding(.horizontal, 18)
        .padding(.bottom, 6)
    }

    private var bottomThumbBar: some View {
        HStack(spacing: 14) {
            stepArrowButton(symbol: "chevron.left", enabled: canStep && currentIndex > 0, label: String(localized: "上一句")) {
                jumpToIndex(currentIndex - 1)
            }

            Spacer(minLength: 4)

            Button {
                if playingOriginal { stopOriginal() } else { playOriginal(at: speed) }
            } label: {
                HStack(spacing: 6) {
                    Image(systemName: playingOriginal ? "stop.fill" : "speaker.wave.2")
                        .font(.system(size: playingOriginal ? 10.5 : 12.5, weight: .medium))
                    Text(playingOriginal
                        ? String(localized: "停止播放")
                        : (isWordView ? String(localized: "听发音") : String(localized: "听原句")))
                        .font(.yy(size: 13, weight: .medium))
                }
                .foregroundStyle(pal.ink)
                .padding(.horizontal, 16)
                .frame(height: 40)
                .background(pal.surface, in: Capsule())
                .overlay(Capsule().strokeBorder(pal.hairline, lineWidth: 0.9))
                .contentShape(Capsule())
            }
            .buttonStyle(YYPressStyle(scale: 0.96))
            .disabled(recorder.recording || recorder.starting)

            Button { toggleRecord() } label: {
                ZStack {
                    if recorder.recording {
                        Circle()
                            .stroke(pal.orbRec.opacity(0.22), lineWidth: 5)
                            .frame(width: 60, height: 60)
                    }
                    Circle()
                        .fill(recorder.recording ? pal.orbRec : (hoveringOrb ? pal.orbHover : pal.orbFill))
                        .frame(width: 52, height: 52)
                        .overlay {
                            if !recorder.recording {
                                Circle().strokeBorder(pal.orbEdge, lineWidth: 0.85)
                            }
                        }
                    if recorder.starting || analyzing {
                        ProgressView().controlSize(.small)
                    } else if recorder.recording {
                        RoundedRectangle(cornerRadius: 4, style: .continuous)
                            .fill(Color.white)
                            .frame(width: 16, height: 16)
                    } else {
                        Image(systemName: "mic.fill")
                            .font(.system(size: 18, weight: .medium))
                            .foregroundStyle(pal.ink)
                    }
                }
                .frame(width: 60, height: 60)
                .contentShape(Circle())
            }
            .buttonStyle(YYPressStyle(scale: 0.93))
            #if os(macOS)
            .onHover { hoveringOrb = $0 }
            #endif
            .disabled(recorder.starting || analyzing)
            .accessibilityLabel(recorder.recording ? String(localized: "停止跟读") : String(localized: "开始跟读"))

            Spacer(minLength: 4)

            stepArrowButton(symbol: "chevron.right", enabled: canStep && currentIndex + 1 < items.count, label: String(localized: "下一句")) {
                jumpToIndex(currentIndex + 1)
            }
        }
        .padding(.horizontal, 18)
        .padding(.vertical, 12)
        .background(pal.surface)
    }

    private func stepArrowButton(symbol: String, enabled: Bool, label: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 12.5, weight: .semibold))
                .foregroundStyle(enabled ? pal.ink : pal.muted.opacity(0.45))
                .frame(width: 36, height: 36)
                .background(pal.surface, in: Circle())
                .overlay(Circle().strokeBorder(pal.hairline, lineWidth: 0.8))
                .contentShape(Circle())
        }
        .buttonStyle(YYPressStyle(scale: 0.93))
        .disabled(!enabled)
        .opacity(canStep ? 1 : 0)
        .allowsHitTesting(canStep)
        .accessibilityHidden(!canStep)
        .accessibilityLabel(label)
    }

    private func neutralChip(
        symbol: String,
        title: String,
        highlighted: Bool = false,
        compact: Bool = false,
        trailingChevron: Bool = false,
        action: @escaping () -> Void
    ) -> some View {
        Button(action: action) {
            HStack(spacing: 4.5) {
                Image(systemName: symbol)
                    .font(.system(size: compact ? 9.5 : 10.5, weight: .semibold))
                Text(title)
                    .font(.yy(size: compact ? 11 : 12, weight: .medium))
                if trailingChevron {
                    Image(systemName: "chevron.right")
                        .font(.system(size: 9, weight: .semibold))
                }
            }
            .foregroundStyle(highlighted ? pal.ok : pal.ink)
            .padding(.horizontal, compact ? 9 : 11)
            .frame(height: compact ? 25 : 30)
            .background(highlighted ? pal.okSoft : pal.chipBg, in: Capsule())
            .overlay(Capsule().strokeBorder(highlighted ? pal.ok.opacity(0.24) : pal.hairline, lineWidth: 0.65))
        }
        .buttonStyle(YYPressStyle(scale: 0.96))
    }

    // MARK: - Navigation & Drill Actions

    private func jumpToIndex(_ idx: Int) {
        let clamped = max(0, min(idx, max(0, items.count - 1)))
        stopPlaybackAndDiscardRecording()
        clearRecording(&lastRecordingURL)
        errorHint = nil
        peekRevealed = false
        currentIndex = clamped
    }

    private func enterDrill(word: String) {
        let clean = ShadowingTextSplitter.cleanLookupToken(word)
        guard !clean.isEmpty else { return }
        stopPlaybackAndDiscardRecording()
        clearRecording(&drillRecordingURL)
        drillReport = nil
        errorHint = nil
        let info = request.onLookupWord?(clean)
        let saved = request.isWordSaved?(clean) ?? false
        withAnimation(YYMotion.quick) {
            drill = ShadowingDrillState(word: clean, info: info, saved: saved)
        }
    }

    private func exitDrill() {
        stopPlaybackAndDiscardRecording()
        clearRecording(&drillRecordingURL)
        drillReport = nil
        errorHint = nil
        withAnimation(YYMotion.quick) {
            drill = nil
        }
    }

    private func toggleSaveCurrentWord() {
        guard let toggle = request.onToggleVocab else { return }
        let word = activeItem.text
        let info = activeWordInfo
        let ctx: String? = drill != nil
            ? (baseMode == .para && paraWhole ? fullText : items[safe: currentIndex]?.text)
            : request.contextSentence
        let next = toggle(word, info, ctx, !activeWordSaved)
        if let current = drill {
            drill = ShadowingDrillState(word: current.word, info: current.info, saved: next)
        } else {
            wordSaved = next
        }
    }

    // MARK: - Playback & Recording Lifecycle

    private func playOriginal(at rate: Float) {
        guard !recorder.recording, !recorder.starting else { return }
        stopMine()
        stopOriginal()
        errorHint = nil
        let token = UUID()
        attemptToken = token
        playingOriginal = true
        let item = activeItem
        let isDrill = drill != nil
        request.onPlayOriginal(item, rate, isDrill) {
            if attemptToken == token {
                playingOriginal = false
            }
        }
    }

    private func stopOriginal() {
        playingOriginal = false
        request.onStopOriginal()
    }

    private func togglePlayMine() {
        if playingMine {
            stopMine()
            return
        }
        guard let url = activeRecordingURL, !recorder.recording, !recorder.starting else { return }
        stopOriginal()
        playingMine = ShadowingSpeaker.shared.playClip(url: url) {
            playingMine = false
        }
    }

    private func stopMine() {
        playingMine = false
        ShadowingSpeaker.shared.stopClip()
    }

    private func toggleRecord() {
        guard !analyzing, !recorder.starting else { return }
        if recorder.recording {
            finishRecord()
            return
        }
        stopOriginal()
        stopMine()
        errorHint = nil
        let token = UUID()
        attemptToken = token
        Task {
            guard await SampleRecorder.allowed() else {
                if attemptToken == token {
                    #if os(macOS)
                    errorHint = String(localized: "请在「系统设置」中允许语阅使用麦克风")
                    #else
                    errorHint = String(localized: "请在「设置」中允许语阅使用麦克风")
                    #endif
                }
                return
            }
            recorder.onSilenceStop = { finishRecord() }
            if !(await recorder.startAsync()), attemptToken == token {
                errorHint = String(localized: "麦克风启动失败")
            }
        }
    }

    private func finishRecord() {
        guard recorder.recording else { return }
        let recordedSeconds = recorder.seconds
        analyzing = true
        let token = attemptToken
        let item = activeItem
        let inDrill = drill != nil
        let lang = effectiveLanguage
        let dir = request.dataDir ?? LiveVoiceModel.context?.dataDir
        let isWord = isWordView
        Task {
            guard let wav = await recorder.stopAsync() else {
                if attemptToken == token { analyzing = false }
                return
            }
            guard attemptToken == token else {
                try? FileManager.default.removeItem(at: wav)
                return
            }
            defer {
                if attemptToken == token { analyzing = false }
            }
            let minSec = isWord ? 0.18 : 0.25
            guard recordedSeconds >= minSec else {
                try? FileManager.default.removeItem(at: wav)
                errorHint = String(localized: "录音太短，请完整跟读后再试")
                return
            }
            if inDrill {
                replaceRecording(&drillRecordingURL, with: wav)
            } else {
                replaceRecording(&lastRecordingURL, with: wav)
            }
            var heardWords: [HeardWord] = []
            var speechPermissionNeeded = false
            var attemptedCohere = false
            if let dir,
               CohereListener.shouldUse(dataDir: dir, lang: lang),
               let decoded = await Task.detached(priority: .userInitiated, operation: { ClonedVoices.decodeAudioFile(wav) }).value {
                attemptedCohere = true
                if let res = try? await CohereListener.transcribeBuffer(
                    dir,
                    samples: decoded.samples,
                    sampleRate: decoded.rate,
                    lang: lang,
                    styleOverride: .verbatim,
                    wordTimestamps: true,
                    vadSplit: false
                ) {
                    heardWords = res.words
                }
            }
            if heardWords.isEmpty {
                let dur = max(1.0, recordedSeconds)
                let res = await Transcriber.words(
                    url: wav,
                    spans: [TimeSpan(t0: 0, t1: dur + 0.5)],
                    lang: lang,
                    offset: 0,
                    punctuated: false,
                    allowPrompt: true,
                    dataDir: dir,
                    vadSplit: false,
                    forceVerbatim: true,
                    allowCohere: !attemptedCohere
                )
                if case let .transcribe(w) = res {
                    heardWords = w
                } else {
                    let status = SFSpeechRecognizer.authorizationStatus()
                    speechPermissionNeeded = (status == .denied || status == .restricted)
                }
            }
            guard attemptToken == token else { return }
            if heardWords.isEmpty {
                errorHint = speechPermissionNeeded
                    ? String(localized: "请在设置里下载 Cohere 2.0 模型，或允许系统语音识别权限")
                    : (isWord
                        ? String(localized: "未识别到清晰发音，再试一次")
                        : String(localized: "未识别到清晰跟读，请靠近麦克风再试"))
                return
            }
            let evaluated = evaluateShadowing(
                referenceText: item.text,
                heardWords: heardWords,
                language: lang,
                referenceDurationSec: (!isWord && (item.durationSec ?? 0) > 0.2) ? item.durationSec : nil
            )
            withAnimation(YYMotion.quick) {
                if inDrill {
                    drillReport = evaluated
                } else {
                    reports[item.id] = evaluated
                }
            }
        }
    }

    private func replaceRecording(_ slot: inout URL?, with next: URL) {
        if let old = slot, old != next {
            try? FileManager.default.removeItem(at: old)
        }
        slot = next
    }

    private func clearRecording(_ slot: inout URL?) {
        if let old = slot {
            try? FileManager.default.removeItem(at: old)
            slot = nil
        }
    }

    private func stopPlaybackAndDiscardRecording() {
        attemptToken = UUID()
        analyzing = false
        stopOriginal()
        stopMine()
        if recorder.recording || recorder.starting {
            let rec = recorder
            Task { await rec.discardAsync() }
        }
    }

    private func cleanupAllMedia() {
        stopPlaybackAndDiscardRecording()
        clearRecording(&lastRecordingURL)
        clearRecording(&drillRecordingURL)
    }
}

private struct ShadowingPracticeHostModifier: ViewModifier {
    @Binding var request: ShadowingPracticeRequest?
    @Environment(\.colorScheme) private var scheme
    @State private var compactWord = false

    func body(content: Content) -> some View {
        let pal = ShadowingPalette(dark: scheme == .dark)
        #if os(macOS)
        content.overlay {
            if let active = request {
                ZStack {
                    pal.scrim
                        .ignoresSafeArea()
                        .onTapGesture {
                            withAnimation(YYMotion.quick) { request = nil }
                        }
                    ShadowingPracticeSheet(
                        request: active,
                        onClose: { withAnimation(YYMotion.quick) { request = nil } },
                        onCompactChanged: { compactWord = $0 }
                    )
                    .id(active.id)
                    .frame(width: compactWord ? 416 : 486, height: compactWord ? 404 : 520)
                    .clipShape(RoundedRectangle(cornerRadius: 20, style: .continuous))
                    .overlay(
                        RoundedRectangle(cornerRadius: 20, style: .continuous)
                            .strokeBorder(pal.hairline, lineWidth: 0.75)
                    )
                    .shadow(
                        color: Color.black.opacity(scheme == .dark ? 0.50 : 0.14),
                        radius: 28,
                        y: 14
                    )
                    .padding(24)
                    .transition(.opacity.combined(with: .scale(scale: 0.97)))
                    .onExitCommand {
                        withAnimation(YYMotion.quick) { request = nil }
                    }
                }
                .animation(YYMotion.quick, value: compactWord)
                .zIndex(900)
            }
        }
        #else
        content.sheet(item: $request) { active in
            ShadowingPracticeSheet(
                request: active,
                onClose: { request = nil },
                onCompactChanged: { compactWord = $0 }
            )
            .id(active.id)
            .presentationDetents([.fraction(compactWord ? 0.68 : 0.84), .large])
            .presentationCornerRadius(YYUI.sheetRadius)
            .presentationDragIndicator(.visible)
            .presentationBackground(pal.surface)
        }
        #endif
    }
}

extension View {
    func shadowingPracticeHost(request: Binding<ShadowingPracticeRequest?>) -> some View {
        modifier(ShadowingPracticeHostModifier(request: request))
    }
}

private struct ShadowingLevelBars: View {
    let level: CGFloat
    let tint: Color

    private let weights: [CGFloat] = [0.45, 0.85, 1.0, 0.72, 0.40]

    var body: some View {
        HStack(spacing: 1.8) {
            ForEach(Array(weights.enumerated()), id: \.offset) { _, w in
                Capsule()
                    .fill(tint)
                    .frame(width: 2, height: max(4, min(12, 3.5 + 9.5 * level * w)))
            }
        }
        .frame(height: 12)
        .animation(.easeOut(duration: 0.08), value: level)
    }
}
