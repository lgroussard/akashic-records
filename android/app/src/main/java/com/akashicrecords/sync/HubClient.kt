package com.akashicrecords.sync

import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL

/** A failure worth showing to the user as it is (French, no stack trace). [offline]: the hub could not be reached at all
 * (« Hors ligne », not an error), typed rather than read from the message. */
class HubException(message: String, val status: Int? = null, val offline: Boolean = false) : Exception(message)

/** A device whose settings the hub keeps (« Reprendre les réglages de… »); `savedAt` is UTC ISO. */
data class SavedSettings(val deviceId: String, val name: String, val savedAt: String, val revoked: Boolean)

/** The hub could not be reached: a plain French message for the screen, the technical cause (« Failed to connect to
 * /10.0.2.2:5299 », in English) in logcat only. */
internal fun unreachable(e: Exception): HubException {
    android.util.Log.w("Sync", "hub unreachable", e)
    return HubException(UNREACHABLE, offline = true)
}

const val UNREACHABLE = "Serveur injoignable."

/** The header carrying [appBuild] (HubStore.BuildHeader on the hub). */
const val BUILD_HEADER = "X-Akashic-Build"

/** When this app was installed from its build (UTC, « 2026-12-09T10:31Z »): sent with every call, kept per device by the
 * hub, shown on the server screens (« version plus ancienne »). Set by [SyncService.init]; null = not sent. */
@Volatile var appBuild: String? = null

/** Said instead of [UNREACHABLE] when the phone has no network at all (airplane mode, no Wi-Fi nor data). */
const val OFFLINE = "Hors ligne — la synchro reprendra à la reconnexion."

/**
 * Talks to the sync hub over HTTP (same contract as the desktop's AkashicRecords.Sync.HubClient).
 * Blocking calls: always used from Dispatchers.IO.
 */
/** Where the sync engine sends and fetches rows: the hub's catalogue ([HubClient]) or a slot's keyed store (slot.CacheClient). */
interface RowTransport {
    fun push(mutations: JSONArray): JSONObject
    fun pull(since: Long, limit: Int): JSONObject

    /** One page of the current state of one entity type (deleted ones included), for a device that starts
     * synchronising a type after its cursor went past that type's rows. Null = this transport cannot list it: the
     * engine replays the journal instead. */
    fun snapshot(entityType: String, afterId: String?, limit: Int): JSONObject? = null
}

class HubClient(hubUrl: String, private val token: String? = null) : RowTransport {
    private val base = hubUrl.trim().trimEnd('/')

    fun health(): JSONObject = call("GET", "/health", null)

    /** Exchanges a one-time code (shown on the hub) for this device's token: returns (deviceId, token). */
    fun pair(code: String, deviceId: String, deviceName: String): Pair<String, String> {
        val body = JSONObject()
            .put("code", code.filter(Char::isDigit))
            .put("device_id", deviceId)
            .put("device_name", deviceName)
        val r = try {
            call("POST", "/auth/pair", body)
        } catch (e: HubException) {
            if (e.status == 403) throw HubException("Code de liaison refusé : faux, expiré ou déjà utilisé.", 403)
            throw e
        }
        return r.getString("device_id") to r.getString("token")
    }

    override fun push(mutations: JSONArray): JSONObject = call("POST", "/sync/push", JSONObject().put("mutations", mutations))

    override fun pull(since: Long, limit: Int): JSONObject = call("GET", "/sync/pull?since=$since&limit=$limit", null)

    /** A type the hub does not accept has nothing on it: an empty page. A hub without the route: null. */
    override fun snapshot(entityType: String, afterId: String?, limit: Int): JSONObject? {
        fun enc(s: String) = java.net.URLEncoder.encode(s, "UTF-8")
        var path = "/snapshot?entity_type=${enc(entityType)}&limit=$limit"
        if (afterId != null) path += "&after_type=${enc(entityType)}&after_id=${enc(afterId)}"
        return try {
            call("GET", path, null)
        } catch (e: HubException) {
            when {
                e.status == 404 -> null
                e.status == 400 && afterId == null -> JSONObject().put("entities", org.json.JSONArray()).put("has_more", false)
                else -> throw e
            }
        }
    }

    /** The paired devices' names by device id (empty from a hub without the route). */
    fun deviceNames(): Map<String, String> {
        val r = try { call("GET", "/devices", null) } catch (e: HubException) { if (e.status == 404) return emptyMap() else throw e }
        val list = r.optJSONArray("devices") ?: return emptyMap()
        return buildMap { for (i in 0 until list.length()) list.getJSONObject(i).let { put(it.getString("device_id"), it.optString("name")) } }
    }

    /** « Nom de cet appareil »: renames this device on the hub. False from a hub without the route. */
    fun renameDevice(name: String): Boolean =
        try { call("PUT", "/devices/me", JSONObject().put("name", name)); true } catch (e: HubException) { if (e.status == 404) false else throw e }

    // ---- Each device's own settings, kept by the hub for a reinstall (SettingsBackup; the hub's HubStore.Settings).

    /** Saves this phone's settings. False from a hub without the route. */
    fun saveSettings(kind: String, settings: JSONObject): Boolean =
        try { call("PUT", "/devices/me/settings", JSONObject().put("kind", kind).put("settings", settings)); true }
        catch (e: HubException) { if (e.status == 404 || e.status == 405) false else throw e }

    /** Whose settings of this kind the hub keeps, newest first (no content). Empty from a hub without the route. */
    fun savedSettings(kind: String): List<SavedSettings> {
        val r = try { call("GET", "/devices/settings?kind=" + java.net.URLEncoder.encode(kind, "UTF-8"), null) }
        catch (e: HubException) { if (e.status == 404 || e.status == 405) return emptyList() else throw e }
        val list = r.optJSONArray("settings") ?: return emptyList()
        return (0 until list.length()).map { list.getJSONObject(it) }.map {
            SavedSettings(it.getString("device_id"), it.optString("name"), it.optString("saved_at"), it.optBoolean("revoked"))
        }
    }

    /** One device's saved settings (the object it sent), or null. */
    fun settingsOf(deviceId: String): JSONObject? =
        try { call("GET", "/devices/" + java.net.URLEncoder.encode(deviceId, "UTF-8") + "/settings", null).optJSONObject("settings") }
        catch (e: HubException) { if (e.status == 404) null else throw e }

    // ---- The download board shared by every device; the hub itself downloads (see the hub's Downloads.cs).

    fun downloads(): JSONObject = call("GET", "/downloads", null)

    fun addDownload(query: String, label: String, zoneId: String?): JSONObject =
        call("POST", "/downloads/jobs", JSONObject().put("query", query).put("label", label).put("zone_id", zoneId ?: JSONObject.NULL))

    fun moveDownload(id: String, zoneId: String?): JSONObject =
        call("POST", "/downloads/jobs/$id/zone", JSONObject().put("zone_id", zoneId ?: JSONObject.NULL))

    fun retryDownload(id: String): JSONObject = call("POST", "/downloads/jobs/$id/retry", JSONObject())
    fun removeDownload(id: String): JSONObject = call("DELETE", "/downloads/jobs/$id", null)
    fun clearDoneDownloads(): JSONObject = call("POST", "/downloads/clear-done", JSONObject())

    /** The zone for [folder] (an existing music folder, or a new one): the hub reuses the zone it may already have. */
    fun addZone(name: String?, folder: String?): JSONObject =
        call("POST", "/downloads/zones", JSONObject().put("name", name ?: JSONObject.NULL).put("folder", folder ?: JSONObject.NULL))

    fun renameZone(id: String, name: String): JSONObject = call("POST", "/downloads/zones/$id", JSONObject().put("name", name))
    fun removeZone(id: String): JSONObject = call("DELETE", "/downloads/zones/$id", null)

    // ---- Shared computing (the hub's Compute.cs). The phone only asks and looks: it never takes jobs, the PC or
    // the hub run them.

    /** The hub's state for the "Serveur" screen (the hub's ServerStatus.cs). */
    fun server(): JSONObject = call("GET", "/server", null)

    /** « Retirer » an old pairing (a phone reinstalled or given away): its token stops working. The hub refuses this
     * device itself. */
    fun revokeDevice(deviceId: String): JSONObject = call("POST", "/devices/" + java.net.URLEncoder.encode(deviceId, "UTF-8") + "/revoke", JSONObject())

    /** Only the last copy to the external disk (cheap, for BackupAlert's once-a-day check). A hub from before the route: null. */
    fun serverBackup(): JSONObject? = try {
        call("GET", "/server/backup", null)
    } catch (e: HubException) {
        if (e.status == 404) null else throw e
    }

    /** One folder of the server's disk (measured apart by the mini-PC, see the hub's DiskIndex.cs). */
    fun serverDisk(path: String): JSONObject = call("GET", "/server/disk?path=" + java.net.URLEncoder.encode(path, "UTF-8"), null)

    fun refreshServerDisk(): JSONObject = call("POST", "/server/disk/refresh", JSONObject())

    /** « Effacer maintenant »: the deleted files the daily pass found unused at least an hour ago go now (BlobCleaner.cs). */
    fun cleanupNow(): JSONObject = call("POST", "/server/cleanup/now", JSONObject())

    /** Deleted pictures taken back: each becomes an Archives photo again, album « Récupérées » (the hub's DeletedFiles.cs). */
    fun recoverDeleted(hashes: List<String>): JSONObject =
        call("POST", "/server/deleted/recover", JSONObject().put("hashes", org.json.JSONArray(hashes)))

    fun compute(): JSONObject = call("GET", "/compute", null)

    /** Asks for an image already sent with [uploadStream] to be upscaled with [model]. */
    fun addComputeJob(model: String, inputHash: String, inputName: String): JSONObject =
        call("POST", "/compute/jobs", JSONObject().put("model", model).put("input_hash", inputHash).put("input_name", inputName))

    /** Asks for a picture already in the app to be upscaled (its table and hub id); the hub reads the original itself
     * and puts the result next to it. A refusal (not on the hub yet...) comes back with the hub's own message. */
    fun addComputeJobFrom(entityType: String, entityId: String): JSONObject =
        addComputeJobFrom(JSONObject().put("entity_type", entityType).put("entity_id", entityId))

    /** An AI edit ("edit": a sentence, optionally a mask blob and words naming the zone, erase first or not) or a
     *  restore ("restore") of a picture of the app; once done, the hub makes the result an edit of the same row. */
    fun addComputeEdit(entityType: String, entityId: String, kind: String, prompt: String?, maskHash: String?, maskText: String?, erase: Boolean,
                       tries: Int = 1, engine: String = "kontext", hideHash: String? = null, keepColors: Boolean = false): JSONObject =
        addComputeJobFrom(JSONObject().put("entity_type", entityType).put("entity_id", entityId).put("kind", kind)
            .put("prompt", prompt ?: JSONObject.NULL).put("mask_hash", maskHash ?: JSONObject.NULL)
            .put("mask_text", maskText ?: JSONObject.NULL).put("erase", erase).put("tries", tries).put("engine", engine)
            .put("hide_hash", hideHash ?: JSONObject.NULL).put("keep_colors", keepColors))

    /** Keeps one of the versions of a job asked with several tries. */
    fun chooseCompute(id: String, resultHash: String): JSONObject = call("POST", "/compute/jobs/$id/choose", JSONObject().put("result_hash", resultHash))

    private fun addComputeJobFrom(body: JSONObject): JSONObject = try {
        call("POST", "/compute/jobs/from", body)
    } catch (e: HubException) {
        val said = if (e.status == 422) Regex("\"error\"\\s*:\\s*\"(.*?)\"").find(e.message.orEmpty())?.groupValues?.get(1) else null
        throw if (said != null) HubException(said, 422) else e
    }

    fun retryCompute(id: String): JSONObject = call("POST", "/compute/jobs/$id/retry", JSONObject())
    fun removeCompute(id: String): JSONObject = call("DELETE", "/compute/jobs/$id", null)

    // ---- Files (blobs addressed by the SHA-256 of their content). They can be large and slow to move, so these
    // calls stream and have a much longer time limit.

    private fun open(method: String, path: String): HttpURLConnection =
        (URL(base + path).openConnection() as HttpURLConnection).apply {
            requestMethod = method
            connectTimeout = 4_000
            readTimeout = 120_000
            token?.let { setRequestProperty("Authorization", "Bearer $it") }
            appBuild?.let { setRequestProperty(BUILD_HEADER, it) }
        }

    private inline fun <T> transfer(block: () -> T): T =
        try {
            block()
        } catch (e: IOException) {
            throw unreachable(e)
        }

    /** Does the hub already hold this content? */
    fun hasFile(hash: String): Boolean = transfer {
        val conn = open("HEAD", "/media/$hash")
        try {
            when (val status = conn.responseCode) {
                in 200..299 -> true
                404 -> false
                401 -> throw HubException("Le serveur refuse ce jeton : appareil non relié ou révoqué.", 401)
                else -> throw HubException("Le serveur a répondu $status.", status)
            }
        } finally {
            conn.disconnect()
        }
    }

    fun uploadFile(file: java.io.File, hash: String) = uploadStream(file.length(), hash) { file.inputStream() }

    /** Sends [length] bytes read from [open] (a file, or a content of the shared storage). */
    fun uploadStream(length: Long, hash: String, open: () -> java.io.InputStream) = transfer {
        val conn = open("POST", "/media?hash=$hash")
        try {
            conn.doOutput = true
            conn.setFixedLengthStreamingMode(length) // streamed, never held in memory
            conn.setRequestProperty("Content-Type", "application/octet-stream")
            open().use { input -> conn.outputStream.use { input.copyTo(it) } }
            val status = conn.responseCode
            if (status !in 200..299) throw HubException("Envoi d'un fichier refusé par le serveur ($status).", status)
        } finally {
            conn.disconnect()
        }
    }

    /** Downloads a content to [target] (written beside it first, moved once complete and verified). False when
     * the hub does not have it (yet). */
    fun downloadFile(hash: String, target: java.io.File): Boolean = transfer {
        val conn = open("GET", "/media/$hash")
        try {
            val status = conn.responseCode
            if (status == 404) return@transfer false
            if (status !in 200..299) throw HubException("Téléchargement d'un fichier refusé par le serveur ($status).", status)
            target.parentFile?.mkdirs()
            val temp = java.io.File(target.path + ".part")
            try {
                val sha = java.security.MessageDigest.getInstance("SHA-256")
                // A file this phone cannot write is not the hub's fault: said as such (not "hub unreachable").
                val output = try { temp.outputStream() } catch (e: IOException) { throw IllegalStateException("impossible d'écrire ${target.name} sur ce téléphone (${e.message})") }
                conn.inputStream.use { input ->
                    output.use { out ->
                        val buffer = ByteArray(81920)
                        while (true) {
                            val n = input.read(buffer)
                            if (n < 0) break
                            sha.update(buffer, 0, n)
                            out.write(buffer, 0, n)
                        }
                    }
                }
                val actual = sha.digest().joinToString("") { "%02x".format(it) }
                if (actual != hash) throw HubException("Fichier reçu différent de son empreinte : ignoré.")
                if (!temp.renameTo(target)) throw IllegalStateException("impossible d'écrire ${target.name} sur ce téléphone")
                true
            } finally {
                temp.delete()
            }
        } finally {
            conn.disconnect()
        }
    }

    /** Immediate removal of rows and contents, without the clean-up delay (the hub's ContentRemoval.cs). Each item:
     *  {entity, sync_id} of a row and/or {hash} of a content. */
    fun purge(items: JSONArray): JSONObject = call("POST", "/media/purge", JSONObject().put("items", items))

    /** Which of these contents the hub does not hold (asked by batches of 5000); null when the hub is older and does
     * not know the question. Same as the desktop's HubClient.MissingFilesAsync. */
    fun missingFiles(hashes: Collection<String>): Set<String>? {
        val missing = HashSet<String>()
        for (batch in hashes.chunked(5000)) {
            val answer = try {
                call("POST", "/media/missing", JSONObject().put("hashes", JSONArray(batch)))
            } catch (e: HubException) {
                if (e.status == 404 || e.status == 405) return null
                throw e
            }
            val list = answer.optJSONArray("missing") ?: continue
            for (i in 0 until list.length()) missing += list.getString(i)
        }
        return missing
    }

    /** A content streamed to [read] (its length, -1 when unknown, and the body); null when the hub does not have it.
     *  The caller checks the hash of what it read. */
    fun <T> readStream(hash: String, read: (Long, java.io.InputStream) -> T): T? = transfer {
        val conn = open("GET", "/media/$hash")
        try {
            val status = conn.responseCode
            if (status == 404) return@transfer null
            if (status !in 200..299) throw HubException("Le serveur a répondu $status.", status)
            val length = conn.getHeaderField("Content-Length")?.toLongOrNull() ?: -1L
            conn.inputStream.use { read(length, it) }
        } finally {
            conn.disconnect()
        }
    }

    /** A content (or its preview, [thumb]) read into memory only, checked against its hash when whole; null when
     *  the hub does not have it. */
    fun readBytes(hash: String, thumb: Boolean = false): ByteArray? = transfer {
        val conn = open("GET", if (thumb) "/media/$hash/thumb" else "/media/$hash")
        try {
            val status = conn.responseCode
            if (status == 404 || status == 415) return@transfer null
            if (status !in 200..299) throw HubException("Le serveur a répondu $status.", status)
            val bytes = conn.inputStream.use { it.readBytes() }
            if (!thumb) {
                val actual = java.security.MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }
                if (actual != hash) { bytes.fill(0); throw HubException("Fichier reçu différent de son empreinte : ignoré.") }
            }
            bytes
        } finally {
            conn.disconnect()
        }
    }

    private fun call(method: String, path: String, body: JSONObject?): JSONObject {
        val conn = try {
            (URL(base + path).openConnection() as HttpURLConnection).apply {
                requestMethod = method
                connectTimeout = 4_000 // away from home the hub is simply not there: fail fast
                readTimeout = 20_000
                setRequestProperty("Accept", "application/json")
                token?.let { setRequestProperty("Authorization", "Bearer $it") }
                appBuild?.let { setRequestProperty(BUILD_HEADER, it) }
                if (body != null) {
                    doOutput = true
                    setRequestProperty("Content-Type", "application/json; charset=utf-8")
                    outputStream.use { it.write(body.toString().toByteArray(Charsets.UTF_8)) }
                }
            }
        } catch (e: IOException) {
            throw unreachable(e)
        } catch (e: IllegalArgumentException) {
            throw HubException("Adresse du serveur invalide.")
        }

        try {
            val status = try {
                conn.responseCode
            } catch (e: IOException) {
                throw unreachable(e)
            }
            if (status == 401) throw HubException("Le serveur refuse ce jeton : appareil non relié ou révoqué.", 401)
            val text = (if (status in 200..299) conn.inputStream else conn.errorStream)
                ?.use { it.readBytes().toString(Charsets.UTF_8) }.orEmpty()
            if (status !in 200..299) throw HubException("Le serveur a répondu $status : ${text.take(200)}", status)
            return try {
                JSONObject(text)
            } catch (e: org.json.JSONException) {
                throw HubException("Réponse illisible du serveur.")
            }
        } finally {
            conn.disconnect()
        }
    }
}
