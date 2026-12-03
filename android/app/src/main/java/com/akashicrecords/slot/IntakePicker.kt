package com.akashicrecords.slot

import com.akashicrecords.style.chipRowScroll
import com.akashicrecords.style.keepInView
import com.akashicrecords.style.rememberChipRowState
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.journaux.datePart
import com.akashicrecords.journaux.frenchDate
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

enum class IntakeKind { Photos, Entries }

private const val ALL = -1
private const val LOOSE = -2

/**
 * « Importer… » in a profile slot (Archives, Journal): picks photos or journal entries of the default data root and
 * moves them here (SlotIntake). Previews are decoded in memory only (the file in filesDir, else the hub's preview);
 * nothing goes to a cache. The controls are in the top bar; [onClose] gets how many items were moved.
 */
@Composable
fun IntakePicker(kind: IntakeKind, onClose: (Int) -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var albums by remember { mutableStateOf<List<SlotIntake.AlbumChoice>>(emptyList()) }
    var photos by remember { mutableStateOf<List<SlotIntake.PhotoChoice>>(emptyList()) }
    var entries by remember { mutableStateOf<List<SlotIntake.EntryChoice>>(emptyList()) }
    var loaded by remember { mutableStateOf(false) }
    var filter by remember { mutableStateOf(ALL) }
    var selected by remember { mutableStateOf(setOf<Int>()) }
    var confirm by remember { mutableStateOf(false) }
    var busy by remember { mutableStateOf(false) }
    var result by remember { mutableStateOf<Pair<Int, String>?>(null) }

    LaunchedEffect(Unit) {
        withContext(Dispatchers.IO) {
            if (SlotIntake.available(context)) {
                if (kind == IntakeKind.Photos) {
                    albums = SlotIntake.albums(context)
                    photos = SlotIntake.photos(context)
                } else {
                    entries = SlotIntake.entries(context)
                }
            }
        }
        loaded = true
    }
    BackHandler(enabled = !busy) { onClose(0) }

    val albumIds = albums.map { it.id }.toSet()
    val shownPhotos = when (filter) {
        ALL -> photos
        LOOSE -> photos.filter { it.albumId == null || it.albumId !in albumIds }
        else -> photos.filter { it.albumId == filter }
    }
    val shownIds = if (kind == IntakeKind.Photos) shownPhotos.map { it.id } else entries.map { it.id }
    val allShown = shownIds.isNotEmpty() && selected.containsAll(shownIds)
    val noun = if (kind == IntakeKind.Photos) "photo" else "entrée"
    fun toggle(id: Int) { selected = if (id in selected) selected - id else selected + id }

    result?.let { (moved, text) ->
        AlertDialog(
            onDismissRequest = {},
            title = { Text("Importer") },
            text = { Text(text) },
            confirmButton = { TextButton(onClick = { onClose(moved) }) { Text("OK") } },
        )
    }
    if (confirm) {
        AlertDialog(
            onDismissRequest = { confirm = false },
            title = { Text("Importer") },
            text = { Text("Déplacer ${selected.size} $noun(s) ici ? Elles ne resteront pas à leur place actuelle.") },
            confirmButton = {
                TextButton(onClick = {
                    confirm = false
                    busy = true
                    val ids = selected.toList()
                    scope.launch {
                        val outcome = withContext(Dispatchers.IO) {
                            runCatching { if (kind == IntakeKind.Photos) SlotIntake.movePhotos(context, ids) else SlotIntake.moveEntries(context, ids) }
                        }
                        busy = false
                        result = outcome.fold(
                            onSuccess = { o ->
                                var text = "${o.moved} $noun(s) importée(s)."
                                if (o.failed.isNotEmpty()) text += "\n\nNon importées (${o.failed.size}) :\n" + o.failed.take(8).joinToString("\n")
                                if (!o.hubDone && o.paired) text += "\n\nLe serveur n'a pas répondu : la fin de l'opération se fera à la prochaine ouverture."
                                o.moved to text
                            },
                            onFailure = { 0 to "L'import s'est arrêté : ${it.message ?: it.javaClass.simpleName}" },
                        )
                    }
                }) { Text("Déplacer") }
            },
            dismissButton = { TextButton(onClick = { confirm = false }) { Text("Annuler") } },
        )
    }

    Column(Modifier.fillMaxSize()) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            TextButton(onClick = { onClose(0) }, enabled = !busy) { Text("Annuler") }
            Text(
                when {
                    busy -> "Import en cours…"
                    selected.isEmpty() -> if (kind == IntakeKind.Photos) "Choisir des photos" else "Choisir des entrées"
                    else -> "${selected.size} $noun(s)"
                },
                fontWeight = FontWeight.Bold, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f),
            )
            TextButton(onClick = { selected = if (allShown) selected - shownIds.toSet() else selected + shownIds }, enabled = !busy && shownIds.isNotEmpty()) {
                Text(if (allShown) "Aucune" else "Tout")
            }
            TextButton(onClick = { confirm = true }, enabled = !busy && selected.isNotEmpty()) { Text("Importer") }
        }
        if (busy) LinearProgressIndicator(Modifier.fillMaxWidth())
        if (loaded && shownIds.isEmpty() && (kind == IntakeKind.Entries || filter == ALL)) {
            Text("Rien à importer.", color = Palette.TextMuted, modifier = Modifier.padding(16.dp))
        }
        if (kind == IntakeKind.Photos) {
            val chipRow = rememberChipRowState()
            Row(Modifier.fillMaxWidth().chipRowScroll(chipRow).padding(horizontal = 12.dp, vertical = 4.dp)) {
                FilterChip(selected = filter == ALL, onClick = { filter = ALL }, label = { Text("Tout · ${photos.size}") }, modifier = Modifier.keepInView(chipRow, filter == ALL))
                val loose = photos.count { it.albumId == null || it.albumId !in albumIds }
                if (loose > 0) {
                    Spacer(Modifier.width(6.dp))
                    FilterChip(selected = filter == LOOSE, onClick = { filter = LOOSE }, label = { Text("Sans album · $loose") }, modifier = Modifier.keepInView(chipRow, filter == LOOSE))
                }
                albums.forEach { a ->
                    Spacer(Modifier.width(6.dp))
                    FilterChip(selected = filter == a.id, onClick = { filter = a.id }, label = { Text("${a.name} · ${photos.count { it.albumId == a.id }}") }, modifier = Modifier.keepInView(chipRow, filter == a.id))
                }
            }
            LazyVerticalGrid(
                columns = GridCells.Adaptive(110.dp),
                contentPadding = PaddingValues(4.dp),
                horizontalArrangement = Arrangement.spacedBy(3.dp),
                verticalArrangement = Arrangement.spacedBy(3.dp),
                modifier = Modifier.fillMaxSize(),
            ) {
                items(shownPhotos.size, key = { shownPhotos[it].id }) { i ->
                    val p = shownPhotos[i]
                    val on = p.id in selected
                    Box(
                        Modifier.aspectRatio(1f).clip(RoundedCornerShape(4.dp)).background(Palette.Surface2)
                            .then(if (on) Modifier.border(3.dp, Palette.Accent, RoundedCornerShape(4.dp)) else Modifier)
                            .clickable(enabled = !busy) { toggle(p.id) },
                    ) {
                        MemoryThumb(p)
                        if (on) Text("✓", color = Palette.Accent, fontWeight = FontWeight.Bold, modifier = Modifier.align(Alignment.TopEnd).padding(6.dp))
                    }
                }
            }
        } else {
            LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(bottom = 24.dp)) {
                items(entries, key = { it.id }) { e ->
                    Row(
                        Modifier.fillMaxWidth().clickable(enabled = !busy) { toggle(e.id) }.padding(horizontal = 8.dp, vertical = 4.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Checkbox(checked = e.id in selected, onCheckedChange = { toggle(e.id) }, enabled = !busy)
                        Column(Modifier.weight(1f)) {
                            Text(datePart(e.entryDate)?.let(::frenchDate) ?: e.entryDate, fontWeight = FontWeight.SemiBold, fontSize = 14.sp)
                            val what = e.title.ifBlank { e.firstLine.ifBlank { "(vide)" } }
                            Text(
                                what + if (e.photos > 0) "  · ${e.photos} photo(s)" else "",
                                color = Palette.TextMuted, fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis,
                            )
                        }
                    }
                }
            }
        }
    }
}

// A preview decoded in memory only (never through the app's image cache or a cache folder).
@Composable
private fun MemoryThumb(p: SlotIntake.PhotoChoice) {
    val context = LocalContext.current
    val image by produceState<ImageBitmap?>(null, p.id) {
        value = withContext(Dispatchers.IO) { SlotIntake.thumb(context, p.imagePath, p.hash, 360)?.asImageBitmap() }
    }
    val shown = image
    if (shown != null) {
        Image(shown, contentDescription = null, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize())
    } else {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
            Text(p.title.ifBlank { "photo" }, fontSize = 10.sp, color = Palette.TextFaint, maxLines = 2, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(6.dp))
        }
    }
}
