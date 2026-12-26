package com.akashicrecords.references

import com.akashicrecords.style.chipRowScroll
import com.akashicrecords.style.keepInView
import com.akashicrecords.style.rememberChipRowState
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.border
import androidx.compose.foundation.combinedClickable
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.staggeredgrid.LazyVerticalStaggeredGrid
import androidx.compose.foundation.lazy.staggeredgrid.StaggeredGridCells
import androidx.compose.foundation.lazy.staggeredgrid.StaggeredGridItemSpan
import androidx.compose.foundation.lazy.staggeredgrid.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.RefBoard
import com.akashicrecords.data.RefImage
import com.akashicrecords.journaux.ConfirmDelete
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.media.LocalImage
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// Références in the new look (« Style de l'app » = Nouveau; Classique = ReferencesScreen.kt): a neutral gallery wall
// where the pictures carry the colour. Same features as the classic screen: image search (sources on / off, more
// results, preview with zoom and « Enregistrer » to a board), boards as chips with their counts (Tout, À trier,
// each board), new / rename / delete a board, the masonry of images, each opening the viewer (zoom, board, source,
// Agrandir ×4, Modifier, Supprimer). The viewer and the dialogs keep their own look.

@OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class, ExperimentalLayoutApi::class)
@Composable
internal fun ReferencesJournalNew(db: AkashicDatabase) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var boards by remember { mutableStateOf<List<RefBoard>>(emptyList()) }
    var images by remember { mutableStateOf<List<RefImage>>(emptyList()) }
    var loaded by remember { mutableStateOf(false) }
    var filter by rememberSaveable { mutableStateOf(ALL) }
    var version by remember { mutableStateOf(0) }
    var query by rememberSaveable { mutableStateOf("") }
    var searchKey by rememberSaveable { mutableStateOf(0) } // 0 = boards, else one search run
    var viewing by remember { mutableStateOf<RefImage?>(null) }
    var naming by remember { mutableStateOf<RefBoard?>(null) }
    var deleting by remember { mutableStateOf<RefBoard?>(null) }
    var selected by remember { mutableStateOf<Set<Int>>(emptySet()) } // long press: several images, « Partager »
    var refQuery by rememberSaveable { mutableStateOf("") } // the filter box of the open board
    var sketching by rememberSaveable { mutableStateOf(false) } // « Séance de croquis » (SketchScreens.kt)

    LaunchedEffect(version, ReferenceStore.changes) {
        withContext(Dispatchers.IO) {
            boards = db.refBoardDao().getAll()
            images = db.refImageDao().getAll()
            loaded = true
        }
        if (filter >= 0 && boards.none { it.Id == filter }) filter = ALL
    }

    // The board shown (chip), narrowed by its filter box: also the viewer's « Préc. / Suiv. ».
    val inBoard = when (filter) {
        ALL -> images
        UNSORTED -> images.filter { it.BoardId == null }
        else -> images.filter { it.BoardId == filter }
    }
    val shown = inBoard.filter { RefFilters.matches(it, refQuery) }
    BackHandler(enabled = selected.isNotEmpty()) { selected = emptySet() }

    ProvideSectionStyle(ReferencesStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        Column(Modifier.fillMaxSize().background(s.page)) {
            Row(
                Modifier.fillMaxWidth().padding(start = s.pageInsetStart, end = s.base.gutter, top = s.base.titleTop),
                verticalAlignment = Alignment.Bottom,
            ) {
                Text(
                    "Références",
                    style = s.displayText(s.base.titleSize).copy(fontWeight = FontWeight.Bold),
                    modifier = Modifier.weight(1f),
                )
                Text(
                    if (images.size == 1) "1 image" else "${images.size} images",
                    style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
                    modifier = Modifier.padding(bottom = g),
                )
            }
            Spacer(Modifier.height(g * 1.5f))
            SearchPill(query, { query = it }, searching = searchKey != 0, onSearch = { if (query.isNotBlank()) searchKey++ }, onClear = { searchKey = 0 })
            Spacer(Modifier.height(g * 1.5f))

            if (searchKey != 0) {
                SearchResultsNew(db, query.trim(), searchKey, boards, onChanged = { version++ })
                return@Column
            }

            // Selecting (long press on images): how many, and « Partager » them at once, in a bar above the board.
            if (selected.isNotEmpty()) Row(
                Modifier.fillMaxWidth().background(s.bar).padding(horizontal = g, vertical = g / 2),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                TextAction("Annuler", { selected = emptySet() }, size = s.base.chipText)
                Text("${selected.size} sélectionnée(s)", style = s.bodyText(), modifier = Modifier.weight(1f).padding(start = g))
                PillButton("Partager", {
                    val chosen = images.filter { it.Id in selected }
                    scope.launch {
                        shareReferences(context, chosen)?.let { android.widget.Toast.makeText(context, it, android.widget.Toast.LENGTH_LONG).show() }
                            ?: run { selected = emptySet() }
                    }
                })
            }
            val chipRow = rememberChipRowState()
            Row(
                Modifier.fillMaxWidth().chipRowScroll(chipRow).padding(horizontal = g * 2),
                horizontalArrangement = Arrangement.spacedBy(g),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                PillChip("Tout · ${images.size}", selected = filter == ALL, modifier = Modifier.keepInView(chipRow, filter == ALL), onClick = { filter = ALL })
                PillChip("À trier · ${images.count { it.BoardId == null }}", selected = filter == UNSORTED, modifier = Modifier.keepInView(chipRow, filter == UNSORTED), onClick = { filter = UNSORTED })
                boards.forEach { b -> PillChip("${b.Title} · ${images.count { it.BoardId == b.Id }}", selected = filter == b.Id, modifier = Modifier.keepInView(chipRow, filter == b.Id), onClick = { filter = b.Id }) }
                TextAction("+ Tableau", onClick = { naming = RefBoard(Title = "", CreatedAt = nowIso()) }, size = s.base.chipText)
            }
            val board = boards.firstOrNull { it.Id == filter }
            FlowRow(Modifier.padding(horizontal = g, vertical = g * 0.25f)) {
                if (images.isNotEmpty()) TextAction("Séance de croquis", onClick = { sketching = true }, size = s.base.chipText)
                if (board != null) {
                    TextAction("Renommer", onClick = { naming = board }, size = s.base.smallSize, color = s.inkSoft)
                    TextAction("Supprimer le tableau", onClick = { deleting = board }, size = s.base.smallSize, color = s.inkMuted)
                }
            }
            // The board's filter box (title, author, source, note), once there is something to narrow.
            if (inBoard.size > 1 || refQuery.isNotEmpty()) Row(
                Modifier.fillMaxWidth().padding(start = g * 2, end = g, top = g * 0.5f),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                TokenTextField(refQuery, { refQuery = it }, Modifier.weight(1f), placeholder = "Filtrer ce tableau (titre, auteur)", singleLine = true)
                if (refQuery.isNotEmpty()) TextAction("Effacer", onClick = { refQuery = "" }, size = s.base.chipText)
            }
            Spacer(Modifier.height(g * 0.5f))

            if (!loaded) {
                Box(Modifier.fillMaxWidth().padding(g * 4), contentAlignment = Alignment.Center) { CircularProgressIndicator(color = s.accent) }
            } else if (shown.isEmpty()) {
                Text(
                    if (images.isEmpty()) "Aucune image pour l'instant. Cherche-en ci-dessus, ou partage une image ou un lien " +
                        "vers Akashic depuis Pinterest, Instagram ou ton navigateur."
                    else if (refQuery.isNotBlank()) "Aucune image ne correspond à « ${refQuery.trim()} »." else "Rien dans ce tableau.",
                    style = s.bodyText(s.inkMuted),
                    modifier = Modifier.padding(horizontal = s.pageInsetStart, vertical = g),
                )
            } else {
                LazyVerticalStaggeredGrid(
                    columns = StaggeredGridCells.Fixed(2),
                    verticalItemSpacing = g,
                    horizontalArrangement = Arrangement.spacedBy(g),
                    contentPadding = PaddingValues(start = g * 1.5f, end = g * 1.5f, top = g * 0.5f, bottom = g * 2),
                    modifier = Modifier.fillMaxSize(),
                ) {
                    items(shown, key = { it.Id }) { img ->
                        val isSelected = img.Id in selected
                        Box {
                            LocalImage(
                                img.ImagePath,
                                Modifier.fillMaxWidth().aspectRatio(ratio(img.Width, img.Height)).clip(s.cardShape12())
                                    .then(if (isSelected) Modifier.border(3.dp, s.accent, s.cardShape12()) else Modifier)
                                    .combinedClickable(
                                        onLongClick = { selected = selected + img.Id },
                                        onClick = { if (selected.isEmpty()) viewing = img else selected = if (isSelected) selected - img.Id else selected + img.Id },
                                    ),
                                maxSide = 600,
                            )
                            if (isSelected) com.akashicrecords.archives.SelectedMark(Modifier.align(Alignment.TopEnd).padding(g * 0.75f), s.accent, s.onAccent)
                        }
                    }
                }
            }
        }
    }

    if (sketching && loaded) SketchScreen(db, boards, images, filter, onClose = { sketching = false })

    // The viewer and the board dialogs open over the page, outside its block: in the section's style as well.
    ProvideSectionStyle(ReferencesStyles) {
        viewing?.let { img ->
            ImageViewer(
                db, img, boards,
                onMove = { board ->
                    scope.launch {
                        withContext(Dispatchers.IO) { db.refImageDao().update(img.copy(BoardId = board)) }
                        viewing = img.copy(BoardId = board)
                        version++
                    }
                },
                onNewBoard = { naming = RefBoard(Title = "", CreatedAt = nowIso()) },
                onDelete = {
                    scope.launch {
                        ReferenceStore.delete(context, db, img)
                        viewing = null
                        version++
                    }
                },
                onEdited = {
                    scope.launch {
                        viewing = withContext(Dispatchers.IO) { db.refImageDao().getById(img.Id) }
                        version++
                    }
                },
                onClose = { viewing = null },
                siblings = shown, onGo = { viewing = it },
            )
        }
        naming?.let { b ->
            NameDialog(if (b.Id == 0) "Nouveau tableau" else "Renommer le tableau", b.Title, onDismiss = { naming = null }, confirm = if (b.Id == 0) "Créer" else "Renommer") { title ->
                naming = null
                scope.launch {
                    withContext(Dispatchers.IO) {
                        if (b.Id == 0) db.refBoardDao().add(b.copy(Title = title)) else db.refBoardDao().update(b.copy(Title = title))
                    }
                    version++
                }
            }
        }
        deleting?.let { b ->
            ConfirmDelete("le tableau « ${b.Title} » (ses images vont dans À trier)", onConfirm = {
                deleting = null
                scope.launch {
                    withContext(Dispatchers.IO) {
                        db.refImageDao().unfileBoard(b.Id)
                        db.refBoardDao().deleteById(b.Id)
                    }
                    filter = UNSORTED
                    version++
                }
            }, onDismiss = { deleting = null })
        }
    }
}

/** The pictures' corners: a little rounder than a photo frame, as the mockup's wall (12). */
private fun SectionStyle.cardShape12() = androidx.compose.foundation.shape.RoundedCornerShape(base.photoRadius + 2.dp)

/** « Chercher des images… »: a pill field, Enter searches; ✕ goes back to the boards while a search is shown. */
@Composable
private fun SearchPill(query: String, onQuery: (String) -> Unit, searching: Boolean, onSearch: () -> Unit, onClear: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Row(
        Modifier.fillMaxWidth().padding(horizontal = g * 2).height(s.base.buttonHeight)
            .styleOutline(s, s.pillShape).clip(s.pillShape).background(s.card)
            .padding(start = g * 2, end = g * 0.5f),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        val style = s.bodyText().copy(fontSize = 14.sp)
        BasicTextField(
            query, onQuery,
            textStyle = style,
            singleLine = true,
            cursorBrush = SolidColor(s.accentInk),
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
            keyboardActions = KeyboardActions(onSearch = { onSearch() }),
            modifier = Modifier.weight(1f),
            decorationBox = { inner ->
                Box(contentAlignment = Alignment.CenterStart) {
                    if (query.isEmpty()) Text("Chercher des images…", style = style.copy(color = s.inkFaint), maxLines = 1)
                    inner()
                }
            },
        )
        if (searching) TextAction("✕", onClick = onClear, color = s.inkMuted)
        else if (query.isNotBlank()) TextAction("Chercher", onClick = onSearch, size = s.base.chipText)
    }
}

@Composable
private fun SearchResultsNew(db: AkashicDatabase, query: String, key: Int, boards: List<RefBoard>, onChanged: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    var enabled by remember { mutableStateOf(ImageSearch.SOURCES.toSet()) }
    var hits by remember(key, enabled) { mutableStateOf<List<ImageHit>>(emptyList()) }
    var page by remember(key, enabled) { mutableStateOf(1) }
    var loading by remember { mutableStateOf(false) }
    var failed by remember(key, enabled) { mutableStateOf<List<String>>(emptyList()) }
    var exhausted by remember(key, enabled) { mutableStateOf(false) }
    var preview by remember { mutableStateOf<ImageHit?>(null) }
    var saved by remember(key) { mutableStateOf<Set<String>>(emptySet()) }

    LaunchedEffect(key, enabled, page) {
        if (enabled.isEmpty()) return@LaunchedEffect
        loading = true
        val results = coroutineScope {
            enabled.map { src -> async { src to runCatching { ImageSearch.search(src, query, page) } } }.awaitAll()
        }
        failed = results.filter { it.second.isFailure }.map { it.first }
        val lists = results.mapNotNull { it.second.getOrNull() }
        // Interleaved, so the first screen shows every source rather than 24 images from the first one.
        val merged = buildList { for (i in 0 until (lists.maxOfOrNull { it.size } ?: 0)) lists.forEach { l -> l.getOrNull(i)?.let(::add) } }
        exhausted = merged.isEmpty()
        hits = (hits + merged).distinctBy { it.fullUrl }
        loading = false
    }

    Column(Modifier.fillMaxSize()) {
        Row(
            Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(horizontal = g * 2),
            horizontalArrangement = Arrangement.spacedBy(g),
        ) {
            ImageSearch.SOURCES.forEach { src ->
                PillChip(src, selected = src in enabled, onClick = { enabled = if (src in enabled) enabled - src else enabled + src })
            }
        }
        if (failed.isNotEmpty()) {
            Text(
                "Pas de réponse de : ${failed.joinToString()}",
                style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
                modifier = Modifier.padding(horizontal = s.pageInsetStart, vertical = g * 0.5f),
            )
        }
        Spacer(Modifier.height(g))
        when {
            enabled.isEmpty() -> Text("Choisis au moins une source.", style = s.bodyText(s.inkMuted), modifier = Modifier.padding(horizontal = s.pageInsetStart))
            hits.isEmpty() && loading -> Box(Modifier.fillMaxWidth().padding(g * 4), contentAlignment = Alignment.Center) {
                CircularProgressIndicator(color = s.accent)
            }
            hits.isEmpty() -> Text("Aucune image trouvée pour « $query ».", style = s.bodyText(s.inkMuted), modifier = Modifier.padding(horizontal = s.pageInsetStart))
            else -> LazyVerticalStaggeredGrid(
                columns = StaggeredGridCells.Fixed(2),
                verticalItemSpacing = g,
                horizontalArrangement = Arrangement.spacedBy(g),
                contentPadding = PaddingValues(start = g * 1.5f, end = g * 1.5f, bottom = g * 2),
                modifier = Modifier.fillMaxSize(),
            ) {
                items(hits, key = { it.fullUrl }) { hit ->
                    Box {
                        WebImage(hit.thumbUrl, ratio(hit.width, hit.height), Modifier.clip(s.cardShape12()).clickable { preview = hit })
                        if (hit.fullUrl in saved) {
                            Text(
                                "✓",
                                style = TextStyle(fontFamily = s.base.body, fontSize = 13.sp, color = s.onAccent),
                                modifier = Modifier.align(Alignment.TopEnd).padding(g * 0.75f).clip(s.pillShape).background(s.accent)
                                    .padding(horizontal = g, vertical = 1.dp),
                            )
                        }
                    }
                }
                item(span = StaggeredGridItemSpan.FullLine) {
                    Box(Modifier.fillMaxWidth().padding(g * 1.5f), contentAlignment = Alignment.Center) {
                        when {
                            loading -> CircularProgressIndicator(color = s.accent)
                            !exhausted -> PillButton("Plus de résultats", onClick = { page++ }, primary = false)
                        }
                    }
                }
            }
        }
    }

    preview?.let { hit ->
        HitPreview(db, hit, boards, onSaved = { saved = saved + hit.fullUrl; preview = null; onChanged() }, onDismiss = { preview = null }, onChanged = onChanged)
    }
}
