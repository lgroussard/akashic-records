package com.akashicrecords.collections

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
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
@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun ArtworkScores(db: AkashicDatabase, artworkId: Int) {
    val scope = rememberCoroutineScope()
    var axes by remember { mutableStateOf<List<EvaluationAxis>>(emptyList()) }
    var scores by remember { mutableStateOf<List<ArtworkEvaluation>>(emptyList()) }
    var adding by remember { mutableStateOf(false) }
    var picked by remember { mutableStateOf<Int?>(null) }
    var newName by remember { mutableStateOf("") }

    suspend fun reload() = withContext(Dispatchers.IO) {
        axes = db.evaluationAxisDao().getAll()
        scores = db.artworkEvaluationDao().forArtwork(artworkId)
    }
    LaunchedEffect(artworkId) { reload() }

    fun set(axisId: Int, score: Int) = scope.launch {
        withContext(Dispatchers.IO) {
            val dao = db.artworkEvaluationDao()
            val existing = dao.forArtwork(artworkId).firstOrNull { it.AxisId == axisId }
            if (existing != null) dao.setScore(existing.Id, score) else dao.add(ArtworkEvaluation(ArtworkId = artworkId, AxisId = axisId, Score = score))
        }
        reload()
    }

    val names = axes.associate { it.Id to it.Name }
    val shown = scores.filter { it.AxisId in names }.sortedBy { names[it.AxisId]!!.lowercase() }

    Text("ÉVALUATIONS", fontSize = 11.sp, color = Palette.TextFaint, fontWeight = FontWeight.Bold, modifier = Modifier.padding(top = 16.dp, bottom = 4.dp))
    shown.forEach { ev ->
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text(names[ev.AxisId]!!, color = Palette.Text, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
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
        val unused = axes.filter { a -> scores.none { it.AxisId == a.Id } }
        if (unused.isNotEmpty()) {
            Text("Axe existant", fontSize = 12.sp, color = Palette.TextMuted)
            FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), modifier = Modifier.padding(vertical = 4.dp)) {
                unused.forEach { a ->
                    val on = picked == a.Id
                    Box(
                        Modifier.height(40.dp).clip(RoundedCornerShape(20.dp))
                            .background(if (on) Palette.Accent else Palette.Surface2)
                            .border(1.dp, if (on) Palette.Accent else Palette.BorderStrong, RoundedCornerShape(20.dp))
                            .clickable { picked = if (on) null else a.Id; if (!on) newName = "" }
                            .padding(horizontal = 14.dp),
                        contentAlignment = Alignment.Center,
                    ) { Text(a.Name, color = if (on) Palette.AppBg else Palette.Text, fontSize = 14.sp) }
                }
            }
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
