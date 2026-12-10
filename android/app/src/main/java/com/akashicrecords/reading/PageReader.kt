package com.akashicrecords.reading

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.waitForUpOrCancellation
import androidx.compose.foundation.gestures.rememberTransformableState
import androidx.compose.foundation.gestures.transformable
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.SwipePages
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Book
import com.akashicrecords.data.ConfigStore
import com.akashicrecords.journaux.AppScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// Opens a book in the reader that fits its format: text (epub) or pages (PDF, comic).
@Composable
fun BookReader(db: AkashicDatabase, config: ConfigStore, bookId: Int, onClose: () -> Unit) {
    val context = LocalContext.current
    com.akashicrecords.HideBottomBarWhileShown() // the page gets the whole height, no bottom bar under it
    KeepScreenOnWhileReading()
    val book by produceState<Book?>(null, bookId) {
        value = withContext(Dispatchers.IO) { db.bookDao().getById(bookId) }
        if (value == null) onClose()
    }
    val b = book ?: return
    if (BookFormat.of(ReadingStore.fileOf(context, b)) == BookFormat.EPUB) ReaderScreen(db, config, bookId, onClose)
    else PageReader(db, config, b, onClose)
}

// Scanned PDF or comic: one page per screen, the app's swipe to turn pages, pinch (or double tap in the middle) to zoom into a
// panel and drag around it, a tap to show or hide the bars. The page where reading stopped is remembered.
// No highlights here: a scanned page has no text to select.
@Composable
@OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class) // transformable(canPan = …)
private fun PageReader(db: AkashicDatabase, config: ConfigStore, book: Book, onClose: () -> Unit) {
    val context = LocalContext.current
    var doc by remember { mutableStateOf<PageDoc?>(null) }
    var error by remember { mutableStateOf<String?>(null) }
    var page by remember { mutableStateOf(ReadingStore.parseLocator(book.Locator).first) }
    // The bars always stay (a tap turns the page, so the page never jumps); they wait only for the document.
    var size by remember { mutableStateOf(IntSize.Zero) }
    // Zoom of the page on screen (1 = whole page). While zoomed, a drag pans the page instead of turning it.
    var scale by remember { mutableStateOf(1f) }
    var offset by remember { mutableStateOf(Offset.Zero) }

    LaunchedEffect(book.Id) {
        doc = withContext(Dispatchers.IO) { runCatching { PageDoc.open(ReadingStore.readable(context, book), BookFormat.of(ReadingStore.fileOf(context, book))) }.getOrElse { e -> error = bookOpenError(e); null } }
        doc?.let { page = page.coerceIn(0, (it.pageCount - 1).coerceAtLeast(0)) }
    }
    DisposableEffect(Unit) {
        onDispose {
            // The save below waits half a second and is cancelled by leaving: the page just turned is saved here.
            doc?.let { d ->
                val p = page
                val count = d.pageCount
                AppScope.launch { ReadingStore.savePosition(db, book.Id, p, 0.0, count, pageProgress(p, count)) }
            }
            doc?.close()
        }
    }

    val d = doc
    LaunchedEffect(page, d) {
        if (d == null) return@LaunchedEffect
        scale = 1f; offset = Offset.Zero
        delay(500)
        withContext(Dispatchers.IO) { ReadingStore.savePosition(db, book.Id, page, 0.0, d.pageCount, pageProgress(page, d.pageCount)) }
    }
    BackHandler { if (scale > 1f) { scale = 1f; offset = Offset.Zero } else onClose() }

    // Volume keys turn the page; ☆ marks it (bookmarks and the volume setting are in the ☰ menu).
    var volumeOn by remember { mutableStateOf(ReaderPrefs.volumeKeys(context)) }
    var bookmarks by remember { mutableStateOf(ReaderPrefs.bookmarks(context, book.Id)) }
    var menu by remember { mutableStateOf(false) }
    VolumeKeysTurnPages(volumeOn && !menu && d != null) { step ->
        d?.let { page = (page + step).coerceIn(0, it.pageCount - 1) }
    }
    val marked = bookmarks.any { it.isAt(page, 0, 1) }
    val bookmarkGlyph = if (marked) "★" else "☆"
    fun toggleBookmark() {
        val count = d?.pageCount ?: return
        val overall = pageProgress(page, count)
        bookmarks = Bookmark.toggle(bookmarks, Bookmark(page, 0.0, overall, "Page ${page + 1}", com.akashicrecords.journaux.nowIso()), 0, 1)
        ReaderPrefs.saveBookmarks(context, book.Id, bookmarks)
    }

    fun clamp(o: Offset, s: Float): Offset {
        val maxX = (s - 1f) * size.width / 2f
        val maxY = (s - 1f) * size.height / 2f
        return Offset(o.x.coerceIn(-maxX, maxX), o.y.coerceIn(-maxY, maxY))
    }
    val zoom = rememberTransformableState { zoomChange, pan, _ ->
        val s = (scale * zoomChange).coerceIn(1f, 5f)
        scale = s
        offset = if (s <= 1f) Offset.Zero else clamp(offset + pan * s, s)
    }

    val pagesView: @Composable () -> Unit = {
        when {
            error != null -> Column(Modifier.padding(16.dp)) {
                Text(error!!, color = Palette.TextMuted)
                TextButton(onClick = onClose) { Text("← Bibliothèque") }
            }
            d == null || size == IntSize.Zero -> {}
            else -> SwipePages(
                count = d.pageCount,
                page = page,
                onPageChange = { page = it },
                modifier = Modifier.fillMaxSize()
                    // Two fingers zoom; one finger pans only once zoomed (otherwise it turns the page).
                    .transformable(zoom, canPan = { scale > 1.01f })
                    .pointerInput(d) {
                        // A tap turns the page: the left part goes back, anywhere else forward (not while zoomed in).
                        fun turn(at: Offset) { page = (page + if (at.x < size.width * 0.35f) -1 else 1).coerceIn(0, d.pageCount - 1) }
                        fun doubleTap(at: Offset) {
                            if (scale > 1f) { scale = 1f; offset = Offset.Zero }
                            else { scale = 2.5f; offset = clamp(Offset(size.width / 2f - at.x, size.height / 2f - at.y) * 2.5f, 2.5f) }
                        }
                        // Not detectTapGestures: with a double tap it holds every tap back for the double-tap delay, and
                        // two quick taps zoomed instead of turning two pages. The side parts (left 35 %, right 35 %) turn
                        // at once; the double tap zooms from the middle part, or anywhere to come back out of a zoom.
                        awaitEachGesture {
                            awaitFirstDown()
                            val up = waitForUpOrCancellation() ?: return@awaitEachGesture
                            val zoomed = scale > 1.01f
                            fun middle(at: Offset) = at.x >= size.width * 0.35f && at.x <= size.width * 0.65f
                            if (!zoomed && !middle(up.position)) { up.consume(); turn(up.position); return@awaitEachGesture }
                            val second = withTimeoutOrNull(viewConfiguration.doubleTapTimeoutMillis) { awaitFirstDown() }
                            if (second == null) { if (!zoomed) turn(up.position); return@awaitEachGesture }
                            // The middle then a side quickly: two taps that each turn the page, not a zoom.
                            if (!zoomed && !middle(second.position)) {
                                turn(up.position)
                                waitForUpOrCancellation()?.let { it.consume(); turn(it.position) }
                                return@awaitEachGesture
                            }
                            val secondUp = waitForUpOrCancellation() ?: return@awaitEachGesture
                            secondUp.consume()
                            doubleTap(second.position)
                        }
                    },
                verticalAlignment = Alignment.CenterVertically,
                userScrollEnabled = scale <= 1.01f,
            ) { p ->
                // Rendered a bit larger than the screen so a zoomed panel stays sharp enough.
                val width = (size.width * 1.5f).toInt()
                val bitmap by produceState<android.graphics.Bitmap?>(null, p, width) { value = d.render(p, width) }
                Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                    val bmp = bitmap
                    if (bmp == null) CircularProgressIndicator(color = Palette.Accent)
                    else Image(
                        bmp.asImageBitmap(), contentDescription = "Page ${p + 1}",
                        contentScale = ContentScale.Fit,
                        modifier = Modifier.fillMaxSize().graphicsLayer {
                            if (p == page) { scaleX = scale; scaleY = scale; translationX = offset.x; translationY = offset.y }
                        },
                    )
                }
            }
        }
    }

    if (menu) PageReaderMenu(
        bookmarks = bookmarks,
        volumeOn = volumeOn,
        onVolume = { on -> volumeOn = on; ReaderPrefs.setVolumeKeys(context, on) },
        onOpen = { m -> menu = false; d?.let { page = m.chapter.coerceIn(0, it.pageCount - 1) } },
        onDelete = { m -> bookmarks = bookmarks - m; ReaderPrefs.saveBookmarks(context, book.Id, bookmarks) },
        onDismiss = { menu = false },
    )

    if (com.akashicrecords.style.isNewLook()) {
        // New look: the bars in the layout above and below the page (never over it), on the dark backdrop of scans.
        val overall = if (d != null && d.pageCount > 1) page.toFloat() / (d.pageCount - 1) else 1f
        ScanReaderBarsNew(
            title = book.Title,
            progress = overall,
            status = d?.let { "Page ${page + 1}/${it.pageCount} · ${(overall * 100).toInt()} %" } ?: "",
            hint = "double tap au centre ou deux doigts pour zoomer",
            showBars = d != null,
            onBack = onClose,
            actions = {
                ReaderBarAction(bookmarkGlyph) { toggleBookmark() }
                ReaderBarAction("☰") { menu = true }
            },
        ) { backdrop ->
            Column(Modifier.fillMaxSize()) {
                Box(Modifier.fillMaxWidth().weight(1f).background(backdrop).onSizeChanged { size = it }) { pagesView() }
                d?.let { FinishedTierStrip(db, config, book, page >= it.pageCount - 1) }
            }
        }
        return
    }

    // Classique: opaque bars in the layout above and below the page (never over it), always there once the document
    // is open.
    Column(Modifier.fillMaxSize().background(Color(0xFF0E0E12))) {
        if (d != null) {
            Row(
                Modifier.fillMaxWidth().background(Palette.Surface1).padding(horizontal = 4.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                TextButton(onClick = onClose) { Text("←") }
                Text(book.Title, fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
                TextButton(onClick = { toggleBookmark() }, modifier = Modifier.sizeIn(minWidth = 48.dp, minHeight = 48.dp)) { Text(bookmarkGlyph) }
                TextButton(onClick = { menu = true }, modifier = Modifier.sizeIn(minWidth = 48.dp, minHeight = 48.dp)) { Text("☰") }
            }
        }
        Box(Modifier.fillMaxWidth().weight(1f).onSizeChanged { size = it }) { pagesView() }
        d?.let { FinishedTierStrip(db, config, book, page >= it.pageCount - 1) }
        if (d != null) {
            Column(Modifier.fillMaxWidth().background(Palette.Surface1).padding(horizontal = 16.dp, vertical = 8.dp)) {
                val overall = if (d.pageCount > 1) page.toFloat() / (d.pageCount - 1) else 1f
                LinearProgressIndicator(progress = { overall }, Modifier.fillMaxWidth().height(3.dp), color = Palette.Accent)
                Text(
                    "Page ${page + 1}/${d.pageCount} · ${(overall * 100).toInt()} % · double tap au centre ou deux doigts pour zoomer",
                    fontSize = 12.sp, color = Palette.TextMuted, modifier = Modifier.padding(top = 4.dp),
                )
            }
        }
    }
}
