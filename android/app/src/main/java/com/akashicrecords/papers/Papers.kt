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
) {
    val isPdf get() = ext.equals(".pdf", ignoreCase = true)

    fun toJson(): JSONObject = JSONObject().put("id", id).put("title", title).put("category", category).put("note", note)
        .put("expires", expires ?: JSONObject.NULL).put("file", file).put("ext", ext).put("size", size).put("added", added)
        .put("updated", updated).put("deleted", deleted)

    companion object {
        fun from(o: JSONObject) = PaperDoc(
            o.getString("id"), o.optString("title"), o.optString("category"), o.optString("note"),
            if (o.isNull("expires")) null else o.optString("expires").ifEmpty { null },
            o.optString("file"), o.optString("ext"), o.optLong("size"), o.optString("added"), o.optString("updated"), o.optBoolean("deleted"),
        )
    }
}

class PapersStore(private val folder: File, private val keys: CacheKeys, private val hub: () -> CacheClient?) {
    companion object {
        val CATEGORIES = listOf("Identité", "Santé", "Logement", "Travail", "Banque et impôts", "Véhicule", "Études", "Autre")
        private val random = SecureRandom()
        private fun newId() = ByteArray(16).also { random.nextBytes(it) }.joinToString("") { "%02x".format(it) }
        private fun now() = Instant.now().toString()
    }

    private val gate = Mutex()
    private var all: MutableList<PaperDoc> = mutableListOf()

    init {
        folder.mkdirs()
        all = readLocalIndex()?.toMutableList() ?: mutableListOf()
    }

    /** The documents (not deleted), by category then title. */
    val docs: List<PaperDoc> get() = all.filter { !it.deleted }.sortedWith(compareBy<PaperDoc> { it.category }.thenBy(com.akashicrecords.frenchOrder) { it.title })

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
            if (i >= 0) { all[i] = changed.copy(updated = now()); writeLocalIndex() }
        }
    }

    suspend fun delete(id: String) = withContext(Dispatchers.IO) {
        gate.withLock {
            val i = all.indexOfFirst { it.id == id }
            if (i < 0) return@withLock
            val doc = all[i]
            all[i] = doc.copy(deleted = true, updated = now(), title = "", note = "", size = 0)
            writeLocalIndex()
            File(folder, fileName(doc.file)).delete()
        }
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

    suspend fun existsOnHub(): Boolean = withContext(Dispatchers.IO) { runCatching { hub()?.head(indexName) != null }.getOrDefault(false) }

    /** Merges with the hub both ways. Null when done, else why not. */
    suspend fun sync(): String? = withContext(Dispatchers.IO) {
        val client = hub() ?: return@withContext "Pas de serveur relié : les documents restent sur ce téléphone."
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
                val list = merged.values.toMutableList()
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
                val same = remote.size == list.size && remote.all { r -> list.any { it.id == r.id && it.updated == r.updated && it.deleted == r.deleted } }
                if (remoteBytes == null || !same) client.put(indexName, sealIndex(list), null)
                null
            } catch (e: HubException) {
                "Serveur injoignable : les documents seront envoyés plus tard."
            } catch (e: IOException) {
                "Serveur injoignable : les documents seront envoyés plus tard."
            }
        }
    }
}
