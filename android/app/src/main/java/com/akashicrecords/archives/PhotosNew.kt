package com.akashicrecords.archives

import com.akashicrecords.style.chipRowScroll
import com.akashicrecords.style.keepInView
import com.akashicrecords.style.rememberChipRowState
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.unit.dp
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Photo
import com.akashicrecords.data.PhotoAlbum
import com.akashicrecords.journaux.datePart
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.media.Videos
import com.akashicrecords.music.rememberOnline
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.LocalDate
import java.time.temporal.ChronoUnit

// Archives › Photos in the new look (« Style de l'app » = Nouveau; Classique = PhotosTabClassic in PhotosScreen.kt):
// a darkroom. The title with « + Ajouter », the albums as chips (Toutes, ★ Favoris, each album, « Importer… » in a
// profile slot), the status line (keep the album offline, free the phone, why photos are hidden), « Il y a un an »
// when a photo was taken around this day last year, then the grid edge to edge. Opening a photo shows the same
// viewer as Classique (swipe, zoom/pan, keep, ×4, edit, ★, delete). Same data and the same writes.

@Composable
@OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)
internal fun PhotosTabNew(db: AkashicDatabase) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var photos by remember { mutableStateOf<List<Photo>>(emptyList()) }
    var albums by remember { mutableStateOf<List<PhotoAlbum>>(emptyList()) }
    var filter by remember { mutableStateOf(ALL) }
    var viewing by remember { mutableStateOf<Pair<List<Photo>, Int>?>(null) }
    var version by remember { mutableStateOf(0) }
    var state by remember { mutableStateOf(HubPhotos.State(emptyMap(), emptySet(), emptySet())) }
    var here by remember { mutableStateOf<Set<Int>>(emptySet()) }
    var releasing by remember { mutableStateOf<List<Photo>?>(null) }
    var intake by remember { mutableStateOf(false) }
    var generating by remember { mutableStateOf<PhotoAlbum?>(null) } // « Générer une image… » (profile slot)
    var generatingLoose by remember { mutableStateOf(false) } // the same with no album (« Toutes », « Favoris »): into « Tout »
    // Long press in the grid: several photos selected, « Déplacer vers… » in the bar at the top.
    var selected by remember { mutableStateOf<Set<Int>>(emptySet()) }
    var moving by remember { mutableStateOf(false) }
    // Long press on an album chip: its actions in the bar at the top (« Ranger l'album » / « Ressortir », « Supprimer l'album… »).
    var albumActions by remember { mutableStateOf<PhotoAlbum?>(null) }
    var binning by remember { mutableStateOf<PhotoAlbum?>(null) }
    var renaming by remember { mutableStateOf<PhotoAlbum?>(null) } // « Renommer » (album held)
    var opening by remember { mutableStateOf<Int?>(null) } // « Voir » of a ×4 that arrived: opened once it is in the list
    var putAwayOpen by remember { mutableStateOf(false) } // « Albums rangés (N) » open
    val online = rememberOnline()
    // Something arrived from another device, or « Annuler » brought an item back: the lists are read again in place
    // (MainActivity no longer rebuilds the Archives), so the viewer, the editor, the selection and the album stay.
    val synced by com.akashicrecords.sync.SyncService.dataVersion.collectAsState()
    val restored = com.akashicrecords.corbeille.BinUndo.restored?.serial

    LaunchedEffect(version, synced, restored) {
        withContext(Dispatchers.IO) {
            photos = db.photoDao().getAll().sortedByDescending { it.TakenDate ?: it.ImportedAt }
            albums = db.photoAlbumDao().getAll()
            // A photo moved out of a kept album (here or elsewhere) stops being kept for it; a renamed kept album stays kept.
            if (!com.akashicrecords.slot.ProfileSlot.active) runCatching { HubPhotos.followKeptAlbums(db.openHelper.writableDatabase) }
            state = HubPhotos.load(db)
            here = photos.filter { HubPhotos.isHere(context, it) }.map { it.Id }.toSet()
        }
        // The open album went to the bin (here or on another device): back to every photo.
        if (filter >= 0 && albums.none { it.Id == filter }) filter = ALL
        // A selected photo deleted elsewhere leaves the selection; the album held, when it went, its bar.
        selected = selected.filterTo(HashSet()) { id -> photos.any { it.Id == id } }
        albumActions = albumActions?.let { held -> albums.firstOrNull { it.Id == held.Id } }
    }
    val visible = if (online || com.akashicrecords.slot.ProfileSlot.active) photos else photos.filter { it.Id in here }
    val row = albumRow(albums)
    val inView = row.outOfPutAway(visible) // « Toutes » and « Favoris »: not the photos of a put-away album
    val shown = when (filter) {
        ALL -> inView
        FAVORITES -> inView.filter { it.IsFavorite }
        else -> visible.filter { it.AlbumId == filter }
    }
    val albumNames = albums.associate { it.Id to it.Name }
    val currentAlbum = albums.firstOrNull { it.Id == filter }
    // « Il y a un an »: the photos taken within three days of this day, last year.
    val yearAgo = remember(inView) {
        val target = LocalDate.now().minusYears(1)
        inView.filter { p -> p.TakenDate?.let(::datePart)?.let { kotlin.math.abs(ChronoUnit.DAYS.between(target, it)) <= 3 } == true }
    }
    val add = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
        if (uris.isEmpty()) return@rememberLauncherForActivityResult
        scope.launch {
            withContext(Dispatchers.IO) { importArchivePhotos(context, db, uris, filter.takeIf { it >= 0 }) }
            version++
        }
    }

    LaunchedEffect(opening, shown) {
        val id = opening ?: return@LaunchedEffect
        val i = shown.indexOfFirst { it.Id == id }
        if (i >= 0) { opening = null; viewing = shown to i }
    }
    viewing?.let { (list, start) ->
        Viewer(db, list, start, state, albumNames, onChanged = { version++ }, onClose = { viewing = null })
        return
    }
    if (intake) {
        com.akashicrecords.slot.IntakePicker(com.akashicrecords.slot.IntakeKind.Photos) { moved -> intake = false; if (moved > 0) version++ }
        return
    }
    generating?.let { album -> com.akashicrecords.slot.SlotGenerateScreen(album) { generating = null } }
    if (generatingLoose) com.akashicrecords.slot.SlotGenerateScreen(null) { generatingLoose = false }
    // Back leaves the selection first; « Déplacer vers… » moves every selected photo at once.
    BackHandler(enabled = selected.isNotEmpty()) { selected = emptySet() }
    BackHandler(enabled = albumActions != null) { albumActions = null }
    binning?.let { album ->
        ProvideSectionStyle(PhotosStyles) {
            com.akashicrecords.corbeille.ConfirmToBin(albumBinWhat(album, photos), onConfirm = {
                scope.launch {
                    com.akashicrecords.corbeille.BinUndo.put(db, "PhotoAlbum", album.Id)
                    if (filter == album.Id) filter = ALL
                    version++
                }
            }, onDismiss = { binning = null })
        }
    }
    renaming?.let { album ->
        ProvideSectionStyle(PhotosStyles) { RenameAlbumDialog(db, album) { renamed -> renaming = null; if (renamed) version++ } }
    }
    // In the section's colours (its Material scheme), like every dialog of a redesigned screen.
    if (moving) ProvideSectionStyle(PhotosStyles) { AlbumPickerDialog(
        db, title = "Déplacer vers…", current = filter.takeIf { it >= 0 },
        question = "${selected.size} photo(s) sélectionnée(s).",
        onPicked = { choice ->
            moving = false
            val ids = selected.toList()
            scope.launch {
                withContext(Dispatchers.IO) { db.photoDao().setAlbum(ids, choice.id) }
                selected = emptySet()
                version++
            }
        },
        onDismiss = { moving = false },
    ) }
    releasing?.let { list ->
        val bytes = remember(list) { list.sumOf { MediaFiles.resolve(context, it.ImagePath)?.length() ?: 0L } }
        val mb = if (bytes >= 1024L * 1024 * 1024) "%.1f Go".format(bytes / (1024.0 * 1024 * 1024)) else "%.1f Mo".format(bytes / (1024.0 * 1024))
        // In the section's colours (its Material scheme), like every dialog of a redesigned screen.
        ProvideSectionStyle(PhotosStyles) { AlertDialog(
            onDismissRequest = { releasing = null },
            title = { Text("Libérer l'espace") },
            text = { Text("${list.size} photo(s) non gardées sont stockées sur ce téléphone (environ $mb). Elles seront retirées du téléphone mais restent sur le serveur : tu les verras toujours en ligne.") },
            confirmButton = {
                TextButton(onClick = {
                    releasing = null
                    scope.launch { withContext(Dispatchers.IO) { HubPhotos.release(context, list) }; version++ }
                }) { Text("Retirer du téléphone") }
            },
            dismissButton = { TextButton(onClick = { releasing = null }) { Text("Annuler") } },
        ) }
    }

    ProvideSectionStyle(PhotosStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        val small = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted)
        val releasable = remember(photos, here, state, albums) { HubPhotos.releasable(context, photos.filter { it.Id in here }, albumNames, state) }
        Column(Modifier.fillMaxSize().background(s.page)) {
        com.akashicrecords.media.UpscaleArrivedBar("Photo", s.bar, s.ink, s.accentInk) { id ->
            opening = id
            scope.launch {
                val p = withContext(Dispatchers.IO) { db.photoDao().getById(id) }
                filter = p?.AlbumId?.takeIf { a -> albums.any { it.Id == a } } ?: ALL
                version++
            }
        }
        // Selecting (long press): a bar pinned above the grid, how many and « Déplacer vers… ».
        if (selected.isNotEmpty()) Row(
            Modifier.fillMaxWidth().background(s.bar).padding(horizontal = s.pageInsetStart - g, vertical = g / 2),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            TextAction("Annuler", { selected = emptySet() }, size = s.base.chipText)
            Text("${selected.size} sélectionnée(s)", style = s.bodyText(), modifier = Modifier.weight(1f).padding(start = g))
            PillButton("Déplacer vers…", { moving = true })
        }
        // An album held (long press on its chip): its two actions, in the same bar.
        else albumActions?.let { album ->
            val putAway = album.HiddenAt != null
            Row(
                Modifier.fillMaxWidth().background(s.bar).padding(horizontal = s.pageInsetStart - g, vertical = g / 2),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                TextAction("Annuler", { albumActions = null }, size = s.base.chipText)
                Text(album.Name, style = s.bodyText(), maxLines = 1, overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f).padding(start = g))
                TextAction(if (putAway) "Ressortir" else "Ranger l'album", {
                    albumActions = null
                    scope.launch {
                        setAlbumHidden(db, album, !putAway)
                        if (!putAway && filter == album.Id) filter = ALL
                        version++
                    }
                }, size = s.base.chipText)
                TextAction("Renommer", { albumActions = null; renaming = album }, size = s.base.chipText)
                TextAction("Supprimer…", { albumActions = null; binning = album }, size = s.base.chipText)
            }
        }
        LazyVerticalGrid(
            columns = GridCells.Adaptive(110.dp),
            contentPadding = PaddingValues(start = 3.dp, end = 3.dp, bottom = g * 3),
            horizontalArrangement = Arrangement.spacedBy(3.dp),
            verticalArrangement = Arrangement.spacedBy(3.dp),
            modifier = Modifier.fillMaxWidth().weight(1f),
        ) {
            item(span = { GridItemSpan(maxLineSpan) }, key = "head") {
                Column {
                    Row(
                        Modifier.fillMaxWidth().padding(start = s.pageInsetStart - 3.dp, end = s.pageInsetStart - g - 3.dp, top = s.base.titleTop),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        SectionTitle("Photos", Modifier.weight(1f))
                        TextAction("+ Ajouter", { add.launch(arrayOf("image/*", "video/*")) }, size = s.base.chipText)
                    }
                    val chipRow = rememberChipRowState()
                    Row(
                        Modifier.fillMaxWidth().chipRowScroll(chipRow)
                            .padding(start = s.pageInsetStart - 3.dp, end = s.pageInsetStart - 3.dp, top = g, bottom = g),
                        horizontalArrangement = Arrangement.spacedBy(g),
                    ) {
                        PillChip("Toutes · ${inView.size}", selected = filter == ALL, modifier = Modifier.keepInView(chipRow, filter == ALL), onClick = { filter = ALL })
                        PillChip("★ Favoris", selected = filter == FAVORITES, modifier = Modifier.keepInView(chipRow, filter == FAVORITES), onClick = { filter = FAVORITES })
                        row.inView.forEach { a ->
                            PillChip(a.Name, selected = filter == a.Id, modifier = Modifier.keepInView(chipRow, filter == a.Id), onLongClick = { albumActions = a }, onClick = { filter = a.Id })
                        }
                        // The put-away albums: one chip, open while asked or while one of them is the open album.
                        if (row.putAway.isNotEmpty()) {
                            val open = putAwayOpen || filter in row.putAwayIds
                            PillChip("${if (open) "▾" else "▸"} Albums rangés (${row.putAway.size})", onClick = { putAwayOpen = !open; if (!putAwayOpen && filter in row.putAwayIds) filter = ALL })
                            if (open) row.putAway.forEach { a ->
                                PillChip(a.Name, selected = filter == a.Id, modifier = Modifier.keepInView(chipRow, filter == a.Id), onLongClick = { albumActions = a }, onClick = { filter = a.Id })
                            }
                        }
                        if (com.akashicrecords.slot.ProfileSlot.active) PillChip("Importer…", onClick = { intake = true })
                        // Generating needs no album: with none open, the pictures come into « Tout ».
                        if (com.akashicrecords.slot.ProfileSlot.active && currentAlbum == null) PillChip("Générer…", onClick = { generatingLoose = true })
                    }
                    // One line under the chips: keeping the open album, freeing the phone, or why some photos are hidden.
                    Row(
                        Modifier.fillMaxWidth().padding(start = s.pageInsetStart - 3.dp, end = s.pageInsetStart - g - 3.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        when {
                            currentAlbum != null -> {
                                val kept = currentAlbum.Name in state.keptAlbums
                                Text(if (kept) "Album gardé hors ligne" else "Album visible en ligne", style = small, modifier = Modifier.weight(1f))
                                if (com.akashicrecords.slot.ProfileSlot.active) TextAction("Générer une image…", { generating = currentAlbum }, size = s.base.chipText)
                                TextAction(if (kept) "Ne plus garder" else "⤓ Garder l'album", {
                                    scope.launch { withContext(Dispatchers.IO) { HubPhotos.setAlbumKept(context, db, currentAlbum, !kept) }; version++ }
                                }, size = s.base.chipText)
                            }
                            !online && photos.size > visible.size ->
                                Text("Hors ligne : seules les photos gardées s'affichent (${photos.size - visible.size} sur le serveur).", style = small, modifier = Modifier.padding(vertical = g))
                            releasable.isNotEmpty() -> {
                                Text("${releasable.size} photo(s) non gardées sur le téléphone", style = small, modifier = Modifier.weight(1f))
                                TextAction("Libérer l'espace", { releasing = releasable }, size = s.base.chipText)
                            }
                        }
                    }
                    if (filter == ALL && yearAgo.isNotEmpty()) {
                        YearAgo(yearAgo.first(), state, here) { viewing = yearAgo to 0 }
                    }
                    if (shown.isEmpty()) {
                        Text(
                            if (photos.isEmpty()) "Aucune photo. Touche « + Ajouter » pour en ajouter depuis le téléphone, ou importe celles du PC (Plus → Réglages)."
                            else if (!online && visible.isEmpty()) "Hors ligne, et aucune photo gardée sur ce téléphone. Ouvre une photo en ligne et touche ⤓ pour la garder."
                            else "Rien ici.",
                            style = s.bodyText(s.inkMuted),
                            modifier = Modifier.padding(horizontal = s.pageInsetStart - 3.dp, vertical = g * 2),
                        )
                    }
                    Spacer(Modifier.height(g / 2))
                }
            }
            items(shown.size, key = { shown[it].Id }) { i ->
                val p = shown[i]
                val isSelected = p.Id in selected
                Box(
                    Modifier.aspectRatio(1f).background(s.card)
                        .then(if (isSelected) Modifier.border(3.dp, s.accent) else Modifier)
                        .combinedClickable(
                            onClick = { if (selected.isEmpty()) viewing = shown to i else selected = if (isSelected) selected - p.Id else selected + p.Id },
                            onLongClick = { selected = selected + p.Id },
                        ),
                ) {
                    val isHere = p.Id in here
                    Thumb(p, state.hashes[HubPhotos.key(p)], isHere, Modifier.fillMaxSize().then(if (isSelected) Modifier.padding(3.dp) else Modifier))
                    if (isSelected) SelectedMark(Modifier.align(Alignment.TopStart).padding(g * 0.75f), s.accent, s.onAccent)
                    val mark = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.onPhoto.copy(alpha = 0.9f))
                    if (Videos.isVideo(p.ImagePath)) Text("▶", style = mark.copy(fontSize = s.base.headingSize), modifier = Modifier.align(Alignment.Center))
                    if (p.IsFavorite) Text("★", style = mark.copy(color = s.mark), modifier = Modifier.align(Alignment.TopEnd).padding(g / 2))
                    if (!isHere) Text("☁", style = mark.copy(fontSize = s.base.smallSize), modifier = Modifier.align(Alignment.BottomStart).padding(g / 2))
                }
            }
        }
        }
    }
}

/** The banner « Il y a un an »: a photo of this day last year, its date-line in italics over the darkened foot. */
@Composable
private fun YearAgo(p: Photo, state: HubPhotos.State, here: Set<Int>, onOpen: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Box(
        Modifier.padding(horizontal = s.pageInsetStart - 3.dp, vertical = g).fillMaxWidth().height(g * 15)
            .clip(s.cardShape).background(s.card).clickable(onClick = onOpen),
        contentAlignment = Alignment.BottomStart,
    ) {
        Thumb(p, state.hashes[HubPhotos.key(p)], p.Id in here, Modifier.fillMaxSize())
        Box(Modifier.matchParentSize().background(Brush.verticalGradient(0.4f to Color.Transparent, 1f to s.page.copy(alpha = 0.75f))))
        Text("Il y a un an", style = s.displayText(s.base.headingSize * 1.1f, italic = true, color = s.onPhoto), modifier = Modifier.padding(start = g * 1.75f, bottom = g * 1.5f))
    }
}
