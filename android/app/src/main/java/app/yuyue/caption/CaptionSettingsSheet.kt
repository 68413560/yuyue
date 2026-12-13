package app.yuyue.caption

import android.annotation.SuppressLint
import android.graphics.Color as AndroidColor
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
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
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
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
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import app.yuyue.design.Icons
import app.yuyue.design.TabIcons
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
            Text(t("词"), style = YY.font(13f, FontWeight.SemiBold), color = accent)
        }
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(YY.s(2))) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(YY.s(6))) {
                Text(t("悬浮书词"), style = YY.font(12f, FontWeight.Medium), color = YY.c.t1)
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
    val _catRev = CaptionManager.catalogRevision
    val backdrop = CaptionManager.backdrop
    val backdropOpacity = CaptionManager.backdropOpacity
    val showCover = CaptionManager.showCover
    val info = CaptionManager.styleInfo(s.style)
    val accent = YY.tint.accent
    val initialLight = !YY.dark
    var lightPreview by remember { mutableStateOf(initialLight) }
    var pickerExpanded by remember { mutableStateOf(false) }
    var pickerQuery by remember { mutableStateOf("") }
    var pickerFilter by remember { mutableStateOf<CaptionBookFilter>(CaptionBookFilter.All) }

    LaunchedEffect(Unit) {
        if (CaptionManager.catalogBooks.isEmpty()) {
            CaptionManager.refreshCatalog()
        }
    }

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
            YYSheetHeader(t("悬浮书词"), t("17 款样式 · 跨端同步"), dismiss)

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
                    val alpha = backdropOpacity.toFloat().coerceIn(0.45f, 0.96f)
                    val backdropDark = backdrop.isDarkSurface(systemDark = !lightPreview)
                    val cardBg = when (backdrop) {
                        CaptionBackdropPreset.OBSIDIAN -> Color(0xFF12141A).copy(alpha = alpha)
                        CaptionBackdropPreset.PAPER -> Color(0xFFF8F3E9).copy(alpha = alpha)
                        CaptionBackdropPreset.PINE -> Color(0xFF15231D).copy(alpha = alpha)
                        CaptionBackdropPreset.INDIGO -> Color(0xFF161F2F).copy(alpha = alpha)
                        CaptionBackdropPreset.FROST -> (if (backdropDark) Color(0xFF1A1C23) else Color(0xFFF6F6F9)).copy(alpha = alpha)
                    }
                    val cardBorder = when (backdrop) {
                        CaptionBackdropPreset.PAPER -> Color(0x287C5A38)
                        CaptionBackdropPreset.PINE -> Color(0x28D6ECE0)
                        CaptionBackdropPreset.INDIGO -> Color(0x28BAD8FF)
                        CaptionBackdropPreset.OBSIDIAN -> Color(0x1EFFFFFF)
                        CaptionBackdropPreset.FROST -> if (backdropDark) Color(0x1EFFFFFF) else Color(0x1818181B)
                    }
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
                                json = remember(rev, lightPreview, backdrop) {
                                    CaptionManager.buildBridgeJson(
                                        lightBg = !backdropDark,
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
                        label = if (lightPreview) t("浅色背景") else t("深色背景"),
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

            // Section 0: Companion active book + inline Book & Booklist Switcher
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(12.dp))
                    .background(YY.c.card)
                    .border(0.5.dp, YY.c.line, RoundedCornerShape(12.dp))
                    .padding(12.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    Box(
                        modifier = Modifier
                            .size(28.dp)
                            .clip(RoundedCornerShape(8.dp))
                            .background(accent.copy(alpha = 0.12f)),
                        contentAlignment = Alignment.Center,
                    ) {
                        Icon(
                            if (CaptionManager.isSessionActive) TabIcons.shelfOn else TabIcons.shelf,
                            contentDescription = null,
                            tint = accent,
                            modifier = Modifier.size(15.dp),
                        )
                    }
                    Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                        Text(
                            if (CaptionManager.isSessionActive) CaptionManager.line.bookTitle else t("暂未朗读"),
                            style = YY.font(12.5f, FontWeight.SemiBold),
                            color = YY.c.t1,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                        Text(
                            when {
                                CaptionManager.isSessionActive && CaptionManager.isPlaying -> t("正在后台伴听")
                                CaptionManager.isSessionActive -> t("已暂停伴听")
                                else -> t("从书单挑一本书，直接开始后台伴听")
                            },
                            style = YY.font(10.5f),
                            color = YY.c.t3,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                    ChipPill(
                        label = when {
                            pickerExpanded -> t("收起书单")
                            CaptionManager.isSessionActive -> t("换书")
                            else -> t("选书听书")
                        },
                        selected = pickerExpanded,
                        accent = accent,
                    ) {
                        if (!pickerExpanded && CaptionManager.catalogBooks.isEmpty()) CaptionManager.refreshCatalog()
                        pickerExpanded = !pickerExpanded
                    }
                }

                if (pickerExpanded) {
                    val allBooks = CaptionManager.catalogBooks
                    val collections = CaptionManager.catalogCollections
                    val total = allBooks.size
                    val readingCount = allBooks.count { it.status == uniffi.yuyue_core.ReadingStatus.READING }
                    val audioCount = allBooks.count { it.format == uniffi.yuyue_core.BookFormat.AUDIO }
                    val filtered = CaptionManager.filterCatalog(allBooks, pickerFilter, pickerQuery)

                    if (allBooks.isNotEmpty()) {
                        Box(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clip(RoundedCornerShape(9.dp))
                                .background(YY.c.bg)
                                .border(0.5.dp, YY.c.line, RoundedCornerShape(9.dp))
                                .padding(horizontal = 10.dp, vertical = 8.dp),
                        ) {
                            if (pickerQuery.isEmpty()) {
                                Text(t("搜索书名或作者…"), style = YY.font(11.5f), color = YY.c.t3)
                            }
                            BasicTextField(
                                value = pickerQuery,
                                onValueChange = { pickerQuery = it },
                                singleLine = true,
                                textStyle = YY.font(11.5f).copy(color = YY.c.t1),
                                cursorBrush = SolidColor(accent),
                                modifier = Modifier.fillMaxWidth(),
                            )
                        }

                        // Porcelain-capsule filter chips matching 笔记 & 生词本 (`ShelfFilterChip`)
                        val idleFill = if (YY.dark) Color.White.copy(alpha = 0.045f) else Color(0x0B2A2B2E)
                        val selectedBorder = if (YY.dark) Color.White.copy(alpha = 0.08f) else YY.c.line
                        val countBadgeFill = if (YY.dark) Color.White.copy(alpha = 0.09f) else Color(0xFFF1EFEA)
                        val countBadgeText = if (YY.dark) Color(0xFFBDB9B4) else Color(0xFF5E5B57)
                        val statusTabs = buildList<Triple<String, Int, CaptionBookFilter>> {
                            add(Triple(t("全部"), total, CaptionBookFilter.All))
                            if (readingCount > 0) add(Triple(t("在读"), readingCount, CaptionBookFilter.Reading))
                            if (audioCount > 0) add(Triple(t("有声书"), audioCount, CaptionBookFilter.Audiobook))
                        }
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .horizontalScroll(rememberScrollState()),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                        ) {
                            @Composable
                            fun PorcelainChip(label: String, count: Int, flt: CaptionBookFilter) {
                                val selected = pickerFilter == flt
                                Row(
                                    modifier = Modifier
                                        .height(27.dp)
                                        .clip(CircleShape)
                                        .background(if (selected) YY.c.card else idleFill)
                                        .then(if (selected) Modifier.border(0.5.dp, selectedBorder, CircleShape) else Modifier)
                                        .clickable {
                                            pickerFilter = if (selected && flt != CaptionBookFilter.All) CaptionBookFilter.All else flt
                                        }
                                        .padding(start = 12.dp, end = 8.dp),
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.spacedBy(5.dp),
                                ) {
                                    Text(
                                        label,
                                        style = YY.font(11.5f, if (selected) FontWeight.SemiBold else FontWeight.Normal),
                                        color = if (selected) YY.c.t1 else YY.c.t2,
                                        maxLines = 1,
                                    )
                                    Box(
                                        modifier = Modifier
                                            .clip(CircleShape)
                                            .then(if (selected) Modifier.background(countBadgeFill) else Modifier)
                                            .padding(horizontal = 5.dp, vertical = 1.dp),
                                        contentAlignment = Alignment.Center,
                                    ) {
                                        Text(
                                            "$count",
                                            style = YY.font(10f, if (selected) FontWeight.Medium else FontWeight.Normal),
                                            color = if (selected) countBadgeText else YY.c.t3,
                                            maxLines = 1,
                                        )
                                    }
                                }
                            }
                            for ((label, count, flt) in statusTabs) {
                                PorcelainChip(label, count, flt)
                            }
                            if (collections.isNotEmpty()) {
                                Box(
                                    modifier = Modifier
                                        .padding(horizontal = 2.dp)
                                        .width(0.5.dp)
                                        .height(16.dp)
                                        .background(YY.c.line),
                                )
                                for (col in collections) {
                                    PorcelainChip(col.name, col.count, CaptionBookFilter.Collection(col.id))
                                }
                            }
                        }
                    }

                    if (filtered.isEmpty()) {
                        Text(
                            if (allBooks.isEmpty()) t("书架还没有可朗读的书") else t("没有找到匹配的书籍"),
                            style = YY.font(11.5f),
                            color = YY.c.t3,
                            modifier = Modifier.padding(vertical = 12.dp),
                        )
                    } else {
                        Column(
                            modifier = Modifier
                                .fillMaxWidth()
                                .heightIn(max = 220.dp)
                                .verticalScroll(rememberScrollState()),
                            verticalArrangement = Arrangement.spacedBy(4.dp),
                        ) {
                            for (book in filtered) {
                                val isActive = CaptionManager.activeBookId == book.id
                                val isPlaying = isActive && CaptionManager.isPlaying
                                val (bgInt, inkInt, _) = CaptionManager.clothToneColors(book.title.ifBlank { book.id })
                                Row(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .clip(RoundedCornerShape(9.dp))
                                        .background(if (isActive) accent.copy(alpha = 0.10f) else YY.c.inset.copy(alpha = 0.55f))
                                        .clickable {
                                            pickerExpanded = false
                                            CaptionManager.switchToBook(book.id, context)
                                            if (s.enabled && CaptionManager.canDrawOverlays(context) && !CaptionManager.overlayVisible) {
                                                CaptionManager.startOverlay(context, manual = true)
                                            }
                                        }
                                        .padding(horizontal = 8.dp, vertical = 7.dp),
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.spacedBy(9.dp),
                                ) {
                                    Box(
                                        modifier = Modifier
                                            .size(width = 26.dp, height = 36.dp)
                                            .clip(RoundedCornerShape(4.dp))
                                            .background(Color(bgInt)),
                                        contentAlignment = Alignment.Center,
                                    ) {
                                        Text(
                                            book.title.take(2),
                                            style = YY.font(8.5f, FontWeight.Medium),
                                            color = Color(inkInt),
                                            maxLines = 1,
                                        )
                                    }
                                    Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                                        Text(
                                            if (isActive) "${book.title} · ${if (isPlaying) t("正在朗读") else t("已暂停")}" else book.title,
                                            style = YY.font(12f, if (isActive) FontWeight.SemiBold else FontWeight.Medium),
                                            color = if (isActive) accent else YY.c.t1,
                                            maxLines = 1,
                                            overflow = TextOverflow.Ellipsis,
                                        )
                                        Text(
                                            book.metaLabel(),
                                            style = YY.font(10f),
                                            color = YY.c.t3,
                                            maxLines = 1,
                                            overflow = TextOverflow.Ellipsis,
                                        )
                                    }
                                    Text(
                                        if (isPlaying) "❚❚" else "▶",
                                        style = YY.font(11f, FontWeight.SemiBold),
                                        color = if (isActive) accent else YY.c.t2,
                                    )
                                }
                            }
                        }
                    }
                }
            }

            // Section 1: all styles in one 4-column grid (as Apple's CaptionStylePicker)
            Text(t("样式"), style = YY.font(12f, FontWeight.SemiBold), color = YY.c.t1)
            CaptionStylePicker(columns = 4)

            // Section 1b: Card backdrop material, opacity, and standing cover toggle
            Text(t("卡片背景"), style = YY.font(12f, FontWeight.SemiBold), color = YY.c.t1)
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                for (preset in CaptionBackdropPreset.entries) {
                    val selected = backdrop == preset
                    val swatch = when (preset) {
                        CaptionBackdropPreset.FROST -> listOf(Color(0xFFF6F7FA), Color(0xFFDFE4EC))
                        CaptionBackdropPreset.OBSIDIAN -> listOf(Color(0xFF222530), Color(0xFF11131A))
                        CaptionBackdropPreset.PAPER -> listOf(Color(0xFFF9F4EB), Color(0xFFEDE4D2))
                        CaptionBackdropPreset.PINE -> listOf(Color(0xFF21362C), Color(0xFF13211A))
                        CaptionBackdropPreset.INDIGO -> listOf(Color(0xFF202D42), Color(0xFF141C2C))
                    }
                    val tileShape = RoundedCornerShape(9.dp)
                    Column(
                        modifier = Modifier
                            .weight(1f)
                            .clip(tileShape)
                            .background(if (selected) accent.copy(alpha = 0.06f) else YY.c.inset)
                            .then(if (selected) Modifier.border(1.5.dp, accent, tileShape) else Modifier)
                            .clickable { CaptionManager.updateBackdrop(preset) }
                            .padding(horizontal = 5.dp, vertical = 6.dp),
                        horizontalAlignment = Alignment.CenterHorizontally,
                        verticalArrangement = Arrangement.spacedBy(4.dp),
                    ) {
                        Box(
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(18.dp)
                                .clip(RoundedCornerShape(5.dp))
                                .background(Brush.linearGradient(swatch))
                                .border(0.6.dp, YY.c.line.copy(alpha = 0.5f), RoundedCornerShape(5.dp)),
                        )
                        Text(
                            t(preset.label),
                            style = YY.font(10.5f, if (selected) FontWeight.SemiBold else FontWeight.Normal),
                            color = if (selected) YY.c.t1 else YY.c.t2,
                            maxLines = 1,
                        )
                    }
                }
            }
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(t("透明度"), style = YY.font(11.5f), color = YY.c.t2)
                YYSlider(
                    value = (backdropOpacity * 100.0).toFloat(),
                    onChange = { v -> CaptionManager.updateBackdropOpacity(v.roundToInt().coerceIn(45, 96) / 100.0) },
                    range = 45f..96f,
                    modifier = Modifier.weight(1f),
                    description = t("背景透明度"),
                    state = "${(backdropOpacity * 100).roundToInt()}%",
                )
                Text("${(backdropOpacity * 100).roundToInt()}%", style = YY.font(11f), color = YY.c.t2)
            }
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                ChipPill(
                    label = if (showCover) t("显示立体书封：开") else t("显示立体书封：关"),
                    selected = showCover,
                    accent = accent,
                ) { CaptionManager.updateShowCover(!showCover) }
            }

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
