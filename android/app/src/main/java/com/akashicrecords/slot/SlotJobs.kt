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
import com.akashicrecords.data.layerFiles
import com.akashicrecords.sync.HubException
import com.akashicrecords.sync.SyncService
import com.akashicrecords.media.ImageEdits
import com.akashicrecords.media.MediaFiles
import androidx.compose.ui.platform.LocalContext
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.security.GeneralSecurityException
import java.security.SecureRandom

/**
 * In a profile slot the phone never sends work to the hub's queue. An AI edit, a restore or an ×4 goes to the PC
 * "blind" ([ComputeBox]): the picture and the request, locked for the PC's announced key with a one-time key, wait in
 * the box every paired device reaches; the PC does it whatever it has open (normal mode included) and never holds the
 * slot's keys. What the phone needs to take the result back — the request and its one-time key — is kept in the
 * slot's own store, sealed like any object of the slot ("wait/" label), so only this slot can open the result; when
 * the result is in the box, [collect] files it in the slot (a new edit of the row, or an ×4 copy next to it) and
 * removes both. Records of the slot's store (wire shared with the PC's AkashicRecords.Sync.SealedJobs):
 * ```
 * id    = 32 lowercase hex (random)
 * name  = keyed("job\n" + id)                       the object's 64-hex name
 * label = "wait/" + id (sent to the box) | "jobs/" + id (older requests, done by the PC opened on the slot)
 * bytes = UTF-8 of seal(UTF-8 JSON, aad = "job\n" + name)
 * JSON  = {"id","kind","table","sync_id","path","prompt","mask_text","erase","engine","mask","hide","keep_colors","added_at","device","error",
 *          "box_name","box_key","styles"}   box_name: the job's name in the box; box_key: base64 of its one-time key;
 *          styles: the names of the slot's styles the prompt calls (absent or empty when none)
 *          kind "generate" (pictures from a sentence, [generate]): table "PhotoAlbum", sync_id the album's ("" for no album), path null,
 *          engine "qwen", plus "width","height","tries"; always a "jobs/" request for the PC opened on the profile
 * ```
 * Older "jobs/" requests are sent to the box the same way at the next pass, once the PC has announced its key.
 * A Qwen edit whose prompt calls a style of the slot (data/Styles.kt), and a picture made from a sentence
 * ("generate"), go to the box too when the PC's offer takes them and every style file called has its box copy
 * ([StyleCopies], made by a PC opened on the profile): the phone rewrites the prompt as that PC would (name →
 * trigger, words added) and puts each copy's name and key in the locked job. Otherwise they stay "jobs/" requests
 * ("styles" set to the names called), done by a PC opened on the profile (SlotCompute.PollAsync, the prompt
 * unchanged), and are sent to the box at a later pass once they can be. The pictures of a "generate" done in the box
 * are added to its album here.
 */
object SlotJobs {
    const val LABEL_PREFIX = "jobs/"
    const val WAIT_PREFIX = "wait/"

    /** What the phone is waiting for, as shown in the list. */
    class Pending(val name: String, val kind: String, val prompt: String?, val addedAt: String, val error: String?, val viaProfile: Boolean = false)

    /** What came of a request: [failure] (a message for the user) or sent; [viaProfile] when it waits for the PC
     *  opened on the profile (not taken by the box yet). */
    class Outcome(val failure: String?, val viaProfile: Boolean = false)

    /** The request calls styles, or makes pictures from a sentence: the box takes it only from a PC that says so. */
    private fun needsMore(job: JSONObject): Boolean =
        job.optString("kind") == "generate" || (job.optJSONArray("styles")?.length() ?: 0) > 0

    /**
     * The box copies of the slot's style files (wire shared with the PC's AkashicRecords.Sync.StyleCopies): for each
     * file, a record in the slot's store — name keyed("style\n" + path), label "style/", bytes
     * seal(UTF-8 JSON {"path","box","key","size"}, aad = "style\n" + name) — naming its copy in the box and the
     * copy's own key. The phone only reads them; the PC opened on the profile makes and removes them.
     */
    object StyleCopies {
        const val LABEL_PREFIX = "style/"

        fun nameOf(keys: CacheKeys, path: String) = keys.keyed("style\n$path")

        /** The box copy (name, base64 key) of the style file stored at [path], or null when it has none yet. */
        fun find(client: CacheClient, path: String): Pair<String, String>? =
            client.get(nameOf(client.keys, path))?.let { open(client.keys, path, it) }

        /** The record of [path] (its stored bytes) opened: the copy's name and base64 key, or null. */
        fun open(keys: CacheKeys, path: String, bytes: ByteArray): Pair<String, String>? {
            val name = nameOf(keys, path)
            val plain = try { keys.open(String(bytes, Charsets.UTF_8), "style\n$name") } catch (e: GeneralSecurityException) { return null }
            return try {
                val o = JSONObject(String(plain, Charsets.UTF_8))
                val box = o.optString("box")
                val key = o.optString("key")
                if (o.optString("path") != path || box.length != 64 || key.isEmpty()) null else box to key
            } catch (e: org.json.JSONException) {
                null
            } finally {
                plain.fill(0)
            }
        }
    }

    /**
     * The prompt rewritten for the box and the styles to hand to the PC ([{"box","key","strength"}]) for the styles
     * [prompt] calls, or null when a style file has no box copy yet. No style called: the prompt and an empty list.
     */
    internal suspend fun boxStyles(context: Context, client: CacheClient, prompt: String): Pair<String, org.json.JSONArray>? {
        val all = runCatching { AkashicDatabase.get(context.applicationContext).styleDao().getAll() }.getOrDefault(emptyList())
        val called = com.akashicrecords.data.matchingStyles(prompt, all)
        val given = org.json.JSONArray()
        for (style in called) for ((path, strength) in style.layerFiles()) {
            val (box, key) = StyleCopies.find(client, path) ?: return null
            given.put(JSONObject().put("box", box).put("key", key).put("strength", strength))
        }
        return (if (called.isEmpty()) prompt else com.akashicrecords.data.rewriteWithStyles(prompt, called)) to given
    }

    private val random = SecureRandom()

    /** Records filed in this process whose removal from the store did not go through yet: record name → result name
     *  in the box. */
    private val filed = java.util.concurrent.ConcurrentHashMap<String, String>()

    /** How long a "jobs/" request is left to a PC opened on the profile before this phone sends it to the box. */
    const val LEAVE_TO_PROFILE_MINUTES = 10L

    /** True when the "jobs/" request written at [addedAt] (local "yyyy-MM-ddTHH:mm:ss", as this phone writes it) has
     *  waited long enough for the box; an unreadable date counts as old. */
    fun readyForBox(addedAt: String, now: Long): Boolean {
        val at = runCatching {
            java.text.SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss", java.util.Locale.ROOT).parse(addedAt.take(19))?.time
        }.getOrNull() ?: return true
        return now - at >= LEAVE_TO_PROFILE_MINUTES * 60_000L
    }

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

    private val upscaled = Regex("-x4(-\\d+)?\\.jpg$", RegexOption.IGNORE_CASE)

    private fun rootName(path: String): String {
        val name = path.substring(maxOf(path.lastIndexOf('/'), path.lastIndexOf('\\')) + 1)
        return name.substringBefore(".edit-")
    }

    /**
     * Sends a request for the picture of [table] row [localId] to the PC: "edit" ([prompt], [mask] — white where the
     * change goes —, [maskText], [erase], [engine], [hide] — white where the picture is hidden from the AI), "restore" or
     * "upscale". [styles]: the names of the slot's styles a Qwen [prompt] calls; with one, the request goes to the box
     * only when the PC takes styles and their copies are there, else it waits in the slot's store for a PC opened on
     * the profile.
     */
    suspend fun request(
        context: Context, kind: String, table: String, localId: Long, prompt: String? = null, mask: Bitmap? = null,
        maskText: String? = null, erase: Boolean = false, engine: String = "kontext", hide: Bitmap? = null, keepColors: Boolean = false,
        styles: List<String> = emptyList(),
    ): Outcome = withContext(Dispatchers.IO) {
        fun fail(message: String) = Outcome(message)
        if (table !in setOf("Photo", "JournalPhoto", "RefImage", "CanvasElement")) return@withContext fail("Ce type d'image ne peut pas être traité.")
        val client = SlotSync.client() ?: return@withContext fail(SlotSync.noLinkText(context))
        var syncId = syncIdOf(context, table, localId)
        if (syncId == null) {
            SlotSync.runOnce(context) // just added here: the row goes first
            syncId = syncIdOf(context, table, localId) ?: return@withContext fail("Cette image n'a pas encore pu être envoyée : réessaie dans un moment.")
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
            .put("engine", engine).put("mask", png(mask)).put("hide", png(hide)).put("keep_colors", keepColors)
            .put("added_at", java.text.SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss", java.util.Locale.ROOT).format(java.util.Date()))
            .put("device", "Téléphone ${Build.MODEL}").put("error", JSONObject.NULL)
        if (kind == "edit" && engine == "qwen" && styles.isNotEmpty()) job.put("styles", org.json.JSONArray(styles))
        try {
            val box = ComputeBox.client(context) ?: return@withContext fail("Ce téléphone n'est pas relié au serveur (Réglages → Synchronisation).")
            val offer = ComputeBox.readOffer(box)
            if (offer == null && needsMore(job)) return@withContext waitForProfile(client, job)
            offer ?: return@withContext fail("Le PC ne s'est pas encore annoncé : lance Akashic sur le PC (version à jour), puis réessaie.")
            send(context, client, box, offer, job, localId) ?: waitForProfile(client, job)
        } catch (e: HubException) {
            fail(e.message ?: "Serveur injoignable.")
        }
    }

    /** Leaves [job] in the slot's store for a PC opened on the profile (SlotCompute.PollAsync); [collect] sends it to
     *  the box later when it can. */
    private fun waitForProfile(client: CacheClient, job: JSONObject): Outcome {
        val id = job.getString("id")
        client.put(nameOf(client.keys, id), seal(client.keys, job), LABEL_PREFIX + id)
        return Outcome(null, viaProfile = true)
    }

    /**
     * Asks the PC for pictures made from [prompt] alone (Qwen Image 2.1), [width]×[height], [tries] versions (1..4),
     * added to album [albumId] as new photos, or with no album when it is null (sync_id "" then). [styles]: the names
     * of the slot's styles the prompt calls. Through the box when the PC takes it (the pictures are added here), else a
     * "jobs/" request for the PC opened on the profile (SlotCompute.PollAsync, which adds them).
     */
    suspend fun generate(
        context: Context, albumId: Int?, prompt: String, width: Int, height: Int, tries: Int, styles: List<String> = emptyList(),
    ): Outcome = withContext(Dispatchers.IO) {
        fun fail(message: String) = Outcome(message)
        if (prompt.isBlank()) return@withContext fail("Écris ce que l'image doit montrer.")
        val client = SlotSync.client() ?: return@withContext fail(SlotSync.noLinkText(context))
        val syncId: String = if (albumId == null) "" else syncIdOf(context, "PhotoAlbum", albumId.toLong()) ?: run {
            SlotSync.runOnce(context) // just added here: the album goes first
            syncIdOf(context, "PhotoAlbum", albumId.toLong())
        } ?: return@withContext fail("Cet album n'a pas encore pu être envoyé : réessaie dans un moment.")
        val id = ByteArray(16).also { random.nextBytes(it) }.let { ProfileSlotKey.hex(it, it.size) }
        val job = JSONObject()
            .put("id", id).put("kind", "generate").put("table", "PhotoAlbum").put("sync_id", syncId)
            .put("path", JSONObject.NULL).put("prompt", prompt).put("engine", "qwen")
            .put("width", width).put("height", height).put("tries", tries.coerceIn(1, 4))
            .put("added_at", java.text.SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss", java.util.Locale.ROOT).format(java.util.Date()))
            .put("device", "Téléphone ${Build.MODEL}").put("error", JSONObject.NULL)
            .put("styles", org.json.JSONArray(styles))
        try {
            val box = ComputeBox.client(context) ?: return@withContext fail("Ce téléphone n'est pas relié au serveur (Réglages → Synchronisation).")
            val offer = ComputeBox.readOffer(box) ?: return@withContext waitForProfile(client, job)
            send(context, client, box, offer, job, null) ?: waitForProfile(client, job)
        } catch (e: HubException) {
            fail(e.message ?: "Serveur injoignable.")
        }
    }

    /**
     * Locks the picture (none for "generate") and [job] for the PC and leaves them in the box, the record (with the
     * one-time key) first in the slot's store, so a result never arrives that this phone cannot open. Returns the
     * outcome, or null when the box cannot take it yet (the PC does not take styles or "generate", or a style file
     * has no box copy): nothing was sent then.
     */
    private suspend fun send(context: Context, client: CacheClient, box: CacheClient, offer: ComputeBox.Offer, job: JSONObject, localId: Long?): Outcome? {
        val table = job.getString("table")
        val kind = job.getString("kind")
        if (kind == "generate" && !offer.generate) return null
        if (needsMore(job) && !offer.styles) return null
        val request = JSONObject().put("kind", kind)
        val styled = if (needsMore(job)) boxStyles(context, client, job.optString("prompt")) ?: return null else null
        var path: String? = null
        var picture = ByteArray(0)
        if (kind == "generate") {
            for (k in listOf("width", "height", "tries")) request.put(k, job.opt(k) ?: JSONObject.NULL)
        } else {
            path = localId?.let { pathOf(context, table, it) } ?: return Outcome("Cette image n'existe plus.")
            if (kind == "upscale" && upscaled.containsMatchIn(rootName(path))) return Outcome("Cette image est déjà agrandie : l'agrandir encore n'ajouterait presque rien.")
            val file = MediaFiles.resolve(context, path) ?: return Outcome("Cette image n'existe plus.")
            picture = try { DataFiles.readBytes(file) } catch (e: java.io.IOException) { return Outcome("L'image n'est pas lisible pour l'instant (serveur injoignable ?).") }
            for (k in listOf("mask_text", "erase", "engine", "mask", "hide", "keep_colors")) request.put(k, job.opt(k) ?: JSONObject.NULL)
        }
        request.put("prompt", styled?.first ?: job.opt("prompt") ?: JSONObject.NULL)
        request.put("styles", styled?.second ?: org.json.JSONArray())
        val plain = ComputeBox.pack(request, picture)
        picture.fill(0)
        val boxName = ComputeBox.newJobName()
        val (bytes, key) = try { ComputeBox.sealJob(offer.publicKey, boxName, plain) } finally { plain.fill(0) }
        val id = job.getString("id")
        job.put("path", path ?: JSONObject.NULL).put("box_name", boxName).put("box_key", Base64Text.encode(key)).put("error", JSONObject.NULL)
        key.fill(0)
        client.put(nameOf(client.keys, id), seal(client.keys, job), WAIT_PREFIX + id)
        box.put(boxName, bytes, ComputeBox.JOB_LABEL)
        return Outcome(null)
    }

    /**
     * After a pass of the slot's sync: the results the PC left in the box are filed here (a new edit of the row, or
     * an ×4 copy next to it), then removed with their record; a failure is kept on the record for the list. Older
     * "jobs/" requests go to the box once the PC has announced its key. Never throws.
     */
    suspend fun collect(context: Context) = withContext(Dispatchers.IO) {
        val client = SlotSync.client() ?: return@withContext
        val box = ComputeBox.client(context) ?: return@withContext
        try {
            // Results filed in an earlier pass whose removal failed (hub away): only the removal is tried again, so a
            // result is never filed twice.
            for ((name, resultName) in filed.entries.toList()) {
                client.delete(name)
                box.delete(resultName)
                filed.remove(name)
            }
            val mine = client.list().filter { it.label?.startsWith(WAIT_PREFIX) == true || it.label?.startsWith(LABEL_PREFIX) == true }
            if (mine.isEmpty()) return@withContext
            var offer: ComputeBox.Offer? = null
            for (o in mine) {
                val record = client.get(o.name)?.let { open(client.keys, o.name, it) } ?: continue
                if (!record.isNull("error")) continue
                val id = record.getString("id")
                if (o.label!!.startsWith(LABEL_PREFIX)) {
                    // A PC opened on the profile does these itself (SlotCompute.PollAsync, after each of its passes):
                    // sent to the box only when none has taken it for a while, so it is never done twice.
                    if (!readyForBox(record.optString("added_at"), System.currentTimeMillis())) continue
                    val localId = if (record.optString("kind") == "generate") null
                    else localIdOf(context, record.getString("table"), record.getString("sync_id")) ?: continue
                    offer = offer ?: ComputeBox.readOffer(box) ?: return@withContext
                    // Same id, same name: the record becomes "wait/". One the box cannot take yet (styles without
                    // their copies, an older PC) stays for the PC opened on the profile.
                    val sent = send(context, client, box, offer, record, localId)
                    if (sent?.failure != null) client.put(o.name, seal(client.keys, record.put("error", sent.failure)), o.label!!)
                    continue
                }
                val boxName = record.optString("box_name")
                val resultName = ComputeBox.resultName(boxName)
                val sealed = box.get(resultName) ?: continue
                val key = Base64Text.decode(record.getString("box_key"))
                val plain = ComputeBox.openResult(key, boxName, sealed)
                key.fill(0)
                var error: String? = if (plain == null) "Résultat illisible." else null
                if (plain != null) {
                    val (json, data) = try { ComputeBox.unpack(plain) } catch (e: GeneralSecurityException) { JSONObject().put("error", "Résultat illisible.") to ByteArray(0) }
                    plain.fill(0)
                    error = if (json.isNull("error")) null else json.optString("error")
                    if (error == null) error = runCatching {
                        if (record.optString("kind") == "generate") fileGenerated(context, record, json, data) else file(context, record, data)
                    }.exceptionOrNull()?.let { it.message ?: it.javaClass.simpleName }
                    data.fill(0)
                }
                if (error == null) {
                    filed[o.name] = resultName
                    client.delete(o.name)
                    box.delete(resultName)
                    filed.remove(o.name)
                } else {
                    client.put(o.name, seal(client.keys, record.put("error", error)), WAIT_PREFIX + id)
                    box.delete(resultName)
                }
            }
        } catch (e: HubException) {
            // hub away: the next pass
        } catch (e: Exception) {
            // never let a result break the slot's sync
        }
    }

    /**
     * Files the pictures of a "generate" done in the box: each one a new photo of the record's album, or with no album
     * when its sync_id is "" (as the PC opened on the profile does, title « Générée », the sentence as description).
     * [head] gives their sizes in [data].
     */
    private suspend fun fileGenerated(context: Context, record: JSONObject, head: JSONObject, data: ByteArray) {
        val db = AkashicDatabase.get(context.applicationContext)
        val album = if (record.optString("sync_id").isEmpty()) null else try {
            db.openHelper.readableDatabase
                .query("SELECT local_id FROM sync_map WHERE entity_type = 'PhotoAlbum' AND sync_id = ? AND deleted = 0 LIMIT 1", arrayOf<Any>(record.getString("sync_id")))
                .use { c -> if (c.moveToFirst() && !c.isNull(0)) c.getInt(0) else null }
        } catch (e: android.database.sqlite.SQLiteException) {
            null
        } ?: error("L'album a été supprimé entre-temps.")
        val sizes = head.optJSONArray("sizes") ?: error("Résultat vide.")
        var at = 0
        for (i in 0 until sizes.length()) {
            val n = sizes.getInt(i)
            if (n <= 0 || at + n > data.size) error("Résultat illisible.")
            val path = "media\\archive\\" + java.util.UUID.randomUUID().toString().replace("-", "") + ".jpg"
            MediaFiles.store(context, path) { it.write(data, at, n) }
            db.photoDao().add(
                com.akashicrecords.data.Photo(
                    ImagePath = path, Title = "Générée", Description = record.optString("prompt"), TakenDate = null, Tags = "",
                    IsFavorite = false, AlbumId = album, ImportedAt = com.akashicrecords.journaux.nowIso(),
                ),
            )
            at += n
        }
        if (at == 0) error("Résultat vide.")
        SyncService.notifyDataChanged()
        SlotSync.requestSoon(context)
    }

    /** Files a result (JPEG) for [record]'s row: its new edit, or an ×4 copy next to it. */
    private suspend fun file(context: Context, record: JSONObject, jpeg: ByteArray) {
        val table = record.getString("table")
        val localId = localIdOf(context, table, record.getString("sync_id")) ?: error("L'image a été supprimée entre-temps.")
        val current = pathOf(context, table, localId) ?: error("L'image a été supprimée entre-temps.")
        if (jpeg.isEmpty()) error("Résultat vide.")
        val bounds = android.graphics.BitmapFactory.Options().apply { inJustDecodeBounds = true }
        android.graphics.BitmapFactory.decodeByteArray(jpeg, 0, jpeg.size, bounds)
        if (record.getString("kind") == "upscale") addBeside(context, table, localId, current, jpeg)
        else {
            val newPath = ImageEdits.newEditPath(context, current)
            MediaFiles.store(context, newPath) { it.write(jpeg) }
            ImageEdits.apply(context, table, localId.toInt(), ImageEdits.Saved(newPath, bounds.outWidth, bounds.outHeight))
        }
        SyncService.notifyDataChanged()
        SlotSync.requestSoon(context)
    }

    /**
     * The ×4 copy next to its original, as the PC and the hub do: a file named after the picture's first name with
     * "-x4", and a new row copied from the original (same album, entry, board or canvas).
     */
    private fun addBeside(context: Context, table: String, id: Long, path: String, jpeg: ByteArray) {
        val folder = path.substring(0, maxOf(path.lastIndexOf('/'), path.lastIndexOf('\\')) + 1)
        val root = rootName(path)
        val base = root.substringBeforeLast('.', root)
        var newPath = folder + base + "-x4.jpg"
        var i = 2
        while (MediaFiles.resolve(context, newPath)?.let { DataFiles.exists(it) } == true) newPath = folder + base + "-x4-${i++}.jpg"
        MediaFiles.store(context, newPath) { it.write(jpeg) }

        val db = AkashicDatabase.get(context.applicationContext).openHelper.writableDatabase
        val columns = db.query("PRAGMA table_info(`$table`)").use { c ->
            buildList { while (c.moveToNext()) c.getString(1).takeIf { !it.equals("Id", true) }?.let(::add) }
        }
        val values = android.content.ContentValues()
        db.query("SELECT ${columns.joinToString(", ") { "`$it`" }} FROM `$table` WHERE Id = ?", arrayOf<Any>(id)).use { c ->
            if (!c.moveToFirst()) error("L'original a été supprimé entre-temps.")
            columns.forEachIndexed { i2, col ->
                when (c.getType(i2)) {
                    android.database.Cursor.FIELD_TYPE_NULL -> values.putNull(col)
                    android.database.Cursor.FIELD_TYPE_INTEGER -> values.put(col, c.getLong(i2))
                    android.database.Cursor.FIELD_TYPE_FLOAT -> values.put(col, c.getDouble(i2))
                    android.database.Cursor.FIELD_TYPE_BLOB -> values.put(col, c.getBlob(i2))
                    else -> values.put(col, c.getString(i2))
                }
            }
        }
        values.put("ImagePath", newPath)
        val now = com.akashicrecords.journaux.nowIso()
        when (table) {
            "Photo" -> {
                if ("ImportedAt" in columns) values.put("ImportedAt", now)
                if ("VersionOfId" in columns) values.put("VersionOfId", id) // linked to the photo it came from (« Autres versions »)
            }
            "RefImage" -> {
                if ("CreatedAt" in columns) values.put("CreatedAt", now)
                values.getAsLong("Width")?.let { values.put("Width", it * 4) }
                values.getAsLong("Height")?.let { values.put("Height", it * 4) }
                values.getAsString("Title")?.takeIf { it.isNotEmpty() }?.let { values.put("Title", "$it (×4)") }
            }
            "CanvasElement" -> {
                // Beside the original on the canvas, same size on screen.
                val x = values.getAsDouble("X") ?: 0.0
                val w = values.getAsDouble("Width") ?: 200.0
                values.put("X", x + w + 24)
            }
        }
        db.insert(table, android.database.sqlite.SQLiteDatabase.CONFLICT_NONE, values)
    }

    /** The requests waiting (or kept with an error), newest first. */
    suspend fun list(): List<Pending> = withContext(Dispatchers.IO) {
        val client = SlotSync.client() ?: return@withContext emptyList()
        client.list().filter { it.label?.startsWith(LABEL_PREFIX) == true || it.label?.startsWith(WAIT_PREFIX) == true }.mapNotNull { o ->
            val job = client.get(o.name)?.let { open(client.keys, o.name, it) } ?: return@mapNotNull null
            fun JSONObject.str(k: String) = if (isNull(k)) null else optString(k)
            Pending(o.name, job.optString("kind"), job.str("prompt"), job.optString("added_at"), job.str("error"),
                o.label!!.startsWith(LABEL_PREFIX) && needsMore(job))
        }.sortedByDescending { it.addedAt }
    }

    /** Removes a request: its record, and what it left in the box. */
    suspend fun remove(context: Context, name: String) = withContext(Dispatchers.IO) {
        val client = SlotSync.client() ?: return@withContext
        val record = client.get(name)?.let { open(client.keys, name, it) }
        val boxName = record?.optString("box_name").orEmpty()
        if (boxName.length == 64) ComputeBox.client(context)?.let { box ->
            runCatching { box.delete(boxName) }
            runCatching { box.delete(ComputeBox.resultName(boxName)) }
        }
        client.delete(name)
    }

    private fun syncIdOf(context: Context, table: String, localId: Long): String? = try {
        AkashicDatabase.get(context.applicationContext).openHelper.readableDatabase
            .query("SELECT sync_id FROM sync_map WHERE entity_type = ? AND local_id = ? AND deleted = 0 LIMIT 1", arrayOf<Any>(table, localId))
            .use { c -> if (c.moveToFirst()) c.getString(0) else null }
    } catch (e: android.database.sqlite.SQLiteException) {
        null // never synchronised: no sync_map yet
    }

    private fun localIdOf(context: Context, table: String, syncId: String): Long? = try {
        if (table !in setOf("Photo", "JournalPhoto", "RefImage", "CanvasElement")) null
        else AkashicDatabase.get(context.applicationContext).openHelper.readableDatabase
            .query("SELECT local_id FROM sync_map WHERE entity_type = ? AND sync_id = ? AND deleted = 0 LIMIT 1", arrayOf<Any>(table, syncId))
            .use { c -> if (c.moveToFirst() && !c.isNull(0)) c.getLong(0) else null }
    } catch (e: android.database.sqlite.SQLiteException) {
        null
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
    val context = LocalContext.current
    var jobs by remember { mutableStateOf<List<SlotJobs.Pending>?>(null) }
    var problem by remember { mutableStateOf<String?>(null) }
    suspend fun refresh() {
        try { jobs = SlotJobs.list(); problem = null } catch (e: HubException) { problem = e.message }
    }
    com.akashicrecords.WhileOnScreen {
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
                        !SlotJobs.available() -> SlotSync.noLinkText(context)
                        problem != null -> "Serveur injoignable : $problem"
                        jobs == null -> "Lecture de la liste…"
                        else -> "Ces demandes sont faites par le PC dès qu'Akashic y tourne, même en mode normal : il ne voit que l'image envoyée. Le résultat arrive ici tout seul."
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
                                    when (job.kind) {
                                        "upscale" -> "Agrandir ×4"
                                        "restore" -> "Restauration"
                                        "generate" -> "Génération : « ${job.prompt ?: ""} »"
                                        else -> "« ${job.prompt ?: ""} »"
                                    },
                                    fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis,
                                )
                                Text(job.addedAt.replace('T', ' ').take(16), fontSize = 11.sp, color = Palette.TextFaint)
                                Text(
                                    job.error?.let { "Échec : $it" } ?: if (job.viaProfile) "En attente du PC ouvert sur le profil" else "En attente du PC",
                                    fontSize = 12.sp, color = if (job.error != null) Color(0xFFF87171) else Palette.TextMuted,
                                    maxLines = 2, overflow = TextOverflow.Ellipsis,
                                )
                            }
                            TextButton(onClick = { scope.launch { runCatching { SlotJobs.remove(context, job.name) }; refresh() } }) { Text("Retirer") }
                        }
                    }
                }
            }
        }
    }
}
