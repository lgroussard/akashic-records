package com.akashicrecords.reading

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Book
import com.akashicrecords.media.LocalImage
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// Lecture in the new look (« Style de l'app » = Nouveau; Classique = LectureSection.kt / PageReader.kt): a warm
// library with the books in progress up front, large, and the rest on the shelf below; « + Importer » in the
// header (no floating button). Same features: import an epub / PDF / CBZ, open a book, long press for its sheet
// (Collections fiche, tier, delete). The reader keeps its page exactly as the reader settings make it (Clair /
// Sépia / Sombre, font, size); only its bars change: they sit in the layout above and below the page, in the
// page's own colours, never over the text.

@OptIn(ExperimentalFoundationApi::class)
@Composable
internal fun ShelfNew(db: AkashicDatabase, onOpen: (Int) -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var books by remember { mutableStateOf<List<Book>?>(null) }
    var status by remember { mutableStateOf<String?>(null) }
    var info by remember { mutableStateOf<Book?>(null) }
    var version by remember { mutableStateOf(0) }

    LaunchedEffect(version) { books = withContext(Dispatchers.IO) { db.bookDao().getAll() } }

    val pick = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (uri != null) scope.launch {
            status = "Import…"
            status = try {
                val book = ReadingStore.import(context, db, uri)
                version++
                "« ${book.Title} » ajouté."
            } catch (e: Exception) {
                e.message ?: "Ce fichier n'est pas un epub lisible."
            }
        }
    }

    ProvideSectionStyle(LectureStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        val list = books
        // In progress up front, then the shelf (not started), then « Terminés » on their own shelf.
        val groups = shelfGroups(list.orEmpty())
        val reading = groups.reading
        val shelf = groups.unread
        val finished = groups.finished
        val done = finished.size
        LazyVerticalGrid(
            GridCells.Adaptive(g * 12),
            modifier = Modifier.fillMaxSize().background(s.page),
            contentPadding = PaddingValues(start = s.pageInsetStart, end = s.pageInsetStart, bottom = g * 3),
            horizontalArrangement = Arrangement.spacedBy(g * 1.5f),
            verticalArrangement = Arrangement.spacedBy(g * 2),
        ) {
            item(span = { GridItemSpan(maxLineSpan) }) {
                Column {
                    Row(Modifier.fillMaxWidth().padding(top = s.base.titleTop), verticalAlignment = Alignment.CenterVertically) {
                        Text("Bibliothèque", style = s.displayText(s.base.titleSize).copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.weight(1f))
                        PillButton("+ Importer", onClick = {
                            pick.launch(arrayOf("application/epub+zip", "application/pdf", "application/vnd.comicbook+zip", "application/x-cbz", "application/zip", "application/octet-stream"))
                        })
                    }
                    if (!list.isNullOrEmpty()) Text(
                        listOfNotNull(
                            "${reading.size} en cours",
                            if (done > 0) "$done terminé" + (if (done > 1) "s" else "") else null,
                            if (list.size == 1) "1 livre" else "${list.size} livres",
                        ).joinToString(" · "),
                        style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.inkFaint),
                    )
                    status?.let { Text(it, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted), modifier = Modifier.padding(top = g * 0.5f)) }
                }
            }
            if (list != null && list.isEmpty()) item(span = { GridItemSpan(maxLineSpan) }) {
                Text(
                    "Aucun livre. « + Importer » pour ajouter un epub, un PDF ou une BD (CBZ) depuis le téléphone (Téléchargements, Drive…).",
                    style = s.bodyText(s.inkMuted),
                )
            }
            if (reading.isNotEmpty()) item(span = { GridItemSpan(maxLineSpan) }) {
                LazyRow(horizontalArrangement = Arrangement.spacedBy(g * 1.75f)) {
                    items(reading, key = { it.Id }) { b ->
                        Column(Modifier.width(g * 18.75f).combinedClickable(onClick = { onOpen(b.Id) }, onLongClick = { info = b })) {
                            BookCoverNew(b, Modifier.fillMaxWidth().aspectRatio(0.68f), titleSize = 15)
                            Spacer(Modifier.height(g))
                            Text(b.Title, style = s.displayText(15.sp), maxLines = 2, overflow = TextOverflow.Ellipsis)
                            if (b.Author.isNotBlank()) Text(
                                b.Author, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
                                maxLines = 1, overflow = TextOverflow.Ellipsis,
                            )
                            Spacer(Modifier.height(g * 0.75f))
                            ProgressLine(b.Progress.toFloat())
                        }
                    }
                }
            }
            if (shelf.isNotEmpty()) item(span = { GridItemSpan(maxLineSpan) }) {
                Column {
                    if (reading.isNotEmpty()) Spacer(Modifier.height(g))
                    Kicker("Sur l'étagère", color = s.inkFaint)
                    Spacer(Modifier.height(g * 0.75f))
                    Box(Modifier.fillMaxWidth().height(g * 0.75f).clip(RoundedCornerShape(2.dp)).background(s.rule))
                }
            }
            val shelfBook: @Composable (Book) -> Unit = { b ->
                Column(Modifier.combinedClickable(onClick = { onOpen(b.Id) }, onLongClick = { info = b })) {
                    BookCoverNew(b, Modifier.fillMaxWidth().aspectRatio(0.66f), titleSize = 12)
                    Spacer(Modifier.height(g * 0.5f))
                    Text(b.Title, style = s.displayText(13.sp), maxLines = 2, overflow = TextOverflow.Ellipsis)
                    if (b.Author.isNotBlank()) Text(
                        b.Author, style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, color = s.inkMuted),
                        maxLines = 1, overflow = TextOverflow.Ellipsis,
                    )
                    if (b.Progress > 0 && !isFinished(b)) {
                        Spacer(Modifier.height(g * 0.5f))
                        ProgressLine(b.Progress.toFloat())
                    }
                }
            }
            items(shelf, key = { it.Id }) { b -> shelfBook(b) }
            // « Terminés »: the finished books on a shelf of their own, after the others.
            if (finished.isNotEmpty()) item(span = { GridItemSpan(maxLineSpan) }) {
                Column {
                    if (reading.isNotEmpty() || shelf.isNotEmpty()) Spacer(Modifier.height(g))
                    Kicker("Terminés · ${finished.size}", color = s.inkFaint)
                    Spacer(Modifier.height(g * 0.75f))
                    Box(Modifier.fillMaxWidth().height(g * 0.75f).clip(RoundedCornerShape(2.dp)).background(s.rule))
                }
            }
            items(finished, key = { it.Id }) { b -> shelfBook(b) }
        }
    }

    info?.let { b -> BookSheet(db, b, onDismiss = { info = null; version++ }) }
}

/** A cover as a book: square at the spine, rounded at the fore-edge, a soft shadow; the title on cloth when it has none. */
@Composable
private fun BookCoverNew(b: Book, modifier: Modifier, titleSize: Int) {
    val s = LocalSectionStyle.current
    val shape = RoundedCornerShape(topStart = 3.dp, bottomStart = 3.dp, topEnd = s.base.photoRadius * 0.8f, bottomEnd = s.base.photoRadius * 0.8f)
    val framed = modifier.shadow(s.base.cardShadow * 3, shape, clip = false).styleOutline(s, shape).clip(shape)
    if (b.CoverPath != null) {
        LocalImage(b.CoverPath, framed, maxSide = 600)
    } else {
        Box(framed.background(s.deep).padding(s.base.grid), contentAlignment = Alignment.Center) {
            Text(
                b.Title,
                style = s.displayText(titleSize.sp, italic = true, color = s.deepInk).copy(textAlign = TextAlign.Center),
                maxLines = 5, overflow = TextOverflow.Ellipsis,
            )
        }
    }
}

@Composable
private fun ProgressLine(progress: Float, height: Dp = 3.dp) {
    val s = LocalSectionStyle.current
    Box(Modifier.fillMaxWidth().height(height).clip(RoundedCornerShape(2.dp)).background(s.chip)) {
        Box(Modifier.fillMaxWidth(progress.coerceIn(0f, 1f)).fillMaxHeight().clip(RoundedCornerShape(2.dp)).background(s.accent))
    }
}

// ---------------------------------------------------------------- reader bars

/** The colours of the bars around a page: the page's own background and ink, the section's accent and fonts. */
private data class ReaderChrome(val page: Color, val ink: Color) {
    val muted get() = ink.copy(alpha = 0.62f)
    val divider get() = ink.copy(alpha = 0.12f)
}

private val LocalReaderChrome = staticCompositionLocalOf { ReaderChrome(Color.White, Color.Black) }

private fun cssColor(css: String, fallback: Color): Color =
    runCatching { Color(android.graphics.Color.parseColor(css)) }.getOrDefault(fallback)

/**
 * The epub reader's frame in the new look: a top bar (‹ title, chapter, [actions]) and a bottom bar (progress line,
 * [bottomStart], [status]) in the layout around [content], in the colours of the reader's own page ([look]).
 * [showBars] false = the page alone, full height.
 */
@Composable
internal fun ReaderBarsNew(
    look: ReaderLook,
    title: String,
    subtitle: String?,
    progress: Float,
    status: String,
    showBars: Boolean,
    onBack: () -> Unit,
    actions: @Composable RowScope.() -> Unit,
    bottomStart: @Composable RowScope.() -> Unit,
    content: @Composable () -> Unit,
) {
    val styles = if (look.theme == "dark") LectureStyles.dark else LectureStyles.light
    val page = Color(look.background)
    val chrome = ReaderChrome(page, cssColor(look.foreground, styles.ink))
    ProvideSectionStyle(styles) {
        CompositionLocalProvider(LocalReaderChrome provides chrome) {
            ReaderFrame(title, subtitle, progress, status, showBars, onBack, actions, bottomStart, content)
        }
    }
}

/** The PDF / comic reader's frame in the new look: same bars, on the dark backdrop of scanned pages (handed to [content]). */
@Composable
internal fun ScanReaderBarsNew(
    title: String,
    progress: Float,
    status: String,
    hint: String,
    showBars: Boolean,
    onBack: () -> Unit,
    actions: @Composable RowScope.() -> Unit = {},
    content: @Composable (backdrop: Color) -> Unit,
) {
    val styles = LectureStyles.dark
    ProvideSectionStyle(styles) {
        CompositionLocalProvider(LocalReaderChrome provides ReaderChrome(styles.deep, styles.ink)) {
            ReaderFrame(
                title, null, progress, status, showBars, onBack,
                actions = actions,
                bottomStart = { Text(hint, style = TextStyle(fontFamily = styles.base.body, fontSize = 12.sp, color = LocalReaderChrome.current.muted), maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f, fill = false)) },
            ) { content(styles.deep) }
        }
    }
}

@Composable
private fun ReaderFrame(
    title: String,
    subtitle: String?,
    progress: Float,
    status: String,
    showBars: Boolean,
    onBack: () -> Unit,
    actions: @Composable RowScope.() -> Unit,
    bottomStart: @Composable RowScope.() -> Unit,
    content: @Composable () -> Unit,
) {
    val s = LocalSectionStyle.current
    val c = LocalReaderChrome.current
    val g = s.base.grid
    if (com.akashicrecords.isLandscape()) {
        // Sideways: one bar at the top (‹ title, passages, status, actions) and the progress line under it, so the
        // page keeps nearly the whole height instead of a few lines between two bars.
        Column(Modifier.fillMaxSize().background(c.page)) {
            if (showBars) {
                Row(
                    Modifier.fillMaxWidth().heightIn(min = g * 6).padding(horizontal = g),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(g),
                ) {
                    ReaderBarAction("‹", onClick = onBack)
                    Column(Modifier.weight(1f)) {
                        Text(title, style = TextStyle(fontFamily = s.base.body, fontSize = 14.sp, fontWeight = FontWeight.Medium, color = c.ink), maxLines = 1, overflow = TextOverflow.Ellipsis)
                        if (subtitle != null) Text(subtitle, style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, color = c.muted), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                    bottomStart()
                    Text(status, style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, color = c.muted), maxLines = 1)
                    actions()
                }
                Box(Modifier.fillMaxWidth().height(2.dp).background(c.divider)) {
                    Box(Modifier.fillMaxWidth(progress.coerceIn(0f, 1f)).fillMaxHeight().background(s.accentInk))
                }
            }
            Box(Modifier.fillMaxWidth().weight(1f)) { content() }
        }
        return
    }
    Column(Modifier.fillMaxSize().background(c.page)) {
        if (showBars) {
            Row(Modifier.fillMaxWidth().heightIn(min = g * 6.75f).padding(horizontal = g), verticalAlignment = Alignment.CenterVertically) {
                ReaderBarAction("‹", onClick = onBack)
                Column(Modifier.weight(1f)) {
                    Text(title, style = TextStyle(fontFamily = s.base.body, fontSize = 14.sp, fontWeight = FontWeight.Medium, color = c.ink), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    if (subtitle != null) Text(subtitle, style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, color = c.muted), maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
                actions()
            }
            HorizontalDivider(color = c.divider)
        }
        Box(Modifier.fillMaxWidth().weight(1f)) { content() }
        if (showBars) {
            Box(Modifier.fillMaxWidth().height(2.dp).background(c.divider)) {
                Box(Modifier.fillMaxWidth(progress.coerceIn(0f, 1f)).fillMaxHeight().background(s.accentInk))
            }
            Row(
                Modifier.fillMaxWidth().heightIn(min = g * 7).padding(horizontal = g * 2),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(g * 1.5f),
            ) {
                bottomStart()
                Spacer(Modifier.weight(1f))
                Text(status, style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, color = c.muted), maxLines = 1)
            }
        }
    }
}

/** A quiet action in a reader bar (☰, Aa, ‹), in the page's ink. */
@Composable
internal fun ReaderBarAction(label: String, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    val c = LocalReaderChrome.current
    Text(
        label,
        style = TextStyle(fontFamily = s.base.body, fontSize = 16.sp, fontWeight = FontWeight.Medium, color = c.muted),
        modifier = Modifier.sizeIn(minWidth = MIN_TOUCH, minHeight = MIN_TOUCH).clip(s.pillShape).clickable(onClick = onClick).wrapContentSize().padding(horizontal = s.base.grid * 1.5f),
    )
}

/** « Passages · n » in the highlighter's colour: opens the list of highlighted passages. */
@Composable
internal fun ReaderPassagesChip(count: Int, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    Text(
        if (count == 0) "Passages" else "Passages · $count",
        style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, fontStyle = FontStyle.Normal, color = s.ink),
        maxLines = 1,
        modifier = Modifier.heightIn(min = MIN_TOUCH).clickable(onClick = onClick).wrapContentHeight()
            .clip(RoundedCornerShape(s.base.grid)).background(s.accentSoft).padding(horizontal = s.base.grid * 1.5f, vertical = s.base.grid * 0.875f),
    )
}
