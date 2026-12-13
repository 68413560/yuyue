package app.yuyue.reader

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTrack
import android.media.PlaybackParams
import android.os.SystemClock
import android.speech.tts.TextToSpeech
import android.speech.tts.UtteranceProgressListener
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableDoubleStateOf
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import app.yuyue.YuyueApp
import app.yuyue.design.Icons
import app.yuyue.design.YY
import app.yuyue.design.YYSheetDragHandle
import app.yuyue.design.pressable
import app.yuyue.library.Library
import app.yuyue.podcast.PodcastFormat
import app.yuyue.speech.CohereListener
import app.yuyue.speech.Listener
import app.yuyue.speech.Player
import app.yuyue.speech.SystemVoice
import app.yuyue.speech.Voices
import app.yuyue.t
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import uniffi.yuyue_core.AsrTranscriptStyle
import uniffi.yuyue_core.ShadowTokenKind
import uniffi.yuyue_core.ShadowingReport
import uniffi.yuyue_core.evaluateShadowing
import java.io.File
import java.util.Locale
import java.util.UUID
import java.util.concurrent.atomic.AtomicLong
import kotlin.math.abs
import kotlin.math.roundToInt

/** Central entry-point switch for the oral shadowing UI (temporarily hidden). */
internal const val SHADOWING_FEATURE_ENABLED = false

/**
 * 离线语音输入按钮（Clean 纯净模式）：用于「写想法」与「书伴提问」，
 * 点击录音、再点或停顿自动结束，用本机 Cohere 2.0（自动去除“嗯、啊”与口吃重复）或 SenseVoice 转为文字插入。
 */
@Composable
fun OfflineVoiceMicButton(
    dataDir: File = YuyueApp.instance.library.dataDir,
    language: String = "auto",
    compact: Boolean = false,
    onInsert: (String) -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var recorder by remember { mutableStateOf<VoiceSampleRecorder?>(null) }
    var recording by remember { mutableStateOf(false) }
    var processing by remember { mutableStateOf(false) }
    var hint by remember { mutableStateOf<String?>(null) }

    fun finishCapture() {
        val active = recorder ?: return
        recorder = null
        recording = false
        processing = true
        hint = null
        scope.launch {
            try {
                val captured = withContext(Dispatchers.IO) { active.stop() }
                if (captured == null) {
                    hint = t("未识别到清晰人声，请重试")
                    return@launch
                }
                val (samples, rate) = captured
                val lang = CohereListener.normalizeRequestLanguage(language)
                val text = if (CohereListener.shouldUse(dataDir, lang)) {
                    CohereListener.text(
                        dataDir = dataDir,
                        samples = samples,
                        rate = rate,
                        lang = lang,
                        forceVerbatim = false,
                        styleOverride = AsrTranscriptStyle.CLEAN,
                    )
                } else {
                    Listener.textPreferred(dataDir, samples, rate, if (lang == "auto") "zh" else lang, forceVerbatim = false)
                }
                val clean = text?.trim().orEmpty()
                if (clean.isNotEmpty()) {
                    onInsert(clean)
                } else {
                    hint = t("未识别到清晰人声，请重试")
                }
            } finally {
                processing = false
            }
        }
    }

    fun startCapture() {
        hint = null
        val rec = VoiceSampleRecorder()
        if (rec.start()) {
            recorder = rec
            recording = true
        } else {
            hint = t("麦克风启动失败")
        }
    }

    val permissionLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (granted) startCapture() else hint = t("请先允许麦克风权限")
    }

    LaunchedEffect(hint) {
        if (hint != null) {
            delay(3_000L)
            hint = null
        }
    }

    LaunchedEffect(recording, recorder) {
        val rec = recorder ?: return@LaunchedEffect
        while (recording) {
            if (rec.autoStopped) {
                finishCapture()
                break
            }
            delay(120L)
        }
    }

    DisposableEffect(Unit) {
        onDispose {
            val active = recorder
            recorder = null
            if (active != null) {
                CoroutineScope(Dispatchers.IO).launch { active.stop() }
            }
        }
    }

    val boxSize = if (compact) 30.dp else 32.dp
    val label = if (recording) t("停止语音输入") else t("语音输入")
    Row(
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        hint?.let { err ->
            Text(
                text = err,
                style = YY.font(10.5f),
                color = YY.c.danger,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.widthIn(max = 148.dp),
            )
        }
        Box(
            modifier = Modifier
                .size(boxSize)
                .clip(CircleShape)
                .background(if (recording) YY.c.danger else YY.c.inset)
                .then(if (recording) Modifier.border(1.5.dp, YY.c.danger.copy(alpha = 0.4f), CircleShape) else Modifier)
                .semantics { contentDescription = hint ?: label }
                .pressable(label = label, scale = 0.92f) {
                    if (processing) return@pressable
                    if (recording) {
                        finishCapture()
                    } else {
                        val granted = ContextCompat.checkSelfPermission(context, Manifest.permission.RECORD_AUDIO) ==
                            PackageManager.PERMISSION_GRANTED
                        if (granted) startCapture() else permissionLauncher.launch(Manifest.permission.RECORD_AUDIO)
                    }
                },
            contentAlignment = Alignment.Center,
        ) {
            if (processing) {
                CircularProgressIndicator(
                    modifier = Modifier.size(14.dp),
                    strokeWidth = 1.6.dp,
                    color = YY.tint.accent,
                )
            } else {
                Icon(
                    if (recording) Icons.stop else Icons.microphoneFill,
                    contentDescription = null,
                    tint = if (recording) Color.White else YY.c.t2,
                    modifier = Modifier.size(if (compact) 14.dp else 15.dp),
                )
            }
        }
    }
}

enum class ShadowingPracticeMode { Word, Phrase, Para, Stream }

data class ShadowingPracticeItem(
    val id: String,
    val text: String,
    val durationSec: Double? = null,
    val subtitle: String? = null,
)

data class ShadowingWordInfo(
    val phonetic: String? = null,
    val meaning: String? = null,
)

class ShadowingPracticeRequest(
    val id: String = UUID.randomUUID().toString(),
    val mode: ShadowingPracticeMode,
    val items: List<ShadowingPracticeItem>,
    val initialIndex: Int = 0,
    val fullText: String,
    val contextSentence: String? = null,
    val initialWordInfo: ShadowingWordInfo? = null,
    val language: String,
    val dataDir: File,
    val onPlayOriginal: (item: ShadowingPracticeItem, rate: Float, isWordDrill: Boolean, onFinish: () -> Unit) -> Unit,
    val onStopOriginal: () -> Unit,
    val onDispose: (() -> Unit)? = null,
    val onLookupWord: ((String) -> ShadowingWordInfo?)? = null,
    val isWordSaved: ((String) -> Boolean)? = null,
    val onToggleVocab: ((word: String, info: ShadowingWordInfo?, context: String?, save: Boolean) -> Boolean)? = null,
)

object ShadowingTextSplitter {
    private val terminators = setOf('。', '！', '？', '!', '?', ';', '；')
    private val closers = setOf('”', '’', '"', '\'', '」', '』', ')', '）', '】', ']')
    private val internalBreaks = setOf('。', '！', '？', '.', '!', '?', ';', '；', '，', ',', '：', ':', '\n', '\r')

    /** True for unspaced CJK scripts (Han ideographs and Japanese Kana); Korean Hangul is space-delimited. */
    fun containsCjk(text: String): Boolean {
        var i = 0
        while (i < text.length) {
            val cp = text.codePointAt(i)
            if (cp in 0x4E00..0x9FFF || cp in 0x3400..0x4DBF || cp in 0xF900..0xFAFF ||
                cp in 0x20000..0x2CEAF || cp in 0x3040..0x30FF || cp in 0x31F0..0x31FF
            ) {
                return true
            }
            i += Character.charCount(cp)
        }
        return false
    }

    fun containsKana(text: String): Boolean = text.any { ch ->
        val c = ch.code
        c in 0x3040..0x30FF || c in 0x31F0..0x31FF
    }

    fun containsHangul(text: String): Boolean = text.any { ch ->
        val c = ch.code
        c in 0xAC00..0xD7AF || c in 0x1100..0x11FF || c in 0x3130..0x318F
    }

    fun isUnspacedLanguage(lang: String, text: String): Boolean {
        val primary = lang.lowercase(Locale.US).split('-', '_').firstOrNull().orEmpty()
        if (primary == "zh" || primary == "ja" || primary == "yue") return true
        if (primary == "ko") return false
        return if (primary.isEmpty() || primary == "auto") !containsHangul(text) && containsCjk(text) else false
    }

    fun effectiveLanguage(language: String, text: String): String {
        val norm = CohereListener.normalizeRequestLanguage(language)
        if (norm != "auto") return norm
        return when {
            containsHangul(text) -> "ko"
            containsKana(text) -> "ja"
            containsCjk(text) -> "zh"
            else -> "en"
        }
    }

    fun cleanLookupToken(raw: String): String = raw.trim { ch ->
        ch.isWhitespace() || Character.getType(ch) in setOf(
            Character.CONNECTOR_PUNCTUATION.toInt(),
            Character.DASH_PUNCTUATION.toInt(),
            Character.START_PUNCTUATION.toInt(),
            Character.END_PUNCTUATION.toInt(),
            Character.INITIAL_QUOTE_PUNCTUATION.toInt(),
            Character.FINAL_QUOTE_PUNCTUATION.toInt(),
            Character.OTHER_PUNCTUATION.toInt(),
            Character.MATH_SYMBOL.toInt(),
            Character.CURRENCY_SYMBOL.toInt(),
            Character.MODIFIER_SYMBOL.toInt(),
            Character.OTHER_SYMBOL.toInt(),
        )
    }

    fun isSingleWord(text: String): Boolean {
        val trimmed = text.trim()
        if (trimmed.isEmpty()) return false
        if (trimmed.dropLast(1).any { it in internalBreaks }) return false
        val core = cleanLookupToken(trimmed)
        if (core.isEmpty()) return false
        if (containsCjk(core)) return core.length <= 4 && core.none { it.isWhitespace() }
        val parts = core.split(Regex("\\s+")).filter { it.isNotEmpty() }
        return parts.size == 1 && core.length <= 32
    }

    fun splitSentences(raw: String): List<String> {
        val normalized = raw.replace("\r\n", "\n").trim()
        if (normalized.isEmpty()) return emptyList()
        val out = mutableListOf<String>()
        val buf = StringBuilder()
        fun flush() {
            val s = buf.toString().trim()
            if (s.isNotEmpty()) out.add(s)
            buf.setLength(0)
        }
        var i = 0
        while (i < normalized.length) {
            val ch = normalized[i]
            if (ch == '\n') {
                flush()
                i++
                continue
            }
            buf.append(ch)
            val isPeriodEnd = ch == '.' && (i + 1 == normalized.length || normalized[i + 1].isWhitespace() || normalized[i + 1] in closers)
            if (ch in terminators || isPeriodEnd) {
                while (i + 1 < normalized.length && normalized[i + 1] in closers) {
                    i++
                    buf.append(normalized[i])
                }
                flush()
            }
            i++
        }
        flush()
        return out
    }

    fun classify(raw: String, forceWord: Boolean = false): Triple<ShadowingPracticeMode, List<ShadowingPracticeItem>, String> {
        val trimmed = raw.trim()
        if (trimmed.isEmpty()) return Triple(ShadowingPracticeMode.Phrase, emptyList(), "")
        if (forceWord || isSingleWord(trimmed)) {
            val clean = if (forceWord) cleanLookupToken(trimmed).ifEmpty { trimmed } else trimmed
            return Triple(ShadowingPracticeMode.Word, listOf(ShadowingPracticeItem("word-0", clean)), clean)
        }
        val segments = splitSentences(trimmed)
        if (segments.size >= 2) {
            return Triple(
                ShadowingPracticeMode.Para,
                segments.mapIndexed { idx, s -> ShadowingPracticeItem("seg-$idx", s) },
                trimmed,
            )
        }
        val single = segments.firstOrNull() ?: trimmed
        return Triple(ShadowingPracticeMode.Phrase, listOf(ShadowingPracticeItem("phrase-0", single)), single)
    }
}

/** Dedicated Android short-text speaker with real speech-rate control for `ShadowingPracticeSheet`. */
class ShadowingTtsPlayer(context: Context) {
    private val appCtx = context.applicationContext
    private val lock = Any()
    private val utteranceSeq = AtomicLong(0L)
    private var tts: TextToSpeech? = null
    private var ready = false
    private var released = false
    private var pending: Quad<String, String, Float, String>? = null
    private var activeUtteranceId: String? = null
    private var onDone: (() -> Unit)? = null
    private val mainHandler = android.os.Handler(android.os.Looper.getMainLooper())

    private data class Quad<A, B, C, D>(val first: A, val second: B, val third: C, val fourth: D)

    private fun finishIfMatching(uid: String?) {
        val cb = synchronized(lock) {
            if (uid != null && activeUtteranceId != uid) return
            val done = onDone
            onDone = null
            activeUtteranceId = null
            done
        }
        if (cb != null) mainHandler.post(cb)
    }

    fun speak(text: String, language: String, rate: Float, onFinish: () -> Unit) {
        stop()
        val trimmed = text.trim()
        if (trimmed.isEmpty()) {
            onFinish()
            return
        }
        val clamped = rate.coerceIn(0.5f, 1.5f)
        val uid = "yy-shadow-${utteranceSeq.incrementAndGet()}"
        var engineToDispatch: TextToSpeech? = null
        var needCreate = false
        synchronized(lock) {
            if (released) {
                mainHandler.post(onFinish)
                return
            }
            onDone = onFinish
            activeUtteranceId = uid
            val engine = tts
            if (engine != null && ready) {
                engineToDispatch = engine
            } else {
                pending = Quad(trimmed, language, clamped, uid)
                needCreate = engine == null
            }
        }
        if (engineToDispatch != null) {
            dispatch(engineToDispatch, trimmed, language, clamped, uid)
            return
        }
        if (needCreate) {
            var created: TextToSpeech? = null
            created = TextToSpeech(appCtx) { status ->
                val inst = created ?: return@TextToSpeech
                val queued: Quad<String, String, Float, String>?
                val wasReleased: Boolean
                synchronized(lock) {
                    wasReleased = released || tts !== inst
                    if (!wasReleased && status == TextToSpeech.SUCCESS) {
                        ready = true
                    }
                    queued = if (!wasReleased) pending.also { pending = null } else null
                }
                if (wasReleased) {
                    runCatching { inst.shutdown() }
                    return@TextToSpeech
                }
                if (status == TextToSpeech.SUCCESS) {
                    inst.setOnUtteranceProgressListener(object : UtteranceProgressListener() {
                        override fun onStart(utteranceId: String?) = Unit
                        override fun onDone(utteranceId: String?) {
                            finishIfMatching(utteranceId)
                        }
                        @Deprecated("Deprecated in Java")
                        override fun onError(utteranceId: String?) {
                            finishIfMatching(utteranceId)
                        }
                    })
                    if (queued != null) {
                        dispatch(inst, queued.first, queued.second, queued.third, queued.fourth)
                    }
                } else {
                    if (queued != null) {
                        SystemVoice.Engine.preview(null, queued.first, queued.second) {
                            finishIfMatching(queued.fourth)
                        }
                    }
                }
            }
            synchronized(lock) {
                if (released) {
                    runCatching { created.shutdown() }
                } else if (tts == null) {
                    tts = created
                } else {
                    runCatching { created.shutdown() }
                }
            }
        }
    }

    private fun dispatch(engine: TextToSpeech, text: String, language: String, rate: Float, uid: String) {
        val locale = when (language.lowercase(Locale.US)) {
            "zh" -> Locale.SIMPLIFIED_CHINESE
            "yue" -> Locale.forLanguageTag("zh-HK")
            "en" -> Locale.US
            "ja" -> Locale.JAPANESE
            "ko" -> Locale.KOREAN
            else -> Locale.forLanguageTag(language)
        }
        runCatching {
            engine.language = locale
            engine.setSpeechRate(rate)
            engine.speak(text, TextToSpeech.QUEUE_FLUSH, null, uid)
        }.onFailure {
            finishIfMatching(uid)
        }
    }

    fun stop() {
        val engine = synchronized(lock) {
            pending = null
            onDone = null
            activeUtteranceId = null
            tts
        }
        runCatching { engine?.stop() }
        SystemVoice.Engine.stopPreview()
    }

    fun release() {
        val engine = synchronized(lock) {
            released = true
            ready = false
            pending = null
            onDone = null
            activeUtteranceId = null
            tts.also { tts = null }
        }
        runCatching { engine?.stop() }
        runCatching { engine?.shutdown() }
        SystemVoice.Engine.stopPreview()
    }
}

fun buildBookStreamShadowingRequest(model: ReaderModel, context: Context): ShadowingPracticeRequest? {
    val sec = model.player?.spot?.section ?: model.section
    val targetRaw = model.player?.spot?.sentence ?: model.sentence
    val raw = runCatching { model.core.spokenSentences(model.bookID, sec.toUInt()) }.getOrDefault(emptyList())
    val items = mutableListOf<ShadowingPracticeItem>()
    var mappedIndex = 0
    raw.forEachIndexed { idx, line ->
        val trimmed = line.trim()
        if (trimmed.isNotEmpty() && trimmed.any { it.isLetterOrDigit() }) {
            if (idx <= targetRaw) mappedIndex = items.size
            items.add(ShadowingPracticeItem("sec-$sec-$idx", trimmed))
        }
    }
    if (items.isEmpty()) {
        model.show(Library.Toast(Library.Toast.Icon.Error, t("当前章节暂无可跟读的句子"), ""))
        return null
    }
    model.player?.pause()
    model.dismissCards()
    val startIdx = mappedIndex.coerceIn(0, items.lastIndex)
    val lang = model.player?.language ?: model.detail?.summary?.language ?: "auto"
    return makeBookShadowingRequest(model, context, ShadowingPracticeMode.Stream, items, startIdx, items[startIdx].text, null, null, lang, sec)
}

fun buildBookSelectionShadowingRequest(
    model: ReaderModel,
    context: Context,
    rawText: String,
    contextSentence: String? = null,
    initialWordInfo: ShadowingWordInfo? = null,
    forceWord: Boolean = false,
    section: Int? = null,
): ShadowingPracticeRequest? {
    val (mode, items, fullText) = ShadowingTextSplitter.classify(rawText, forceWord)
    if (items.isEmpty()) return null
    model.player?.pause()
    model.dismissCards()
    val sec = section ?: model.player?.spot?.section ?: model.section
    val lang = model.player?.language ?: model.detail?.summary?.language ?: "auto"
    val cleanCtx = contextSentence?.trim()?.takeIf { it.isNotEmpty() && it != fullText }
    return makeBookShadowingRequest(model, context, mode, items, 0, fullText, cleanCtx, initialWordInfo, lang, sec)
}

private fun makeBookShadowingRequest(
    model: ReaderModel,
    context: Context,
    mode: ShadowingPracticeMode,
    items: List<ShadowingPracticeItem>,
    initialIndex: Int,
    fullText: String,
    contextSentence: String?,
    initialWordInfo: ShadowingWordInfo?,
    language: String,
    section: Int,
): ShadowingPracticeRequest {
    val speaker = ShadowingTtsPlayer(context)
    val playScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    var activeVoiceJob: Job? = null
    var activeTrack: AudioTrack? = null

    fun stopBookOriginal() {
        activeVoiceJob?.cancel()
        activeVoiceJob = null
        activeTrack?.let { tr ->
            activeTrack = null
            runCatching { tr.pause() }
            runCatching { tr.flush() }
            runCatching { tr.release() }
        }
        speaker.stop()
    }

    return ShadowingPracticeRequest(
        mode = mode,
        items = items,
        initialIndex = initialIndex,
        fullText = fullText,
        contextSentence = contextSentence,
        initialWordInfo = initialWordInfo,
        language = language,
        dataDir = model.library.dataDir,
        onPlayOriginal = { item, rate, _, onFinish ->
            stopBookOriginal()
            model.player?.pause()
            val lang = ShadowingTextSplitter.effectiveLanguage(language, item.text)
            activeVoiceJob = playScope.launch {
                val chosenVoice = withContext(Dispatchers.IO) {
                    val active = runCatching { model.player?.currentVoice(lang) }.getOrNull()
                    if (active != null && active.speaks(lang)) {
                        active
                    } else {
                        Player.savedVoiceId(lang).takeIf { it.isNotEmpty() }
                            ?.let { runCatching { Voices.find(it, model.bookID) }.getOrNull() }
                            ?.takeIf { it.speaks(lang) }
                    }
                }
                if (chosenVoice != null && chosenVoice !is SystemVoice) {
                    val speech = try {
                        withContext(Dispatchers.IO) { chosenVoice.render(item.text, lang) }
                    } catch (e: CancellationException) {
                        throw e
                    } catch (_: Exception) {
                        null
                    }
                    if (speech != null && speech.samples.isNotEmpty() && speech.rate > 0) {
                        try {
                            withContext(Dispatchers.IO) {
                                val track = AudioTrack.Builder()
                                    .setAudioAttributes(
                                        AudioAttributes.Builder()
                                            .setUsage(AudioAttributes.USAGE_MEDIA)
                                            .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH)
                                            .build(),
                                    )
                                    .setAudioFormat(
                                        AudioFormat.Builder()
                                            .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                                            .setSampleRate(speech.rate)
                                            .setChannelMask(AudioFormat.CHANNEL_OUT_MONO)
                                            .build(),
                                    )
                                    .setTransferMode(AudioTrack.MODE_STATIC)
                                    .setBufferSizeInBytes(maxOf(2, speech.samples.size * 2))
                                    .build()
                                track.write(speech.samples, 0, speech.samples.size)
                                val clampedRate = rate.coerceIn(0.5f, 1.5f)
                                if (abs(clampedRate - 1f) > 0.02f) {
                                    runCatching { track.playbackParams = PlaybackParams().setSpeed(clampedRate).setPitch(1f) }
                                }
                                activeTrack = track
                                try {
                                    track.play()
                                    val totalFrames = speech.samples.size
                                    val expectedMs = ((totalFrames * 1000.0) / speech.rate / clampedRate).toLong()
                                    val deadline = SystemClock.elapsedRealtime() + expectedMs + 600L
                                    while (isActive && track.playbackHeadPosition < totalFrames && SystemClock.elapsedRealtime() < deadline) {
                                        delay(25L)
                                    }
                                    if (isActive) delay(40L)
                                } finally {
                                    runCatching { track.stop() }
                                    runCatching { track.release() }
                                    if (activeTrack === track) activeTrack = null
                                }
                            }
                            onFinish()
                            return@launch
                        } catch (e: CancellationException) {
                            throw e
                        } catch (_: Exception) {
                            // Fall back to system TTS cleanly below
                        }
                    }
                }
                speaker.speak(item.text, lang, rate, onFinish)
            }
        },
        onStopOriginal = ::stopBookOriginal,
        onDispose = {
            stopBookOriginal()
            playScope.cancel()
            speaker.release()
        },
        onLookupWord = { word ->
            val clean = ShadowingTextSplitter.cleanLookupToken(word)
            if (clean.isEmpty()) null
            else runCatching { model.core.lookUp(clean) }.getOrNull()?.let {
                ShadowingWordInfo(phonetic = null, meaning = it.summary)
            }
        },
        isWordSaved = { word ->
            val clean = ShadowingTextSplitter.cleanLookupToken(word).lowercase(Locale.US)
            if (clean.isEmpty()) false
            else runCatching { model.core.words() }.getOrDefault(emptyList()).any { it.word.lowercase(Locale.US) == clean }
        },
        onToggleVocab = { word, info, ctx, save ->
            val clean = ShadowingTextSplitter.cleanLookupToken(word)
            if (clean.isEmpty()) false
            else runCatching {
                if (save) {
                    model.core.addWord(
                        clean,
                        info?.phonetic,
                        info?.meaning,
                        model.bookID,
                        section.toUInt(),
                        maxOf(0, model.player?.spot?.sentence ?: model.sentence).toUInt(),
                        ctx.orEmpty(),
                    )
                } else {
                    model.core.deleteWord(clean)
                }
                model.loadVocab()
                model.library.notesChanged()
                save
            }.getOrDefault(!save)
        },
    )
}

private data class ShadowingColors(
    val surface: Color,
    val inset: Color,
    val chipBg: Color,
    val hairline: Color,
    val ink: Color,
    val secondary: Color,
    val muted: Color,
    val ok: Color,
    val okSoft: Color,
    val okEdge: Color,
    val warn: Color,
    val coral: Color,
    val coralSoft: Color,
    val coralEdge: Color,
    val orbFill: Color,
    val orbEdge: Color,
    val orbRec: Color,
)

private fun shadowingColors(dark: Boolean): ShadowingColors = if (dark) {
    ShadowingColors(
        surface = Color(0xFF1C1D21),
        inset = Color(0xFF26282F),
        chipBg = Color(0xFF23252B),
        hairline = Color(0x1AFFFFFF),
        ink = Color(0xFFF2F3F5),
        secondary = Color(0xFFA9ACB8),
        muted = Color(0xFF787B87),
        ok = Color(0xFF4EC28D),
        okSoft = Color(0x244EC28D),
        okEdge = Color(0x3D4EC28D),
        warn = Color(0xFFDFAD5B),
        coral = Color(0xFFEF7B70),
        coralSoft = Color(0x1FEF7B70),
        coralEdge = Color(0x42EF7B70),
        orbFill = Color(0xFF2A2C33),
        orbEdge = Color(0x1FFFFFFF),
        orbRec = Color(0xFFD65A4D),
    )
} else {
    ShadowingColors(
        surface = Color(0xFFFFFFFF),
        inset = Color(0xFFF1F1F3),
        chipBg = Color(0xFFF5F5F7),
        hairline = Color(0x16121418),
        ink = Color(0xFF18191D),
        secondary = Color(0xFF5B5E68),
        muted = Color(0xFF8A8D98),
        ok = Color(0xFF1F7A52),
        okSoft = Color(0x171F7A52),
        okEdge = Color(0x381F7A52),
        warn = Color(0xFF9E6B1E),
        coral = Color(0xFFC24136),
        coralSoft = Color(0x11C24136),
        coralEdge = Color(0x2EC24136),
        orbFill = Color(0xFFEFEFF2),
        orbEdge = Color(0x18121418),
        orbRec = Color(0xFFC94B3E),
    )
}

private data class ShadowingErrorChip(
    val key: String,
    val expected: String,
    val heard: String?,
    val missed: Boolean,
)

private data class ShadowingDrill(
    val word: String,
    val info: ShadowingWordInfo?,
    val saved: Boolean,
)

/**
 * 统一跨场景专注跟读练习底栏（单字 / 片段 / 多句段落（逐句练 ↔ 整段连读）/ 连续跟读）。
 * 纯中性素白 / 炭灰面板 + 瓷灰圆形麦克风主钮，不占用原底端听书导航栏。
 */
@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
fun ShadowingPracticeSheet(
    request: ShadowingPracticeRequest,
    onDismiss: () -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val dark = YY.dark
    val pal = remember(dark) { shadowingColors(dark) }
    val speeds = remember { listOf(1.0f, 0.75f, 0.9f) }

    var baseMode by remember(request.id) { mutableStateOf(request.mode) }
    var items by remember(request.id) { mutableStateOf(request.items) }
    var fullText by remember(request.id) { mutableStateOf(request.fullText) }
    var currentIndex by remember(request.id) {
        mutableIntStateOf(request.initialIndex.coerceIn(0, maxOf(0, request.items.lastIndex)))
    }
    var paraWhole by remember(request.id) { mutableStateOf(false) }
    var drill by remember(request.id) { mutableStateOf<ShadowingDrill?>(null) }
    var wordInfo by remember(request.id) { mutableStateOf(request.initialWordInfo) }
    var wordSaved by remember(request.id) { mutableStateOf(false) }

    var speed by remember(request.id) { mutableFloatStateOf(1.0f) }
    var blindListen by remember(request.id) { mutableStateOf(false) }
    var peekRevealed by remember(request.id) { mutableStateOf(false) }

    var recorder by remember { mutableStateOf<VoiceSampleRecorder?>(null) }
    var recording by remember { mutableStateOf(false) }
    var liveLevel by remember { mutableFloatStateOf(0.14f) }
    var liveSeconds by remember { mutableDoubleStateOf(0.0) }
    var analyzing by remember { mutableStateOf(false) }
    var playingOriginal by remember { mutableStateOf(false) }
    var playingMine by remember { mutableStateOf(false) }
    var mineJob by remember { mutableStateOf<Job?>(null) }
    var attemptToken by remember { mutableStateOf(UUID.randomUUID()) }

    var reports by remember(request.id) { mutableStateOf<Map<String, ShadowingReport>>(emptyMap()) }
    var drillReport by remember(request.id) { mutableStateOf<ShadowingReport?>(null) }
    var lastPcm by remember(request.id) { mutableStateOf<Pair<FloatArray, Int>?>(null) }
    var drillPcm by remember(request.id) { mutableStateOf<Pair<FloatArray, Int>?>(null) }
    var errorHint by remember(request.id) { mutableStateOf<String?>(null) }

    val activeDrill = drill
    val isWordView = activeDrill != null || baseMode == ShadowingPracticeMode.Word
    val canStep = activeDrill == null && when (baseMode) {
        ShadowingPracticeMode.Stream -> items.size > 1
        ShadowingPracticeMode.Para -> !paraWhole && items.size > 1
        ShadowingPracticeMode.Word, ShadowingPracticeMode.Phrase -> false
    }
    val activeItem = when {
        activeDrill != null -> ShadowingPracticeItem("drill-${activeDrill.word}", activeDrill.word)
        baseMode == ShadowingPracticeMode.Para && paraWhole -> ShadowingPracticeItem("para-whole", fullText)
        else -> items.getOrElse(currentIndex) { ShadowingPracticeItem("empty", fullText) }
    }
    val activeReport = if (activeDrill != null) drillReport else reports[activeItem.id]
    val activePcm = if (activeDrill != null) drillPcm else lastPcm
    val effectiveLang = remember(request.language, activeItem.text) {
        ShadowingTextSplitter.effectiveLanguage(request.language, activeItem.text)
    }
    val activeWordInfo = activeDrill?.info ?: wordInfo
    val activeWordSaved = activeDrill?.saved ?: wordSaved

    LaunchedEffect(request.id) {
        if (request.mode == ShadowingPracticeMode.Word) {
            val txt = activeItem.text
            if (wordInfo == null) wordInfo = withContext(Dispatchers.IO) { request.onLookupWord?.invoke(txt) }
            wordSaved = withContext(Dispatchers.IO) { request.isWordSaved?.invoke(txt) ?: false }
        }
    }

    fun stopOriginal() {
        playingOriginal = false
        request.onStopOriginal()
    }

    fun stopMine() {
        mineJob?.cancel()
        mineJob = null
        playingMine = false
    }

    fun stopAllActive() {
        attemptToken = UUID.randomUUID()
        analyzing = false
        stopOriginal()
        stopMine()
        val activeRec = recorder
        recorder = null
        recording = false
        if (activeRec != null) {
            CoroutineScope(Dispatchers.IO).launch { activeRec.stop() }
        }
    }

    fun playOriginalAt(rate: Float) {
        if (recording) return
        stopMine()
        stopOriginal()
        errorHint = null
        val tok = UUID.randomUUID()
        attemptToken = tok
        playingOriginal = true
        val itemNow = activeItem
        val inDrill = drill != null
        request.onPlayOriginal(itemNow, rate, inDrill) {
            if (attemptToken == tok) playingOriginal = false
        }
    }

    fun togglePlayMine() {
        if (playingMine) {
            stopMine()
            return
        }
        val pcm = activePcm ?: return
        if (recording) return
        stopOriginal()
        playingMine = true
        mineJob = scope.launch {
            try {
                withContext(Dispatchers.IO) {
                    val (samples, sr) = pcm
                    if (samples.isEmpty() || sr <= 0) return@withContext
                    val shorts = ShortArray(samples.size) { i ->
                        (samples[i].coerceIn(-1f, 1f) * 32767f).roundToInt().toShort()
                    }
                    val minBuf = AudioTrack.getMinBufferSize(sr, AudioFormat.CHANNEL_OUT_MONO, AudioFormat.ENCODING_PCM_16BIT)
                    val track = AudioTrack.Builder()
                        .setAudioAttributes(
                            AudioAttributes.Builder()
                                .setUsage(AudioAttributes.USAGE_MEDIA)
                                .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH)
                                .build(),
                        )
                        .setAudioFormat(
                            AudioFormat.Builder()
                                .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                                .setSampleRate(sr)
                                .setChannelMask(AudioFormat.CHANNEL_OUT_MONO)
                                .build(),
                        )
                        .setBufferSizeInBytes(maxOf(minBuf, 4096))
                        .setTransferMode(AudioTrack.MODE_STREAM)
                        .build()
                    try {
                        track.play()
                        var offset = 0
                        val chunk = 1024
                        while (offset < shorts.size && isActive) {
                            val n = minOf(chunk, shorts.size - offset)
                            val written = track.write(shorts, offset, n)
                            if (written <= 0) break
                            offset += written
                        }
                        // Wait for AudioTrack sink to finish draining the buffered tail (100~250 ms) before stop/release.
                        val totalFrames = offset
                        val maxWaitMs = ((totalFrames * 1000L) / sr) + 600L
                        val deadline = SystemClock.elapsedRealtime() + maxWaitMs
                        while (isActive && track.playbackHeadPosition < totalFrames && SystemClock.elapsedRealtime() < deadline) {
                            delay(25L)
                        }
                        if (isActive) delay(50L)
                    } finally {
                        runCatching { track.stop() }
                        runCatching { track.release() }
                    }
                }
            } finally {
                playingMine = false
            }
        }
    }

    fun jumpTo(idx: Int) {
        stopAllActive()
        lastPcm = null
        errorHint = null
        peekRevealed = false
        currentIndex = idx.coerceIn(0, maxOf(0, items.lastIndex))
    }

    fun enterDrill(rawWord: String) {
        val clean = ShadowingTextSplitter.cleanLookupToken(rawWord)
        if (clean.isEmpty()) return
        stopAllActive()
        drillPcm = null
        drillReport = null
        errorHint = null
        drill = ShadowingDrill(clean, null, false)
        scope.launch {
            val info = withContext(Dispatchers.IO) { request.onLookupWord?.invoke(clean) }
            val saved = withContext(Dispatchers.IO) { request.isWordSaved?.invoke(clean) ?: false }
            if (drill?.word == clean) {
                drill = ShadowingDrill(clean, info, saved)
            }
        }
    }

    fun exitDrill() {
        stopAllActive()
        drillPcm = null
        drillReport = null
        errorHint = null
        drill = null
    }

    fun finishRecord() {
        val active = recorder ?: return
        recorder = null
        recording = false
        val recSec = active.seconds
        val inDrill = drill != null
        val isWord = inDrill || baseMode == ShadowingPracticeMode.Word
        val tok = attemptToken
        val itemNow = activeItem
        val lang = effectiveLang
        analyzing = true
        errorHint = null
        scope.launch {
            try {
                val captured = withContext(Dispatchers.IO) { active.stop() }
                if (attemptToken != tok) return@launch
                if (captured == null || recSec < if (isWord) 0.18 else 0.25) {
                    errorHint = t("录音太短，请完整跟读后再试")
                    return@launch
                }
                val (samples, rate) = captured
                if (inDrill) drillPcm = captured else lastPcm = captured
                val heard = Listener.wordsPreferred(request.dataDir, samples, rate, lang)
                if (attemptToken != tok) return@launch
                if (heard.isNullOrEmpty()) {
                    errorHint = if (!Listener.preferredInstalled(request.dataDir, lang)) {
                        t("请先在「我的 › 朗读」下载离线语音识别模型")
                    } else if (isWord) {
                        t("未识别到清晰发音，再试一次")
                    } else {
                        t("未识别到清晰跟读，请靠近麦克风再试")
                    }
                } else {
                    val evaluated = evaluateShadowing(
                        referenceText = itemNow.text,
                        heardWords = heard,
                        language = lang,
                        referenceDurationSec = itemNow.durationSec?.takeIf { !isWord && it > 0.2 },
                    )
                    if (attemptToken != tok) return@launch
                    if (inDrill) {
                        drillReport = evaluated
                    } else {
                        reports = reports + (itemNow.id to evaluated)
                    }
                }
            } finally {
                if (attemptToken == tok) analyzing = false
            }
        }
    }

    fun startRecord() {
        stopOriginal()
        stopMine()
        errorHint = null
        liveSeconds = 0.0
        attemptToken = UUID.randomUUID()
        val rec = VoiceSampleRecorder()
        if (rec.start()) {
            recorder = rec
            recording = true
        } else {
            errorHint = t("麦克风启动失败")
        }
    }

    val permissionLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (granted) startRecord() else errorHint = t("请先允许麦克风权限后再开始跟读")
    }

    LaunchedEffect(recording, recorder) {
        val rec = recorder ?: return@LaunchedEffect
        while (recording) {
            liveLevel = rec.level
            liveSeconds = rec.seconds
            if (rec.autoStopped) {
                finishRecord()
                break
            }
            delay(80L)
        }
    }

    DisposableEffect(request.id) {
        onDispose {
            stopAllActive()
            request.onDispose?.invoke()
        }
    }

    ModalBottomSheet(
        onDismissRequest = {
            stopAllActive()
            onDismiss()
        },
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        shape = RoundedCornerShape(topStart = 24.dp, topEnd = 24.dp),
        containerColor = pal.surface,
        dragHandle = { YYSheetDragHandle() },
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .fillMaxHeight(if (isWordView) 0.66f else 0.84f)
                .navigationBarsPadding(),
        ) {
            // Header
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 18.dp)
                    .padding(bottom = 12.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                if (activeDrill != null) {
                    Row(
                        modifier = Modifier
                            .clip(CircleShape)
                            .background(pal.inset)
                            .clickable(role = Role.Button, onClick = ::exitDrill)
                            .padding(horizontal = 9.dp, vertical = 5.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(3.dp),
                    ) {
                        Icon(Icons.chevronLeft, null, tint = pal.secondary, modifier = Modifier.size(12.dp))
                        Text(t("返回句中"), style = YY.font(12f, FontWeight.Medium), color = pal.secondary)
                    }
                    Text(t("单词精练"), style = YY.font(14f, FontWeight.SemiBold), color = pal.ink, maxLines = 1)
                } else {
                    val title = when (baseMode) {
                        ShadowingPracticeMode.Word -> t("单词跟读")
                        ShadowingPracticeMode.Phrase, ShadowingPracticeMode.Para -> t("选段跟读")
                        ShadowingPracticeMode.Stream -> t("跟读 · %lld / %lld", (currentIndex + 1).toLong(), maxOf(1, items.size).toLong())
                    }
                    Text(title, style = YY.font(14f, FontWeight.SemiBold, tnum = true), color = pal.ink, maxLines = 1)
                    val tag = when (baseMode) {
                        ShadowingPracticeMode.Phrase -> t("片段")
                        ShadowingPracticeMode.Para -> t("%lld 句", items.size.toLong())
                        else -> null
                    }
                    if (tag != null) {
                        Text(
                            tag,
                            style = YY.font(10.5f, FontWeight.Medium, tnum = true),
                            color = pal.secondary,
                            modifier = Modifier
                                .clip(CircleShape)
                                .background(pal.inset)
                                .padding(horizontal = 7.dp, vertical = 2.dp),
                        )
                    }
                    activeItem.subtitle?.takeIf { it.isNotBlank() && baseMode == ShadowingPracticeMode.Stream }?.let { sub ->
                        Text(
                            sub,
                            style = YY.font(11f, tnum = true),
                            color = pal.muted,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.weight(1f, fill = false),
                        )
                    }
                }
                Spacer(Modifier.weight(1f))
                val rateLabel = if (abs(speed - 0.75f) < 0.01f) "0.75×" else String.format(Locale.US, "%.1f×", speed)
                Box(
                    modifier = Modifier
                        .clip(CircleShape)
                        .background(if (speed < 0.99f) pal.inset else Color.Transparent)
                        .border(0.75.dp, pal.hairline, CircleShape)
                        .clickable(role = Role.Button) {
                            val idx = speeds.indexOfFirst { abs(it - speed) < 0.02f }.coerceAtLeast(0)
                            speed = speeds[(idx + 1) % speeds.size]
                        }
                        .padding(horizontal = 9.dp, vertical = 5.dp),
                ) {
                    Text(
                        rateLabel,
                        style = YY.font(11.5f, if (speed < 0.99f) FontWeight.SemiBold else FontWeight.Medium, tnum = true),
                        color = if (speed < 0.99f) pal.ink else pal.secondary,
                    )
                }
                if (!isWordView) {
                    Box(
                        modifier = Modifier
                            .clip(CircleShape)
                            .background(if (blindListen) pal.inset else Color.Transparent)
                            .border(0.75.dp, pal.hairline, CircleShape)
                            .clickable(role = Role.Button) {
                                blindListen = !blindListen
                                peekRevealed = false
                            }
                            .padding(horizontal = 9.dp, vertical = 5.dp),
                    ) {
                        Text(
                            if (blindListen) t("显文") else t("盲听"),
                            style = YY.font(11.5f, if (blindListen) FontWeight.SemiBold else FontWeight.Medium),
                            color = if (blindListen) pal.ink else pal.secondary,
                        )
                    }
                }
                Box(
                    modifier = Modifier
                        .size(28.dp)
                        .clip(CircleShape)
                        .background(pal.inset)
                        .clickable(role = Role.Button, onClickLabel = t("关闭跟读")) {
                            stopAllActive()
                            onDismiss()
                        },
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(Icons.close, t("关闭跟读"), tint = pal.secondary, modifier = Modifier.size(12.dp))
                }
            }

            // Paragraph split switcher (`逐句练` | `整段连读`)
            if (baseMode == ShadowingPracticeMode.Para && activeDrill == null && items.size > 1) {
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 18.dp)
                        .padding(bottom = 10.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    Row(
                        modifier = Modifier
                            .clip(CircleShape)
                            .background(pal.inset)
                            .padding(2.5.dp),
                        horizontalArrangement = Arrangement.spacedBy(2.dp),
                    ) {
                        ShadowSegmentChip(
                            text = t("逐句练 (%lld/%lld)", (currentIndex + 1).toLong(), items.size.toLong()),
                            selected = !paraWhole,
                            pal = pal,
                        ) {
                            if (paraWhole) {
                                stopAllActive()
                                paraWhole = false
                            }
                        }
                        ShadowSegmentChip(
                            text = t("整段连读"),
                            selected = paraWhole,
                            pal = pal,
                        ) {
                            if (!paraWhole) {
                                stopAllActive()
                                paraWhole = true
                            }
                        }
                    }
                    if (!paraWhole) {
                        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                            items.forEachIndexed { idx, item ->
                                val r = reports[item.id]
                                val c = when {
                                    idx == currentIndex -> pal.ink
                                    r != null -> when {
                                        r.accuracyPct.toInt() >= 80 -> pal.ok.copy(alpha = 0.75f)
                                        r.accuracyPct.toInt() >= 60 -> pal.warn.copy(alpha = 0.75f)
                                        else -> pal.coral.copy(alpha = 0.72f)
                                    }
                                    else -> pal.hairline
                                }
                                Box(
                                    modifier = Modifier
                                        .weight(1f)
                                        .clickable { if (idx != currentIndex) jumpTo(idx) }
                                        .padding(vertical = 4.dp)
                                        .height(3.5.dp)
                                        .clip(CircleShape)
                                        .background(c),
                                )
                            }
                        }
                    }
                }
            }

            HorizontalDivider(color = pal.hairline, thickness = 0.5.dp)

            // Scrollable practice canvas
            Column(
                modifier = Modifier
                    .weight(1f)
                    .fillMaxWidth()
                    .verticalScroll(rememberScrollState())
                    .padding(horizontal = 22.dp, vertical = 22.dp),
                horizontalAlignment = if (isWordView) Alignment.CenterHorizontally else Alignment.Start,
                verticalArrangement = if (isWordView) Arrangement.Center else Arrangement.spacedBy(14.dp),
            ) {
                if (isWordView) {
                    val word = activeItem.text
                    val isCjk = ShadowingTextSplitter.containsCjk(word)
                    val matched = activeReport?.let {
                        it.accuracyPct.toInt() >= 95 || (it.tokens.size == 1 && it.tokens[0].kind == ShadowTokenKind.MATCHED)
                    }
                    Text(
                        text = word,
                        fontFamily = YY.serif,
                        fontSize = when {
                            isCjk -> 40.sp
                            word.length > 16 -> 28.sp
                            else -> 36.sp
                        },
                        lineHeight = if (isCjk) 48.sp else 44.sp,
                        color = if (matched == true) pal.ok else pal.ink,
                        textAlign = TextAlign.Center,
                        modifier = Modifier
                            .clip(RoundedCornerShape(10.dp))
                            .clickable(enabled = !recording) { playOriginalAt(speed) }
                            .padding(horizontal = 10.dp, vertical = 4.dp),
                    )
                    activeWordInfo?.phonetic?.takeIf { it.isNotBlank() }?.let { ph ->
                        Spacer(Modifier.height(6.dp))
                        Text(ph, fontFamily = FontFamily.Monospace, fontSize = 13.5.sp, color = pal.muted)
                    }
                    activeWordInfo?.meaning?.takeIf { it.isNotBlank() }?.let { meaning ->
                        Spacer(Modifier.height(6.dp))
                        Text(
                            meaning,
                            style = YY.font(13f),
                            color = pal.secondary,
                            textAlign = TextAlign.Center,
                            maxLines = 3,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.widthIn(max = 310.dp),
                        )
                    }
                    if (activeReport != null && matched != null) {
                        Spacer(Modifier.height(14.dp))
                        val heardText = activeReport.tokens.firstNotNullOfOrNull { it.heard?.trim()?.takeIf(String::isNotEmpty) }
                        val verdictText = when {
                            matched -> t("读准了")
                            heardText != null -> t("听起来像「%@」，再试一次", heardText)
                            else -> t("未识别到清晰发音，再试一次")
                        }
                        Row(
                            modifier = Modifier
                                .clip(CircleShape)
                                .background(if (matched) pal.okSoft else pal.coralSoft)
                                .border(0.5.dp, if (matched) pal.okEdge else pal.coralEdge, CircleShape)
                                .padding(horizontal = 12.dp, vertical = 6.dp),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                        ) {
                            Box(Modifier.size(6.dp).clip(CircleShape).background(if (matched) pal.ok else pal.coral))
                            Text(
                                verdictText,
                                style = YY.font(12.5f, if (matched) FontWeight.SemiBold else FontWeight.Medium),
                                color = if (matched) pal.ok else pal.coral,
                            )
                        }
                    }
                    Spacer(Modifier.height(16.dp))
                    FlowRow(
                        horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.CenterHorizontally),
                        verticalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        if (activePcm != null) {
                            ShadowNeutralChip(
                                icon = if (playingMine) Icons.stop else Icons.play,
                                text = if (playingMine) t("停止回听") else t("回听我的"),
                                pal = pal,
                                onClick = ::togglePlayMine,
                            )
                        }
                        if (matched == false) {
                            ShadowNeutralChip(
                                icon = Icons.speakerWave,
                                text = t("0.75× 慢读"),
                                pal = pal,
                            ) {
                                speed = 0.75f
                                playOriginalAt(0.75f)
                            }
                        }
                        if (request.onToggleVocab != null && ShadowingTextSplitter.cleanLookupToken(word).isNotEmpty()) {
                            ShadowNeutralChip(
                                icon = if (activeWordSaved) Icons.check else Icons.add,
                                text = if (activeWordSaved) t("已收生词本") else t("生词本"),
                                highlighted = activeWordSaved,
                                pal = pal,
                            ) {
                                val ctx = if (activeDrill != null) {
                                    if (baseMode == ShadowingPracticeMode.Para && paraWhole) fullText else items.getOrNull(currentIndex)?.text
                                } else {
                                    request.contextSentence
                                }
                                val target = !activeWordSaved
                                scope.launch {
                                    val saved = withContext(Dispatchers.IO) {
                                        request.onToggleVocab.invoke(word, activeWordInfo, ctx, target)
                                    }
                                    val cur = drill
                                    if (cur != null && cur.word == word) drill = cur.copy(saved = saved)
                                    else wordSaved = saved
                                }
                            }
                        }
                        val ctxSentence = request.contextSentence
                        if (activeDrill == null && ctxSentence != null) {
                            ShadowNeutralChip(
                                icon = Icons.chevronRight,
                                text = t("在原句中练"),
                                pal = pal,
                            ) {
                                stopAllActive()
                                baseMode = ShadowingPracticeMode.Phrase
                                items = listOf(ShadowingPracticeItem("ctx-0", ctxSentence))
                                fullText = ctxSentence
                                currentIndex = 0
                                lastPcm = null
                                errorHint = null
                            }
                        }
                    }
                } else {
                    val text = activeItem.text
                    val dense = (baseMode == ShadowingPracticeMode.Para && paraWhole) || text.length > 140
                    val isUnspaced = ShadowingTextSplitter.isUnspacedLanguage(effectiveLang, text)
                    if (blindListen && !peekRevealed && activeReport == null) {
                        Column(
                            modifier = Modifier
                                .fillMaxWidth()
                                .heightIn(min = 152.dp)
                                .clip(RoundedCornerShape(14.dp))
                                .background(pal.chipBg)
                                .border(0.5.dp, pal.hairline, RoundedCornerShape(14.dp))
                                .padding(20.dp),
                            horizontalAlignment = Alignment.CenterHorizontally,
                            verticalArrangement = Arrangement.spacedBy(12.dp, Alignment.CenterVertically),
                        ) {
                            Icon(Icons.ear, null, tint = pal.muted, modifier = Modifier.size(22.dp))
                            Text(t("盲听中 · 先听原句再开口跟读"), style = YY.font(13f), color = pal.secondary)
                            ShadowNeutralChip(icon = Icons.eye, text = t("查看原文"), pal = pal) { peekRevealed = true }
                        }
                    } else if (activeReport != null) {
                        if (isUnspaced) {
                            val diff = remember(activeReport, pal) {
                                buildAnnotatedString {
                                    activeReport.tokens.forEach { tok ->
                                        when (tok.kind) {
                                            ShadowTokenKind.MATCHED -> withStyle(SpanStyle(color = pal.ok)) { append(tok.expected) }
                                            ShadowTokenKind.MISSED -> withStyle(SpanStyle(color = pal.coral, textDecoration = TextDecoration.LineThrough)) {
                                                append(tok.expected)
                                            }
                                            ShadowTokenKind.SUBSTITUTED -> {
                                                withStyle(SpanStyle(color = pal.coral, textDecoration = TextDecoration.Underline)) {
                                                    append(tok.expected)
                                                }
                                                tok.heard?.takeIf { it.isNotBlank() }?.let { h ->
                                                    withStyle(SpanStyle(color = pal.muted, fontSize = 12.sp)) { append("($h)") }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                            Text(diff, fontFamily = YY.serif, fontSize = if (dense) 17.5.sp else 21.sp, lineHeight = if (dense) 29.sp else 34.sp)
                        } else {
                            val fontSize = if (dense) 17.sp else 20.5.sp
                            FlowRow(
                                horizontalArrangement = Arrangement.spacedBy(5.dp),
                                verticalArrangement = Arrangement.spacedBy(6.dp),
                            ) {
                                activeReport.tokens.forEach { tok ->
                                    val clean = ShadowingTextSplitter.cleanLookupToken(tok.expected)
                                    Row(
                                        verticalAlignment = Alignment.Bottom,
                                        modifier = Modifier
                                            .clip(RoundedCornerShape(4.dp))
                                            .clickable(enabled = clean.isNotEmpty()) { enterDrill(clean) }
                                            .padding(horizontal = 1.dp),
                                    ) {
                                        Text(
                                            text = tok.expected,
                                            fontFamily = YY.serif,
                                            fontSize = fontSize,
                                            color = if (tok.kind == ShadowTokenKind.MATCHED) pal.ok else pal.coral,
                                            textDecoration = when (tok.kind) {
                                                ShadowTokenKind.MATCHED -> TextDecoration.None
                                                ShadowTokenKind.MISSED -> TextDecoration.LineThrough
                                                ShadowTokenKind.SUBSTITUTED -> TextDecoration.Underline
                                            },
                                        )
                                        if (tok.kind == ShadowTokenKind.SUBSTITUTED) {
                                            tok.heard?.takeIf { it.isNotBlank() }?.let { h ->
                                                Text("($h)", style = YY.font(11.5f), color = pal.muted, modifier = Modifier.padding(start = 2.dp))
                                            }
                                        }
                                    }
                                }
                            }
                        }

                        // Score & coaching feedback
                        val pct = activeReport.accuracyPct.toInt()
                        val scoreColor = when {
                            pct >= 80 -> pal.ok
                            pct >= 60 -> pal.warn
                            else -> pal.coral
                        }
                        val issues = remember(activeReport) {
                            val seen = LinkedHashSet<String>()
                            buildList {
                                activeReport.tokens.filter { it.kind != ShadowTokenKind.MATCHED }.forEach { tok ->
                                    val label = ShadowingTextSplitter.cleanLookupToken(tok.expected).ifEmpty { tok.expected }
                                    val heard = tok.heard?.trim()?.takeIf { it.isNotEmpty() }
                                    val key = "${label.lowercase(Locale.US)}|${if (tok.kind == ShadowTokenKind.MISSED) "m" else heard.orEmpty()}"
                                    if (seen.add(key)) {
                                        add(ShadowingErrorChip(key, label, heard, tok.kind == ShadowTokenKind.MISSED || heard == null))
                                    }
                                }
                            }
                        }
                        HorizontalDivider(color = pal.hairline, thickness = 0.5.dp)
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                        ) {
                            Box(Modifier.size(6.dp).clip(CircleShape).background(scoreColor))
                            Text("$pct%", style = YY.font(14f, FontWeight.SemiBold, tnum = true), color = scoreColor)
                            activeReport.paceRatio?.let { pace ->
                                Text(String.format(Locale.US, "· %.2f×", pace), style = YY.font(12f, tnum = true), color = pal.secondary)
                            }
                            Text(
                                if (issues.isEmpty()) t("· 全句准确") else t("· %lld 处待纠正", issues.size.toLong()),
                                style = YY.font(12f, tnum = true),
                                color = pal.muted,
                                maxLines = 1,
                            )
                            if (activeReport.hesitationCount > 0u) {
                                Text(
                                    t("· 卡顿 %lld", activeReport.hesitationCount.toLong()),
                                    style = YY.font(12f, tnum = true),
                                    color = pal.muted,
                                    maxLines = 1,
                                )
                            }
                            Spacer(Modifier.weight(1f))
                            if (activePcm != null) {
                                ShadowNeutralChip(
                                    icon = if (playingMine) Icons.stop else Icons.play,
                                    text = if (playingMine) t("停止") else t("回听我的"),
                                    compact = true,
                                    pal = pal,
                                    onClick = ::togglePlayMine,
                                )
                            }
                        }
                        if (pct < 60) {
                            Column(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .clip(RoundedCornerShape(10.dp))
                                    .background(pal.coralSoft)
                                    .border(0.5.dp, pal.coralEdge, RoundedCornerShape(10.dp))
                                    .padding(horizontal = 12.dp, vertical = 10.dp),
                                verticalArrangement = Arrangement.spacedBy(8.dp),
                            ) {
                                Text(
                                    if (baseMode == ShadowingPracticeMode.Para && paraWhole) {
                                        t("整段偏差较多，可切「逐句练」或先慢听")
                                    } else {
                                        t("偏差较多，先慢放听一遍会更轻松")
                                    },
                                    style = YY.font(12f),
                                    color = pal.coral,
                                )
                                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                    if (baseMode == ShadowingPracticeMode.Para && paraWhole && items.size > 1) {
                                        Text(
                                            t("切逐句练"),
                                            style = YY.font(11.5f, FontWeight.SemiBold),
                                            color = pal.coral,
                                            modifier = Modifier
                                                .clip(CircleShape)
                                                .background(pal.surface)
                                                .border(0.75.dp, pal.coralEdge, CircleShape)
                                                .clickable {
                                                    stopAllActive()
                                                    paraWhole = false
                                                }
                                                .padding(horizontal = 10.dp, vertical = 5.dp),
                                        )
                                    }
                                    Text(
                                        t("0.75× 慢听"),
                                        style = YY.font(11.5f, FontWeight.SemiBold),
                                        color = pal.coral,
                                        modifier = Modifier
                                            .clip(CircleShape)
                                            .background(pal.surface)
                                            .border(0.75.dp, pal.coralEdge, CircleShape)
                                            .clickable {
                                                speed = 0.75f
                                                playOriginalAt(0.75f)
                                            }
                                            .padding(horizontal = 10.dp, vertical = 5.dp),
                                    )
                                }
                            }
                        }
                        if (issues.isNotEmpty()) {
                            Column(verticalArrangement = Arrangement.spacedBy(7.dp)) {
                                Row(Modifier.fillMaxWidth()) {
                                    Text(t("待纠正词"), style = YY.font(11f, FontWeight.Medium), color = pal.muted)
                                    Spacer(Modifier.weight(1f))
                                    Text(t("点一下可单独精练该词"), style = YY.font(11f), color = pal.muted)
                                }
                                FlowRow(
                                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                                    verticalArrangement = Arrangement.spacedBy(6.dp),
                                ) {
                                    issues.forEach { chip ->
                                        Row(
                                            modifier = Modifier
                                                .clip(CircleShape)
                                                .background(pal.chipBg)
                                                .border(0.6.dp, pal.hairline, CircleShape)
                                                .clickable(role = Role.Button) { enterDrill(chip.expected) }
                                                .padding(horizontal = 10.dp, vertical = 6.dp),
                                            verticalAlignment = Alignment.CenterVertically,
                                            horizontalArrangement = Arrangement.spacedBy(5.dp),
                                        ) {
                                            Box(Modifier.size(4.5.dp).clip(CircleShape).background(pal.coral))
                                            Text(chip.expected, style = YY.font(12f, FontWeight.Medium), color = pal.ink)
                                            Text(
                                                if (chip.missed) t("漏读") else "→ ${chip.heard.orEmpty()}",
                                                style = YY.font(11f),
                                                color = pal.muted,
                                            )
                                        }
                                    }
                                }
                            }
                        }
                        if (activeReport.extraWords.isNotEmpty()) {
                            Text(
                                t("多出/语气词：%@", activeReport.extraWords.joinToString("、")),
                                style = YY.font(11.5f),
                                color = pal.muted,
                            )
                        }
                    } else if (isUnspaced) {
                        Text(
                            text,
                            fontFamily = YY.serif,
                            fontSize = if (dense) 17.5.sp else 21.sp,
                            lineHeight = if (dense) 29.sp else 34.sp,
                            color = pal.ink,
                        )
                    } else {
                        val words = remember(text) { text.split(Regex("\\s+")).filter { it.isNotEmpty() } }
                        val fontSize = if (dense) 17.5.sp else 21.sp
                        FlowRow(
                            horizontalArrangement = Arrangement.spacedBy(5.dp),
                            verticalArrangement = Arrangement.spacedBy(6.dp),
                        ) {
                            words.forEach { w ->
                                val clean = ShadowingTextSplitter.cleanLookupToken(w)
                                Text(
                                    text = w,
                                    fontFamily = YY.serif,
                                    fontSize = fontSize,
                                    color = pal.ink,
                                    modifier = Modifier
                                        .clip(RoundedCornerShape(4.dp))
                                        .clickable(enabled = clean.isNotEmpty()) { enterDrill(clean) }
                                        .padding(horizontal = 1.dp),
                                )
                            }
                        }
                    }
                }
            }

            // Live status line
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .heightIn(min = 28.dp)
                    .padding(horizontal = 18.dp)
                    .padding(bottom = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(7.dp, Alignment.CenterHorizontally),
            ) {
                when {
                    analyzing -> {
                        CircularProgressIndicator(modifier = Modifier.size(12.dp), strokeWidth = 1.5.dp, color = pal.secondary)
                        Text(t("正在比对逐词发音与语速…"), style = YY.font(11.5f), color = pal.muted)
                    }
                    recording -> {
                        val weights = floatArrayOf(0.45f, 0.85f, 1.0f, 0.72f, 0.40f)
                        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(1.8.dp)) {
                            weights.forEach { w ->
                                Box(
                                    Modifier
                                        .width(2.dp)
                                        .height((3.5f + 9f * liveLevel * w).coerceIn(4f, 12f).dp)
                                        .clip(CircleShape)
                                        .background(pal.orbRec),
                                )
                            }
                        }
                        Text(
                            t("正在收音 · %@", PodcastFormat.clock(liveSeconds)),
                            style = YY.font(11.5f, FontWeight.Medium, tnum = true),
                            color = pal.secondary,
                        )
                    }
                    errorHint != null -> {
                        Box(Modifier.size(5.5.dp).clip(CircleShape).background(pal.coral))
                        Text(errorHint.orEmpty(), style = YY.font(11.5f), color = pal.secondary, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    }
                    activeReport == null -> {
                        Text(
                            if (isWordView) t("点单词或左侧按钮听读音，再点麦克风跟读") else t("点下方麦克风开口，或先听一遍原句"),
                            style = YY.font(11.5f),
                            color = pal.muted,
                            textAlign = TextAlign.Center,
                        )
                    }
                }
            }

            HorizontalDivider(color = pal.hairline, thickness = 0.5.dp)

            // Fixed thumb-zone bottom bar
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .background(pal.surface)
                    .padding(horizontal = 18.dp, vertical = 12.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(14.dp),
            ) {
                val prevEnabled = canStep && currentIndex > 0
                Box(
                    modifier = Modifier
                        .size(38.dp)
                        .alpha(if (canStep) 1f else 0f)
                        .clip(CircleShape)
                        .border(0.8.dp, pal.hairline, CircleShape)
                        .clickable(enabled = prevEnabled, role = Role.Button, onClickLabel = t("上一句")) {
                            jumpTo(currentIndex - 1)
                        },
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(Icons.chevronLeft, t("上一句"), tint = if (prevEnabled) pal.ink else pal.muted.copy(alpha = 0.45f), modifier = Modifier.size(14.dp))
                }

                Spacer(Modifier.weight(1f))

                Row(
                    modifier = Modifier
                        .height(42.dp)
                        .clip(CircleShape)
                        .background(pal.surface)
                        .border(0.9.dp, pal.hairline, CircleShape)
                        .clickable(enabled = !recording, role = Role.Button) {
                            if (playingOriginal) stopOriginal() else playOriginalAt(speed)
                        }
                        .padding(horizontal = 16.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    Icon(
                        if (playingOriginal) Icons.stop else Icons.speakerWave,
                        contentDescription = null,
                        tint = pal.ink,
                        modifier = Modifier.size(if (playingOriginal) 12.dp else 14.dp),
                    )
                    Text(
                        when {
                            playingOriginal -> t("停止播放")
                            isWordView -> t("听发音")
                            else -> t("听原句")
                        },
                        style = YY.font(13f, FontWeight.Medium),
                        color = pal.ink,
                    )
                }

                Box(
                    modifier = Modifier
                        .size(62.dp)
                        .semantics { contentDescription = if (recording) t("停止跟读") else t("开始跟读") }
                        .pressable(scale = 0.93f) {
                            if (analyzing) return@pressable
                            if (recording) {
                                finishRecord()
                            } else {
                                val granted = ContextCompat.checkSelfPermission(context, Manifest.permission.RECORD_AUDIO) ==
                                    PackageManager.PERMISSION_GRANTED
                                if (granted) startRecord() else permissionLauncher.launch(Manifest.permission.RECORD_AUDIO)
                            }
                        },
                    contentAlignment = Alignment.Center,
                ) {
                    if (recording) {
                        Box(
                            Modifier
                                .size(62.dp)
                                .clip(CircleShape)
                                .border(5.dp, pal.orbRec.copy(alpha = 0.22f), CircleShape),
                        )
                    }
                    Box(
                        modifier = Modifier
                            .size(54.dp)
                            .clip(CircleShape)
                            .background(if (recording) pal.orbRec else pal.orbFill)
                            .then(if (!recording) Modifier.border(0.85.dp, pal.orbEdge, CircleShape) else Modifier),
                        contentAlignment = Alignment.Center,
                    ) {
                        when {
                            analyzing -> CircularProgressIndicator(modifier = Modifier.size(18.dp), strokeWidth = 2.dp, color = pal.secondary)
                            recording -> Box(Modifier.size(16.dp).clip(RoundedCornerShape(4.dp)).background(Color.White))
                            else -> Icon(Icons.microphoneFill, null, tint = pal.ink, modifier = Modifier.size(20.dp))
                        }
                    }
                }

                Spacer(Modifier.weight(1f))

                val nextEnabled = canStep && currentIndex + 1 < items.size
                Box(
                    modifier = Modifier
                        .size(38.dp)
                        .alpha(if (canStep) 1f else 0f)
                        .clip(CircleShape)
                        .border(0.8.dp, pal.hairline, CircleShape)
                        .clickable(enabled = nextEnabled, role = Role.Button, onClickLabel = t("下一句")) {
                            jumpTo(currentIndex + 1)
                        },
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(Icons.chevronRight, t("下一句"), tint = if (nextEnabled) pal.ink else pal.muted.copy(alpha = 0.45f), modifier = Modifier.size(14.dp))
                }
            }
        }
    }
}

@Composable
private fun ShadowSegmentChip(
    text: String,
    selected: Boolean,
    pal: ShadowingColors,
    onClick: () -> Unit,
) {
    Box(
        modifier = Modifier
            .clip(CircleShape)
            .background(if (selected) pal.surface else Color.Transparent)
            .clickable(role = Role.Tab, onClick = onClick)
            .padding(horizontal = 11.dp, vertical = 5.dp),
    ) {
        Text(
            text,
            style = YY.font(11.5f, if (selected) FontWeight.SemiBold else FontWeight.Medium, tnum = true),
            color = if (selected) pal.ink else pal.secondary,
        )
    }
}

@Composable
private fun ShadowNeutralChip(
    icon: androidx.compose.ui.graphics.vector.ImageVector,
    text: String,
    pal: ShadowingColors,
    highlighted: Boolean = false,
    compact: Boolean = false,
    onClick: () -> Unit,
) {
    Row(
        modifier = Modifier
            .clip(CircleShape)
            .background(if (highlighted) pal.okSoft else pal.chipBg)
            .border(0.65.dp, if (highlighted) pal.okEdge else pal.hairline, CircleShape)
            .clickable(role = Role.Button, onClick = onClick)
            .padding(horizontal = if (compact) 9.dp else 11.dp, vertical = if (compact) 5.dp else 7.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(4.5.dp),
    ) {
        Icon(icon, null, tint = if (highlighted) pal.ok else pal.ink, modifier = Modifier.size(if (compact) 10.dp else 12.dp))
        Text(text, style = YY.font(if (compact) 11f else 12f, FontWeight.Medium), color = if (highlighted) pal.ok else pal.ink)
    }
}
