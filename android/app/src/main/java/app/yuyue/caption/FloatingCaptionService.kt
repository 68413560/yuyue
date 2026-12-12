package app.yuyue.caption

import android.annotation.SuppressLint
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Intent
import android.content.pm.ServiceInfo
import android.content.res.Configuration
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Color
import android.graphics.Outline
import android.graphics.PixelFormat
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.text.TextUtils
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ContextThemeWrapper
import android.view.ViewOutlineProvider
import android.widget.PopupMenu
import android.view.WindowManager
import android.view.animation.AccelerateDecelerateInterpolator
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.FrameLayout
import android.widget.GridLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.TextView
import androidx.core.app.ServiceCompat
import app.yuyue.R
import app.yuyue.t
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import org.json.JSONObject
import uniffi.yuyue_core.CaptionDoubleClickAction
import uniffi.yuyue_core.CaptionStyleId
import java.io.File
import java.util.Locale
import kotlin.math.abs
import kotlin.math.roundToInt

/**
 * System-wide floating Desktop Book-Lyrics overlay (`TYPE_APPLICATION_OVERLAY`) for Android.
 *
 * Renders the cross-platform flippable matte hardcover card (`#FFFFFF` light / `#16171A` dark)
 * with a blind-deboss spine crease, recessed paper fore-edge, tap-to-flip back utility face
 * (摘录 / 穿透 / 原书 / 样式), single-ink reading rule, dedicated vertical `竖笺` (`margin`)
 * side card layout, 1:1 logical-dp drag + core `captionClampFrame` magnetic snap, and click-through lock.
 */
class FloatingCaptionService : Service() {
    companion object {
        const val ACTION_SHOW = "app.yuyue.caption.SHOW"
        const val ACTION_HIDE = "app.yuyue.caption.HIDE"
        const val ACTION_UNLOCK = "app.yuyue.caption.UNLOCK"
        const val ACTION_MARK_HEARD = "app.yuyue.caption.MARK_HEARD"
        private const val CHANNEL_ID = "yuyue_floating_caption"
        private const val NOTIF_ID = 42081
        private const val INSET_TOP_DP = 32.0
        private const val INSET_BOTTOM_DP = 48.0
    }

    private var windowManager: WindowManager? = null
    private var rootFrame: FrameLayout? = null
    private var cardContainer: FrameLayout? = null
    private var webView: WebView? = null
    private var windowParams: WindowManager.LayoutParams? = null
    private var webLoaded = false
    private var builtVertical: Boolean? = null
    private var builtShowCover: Boolean? = null
    private var builtBackdrop: CaptionBackdropPreset? = null
    private var coverFlipped = false
    private var controlsVisible = false
    private var loadedCoverPath: String? = null
    private var loadedCoverBitmap: Bitmap? = null
    private var coverDecodeGen = 0
    private var foregroundStarted = false
    private val ioScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    // Bound dynamic chrome views
    private val chromeViews = mutableListOf<View>()
    private var frontFaceView: View? = null
    private var backFaceView: View? = null
    private var flipStageView: View? = null
    private var coverImageView: ImageView? = null
    private var coverFallbackTitle: TextView? = null
    private var coverFallbackBg: GradientDrawable? = null
    private var coverInsetFrame: GradientDrawable? = null
    private var kickerText: TextView? = null
    private var timeText: TextView? = null
    private var playBtn: TextView? = null
    private var speedBtn: TextView? = null
    private var pauseFaded = false
    private var progressTrack: FrameLayout? = null
    private var progressFill: View? = null
    private var verticalHeaderCover: View? = null
    private var verticalHeaderTools: View? = null

    private val mainHandler = Handler(Looper.getMainLooper())
    private val hideControlsRunnable = Runnable {
        if (controlsVisible && !coverFlipped) {
            controlsVisible = false
            applyChromeVisibility()
        }
    }
    private val singleTapRunnable = Runnable {
        if (!CaptionManager.locked) {
            setControlsVisible(!controlsVisible)
        }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_HIDE -> {
                closeOverlay()
                return START_NOT_STICKY
            }
            ACTION_UNLOCK -> {
                CaptionManager.updateLocked(false)
                updateNotification()
                return START_STICKY
            }
            ACTION_MARK_HEARD -> {
                CaptionManager.onMarkHeard?.invoke()
                return START_STICKY
            }
            else -> {
                // Promote immediately so Android 8+ startForegroundService never times out.
                ensureForegroundNotification()
                if (!CaptionManager.canDrawOverlays(this)) {
                    closeOverlay()
                    return START_NOT_STICKY
                }
                ensureOverlay()
                attachEngineCallbacks()
                refreshNativeCardChrome()
                pushFullState(animateLine = false)
                updateNotification()
                return START_STICKY
            }
        }
    }

    override fun onDestroy() {
        ioScope.cancel()
        mainHandler.removeCallbacksAndMessages(null)
        detachEngineCallbacks()
        CaptionManager.markOverlayStopped()
        removeOverlay()
        if (foregroundStarted) {
            foregroundStarted = false
            runCatching { ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE) }
        }
        super.onDestroy()
    }

    private fun attachEngineCallbacks() {
        CaptionManager.onStateChanged = { animateLine ->
            mainHandler.post {
                val isVert = CaptionManager.styleInfo(CaptionManager.settings.style).isVertical
                if (builtVertical != isVert || builtShowCover != CaptionManager.showCover || builtBackdrop != CaptionManager.backdrop) {
                    rebuildCardLayout(isVert)
                }
                syncOverlaySizeAndPosition(snap = false)
                refreshNativeCardChrome()
                pushFullState(animateLine)
                applyPauseFade()
                updateNotification()
            }
        }
        CaptionManager.onProgressChanged = { p ->
            mainHandler.post {
                updateProgressBar(p)
                if (webLoaded) {
                    webView?.evaluateJavascript(
                        String.format(Locale.US, "window.yyCaption&&window.yyCaption.setProgress(%.4f);", p),
                        null,
                    )
                }
            }
        }
        CaptionManager.onLockChanged = { locked ->
            mainHandler.post {
                if (locked) {
                    if (coverFlipped) {
                        coverFlipped = false
                        applyFlipVisibility(animated = false)
                    }
                    controlsVisible = false
                    mainHandler.removeCallbacks(hideControlsRunnable)
                    applyChromeVisibility()
                }
                applyLockFlag(locked)
                updateNotification()
            }
        }
    }

    private fun detachEngineCallbacks() {
        CaptionManager.onStateChanged = null
        CaptionManager.onProgressChanged = null
        CaptionManager.onLockChanged = null
    }

    private fun dp(value: Float): Int = (value * resources.displayMetrics.density).toInt().coerceAtLeast(1)

    private fun isDarkUi(): Boolean =
        (resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK) == Configuration.UI_MODE_NIGHT_YES

    private data class BackdropPalette(
        val darkSurface: Boolean,
        val fill: Int,
        val border: Int,
        val ink: Int,
        val muted: Int,
        val pillBg: Int,
        val hairline: Int,
        val accent: Int,
    )

    private fun resolveBackdrop(active: Boolean): BackdropPalette {
        val base = CaptionManager.backdropOpacity.coerceIn(0.45, 0.96)
        val op = (if (active) base + 0.12 else base).coerceIn(0.45, 0.96)
        val a = (op * 255.0).roundToInt().coerceIn(0, 255)
        val sysDark = isDarkUi()
        return when (CaptionManager.backdrop) {
            CaptionBackdropPreset.OBSIDIAN -> BackdropPalette(
                darkSurface = true,
                fill = Color.argb(a, 18, 20, 26),
                border = Color.argb(if (active) 44 else 28, 255, 255, 255),
                ink = Color.rgb(248, 250, 252),
                muted = Color.argb(168, 244, 244, 245),
                pillBg = Color.argb(36, 255, 255, 255),
                hairline = Color.argb(40, 255, 255, 255),
                accent = Color.rgb(243, 201, 105),
            )
            CaptionBackdropPreset.PAPER -> BackdropPalette(
                darkSurface = false,
                fill = Color.argb(a, 248, 243, 233),
                border = Color.argb(if (active) 62 else 38, 124, 90, 56),
                ink = Color.rgb(38, 32, 25),
                muted = Color.argb(158, 58, 47, 36),
                pillBg = Color.argb(22, 58, 47, 36),
                hairline = Color.argb(34, 124, 90, 56),
                accent = Color.rgb(140, 94, 52),
            )
            CaptionBackdropPreset.PINE -> BackdropPalette(
                darkSurface = true,
                fill = Color.argb(a, 21, 35, 29),
                border = Color.argb(if (active) 56 else 36, 214, 236, 224),
                ink = Color.rgb(241, 240, 232),
                muted = Color.argb(168, 226, 232, 224),
                pillBg = Color.argb(34, 214, 236, 224),
                hairline = Color.argb(40, 214, 236, 224),
                accent = Color.rgb(110, 231, 183),
            )
            CaptionBackdropPreset.INDIGO -> BackdropPalette(
                darkSurface = true,
                fill = Color.argb(a, 22, 31, 47),
                border = Color.argb(if (active) 56 else 36, 186, 216, 255),
                ink = Color.rgb(238, 245, 255),
                muted = Color.argb(168, 206, 222, 245),
                pillBg = Color.argb(34, 186, 216, 255),
                hairline = Color.argb(40, 186, 216, 255),
                accent = Color.rgb(125, 211, 252),
            )
            CaptionBackdropPreset.FROST -> if (sysDark) {
                BackdropPalette(
                    darkSurface = true,
                    fill = Color.argb(a, 26, 28, 35),
                    border = Color.argb(if (active) 44 else 28, 255, 255, 255),
                    ink = Color.rgb(244, 244, 245),
                    muted = Color.argb(168, 244, 244, 245),
                    pillBg = Color.argb(36, 255, 255, 255),
                    hairline = Color.argb(40, 255, 255, 255),
                    accent = Color.rgb(92, 232, 167),
                )
            } else {
                BackdropPalette(
                    darkSurface = false,
                    fill = Color.argb(a, 246, 246, 249),
                    border = Color.argb(if (active) 34 else 21, 24, 24, 27),
                    ink = Color.rgb(20, 23, 31),
                    muted = Color.argb(158, 30, 31, 34),
                    pillBg = Color.argb(22, 24, 24, 27),
                    hairline = Color.argb(28, 24, 24, 27),
                    accent = Color.rgb(5, 150, 105),
                )
            }
        }
    }

    @SuppressLint("SetJavaScriptEnabled")
    private fun ensureOverlay() {
        if (rootFrame != null) return
        val wm = getSystemService(WINDOW_SERVICE) as WindowManager
        windowManager = wm

        val wv = WebView(this).apply {
            setBackgroundColor(Color.TRANSPARENT)
            setLayerType(View.LAYER_TYPE_HARDWARE, null)
            settings.javaScriptEnabled = true
            settings.domStorageEnabled = false
            settings.allowFileAccess = true
            webViewClient = object : WebViewClient() {
                override fun onPageFinished(view: WebView?, url: String?) {
                    webLoaded = true
                    pushFullState(animateLine = false)
                }
            }
            loadUrl("file:///android_asset/caption.html")
        }
        webView = wv

        val root = FrameLayout(this).apply {
            setBackgroundColor(Color.TRANSPARENT)
            clipChildren = false
            clipToPadding = false
            val pad = dp(8f)
            setPadding(pad, dp(4f), pad, dp(12f))
        }
        val card = FrameLayout(this).apply {
            elevation = dp(4f).toFloat()
            outlineProvider = object : ViewOutlineProvider() {
                override fun getOutline(view: View, outline: Outline) {
                    outline.setRoundRect(0, 0, view.width, view.height, dp(20f).toFloat())
                }
            }
            clipToOutline = true
        }
        root.addView(card, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))
        attachDragTouchListener(card)

        rootFrame = root
        cardContainer = card
        rebuildCardLayout(CaptionManager.styleInfo(CaptionManager.settings.style).isVertical)

        val type = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY
        } else {
            @Suppress("DEPRECATION")
            WindowManager.LayoutParams.TYPE_PHONE
        }
        val baseFlags = WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE or
            WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN or
            (if (CaptionManager.locked) WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE else 0)

        val frame = computeClampedFrame(snap = false)
        val lp = WindowManager.LayoutParams(
            frame.width.toInt(),
            frame.height.toInt(),
            type,
            baseFlags,
            PixelFormat.TRANSLUCENT,
        ).apply {
            gravity = Gravity.TOP or Gravity.START
            x = frame.left.toInt()
            y = frame.top.toInt()
        }
        wm.addView(root, lp)
        windowParams = lp
    }

    private fun rebuildCardLayout(vertical: Boolean) {
        val card = cardContainer ?: return
        val wv = webView ?: return
        (wv.parent as? FrameLayout)?.removeView(wv)
        card.removeAllViews()
        chromeViews.clear()
        builtVertical = vertical
        val showCover = CaptionManager.showCover
        builtShowCover = showCover
        builtBackdrop = CaptionManager.backdrop
        coverFlipped = false

        val pal = resolveBackdrop(active = controlsVisible || coverFlipped)
        val dark = pal.darkSurface
        val borderCol = pal.border
        val ink = pal.ink
        val muted = pal.muted
        val pillBg = pal.pillBg
        val hairlineCol = pal.hairline
        val backBg = if (dark) Color.rgb(30, 32, 37) else Color.rgb(246, 246, 247)
        val tileBg = if (dark) Color.rgb(22, 23, 26) else Color.WHITE

        val webHost = FrameLayout(this)
        webHost.addView(wv, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))
        val shield = View(this).apply { setBackgroundColor(Color.TRANSPARENT) }
        attachDragTouchListener(shield)
        webHost.addView(shield, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))

        if (vertical) {
            frontFaceView = null
            backFaceView = null
            flipStageView = null
            progressTrack = null
            progressFill = null

            val col = LinearLayout(this).apply {
                orientation = LinearLayout.VERTICAL
                setPadding(dp(if (showCover) 12f else 8f), dp(10f), dp(if (showCover) 12f else 8f), dp(10f))
            }

            if (showCover) {
                val headerWrap = FrameLayout(this)
                val coverRow = LinearLayout(this).apply {
                    orientation = LinearLayout.HORIZONTAL
                    gravity = Gravity.CENTER_VERTICAL
                }
                val miniBook = buildCoverArtView(widthDp = 30f, heightDp = 40f, cornerRightDp = 5f, mini = true).apply {
                    setOnClickListener { toggleFlip() }
                }
                coverRow.addView(miniBook, LinearLayout.LayoutParams(dp(33f), dp(40f)).apply { marginEnd = dp(8f) })

                val titleCol = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
                val titleTv = TextView(this).apply {
                    textSize = 11.5f
                    typeface = Typeface.DEFAULT_BOLD
                    setTextColor(ink)
                    maxLines = 1
                    ellipsize = TextUtils.TruncateAt.END
                }
                val subTv = TextView(this).apply {
                    textSize = 10f
                    setTextColor(muted)
                    maxLines = 1
                    ellipsize = TextUtils.TruncateAt.END
                }
                titleCol.addView(titleTv)
                titleCol.addView(subTv)
                chromeViews.add(titleCol)
                coverRow.addView(titleCol, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
                val closeBtn = makeIconButton("✕", muted, Color.TRANSPARENT, 24f, 11f) { closeOverlay() }
                chromeViews.add(closeBtn)
                coverRow.addView(closeBtn)
                kickerText = titleTv
                timeText = subTv

                val toolsRow = LinearLayout(this).apply {
                    orientation = LinearLayout.HORIZONTAL
                    gravity = Gravity.CENTER_VERTICAL
                    visibility = View.GONE
                }
                val toolActions: List<Pair<String, (View) -> Unit>> = listOf(
                    t("摘") to { CaptionManager.onMarkHeard?.invoke() },
                    t("锁") to { CaptionManager.updateLocked(true) },
                    "⇄" to { toggleVerticalDockSide() },
                    "≡" to { v -> showBackdropMenu(v) },
                    "✕" to { toggleFlip() },
                )
                for ((label, action) in toolActions) {
                    val btn = makeIconButton(label, ink, pillBg, 26f, 10.5f) { v -> action(v) }
                    toolsRow.addView(btn, LinearLayout.LayoutParams(0, dp(28f), 1f).apply {
                        marginStart = dp(1.5f)
                        marginEnd = dp(1.5f)
                    })
                }
                headerWrap.addView(coverRow, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, dp(42f)))
                headerWrap.addView(toolsRow, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, dp(42f)))
                verticalHeaderCover = coverRow
                verticalHeaderTools = toolsRow
                col.addView(headerWrap, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(44f)))
            } else {
                verticalHeaderCover = null
                verticalHeaderTools = null
                coverImageView = null
                coverFallbackTitle = null
                coverFallbackBg = null
                coverInsetFrame = null
                kickerText = null
                timeText = null

                val topActions = LinearLayout(this).apply {
                    orientation = LinearLayout.HORIZONTAL
                    gravity = Gravity.CENTER
                }
                topActions.addView(makeIconButton("≡", muted, Color.TRANSPARENT, 24f, 11f) { v ->
                    resetControlsHideTimer()
                    showBackdropMenu(v)
                })
                topActions.addView(makeIconButton("✕", muted, Color.TRANSPARENT, 24f, 10.5f) { closeOverlay() })
                chromeViews.add(topActions)
                col.addView(topActions, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(26f)))
            }

            val vTrack = FrameLayout(this).apply {
                addView(View(this@FloatingCaptionService).apply { setBackgroundColor(hairlineCol) }, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, 1, Gravity.CENTER_VERTICAL))
            }
            val vFill = View(this).apply { setBackgroundColor(pal.accent) }
            vTrack.addView(vFill, FrameLayout.LayoutParams(dp(42f), dp(1.8f), Gravity.CENTER_VERTICAL or Gravity.START))
            progressTrack = vTrack
            progressFill = vFill
            chromeViews.add(vTrack)
            col.addView(vTrack, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(2f)))
            col.addView(webHost, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f).apply {
                topMargin = dp(4f)
                bottomMargin = dp(4f)
            })
            val botLine = View(this).apply { setBackgroundColor(hairlineCol) }
            chromeViews.add(botLine)
            col.addView(botLine, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, 1))

            val foot = LinearLayout(this).apply {
                orientation = LinearLayout.HORIZONTAL
                gravity = Gravity.CENTER
                setPadding(0, dp(6f), 0, 0)
            }
            val prev = makeIconButton("⏮", muted, Color.TRANSPARENT, 24f, 10.5f) { resetControlsHideTimer(); CaptionManager.onPrevious?.invoke() }
            val play = makeIconButton("▶", ink, pillBg, 26f, 10.5f, circle = true) { resetControlsHideTimer(); CaptionManager.onTogglePlay?.invoke() }
            val next = makeIconButton("⏭", muted, Color.TRANSPARENT, 24f, 10.5f) { resetControlsHideTimer(); CaptionManager.onNext?.invoke() }
            foot.addView(prev)
            foot.addView(play, LinearLayout.LayoutParams(dp(26f), dp(26f)).apply { marginStart = dp(2f); marginEnd = dp(2f) })
            foot.addView(next)
            if (showCover) {
                val spd = makePillButton(CaptionManager.rateLabel(CaptionManager.playbackRate), ink, pillBg, 10f) { resetControlsHideTimer(); showSpeedMenu(it) }
                foot.addView(View(this), LinearLayout.LayoutParams(0, 1, 1f))
                foot.addView(spd)
                speedBtn = spd
            } else {
                speedBtn = null
            }
            playBtn = play
            chromeViews.add(foot)
            col.addView(foot, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT))
            card.addView(col, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))
            applyChromeVisibility()
            return
        }

        // Horizontal frosted-glass desktop lyrics + optional spotless hardcover
        verticalHeaderCover = null
        verticalHeaderTools = null

        val row = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(if (showCover) 14f else 16f), dp(10f), dp(14f), dp(10f))
        }

        if (showCover) {
            val leftCol = LinearLayout(this).apply {
                orientation = LinearLayout.VERTICAL
                gravity = Gravity.CENTER_HORIZONTAL
            }
            val flipStage = FrameLayout(this).apply {
                cameraDistance = 6400f * resources.displayMetrics.density
                clipChildren = false
                clipToPadding = false
            }
            val front = buildCoverArtView(widthDp = 82f, heightDp = 112f, cornerRightDp = 8f, mini = false).apply {
                elevation = dp(4f).toFloat()
                setOnClickListener { toggleFlip() }
            }
            val back = buildBackUtilityFace(backBg, tileBg, borderCol, ink, muted).apply {
                visibility = View.GONE
            }
            flipStage.addView(front, FrameLayout.LayoutParams(dp(87f), dp(112f), Gravity.CENTER))
            flipStage.addView(back, FrameLayout.LayoutParams(dp(84f), dp(112f), Gravity.CENTER))

            flipStageView = flipStage
            frontFaceView = front
            backFaceView = back
            leftCol.addView(flipStage, LinearLayout.LayoutParams(dp(88f), dp(112f)))

            val underCover = LinearLayout(this).apply {
                orientation = LinearLayout.VERTICAL
                gravity = Gravity.CENTER_HORIZONTAL
            }
            val track = FrameLayout(this).apply {
                addView(View(this@FloatingCaptionService).apply { setBackgroundColor(hairlineCol) }, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, 1, Gravity.CENTER_VERTICAL))
            }
            val fill = View(this).apply {
                background = GradientDrawable().apply {
                    cornerRadius = dp(1f).toFloat()
                    setColor(pal.accent)
                }
            }
            track.addView(fill, FrameLayout.LayoutParams(dp(16f), dp(1.8f), Gravity.CENTER_VERTICAL or Gravity.START))
            progressTrack = track
            progressFill = fill
            underCover.addView(track, LinearLayout.LayoutParams(dp(78f), dp(2f)).apply { topMargin = dp(6f) })

            val tmTv = TextView(this).apply {
                textSize = 9.5f
                setTextColor(muted)
                gravity = Gravity.CENTER
                maxLines = 1
            }
            timeText = tmTv
            underCover.addView(tmTv, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                topMargin = dp(3f)
            })
            chromeViews.add(underCover)
            leftCol.addView(underCover)
            row.addView(leftCol, LinearLayout.LayoutParams(dp(92f), LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                marginEnd = dp(14f)
            })
        } else {
            frontFaceView = null
            backFaceView = null
            flipStageView = null
            coverImageView = null
            coverFallbackTitle = null
            coverFallbackBg = null
            coverInsetFrame = null
            progressTrack = null
            progressFill = null
            timeText = null
        }

        // Right / full-width editorial column
        val rightCol = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        val topRow = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        val kicker = TextView(this).apply {
            textSize = 11f
            setTextColor(muted)
            maxLines = 1
            ellipsize = TextUtils.TruncateAt.END
        }
        kickerText = kicker
        topRow.addView(kicker, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
        topRow.addView(makeIconButton("≡", muted, Color.TRANSPARENT, 24f, 11.5f) { v ->
            resetControlsHideTimer()
            showBackdropMenu(v)
        })
        topRow.addView(makeIconButton("✕", muted, Color.TRANSPARENT, 22f, 10.5f) { closeOverlay() })
        chromeViews.add(topRow)
        rightCol.addView(topRow, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(22f)))

        rightCol.addView(webHost, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f).apply {
            topMargin = dp(2f)
            bottomMargin = dp(2f)
        })

        val ctrlRow = FrameLayout(this)
        val transport = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        val prev = makeIconButton("⏮", muted, Color.TRANSPARENT, 28f, 12f) { resetControlsHideTimer(); CaptionManager.onPrevious?.invoke() }
        val play = makeIconButton("▶", ink, pillBg, 30f, 11.5f, circle = true) { resetControlsHideTimer(); CaptionManager.onTogglePlay?.invoke() }
        val next = makeIconButton("⏭", muted, Color.TRANSPARENT, 28f, 12f) { resetControlsHideTimer(); CaptionManager.onNext?.invoke() }
        transport.addView(prev)
        transport.addView(play, LinearLayout.LayoutParams(dp(30f), dp(30f)).apply { marginStart = dp(4f); marginEnd = dp(4f) })
        transport.addView(next)
        ctrlRow.addView(
            transport,
            FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.WRAP_CONTENT,
                FrameLayout.LayoutParams.WRAP_CONTENT,
                Gravity.CENTER_VERTICAL or (if (showCover) Gravity.START else Gravity.CENTER_HORIZONTAL),
            ),
        )
        val spd = makePillButton(CaptionManager.rateLabel(CaptionManager.playbackRate), ink, pillBg, 10.5f) { resetControlsHideTimer(); showSpeedMenu(it) }
        ctrlRow.addView(
            spd,
            FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.WRAP_CONTENT,
                FrameLayout.LayoutParams.WRAP_CONTENT,
                Gravity.CENTER_VERTICAL or Gravity.END,
            ),
        )
        playBtn = play
        speedBtn = spd
        chromeViews.add(ctrlRow)

        rightCol.addView(ctrlRow, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(30f)))
        row.addView(rightCol, LinearLayout.LayoutParams(0, FrameLayout.LayoutParams.MATCH_PARENT, 1f))
        card.addView(row, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))
        applyChromeVisibility()
    }

    private fun setControlsVisible(visible: Boolean) {
        controlsVisible = visible
        mainHandler.removeCallbacks(hideControlsRunnable)
        if (visible && !coverFlipped) {
            mainHandler.postDelayed(hideControlsRunnable, 4500L)
        }
        applyChromeVisibility()
        if (webLoaded) {
            webView?.evaluateJavascript(
                "window.yyCaption&&window.yyCaption.setLit(${if (controlsVisible || coverFlipped) "true" else "false"});",
                null,
            )
        }
    }

    private fun resetControlsHideTimer() {
        if (controlsVisible && !coverFlipped) {
            mainHandler.removeCallbacks(hideControlsRunnable)
            mainHandler.postDelayed(hideControlsRunnable, 4500L)
        }
    }

    private fun applyChromeVisibility() {
        val card = cardContainer ?: return
        val show = !CaptionManager.locked && (controlsVisible || coverFlipped)
        val pal = resolveBackdrop(active = show)
        card.background = GradientDrawable().apply {
            cornerRadius = dp(20f).toFloat()
            setColor(pal.fill)
            setStroke(dp(0.8f), pal.border)
        }
        for (v in chromeViews) {
            v.visibility = if (show) View.VISIBLE else View.INVISIBLE
            v.alpha = if (show) 1f else 0f
            v.isEnabled = show
        }
    }

    private fun showBackdropMenu(anchor: View) {
        val theme = if (isDarkUi()) android.R.style.Theme_DeviceDefault else android.R.style.Theme_DeviceDefault_Light
        val menu = PopupMenu(ContextThemeWrapper(this, theme), anchor)
        CaptionBackdropPreset.entries.forEachIndexed { idx, preset ->
            menu.menu.add(1, idx, idx, "${t("材质")} · ${t(preset.label)}").apply {
                isCheckable = true
                isChecked = CaptionManager.backdrop == preset
            }
        }
        menu.menu.setGroupCheckable(1, true, true)
        val opSteps = listOf(0.55 to t("透度 · 清透 (55%)"), 0.72 to t("透度 · 均衡 (72%)"), 0.90 to t("透度 · 凝实 (90%)"))
        opSteps.forEachIndexed { i, (op, label) ->
            val id = 100 + i
            menu.menu.add(2, id, id, label).apply {
                isCheckable = true
                isChecked = abs(CaptionManager.backdropOpacity - op) < 0.08
            }
        }
        menu.menu.setGroupCheckable(2, true, true)
        menu.menu.add(3, 200, 200, if (CaptionManager.showCover) t("隐藏封面") else t("显示封面"))
        menu.menu.add(3, 201, 201, t("切换词效样式"))
        menu.setOnMenuItemClickListener { item ->
            resetControlsHideTimer()
            when {
                item.itemId in CaptionBackdropPreset.entries.indices -> {
                    CaptionManager.updateBackdrop(CaptionBackdropPreset.entries[item.itemId])
                }
                item.itemId in 100 until 100 + opSteps.size -> {
                    CaptionManager.updateBackdropOpacity(opSteps[item.itemId - 100].first)
                }
                item.itemId == 200 -> CaptionManager.updateShowCover(!CaptionManager.showCover)
                item.itemId == 201 -> cycleStyle()
            }
            true
        }
        menu.show()
    }

    private fun buildCoverArtView(widthDp: Float, heightDp: Float, cornerRightDp: Float, mini: Boolean): FrameLayout {
        val dark = isDarkUi()
        val holder = FrameLayout(this)
        val borderCol = if (dark) Color.argb(32, 255, 255, 255) else Color.argb(26, 24, 24, 27)
        val edgeFill = if (dark) Color.rgb(44, 47, 54) else Color.rgb(248, 247, 244)
        val edgeStroke = if (dark) Color.argb(40, 255, 255, 255) else Color.argb(36, 24, 24, 27)

        // Tight solid recessed paper fore-edge (no dark overhang lip, no smudge elevation)
        val edge = View(this).apply {
            background = GradientDrawable().apply {
                setColor(edgeFill)
                setStroke(1, edgeStroke)
                cornerRadii = floatArrayOf(0f, 0f, dp(1.5f).toFloat(), dp(1.5f).toFloat(), dp(1.5f).toFloat(), dp(1.5f).toFloat(), 0f, 0f)
            }
        }
        holder.addView(
            edge,
            FrameLayout.LayoutParams(dp(if (mini) 2.5f else 3.5f), dp(heightDp - 4f)).apply {
                gravity = Gravity.START or Gravity.CENTER_VERTICAL
                marginStart = dp(widthDp - 1f)
            },
        )

        val rL = dp(if (mini) 1.5f else 2f).toFloat()
        val rR = dp(cornerRightDp.coerceAtMost(6f)).toFloat()
        val coverBg = GradientDrawable().apply {
            setColor(0xFF1A241D.toInt())
            cornerRadii = floatArrayOf(rL, rL, rR, rR, rR, rR, rL, rL)
        }
        coverFallbackBg = coverBg

        val coverBox = FrameLayout(this).apply {
            background = coverBg
            foreground = GradientDrawable().apply {
                setColor(Color.TRANSPARENT)
                setStroke(1, borderCol)
                cornerRadii = floatArrayOf(rL, rL, rR, rR, rR, rR, rL, rL)
            }
            outlineProvider = object : ViewOutlineProvider() {
                override fun getOutline(view: View, outline: Outline) {
                    outline.setRoundRect(0, 0, view.width, view.height, rR)
                }
            }
            clipToOutline = true
        }

        if (!mini) {
            val inset = GradientDrawable().apply {
                setColor(Color.TRANSPARENT)
                setStroke(1, 0x38ECEAE1)
                cornerRadius = dp(1.5f).toFloat()
            }
            coverInsetFrame = inset
            val insetView = View(this).apply { background = inset }
            val pad = dp(6f)
            coverBox.addView(
                insetView,
                FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT).apply {
                    setMargins(pad, pad, pad, pad)
                },
            )
        } else {
            coverInsetFrame = null
        }

        val fallbackTv = TextView(this).apply {
            typeface = Typeface.SERIF
            textSize = if (mini) 8.5f else 11f
            setTextColor(0xFFECEAE1.toInt())
            gravity = Gravity.CENTER
            maxLines = if (mini) 1 else 3
            ellipsize = TextUtils.TruncateAt.END
            if (!mini) setPadding(dp(10f), dp(10f), dp(10f), dp(10f))
        }
        coverFallbackTitle = fallbackTv
        coverBox.addView(fallbackTv, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))

        val iv = ImageView(this).apply {
            scaleType = ImageView.ScaleType.CENTER_CROP
            visibility = View.GONE
        }
        coverImageView = iv
        coverBox.addView(iv, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))

        // Single whisper-thin blind-deboss spine crease (zero wide glossy sheen)
        if (!mini) {
            val creaseDark = View(this).apply { setBackgroundColor(Color.argb(40, 0, 0, 0)) }
            val creaseLight = View(this).apply { setBackgroundColor(Color.argb(44, 255, 255, 255)) }
            coverBox.addView(creaseDark, FrameLayout.LayoutParams(1, FrameLayout.LayoutParams.MATCH_PARENT).apply { marginStart = dp(5f) })
            coverBox.addView(creaseLight, FrameLayout.LayoutParams(1, FrameLayout.LayoutParams.MATCH_PARENT).apply { marginStart = dp(5f) + 1 })
        }

        holder.addView(coverBox, FrameLayout.LayoutParams(dp(widthDp), dp(heightDp), Gravity.START or Gravity.CENTER_VERTICAL))
        return holder
    }

    private fun buildBackUtilityFace(backBg: Int, tileBg: Int, borderCol: Int, ink: Int, muted: Int): LinearLayout {
        val back = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(6f), dp(6f), dp(6f), dp(5f))
            background = GradientDrawable().apply {
                setColor(backBg)
                setStroke(1, borderCol)
                val rL = dp(8f).toFloat()
                val rR = dp(2.5f).toFloat()
                cornerRadii = floatArrayOf(rL, rL, rR, rR, rR, rR, rL, rL)
            }
        }
        val hd = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        hd.addView(
            TextView(this).apply {
                text = t("工具")
                textSize = 8.5f
                setTextColor(muted)
            },
            LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f),
        )
        hd.addView(makeIconButton("✕", muted, Color.TRANSPARENT, 16f, 8.5f) { toggleFlip() })
        back.addView(hd)

        val grid = GridLayout(this).apply {
            columnCount = 2
            rowCount = 2
        }
        val tiles: List<Pair<String, () -> Unit>> = listOf(
            t("摘录") to { CaptionManager.onMarkHeard?.invoke() },
            t("穿透") to { CaptionManager.updateLocked(true) },
            t("原书") to { CaptionManager.onJumpToSource?.invoke() },
            t("样式") to { cycleStyle() },
        )
        for ((label, action) in tiles) {
            val tv = TextView(this).apply {
                text = label
                textSize = 9.5f
                gravity = Gravity.CENTER
                setTextColor(ink)
                background = GradientDrawable().apply {
                    cornerRadius = dp(6f).toFloat()
                    setColor(tileBg)
                    setStroke(1, borderCol)
                }
                setOnClickListener { action() }
            }
            val glp = GridLayout.LayoutParams().apply {
                width = 0
                height = dp(33f)
                columnSpec = GridLayout.spec(GridLayout.UNDEFINED, 1f)
                setMargins(dp(2f), dp(2f), dp(2f), dp(2f))
            }
            grid.addView(tv, glp)
        }
        back.addView(grid, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f).apply {
            topMargin = dp(3f)
            bottomMargin = dp(2f)
        })

        val hideBtn = TextView(this).apply {
            text = t("隐藏封面")
            textSize = 8.5f
            setTextColor(muted)
            gravity = Gravity.CENTER
            maxLines = 1
            setPadding(0, dp(2f), 0, dp(1f))
            setOnClickListener { CaptionManager.updateShowCover(false) }
        }
        back.addView(hideBtn, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT))
        return back
    }

    private fun makeIconButton(
        label: String,
        fg: Int,
        bg: Int,
        sizeDp: Float,
        textSp: Float,
        circle: Boolean = false,
        onClick: (View) -> Unit,
    ): TextView = TextView(this).apply {
        text = label
        textSize = textSp
        gravity = Gravity.CENTER
        setTextColor(fg)
        if (bg != Color.TRANSPARENT) {
            background = GradientDrawable().apply {
                shape = if (circle) GradientDrawable.OVAL else GradientDrawable.RECTANGLE
                if (!circle) cornerRadius = dp(7f).toFloat()
                setColor(bg)
            }
        }
        layoutParams = LinearLayout.LayoutParams(dp(sizeDp), dp(sizeDp))
        setOnClickListener { v -> onClick(v) }
    }

    /** The caption's only speed control: tap → preset menu, the rate in use ticked (as Apple's YYSpeedMenu). */
    private fun showSpeedMenu(anchor: View) {
        val theme = if (isDarkUi()) android.R.style.Theme_DeviceDefault else android.R.style.Theme_DeviceDefault_Light
        val menu = PopupMenu(ContextThemeWrapper(this, theme), anchor)
        val current = CaptionManager.playbackRate
        CaptionManager.ratePresets.forEachIndexed { i, r ->
            menu.menu.add(1, i, i, CaptionManager.rateLabel(r)).apply {
                isCheckable = true
                isChecked = CaptionManager.rateMatches(r, current)
            }
        }
        menu.menu.setGroupCheckable(1, true, true)
        menu.setOnMenuItemClickListener { item ->
            CaptionManager.ratePresets.getOrNull(item.itemId)?.let { CaptionManager.setRate(it) }
            true
        }
        menu.show()
    }

    private fun makePillButton(label: String, fg: Int, bg: Int, textSp: Float, onClick: (View) -> Unit): TextView = TextView(this).apply {
        val borderCol = if (resolveBackdrop(active = true).darkSurface) Color.argb(46, 255, 255, 255) else Color.argb(36, 24, 24, 27)
        text = label
        textSize = textSp
        gravity = Gravity.CENTER
        setTextColor(fg)
        setPadding(dp(7f), dp(3f), dp(7f), dp(3f))
        background = GradientDrawable().apply {
            cornerRadius = dp(7f).toFloat()
            setColor(Color.TRANSPARENT)
            setStroke(1, borderCol)
        }
        setOnClickListener { v -> onClick(v) }
    }

    private fun toggleFlip() {
        coverFlipped = !coverFlipped
        applyFlipVisibility(animated = true)
        if (coverFlipped) {
            controlsVisible = true
            mainHandler.removeCallbacks(hideControlsRunnable)
        } else {
            resetControlsHideTimer()
        }
        applyChromeVisibility()
    }

    private fun applyFlipVisibility(animated: Boolean) {
        if (builtVertical == true) {
            verticalHeaderCover?.visibility = if (coverFlipped) View.GONE else View.VISIBLE
            verticalHeaderTools?.visibility = if (coverFlipped) View.VISIBLE else View.GONE
            return
        }
        val stage = flipStageView ?: return
        val front = frontFaceView ?: return
        val back = backFaceView ?: return
        if (!animated) {
            stage.rotationY = 0f
            front.visibility = if (coverFlipped) View.GONE else View.VISIBLE
            back.visibility = if (coverFlipped) View.VISIBLE else View.GONE
            return
        }
        stage.animate().cancel()
        stage.animate()
            .rotationY(90f)
            .setDuration(150L)
            .setInterpolator(AccelerateDecelerateInterpolator())
            .withEndAction {
                front.visibility = if (coverFlipped) View.GONE else View.VISIBLE
                back.visibility = if (coverFlipped) View.VISIBLE else View.GONE
                stage.rotationY = -90f
                stage.animate()
                    .rotationY(0f)
                    .setDuration(170L)
                    .setInterpolator(AccelerateDecelerateInterpolator())
                    .start()
            }
            .start()
    }

    private fun cycleStyle() {
        val all = CaptionManager.allStyles
        if (all.size < 2) return
        val idx = all.indexOfFirst { it.id == CaptionManager.settings.style }.coerceAtLeast(0)
        val nextStyle = all[(idx + 1) % all.size].id
        CaptionManager.updateSettings { it.copy(style = nextStyle) }
    }

    private fun toggleVerticalDockSide() {
        val cur = runCatching { JSONObject(CaptionManager.settings.styleParamsJson).optString("dockSide", "right") }.getOrDefault("right")
        CaptionManager.updateStyleParam("dockSide", if (cur == "left") "right" else "left")
    }

    private fun closeOverlay() {
        CaptionManager.markOverlayStopped()
        removeOverlay()
        if (foregroundStarted) {
            foregroundStarted = false
            runCatching { ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE) }
        }
        stopSelf()
    }

    private fun refreshNativeCardChrome() {
        val style = CaptionManager.settings.style
        val activeLine = if (CaptionManager.line.text.isEmpty()) CaptionManager.sampleLine(style) else CaptionManager.line
        val (coverPath, _) = CaptionManager.resolvedBookVisual(activeLine)
        val title = activeLine.bookTitle.ifBlank { t("语阅") }
        val (surfaceCol, titleInkCol, frameCol) = CaptionManager.clothToneColors(title)
        val pal = resolveBackdrop(active = controlsVisible || coverFlipped)
        val ruleInk = pal.accent

        coverFallbackBg?.setColor(surfaceCol)
        coverFallbackTitle?.setTextColor(titleInkCol)
        coverFallbackTitle?.text = if (builtVertical == true) title.take(2) else title
        coverInsetFrame?.setStroke(1, frameCol)
        (progressFill?.background as? GradientDrawable)?.setColor(ruleInk)
            ?: progressFill?.setBackgroundColor(ruleInk)

        if (coverPath != loadedCoverPath) {
            loadedCoverPath = coverPath
            val gen = ++coverDecodeGen
            if (coverPath.isNullOrBlank()) {
                applyCoverBitmap(null)
            } else {
                val maxDim = dp(180f)
                ioScope.launch {
                    val decoded = decodeThumbnail(coverPath, maxDim = maxDim)
                    mainHandler.post {
                        if (gen != coverDecodeGen || rootFrame == null) {
                            decoded?.recycle()
                            return@post
                        }
                        applyCoverBitmap(decoded)
                    }
                }
            }
        } else {
            val bmp = loadedCoverBitmap
            if (bmp != null && !bmp.isRecycled) {
                coverImageView?.setImageBitmap(bmp)
                coverImageView?.visibility = View.VISIBLE
                coverFallbackTitle?.visibility = View.GONE
            } else {
                coverImageView?.setImageDrawable(null)
                coverImageView?.visibility = View.GONE
                coverFallbackTitle?.visibility = View.VISIBLE
            }
        }

        if (builtVertical == true) {
            kickerText?.text = title
            timeText?.text = activeLine.timeLabel.ifBlank { activeLine.seqLabel.ifBlank { t("竖笺") } }
        } else {
            kickerText?.text = listOf(activeLine.bookTitle, activeLine.chapterTitle).filter { it.isNotBlank() }.joinToString(" · ")
                .ifBlank { t("桌面书词") }
            val hasTime = activeLine.timeLabel.isNotBlank()
            timeText?.text = if (hasTime) activeLine.timeLabel else activeLine.seqLabel.ifBlank { "${(CaptionManager.progress * 100).toInt()}%" }
        }
        applyChromeVisibility()
        val playing = if (CaptionManager.isSessionActive) CaptionManager.isPlaying else true
        playBtn?.text = if (playing) "❚❚" else "▶"
        speedBtn?.text = CaptionManager.rateLabel(CaptionManager.playbackRate)
        updateProgressBar(if (CaptionManager.isSessionActive) CaptionManager.progress else 0.44)
    }

    private fun updateProgressBar(progress: Double) {
        val track = progressTrack ?: return
        val fill = progressFill ?: return
        val clamped = progress.coerceIn(0.0, 1.0)
        val totalW = if (track.width > 0) track.width else dp(78f)
        val lp = fill.layoutParams
        lp.width = (totalW * clamped).toInt().coerceAtLeast(dp(3f))
        fill.layoutParams = lp
    }

    private fun applyCoverBitmap(next: Bitmap?) {
        val prev = loadedCoverBitmap
        // Detach old bitmap from ImageView BEFORE recycling so Canvas never draws a recycled bitmap.
        coverImageView?.setImageDrawable(null)
        loadedCoverBitmap = next
        if (prev != null && prev !== next && !prev.isRecycled) {
            prev.recycle()
        }
        if (next != null && !next.isRecycled) {
            coverImageView?.setImageBitmap(next)
            coverImageView?.visibility = View.VISIBLE
            coverFallbackTitle?.visibility = View.GONE
        } else {
            coverImageView?.visibility = View.GONE
            coverFallbackTitle?.visibility = View.VISIBLE
        }
    }

    private fun decodeThumbnail(path: String?, maxDim: Int): Bitmap? {
        if (path.isNullOrBlank()) return null
        val file = File(path)
        if (!file.isFile) return null
        return runCatching {
            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            BitmapFactory.decodeFile(path, bounds)
            val maxSide = maxOf(bounds.outWidth, bounds.outHeight).coerceAtLeast(1)
            var sample = 1
            while (maxSide / (sample * 2) >= maxDim.coerceAtLeast(64)) sample *= 2
            BitmapFactory.decodeFile(path, BitmapFactory.Options().apply { inSampleSize = sample })
        }.getOrNull()
    }

    @SuppressLint("ClickableViewAccessibility")
    private fun attachDragTouchListener(view: View) {
        val density = resources.displayMetrics.density
        val dm = resources.displayMetrics
        var downRawX = 0f
        var downRawY = 0f
        var startX = 0
        var startY = 0
        var dragging = false
        var lastTapAt = 0L

        view.setOnTouchListener { _, ev ->
            if (CaptionManager.locked) return@setOnTouchListener false
            val lp = windowParams ?: return@setOnTouchListener false
            when (ev.actionMasked) {
                MotionEvent.ACTION_DOWN -> {
                    downRawX = ev.rawX
                    downRawY = ev.rawY
                    startX = lp.x
                    startY = lp.y
                    dragging = false
                    true
                }
                MotionEvent.ACTION_MOVE -> {
                    val dx = ev.rawX - downRawX
                    val dy = ev.rawY - downRawY
                    if (abs(dx) > 6 * density || abs(dy) > 6 * density) dragging = true
                    if (dragging) {
                        val d = density.toDouble().coerceAtLeast(1.0)
                        val screenWDp = dm.widthPixels / d
                        val screenHDp = dm.heightPixels / d
                        val edgePadDp = minOf(12.0, screenWDp * 0.05)
                        val usableWDp = maxOf(160.0, screenWDp - edgePadDp * 2.0)
                        val usableHDp = maxOf(64.0, screenHDp - INSET_TOP_DP - INSET_BOTTOM_DP)
                        val spanXDp = maxOf(1.0, usableWDp - lp.width / d)
                        val spanYDp = maxOf(1.0, usableHDp - lp.height / d)
                        val leftDp = (startX + dx) / d
                        val topDp = (startY + dy) / d
                        val nx = ((leftDp - edgePadDp) / spanXDp).coerceIn(0.0, 1.0)
                        val ny = ((topDp - INSET_TOP_DP) / spanYDp).coerceIn(0.0, 1.0)
                        CaptionManager.savePosition(nx, ny)
                        syncOverlaySizeAndPosition(snap = true)
                    }
                    true
                }
                MotionEvent.ACTION_UP -> {
                    if (!dragging) {
                        val now = System.currentTimeMillis()
                        if (now - lastTapAt < 280) {
                            mainHandler.removeCallbacks(singleTapRunnable)
                            when (CaptionManager.settings.doubleClick) {
                                CaptionDoubleClickAction.JUMP_TO_BOOK -> CaptionManager.onJumpToSource?.invoke()
                                CaptionDoubleClickAction.MARK_HEARD -> CaptionManager.onMarkHeard?.invoke()
                                CaptionDoubleClickAction.PLAY_PAUSE -> CaptionManager.onTogglePlay?.invoke()
                            }
                            lastTapAt = 0L
                        } else {
                            lastTapAt = now
                            mainHandler.removeCallbacks(singleTapRunnable)
                            mainHandler.postDelayed(singleTapRunnable, 280L)
                        }
                    }
                    true
                }
                else -> false
            }
        }
    }

    /** Clamps in logical dp (matching `caption_clamp_frame`'s 14px snap & 12px pad) and scales back to px. */
    private fun computeClampedFrame(snap: Boolean): uniffi.yuyue_core.CaptionFrame {
        val dm = resources.displayMetrics
        val d = dm.density.toDouble().coerceAtLeast(1.0)
        val screenWDp = dm.widthPixels / d
        val screenHDp = dm.heightPixels / d
        val style = CaptionManager.settings.style
        val isVert = CaptionManager.styleInfo(style).isVertical
        val showCover = CaptionManager.showCover
        val widthDp = if (isVert) {
            if (showCover) 168.0 else 108.0
        } else {
            (screenWDp - 16.0).coerceAtMost(380.0)
        }
        val heightDp = when {
            isVert -> 392.0
            showCover && style == CaptionStyleId.STAGE -> 182.0
            showCover && style == CaptionStyleId.DEPTH -> 172.0
            showCover -> 162.0
            style == CaptionStyleId.STAGE -> 156.0
            style == CaptionStyleId.DEPTH -> 146.0
            CaptionManager.settings.rows <= 1u -> 114.0
            else -> 128.0
        }
        val frameDp = CaptionManager.clampedFrame(
            widthPx = widthDp,
            heightPx = heightDp,
            screenW = screenWDp,
            screenH = screenHDp,
            insetTop = INSET_TOP_DP,
            insetBottom = INSET_BOTTOM_DP,
            snapCenter = snap,
        )
        return frameDp.copy(
            left = (frameDp.left * d).roundToInt().toDouble(),
            top = (frameDp.top * d).roundToInt().toDouble(),
            width = (frameDp.width * d).roundToInt().toDouble(),
            height = (frameDp.height * d).roundToInt().toDouble(),
        )
    }

    private fun syncOverlaySizeAndPosition(snap: Boolean) {
        val wm = windowManager ?: return
        val root = rootFrame ?: return
        val lp = windowParams ?: return
        val frame = computeClampedFrame(snap)
        lp.width = frame.width.toInt()
        lp.height = frame.height.toInt()
        lp.x = frame.left.toInt()
        lp.y = frame.top.toInt()
        runCatching { wm.updateViewLayout(root, lp) }
    }

    /** 暂停 8 秒淡隐: fade the card out (and let touches through) while paused; back on play. */
    private fun applyPauseFade() {
        val root = rootFrame ?: return
        val faded = CaptionManager.pausedAutoFaded
        if (pauseFaded == faded) return
        pauseFaded = faded
        root.animate().cancel()
        root.animate().alpha(if (faded) 0f else 1f).setDuration(if (faded) 600L else 220L).start()
        applyLockFlag(CaptionManager.locked)
    }

    private fun applyLockFlag(locked: Boolean) {
        val wm = windowManager ?: return
        val root = rootFrame ?: return
        val lp = windowParams ?: return
        lp.flags = if (locked || pauseFaded) {
            lp.flags or WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE
        } else {
            lp.flags and WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE.inv()
        }
        runCatching { wm.updateViewLayout(root, lp) }
    }

    private fun pushFullState(animateLine: Boolean) {
        if (!webLoaded) return
        val demo = !CaptionManager.isSessionActive
        val isVert = CaptionManager.styleInfo(CaptionManager.settings.style).isVertical
        val pal = resolveBackdrop(active = controlsVisible || coverFlipped)
        val json = CaptionManager.buildBridgeJson(
            lightBg = !pal.darkSurface,
            lit = controlsVisible || coverFlipped,
            animateLine = animateLine,
            compact = true,
            centered = !CaptionManager.showCover && !isVert,
            overridePlaying = if (demo) true else null,
        )
        webView?.evaluateJavascript(
            "window.yyCaption&&window.yyCaption.updateState($json);window.yyCaption&&window.yyCaption.setDemo(${if (demo) "true" else "false"});",
            null,
        )
    }

    private fun buildNotification(): Notification {
        val nm = getSystemService(NOTIFICATION_SERVICE) as NotificationManager
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val ch = NotificationChannel(CHANNEL_ID, t("桌面书词"), NotificationManager.IMPORTANCE_LOW).apply {
                setShowBadge(false)
            }
            nm.createNotificationChannel(ch)
        }
        val piFlags = PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        val unlockIntent = PendingIntent.getService(
            this, 1,
            Intent(this, FloatingCaptionService::class.java).setAction(ACTION_UNLOCK),
            piFlags,
        )
        val markIntent = PendingIntent.getService(
            this, 2,
            Intent(this, FloatingCaptionService::class.java).setAction(ACTION_MARK_HEARD),
            piFlags,
        )
        val hideIntent = PendingIntent.getService(
            this, 3,
            Intent(this, FloatingCaptionService::class.java).setAction(ACTION_HIDE),
            piFlags,
        )

        val liveText = CaptionManager.line.text.ifBlank { t("悬浮书词运行中") }
        val builder = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            Notification.Builder(this, CHANNEL_ID)
        } else {
            @Suppress("DEPRECATION")
            Notification.Builder(this)
        }
        builder
            .setSmallIcon(R.mipmap.ic_launcher)
            .setContentTitle(t("桌面书词"))
            .setContentText(liveText)
            .setTicker(liveText)
            .setOngoing(true)
            .addAction(Notification.Action.Builder(null, t("金句划线"), markIntent).build())
        if (CaptionManager.locked) {
            builder.addAction(Notification.Action.Builder(null, t("解锁穿透"), unlockIntent).build())
        }
        builder.addAction(Notification.Action.Builder(null, t("隐藏"), hideIntent).build())
        return builder.build()
    }

    private fun ensureForegroundNotification() {
        val notif = buildNotification()
        val fgsType = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK
        } else {
            0
        }
        runCatching {
            ServiceCompat.startForeground(this, NOTIF_ID, notif, fgsType)
            foregroundStarted = true
        }
    }

    private fun updateNotification() {
        if (!foregroundStarted) {
            ensureForegroundNotification()
            return
        }
        val nm = getSystemService(NOTIFICATION_SERVICE) as NotificationManager
        nm.notify(NOTIF_ID, buildNotification())
    }

    private fun removeOverlay() {
        coverDecodeGen++
        runCatching {
            val nm = getSystemService(NOTIFICATION_SERVICE) as NotificationManager
            nm.cancel(NOTIF_ID)
        }
        coverImageView?.setImageDrawable(null)
        rootFrame?.let { root ->
            runCatching { windowManager?.removeView(root) }
        }
        webView?.let { wv ->
            runCatching { wv.evaluateJavascript("window.yyCaption&&window.yyCaption.setDemo(false);", null) }
            runCatching { wv.destroy() }
        }
        webView = null
        cardContainer = null
        rootFrame = null
        windowParams = null
        pauseFaded = false
        builtVertical = null
        builtShowCover = null
        builtBackdrop = null
        controlsVisible = false
        chromeViews.clear()
        webLoaded = false
        loadedCoverBitmap?.let { bmp ->
            if (!bmp.isRecycled) bmp.recycle()
        }
        loadedCoverBitmap = null
        loadedCoverPath = null
    }
}
