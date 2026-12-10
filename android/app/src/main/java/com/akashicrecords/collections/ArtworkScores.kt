package com.akashicrecords.collections

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.wrapContentHeight
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.OutlinedTextField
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
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.ArtworkEvaluation
import com.akashicrecords.data.EvaluationAxis
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private const val MAX_SCORE = 5

/**
 * The work page's « Évaluations », as on the PC: one row per axis (its name, five stars, ✕), no overall score (« éviter
 * de réduire l'œuvre à une note globale »). Tapping a star sets that score; « + Ajouter un axe » picks an axis already
 * used elsewhere or names a new one, then a star adds it. Saved at once; synced like the PC's (one row per work and axis).
 */
@OptIn(ExperimentalLayoutApi::class, androidx.compose.foundation.ExperimentalFoundationApi::class)
@Composable
internal fun ArtworkScores(db: AkashicDatabase, artworkId: Int) {
    val scope = rememberCoroutineScope()
    var axes by remember { mutableStateOf<List<EvaluationAxis>>(emptyList()) }
    var scores by remember { mutableStateOf<List<ArtworkEvaluation>>(emptyList()) }
    var usedHere by remember { mutableStateOf<Set<Int>>(emptySet()) } // axes already used in this work's category
    var adding by remember { mutableStateOf(false) }
    var picked by remember { mutableStateOf<Int?>(null) }
    var newName by remember { mutableStateOf("") }
    var menuFor by remember { mutableStateOf<Int?>(null) }      // the axis whose long-press menu is open
    var renaming by remember { mutableStateOf<EvaluationAxis?>(null) }
    var deleting by remember { mutableStateOf<Pair<EvaluationAxis, Int>?>(null) } // the axis and how many works it scores

    suspend fun reload() = withContext(Dispatchers.IO) {
        axes = db.evaluationAxisDao().getAll()
        scores = db.artworkEvaluationDao().forArtwork(artworkId)
        val category = db.artworkDao().getById(artworkId)?.Category
        usedHere = if (category == null) emptySet() else db.artworkEvaluationDao().axesUsedIn(category).toSet()
    }
    // Again when rows arrive from another device (the fiche stays open).
    LaunchedEffect(artworkId, com.akashicrecords.LocalShownSync.current) { reload() }

    fun set(axisId: Int, score: Int) = scope.launch {
        withContext(Dispatchers.IO) {
            val dao = db.artworkEvaluationDao()
            val existing = dao.forArtwork(artworkId).firstOrNull { it.AxisId == axisId }
            if (existing != null) dao.setScore(existing.Id, score) else dao.add(ArtworkEvaluation(ArtworkId = artworkId, AxisId = axisId, Score = score))
        }
        reload()
    }

    fun askDelete(a: EvaluationAxis) = scope.launch {
        val used = withContext(Dispatchers.IO) { db.artworkEvaluationDao().countForAxis(a.Id) }
        deleting = a to used
    }

    renaming?.let { a ->
        var text by remember(a.Id) { mutableStateOf(a.Name) }
        var taken by remember(a.Id) { mutableStateOf(false) }
        AlertDialog(
            onDismissRequest = { renaming = null },
            title = { Text("Renommer l'axe") },
            text = {
                Column {
                    OutlinedTextField(text, { text = it; taken = false }, singleLine = true, modifier = Modifier.fillMaxWidth())
                    if (taken) Text("Un axe de ce nom existe déjà.", color = Palette.TextMuted, fontSize = 13.sp, modifier = Modifier.padding(top = 4.dp))
                }
            },
            confirmButton = {
                TextButton(enabled = text.isNotBlank(), onClick = {
                    val name = text.trim()
                    scope.launch {
                        // Names are the axes' match key between devices: one already taken is refused (as on the PC).
                        val clash = withContext(Dispatchers.IO) { db.evaluationAxisDao().getAll().any { it.Id != a.Id && it.Name.trim().equals(name, ignoreCase = true) } }
                        if (clash) { taken = true; return@launch }
                        if (name != a.Name) withContext(Dispatchers.IO) { db.evaluationAxisDao().rename(a.Id, name) }
                        renaming = null
                        reload()
                    }
                }) { Text("Renommer") }
            },
            dismissButton = { TextButton(onClick = { renaming = null }) { Text("Annuler") } },
        )
    }
    deleting?.let { (a, used) ->
        AlertDialog(
            onDismissRequest = { deleting = null },
            title = { Text("Supprimer l'axe « ${a.Name} » ?") },
            text = {
                Text(
                    if (used == 0) "Aucune œuvre n'est notée sur cet axe."
                    else "Ses notes sur $used œuvre${if (used > 1) "s" else ""} seront supprimées aussi, définitivement.",
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    deleting = null
                    scope.launch {
                        withContext(Dispatchers.IO) {
                            db.artworkEvaluationDao().deleteForAxis(a.Id)
                            db.evaluationAxisDao().deleteById(a.Id)
                        }
                        if (picked == a.Id) picked = null
                        reload()
                    }
                }) { Text("Supprimer") }
            },
            dismissButton = { TextButton(onClick = { deleting = null }) { Text("Annuler") } },
        )
    }

    val names = axes.associate { it.Id to it.Name }
    val shown = scores.filter { it.AxisId in names }.sortedBy { names[it.AxisId]!!.lowercase() }

    Text("ÉVALUATIONS", fontSize = 11.sp, color = Palette.TextFaint, fontWeight = FontWeight.Bold, modifier = Modifier.padding(top = 16.dp, bottom = 4.dp))
    shown.forEach { ev ->
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            // A long press on its name: rename or delete the axis (everywhere it is used).
            Box(Modifier.weight(1f)) {
                Text(
                    names[ev.AxisId]!!, color = Palette.Text, maxLines = 1, overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp).wrapContentHeight(Alignment.CenterVertically)
                        .combinedClickable(onClick = {}, onLongClick = { menuFor = ev.AxisId }, onLongClickLabel = "Renommer ou supprimer l'axe"),
                )
                AxisMenu(menuFor == ev.AxisId, onDismiss = { menuFor = null },
                    onRename = { renaming = axes.firstOrNull { it.Id == ev.AxisId } },
                    onDelete = { axes.firstOrNull { it.Id == ev.AxisId }?.let { a -> askDelete(a) } })
            }
            Stars(ev.Score) { set(ev.AxisId, it) }
            Box(
                Modifier.size(44.dp, 48.dp).clickable {
                    scope.launch { withContext(Dispatchers.IO) { db.artworkEvaluationDao().deleteById(ev.Id) }; reload() }
                },
                contentAlignment = Alignment.Center,
            ) { Text("✕", color = Palette.TextFaint) }
        }
    }
    if (shown.isEmpty() && !adding) Text("Aucun axe noté.", color = Palette.TextMuted, fontSize = 14.sp)

    if (!adding) {
        TextButton(onClick = { adding = true; picked = null; newName = "" }) { Text("+ Ajouter un axe") }
        return
    }
    Column(Modifier.fillMaxWidth().padding(top = 6.dp).clip(RoundedCornerShape(8.dp)).background(Palette.Surface1).padding(10.dp)) {
        // The axes this work has no score on: those used in its category first (AxisOrder, as the PC).
        val unused = AxisOrder.usedFirst(axes.filter { a -> scores.none { it.AxisId == a.Id } }, { it.Name }, { it.Id in usedHere })
        if (unused.isNotEmpty()) {
            Text("Axe existant", fontSize = 12.sp, color = Palette.TextMuted)
            FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), modifier = Modifier.padding(vertical = 4.dp)) {
                unused.forEach { a ->
                    val on = picked == a.Id
                    // A tap picks it; a long press renames or deletes it.
                    Box {
                        Box(
                            Modifier.height(48.dp).clip(RoundedCornerShape(24.dp))
                                .background(if (on) Palette.Accent else Palette.Surface2)
                                .border(1.dp, if (on) Palette.Accent else Palette.BorderStrong, RoundedCornerShape(24.dp))
                                .combinedClickable(
                                    onClick = { picked = if (on) null else a.Id; if (!on) newName = "" },
                                    onLongClick = { menuFor = a.Id }, onLongClickLabel = "Renommer ou supprimer l'axe",
                                )
                                .padding(horizontal = 14.dp),
                            contentAlignment = Alignment.Center,
                        ) { Text(a.Name, color = if (on) Palette.AppBg else Palette.Text, fontSize = 14.sp) }
                        AxisMenu(menuFor == a.Id, onDismiss = { menuFor = null }, onRename = { renaming = a }, onDelete = { askDelete(a) })
                    }
                }
            }
            Text("Appui long sur un axe : le renommer ou le supprimer.", fontSize = 12.sp, color = Palette.TextMuted)
        }
        OutlinedTextField(
            newName, { newName = it; if (it.isNotBlank()) picked = null },
            label = { Text(if (unused.isNotEmpty()) "Ou nouvel axe" else "Nouvel axe (ex. Visuel, Humour)") },
            singleLine = true, modifier = Modifier.fillMaxWidth(),
        )
        val ready = picked != null || newName.isNotBlank()
        Row(Modifier.fillMaxWidth().padding(top = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(if (ready) "Noter :" else "Choisis ou écris un axe", color = Palette.TextMuted, fontSize = 13.sp, modifier = Modifier.weight(1f))
            if (ready) Stars(0) { score ->
                val name = newName.trim()
                val axisId = picked
                adding = false
                scope.launch {
                    val id = axisId ?: withContext(Dispatchers.IO) {
                        // An axis of that name already there is reused (axis names match across devices).
                        db.evaluationAxisDao().getAll().firstOrNull { it.Name.trim().equals(name, ignoreCase = true) }?.Id
                            ?: db.evaluationAxisDao().add(EvaluationAxis(Name = name)).toInt()
                    }
                    set(id, score)
                }
            }
        }
        TextButton(onClick = { adding = false }) { Text("Annuler", color = Palette.TextMuted) }
    }
}

/** Five stars, [score] filled; 34 dp wide × 48 dp tall to touch. */
@Composable
private fun Stars(score: Int, onPick: (Int) -> Unit) {
    Row {
        for (i in 1..MAX_SCORE) {
            Box(Modifier.width(34.dp).height(48.dp).clickable { onPick(i) }, contentAlignment = Alignment.Center) {
                Text(if (i <= score) "★" else "☆", fontSize = 22.sp, color = if (i <= score) Palette.Accent else Palette.TextFaint)
            }
        }
    }
}

/** The long-press menu of an axis: « Renommer… », « Supprimer… ». */
@Composable
private fun AxisMenu(expanded: Boolean, onDismiss: () -> Unit, onRename: () -> Unit, onDelete: () -> Unit) {
    DropdownMenu(expanded = expanded, onDismissRequest = onDismiss) {
        DropdownMenuItem(text = { Text("Renommer l'axe…") }, onClick = { onDismiss(); onRename() })
        DropdownMenuItem(text = { Text("Supprimer l'axe…") }, onClick = { onDismiss(); onDelete() })
    }
}
