package app.yuyue.design

import android.graphics.Paint as AndroidPaint
import android.graphics.RectF
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.drawIntoCanvas
import androidx.compose.ui.graphics.nativeCanvas
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.PlatformTextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.yuyue.t
import dev.chrisbanes.haze.HazeInput
import dev.chrisbanes.haze.HazeState
import dev.chrisbanes.haze.blur.HazeBlurStyle
import dev.chrisbanes.haze.blur.HazeColorEffect
import dev.chrisbanes.haze.blur.hazeBlur
import kotlin.math.roundToInt

/** Shared visibility preference for the floating bottom 播放条 (`appearance.nowPlayingBar`, default on). */
object NowPlayingBarPrefs {
    const val KEY = "appearance.nowPlayingBar"
}

/**
 * Subtle 2-layer diffuse floating glass shadow (`dy=4dp, blur=18dp` wide mist + `dy=1dp, blur=3dp`
 * contact layer in light mode) — avoids muddy grey Material elevation shadows on light paper surfaces.
 */
private fun Modifier.capsuleGlassShadow(dark: Boolean, eink: Boolean): Modifier {
    if (eink) return this
    return this.drawBehind {
        val r = size.height / 2f
        val rect = RectF(0f, 0f, size.width, size.height)
        drawIntoCanvas { canvas ->
            val native = canvas.nativeCanvas
            val widePaint = AndroidPaint(AndroidPaint.ANTI_ALIAS_FLAG).apply {
                color = android.graphics.Color.TRANSPARENT
                setShadowLayer(
                    (if (dark) 22.dp else 18.dp).toPx(),
                    0f,
                    (if (dark) 8.dp else 4.dp).toPx(),
                    (if (dark) Color(0x6B000000) else Color(0x11000000)).toArgb(),
                )
            }
            val contactPaint = AndroidPaint(AndroidPaint.ANTI_ALIAS_FLAG).apply {
                color = android.graphics.Color.TRANSPARENT
                setShadowLayer(
                    3.dp.toPx(),
                    0f,
                    1.dp.toPx(),
                    (if (dark) Color(0x40000000) else Color(0x0A000000)).toArgb(),
                )
            }
            native.drawRoundRect(rect, r, r, widePaint)
            native.drawRoundRect(rect, r, r, contactPaint)
        }
    }
}

/**
 * Minimalist frosted milk-glass slim playback capsule:
 * - Expanded: `44dp` centered frosted milk-glass capsule with top-to-bottom glass lighting
 *   gradient (`94% -> 80%` white), `0.75dp` crisp hairline border, `1dp` top specular rim,
 *   soft diffuse shadow, `1.5dp` inset bottom progress filament, hairline Play/Pause,
 *   Fold `⌄` (or Dismiss `×` when paused), and right-swipe to fold.
 * - Collapsed: `40dp` trailing corner mini-pill with `28dp` circular progress ring +
 *   monospaced clock (when present) + expand `⌃` + inline Play/Pause.
 */
@Composable
fun SlimNowPlayingCapsule(
    title: String,
    sourceName: String,
    clock: String?,
    isPlaying: Boolean,
    progress: Float,
    collapsed: Boolean,
    onCollapsedChange: (Boolean) -> Unit,
    onOpen: () -> Unit,
    onTogglePlay: () -> Unit,
    onDismiss: (() -> Unit)? = null,
    modifier: Modifier = Modifier,
    haze: HazeState? = null,
    extraAction: (@Composable () -> Unit)? = null,
    cover: @Composable (mini: Boolean) -> Unit,
) {
    val eink by rememberPref(app.yuyue.reader.EInk.KEY, false)
    val dark = YY.dark
    val tint = YY.tint
    val reduce = YYMotion.isReduceMotion()
    val clampedProgress = progress.coerceIn(0f, 1f)

    val cardColor = YY.c.card
    // Top-to-bottom frosted glass lighting gradient
    val glassGradient = remember(dark, eink, haze != null, cardColor) {
        when {
            eink -> Brush.verticalGradient(listOf(cardColor, cardColor))
            dark && haze != null -> Brush.verticalGradient(
                listOf(Color(0xFF303137).copy(alpha = 0.74f), Color(0xFF222327).copy(alpha = 0.78f)),
            )
            dark -> Brush.verticalGradient(
                listOf(Color(0xFF303137).copy(alpha = 0.90f), Color(0xFF222327).copy(alpha = 0.93f)),
            )
            haze != null -> Brush.verticalGradient(
                listOf(Color.White.copy(alpha = 0.94f), Color.White.copy(alpha = 0.80f)),
            )
            else -> Brush.verticalGradient(
                listOf(Color.White.copy(alpha = 0.96f), Color.White.copy(alpha = 0.87f)),
            )
        }
    }
    val hazeStyle = remember(dark) {
        HazeBlurStyle {
            blurRadius(24.dp)
            backgroundColor(if (dark) Color(0xFF222327) else Color.White)
            colorEffects(listOf(HazeColorEffect.tint(if (dark) Color(0x28222327) else Color(0x26FFFFFF))))
        }
    }
    val capsuleBorder = when {
        eink -> YY.c.line
        dark -> Color.White.copy(alpha = 0.12f)
        else -> Color.Black.copy(alpha = 0.075f)
    }
    val topHighlight = when {
        eink -> Color.Transparent
        dark -> Color.White.copy(alpha = 0.16f)
        else -> Color.White.copy(alpha = 0.96f)
    }
    val accentColor = if (eink) YY.c.t1 else tint.accent
    val trackColor = when {
        eink -> YY.c.line.copy(alpha = 0.6f)
        dark -> Color.White.copy(alpha = 0.09f)
        else -> Color.Black.copy(alpha = 0.068f)
    }

    // Soft bottom mist fade behind the floating capsule
    val mistBackdrop = if (eink) {
        Modifier
    } else {
        Modifier.background(
            Brush.verticalGradient(
                0f to Color.Transparent,
                0.38f to YY.c.bg.copy(alpha = 0.48f),
                1f to YY.c.bg.copy(alpha = 0.90f),
            ),
        )
    }

    val tightNoPad = remember { PlatformTextStyle(includeFontPadding = false) }
    val titleStyle = YY.font(12f, FontWeight.Medium).copy(
        fontSize = 12.sp,
        lineHeight = 14.sp,
        platformStyle = tightNoPad,
    )
    val subStyle = YY.font(10f).copy(
        fontSize = 10.sp,
        lineHeight = 12.sp,
        platformStyle = tightNoPad,
    )
    val clockStyle = subStyle.copy(fontFeatureSettings = "tnum")
    val pillClockStyle = YY.font(11f, tnum = true).copy(
        fontSize = 11.sp,
        lineHeight = 13.sp,
        platformStyle = tightNoPad,
    )

    fun Modifier.capsuleSurface(): Modifier = this
        .capsuleGlassShadow(dark = dark, eink = eink)
        .clip(CircleShape)
        .then(if (!eink && haze != null) Modifier.hazeBlur(HazeInput.Sources(haze), hazeStyle) else Modifier)
        .background(glassGradient)
        .border(0.75.dp, capsuleBorder, CircleShape)
        .drawBehind {
            if (!eink) {
                drawRoundRect(
                    brush = Brush.verticalGradient(
                        0f to topHighlight,
                        0.45f to Color.Transparent,
                    ),
                    cornerRadius = CornerRadius(size.height / 2f),
                    style = Stroke(width = 1.dp.toPx()),
                )
            }
        }

    AnimatedContent(
        targetState = collapsed,
        modifier = modifier.fillMaxWidth().then(mistBackdrop),
        transitionSpec = {
            if (reduce || eink) {
                fadeIn(tween(120)) togetherWith fadeOut(tween(90))
            } else {
                (fadeIn(tween(160, delayMillis = 45)) + scaleIn(tween(180, delayMillis = 35), initialScale = 0.96f)) togetherWith
                    (fadeOut(tween(90)) + scaleOut(tween(90), targetScale = 0.96f))
            }
        },
        label = "nowPlayingBarMode",
    ) { isCollapsed ->
        if (isCollapsed) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(end = 16.dp, top = 10.dp, bottom = 10.dp),
                horizontalArrangement = Arrangement.End,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Row(
                    modifier = Modifier
                        .height(40.dp)
                        .capsuleSurface()
                        .padding(start = 6.dp, end = 4.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(2.dp),
                ) {
                    Row(
                        modifier = Modifier
                            .height(40.dp)
                            .clip(CircleShape)
                            .clickable(onClickLabel = t("展开播放条"), role = Role.Button) {
                                onCollapsedChange(false)
                            }
                            .padding(end = 4.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(5.dp),
                    ) {
                        Box(Modifier.size(28.dp), contentAlignment = Alignment.Center) {
                            Canvas(Modifier.size(28.dp)) {
                                val stroke = Stroke(width = 1.8.dp.toPx(), cap = StrokeCap.Round)
                                drawArc(trackColor, startAngle = 0f, sweepAngle = 360f, useCenter = false, style = stroke)
                                drawArc(
                                    accentColor,
                                    startAngle = -90f,
                                    sweepAngle = maxOf(0.02f, clampedProgress) * 360f,
                                    useCenter = false,
                                    style = stroke,
                                )
                            }
                            cover(true)
                        }
                        if (!clock.isNullOrEmpty()) {
                            Text(
                                clock,
                                style = pillClockStyle,
                                color = YY.c.t2,
                                maxLines = 1,
                            )
                        }
                        Icon(
                            Icons.chevronUp,
                            contentDescription = t("展开播放条"),
                            tint = YY.c.t3,
                            modifier = Modifier.size(12.dp),
                        )
                    }

                    val playLabel = if (isPlaying) t("暂停") else t("接着听")
                    Box(
                        modifier = Modifier
                            .size(30.dp)
                            .clip(CircleShape)
                            .pressable(label = playLabel, scale = 0.90f) { onTogglePlay() },
                        contentAlignment = Alignment.Center,
                    ) {
                        Icon(
                            if (isPlaying) Icons.pauseOutline else Icons.playOutline,
                            contentDescription = playLabel,
                            tint = YY.c.t1,
                            modifier = Modifier.size(14.dp),
                        )
                    }

                    if (!isPlaying && onDismiss != null) {
                        Box(
                            modifier = Modifier
                                .size(26.dp)
                                .clip(CircleShape)
                                .clickable(onClickLabel = t("关闭播放条"), role = Role.Button) { onDismiss() },
                            contentAlignment = Alignment.Center,
                        ) {
                            Icon(
                                Icons.close,
                                contentDescription = t("关闭播放条"),
                                tint = YY.c.t3,
                                modifier = Modifier.size(12.dp),
                            )
                        }
                    }
                }
            }
        } else {
            val density = LocalDensity.current
            val foldThresholdPx = with(density) { 56.dp.toPx() }
            var dragX by remember { mutableFloatStateOf(0f) }

            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(start = 20.dp, end = 20.dp, top = 10.dp, bottom = 10.dp)
                    .offset { IntOffset(dragX.roundToInt(), 0) }
                    .alpha((1f - dragX / (foldThresholdPx * 3.2f)).coerceIn(0.45f, 1f))
                    .pointerInput(Unit) {
                        detectHorizontalDragGestures(
                            onDragEnd = {
                                if (dragX > foldThresholdPx) {
                                    dragX = 0f
                                    onCollapsedChange(true)
                                } else {
                                    dragX = 0f
                                }
                            },
                            onDragCancel = { dragX = 0f },
                            onHorizontalDrag = { _, dragAmount ->
                                val next = dragX + dragAmount * 0.72f
                                dragX = next.coerceAtLeast(0f)
                            },
                        )
                    },
            ) {
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(44.dp)
                        .capsuleSurface(),
                ) {
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(44.dp)
                            .padding(start = 8.dp, end = 6.dp, bottom = 1.5.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(2.dp),
                    ) {
                        Row(
                            modifier = Modifier
                                .weight(1f)
                                .height(42.dp)
                                .clickable(onClickLabel = t("回到正在读的页"), role = Role.Button) { onOpen() },
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            cover(false)
                            Column(
                                modifier = Modifier.weight(1f),
                                verticalArrangement = Arrangement.spacedBy(1.5.dp),
                            ) {
                                Text(
                                    title,
                                    style = titleStyle,
                                    color = YY.c.t1,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                )
                                Row(
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.spacedBy(5.dp),
                                ) {
                                    if (!clock.isNullOrEmpty()) {
                                        Text(
                                            clock,
                                            style = clockStyle,
                                            color = YY.c.t3,
                                            maxLines = 1,
                                        )
                                        Text(
                                            "·",
                                            style = subStyle,
                                            color = YY.c.t3.copy(alpha = 0.7f),
                                            maxLines = 1,
                                        )
                                    }
                                    NowPlayingMicroWave(playing = isPlaying, color = accentColor, eink = eink)
                                    Text(
                                        sourceName,
                                        style = subStyle,
                                        color = YY.c.t3,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis,
                                    )
                                }
                            }
                        }

                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(1.dp),
                        ) {
                            val playLabel = if (isPlaying) t("暂停") else t("接着听")
                            Box(
                                modifier = Modifier
                                    .defaultMinSize(minWidth = 32.dp, minHeight = 32.dp)
                                    .clip(CircleShape)
                                    .pressable(label = playLabel, scale = 0.90f) { onTogglePlay() },
                                contentAlignment = Alignment.Center,
                            ) {
                                Icon(
                                    if (isPlaying) Icons.pauseOutline else Icons.playOutline,
                                    contentDescription = playLabel,
                                    tint = YY.c.t1,
                                    modifier = Modifier.size(14.5.dp),
                                )
                            }

                            if (extraAction != null) {
                                extraAction()
                            }

                            if (isPlaying || onDismiss == null) {
                                Box(
                                    modifier = Modifier
                                        .defaultMinSize(minWidth = 28.dp, minHeight = 32.dp)
                                        .clip(CircleShape)
                                        .clickable(onClickLabel = t("收起播放条"), role = Role.Button) {
                                            onCollapsedChange(true)
                                        },
                                    contentAlignment = Alignment.Center,
                                ) {
                                    Icon(
                                        Icons.chevronDown,
                                        contentDescription = t("收起播放条"),
                                        tint = YY.c.t3,
                                        modifier = Modifier.size(13.dp),
                                    )
                                }
                            } else {
                                Box(
                                    modifier = Modifier
                                        .defaultMinSize(minWidth = 28.dp, minHeight = 32.dp)
                                        .clip(CircleShape)
                                        .clickable(onClickLabel = t("关闭播放条"), role = Role.Button) {
                                            onDismiss()
                                        },
                                    contentAlignment = Alignment.Center,
                                ) {
                                    Icon(
                                        Icons.close,
                                        contentDescription = t("关闭播放条"),
                                        tint = YY.c.t3,
                                        modifier = Modifier.size(12.5.dp),
                                    )
                                }
                            }
                        }
                    }

                    // Whisper-thin 1.5dp inset bottom hairline progress filament (left/right 24dp, bottom 2dp)
                    Box(
                        modifier = Modifier
                            .align(Alignment.BottomCenter)
                            .fillMaxWidth()
                            .padding(start = 24.dp, end = 24.dp, bottom = 2.dp)
                            .height(1.5.dp)
                            .drawBehind {
                                val r = CornerRadius(size.height / 2f)
                                drawRoundRect(trackColor, cornerRadius = r)
                                if (clampedProgress > 0f) {
                                    drawRoundRect(
                                        accentColor,
                                        size = Size(maxOf(3.dp.toPx(), size.width * clampedProgress), size.height),
                                        cornerRadius = r,
                                    )
                                }
                            },
                    )
                }
            }
        }
    }
}

@Composable
private fun NowPlayingMicroWave(playing: Boolean, color: Color, eink: Boolean) {
    val animate = playing && !eink && !YYMotion.isReduceMotion()
    val h1: Float
    val h2: Float
    val h3: Float
    if (animate) {
        val inf = rememberInfiniteTransition(label = "npWave")
        h1 = inf.animateFloat(3f, 8f, infiniteRepeatable(tween(720, easing = FastOutSlowInEasing), RepeatMode.Reverse), label = "w1").value
        h2 = inf.animateFloat(8.5f, 3.2f, infiniteRepeatable(tween(580, easing = FastOutSlowInEasing), RepeatMode.Reverse), label = "w2").value
        h3 = inf.animateFloat(3.5f, 7.5f, infiniteRepeatable(tween(840, easing = FastOutSlowInEasing), RepeatMode.Reverse), label = "w3").value
    } else if (playing) {
        h1 = 5.2f; h2 = 7.8f; h3 = 4.4f
    } else {
        h1 = 2.8f; h2 = 4.2f; h3 = 2.8f
    }
    Row(
        modifier = Modifier.height(9.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(1.8.dp),
    ) {
        Box(Modifier.width(1.6.dp).height(h1.dp).clip(CircleShape).background(color))
        Box(Modifier.width(1.6.dp).height(h2.dp).clip(CircleShape).background(color))
        Box(Modifier.width(1.6.dp).height(h3.dp).clip(CircleShape).background(color))
    }
}
