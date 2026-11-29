package com.akashicrecords.slot

import android.content.Context
import android.graphics.Bitmap
import android.os.Build
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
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
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.sync.HubException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.security.GeneralSecurityException
import java.security.SecureRandom

/**
 * In a profile slot the phone never sends work to the hub's queue: an AI edit, a restore or an ×4 is left sealed in
 * the slot's own store, for the PC to do when Akashic is opened there on the same slot (the PC's SlotCompute). The
 * result comes back as any change of the slot: a file and a row, through [SlotSync]. Same wire as the PC's
 * AkashicRecords.Sync.SealedJobs:
 * ```
 * id    = 32 lowercase hex (random)
 * name  = keyed("job\n" + id)                       the object's 64-hex name
 * label = "jobs/" + id                              sealed like any label
 * bytes = UTF-8 of seal(UTF-8 JSON, aad = "job\n" + name)
 * JSON  = {"id","kind","table","sync_id","path","prompt","mask_text","erase","engine","mask","hide","added_at","device","error"}
 *         kind = "edit" | "restore" | "upscale"; mask / hide = base64 PNG (white = on) or null
 * ```
 * The PC deletes a request once done, or writes it back with "error" set.
 */
object SlotJobs {
    const val LABEL_PREFIX = "jobs/"

    /** What the phone is waiting for, as shown in the list. */
    class Pending(val name: String, val kind: String, val prompt: String?, val addedAt: String, val error: String?)

    private val random = SecureRandom()

    /** Requests can be left: in a slot, with the phone paired. */
    fun available(): Boolean = ProfileSlot.active && SlotSync.client() != null

    fun nameOf(keys: CacheKeys, id: String) = keys.keyed("job\n$id")

    fun seal(keys: CacheKeys, job: JSONObject): ByteArray {
        val plain = job.toString().toByteArray(Charsets.UTF_8)
        try {
            return keys.seal(plain, "job\n" + nameOf(keys, job.getString("id"))).toByteArray(Charsets.UTF_8)
        } finally {
            plain.fill(0)
        }
    }

    /** The request stored under [name], or null when it was not sealed with these keys under this name. */
    fun open(keys: CacheKeys, name: String, bytes: ByteArray): JSONObject? {
        val plain = try { keys.open(String(bytes, Charsets.UTF_8), "job\n$name") } catch (e: GeneralSecurityException) { return null }
        return try {
            JSONObject(String(plain, Charsets.UTF_8)).takeIf { nameOf(keys, it.optString("id")) == name }
        } catch (e: org.json.JSONException) {
            null
        } finally {
            plain.fill(0)
        }
    }

    /**
     * Leaves a request for the picture of [table] row [localId]: "edit" ([prompt], [mask] — white where the change goes —,
     * [maskText], [erase], [engine], [hide] — white where the picture is hidden from the AI), "restore" or "upscale".
     * Returns null when it is waiting for the PC, else a message for the user.
     */
    suspend fun request(
        context: Context, kind: String, table: String, localId: Long, prompt: String? = null, mask: Bitmap? = null,
        maskText: String? = null, erase: Boolean = false, engine: String = "kontext", hide: Bitmap? = null,
    ): String? = withContext(Dispatchers.IO) {
        if (table !in setOf("Photo", "JournalPhoto", "RefImage", "CanvasElement")) return@withContext "Ce type d'image ne peut pas être traité."
        val client = SlotSync.client() ?: return@withContext "Ce téléphone n'est pas appairé au serveur (Réglages → Synchronisation)."
        var syncId = syncIdOf(context, table, localId)
        if (syncId == null) {
            SlotSync.runOnce(context) // just added here: the row goes first
            syncId = syncIdOf(context, table, localId) ?: return@withContext "Cette image n'a pas encore pu être envoyée : réessaie dans un moment."
        }
        fun png(bitmap: Bitmap?): Any = bitmap?.let {
            val out = ByteArrayOutputStream()
            it.compress(Bitmap.CompressFormat.PNG, 100, out)
            Base64Text.encode(out.toByteArray())
        } ?: JSONObject.NULL
        val id = ByteArray(16).also { random.nextBytes(it) }.let { ProfileSlotKey.hex(it, it.size) }
        val job = JSONObject()
            .put("id", id).put("kind", kind).put("table", table).put("sync_id", syncId)
            .put("path", pathOf(context, table, localId) ?: JSONObject.NULL)
            .put("prompt", prompt ?: JSONObject.NULL).put("mask_text", maskText ?: JSONObject.NULL).put("erase", erase)
            .put("engine", engine).put("mask", png(mask)).put("hide", png(hide))
            .put("added_at", java.text.SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss", java.util.Locale.ROOT).format(java.util.Date()))
            .put("device", "Téléphone ${Build.MODEL}").put("error", JSONObject.NULL)
        try {
            val name = nameOf(client.keys, id)
            client.put(name, seal(client.keys, job), LABEL_PREFIX + id)
            null
        } catch (e: HubException) {
            e.message ?: "Hub injoignable."
        }
    }

    /** The requests waiting in the slot's store (or written back with an error), newest first. */
    suspend fun list(): List<Pending> = withContext(Dispatchers.IO) {
        val client = SlotSync.client() ?: return@withContext emptyList()
        client.list().filter { it.label?.startsWith(LABEL_PREFIX) == true }.mapNotNull { o ->
            val job = client.get(o.name)?.let { open(client.keys, o.name, it) } ?: return@mapNotNull null
            fun JSONObject.str(k: String) = if (isNull(k)) null else optString(k)
            Pending(o.name, job.optString("kind"), job.str("prompt"), job.optString("added_at"), job.str("error"))
        }.sortedByDescending { it.addedAt }
    }

    suspend fun remove(name: String) = withContext(Dispatchers.IO) { SlotSync.client()?.delete(name) }

    private fun syncIdOf(context: Context, table: String, localId: Long): String? = try {
        AkashicDatabase.get(context.applicationContext).openHelper.readableDatabase
            .query("SELECT sync_id FROM sync_map WHERE entity_type = ? AND local_id = ? AND deleted = 0 LIMIT 1", arrayOf<Any>(table, localId))
            .use { c -> if (c.moveToFirst()) c.getString(0) else null }
    } catch (e: android.database.sqlite.SQLiteException) {
        null // never synchronised: no sync_map yet
    }

    private fun pathOf(context: Context, table: String, localId: Long): String? = try {
        AkashicDatabase.get(context.applicationContext).openHelper.readableDatabase
            .query("SELECT ImagePath FROM $table WHERE Id = ?", arrayOf<Any>(localId))
            .use { c -> if (c.moveToFirst() && !c.isNull(0)) c.getString(0) else null }
    } catch (e: android.database.sqlite.SQLiteException) {
        null
    }
}

/** « Agrandir et IA » in a profile slot: the requests waiting for the PC, nothing of the hub's shared list. */
@Composable
fun SlotJobsScreen(onClose: () -> Unit) {
    val scope = rememberCoroutineScope()
    var jobs by remember { mutableStateOf<List<SlotJobs.Pending>?>(null) }
    var problem by remember { mutableStateOf<String?>(null) }
    suspend fun refresh() {
        try { jobs = SlotJobs.list(); problem = null } catch (e: HubException) { problem = e.message }
    }
    LaunchedEffect(Unit) {
        while (true) {
            refresh()
            delay(15_000)
        }
    }
    Dialog(onDismissRequest = onClose, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Column(Modifier.fillMaxSize().background(Palette.AppBg)) {
            Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = onClose) { Text("Fermer") }
                Text("Agrandir et IA", fontWeight = FontWeight.Bold, textAlign = TextAlign.Center, modifier = Modifier.weight(1f))
                Spacer(Modifier.width(72.dp))
            }
            Column(Modifier.fillMaxSize().padding(horizontal = 14.dp)) {
                Text(
                    when {
                        !SlotJobs.available() -> "Ce téléphone n'est pas appairé au serveur."
                        problem != null -> "Serveur injoignable : $problem"
                        jobs == null -> "Lecture de la liste…"
                        else -> "Ces demandes attendent le PC : elles sont faites quand Akashic y est ouvert, puis le résultat arrive ici tout seul."
                    },
                    fontSize = 12.sp, color = Palette.TextMuted, modifier = Modifier.padding(vertical = 8.dp),
                )
                LazyColumn(Modifier.fillMaxWidth().weight(1f)) {
                    if (jobs?.isEmpty() == true) item {
                        Text("Aucune demande en attente.", color = Palette.TextMuted, modifier = Modifier.padding(vertical = 12.dp))
                    }
                    items(jobs ?: emptyList(), key = { it.name }) { job ->
                        Row(
                            Modifier.fillMaxWidth().padding(vertical = 3.dp).clip(RoundedCornerShape(10.dp)).background(Palette.Surface1)
                                .padding(start = 12.dp, top = 8.dp, bottom = 8.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Column(Modifier.weight(1f)) {
                                Text(
                                    when (job.kind) { "upscale" -> "Agrandir ×4"; "restore" -> "Restauration"; else -> "« ${job.prompt ?: ""} »" },
                                    fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis,
                                )
                                Text(job.addedAt.replace('T', ' ').take(16), fontSize = 11.sp, color = Palette.TextFaint)
                                Text(
                                    job.error?.let { "Échec : $it" } ?: "En attente du PC",
                                    fontSize = 12.sp, color = if (job.error != null) Color(0xFFF87171) else Palette.TextMuted,
                                    maxLines = 2, overflow = TextOverflow.Ellipsis,
                                )
                            }
                            TextButton(onClick = { scope.launch { runCatching { SlotJobs.remove(job.name) }; refresh() } }) { Text("Retirer") }
                        }
                    }
                }
            }
        }
    }
}
