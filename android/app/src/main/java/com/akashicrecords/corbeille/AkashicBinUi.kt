package com.akashicrecords.corbeille

import com.akashicrecords.style.chipRowScroll
import com.akashicrecords.style.keepInView
import com.akashicrecords.style.rememberChipRowState
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicBin
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.style.NotesStyles
import com.akashicrecords.style.isNewLook
import com.akashicrecords.style.rememberSectionStyle
import androidx.compose.foundation.layout.size
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale

/*
 * The phone side of the « Corbeille Akashic » (data/AkashicBin.kt holds the rows):
 *  - ConfirmToBin: the one question asked before an item goes to the bin;
 *  - BinUndo + BinUndoBar: « Supprimé · Annuler », docked above the bottom bar for a few seconds after a delete;
 *  - AkashicBinScreen: the bin itself (Plus › Corbeille Akashic).
 */

/** The colours of these screens: the Notes paper in the Nouveau look, the app's dark surfaces in Classique. */
private data class BinColors(
    val page: Color, val card: Color, val ink: Color, val muted: Color, val accent: Color, val danger: Color,
    val chip: Color, val chipInk: Color, val chipOn: Color, val chipOnInk: Color, val bar: Color,
)

@Composable
private fun binColors(): BinColors {
    if (!isNewLook()) return BinColors(
        page = Palette.AppBg, card = Palette.Surface1, ink = Palette.Text, muted = Palette.TextMuted, accent = Palette.Accent,
        danger = Color(0xFFF87171), chip = Palette.Surface2, chipInk = Palette.Text, chipOn = Palette.Accent, chipOnInk = Palette.AppBg,
        bar = Palette.Surface2,
    )
    val s = rememberSectionStyle(NotesStyles)
    // A red readable on each paper (light: 6.2:1 on #FFFFFF; dark: 6.0:1 on #221E15).
    val dark = s.page.red < 0.5f
    return BinColors(
        page = s.page, card = s.card, ink = s.ink, muted = s.inkMuted, accent = s.accentInk,
        danger = if (dark) Color(0xFFF59A8F) else Color(0xFFB3261E), chip = s.chip, chipInk = s.chipInk,
        chipOn = s.accent, chipOnInk = s.onAccent, bar = s.bar,
    )
}

/**
 * The question before an item goes to the bin: « Supprimer [what] ? » and the bin line. Replaces the « Cette suppression
 * est définitive » dialogs of everything that now goes to the bin ([com.akashicrecords.journaux.ConfirmDelete] stays
 * for what has no bin).
 */
@Composable
fun ConfirmToBin(what: String, onConfirm: () -> Unit, onDismiss: () -> Unit) {
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Supprimer $what ?") },
        text = { Text(AkashicBin.BIN_LINE) },
        confirmButton = { TextButton(onClick = { onDismiss(); onConfirm() }) { Text("Supprimer") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Annuler") } },
    )
}

/** The last item put in the bin, offered back for a few seconds by [BinUndoBar]. */
object BinUndo {
    /** [undo] set: something without a bin (see [offer]), given back by [undo] instead of [AkashicBin.restore]. */
    data class Pending(
        val table: String, val id: Int, val serial: Long,
        val message: String = "Supprimé · dans la corbeille Akashic", val undo: (suspend () -> Unit)? = null,
        /** A second button beside « Annuler » (« Ouvrir »): its label and what it does; the strip leaves. */
        val action: Pair<String, () -> Unit>? = null,
    )

    private var serial = 0L
    var pending by mutableStateOf<Pending?>(null)
        private set

    // One write at a time, in the order asked: two quick deletes in the viewer never finish the wrong way round (the
    // strip then offering back the first photo instead of the last one).
    private val writes = kotlinx.coroutines.sync.Mutex()

    /** Puts the item in the bin and offers « Annuler ». Call from a coroutine (the write runs on IO). */
    suspend fun put(db: AkashicDatabase, table: String, id: Int) = writes.withLock {
        AkashicBin.put(db, table, id)
        pending = Pending(table, id, ++serial)
    }

    /**
     * The last item « Annuler » brought back. A screen that reloads itself in place (the Archives: its viewer stays
     * open) watches it instead of being rebuilt; MainActivity rebuilds the other sections.
     */
    var restored by mutableStateOf<Pending?>(null)
        private set

    internal fun markRestored(p: Pending) { restored = p }

    // Outlives the screen: a viewer that closes on its last item would cancel its own scope before the write started.
    private val lasting = kotlinx.coroutines.CoroutineScope(kotlinx.coroutines.SupervisorJob() + kotlinx.coroutines.Dispatchers.Main)

    /** [put] that finishes even when the calling screen closes right away (the last photo of a viewer); [then] after. */
    fun putSoon(db: AkashicDatabase, table: String, id: Int, then: () -> Unit = {}) {
        lasting.launch { runCatching { put(db, table, id) }; then() }
    }

    /**
     * For what has no bin (lines of the shopping list): already removed by the caller, offered back the same way for a
     * few seconds; « Annuler » runs [undo], which writes the rows again and refreshes its own screen.
     */
    fun offer(message: String, action: Pair<String, () -> Unit>? = null, undo: suspend () -> Unit) {
        pending = Pending("", 0, ++serial, message, undo, action)
    }

    fun dismiss() { pending = null }
}

/**
 * « Supprimé · Annuler », docked in the bottom bar (never over the page). [onRestored] lets the open section read its
 * data again. MainActivity leaves it out in Lecture.
 */
@Composable
fun BinUndoBar(db: AkashicDatabase, onRestored: () -> Unit) {
    // Taken before the bar can leave: « Annuler » hides it at once, and the restore must outlive it.
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    val p = BinUndo.pending ?: return
    val c = binColors()
    LaunchedEffect(p.serial) {
        delay(6_000)
        if (BinUndo.pending?.serial == p.serial) BinUndo.dismiss()
    }
    Row(Modifier.fillMaxWidth().background(c.bar).heightIn(min = 48.dp).padding(start = 16.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(p.message, fontSize = 14.sp, color = c.ink, modifier = Modifier.weight(1f), maxLines = if (p.action != null) 2 else 1, overflow = TextOverflow.Ellipsis)
        p.action?.let { (label, act) ->
            TextButton(onClick = { BinUndo.dismiss(); act() }, modifier = Modifier.heightIn(min = 48.dp)) {
                Text(label, fontSize = 14.sp, fontWeight = FontWeight.Bold, color = c.accent)
            }
        }
        TextButton(onClick = {
            BinUndo.dismiss()
            scope.launch {
                p.undo?.let { it(); return@launch }
                val refused = AkashicBin.restore(db, p.table, p.id)
                if (refused != null) android.widget.Toast.makeText(context, refused, android.widget.Toast.LENGTH_LONG).show()
                else BinUndo.markRestored(p)
                onRestored()
            }
        }, modifier = Modifier.heightIn(min = 48.dp)) { Text("Annuler", fontSize = 14.sp, fontWeight = FontWeight.Bold, color = c.accent) }
    }
}

private val DAY = DateTimeFormatter.ofPattern("EEEE d MMMM", Locale.FRENCH)

/** « Corbeille Akashic »: what was deleted, by day; restore, delete for good, empty. [onChanged] after any change. */
@Composable
fun AkashicBinScreen(db: AkashicDatabase, onClose: () -> Unit, onChanged: () -> Unit) {
    val c = binColors()
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var items by remember { mutableStateOf<List<AkashicBin.Entry>?>(null) }
    var kind by remember { mutableStateOf<String?>(null) }
    var askPurge by remember { mutableStateOf<AkashicBin.Entry?>(null) }
    var askEmpty by remember { mutableStateOf(false) }

    suspend fun load() { items = AkashicBin.list(db) }
    LaunchedEffect(Unit) { load() }

    val all = items.orEmpty()
    val kinds = all.map { it.kind }.distinct()
    if (kind != null && kind !in kinds) kind = null
    val shown = all.filter { kind == null || it.kind == kind }

    Dialog(onDismissRequest = onClose, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Column(Modifier.fillMaxSize().background(c.page)) {
            Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = onClose, modifier = Modifier.heightIn(min = 48.dp)) { Text("‹ Retour", color = c.accent) }
                Text("Corbeille Akashic", fontWeight = FontWeight.Bold, fontSize = 17.sp, color = c.ink, textAlign = TextAlign.Center, modifier = Modifier.weight(1f))
                TextButton(onClick = { askEmpty = true }, enabled = all.isNotEmpty(), modifier = Modifier.heightIn(min = 48.dp)) {
                    Text("Vider", color = if (all.isNotEmpty()) c.danger else c.muted)
                }
            }
            Text(
                "Ce que tu supprimes attend ici 30 jours, puis part pour de bon. Restaurer le remet à sa place, " +
                    "sur tous tes appareils reliés.",
                fontSize = 13.sp, color = c.muted, modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp),
            )
            val chipRow = rememberChipRowState()
            if (kinds.size > 1) Row(
                Modifier.fillMaxWidth().chipRowScroll(chipRow).padding(horizontal = 12.dp, vertical = 6.dp),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                KindChip("Tout (${all.size})", kind == null, c, Modifier.keepInView(chipRow, kind == null)) { kind = null }
                kinds.forEach { k -> KindChip("$k (${all.count { it.kind == k }})", kind == k, c, Modifier.keepInView(chipRow, kind == k)) { kind = k } }
            }
            when {
                items == null -> {}
                all.isEmpty() -> Box(Modifier.fillMaxSize().padding(24.dp), contentAlignment = Alignment.Center) {
                    Text("La corbeille est vide.", fontSize = 15.sp, color = c.muted)
                }
                else -> LazyColumn(Modifier.fillMaxSize()) {
                    shown.groupBy { it.deletedTime?.toLocalDate() }.forEach { (day, group) ->
                        item(key = "d$day") {
                            Text(
                                day?.let { "Supprimé " + dayLabel(it) } ?: "Supprimé",
                                fontSize = 13.sp, fontWeight = FontWeight.Bold, color = c.muted,
                                modifier = Modifier.padding(start = 16.dp, top = 12.dp, bottom = 4.dp),
                            )
                        }
                        items(group, key = { "${it.table}/${it.id}" }) { e ->
                            BinRow(db, e, c,
                                onRestore = {
                                    scope.launch {
                                        val refused = AkashicBin.restore(db, e.table, e.id)
                                        android.widget.Toast.makeText(context, refused ?: "Restauré : ${e.title.ifBlank { e.kind }}", android.widget.Toast.LENGTH_LONG).show()
                                        load(); onChanged()
                                    }
                                },
                                onPurge = { askPurge = e },
                            )
                        }
                    }
                    item { Spacer(Modifier.padding(bottom = 24.dp)) }
                }
            }
        }
        askPurge?.let { e ->
            AlertDialog(
                onDismissRequest = { askPurge = null },
                title = { Text("Supprimer définitivement ?") },
                text = { Text("« ${e.title.ifBlank { e.kind }} » sera effacé pour de bon, sur tous tes appareils, avec ses photos et fichiers. Cette action est définitive.") },
                confirmButton = {
                    TextButton(onClick = {
                        askPurge = null
                        scope.launch { AkashicBin.purge(context, db, e.table, e.id); load(); onChanged() }
                    }) { Text("Supprimer définitivement") }
                },
                dismissButton = { TextButton(onClick = { askPurge = null }) { Text("Annuler") } },
            )
        }
        if (askEmpty) AlertDialog(
            onDismissRequest = { askEmpty = false },
            title = { Text("Vider la corbeille ?") },
            text = { Text("Les ${all.size} élément(s) de la corbeille Akashic seront effacés pour de bon, sur tous tes appareils. Cette action est définitive.") },
            confirmButton = {
                TextButton(onClick = {
                    askEmpty = false
                    scope.launch { AkashicBin.empty(context, db); load(); onChanged() }
                }) { Text("Vider") }
            },
            dismissButton = { TextButton(onClick = { askEmpty = false }) { Text("Annuler") } },
        )
    }
}

private fun dayLabel(d: LocalDate): String = when (d) {
    LocalDate.now() -> "aujourd'hui"
    LocalDate.now().minusDays(1) -> "hier"
    else -> "le " + d.format(DAY)
}

@Composable
private fun KindChip(label: String, on: Boolean, c: BinColors, modifier: Modifier = Modifier, onClick: () -> Unit) {
    Box(
        modifier.heightIn(min = 48.dp).clickable(onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            label, fontSize = 13.sp, color = if (on) c.chipOnInk else c.chipInk,
            modifier = Modifier.clip(RoundedCornerShape(16.dp)).background(if (on) c.chipOn else c.chip).padding(horizontal = 12.dp, vertical = 7.dp),
        )
    }
}

@Composable
private fun BinRow(db: AkashicDatabase, e: AkashicBin.Entry, c: BinColors, onRestore: () -> Unit, onPurge: () -> Unit) {
    // A photo or a reference image: its picture (from the row's ImagePath), not its file path as a title.
    val picture = e.table == "Photo" || e.table == "RefImage"
    var path by remember(e.table, e.id) { mutableStateOf<String?>(null) }
    if (picture) LaunchedEffect(e.table, e.id) {
        path = withContext(Dispatchers.IO) {
            runCatching {
                db.openHelper.readableDatabase.query("SELECT ImagePath FROM `${e.table}` WHERE Id = ?", arrayOf<Any?>(e.id))
                    .use { cur -> if (cur.moveToFirst()) cur.getString(0) else null }
            }.getOrNull()
        }
    }
    val untitled = e.title.isBlank() || (path != null && e.title == path)
    Column(
        Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 4.dp).clip(RoundedCornerShape(10.dp)).background(c.card)
            .padding(start = 12.dp, end = 4.dp, top = 10.dp),
    ) {
      Row(verticalAlignment = Alignment.Top) {
        if (picture) {
            Box(Modifier.padding(end = 12.dp).size(64.dp).clip(RoundedCornerShape(8.dp))) {
                if (path != null && !com.akashicrecords.media.Videos.isVideo(path!!)) com.akashicrecords.media.LocalImage(path, Modifier.fillMaxSize(), maxSide = 200, crop = true)
                else Box(Modifier.fillMaxSize().background(c.chip), contentAlignment = Alignment.Center) { if (path != null) Text("▶", color = c.chipInk) }
            }
        }
        Column(Modifier.weight(1f)) {
        Text(e.kind, fontSize = 12.sp, color = c.muted)
        Text(if (untitled) "(sans titre)" else e.title, fontSize = 15.sp, color = c.ink, fontWeight = FontWeight.Medium, maxLines = 2, overflow = TextOverflow.Ellipsis)
        if (e.detail.isNotBlank()) Text(e.detail, fontSize = 13.sp, color = c.muted, maxLines = 2, overflow = TextOverflow.Ellipsis)
        val left = e.daysLeft()
        Text(
            when (left) { 0L -> "Part pour de bon aujourd'hui"; 1L -> "Encore 1 jour dans la corbeille"; else -> "Encore $left jours dans la corbeille" },
            fontSize = 12.sp, color = c.muted, modifier = Modifier.padding(top = 2.dp),
        )
        }
      }
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End, verticalAlignment = Alignment.CenterVertically) {
            TextButton(onClick = onPurge, modifier = Modifier.heightIn(min = 48.dp)) { Text("Supprimer définitivement", color = c.danger, fontSize = 13.sp) }
            Spacer(Modifier.width(2.dp))
            TextButton(onClick = onRestore, modifier = Modifier.heightIn(min = 48.dp)) { Text("Restaurer", color = c.accent, fontWeight = FontWeight.Bold) }
        }
    }
}
