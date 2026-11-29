package com.akashicrecords.media

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.Palette
import com.akashicrecords.archives.HubPhotos
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.slot.DataFiles
import com.akashicrecords.slot.ProfileSlot
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File

/** One picture offered as the original: its path in Akashic, a label, and how to get its file (and preview). */
private class Candidate(val key: String, val label: String?, val local: File?, val hash: String?)

/**
 * « Avec mon original… »: the original chosen among Akashic's pictures — this picture's versions, then the Archives
 * photos (newest first; a photo only on the hub is fetched when chosen) — or from the phone's gallery. [onPick] gets
 * the original's file.
 */
@Composable
internal fun OriginalPicker(currentPath: String, onDismiss: () -> Unit, onGallery: () -> Unit, onPick: (File) -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var candidates by remember { mutableStateOf<Pair<List<Candidate>, List<Candidate>>?>(null) }
    var status by remember { mutableStateOf<String?>(null) }
    LaunchedEffect(currentPath) {
        candidates = withContext(Dispatchers.IO) {
            val versions = runCatching { ImageEdits.versions(context, currentPath) }.getOrDefault(emptyList())
                .filter { !it.current && it.file != null }
                .map { Candidate(it.path, when { it.step == 0 -> "Original"; it.step > 0 -> "Étape ${it.step}"; else -> "Essai" }, it.file, null) }
            val db = AkashicDatabase.get(context)
            val hashes = if (ProfileSlot.active) emptyMap() else runCatching { HubPhotos.load(db).hashes }.getOrDefault(emptyMap())
            val photos = runCatching { db.photoDao().getAll() }.getOrDefault(emptyList())
                .sortedByDescending { it.Id }
                .filter { !it.ImagePath.equals(currentPath, true) }
                .mapNotNull { p ->
                    val local = MediaFiles.resolve(context, p.ImagePath)?.takeIf { DataFiles.exists(it) }
                    val hash = hashes[HubPhotos.key(p)]
                    if (local == null && hash == null) null else Candidate(p.ImagePath, null, local, hash)
                }
            versions to photos
        }
    }

    fun choose(c: Candidate) {
        c.local?.let { onPick(it); return }
        val hash = c.hash ?: return
        status = "Téléchargement de l'original…"
        scope.launch {
            val file = withContext(Dispatchers.IO) { HubPhotos.blob(context, hash) }
            if (file != null) onPick(file) else status = "Serveur injoignable : réessaie plus tard."
        }
    }

    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Surface(Modifier.fillMaxWidth(0.94f).fillMaxHeight(0.85f), shape = RoundedCornerShape(14.dp), color = Palette.Surface2) {
            Column(Modifier.padding(12.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("L'original de cette image", fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
                    TextButton(onClick = onDismiss) { Text("Fermer") }
                }
                Text(
                    status ?: "Une version de l'image, ou une photo des Archives (même un plan plus large : la partie qui correspond est retrouvée).",
                    fontSize = 12.sp, color = Palette.TextMuted, modifier = Modifier.padding(bottom = 8.dp),
                )
                TextButton(onClick = onGallery) { Text("Depuis la galerie du téléphone…") }
                val all = candidates
                if (all == null) Text("…", color = Palette.TextMuted, modifier = Modifier.padding(12.dp))
                else LazyVerticalGrid(GridCells.Adaptive(104.dp), Modifier.fillMaxSize()) {
                    if (all.first.isNotEmpty()) {
                        item(span = { GridItemSpan(maxLineSpan) }) { Section("Versions de cette image") }
                        items(all.first, key = { "v" + it.key }) { c -> Tile(c) { choose(c) } }
                    }
                    item(span = { GridItemSpan(maxLineSpan) }) { Section("Archives") }
                    items(all.second, key = { "p" + it.key }) { c -> Tile(c) { choose(c) } }
                }
            }
        }
    }
}

@Composable
private fun Section(text: String) =
    Text(text, fontSize = 12.sp, fontWeight = FontWeight.SemiBold, color = Palette.TextFaint, modifier = Modifier.padding(top = 8.dp, bottom = 4.dp))

@Composable
private fun Tile(c: Candidate, onClick: () -> Unit) {
    val context = LocalContext.current
    val thumb by produceState<ImageBitmap?>(null, c.key) {
        value = withContext(Dispatchers.IO) {
            runCatching {
                val file = c.local ?: c.hash?.let { HubPhotos.thumb(context, it) }
                file?.let { ImageEdits.decodeUpright(it, 300)?.asImageBitmap() }
            }.getOrNull()
        }
    }
    Column(Modifier.padding(3.dp).clickable(onClick = onClick), horizontalAlignment = Alignment.CenterHorizontally) {
        Box(Modifier.fillMaxWidth().aspectRatio(1f).clip(RoundedCornerShape(8.dp)).background(Palette.Surface3), contentAlignment = Alignment.Center) {
            val t = thumb
            if (t != null) Image(t, null, Modifier.fillMaxSize(), contentScale = ContentScale.Crop)
            else Text(if (c.local == null) "☁" else "…", color = Palette.TextFaint)
        }
        if (c.label != null) Text(c.label, fontSize = 11.sp, color = Palette.TextMuted)
    }
}
