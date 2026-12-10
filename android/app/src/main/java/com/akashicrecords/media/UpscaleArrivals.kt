package com.akashicrecords.media

import android.content.Context
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.sync.HubCompute
import com.akashicrecords.sync.SyncService
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/**
 * « La version ×4 est arrivée » : after a viewer's « ×4 » went to the hub, its job is followed here (the hub's list,
 * every 15 s, for 30 min at most); once the hub has filed the result next to the original, a sync brings its row,
 * and [arrived] says so. The screens show it in their bars or their layout (never over a picture) with « Voir ».
 * Kept for the whole process: leaving the viewer does not lose it.
 */
object UpscaleArrivals {
    /** The ×4 copy that arrived: its table, its row here, the original's row. [rowId] null: failed ([text] says why). */
    data class Arrival(val table: String, val rowId: Int?, val originalId: Long, val text: String)

    var arrived by mutableStateOf<Arrival?>(null)
        private set

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    fun dismiss() { arrived = null }

    /** Follows the hub's job [jobId], asked for the row [localId] of [table]. */
    fun watch(context: Context, table: String, localId: Long, jobId: String) {
        if (jobId.isBlank()) return
        val app = context.applicationContext
        scope.launch {
            val until = System.currentTimeMillis() + 30 * 60_000L
            while (System.currentTimeMillis() < until) {
                delay(15_000)
                HubCompute.refresh(app)
                val job = HubCompute.board.value?.jobs?.firstOrNull { it.id == jobId } ?: continue
                if (job.failed) {
                    arrived = Arrival(table, null, localId, "L'agrandissement ×4 a échoué : ${job.error ?: "raison inconnue"}.")
                    return@launch
                }
                val path = job.attachedPath ?: continue
                // Filed on the hub: a sync brings the new row (a second try if it was already running).
                repeat(3) {
                    SyncService.run(app)
                    rowOf(app, table, path)?.let { id ->
                        arrived = Arrival(table, id, localId, "La version ×4 est arrivée.")
                        return@launch
                    }
                    delay(10_000)
                }
                return@launch
            }
        }
    }

    /** The row of [table] whose picture is [path] (`\` and `/` alike), or null. */
    private fun rowOf(context: Context, table: String, path: String): Int? = runCatching {
        if (table !in HubCompute.inPlaceKinds) return null
        val want = path.replace('/', '\\').lowercase()
        val sql = AkashicDatabase.get(context).openHelper.readableDatabase
        // A row in the bin is no arrival (« Voir » could not open it).
        val binned = sql.query("SELECT COUNT(*) FROM pragma_table_info(?) WHERE name = 'DeletedAt'", arrayOf<Any?>(table))
            .use { c -> c.moveToFirst() && c.getLong(0) > 0 }
        sql.query("SELECT Id FROM $table WHERE lower(replace(ImagePath, '/', '\\')) = ?${if (binned) " AND DeletedAt IS NULL" else ""} LIMIT 1", arrayOf<Any?>(want))
            .use { c -> if (c.moveToFirst()) c.getInt(0) else null }
    }.getOrNull()

    private val upscaled = Regex("""-x4(-\d+)?\.jpg$""", RegexOption.IGNORE_CASE)

    /**
     * True when [path] is already the result of a ×4 (`-x4.jpg`, `-x4-2.jpg`, its name before any `.edit-`) or the photo is in the
     * « Agrandies » album ([albumName]): the hub refuses it, so the ×4 button is not offered. Same rule as the hub.
     */
    fun isUpscaled(path: String?, albumName: String? = null): Boolean {
        if (albumName == "Agrandies") return true
        val name = path?.replace('\\', '/')?.substringAfterLast('/') ?: return false
        val i = name.indexOf(".edit-")
        return upscaled.containsMatchIn(if (i >= 0) name.substring(0, i) else name)
    }

    /** Who does the ×4 and roughly how long, from the hub's list: the PC in seconds, else the server in about 2 minutes. */
    fun etaText(): String {
        val m = HubCompute.board.value?.upscalers?.firstOrNull() ?: return "La version ×4 arrivera à côté de l'original ; un avis s'affichera ici."
        val pcs = m.runners.filter { it != "hub" }
        return when {
            pcs.isNotEmpty() -> "Envoyée : ${pcs.joinToString(", ")} s'en charge (quelques secondes). Un avis s'affichera à l'arrivée."
            m.hub -> "Envoyée : le serveur s'en charge (environ 2 minutes par photo). Un avis s'affichera à l'arrivée."
            else -> "Envoyée : elle attendra que ton PC soit allumé avec Akashic ouvert."
        }
    }
}

/**
 * The bar of a screen (in the layout, above its content, never over a picture) saying that the ×4 of a picture of
 * [table] arrived: the line, « Voir » ([onSee] with the new row's id) and « OK ». Nothing when there is no news.
 */
@androidx.compose.runtime.Composable
fun UpscaleArrivedBar(
    table: String,
    bar: androidx.compose.ui.graphics.Color,
    ink: androidx.compose.ui.graphics.Color,
    accent: androidx.compose.ui.graphics.Color,
    onSee: (Int) -> Unit,
) {
    val a = UpscaleArrivals.arrived?.takeIf { it.table == table } ?: return
    androidx.compose.foundation.layout.Row(
        androidx.compose.ui.Modifier.fillMaxWidthBar(bar),
        verticalAlignment = androidx.compose.ui.Alignment.CenterVertically,
    ) {
        androidx.compose.material3.Text(a.text, fontSize = 14.sp, color = ink, modifier = androidx.compose.ui.Modifier.weight(1f), maxLines = 2)
        a.rowId?.let { id ->
            androidx.compose.material3.TextButton(onClick = { UpscaleArrivals.dismiss(); onSee(id) }, modifier = androidx.compose.ui.Modifier.heightIn(min = 48.dp)) {
                androidx.compose.material3.Text("Voir", fontSize = 14.sp, color = accent, fontWeight = androidx.compose.ui.text.font.FontWeight.Bold)
            }
        }
        androidx.compose.material3.TextButton(onClick = { UpscaleArrivals.dismiss() }, modifier = androidx.compose.ui.Modifier.heightIn(min = 48.dp)) {
            androidx.compose.material3.Text("OK", fontSize = 14.sp, color = accent)
        }
    }
}

private fun androidx.compose.ui.Modifier.fillMaxWidthBar(bar: androidx.compose.ui.graphics.Color) =
    fillMaxWidth().background(bar).heightIn(min = 48.dp).padding(start = 16.dp, end = 4.dp)
