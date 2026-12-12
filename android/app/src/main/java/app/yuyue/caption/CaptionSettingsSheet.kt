package app.yuyue.caption

import android.annotation.SuppressLint
import android.graphics.Color as AndroidColor
import android.webkit.WebView
import android.webkit.WebViewClient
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
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import app.yuyue.design.Icons
import app.yuyue.design.YY
import app.yuyue.design.YYSheetDragHandle
import app.yuyue.design.YYSheetHeader
import app.yuyue.design.YYSlider
import app.yuyue.library.Library
import app.yuyue.reader.FontShelf
import app.yuyue.t
import uniffi.yuyue_core.CaptionSubMode
import uniffi.yuyue_core.CaptionTriggerMode
import uniffi.yuyue_core.CaptionWeightMode
import kotlin.math.roundToInt

// Chrome follows the app's 主题色 (YY.tint), like the rest of settings.

private val LiteraryAccents = listOf(
    "默认" to "",
    "烟青" to "#3D566E",
    "松翠" to "#31C27C",
    "天青" to "#5B9BD5",
    "琥珀" to "#D99B43",
    "梅红" to "#C76B7E",
    "素银" to "#8FA9C2",
)

/** Compact entry row inside 设置 → 朗读 (matching ReadHighlightSettingsRow). */
@Composable
fun CaptionSettingsRow(
    library: Library,
    tick: Int,
    onOpen: () -> Unit,
) {
    val _t = tick
    val _lib = library
    val context = LocalContext.current
    val s = CaptionManager.settings
    val info = CaptionManager.styleInfo(s.style)
    val accent = YY.tint.accent

    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clickable(onClick = onOpen)
            .padding(vertical = YY.s(10)),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(YY.s(10)),
    ) {
        Box(
            modifier = Modifier
                .size(YY.s(28))
                .clip(RoundedCornerShape(YY.s(8)))
                .background(accent.copy(alpha = 0.14f)),
            contentAlignment = Alignment.Center,
        ) {
            Text("词", style = YY.font(13f, FontWeight.SemiBold), color = accent)
        }
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(YY.s(2))) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(YY.s(6))) {
                Text(t("桌面书词"), style = YY.font(12f, FontWeight.Medium), color = YY.c.t1)
                Text(
                    t(info.name),
                    style = YY.font(9.5f, FontWeight.Medium),
                    color = accent,
                    modifier = Modifier
                        .clip(CircleShape)
                        .background(accent.copy(alpha = 0.12f))
                        .padding(horizontal = YY.s(6), vertical = YY.s(1.5f)),
                )
            }
            Text(
                if (s.enabled) "${t(info.tag)} · ${CaptionManager.triggerModeLabel(s.triggerMode)}"
                else t("17 款悬浮书词样式、锁定穿透与一键金句划线"),
                style = YY.font(10f),
                color = YY.c.t3,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        Switch(
            checked = s.enabled,
            onCheckedChange = { on -> CaptionManager.setEnabledFromUI(context, on) },
            colors = SwitchDefaults.colors(checkedTrackColor = YY.tint.fill, checkedThumbColor = YY.c.card, uncheckedTrackColor = YY.c.inset, uncheckedBorderColor = YY.c.line),
        )
        Icon(Icons.chevronRight, contentDescription = null, tint = YY.c.t3, modifier = Modifier.size(YY.s(13)))
    }
}

@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
fun CaptionSettingsSheet(
    library: Library,
    dismiss: () -> Unit,
) {
    val _lib = library
    val context = LocalContext.current
    val s = CaptionManager.settings
    val rev = CaptionManager.revision
    val info = CaptionManager.styleInfo(s.style)
    val accent = YY.tint.accent
    val initialLight = !YY.dark
    var lightPreview by remember { mutableStateOf(initialLight) }

    ModalBottomSheet(
        onDismissRequest = dismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = YY.c.bg,
        dragHandle = { YYSheetDragHandle(bottom = 2.dp) },
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 16.dp)
                .padding(bottom = 32.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp),
        ) {
            YYSheetHeader(t("桌面书词"), t("17 款样式 · 跨端同步"), dismiss)

            // Live WebView 样张 preview
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(14.dp))
                    .background(YY.c.card)
                    .border(0.5.dp, YY.c.line, RoundedCornerShape(14.dp))
                    .padding(12.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                val previewHeight = if (info.isVertical) 210.dp else 132.dp
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(previewHeight)
                        .clip(RoundedCornerShape(12.dp))
                        .background(
                            Brush.linearGradient(
                                if (lightPreview) listOf(Color(0xFFEEF1F6), Color(0xFFE3E8F0))
                                else listOf(Color(0xFF13161B), Color(0xFF1B1F27)),
                            ),
                        )
                        .padding(10.dp),
                    contentAlignment = Alignment.Center,
                ) {
                    val cardBg = if (lightPreview) Color.White else Color(0xFF16171A)
                    val cardBorder = if (lightPreview) Color(0x1518181B) else Color(0x18FFFFFF)
                    val cardShape = RoundedCornerShape(16.dp)
                    Box(
                        modifier = Modifier
                            .then(if (info.isVertical) Modifier.width(164.dp) else Modifier.fillMaxWidth())
                            .fillMaxSize()
                            .clip(cardShape)
                            .background(cardBg)
                            .border(0.8.dp, cardBorder, cardShape)
                            .padding(horizontal = 10.dp, vertical = 6.dp),
                    ) {
                        // A vertical style changes the canvas height; a fresh WebView lays the style out at the new size.
                        key(info.isVertical) {
                            CaptionPreviewWebView(
                                json = remember(rev, lightPreview) {
                                    CaptionManager.buildBridgeJson(
                                        lightBg = lightPreview,
                                        lit = false,
                                        previewMode = true,
                                        compact = true,
                                        overridePlaying = true,
                                    )
                                },
                                modifier = Modifier.fillMaxSize(),
                            )
                        }
                    }
                }

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    ChipPill(
                        label = if (lightPreview) t("日间桌面") else t("夜间桌面"),
                        selected = false,
                        accent = accent,
                    ) { lightPreview = !lightPreview }
                    ChipPill(
                        label = t("恢复默认"),
                        selected = false,
                        accent = accent,
                    ) {
                        CaptionManager.resetCurrentStyleDefaults()
                    }
                    Spacer(Modifier.weight(1f))
                    val hasPerm = CaptionManager.canDrawOverlays(context)
                    ChipPill(
                        label = when {
                            !hasPerm -> t("授予悬浮窗权限")
                            CaptionManager.overlayVisible -> t("关闭悬浮书词")
                            else -> t("开启悬浮书词")
                        },
                        selected = CaptionManager.overlayVisible,
                        accent = accent,
                    ) { CaptionManager.toggleOverlay(context) }
                }
            }

            // Section 1: all styles in one 4-column grid (as Apple's CaptionStylePicker)
            Text(t("样式"), style = YY.font(12f, FontWeight.SemiBold), color = YY.c.t1)
            CaptionStylePicker(columns = 4)

            // Section 2: Font & Optics (reusing Yuyue FontShelf)
            Text(t("字形与光学"), style = YY.font(12f, FontWeight.SemiBold), color = YY.c.t1)
            val fontIds = remember(FontShelf.version) {
                (listOf("system", "serif", "wenkai") + FontShelf.files.map { "file:$it" }).distinct()
            }
            FlowRow(
                horizontalArrangement = Arrangement.spacedBy(6.dp),
                verticalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                for (fid in fontIds) {
                    ChipPill(
                        label = FontShelf.name(fid),
                        selected = s.fontId == fid,
                        accent = accent,
                    ) {
                        FontShelf.ensure(fid)
                        CaptionManager.updateSettings { it.copy(fontId = fid) }
                    }
                }
            }

            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(t("字号"), style = YY.font(11.5f), color = YY.c.t2)
                YYSlider(
                    value = s.fontSize.toFloat(),
                    onChange = { v -> CaptionManager.updateSettings { it.copy(fontSize = v.roundToInt().coerceIn(14, 56).toUShort()) } },
                    range = 14f..56f,
                    modifier = Modifier.weight(1f),
                    description = t("字号"),
                    state = "${s.fontSize}px",
                )
                Text("${s.fontSize}px", style = YY.font(11f), color = YY.c.t2)
            }

            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(t("行数"), style = YY.font(11.5f), color = YY.c.t2)
                ChipPill(t("单行"), s.rows.toInt() == 1, accent) { CaptionManager.updateSettings { it.copy(rows = 1u) } }
                ChipPill(t("双行"), s.rows.toInt() == 2, accent) { CaptionManager.updateSettings { it.copy(rows = 2u) } }
            }

            if (s.rows.toInt() >= 2) {
                FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    for (mode in CaptionSubMode.entries) {
                        ChipPill(CaptionManager.subModeLabel(mode), s.subMode == mode, accent) {
                            CaptionManager.updateSettings { it.copy(subMode = mode) }
                        }
                    }
                }
            }

            FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                for ((label, hex) in LiteraryAccents) {
                    ChipPill(t(label), s.accentHex.equals(hex, ignoreCase = true), accent) {
                        CaptionManager.updateSettings { it.copy(accentHex = hex) }
                    }
                }
            }

            // Section 3: Behavior & Lock Pass-through
            Text(t("伴听与穿透"), style = YY.font(12f, FontWeight.SemiBold), color = YY.c.t1)
            FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                for (tm in CaptionTriggerMode.entries) {
                    ChipPill(CaptionManager.triggerModeLabel(tm), s.triggerMode == tm, accent) {
                        CaptionManager.updateSettings { it.copy(triggerMode = tm) }
                    }
                }
            }
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                ChipPill(
                    label = if (CaptionManager.locked) t("已锁定穿透（点此解锁）") else t("锁定触摸穿透"),
                    selected = CaptionManager.locked,
                    accent = accent,
                ) { CaptionManager.updateLocked(!CaptionManager.locked) }
                ChipPill(
                    label = t("暂停 8 秒淡隐"),
                    selected = s.hideOnPause,
                    accent = accent,
                ) { CaptionManager.updateSettings { it.copy(hideOnPause = !it.hideOnPause) } }
            }
            FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                ChipPill(t("电子书"), s.sourceBook, accent) { CaptionManager.updateSettings { it.copy(sourceBook = !it.sourceBook) } }
                ChipPill(t("有声书"), s.sourceAudiobook, accent) { CaptionManager.updateSettings { it.copy(sourceAudiobook = !it.sourceAudiobook) } }
                ChipPill(t("播客"), s.sourcePodcast, accent) { CaptionManager.updateSettings { it.copy(sourcePodcast = !it.sourcePodcast) } }
                ChipPill("PDF", s.sourcePdf, accent) { CaptionManager.updateSettings { it.copy(sourcePdf = !it.sourcePdf) } }
            }

            // Section 4: Presets
            Text(t("书斋预设"), style = YY.font(12f, FontWeight.SemiBold), color = YY.c.t1)
            FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                for (preset in CaptionManager.presets) {
                    ChipPill("${t(preset.name)} · ${t(preset.subtitle)}", false, accent) {
                        CaptionManager.updateSettings(preset.apply)
                    }
                }
            }

            // Weight quick select
            FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                val weights = listOf(
                    CaptionWeightMode.AUTO to t("跟随样式"),
                    CaptionWeightMode.REGULAR to t("常规"),
                    CaptionWeightMode.MEDIUM to t("中等"),
                    CaptionWeightMode.SEMIBOLD to t("偏粗"),
                    CaptionWeightMode.BOLD to t("粗体"),
                )
                for ((wm, label) in weights) {
                    ChipPill(label, s.weightMode == wm, accent) {
                        CaptionManager.updateSettings { it.copy(weightMode = wm) }
                    }
                }
            }
        }
    }
}

/** Every style in one uniform grid, 竖笺 last like any other card; one card look everywhere. */
@Composable
fun CaptionStylePicker(columns: Int = 4) {
    val _rev = CaptionManager.revision
    val selected = CaptionManager.settings.style
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        for (row in CaptionManager.allStyles.chunked(columns)) {
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                for (st in row) {
                    CaptionStyleCard(st, st.id == selected, Modifier.weight(1f)) {
                        CaptionManager.updateSettings { it.copy(style = st.id) }
                    }
                }
                repeat(columns - row.size) { Spacer(Modifier.weight(1f)) }
            }
        }
    }
}

/** One style tile: name + signature dot, short tag below. Selected = the app tint, 1.5dp. */
@Composable
private fun CaptionStyleCard(st: CaptionStyleInfo, selected: Boolean, modifier: Modifier, onClick: () -> Unit) {
    val accent = YY.tint.accent
    val shape = RoundedCornerShape(10.dp)
    Column(
        modifier = modifier
            .clip(shape)
            .background(if (selected) accent.copy(alpha = 0.06f) else YY.c.inset)
            .then(if (selected) Modifier.border(1.5.dp, accent, shape) else Modifier)
            .clickable(onClick = onClick)
            .padding(horizontal = 9.dp, vertical = 7.dp),
        verticalArrangement = Arrangement.spacedBy(2.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                t(st.name),
                style = YY.font(12f, if (selected) FontWeight.SemiBold else FontWeight.Medium),
                color = YY.c.t1,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f),
            )
            Spacer(Modifier.width(2.dp))
            Box(Modifier.size(6.dp).clip(CircleShape).background(Color(st.signatureColor)))
        }
        Text(t(st.tag), style = YY.font(10f), color = YY.c.t3, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@Composable
private fun ChipPill(
    label: String,
    selected: Boolean,
    accent: Color,
    onClick: () -> Unit,
) {
    @Suppress("UNUSED_PARAMETER")
    val unusedAccent = accent
    Text(
        text = label,
        style = YY.font(11f, if (selected) FontWeight.SemiBold else FontWeight.Normal),
        color = if (selected) Color.White else YY.c.t1,
        modifier = Modifier
            .clip(RoundedCornerShape(8.dp))
            .background(if (selected) YY.tint.fill else YY.c.inset)
            .then(
                if (selected) Modifier
                else Modifier.border(0.5.dp, YY.c.line.copy(alpha = 0.6f), RoundedCornerShape(8.dp)),
            )
            .clickable(onClick = onClick)
            .padding(horizontal = 10.dp, vertical = 6.dp),
    )
}

@SuppressLint("SetJavaScriptEnabled")
@Composable
private fun CaptionPreviewWebView(
    json: String,
    modifier: Modifier = Modifier,
) {
    var webViewRef by remember { mutableStateOf<WebView?>(null) }
    var loaded by remember { mutableStateOf(false) }

    LaunchedEffect(json, loaded) {
        if (loaded) {
            webViewRef?.evaluateJavascript("window.yyCaption&&window.yyCaption.updateState($json);window.yyCaption&&window.yyCaption.setDemo(true);", null)
        }
    }

    DisposableEffect(Unit) {
        onDispose {
            webViewRef?.let { wv ->
                runCatching { wv.evaluateJavascript("window.yyCaption&&window.yyCaption.setDemo(false);", null) }
                runCatching { wv.stopLoading() }
                runCatching { wv.destroy() }
            }
            webViewRef = null
            loaded = false
        }
    }

    AndroidView(
        modifier = modifier,
        factory = { ctx ->
            WebView(ctx).apply {
                setBackgroundColor(AndroidColor.TRANSPARENT)
                settings.javaScriptEnabled = true
                settings.allowFileAccess = true
                webViewClient = object : WebViewClient() {
                    override fun onPageFinished(view: WebView?, url: String?) {
                        loaded = true
                        view?.evaluateJavascript("window.yyCaption&&window.yyCaption.updateState($json);window.yyCaption&&window.yyCaption.setDemo(true);", null)
                    }
                }
                loadUrl("file:///android_asset/caption.html")
                webViewRef = this
            }
        },
    )
}
