package com.akashicrecords.archives

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.room.withTransaction
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Photo
import com.akashicrecords.data.PhotoAlbum
import com.akashicrecords.journaux.nowIso
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * The photos linked to [id] both ways (the one it came from, the ones that came from it, and theirs), without it,
 * oldest first: « Autres versions » in the viewer. Same rule as the desktop's PhotoRepository.Linked.
 */
internal fun linkedPhotos(all: List<Photo>, id: Int): List<Photo> {
    val byId = all.associateBy { it.Id }
    val children = all.filter { it.VersionOfId != null }.groupBy { it.VersionOfId!! }
    val seen = mutableSetOf(id)
    val queue = ArrayDeque(listOf(id))
    while (queue.isNotEmpty()) {
        val at = queue.removeFirst()
        val next = buildList {
            byId[at]?.VersionOfId?.let { if (it in byId) add(it) }
            children[at]?.forEach { add(it.Id) }
        }
        next.filter { seen.add(it) }.forEach { queue.addLast(it) }
    }
    return seen.filter { it != id }.mapNotNull { byId[it] }.sortedBy { it.ImportedAt }
}

/** The album chosen: [id] null = « Sans album ». */
internal data class AlbumChoice(val id: Int?, val name: String)

/**
 * Choosing an album, as the PC's AlbumPickerWindow: « Sans album », each album, or « Nouvel album… » (named here,
 * created on confirm, or the existing one of that name). [current] is selected at first. A plain dialog, like the
 * other confirmations: inside a [com.akashicrecords.style.ProvideSectionStyle] (Nouveau) it takes the section's
 * Material scheme and ink, otherwise the classic one.
 */
@Composable
internal fun AlbumPickerDialog(
    db: AkashicDatabase,
    title: String,
    current: Int?,
    confirm: String = "Déplacer",
    question: String? = null,
    onPicked: (AlbumChoice) -> Unit,
    onDismiss: () -> Unit,
) {
    var albums by remember { mutableStateOf<List<PhotoAlbum>>(emptyList()) }
    LaunchedEffect(Unit) {
        // A put-away album (« Albums rangés ») is not offered, unless the photo is already in it.
        albums = withContext(Dispatchers.IO) { db.photoAlbumDao().getAll() }
            .filter { it.HiddenAt == null || it.Id == current }
            .sortedWith(compareBy(java.text.Collator.getInstance(java.util.Locale.FRENCH)) { it.Name })
    }
    // NEW = « Nouvel album… », null = « Sans album », else an album's id.
    var choice by remember { mutableStateOf<Int?>(current) }
    var newName by remember { mutableStateOf("") }
    var error by remember { mutableStateOf<String?>(null) }
    val scope = rememberCoroutineScope()
    val muted = com.akashicrecords.style.LocalProvidedSectionStyle.current?.inkMuted ?: Palette.TextMuted

    @Composable
    fun AlbumRow(label: String, value: Int?) {
        Row(
            Modifier.fillMaxWidth().clip(RoundedCornerShape(6.dp)).clickable { choice = value; error = null }.padding(vertical = 2.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            RadioButton(selected = choice == value, onClick = { choice = value; error = null })
            Text(label, fontSize = 15.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
    }

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(title) },
        text = {
            Column(Modifier.heightIn(max = 420.dp).verticalScroll(rememberScrollState())) {
                question?.let { Text(it, fontSize = 13.sp, color = muted, modifier = Modifier.padding(bottom = 8.dp)) }
                AlbumRow("Sans album", null)
                albums.forEach { AlbumRow(it.Name, it.Id) }
                AlbumRow("Nouvel album…", NEW)
                if (choice == NEW) OutlinedTextField(
                    value = newName, onValueChange = { newName = it; error = null },
                    label = { Text("Nom du nouvel album") }, singleLine = true,
                    modifier = Modifier.fillMaxWidth().padding(start = 8.dp, top = 4.dp),
                )
                error?.let { Text(it, fontSize = 12.sp, color = muted, modifier = Modifier.padding(top = 6.dp)) }
            }
        },
        confirmButton = {
            TextButton(onClick = {
                when (val c = choice) {
                    null -> onPicked(AlbumChoice(null, "Sans album"))
                    NEW -> {
                        val name = newName.trim()
                        if (name.isEmpty()) { error = "Donne un nom au nouvel album."; return@TextButton }
                        scope.launch {
                            val picked = withContext(Dispatchers.IO) {
                                val existing = db.photoAlbumDao().getAll().firstOrNull { it.Name.equals(name, ignoreCase = true) }
                                if (existing?.HiddenAt != null) db.photoAlbumDao().setHidden(existing.Id, null) // named again: back out
                                existing?.let { AlbumChoice(it.Id, it.Name) }
                                    ?: AlbumChoice(db.photoAlbumDao().add(PhotoAlbum(Name = name, CreatedAt = nowIso())).toInt(), name)
                            }
                            onPicked(picked)
                        }
                    }
                    else -> onPicked(AlbumChoice(c, albums.firstOrNull { it.Id == c }?.Name ?: ""))
                }
            }) { Text(confirm) }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Annuler") } },
    )
}

private const val NEW = Int.MIN_VALUE

// An upscaled copy (`-x4.jpg`, `-x4-2.jpg`): the same rule as the desktop viewer.
private val UPSCALED = Regex("""-x4(-\d+)?\.jpg$""", RegexOption.IGNORE_CASE)

/**
 * The strip under the photo in the viewer (in the layout, never over the picture): « Album : X » with « Changer »,
 * then « Autres versions (N) » as small thumbnails; a tap opens that photo.
 */
@Composable
internal fun PhotoInfoBar(
    albumName: String?,
    linked: List<Photo>,
    current: Photo,
    state: HubPhotos.State,
    onAlbum: () -> Unit,
    onOpen: (Photo) -> Unit,
) {
    val context = LocalContext.current
    Column(Modifier.fillMaxWidth().background(Palette.Surface1).padding(horizontal = 12.dp, vertical = 6.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text("Album : ${albumName ?: "Sans album"}", fontSize = 13.sp, color = Palette.TextMuted, modifier = Modifier.weight(1f), maxLines = 1, overflow = TextOverflow.Ellipsis)
            TextButton(onClick = onAlbum) { Text("Changer d'album", fontSize = 13.sp) }
        }
        if (linked.isNotEmpty()) {
            Text("Autres versions (${linked.size})", fontSize = 12.sp, color = Palette.TextMuted)
            LazyRow(contentPadding = PaddingValues(vertical = 4.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                items(linked, key = { it.Id }) { p ->
                    val label = when {
                        p.Id == current.VersionOfId -> "Origine"
                        p.ImagePath.substringBeforeLast('.').endsWith("-x4") -> "×4"
                        else -> "Version"
                    }
                    Column(horizontalAlignment = Alignment.CenterHorizontally, modifier = Modifier.clip(RoundedCornerShape(4.dp)).clickable { onOpen(p) }) {
                        Box(Modifier.size(56.dp).clip(RoundedCornerShape(4.dp)).background(Palette.Surface2).border(1.dp, Color(0x24FFFFFF), RoundedCornerShape(4.dp))) {
                            Thumb(p, state.hashes[HubPhotos.key(p)], remember(p.Id, p.ImagePath) { HubPhotos.isHere(context, p) }, Modifier.fillMaxSize())
                        }
                        Text(label, fontSize = 12.sp, color = Palette.TextMuted)
                    }
                }
            }
        }
    }
}

/** The ✓ on a selected tile of the grid (with its accent border): a small filled circle, no transparency. */
@Composable
internal fun SelectedMark(modifier: Modifier, fill: Color, ink: Color) {
    Box(modifier.size(24.dp).clip(androidx.compose.foundation.shape.CircleShape).background(fill), contentAlignment = Alignment.Center) {
        Text("✓", fontSize = 14.sp, color = ink)
    }
}

// ---- « Ranger l'album » / « Supprimer l'album » (long press on an album chip; the PC: right click on the album)
//  - put away (PhotoAlbum.HiddenAt, synced): out of the chips, its photos out of « Toutes » and the favourites; kept,
//    under the chip « Albums rangés (N) » at the end of the row, and opened from there as any album;
//  - deleted: the album and its photos to the Corbeille Akashic together (data/AkashicBin), restored together.

/** The albums of the chip row: in view first, then the put-away ones (shown when « Albums rangés » is open). */
internal data class AlbumRow(val inView: List<PhotoAlbum>, val putAway: List<PhotoAlbum>) {
    val putAwayIds: Set<Int> = putAway.map { it.Id }.toSet()

    /** The photos « Toutes » and « Favoris » show: none of a put-away album. */
    fun outOfPutAway(photos: List<Photo>): List<Photo> =
        if (putAwayIds.isEmpty()) photos else photos.filter { it.AlbumId == null || it.AlbumId !in putAwayIds }
}

internal fun albumRow(albums: List<PhotoAlbum>) = AlbumRow(albums.filter { it.HiddenAt == null }, albums.filter { it.HiddenAt != null })

internal suspend fun setAlbumHidden(db: AkashicDatabase, album: PhotoAlbum, hidden: Boolean) = withContext(Dispatchers.IO) {
    db.photoAlbumDao().setHidden(album.Id, if (hidden) com.akashicrecords.data.AkashicBin.stamp() else null)
}

/** The question before an album goes to the bin, with its photos counted. */
internal fun albumBinWhat(album: PhotoAlbum, photos: List<Photo>): String {
    val n = photos.count { it.AlbumId == album.Id }
    return if (n == 0) "l'album « ${album.Name} »" else "l'album « ${album.Name} » et ses $n photo(s)"
}

/**
 * The Classique album chip: Material's FilterChip as before, plus a long press (its press, held, opens [onLongClick];
 * the tap that ends that press is not a click).
 */
@Composable
internal fun LongPressFilterChip(selected: Boolean, label: String, onClick: () -> Unit, onLongClick: () -> Unit, modifier: Modifier = Modifier) {
    val source = remember { androidx.compose.foundation.interaction.MutableInteractionSource() }
    val longTimeout = androidx.compose.ui.platform.LocalViewConfiguration.current.longPressTimeoutMillis
    val haptics = androidx.compose.ui.platform.LocalHapticFeedback.current
    val onLong by rememberUpdatedState(onLongClick)
    var held by remember { mutableStateOf(false) }
    LaunchedEffect(source) {
        source.interactions.collectLatest { i ->
            if (i is androidx.compose.foundation.interaction.PressInteraction.Press) {
                held = false
                kotlinx.coroutines.delay(longTimeout)
                held = true
                haptics.performHapticFeedback(androidx.compose.ui.hapticfeedback.HapticFeedbackType.LongPress)
                onLong()
            }
        }
    }
    FilterChip(
        selected = selected,
        onClick = { if (held) held = false else onClick() },
        label = { Text(label) },
        modifier = modifier,
        interactionSource = source,
    )
}

/** The error for renaming [album] to [name] among [albums], or null when the name can be taken. */
internal fun albumRenameError(album: PhotoAlbum, name: String, albums: List<PhotoAlbum>): String? = when {
    name.isBlank() -> "Donne un nom à l'album."
    albums.any { it.Id != album.Id && it.Name.equals(name.trim(), ignoreCase = true) } -> "Un album porte déjà ce nom."
    else -> null
}

/**
 * « Renommer » (long press on an album chip): the album's name in a field; saved on « Renommer » (the row's Name,
 * synced like any edit). Inside a [com.akashicrecords.style.ProvideSectionStyle] it takes the section's colours.
 */
@Composable
internal fun RenameAlbumDialog(db: AkashicDatabase, album: PhotoAlbum, onDone: (renamed: Boolean) -> Unit) {
    var name by remember { mutableStateOf(album.Name) }
    var error by remember { mutableStateOf<String?>(null) }
    val scope = rememberCoroutineScope()
    val muted = com.akashicrecords.style.LocalProvidedSectionStyle.current?.inkMuted ?: Palette.TextMuted
    AlertDialog(
        onDismissRequest = { onDone(false) },
        title = { Text("Renommer l'album") },
        text = {
            Column {
                OutlinedTextField(
                    value = name, onValueChange = { name = it; error = null },
                    label = { Text("Nom de l'album") }, singleLine = true, modifier = Modifier.fillMaxWidth(),
                )
                error?.let { Text(it, fontSize = 13.sp, color = muted, modifier = Modifier.padding(top = 6.dp)) }
            }
        },
        confirmButton = {
            TextButton(onClick = {
                val wanted = name.trim()
                if (wanted == album.Name) { onDone(false); return@TextButton }
                scope.launch {
                    val problem = withContext(Dispatchers.IO) {
                        val all = db.photoAlbumDao().getAll()
                        albumRenameError(album, wanted, all)
                            ?: null.also {
                                db.photoAlbumDao().update((all.firstOrNull { it.Id == album.Id } ?: album).copy(Name = wanted))
                                // Kept offline under its old name: kept under the new one (HubPhotos.followKeptAlbums).
                                if (!com.akashicrecords.slot.ProfileSlot.active) runCatching { HubPhotos.followKeptAlbums(db.openHelper.writableDatabase) }
                            }
                    }
                    if (problem != null) error = problem else onDone(true)
                }
            }) { Text("Renommer") }
        },
        dismissButton = { TextButton(onClick = { onDone(false) }) { Text("Annuler") } },
    )
}
