package app.yuyue.design

import androidx.activity.compose.BackHandler
import androidx.activity.compose.PredictiveBackHandler
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.RectangleShape
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.boundsInRoot
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.dp
import app.yuyue.shelf.Thumbnails
import kotlinx.coroutines.CancellationException
import uniffi.yuyue_core.BookSummary
import java.util.concurrent.ConcurrentHashMap

/** Captures the live root coordinates of book covers on the shelf so opening a book can launch a
 *  WebView-safe Compose hero curtain directly from the tapped cover (zero WebView scaling). */
object BookHeroBus {
    private val bounds = ConcurrentHashMap<String, Rect>()

    fun record(bookId: String, rect: Rect) {
        if (rect.width > 4f && rect.height > 4f) {
            bounds[bookId] = rect
        }
    }

    fun boundsOf(bookId: String): Rect? = bounds[bookId]
}

/** Records a book cover's root bounds without triggering recomposition. */
fun Modifier.trackBookHeroBounds(bookId: String): Modifier =
    onGloballyPositioned { coords ->
        if (coords.isAttached) {
            BookHeroBus.record(bookId, coords.boundsInRoot())
        }
    }

/** Pure Compose spatial book-open overlay rendered above the unscaled ReaderScreen WebView.
 *  Avoids Android 15/16 HWUI WebView transform-layer stalls while delivering 樱读 / Apple Books
 *  cover-to-page spatial continuity. */
@Composable
fun BookOpenHeroOverlay(
    book: BookSummary?,
    paperBg: Color,
    reduce: Boolean,
) {
    var activeBook by remember { mutableStateOf<BookSummary?>(null) }
    var sourceRect by remember { mutableStateOf<Rect?>(null) }
    val progress = remember { Animatable(0f) }
    val dissolve = remember { Animatable(1f) }
    var visible by remember { mutableStateOf(false) }

    val eink = LocalEInkOn.current

    LaunchedEffect(book?.id, reduce, eink) {
        if (book == null || reduce || eink) {
            visible = false
            activeBook = null
            return@LaunchedEffect
        }
        val rect = BookHeroBus.boundsOf(book.id)
        if (rect == null) {
            visible = false
            activeBook = null
            return@LaunchedEffect
        }
        activeBook = book
        sourceRect = rect
        progress.snapTo(0f)
        dissolve.snapTo(1f)
        visible = true
        progress.animateTo(
            targetValue = 1f,
            animationSpec = spring(dampingRatio = 0.88f, stiffness = 360f),
        )
        dissolve.animateTo(
            targetValue = 0f,
            animationSpec = tween(YYDuration.Exit, easing = YYMotion.EaseOut),
        )
        visible = false
        activeBook = null
    }

    if (!visible || activeBook == null || sourceRect == null || reduce || eink) return
    val currentBook = activeBook!!
    val rect = sourceRect!!
    val coverBitmap = remember(currentBook.coverPath) {
        currentBook.coverPath?.let(Thumbnails::cachedImage)
    }

    BoxWithConstraints(Modifier.fillMaxSize()) {
        val density = LocalDensity.current
        val fullW = with(density) { maxWidth.toPx() }.coerceAtLeast(1f)
        val fullH = with(density) { maxHeight.toPx() }.coerceAtLeast(1f)
        val t = progress.value.coerceIn(0f, 1.05f)
        val alphaAll = dissolve.value.coerceIn(0f, 1f)
        val sx = (rect.width / fullW).coerceIn(0.08f, 1f)
        val sy = (rect.height / fullH).coerceIn(0.08f, 1f)
        val startCx = rect.left + rect.width * 0.5f
        val startCy = rect.top + rect.height * 0.5f
        val endCx = fullW * 0.5f
        val endCy = fullH * 0.5f
        val curScaleX = sx + (1f - sx) * t
        val curScaleY = sy + (1f - sy) * t
        val curTx = (startCx - endCx) * (1f - t)
        val curTy = (startCy - endCy) * (1f - t)
        val cornerDp = (8f * (1f - t).coerceAtLeast(0f)).dp
        val coverAlpha = (1f - (t / 0.52f).coerceIn(0f, 1f))

        Box(
            Modifier
                .fillMaxSize()
                .graphicsLayer {
                    scaleX = curScaleX
                    scaleY = curScaleY
                    translationX = curTx
                    translationY = curTy
                    alpha = alphaAll
                    shape = if (t < 0.96f) RoundedCornerShape(cornerDp) else RectangleShape
                    clip = t < 0.96f
                    shadowElevation = if (t < 0.96f) with(density) { (18f * (1f - t)).dp.toPx() } else 0f
                }
                .background(paperBg),
        ) {
            if (coverBitmap != null && coverAlpha > 0.01f) {
                Image(
                    bitmap = coverBitmap,
                    contentDescription = null,
                    contentScale = ContentScale.Crop,
                    modifier = Modifier
                        .fillMaxSize()
                        .graphicsLayer { alpha = coverAlpha },
                )
            }
        }
    }
}

enum class PredictiveBackStyle {
    /** Secondary pages (Settings, Notes detail, Wi-Fi, Remote): slide + subtle shrink. */
    SubPage,
    /** Full-screen reader surfaces (E-book, PDF, Audiobook, Podcast) returning to the shelf (prototype D3). */
    ReaderCard,
}

internal data class PredictiveBackTransform(
    val scale: Float,
    val translationXPx: Float,
    val cornerDp: Float,
    val shadowDp: Float,
    val scrimAlpha: Float,
    val borderAlpha: Float,
)

/** Pure visual transform math for [PredictiveBackSurface] (JVM unit-testable). */
internal object PredictiveBackMath {
    fun evaluate(
        progress: Float,
        swipeFromRight: Boolean,
        widthPx: Float,
        density: Float,
        style: PredictiveBackStyle,
    ): PredictiveBackTransform {
        val p = progress.coerceIn(0f, 1f)
        if (p <= 0.001f) {
            return PredictiveBackTransform(
                scale = 1f,
                translationXPx = 0f,
                cornerDp = 0f,
                shadowDp = 0f,
                scrimAlpha = 0f,
                borderAlpha = 0f,
            )
        }
        val dir = if (swipeFromRight) -1f else 1f
        return when (style) {
            PredictiveBackStyle.SubPage -> PredictiveBackTransform(
                scale = 1f - 0.06f * p,
                translationXPx = dir * widthPx * 0.22f * p,
                cornerDp = 22f * p,
                shadowDp = 16f * p,
                scrimAlpha = 0.14f * p,
                borderAlpha = 0.06f * p,
            )
            PredictiveBackStyle.ReaderCard -> PredictiveBackTransform(
                scale = 1f - 0.12f * p,
                translationXPx = dir * (widthPx * 0.03f + 10f * density) * p,
                cornerDp = 32f * p,
                shadowDp = 18f * p,
                scrimAlpha = 0.22f * p,
                borderAlpha = 0.08f * p,
            )
        }
    }
}

/** Interactive Android Predictive Back container: tracks system left/right edge-swipe 1:1 with live
 *  card scale, inward offset, rounded corners, elevation shadow, and a dim scrim revealing the shelf
 *  behind; springs back smoothly via critically damped spring if cancelled halfway. */
@Composable
fun PredictiveBackSurface(
    enabled: Boolean,
    reduce: Boolean,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
    style: PredictiveBackStyle = PredictiveBackStyle.SubPage,
    keepStateOnCommit: Boolean = false,
    resetKey: Any? = null,
    content: @Composable () -> Unit,
) {
    val progress = remember { Animatable(0f) }
    var swipeFromRight by remember { mutableStateOf(false) }

    LaunchedEffect(enabled, resetKey) {
        if (enabled && progress.value > 0f) {
            progress.snapTo(0f)
        }
    }

    val eink = LocalEInkOn.current
    if (reduce || eink) {
        BackHandler(enabled = enabled, onBack = onBack)
    } else {
        PredictiveBackHandler(enabled = enabled) { flow ->
            try {
                flow.collect { event ->
                    swipeFromRight = event.swipeEdge == 1
                    progress.snapTo(event.progress.coerceIn(0f, 1f))
                }
                onBack()
                if (!keepStateOnCommit) {
                    progress.snapTo(0f)
                }
            } catch (_: CancellationException) {
                progress.animateTo(0f, YYMotion.layout())
            }
        }
    }

    val density = LocalDensity.current
    Box(
        modifier = modifier
            .fillMaxSize()
            .drawBehind {
                if (reduce || eink) return@drawBehind
                val p = progress.value
                if (p > 0.001f) {
                    val tx = PredictiveBackMath.evaluate(p, swipeFromRight, size.width, density.density, style)
                    drawRect(Color(0xFF0A0A0C).copy(alpha = tx.scrimAlpha))
                }
            },
    ) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .graphicsLayer {
                    if (reduce || eink) return@graphicsLayer
                    val p = progress.value
                    if (p > 0.001f) {
                        val tx = PredictiveBackMath.evaluate(p, swipeFromRight, size.width, density.density, style)
                        translationX = tx.translationXPx
                        scaleX = tx.scale
                        scaleY = tx.scale
                        shape = RoundedCornerShape(with(density) { tx.cornerDp.dp })
                        clip = true
                        shadowElevation = with(density) { tx.shadowDp.dp.toPx() }
                    }
                }
                .drawWithContent {
                    drawContent()
                    if (reduce || eink) return@drawWithContent
                    val p = progress.value
                    if (p > 0.001f) {
                        val tx = PredictiveBackMath.evaluate(p, swipeFromRight, size.width, density.density, style)
                        val r = tx.cornerDp.dp.toPx()
                        drawRoundRect(
                            color = Color.Black.copy(alpha = tx.borderAlpha),
                            cornerRadius = CornerRadius(r, r),
                            style = Stroke(width = 0.5.dp.toPx()),
                        )
                    }
                },
        ) {
            content()
        }
    }
}
