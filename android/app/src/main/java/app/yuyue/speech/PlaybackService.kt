package app.yuyue.speech

import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.LinearGradient
import android.graphics.Paint
import android.graphics.Shader
import android.graphics.Typeface
import android.os.Looper
import android.os.PowerManager
import android.text.Layout
import android.text.StaticLayout
import android.text.TextPaint
import androidx.core.content.ContextCompat
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import androidx.media3.common.PlaybackParameters
import androidx.media3.common.SimpleBasePlayer
import androidx.media3.common.util.UnstableApi
import androidx.media3.session.DefaultMediaNotificationProvider
import androidx.media3.session.LibraryResult
import androidx.media3.session.MediaLibraryService
import androidx.media3.session.MediaLibraryService.LibraryParams
import androidx.media3.session.MediaLibraryService.MediaLibrarySession
import androidx.media3.session.MediaSession
import androidx.media3.session.SessionError
import app.yuyue.AppActivity
import app.yuyue.R
import com.google.common.collect.ImmutableList
import com.google.common.util.concurrent.Futures
import com.google.common.util.concurrent.ListenableFuture
import java.io.ByteArrayOutputStream
import java.io.File
import kotlin.math.roundToInt
import kotlin.math.roundToLong
import androidx.media3.common.Player as Media3Player

/**
 * Pure formatting and timeline math for the Android media notification card (prototype D2):
 * - Bold title line: `书名 · 章节名` (deduplicated when chapter is empty or identical to book title)
 * - Second line: the sentence currently being read aloud (fallback: author -> book title)
 * - Seekbar duration/position: chapter timeline for Android 13+ squiggly progress bar & scrubbing
 */
internal object PlaybackNotificationFormatter {
    data class ChapterTimeline(val durationMs: Long, val positionMs: Long)

    fun formatHeaderTitle(bookTitle: String, chapterTitle: String?): String {
        val book = bookTitle.trim()
        val chapter = chapterTitle?.trim().orEmpty()
        return when {
            book.isNotEmpty() && chapter.isNotEmpty() && chapter != book -> "$book · $chapter"
            book.isNotEmpty() -> book
            else -> chapter
        }
    }

    fun formatSubtitle(line: String?, author: String?, fallback: String): String {
        val spoken = line?.trim()?.replace(WHITESPACE, " ")?.takeIf { it.isNotEmpty() }
        if (spoken != null) return spoken
        val by = author?.trim()?.takeIf { it.isNotEmpty() }
        if (by != null) return by
        return fallback.trim()
    }

    fun computeChapterTimeline(
        sectionDurationSec: Double,
        elapsedSec: Double,
        sentenceIndex: Int,
        sentenceCount: Int,
    ): ChapterTimeline {
        if (sectionDurationSec.isFinite() && sectionDurationSec > 0.0) {
            val durationMs = (sectionDurationSec * 1000.0).roundToLong().coerceAtLeast(1_000L)
            val safeElapsed = if (elapsedSec.isFinite() && elapsedSec > 0.0) elapsedSec else 0.0
            val positionMs = (safeElapsed * 1000.0).roundToLong().coerceIn(0L, durationMs)
            return ChapterTimeline(durationMs = durationMs, positionMs = positionMs)
        }
        if (sentenceCount > 0) {
            val durationMs = sentenceCount.toLong() * FALLBACK_SENTENCE_MS
            val clampedIdx = sentenceIndex.coerceIn(0, sentenceCount - 1)
            val positionMs = (clampedIdx.toLong() * FALLBACK_SENTENCE_MS).coerceIn(0L, durationMs)
            return ChapterTimeline(durationMs = durationMs, positionMs = positionMs)
        }
        return ChapterTimeline(durationMs = 0L, positionMs = 0L)
    }

    /** Maps a 0..1 chapter scrub fraction back to the sentence index using cumulative character offsets. */
    fun sentenceIndexForProgress(charPrefixes: IntArray, fraction: Double): Int? {
        val count = charPrefixes.size - 1
        if (count <= 0) return null
        val clamped = fraction.coerceIn(0.0, 1.0)
        val totalChars = charPrefixes[count]
        if (totalChars <= 0) {
            return ((count - 1) * clamped).roundToInt().coerceIn(0, count - 1)
        }
        if (clamped >= 0.999) return count - 1
        val targetChar = (totalChars * clamped).toInt().coerceIn(0, totalChars - 1)
        var lo = 0
        var hi = count - 1
        var best = 0
        while (lo <= hi) {
            val mid = (lo + hi) ushr 1
            if (charPrefixes[mid] <= targetChar) {
                best = mid
                lo = mid + 1
            } else {
                hi = mid - 1
            }
        }
        return best
    }

    private const val FALLBACK_SENTENCE_MS = 10_000L
    private val WHITESPACE = Regex("\\s+")
}

/**
 * Binder-safe cover artwork loader for Android media notifications and Android Auto.
 * Keeps covers within 512 px / 256 KB so high-resolution EPUB covers never hit Binder limits,
 * and synthesizes an editorial book cover for coverless books so Android 13+ SystemUI always
 * receives a rich background and dynamic Material You palette.
 */
internal object PlaybackArtwork {
    private val cache = android.util.LruCache<String, ByteArray>(12)
    private val fallbackPalettes = listOf(
        0xFF394D3F.toInt() to 0xFF233127.toInt(), // muted pine (matches D2)
        0xFF314159.toInt() to 0xFF1F2A3B.toInt(), // slate ink
        0xFF4F3E33.toInt() to 0xFF31261F.toInt(), // warm linen umber
        0xFF443A52.toInt() to 0xFF2B2435.toInt(), // muted wisteria
        0xFF4D4532.toInt() to 0xFF302B1E.toInt(), // pale ochre
        0xFF2F484B.toInt() to 0xFF1D2E30.toInt(), // deep sage teal
    )

    fun cached(coverPath: String?, bookTitle: String): ByteArray? =
        synchronized(cache) { cache.get(cacheKey(coverPath, bookTitle)) }

    fun loadBounded(coverPath: String?, bookTitle: String, author: String? = null): ByteArray? {
        val key = cacheKey(coverPath, bookTitle)
        synchronized(cache) { cache.get(key)?.let { return it } }
        val bytes = coverPath?.let { decodeBoundedFile(it) } ?: renderFallbackCover(bookTitle, author)
        if (bytes != null) {
            synchronized(cache) { cache.put(key, bytes) }
        }
        return bytes
    }

    private fun cacheKey(coverPath: String?, bookTitle: String): String =
        if (!coverPath.isNullOrBlank()) "f:$coverPath" else "t:$bookTitle"

    private fun decodeBoundedFile(path: String): ByteArray? = runCatching {
        val f = File(path)
        if (!f.isFile) return@runCatching null
        if (f.length() in 1..256_000L) return@runCatching f.readBytes()
        val opts = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeFile(path, opts)
        if (opts.outWidth <= 0 || opts.outHeight <= 0) return@runCatching null
        var sample = 1
        while (maxOf(opts.outWidth, opts.outHeight) / sample > 512) sample *= 2
        val bitmap = BitmapFactory.decodeFile(
            path,
            BitmapFactory.Options().apply { inSampleSize = sample },
        ) ?: return@runCatching null
        try {
            ByteArrayOutputStream().also {
                bitmap.compress(Bitmap.CompressFormat.JPEG, 82, it)
            }.toByteArray().takeIf { it.isNotEmpty() }
        } finally {
            bitmap.recycle()
        }
    }.getOrNull()

    private fun renderFallbackCover(bookTitle: String, author: String?): ByteArray? = runCatching {
        val width = 360
        val height = 540
        val bmp = Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888)
        try {
            val canvas = Canvas(bmp)
            val (topColor, bottomColor) = fallbackPalettes[toneIndex(bookTitle)]
            val bgPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
                shader = LinearGradient(0f, 0f, width.toFloat(), height.toFloat(), topColor, bottomColor, Shader.TileMode.CLAMP)
            }
            canvas.drawRect(0f, 0f, width.toFloat(), height.toFloat(), bgPaint)

            // Subtle book spine shading on the left edge.
            val spinePaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
                shader = LinearGradient(0f, 0f, 28f, 0f, 0x38000000, 0x00000000, Shader.TileMode.CLAMP)
            }
            canvas.drawRect(0f, 0f, 28f, height.toFloat(), spinePaint)

            val cleanTitle = bookTitle.trim()
            if (cleanTitle.isNotEmpty()) {
                val titlePaint = TextPaint(Paint.ANTI_ALIAS_FLAG).apply {
                    color = 0xE8F4F2EC.toInt()
                    textSize = 34f
                    typeface = Typeface.create(Typeface.SERIF, Typeface.BOLD)
                }
                val textWidth = width - 96
                val layout = StaticLayout.Builder
                    .obtain(cleanTitle, 0, cleanTitle.length, titlePaint, textWidth)
                    .setAlignment(Layout.Alignment.ALIGN_NORMAL)
                    .setMaxLines(3)
                    .setLineSpacing(6f, 1.15f)
                    .build()
                canvas.save()
                canvas.translate(56f, 92f)
                layout.draw(canvas)
                canvas.restore()

                val cleanAuthor = author?.trim().orEmpty()
                if (cleanAuthor.isNotEmpty()) {
                    val authorPaint = TextPaint(Paint.ANTI_ALIAS_FLAG).apply {
                        color = 0xA8F4F2EC.toInt()
                        textSize = 20f
                        typeface = Typeface.create(Typeface.SERIF, Typeface.NORMAL)
                    }
                    canvas.drawText(cleanAuthor.take(24), 56f, 92f + layout.height + 34f, authorPaint)
                }
            }
            ByteArrayOutputStream().also {
                bmp.compress(Bitmap.CompressFormat.JPEG, 84, it)
            }.toByteArray().takeIf { it.isNotEmpty() }
        } finally {
            bmp.recycle()
        }
    }.getOrNull()

    private fun toneIndex(title: String): Int {
        var hash = 5381UL
        for (byte in title.toByteArray(Charsets.UTF_8)) {
            hash = ((hash shl 5) + hash) + byte.toUByte().toULong()
        }
        return (hash % fallbackPalettes.size.toULong()).toInt()
    }
}

/**
 * 通知栏、锁屏、耳机: the book being read aloud as one media item whose bold title is
 * `书名 · 章节名` and whose subtitle is the sentence being read. Play and pause go to the player;
 * next and previous move by one sentence, and scrubbing the progress bar jumps inside the chapter.
 */
@UnstableApi
object Session {
    /** The player the notification and the car control now. */
    var current: Player? = null
        private set
    val player: SessionPlayer by lazy { SessionPlayer() }

    /** This player is the one the notification controls now. */
    fun claim(p: Player) {
        val prev = current
        val prevAudio = audio
        val prevPodcast = podcast
        val switched = prevAudio != null || prevPodcast != null
        current = p
        audio = null
        podcast = null
        if (prev !== p) prev?.stop()
        prevAudio?.pause()
        prevPodcast?.pause()
        app.yuyue.YuyueApp.instance.library.stopOtherShelfPlayback(p.detail.summary.id)
        if (switched) onPlayerChanged?.invoke()
        player.refresh()
        p.startService()
    }

    fun release(p: Player) {
        if (current === p) {
            current = null
            player.refresh()
            stopServiceIfIdle()
        }
    }

    fun update() = player.refresh()
    fun updateLine() = player.refresh()

    /** Pauses any active playback (TTS, audiobook, podcast) before playing a voice preview. */
    fun pauseActivePlayback() {
        current?.pause()
        audio?.pause()
        podcast?.pause()
    }

    /** 有声书: its own ExoPlayer goes to the notification instead of the sentence player. */
    var audio: AudiobookPlayer? = null
        private set
    /** 播客 / 书房电台: its sessionPlayer goes to the notification and lock screen. */
    var podcast: app.yuyue.podcast.PodcastHub? = null
        private set
    /** Set while the service runs, to hand the session the player that's playing. */
    internal var onPlayerChanged: (() -> Unit)? = null
    internal var onStopService: (() -> Unit)? = null
    @Volatile
    internal var isServiceRunning: Boolean = false
    @Volatile
    internal var isServiceStopping: Boolean = false

    internal val hasOwner: Boolean get() = current != null || audio != null || podcast != null

    private fun stopServiceIfIdle() {
        if (!hasOwner) onStopService?.invoke()
    }

    fun claimAudio(p: AudiobookPlayer) {
        val prev = current
        val prevAudio = audio
        val prevPodcast = podcast
        current = null
        podcast = null
        audio = p
        prev?.stop()
        prevPodcast?.pause()
        if (prevAudio !== p) prevAudio?.pause()
        app.yuyue.YuyueApp.instance.library.stopOtherShelfPlayback(p.bookID)
        onPlayerChanged?.invoke()
        p.startService()
    }

    fun releaseAudio(p: AudiobookPlayer) {
        if (audio !== p) return
        audio = null
        onPlayerChanged?.invoke()
        stopServiceIfIdle()
    }

    fun claimPodcast(hub: app.yuyue.podcast.PodcastHub) {
        val prev = current
        val prevAudio = audio
        val prevPodcast = podcast
        current = null
        audio = null
        podcast = hub
        prev?.stop()
        prevAudio?.pause()
        if (prevPodcast !== hub) prevPodcast?.pause()
        onPlayerChanged?.invoke()
        runCatching { PlaybackService.start(app.yuyue.YuyueApp.instance) }.onFailure { hub.startService() }
    }

    fun releasePodcast(hub: app.yuyue.podcast.PodcastHub) {
        if (podcast !== hub) return
        podcast = null
        onPlayerChanged?.invoke()
        stopServiceIfIdle()
    }

    /** What the session should hold now. */
    val sessionPlayer: Media3Player get() = podcast?.sessionPlayer ?: audio?.sessionPlayer ?: player

    class SessionPlayer : SimpleBasePlayer(Looper.getMainLooper()) {
        private var artBook: String? = null
        private var art: ByteArray? = null
        private val artExecutor = java.util.concurrent.Executors.newSingleThreadExecutor()
        private val mainHandler = android.os.Handler(Looper.getMainLooper())

        fun refresh() = invalidateState()

        override fun getState(): State {
            val p = current
            val commands = Media3Player.Commands.Builder().addAll(
                COMMAND_PLAY_PAUSE,
                COMMAND_STOP,
                COMMAND_SEEK_IN_CURRENT_MEDIA_ITEM,
                COMMAND_SEEK_TO_NEXT,
                COMMAND_SEEK_TO_PREVIOUS,
                COMMAND_SEEK_TO_NEXT_MEDIA_ITEM,
                COMMAND_SEEK_TO_PREVIOUS_MEDIA_ITEM,
                COMMAND_GET_CURRENT_MEDIA_ITEM,
                COMMAND_GET_METADATA,
                COMMAND_GET_TIMELINE,
                // Android Auto picks a book to hear.
                COMMAND_SET_MEDIA_ITEM,
                COMMAND_CHANGE_MEDIA_ITEMS,
                COMMAND_PREPARE,
            ).build()
            val builder = State.Builder().setAvailableCommands(commands)
            if (p == null || p.state == Player.State.Stopped) {
                return builder
                    .setPlaybackState(STATE_IDLE)
                    .setPlayWhenReady(false, PLAY_WHEN_READY_CHANGE_REASON_USER_REQUEST)
                    .build()
            }
            val book = p.detail.summary
            if (artBook != book.id) {
                artBook = book.id
                val path = book.coverPath
                val cached = PlaybackArtwork.cached(path, book.title)
                art = cached
                if (cached == null) {
                    val targetBookId = book.id
                    val targetTitle = book.title
                    val targetAuthor = book.authors.firstOrNull()
                    artExecutor.execute {
                        val bytes = PlaybackArtwork.loadBounded(path, targetTitle, targetAuthor) ?: return@execute
                        mainHandler.post {
                            if (artBook == targetBookId) {
                                art = bytes
                                invalidateState()
                            }
                        }
                    }
                }
            }
            val headerTitle = PlaybackNotificationFormatter.formatHeaderTitle(book.title, p.sectionTitle)
            val subtitleLine = PlaybackNotificationFormatter.formatSubtitle(
                line = p.line,
                author = book.authors.firstOrNull(),
                fallback = book.title,
            )
            val meta = MediaMetadata.Builder()
                .setTitle(headerTitle)
                .setDisplayTitle(headerTitle)
                .setArtist(subtitleLine)
                .setSubtitle(subtitleLine)
                .setAlbumTitle(book.title)
                .setMediaType(MediaMetadata.MEDIA_TYPE_AUDIO_BOOK_CHAPTER)
                .apply { art?.let { setArtworkData(it, MediaMetadata.PICTURE_TYPE_FRONT_COVER) } }
                .build()
            val timeline = PlaybackNotificationFormatter.computeChapterTimeline(
                sectionDurationSec = p.sectionDurationSeconds,
                elapsedSec = p.sectionElapsedSeconds(p.currentHeardSecondsForSession()),
                sentenceIndex = p.spot?.sentence ?: 0,
                sentenceCount = p.sentenceCount,
            )
            val durationUs = if (timeline.durationMs > 0L) timeline.durationMs * 1_000L else C.TIME_UNSET
            val item = MediaItemData.Builder(book.id)
                .setMediaItem(MediaItem.Builder().setMediaId(book.id).setMediaMetadata(meta).build())
                .setMediaMetadata(meta)
                .setDurationUs(durationUs)
                .setIsSeekable(timeline.durationMs > 0L)
                .build()
            val activePlay = p.state == Player.State.Playing || p.state == Player.State.Loading
            // Keep STATE_READY once a sentence is mounted so Android 13+ SystemUI's squiggly
            // progress bar stays smooth across short inter-sentence synthesis gaps.
            val playbackState = if (p.state == Player.State.Loading && p.line == null) STATE_BUFFERING else STATE_READY
            return builder
                .setPlaylist(listOf(item))
                .setCurrentMediaItemIndex(0)
                .setContentPositionMs(timeline.positionMs)
                // `sectionDurationSeconds` is already rate-adjusted wall-clock time, so 1x advances 1:1 with the reader clock.
                .setPlaybackParameters(PlaybackParameters.DEFAULT)
                .setPlaybackState(playbackState)
                .setPlayWhenReady(activePlay, PLAY_WHEN_READY_CHANGE_REASON_USER_REQUEST)
                .build()
        }

        override fun handleSetPlayWhenReady(playWhenReady: Boolean): ListenableFuture<*> {
            // Any key while the timer fades out: 10 minutes more instead.
            current?.let {
                if (it.fading) it.extendSleep()
                else it.handleControl(if (playWhenReady) uniffi.yuyue_core.StepControlInput.PLAY else uniffi.yuyue_core.StepControlInput.PAUSE)
            }
            return Futures.immediateVoidFuture()
        }

        override fun handleSeek(mediaItemIndex: Int, positionMs: Long, seekCommand: Int): ListenableFuture<*> {
            val p = current ?: return Futures.immediateVoidFuture()
            if (p.fading) {
                p.extendSleep()
                return Futures.immediateVoidFuture()
            }
            when (seekCommand) {
                COMMAND_SEEK_TO_NEXT, COMMAND_SEEK_TO_NEXT_MEDIA_ITEM ->
                    p.handleControl(uniffi.yuyue_core.StepControlInput.MEDIA_NEXT)
                COMMAND_SEEK_TO_PREVIOUS, COMMAND_SEEK_TO_PREVIOUS_MEDIA_ITEM ->
                    p.handleControl(uniffi.yuyue_core.StepControlInput.MEDIA_PREVIOUS)
                else -> if (positionMs >= 0L) {
                    val timeline = PlaybackNotificationFormatter.computeChapterTimeline(
                        sectionDurationSec = p.sectionDurationSeconds,
                        elapsedSec = 0.0,
                        sentenceIndex = p.spot?.sentence ?: 0,
                        sentenceCount = p.sentenceCount,
                    )
                    if (timeline.durationMs > 0L) {
                        p.seekToChapterProgress(positionMs.toDouble() / timeline.durationMs.toDouble())
                    }
                }
            }
            return Futures.immediateVoidFuture()
        }

        override fun handleSetMediaItems(mediaItems: MutableList<MediaItem>, startIndex: Int, startPositionMs: Long): ListenableFuture<*> {
            mediaItems.getOrNull(maxOf(0, startIndex))?.mediaId?.takeIf { it != CarListening.ROOT }?.let(CarListening::play)
            return Futures.immediateVoidFuture()
        }

        override fun handlePrepare(): ListenableFuture<*> = Futures.immediateVoidFuture()

        override fun handleStop(): ListenableFuture<*> {
            current?.stop()
            return Futures.immediateVoidFuture()
        }
    }
}

/** Keeps the voice going with the screen off and puts it in the notification; in a car, lists
 *  the books being read (Android Auto). */
@UnstableApi
class PlaybackService : MediaLibraryService() {
    private var session: MediaLibrarySession? = null
    private lateinit var playbackWakeLock: PowerManager.WakeLock
    private val playbackListener = object : Media3Player.Listener {
        override fun onEvents(player: Media3Player, events: Media3Player.Events) {
            if (player === session?.player) updatePlaybackWakeLock(player)
        }
    }

    override fun onCreate() {
        super.onCreate()
        setMediaNotificationProvider(
            DefaultMediaNotificationProvider.Builder(this)
                .setChannelId(CHANNEL_ID)
                .setChannelName(R.string.playback_notification_channel)
                .build()
                .apply { setSmallIcon(R.drawable.ic_notif_playback) },
        )
        val power = getSystemService(POWER_SERVICE) as PowerManager
        playbackWakeLock = power.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "$packageName:Playback")
        val open = PendingIntent.getActivity(
            this,
            0,
            Intent(this, AppActivity::class.java)
                .setAction(ACTION_OPEN_NOW_PLAYING)
                .addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        session = MediaLibrarySession.Builder(this, Session.sessionPlayer, Library()).setSessionActivity(open).build().also {
            // Started by the player, not by a controller: the notification needs the session added.
            addSession(it)
        }
        Session.sessionPlayer.addListener(playbackListener)
        updatePlaybackWakeLock(Session.sessionPlayer)
        Session.onPlayerChanged = {
            session?.let {
                val player = Session.sessionPlayer
                if (it.player !== player) {
                    it.player.removeListener(playbackListener)
                    it.player = player
                    player.addListener(playbackListener)
                    updatePlaybackWakeLock(player)
                }
            }
        }
        Session.onStopService = {
            Session.isServiceStopping = true
            stopSelf()
        }
        Session.isServiceStopping = false
        Session.isServiceRunning = true
    }

    private fun updatePlaybackWakeLock(player: Media3Player) {
        // Keep the CPU awake through buffering and synthesis without keeping the screen on.
        val playing = player.playWhenReady &&
            (player.playbackState == Media3Player.STATE_READY || player.playbackState == Media3Player.STATE_BUFFERING) &&
            player.playbackSuppressionReason == Media3Player.PLAYBACK_SUPPRESSION_REASON_NONE
        if (playing && !playbackWakeLock.isHeld) playbackWakeLock.acquire()
        if (!playing && playbackWakeLock.isHeld) playbackWakeLock.release()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (Session.hasOwner) Session.isServiceStopping = false
        val result = super.onStartCommand(intent, flags, startId)
        if (intent?.action == null && !Session.hasOwner) {
            Session.isServiceStopping = true
            stopSelf(startId)
        }
        return result
    }

    override fun onGetSession(controllerInfo: MediaSession.ControllerInfo): MediaLibrarySession? = session

    /** The car's list: one folder of books. */
    private class Library : MediaLibrarySession.Callback {
        override fun onGetLibraryRoot(session: MediaLibrarySession, browser: MediaSession.ControllerInfo, params: LibraryParams?): ListenableFuture<LibraryResult<MediaItem>> =
            Futures.immediateFuture(LibraryResult.ofItem(CarListening.root(), params))

        override fun onGetChildren(
            session: MediaLibrarySession, browser: MediaSession.ControllerInfo, parentId: String, page: Int, pageSize: Int, params: LibraryParams?,
        ): ListenableFuture<LibraryResult<ImmutableList<MediaItem>>> {
            val items = if (parentId == CarListening.ROOT) CarListening.books().map(CarListening::item) else emptyList()
            return Futures.immediateFuture(LibraryResult.ofItemList(ImmutableList.copyOf(items), params))
        }

        override fun onGetItem(session: MediaLibrarySession, browser: MediaSession.ControllerInfo, mediaId: String): ListenableFuture<LibraryResult<MediaItem>> {
            val book = CarListening.books().firstOrNull { it.id == mediaId } ?: return Futures.immediateFuture(LibraryResult.ofError(SessionError.ERROR_BAD_VALUE))
            return Futures.immediateFuture(LibraryResult.ofItem(CarListening.item(book), null))
        }

        // The ids a car sends back are ours; the session player takes them as they are.
        override fun onAddMediaItems(session: MediaSession, controller: MediaSession.ControllerInfo, mediaItems: MutableList<MediaItem>): ListenableFuture<MutableList<MediaItem>> =
            Futures.immediateFuture(mediaItems)
    }

    override fun onTaskRemoved(rootIntent: Intent?) {
        // Swiped away while paused: nothing left to keep going.
        if (!Session.sessionPlayer.playWhenReady) {
            Session.isServiceStopping = true
            stopSelf()
        }
    }

    override fun onDestroy() {
        Session.isServiceRunning = false
        Session.isServiceStopping = false
        Session.onStopService = null
        Session.onPlayerChanged = null
        session?.player?.removeListener(playbackListener)
        if (playbackWakeLock.isHeld) playbackWakeLock.release()
        session?.release()
        session = null
        super.onDestroy()
    }

    companion object {
        const val CHANNEL_ID = "yuyue_playback"
        const val ACTION_OPEN_NOW_PLAYING = "app.yuyue.action.OPEN_NOW_PLAYING"

        /** Starts PlaybackService safely from either foreground or background (API 26+). */
        fun start(context: Context) {
            if (Session.isServiceRunning && !Session.isServiceStopping) return
            val appCtx = context.applicationContext
            val intent = Intent(appCtx, PlaybackService::class.java)
            try {
                appCtx.startService(intent)
            } catch (_: IllegalStateException) {
                runCatching { ContextCompat.startForegroundService(appCtx, intent) }
            } catch (_: Throwable) {
            }
        }
    }
}
