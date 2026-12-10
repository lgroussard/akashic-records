package com.akashicrecords.papers

import com.akashicrecords.slot.CacheClient
import com.akashicrecords.slot.CacheKeys
import com.akashicrecords.slot.ProfileSlotKey
import com.akashicrecords.sync.HubException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.IOException
import java.security.SecureRandom
import java.time.Instant

/**
 * « Documents » (Archives › Documents): the phone's copy of the PC's Papers.cs (src/AkashicRecords.Sync/Papers.cs,
 * same bytes): master = PBKDF2-HMAC-SHA256(phrase, "akashic.papers.v1", 600 000), its own keyed store on the hub,
 * the index and each file sealed on disk and on the hub, merged per document (latest Updated wins, tombstones).
 */
object PapersKey {
    /** Slow on purpose: never on the main thread. */
    fun derive(phrase: String): ByteArray =
        ProfileSlotKey.pbkdf2Sha256(phrase.toByteArray(Charsets.UTF_8), "akashic.papers.v1".toByteArray(Charsets.UTF_8), 600_000)
}

data class PaperDoc(
    val id: String, val title: String, val category: String, val note: String, val expires: String?,
    val file: String, val ext: String, val size: Long, val added: String, val updated: String, val deleted: Boolean,
    /** In the documents' own bin since then (ISO UTC), null when in use: still sealed, with its file, for
     * [PapersStore.KEEP_DAYS] days, then a tombstone. Same field as the PC's PaperDoc.Binned. */
    val binned: String? = null,
) {
    val isPdf get() = ext.equals(".pdf", ignoreCase = true)

    fun toJson(): JSONObject = JSONObject().put("id", id).put("title", title).put("category", category).put("note", note)
        .put("expires", expires ?: JSONObject.NULL).put("file", file).put("ext", ext).put("size", size).put("added", added)
        .put("updated", updated).put("deleted", deleted).put("binned", binned ?: JSONObject.NULL)

    companion object {
        fun from(o: JSONObject) = PaperDoc(
            o.getString("id"), o.optString("title"), o.optString("category"), o.optString("note"),
            if (o.isNull("expires")) null else o.optString("expires").ifEmpty { null },
            o.optString("file"), o.optString("ext"), o.optLong("size"), o.optString("added"), o.optString("updated"), o.optBoolean("deleted"),
            if (o.isNull("binned")) null else o.optString("binned").ifEmpty { null },
        )
    }
}

/** What the hub says about a phrase's documents: there, not there, or it could not tell (unreachable, or this phone no
 * longer paired: 401, or the store removed: 410). Only [ABSENT] may lead to a new space. Same as the PC's HubPresence. */
enum class HubPresence { EXISTS, ABSENT, UNREACHABLE, UNLINKED }

/** The lines the PC shows too (PapersHubText in Papers.cs). */
object PapersHubText {
    const val UNREACHABLE = "Serveur injoignable : réessaie dans un moment."
    const val UNLINKED = "Cet appareil n'est plus relié au serveur : relie-le de nouveau dans Réglages → Synchronisation."

    /** The line to show when the hub could not tell, null when it answered (exists or absent). */
    fun problem(p: HubPresence): String? = when (p) {
        HubPresence.UNREACHABLE -> UNREACHABLE
        HubPresence.UNLINKED -> UNLINKED
        else -> null
    }

    private fun unlinked(e: Throwable) = e is HubException && (e.status == 401 || e.status == 410)

    /** A sync that failed on the hub: « plus relié » for 401/410, else « injoignable » (changes go later). */
    fun syncFailed(e: Throwable): String =
        if (unlinked(e)) "Cet appareil n'est plus relié au serveur : les documents restent ici. Relie-le de nouveau dans Réglages → Synchronisation."
        else "Serveur injoignable : les documents seront envoyés plus tard."

    fun of(e: Throwable): HubPresence = if (unlinked(e)) HubPresence.UNLINKED else HubPresence.UNREACHABLE
}

class PapersStore(private val folder: File, private val keys: CacheKeys, private val hub: () -> CacheClient?) {
    companion object {
        val CATEGORIES = listOf("Identité", "Santé", "Logement", "Travail", "Banque et impôts", "Véhicule", "Études", "Autre")
        private val random = SecureRandom()
        private fun newId() = ByteArray(16).also { random.nextBytes(it) }.joinToString("") { "%02x".format(it) }
        private fun now() = Instant.now().toString()

        /** How long a document waits in the documents' bin (the same 30 days as the Corbeille Akashic). */
        const val KEEP_DAYS = 30L

        /** The line under the question before a document goes to the bin (the PC shows the same one). */
        const val BIN_LINE = "Direction la corbeille des documents, en bas de la liste : récupérable 30 jours, toujours chiffré."

        /** Whole days before a binned document goes for good (0 = at the next sync). */
        fun daysLeft(d: PaperDoc, now: Instant = Instant.now()): Long {
            val at = d.binned?.let { runCatching { Instant.parse(it) }.getOrNull() } ?: return 0
            val ms = at.plusSeconds(KEEP_DAYS * 86_400).toEpochMilli() - now.toEpochMilli()
            return if (ms <= 0) 0 else (ms + 86_399_999) / 86_400_000
        }
    }

    private val gate = Mutex()
    private var all: MutableList<PaperDoc> = mutableListOf()

    init {
        folder.mkdirs()
        all = readLocalIndex()?.toMutableList() ?: mutableListOf()
    }

    /** The documents in the bin, the latest first. Shown only inside the unlocked vault: their titles never leave it. */
    val binnedDocs: List<PaperDoc> get() = all.filter { !it.deleted && it.binned != null }.sortedByDescending { it.binned }

    /** The documents in use (neither deleted nor in the bin), by category then title. */
    val docs: List<PaperDoc> get() = all.filter { !it.deleted && it.binned == null }.sortedWith(compareBy<PaperDoc> { it.category }.thenBy(com.akashicrecords.frenchOrder) { it.title })

    private val indexName get() = keys.keyed("index")
    private val indexFile get() = File(folder, indexName)
    private fun fileName(fileId: String) = keys.keyed("file\n$fileId")

    private fun sealIndex(docs: List<PaperDoc>): ByteArray {
        val json = JSONObject().put("v", 1).put("docs", JSONArray().apply { docs.forEach { put(it.toJson()) } })
        return keys.seal(json.toString().toByteArray(Charsets.UTF_8), "papers\nindex").toByteArray(Charsets.UTF_8)
    }

    private fun openIndex(bytes: ByteArray): List<PaperDoc>? = runCatching {
        val plain = keys.open(String(bytes, Charsets.UTF_8), "papers\nindex")
        val arr = JSONObject(String(plain, Charsets.UTF_8)).optJSONArray("docs") ?: JSONArray()
        (0 until arr.length()).map { PaperDoc.from(arr.getJSONObject(it)) }
    }.getOrNull()

    private fun readLocalIndex(): List<PaperDoc>? = if (indexFile.exists()) openIndex(indexFile.readBytes()) else emptyList()

    private fun writeLocalIndex() {
        val temp = File(folder, "$indexName.tmp")
        temp.writeBytes(sealIndex(all))
        if (!temp.renameTo(indexFile)) { indexFile.delete(); temp.renameTo(indexFile) }
    }

    suspend fun add(content: ByteArray, title: String, category: String, ext: String, expires: String?, note: String): PaperDoc =
        withContext(Dispatchers.IO) {
            gate.withLock {
                val fileId = newId()
                val t = now()
                val doc = PaperDoc(newId(), title, category, note, expires, fileId, ext.lowercase(), content.size.toLong(), t, t, false)
                File(folder, fileName(fileId)).writeBytes(keys.seal(content, "papers\nfile\n$fileId").toByteArray(Charsets.UTF_8))
                all.add(doc)
                writeLocalIndex()
                doc
            }
        }

    suspend fun update(changed: PaperDoc) = withContext(Dispatchers.IO) {
        gate.withLock {
            val i = all.indexOfFirst { it.id == changed.id }
            // The bin and the deletion are the current copy's (a sync may have brought them since the edit began): an
            // edit never takes a document out of the bin, nor brings a deleted one back. Same as the PC.
            if (i >= 0 && !all[i].deleted) { all[i] = changed.copy(updated = now(), binned = all[i].binned, deleted = false); writeLocalIndex() }
        }
    }

    /** Puts a document in the documents' bin, on every device at the next sync. It stays sealed, here and on the hub,
     * and [restore] brings it back as it was. Same as the PC's PapersStore.DeleteAsync. */
    suspend fun delete(id: String) = change(id) { if (it.binned == null) it.copy(binned = now(), updated = now()) else null }

    /** Takes a document out of the bin. */
    suspend fun restore(id: String) = change(id) { if (it.binned != null && !it.deleted) it.copy(binned = null, updated = now()) else null }

    /** « Supprimer définitivement »: a tombstone stays in the index; the file goes here now, from the hub at the next sync. */
    suspend fun purge(id: String) = withContext(Dispatchers.IO) {
        gate.withLock {
            val i = all.indexOfFirst { it.id == id }
            if (i < 0 || all[i].binned == null) return@withLock
            tombstone(i)
            writeLocalIndex()
        }
    }

    private suspend fun change(id: String, f: (PaperDoc) -> PaperDoc?) = withContext(Dispatchers.IO) {
        gate.withLock {
            val i = all.indexOfFirst { it.id == id }
            val changed = if (i >= 0) f(all[i]) else null
            if (changed != null) { all[i] = changed; writeLocalIndex() }
        }
    }

    private fun tombstone(i: Int) {
        val doc = all[i]
        all[i] = doc.copy(deleted = true, binned = null, updated = now(), title = "", note = "", size = 0)
        File(folder, fileName(doc.file)).delete()
    }

    /** What waited [KEEP_DAYS] days in the bin becomes a tombstone: after the merge with the hub (a restore made
     * elsewhere has arrived), or at once when not paired. Under the gate. */
    private fun purgeExpired(now: Instant): Boolean {
        var any = false
        for (i in all.indices) if (!all[i].deleted && all[i].binned != null && daysLeft(all[i], now) == 0L) { tombstone(i); any = true }
        return any
    }

    /** A document's content: from this phone, else fetched from the hub (and kept here sealed). */
    suspend fun read(doc: PaperDoc): ByteArray? = withContext(Dispatchers.IO) {
        val name = fileName(doc.file)
        val local = File(folder, name)
        var sealed = if (local.exists()) local.readBytes() else null
        if (sealed == null) {
            sealed = runCatching { hub()?.get(name, 120_000) }.getOrNull()
            sealed?.let { local.writeBytes(it) }
        }
        sealed?.let { runCatching { keys.open(String(it, Charsets.UTF_8), "papers\nfile\n${doc.file}") }.getOrNull() }
    }

    /** Whether the hub already holds documents for this phrase. Not paired at all: ABSENT (the documents stay here). */
    suspend fun existsOnHub(): HubPresence = withContext(Dispatchers.IO) {
        val client = hub() ?: return@withContext HubPresence.ABSENT
        try { if (client.head(indexName) != null) HubPresence.EXISTS else HubPresence.ABSENT }
        catch (e: HubException) { PapersHubText.of(e) }
        catch (e: Exception) { HubPresence.UNREACHABLE }
    }

    /** Merges with the hub both ways. Null when done, else why not. */
    suspend fun sync(): String? = withContext(Dispatchers.IO) {
        val client = hub() ?: return@withContext run {
            // No one to hear a restore from: the bin's 30 days are counted here alone.
            gate.withLock { if (purgeExpired(Instant.now())) writeLocalIndex() }
            "Pas de serveur relié : les documents restent sur ce téléphone."
        }
        gate.withLock {
            try {
                val remoteBytes = client.get(indexName)
                val remote = if (remoteBytes == null) emptyList() else openIndex(remoteBytes)
                    ?: return@withLock "L'index du serveur ne s'ouvre pas avec cette phrase."
                val merged = all.associateBy { it.id }.toMutableMap()
                for (r in remote) {
                    val mine = merged[r.id]
                    if (mine == null || r.updated > mine.updated) merged[r.id] = r
                }
                // Merged first, so a document restored elsewhere is not purged here: then what waited 30 days goes.
                all = merged.values.toMutableList()
                purgeExpired(Instant.now())
                val list = all
                val objects = client.list().map { it.name }.toSet()
                for (d in list) {
                    val name = fileName(d.file)
                    val local = File(folder, name)
                    if (d.deleted) {
                        local.delete()
                        if (name in objects) client.delete(name)
                        continue
                    }
                    if (name !in objects && local.exists()) client.put(name, local.readBytes(), null)
                }
                all = list
                writeLocalIndex()
                val same = remote.size == list.size && remote.all { r -> list.any { it.id == r.id && it.updated == r.updated && it.deleted == r.deleted && it.binned == r.binned } }
                if (remoteBytes == null || !same) client.put(indexName, sealIndex(list), null)
                null
            } catch (e: HubException) {
                PapersHubText.syncFailed(e)
            } catch (e: IOException) {
                PapersHubText.syncFailed(e)
            }
        }
    }
}
