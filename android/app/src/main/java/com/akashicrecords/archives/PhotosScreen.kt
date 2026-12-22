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
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.SwipePages
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Photo
import com.akashicrecords.data.PhotoAlbum
import com.akashicrecords.journaux.ConfirmDelete
import com.akashicrecords.journaux.datePart
import com.akashicrecords.journaux.frenchDate
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.media.FileImage
import com.akashicrecords.media.ImageEdits
import com.akashicrecords.media.ImageEditor
import com.akashicrecords.media.ConfirmMakeFinal
import com.akashicrecords.media.LocalImage
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.media.VideoPage
import com.akashicrecords.media.VideoSource
import com.akashicrecords.media.Videos
import com.akashicrecords.media.ZoomState
import com.akashicrecords.media.ZoomableFileImage
import com.akashicrecords.media.ZoomableLocalImage
import com.akashicrecords.media.rememberPageZoomState
import com.akashicrecords.media.cachedImage
import com.akashicrecords.music.rememberOnline
import com.akashicrecords.sync.HubCompute
import com.akashicrecords.sync.SyncService
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

internal const val ALL = -1
internal const val FAVORITES = -2

/**
 * Copies a picture or video of the phone ([uri], any content:// the resolver can open) into the Archives as a new
 * photo, in [albumId] when given. The + of the Archives and the phone's trash (« Relier aux Archives ») both use it.
 * Call it off the main thread (the copy blocks); false when the copy failed.
 */
internal suspend fun importArchivePhoto(
    context: android.content.Context, db: AkashicDatabase, uri: android.net.Uri, albumId: Int?, duplicates: ArchiveDuplicates,
): ImportOutcome {
    // Already in the Archives (same content, any name): not imported a second time.
    val hash = ArchiveDuplicates.hashOf(context, uri) ?: return ImportOutcome.Failed
    if (hash in duplicates) return ImportOutcome.Already
    val taken = PhotoTakenDate.read(context, uri)
    val path = runCatching { MediaFiles.import(context, uri, "archive") }.getOrNull() ?: return ImportOutcome.Failed
    db.photoDao().add(
        Photo(ImagePath = path, Title = "", Description = "", TakenDate = taken, Tags = "", IsFavorite = false,
            AlbumId = albumId, ImportedAt = nowIso()),
    )
    duplicates.add(hash)
    return ImportOutcome.Imported
}

internal enum class ImportOutcome { Imported, Already, Failed }

/** The + of the Archives (both looks): imports [uris], then says what was left out. Off the main thread. */
internal suspend fun importArchivePhotos(context: android.content.Context, db: AkashicDatabase, uris: List<android.net.Uri>, albumId: Int?) {
    val duplicates = ArchiveDuplicates.load(context, db)
    val outcomes = uris.map { importArchivePhoto(context, db, it, albumId, duplicates) }
    val already = outcomes.count { it == ImportOutcome.Already }
    val failed = outcomes.count { it == ImportOutcome.Failed }
    val note = listOfNotNull(
        when (already) { 0 -> null; 1 -> "1 photo déjà dans les Archives : pas importée une deuxième fois."
            else -> "$already photos déjà dans les Archives : pas importées une deuxième fois." },
        if (failed > 0) "$failed fichier(s) n'ont pas pu être importés." else null,
    ).joinToString("\n")
    if (note.isNotEmpty()) withContext(Dispatchers.Main) { android.widget.Toast.makeText(context, note, android.widget.Toast.LENGTH_LONG).show() }
}

// « Style de l'app »: Nouveau = PhotosNew.kt, Classique = the gallery below.
@Composable
fun PhotosTab(db: AkashicDatabase) {
    if (com.akashicrecords.style.isNewLook()) PhotosTabNew(db) else PhotosTabClassic(db)
}

// Archives → Photos on the phone: a gallery (album chips, square thumbnails), a full-screen viewer to swipe through,
// ★ favourite, and + to add pictures from the phone. (Same tables as the PC: a PC import replaces them, until the
// server syncs both ways.)
@Composable
@OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)
private fun PhotosTabClassic(db: AkashicDatabase) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var photos by remember { mutableStateOf<List<Photo>>(emptyList()) }
    var albums by remember { mutableStateOf<List<PhotoAlbum>>(emptyList()) }
    var filter by remember { mutableStateOf(ALL) }
    var viewing by remember { mutableStateOf<Int?>(null) } // index in the shown list
    var version by remember { mutableStateOf(0) }
    var state by remember { mutableStateOf(HubPhotos.State(emptyMap(), emptySet(), emptySet())) }
    var here by remember { mutableStateOf<Set<Int>>(emptySet()) } // ids of the photos stored on this phone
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
    val synced by SyncService.dataVersion.collectAsState()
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
    // Offline, only the photos stored here; online, every photo (the hub's ones load as previews).
    // A profile slot keeps no file here (they live on the hub): every photo is listed, unreachable ones show empty.
    val visible = if (online || com.akashicrecords.slot.ProfileSlot.active) photos else photos.filter { it.Id in here }
    val row = albumRow(albums)
    val inView = row.outOfPutAway(visible) // « Tout » and « Favoris »: not the photos of a put-away album
    val shown = when (filter) {
        ALL -> inView
        FAVORITES -> inView.filter { it.IsFavorite }
        else -> visible.filter { it.AlbumId == filter }
    }
    val albumNames = albums.associate { it.Id to it.Name }
    val currentAlbum = albums.firstOrNull { it.Id == filter }
    val add = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
        if (uris.isEmpty()) return@rememberLauncherForActivityResult
        scope.launch {
            withContext(Dispatchers.IO) {
                importArchivePhotos(context, db, uris, filter.takeIf { it >= 0 })
            }
            version++
        }
    }

    LaunchedEffect(opening, shown) {
        val id = opening ?: return@LaunchedEffect
        val i = shown.indexOfFirst { it.Id == id }
        if (i >= 0) { opening = null; viewing = i }
    }
    viewing?.let { start ->
        Viewer(db, shown, start, state, albumNames, onChanged = { version++ }, onClose = { viewing = null })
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
        com.akashicrecords.corbeille.ConfirmToBin(albumBinWhat(album, photos), onConfirm = {
            scope.launch {
                com.akashicrecords.corbeille.BinUndo.put(db, "PhotoAlbum", album.Id)
                if (filter == album.Id) filter = ALL
                version++
            }
        }, onDismiss = { binning = null })
    }
    renaming?.let { album -> RenameAlbumDialog(db, album) { renamed -> renaming = null; if (renamed) version++ } }
    if (moving) AlbumPickerDialog(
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
    )
    releasing?.let { list ->
        val bytes = remember(list) { list.sumOf { MediaFiles.resolve(context, it.ImagePath)?.length() ?: 0L } }
        val mb = if (bytes >= 1024L * 1024 * 1024) "%.1f Go".format(bytes / (1024.0 * 1024 * 1024)) else "%.1f Mo".format(bytes / (1024.0 * 1024))
        AlertDialog(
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
        )
    }

    Column(Modifier.fillMaxSize()) {
        com.akashicrecords.media.UpscaleArrivedBar("Photo", Palette.Surface2, Palette.Text, Palette.Accent) { id ->
            opening = id
            scope.launch {
                val p = withContext(Dispatchers.IO) { db.photoDao().getById(id) }
                filter = p?.AlbumId?.takeIf { a -> albums.any { it.Id == a } } ?: ALL
                version++
            }
        }
        if (selected.isNotEmpty()) {
            // Selecting (long press): the bar at the top says how many and offers the move, instead of the albums.
            Row(Modifier.fillMaxWidth().background(Palette.Surface2).padding(horizontal = 8.dp, vertical = 2.dp), verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = { selected = emptySet() }) { Text("Annuler") }
                Text("${selected.size} sélectionnée(s)", fontSize = 14.sp, modifier = Modifier.weight(1f))
                TextButton(onClick = { moving = true }) { Text("Déplacer vers…") }
            }
        } else if (albumActions != null) {
            // An album held (long press on its chip): its two actions, in the same bar.
            val album = albumActions!!
            val putAway = album.HiddenAt != null
            Row(Modifier.fillMaxWidth().background(Palette.Surface2).padding(horizontal = 8.dp, vertical = 2.dp), verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = { albumActions = null }) { Text("Annuler") }
                Text(album.Name, fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
                TextButton(onClick = {
                    albumActions = null
                    scope.launch {
                        setAlbumHidden(db, album, !putAway)
                        if (!putAway && filter == album.Id) filter = ALL
                        version++
                    }
                }) { Text(if (putAway) "Ressortir" else "Ranger l'album") }
                TextButton(onClick = { albumActions = null; renaming = album }) { Text("Renommer") }
                TextButton(onClick = { albumActions = null; binning = album }) { Text("Supprimer…") }
            }
        } else {
        val chipRow = rememberChipRowState()
        Row(Modifier.fillMaxWidth().chipRowScroll(chipRow).padding(horizontal = 12.dp, vertical = 4.dp)) {
            FilterChip(selected = filter == ALL, onClick = { filter = ALL }, label = { Text("Tout · ${inView.size}") }, modifier = Modifier.keepInView(chipRow, filter == ALL))
            Spacer(Modifier.width(6.dp))
            FilterChip(selected = filter == FAVORITES, onClick = { filter = FAVORITES }, label = { Text("★ Favoris") }, modifier = Modifier.keepInView(chipRow, filter == FAVORITES))
            row.inView.forEach { a ->
                Spacer(Modifier.width(6.dp))
                LongPressFilterChip(filter == a.Id, a.Name, onClick = { filter = a.Id }, onLongClick = { albumActions = a }, modifier = Modifier.keepInView(chipRow, filter == a.Id))
            }
            // The put-away albums: one chip, open while asked or while one of them is the open album.
            if (row.putAway.isNotEmpty()) {
                val open = putAwayOpen || filter in row.putAwayIds
                Spacer(Modifier.width(6.dp))
                AssistChip(onClick = { putAwayOpen = !open; if (!putAwayOpen && filter in row.putAwayIds) filter = ALL },
                    label = { Text("${if (open) "▾" else "▸"} Albums rangés (${row.putAway.size})") })
                if (open) row.putAway.forEach { a ->
                    Spacer(Modifier.width(6.dp))
                    LongPressFilterChip(filter == a.Id, a.Name, onClick = { filter = a.Id }, onLongClick = { albumActions = a }, modifier = Modifier.keepInView(chipRow, filter == a.Id))
                }
            }
            if (com.akashicrecords.slot.ProfileSlot.active) {
                Spacer(Modifier.width(6.dp))
                AssistChip(onClick = { intake = true }, label = { Text("Importer…") })
                // Generating needs no album: with none open, the pictures come into « Tout ».
                if (currentAlbum == null) {
                    Spacer(Modifier.width(6.dp))
                    AssistChip(onClick = { generatingLoose = true }, label = { Text("Générer…") })
                }
            }
        }
        }
        // One line under the chips: keeping the open album, freeing the phone, or why some photos are hidden.
        val releasable = remember(photos, here, state, albums) { HubPhotos.releasable(context, photos.filter { it.Id in here }, albumNames, state) }
        Row(Modifier.fillMaxWidth().padding(horizontal = 12.dp), verticalAlignment = Alignment.CenterVertically) {
            when {
                currentAlbum != null -> {
                    val kept = currentAlbum.Name in state.keptAlbums
                    Text(if (kept) "Album gardé hors ligne" else "Album visible en ligne", fontSize = 12.sp, color = Palette.TextMuted, modifier = Modifier.weight(1f))
                    if (com.akashicrecords.slot.ProfileSlot.active) TextButton(onClick = { generating = currentAlbum }) { Text("Générer une image…") }
                    TextButton(onClick = {
                        scope.launch { withContext(Dispatchers.IO) { HubPhotos.setAlbumKept(context, db, currentAlbum, !kept) }; version++ }
                    }) { Text(if (kept) "Ne plus garder" else "⤓ Garder l'album") }
                }
                !online && photos.size > visible.size ->
                    Text("Hors ligne : seules les photos gardées s'affichent (${photos.size - visible.size} sur le serveur).", fontSize = 12.sp, color = Palette.TextMuted, modifier = Modifier.padding(vertical = 8.dp))
                releasable.isNotEmpty() -> {
                    Text("${releasable.size} photo(s) non gardées sur le téléphone", fontSize = 12.sp, color = Palette.TextMuted, modifier = Modifier.weight(1f))
                    TextButton(onClick = { releasing = releasable }) { Text("Libérer l'espace") }
                }
            }
        }
        Box(Modifier.fillMaxSize()) {
            if (shown.isEmpty()) {
                Text(
                    if (photos.isEmpty()) "Aucune photo. Touche + pour en ajouter depuis le téléphone, ou importe celles du PC (Plus → Réglages)."
                    else if (!online && visible.isEmpty()) "Hors ligne, et aucune photo gardée sur ce téléphone. Ouvre une photo en ligne et touche ⤓ pour la garder."
                    else "Rien ici.",
                    color = Palette.TextMuted, modifier = Modifier.padding(16.dp),
                )
            }
            LazyVerticalGrid(
                columns = GridCells.Adaptive(110.dp),
                contentPadding = PaddingValues(start = 4.dp, end = 4.dp, bottom = 88.dp),
                horizontalArrangement = Arrangement.spacedBy(3.dp),
                verticalArrangement = Arrangement.spacedBy(3.dp),
                modifier = Modifier.fillMaxSize(),
            ) {
                items(shown.size, key = { shown[it].Id }) { i ->
                    val p = shown[i]
                    val isSelected = p.Id in selected
                    Box(
                        Modifier.aspectRatio(1f).clip(RoundedCornerShape(4.dp)).background(Palette.Surface2)
                            .then(if (isSelected) Modifier.border(3.dp, Palette.Accent, RoundedCornerShape(4.dp)) else Modifier)
                            .combinedClickable(
                                onClick = { if (selected.isEmpty()) viewing = i else selected = if (isSelected) selected - p.Id else selected + p.Id },
                                onLongClick = { selected = selected + p.Id },
                            ),
                    ) {
                        val isHere = p.Id in here
                        Thumb(p, state.hashes[HubPhotos.key(p)], isHere, Modifier.fillMaxSize().then(if (isSelected) Modifier.padding(3.dp) else Modifier))
                        if (Videos.isVideo(p.ImagePath)) Text("▶", fontSize = 20.sp, color = Color.White.copy(alpha = 0.9f), modifier = Modifier.align(Alignment.Center))
                        if (p.IsFavorite) Text("★", color = Color(0xFFF2C14E), modifier = Modifier.align(Alignment.TopEnd).padding(4.dp))
                        if (!isHere) Text("☁", fontSize = 12.sp, color = Color.White.copy(alpha = 0.85f), modifier = Modifier.align(Alignment.BottomStart).padding(4.dp))
                        if (isSelected) SelectedMark(Modifier.align(Alignment.TopStart).padding(6.dp), Palette.Accent, Palette.AppBg)
                    }
                }
            }
            if (selected.isEmpty()) FloatingActionButton(
                onClick = { add.launch(arrayOf("image/*", "video/*")) },
                containerColor = Palette.Accent,
                modifier = Modifier.align(Alignment.BottomEnd).padding(16.dp),
            ) { Text("+", fontSize = 24.sp) }
        }
    }
}

// The picture in the grid: its file when stored here, else the hub's preview. Its title when neither is there.
@Composable
internal fun Thumb(p: Photo, hash: String?, isHere: Boolean, modifier: Modifier) {
    val context = LocalContext.current
    when {
        isHere -> LocalImage(p.ImagePath, modifier, maxSide = 360, crop = true)
        hash != null -> FileImage("hub-thumb:$hash", modifier, 360, crop = true) { HubPhotos.thumb(context, hash) }
        else -> NotOnServer(p, modifier)
    }
}

// The picture full screen, zoomable: its file when stored here, else the hub's whole photo (over the grid's
// preview while it arrives).
@Composable
private fun Large(p: Photo, hash: String?, isHere: Boolean, zoom: ZoomState, active: Boolean) {
    val context = LocalContext.current
    val modifier = Modifier.fillMaxSize()
    // A video plays in place (no zoom): from its file, else streamed from the hub.
    if (Videos.isVideo(p.ImagePath)) {
        val credentials = remember { SyncService.credentials(context) }
        when {
            isHere -> VideoPage(VideoSource.Stored(p.ImagePath, if (hash != null && credentials != null) VideoSource.Hub(credentials.first, credentials.second, hash) else null), active, modifier)
            hash != null && credentials != null -> VideoPage(VideoSource.Hub(credentials.first, credentials.second, hash), active, modifier)
            else -> NotOnServer(p, modifier)
        }
        return
    }
    when {
        isHere -> ZoomableLocalImage(p.ImagePath, zoom, modifier)
        hash != null -> ZoomableFileImage("hub:$hash", zoom, modifier, placeholder = cachedImage("hub-thumb:$hash", 360)) {
            HubPhotos.original(context, p, hash)
        }
        else -> NotOnServer(p, modifier)
    }
}

@Composable
private fun NotOnServer(p: Photo, modifier: Modifier) {
    Box(modifier, contentAlignment = Alignment.Center) {
        Text(p.Title.ifBlank { "Photo pas encore sur le serveur" }, fontSize = 11.sp, color = Palette.TextFaint, textAlign = TextAlign.Center, modifier = Modifier.padding(6.dp), maxLines = 3, overflow = TextOverflow.Ellipsis)
    }
}

@Composable
internal fun Viewer(
    db: AkashicDatabase, photos: List<Photo>, start: Int, state: HubPhotos.State, albumNames: Map<Int, String>,
    onChanged: () -> Unit, onClose: () -> Unit,
) {
    BackHandler(onBack = onClose)
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    // Kept here, by key: changes show at once, the gallery reloads on close.
    var kept by remember { mutableStateOf(state.kept) }
    var page by remember { mutableStateOf(start.coerceIn(0, (photos.size - 1).coerceAtLeast(0))) }
    // Local copy, so ★ and deletions show at once.
    var list by remember { mutableStateOf(photos) }
    val paired = remember { HubCompute.canAsk(context) }
    var upscaling by remember { mutableStateOf(false) }
    var note by remember { mutableStateOf<String?>(null) } // the answer to « ×4 », under the photo
    var menu by remember { mutableStateOf(false) }
    var editing by remember { mutableStateOf<Photo?>(null) }
    var reverting by remember { mutableStateOf(false) }
    var finalizing by remember { mutableStateOf<Photo?>(null) } // « Rendre définitif » waiting for its confirmation
    var zoomed by remember { mutableStateOf(false) } // the shown photo is zoomed in: no swipe to the next
    var names by remember { mutableStateOf(albumNames) } // grows when « Nouvel album… » makes one
    var choosingAlbum by remember { mutableStateOf<Photo?>(null) } // « Changer d'album… » (⋮) / « Changer d'album » (bar)
    // Every photo (not only the shown ones), for « Autres versions »: reloaded after a change made here.
    var everything by remember { mutableStateOf(photos) }
    var reload by remember { mutableStateOf(0) }
    LaunchedEffect(reload) { everything = withContext(Dispatchers.IO) { db.photoDao().getAll() } }
    // Something arrived from another device: the photos are read again here, the viewer stays open (the line of a ×4
    // that arrived shows under the photo); a photo deleted elsewhere is skipped (refreshViewerList).
    var binnedHere by remember { mutableStateOf<Map<Int, Int>>(emptyMap()) } // put in the bin here (🗑): id → its place in the list
    val synced by SyncService.dataVersion.collectAsState()
    var seenSync by remember { mutableStateOf(synced) }
    LaunchedEffect(synced) {
        if (synced == seenSync) return@LaunchedEffect
        seenSync = synced
        val all = withContext(Dispatchers.IO) { db.photoDao().getAll() }
        everything = all
        // (A photo just put in the bin here, its write maybe not done yet, stays out.)
        val (next, at) = refreshViewerList(list, page, all.associateBy { it.Id } - binnedHere.keys)
        list = next
        page = at
    }
    // « Annuler » after 🗑: the photo comes back where it was, on screen (the viewer stays open).
    val restored = com.akashicrecords.corbeille.BinUndo.restored
    var seenRestore by remember { mutableStateOf(restored?.serial) }
    LaunchedEffect(restored?.serial) {
        val r = restored ?: return@LaunchedEffect
        if (r.serial == seenRestore) return@LaunchedEffect
        seenRestore = r.serial
        val at = binnedHere[r.id]?.takeIf { r.table == "Photo" } ?: return@LaunchedEffect
        binnedHere = binnedHere - r.id
        val back = withContext(Dispatchers.IO) { db.photoDao().getById(r.id) } ?: return@LaunchedEffect
        if (list.any { it.Id == back.Id }) return@LaunchedEffect
        val i = at.coerceIn(0, list.size)
        list = list.take(i) + back + list.drop(i)
        page = i
        reload++
    }
    // A new path is a new file: the viewer and the gallery's image caches (keyed by path) show it at once.
    fun replacePath(id: Int, path: String) {
        list = list.map { if (it.Id == id) it.copy(ImagePath = path) else it }
        reload++
        onChanged()
    }
    LaunchedEffect(page) { note = null }
    if (list.isEmpty()) { onClose(); return }
    val current = list[page.coerceIn(0, list.lastIndex)]
    editing?.let { p ->
        ImageEditor(
            table = "Photo", id = p.Id, currentPath = p.ImagePath,
            // The whole photo: the file kept here, else the hub's copy the viewer opens (fetched if needed).
            source = { HubPhotos.original(context, p, state.hashes[HubPhotos.key(p)]) },
            onClose = { editing = null },
            onChanged = { path -> replacePath(p.Id, path) },
            // The viewer is shared by both looks and opens outside the Photos style: its tokens are handed over here.
            look = com.akashicrecords.style.rememberSectionStyle(com.akashicrecords.style.PhotosStyles),
            // The new photo joins the viewer's list right after this one (the counter « 3 / 11 » counts it at once),
            // as a linked photo opened from « Autres versions » does.
            onKeptApart = { text, newId ->
                note = text
                scope.launch {
                    val added = withContext(Dispatchers.IO) { db.photoDao().getById(newId) }
                    if (added != null && list.none { it.Id == added.Id }) {
                        val at = list.indexOfFirst { it.Id == p.Id }.let { if (it >= 0) it + 1 else list.size }
                        list = list.take(at) + added + list.drop(at)
                    }
                    reload++
                    onChanged()
                }
            },
        )
    }
    // The viewer is shared by both looks: in Nouveau the picker takes the Photos section's colours, as the editor does.
    val newLook = com.akashicrecords.style.isNewLook()
    choosingAlbum?.let { p ->
        @Composable
        fun inLook(content: @Composable () -> Unit) =
            if (newLook) com.akashicrecords.style.ProvideSectionStyle(com.akashicrecords.style.PhotosStyles, content) else content()
        inLook { AlbumPickerDialog(
            db, title = "Album de la photo", current = p.AlbumId, confirm = "Choisir",
            onPicked = { choice ->
                choosingAlbum = null
                choice.id?.let { names = names + (it to choice.name) }
                list = list.map { if (it.Id == p.Id) it.copy(AlbumId = choice.id) else it }
                scope.launch {
                    withContext(Dispatchers.IO) { db.photoDao().setAlbum(listOf(p.Id), choice.id) }
                    note = if (choice.id == null) "Photo retirée de son album." else "Photo rangée dans « ${choice.name} »."
                    reload++
                    onChanged()
                }
            },
            onDismiss = { choosingAlbum = null },
        ) }
    }

    Column(Modifier.fillMaxSize().background(Color(0xFF07070A))) {
        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(horizontal = 4.dp)) {
            TextButton(onClick = onClose) { Text("← Photos") }
            Spacer(Modifier.weight(1f))
            Text("${page + 1} / ${list.size}", fontSize = 12.sp, color = Palette.TextMuted)
            val k = HubPhotos.key(current)
            val hash = state.hashes[k]
            // (A kept album's photos are marked kept one by one at the next sync, see FileSync.applyKeptLists.)
            val isKept = k in kept
            // Kept here (⤓ filled) or only on the server (☁). A photo not on the server yet stays on this phone.
            if (hash != null) TextButton(onClick = {
                val keep = !isKept
                kept = if (keep) kept + k else kept - k
                scope.launch { withContext(Dispatchers.IO) { HubPhotos.setKept(context, db, current, keep, hash) }; onChanged() }
            }) { Text(if (isKept) "✓ Gardée" else "⤓ Garder", fontSize = 13.sp, color = if (isKept) Palette.Accent else Palette.Text) }
            // Upscale ×4 on the PC or the hub: the result is added to the same album, here at the next sync.
            val video = Videos.isVideo(current.ImagePath)
            // Not on a picture that already is a ×4 result (the hub refuses it: same rule, media/UpscaleArrivals).
            if (paired && !video && !com.akashicrecords.media.UpscaleArrivals.isUpscaled(current.ImagePath, current.AlbumId?.let { names[it] })) TextButton(enabled = !upscaling, onClick = {
                val id = current.Id
                upscaling = true
                note = "Envoi pour agrandissement…"
                scope.launch { note = HubCompute.upscaleNote(context, "Photo", id.toLong()); upscaling = false }
            }) { Text("×4", fontSize = 13.sp) }
            // ⋮ : « Changer d'album… » (a video too), « Modifier » (rotate, crop, contrast, saturation) and, after an edit,
            // « Revenir à l'original ».
            Box {
                TextButton(enabled = !reverting, onClick = { menu = true }) { Text("⋮", fontSize = 18.sp) }
                DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                    DropdownMenuItem(text = { Text("Changer d'album…") }, onClick = { menu = false; choosingAlbum = current })
                    if (!com.akashicrecords.slot.ProfileSlot.active) DropdownMenuItem(text = { Text("Partager") }, onClick = {
                        menu = false
                        val p = current
                        scope.launch {
                            val file = withContext(Dispatchers.IO) { HubPhotos.original(context, p, state.hashes[HubPhotos.key(p)]) }
                            note = if (file == null) "La photo n'est ni sur ce téléphone ni sur le serveur."
                            else com.akashicrecords.media.ShareFiles.share(context, listOf(com.akashicrecords.media.ShareFiles.Item(file, com.akashicrecords.media.ShareFiles.nameFor(p.Title, "Photo", p.ImagePath))))
                        }
                    })
                    if (!video) DropdownMenuItem(text = { Text("Modifier") }, onClick = { menu = false; editing = current })
                    if (!video && ImageEdits.hasPreviousStep(current.ImagePath)) DropdownMenuItem(text = { Text("Annuler la dernière étape") }, onClick = {
                        menu = false
                        val p = current
                        reverting = true
                        scope.launch {
                            ImageEdits.undo(context, "Photo", p.Id, p.ImagePath)
                                .onSuccess { path -> replacePath(p.Id, path); note = "Version précédente rétablie." }
                                .onFailure { note = it.message }
                            reverting = false
                        }
                    })
                    if (!video && ImageEdits.isEdited(current.ImagePath)) DropdownMenuItem(text = { Text("Revenir à l'original") }, onClick = {
                        menu = false
                        val p = current
                        reverting = true
                        scope.launch {
                            ImageEdits.revert(context, "Photo", p.Id, p.ImagePath)
                                .onSuccess { path -> replacePath(p.Id, path); note = "Original rétabli." }
                                .onFailure { note = it.message }
                            reverting = false
                        }
                    })
                    if (!video && ImageEdits.isEdited(current.ImagePath)) DropdownMenuItem(text = { Text("Rendre définitif") }, onClick = {
                        menu = false
                        finalizing = current
                    })
                }
            }
            TextButton(onClick = {
                val updated = current.copy(IsFavorite = !current.IsFavorite)
                list = list.map { if (it.Id == updated.Id) updated else it }
                scope.launch { withContext(Dispatchers.IO) { db.photoDao().update(updated) }; onChanged() }
            }) { Text(if (current.IsFavorite) "★" else "☆", fontSize = 22.sp, color = if (current.IsFavorite) Color(0xFFF2C14E) else Palette.Text) }
            // Straight to the Corbeille Akashic, « Supprimé · Annuler » in the bottom bar (no question first).
            TextButton(onClick = {
                val gone = current
                binnedHere = binnedHere + (gone.Id to list.indexOfFirst { it.Id == gone.Id }.coerceAtLeast(0))
                list = list.filter { it.Id != gone.Id }
                page = page.coerceAtMost((list.size - 1).coerceAtLeast(0))
                com.akashicrecords.corbeille.BinUndo.putSoon(db, "Photo", gone.Id) { reload++; onChanged() }
            }) { Text("🗑") }
        }
        // Pinch / double tap to zoom (media/Zoomable.kt); while the shown photo is zoomed a drag moves around it
        // instead of going to the next one.
        SwipePages(
            count = list.size, page = page, onPageChange = { page = it }, modifier = Modifier.fillMaxWidth().weight(1f),
            verticalAlignment = Alignment.CenterVertically, userScrollEnabled = !zoomed,
        ) { i ->
            val p = list.getOrNull(i) ?: return@SwipePages
            val zoom = rememberPageZoomState(i == page) { zoomed = it }
            Large(p, state.hashes[HubPhotos.key(p)], remember(p.Id, p.ImagePath, kept) { HubPhotos.isHere(context, p) }, zoom, i == page)
        }
        Column(Modifier.fillMaxWidth().padding(16.dp)) {
            note?.let { Text(it, fontSize = 12.sp, color = Palette.Accent, modifier = Modifier.padding(bottom = 4.dp)) }
            // « La version ×4 est arrivée » (media/UpscaleArrivals), in the layout under the photo, with « Voir ».
            com.akashicrecords.media.UpscaleArrivals.arrived?.takeIf { it.table == "Photo" }?.let { a ->
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(a.text, fontSize = 13.sp, color = Palette.Accent, modifier = Modifier.weight(1f))
                    a.rowId?.let { id ->
                        TextButton(onClick = {
                            com.akashicrecords.media.UpscaleArrivals.dismiss()
                            scope.launch {
                                val p = withContext(Dispatchers.IO) { db.photoDao().getById(id) } ?: return@launch
                                val at = list.indexOfFirst { it.Id == p.Id }
                                if (at >= 0) page = at
                                else {
                                    val i = page.coerceIn(0, list.lastIndex) + 1
                                    list = list.take(i) + p + list.drop(i)
                                    page = i
                                }
                                reload++
                                onChanged()
                            }
                        }, modifier = Modifier.heightIn(min = 48.dp)) { Text("Voir", fontSize = 13.sp) }
                    }
                    TextButton(onClick = { com.akashicrecords.media.UpscaleArrivals.dismiss() }, modifier = Modifier.heightIn(min = 48.dp)) { Text("OK", fontSize = 13.sp) }
                }
            }
            if (current.Title.isNotBlank()) Text(current.Title, fontSize = 16.sp)
            val date = current.TakenDate?.let(::datePart)
            if (date != null) Text(frenchDate(date), fontSize = 12.sp, color = Palette.TextMuted)
            if (current.Description.isNotBlank()) Text(current.Description, fontSize = 13.sp, color = Palette.TextMuted, modifier = Modifier.padding(top = 4.dp))
        }
        // Under the photo, in the layout: its album, and the photos it is linked to (kept apart, ×4, its origin).
        val linked = remember(everything, current.Id) { linkedPhotos(everything.map { e -> list.firstOrNull { it.Id == e.Id } ?: e }, current.Id) }
        PhotoInfoBar(
            albumName = current.AlbumId?.let { names[it] }, linked = linked, current = current, state = state,
            onAlbum = { choosingAlbum = current },
            onOpen = { p ->
                // In the list shown: go to it. Otherwise (another album, a filter) it is added after this one.
                val at = list.indexOfFirst { it.Id == p.Id }
                if (at >= 0) page = at
                else {
                    val i = page.coerceIn(0, list.lastIndex) + 1
                    list = list.take(i) + p + list.drop(i)
                    page = i
                }
            },
        )
    }
    finalizing?.let { p ->
        ConfirmMakeFinal(
            onConfirm = {
                finalizing = null
                reverting = true
                note = "Finalisation…"
                scope.launch {
                    ImageEdits.makeFinal(context, "Photo", p.Id)
                        .onSuccess { path -> replacePath(p.Id, path); note = "Modification rendue définitive." }
                        .onFailure { note = it.message }
                    reverting = false
                }
            },
            onDismiss = { finalizing = null },
        )
    }
}
