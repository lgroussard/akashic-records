package com.akashicrecords.music

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.ConfigStore
import com.akashicrecords.data.MusicTrack
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// The full player in the new look (« Style de l'app » = Nouveau; Classique = FullPlayer.kt): a plum night. The album
// and « File (n) » on top, a large square in place of a cover (none is known for a playing track), the song, a thin
// position bar, ⏮ / a big round ❚❚ ▶ / ⏭ with shuffle and ⤓ (keep a suggestion) at the sides, then « À suivre » and
// « Similaires » and « ■ Arrêter ». Same actions as the classic sheet; opened the same way, from the mini-player.

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun FullPlayerNew(db: AkashicDatabase, player: PlayerConnection, startOnSimilar: Boolean, onClose: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val ui = player.ui
    val library = remember { MusicLibrary.get(context) }
    val playable by produceState<List<MusicTrack>>(emptyList()) {
        value = withContext(Dispatchers.IO) { db.musicTrackDao().getAll() }.filter { library.uriFor(it) != null }
    }
    var section by remember { mutableStateOf(if (startOnSimilar) "Similar" else "Queue") }
    // The list open: the cover folds into a small row so « À suivre » / « Similaires » get the screen, not one line.
    var listOpen by rememberSaveable { mutableStateOf(startOnSimilar) }
    val saveUrl = ui.suggestionTitle?.let { Downloader.searchQuery(it, ui.suggestionArtist ?: "") }
    var saved by remember(saveUrl) { mutableStateOf(false) }
    LaunchedEffect(saveUrl) {
        saved = saveUrl != null && withContext(Dispatchers.IO) { db.downloadItemDao().countQueuedByUrl(saveUrl) > 0 }
    }

    ProvideSectionStyle(MusicStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        ModalBottomSheet(
            onDismissRequest = onClose,
            sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
            containerColor = s.deep,
            dragHandle = { Box(Modifier.padding(vertical = g * 1.25f).size(width = g * 4, height = 4.dp).clip(s.pillShape).background(s.deepTrack)) },
        ) {
            BoxWithConstraints(
                Modifier.fillMaxWidth().fillMaxHeight(0.94f)
                    .background(Brush.verticalGradient(0f to s.deep, 0.45f to s.pageAlt, 1f to s.page)),
            ) {
                // The square shrinks on short screens so « À suivre » keeps some room.
                val art = minOf(maxWidth - s.pageInsetStart * 2.5f, maxHeight * 0.34f)
                Column(Modifier.fillMaxSize()) {
                    Row(Modifier.fillMaxWidth().padding(horizontal = s.pageInsetStart - g), verticalAlignment = Alignment.CenterVertically) {
                        Text(
                            ui.album.ifBlank { if (ui.streamed) "☁ Depuis le serveur" else "Lecture" },
                            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.inkMuted),
                            maxLines = 1, overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.weight(1f).padding(start = g),
                        )
                        TextAction(
                            if (listOpen) "Pochette" else "File (${ui.queue.size})",
                            { if (listOpen) listOpen = false else { section = "Queue"; listOpen = true } },
                            color = s.inkMuted, size = s.base.chipText,
                        )
                    }
                    val sub = listOf(ui.artist, ui.album).filter { it.isNotBlank() }.joinToString(" · ")
                    if (!listOpen) {
                        Box(
                            Modifier.padding(top = g * 2).size(art).align(Alignment.CenterHorizontally)
                                .shadow(g * 3, s.cardShape, clip = false).clip(s.cardShape)
                                .background(Brush.linearGradient(MusicArtGradient)),
                            contentAlignment = Alignment.Center,
                        ) {
                            Text(
                                ui.title.trim().take(1).uppercase(),
                                style = s.displayText(s.base.titleSize * 2.4f, color = s.onPhoto.copy(alpha = 0.55f)),
                            )
                        }
                    }
                    Column(Modifier.padding(start = s.pageInsetStart, end = s.pageInsetStart, top = if (listOpen) g else g * 3)) {
                        if (listOpen) {
                            // Folded: a small cover (tap: the big one back), the title on one line.
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Box(
                                    Modifier.size(g * 7).clip(s.cardShape).background(Brush.linearGradient(MusicArtGradient))
                                        .clickable { listOpen = false },
                                    contentAlignment = Alignment.Center,
                                ) {
                                    Text(ui.title.trim().take(1).uppercase(), style = s.displayText(s.base.headingSize, color = s.onPhoto.copy(alpha = 0.7f)))
                                }
                                Column(Modifier.weight(1f).padding(start = g * 2)) {
                                    Text(
                                        ui.title.ifBlank { "Aucune piste" },
                                        style = TextStyle(fontFamily = s.base.body, fontSize = s.base.bodySize, fontWeight = FontWeight.SemiBold, color = s.ink),
                                        maxLines = 1, overflow = TextOverflow.Ellipsis,
                                    )
                                    if (sub.isNotEmpty()) Text(sub, style = s.bodyText(s.inkSoft), maxLines = 1, overflow = TextOverflow.Ellipsis)
                                }
                            }
                        } else {
                            Text(
                                ui.title.ifBlank { "Aucune piste" },
                                style = s.displayText(s.base.titleSize),
                                maxLines = 2, overflow = TextOverflow.Ellipsis,
                            )
                            if (sub.isNotEmpty()) {
                                Text(sub, style = s.bodyText(s.inkSoft), maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(top = g / 2))
                            }
                        }
                        PositionBar(player)
                    }
                    Row(
                        Modifier.fillMaxWidth().padding(horizontal = s.pageInsetStart - g, vertical = g),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        val big = TextStyle(fontFamily = s.base.body, fontSize = s.base.titleSize * 0.85f, color = s.ink)
                        Control("⇄", big.copy(fontSize = s.base.headingSize * 1.1f, color = if (ui.shuffle) s.accentInk else s.inkFaint)) { player.toggleShuffle() }
                        Control("⏮", big) { player.previous() }
                        Box(
                            Modifier.size(g * 9.75f).clip(CircleShape).background(s.accent).clickable { player.togglePlay() },
                            contentAlignment = Alignment.Center,
                        ) {
                            Text(if (ui.isPlaying) "❚❚" else "▶", style = big.copy(color = s.onAccent))
                        }
                        Control("⏭", big) { player.next() }
                        // A suggestion playing: ⤓ keeps it (download into the library), ✓ once queued.
                        if (saveUrl != null) {
                            Control(if (saved) "✓" else "⤓", big.copy(fontSize = s.base.headingSize * 1.1f, color = if (saved) s.inkFaint else s.ink), enabled = !saved) {
                                scope.launch {
                                    withContext(Dispatchers.IO) { Downloader.enqueue(db, saveUrl, "${ui.suggestionTitle} — ${ui.suggestionArtist}", ui.album) }
                                    saved = true
                                    Downloader.runQueue(context, db, ConfigStore(context).musicFolder())
                                }
                            }
                        } else Spacer(Modifier.size(g * 6))
                    }
                    Row(
                        Modifier.fillMaxWidth().padding(start = g * 3, end = g * 2, top = g / 2),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(g),
                    ) {
                        PillChip("À suivre (${ui.queue.size})", selected = section == "Queue", onClick = { section = "Queue"; listOpen = true })
                        PillChip("Similaires", selected = section == "Similar", onClick = { section = "Similar"; listOpen = true })
                        Spacer(Modifier.weight(1f))
                        SleepTimerButton(newLook = true, color = s.inkMuted, size = s.base.chipText)
                        TextAction("■ Arrêter", { player.stop(); onClose() }, color = s.inkMuted, size = s.base.chipText)
                    }
                    Box(
                        Modifier.fillMaxWidth().weight(1f).padding(start = g * 3, end = g * 3, top = g, bottom = g * 2)
                            .clip(s.cardShape).background(s.card), // solid: no see-through panels on the phone
                    ) {
                        if (section == "Queue") QueueListNew(player)
                        else Column(Modifier.fillMaxSize()) {
                            SimilarPanel(db, player, playable) { t -> player.playNow(context, library, t) }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun Control(symbol: String, style: TextStyle, enabled: Boolean = true, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    Box(Modifier.size(s.base.grid * 6.5f).clip(CircleShape).clickable(enabled = enabled, onClick = onClick), contentAlignment = Alignment.Center) {
        Text(symbol, style = style)
    }
}

// The position bar: on its own, so the playhead moving twice a second redraws only this.
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun PositionBar(player: PlayerConnection) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val head = player.playhead
    if (head.durationMs <= 0) return
    var dragging by remember { mutableStateOf<Float?>(null) }
    val pos = dragging ?: head.positionMs.toFloat()
    val colors = SliderDefaults.colors(thumbColor = s.ink, activeTrackColor = s.ink, inactiveTrackColor = s.deepTrack)
    Slider(
        value = pos.coerceIn(0f, head.durationMs.toFloat()),
        onValueChange = { dragging = it },
        onValueChangeFinished = { dragging?.let { player.seekTo(it.toLong()) }; dragging = null },
        valueRange = 0f..head.durationMs.toFloat(),
        colors = colors,
        thumb = { Box(Modifier.size(g * 1.75f).clip(CircleShape).background(s.ink)) },
        track = { state ->
            SliderDefaults.Track(
                sliderState = state, colors = colors, drawStopIndicator = null, thumbTrackGapSize = 0.dp,
                modifier = Modifier.height(4.dp),
            )
        },
        modifier = Modifier.fillMaxWidth().padding(top = g * 1.5f),
    )
    val small = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted)
    Row(Modifier.fillMaxWidth()) {
        Text(formatTime(pos / 1000.0), style = small, modifier = Modifier.weight(1f))
        Text(formatTime(head.durationMs / 1000.0), style = small)
    }
}

/** « À suivre », in the order the songs will play: a tap plays one, ✕ takes it out. */
@Composable
private fun QueueListNew(player: PlayerConnection) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val ui = player.ui
    if (ui.queue.isEmpty()) {
        Text("File d'attente vide.", style = s.bodyText(s.inkMuted), modifier = Modifier.padding(g * 2))
        return
    }
    // The line whose « Ne plus proposer » menu is open (a long press on a suggestion), -1 when none.
    var menuFor by remember { mutableStateOf(-1) }
    LazyColumn(Modifier.fillMaxWidth(), contentPadding = PaddingValues(vertical = g)) {
        itemsIndexed(ui.order) { place, i ->
            val label = ui.queue.getOrNull(i)?.second ?: ""
            val current = i == ui.currentIndex
            Row(
                Modifier.fillMaxWidth()
                    .combinedClickable(onClick = { player.jumpTo(i) }, onLongClick = { if (player.suggestionArtistAt(i) != null) menuFor = i })
                    .padding(start = g * 2, end = g / 2),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                QueueBlockMenu(player, i, open = menuFor == i, onClose = { menuFor = -1 })
                Text(
                    (if (current) "▶  " else "${place + 1}.  ") + label,
                    style = TextStyle(
                        fontFamily = s.base.body, fontSize = s.base.bodySize,
                        fontWeight = if (current) FontWeight.SemiBold else FontWeight.Normal,
                        color = if (current) s.accentInk else s.chipInk,
                    ),
                    maxLines = 1, overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f).padding(vertical = g * 1.25f),
                )
                // ▲ ▼ move a song one place (shuffle off: the queue order is then the play order).
                if (!ui.shuffle) {
                    if (i > 0) TextAction("▲", { player.move(i, i - 1) }, color = s.inkFaint)
                    if (i < ui.queue.size - 1) TextAction("▼", { player.move(i, i + 1) }, color = s.inkFaint)
                }
                if (!current) TextAction("✕", { player.removeAt(i) }, color = s.inkFaint)
            }
        }
    }
}
