package com.akashicrecords.slot

import com.akashicrecords.sync.HubException
import com.akashicrecords.sync.RowTransport
import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import java.security.GeneralSecurityException
import java.security.MessageDigest
import java.security.SecureRandom
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * The keys of a slot's keyed store on the hub, as the PC's AkashicRecords.Sync.CacheKeys (byte-identical):
 * ```
 * storeId = lowercase hex of HKDF(master, "store")[0..16]   (32 characters; the store's name on the hub)
 * proof   = lowercase hex of HKDF(master, "auth")           (64 characters; the hub keeps SHA-256 of it)
 * rowKey  = HKDF(master, "rows")                            AES-256-GCM key of row envelopes and object labels
 * rowId   = HKDF(master, "rowid")                           HMAC-SHA256 key of row and mutation ids
 * ```
 * Sealed text = base64(nonce 12 || AES-256-GCM(rowKey, nonce, plain, aad) || tag 16).
 */
class CacheKeys(master: ByteArray) {
    val storeId: String = ProfileSlotKey.expand(master, "store").let { ProfileSlotKey.hex(it, 16).also { _ -> it.fill(0) } }
    val proof: String = ProfileSlotKey.expand(master, "auth").let { ProfileSlotKey.hex(it, it.size).also { _ -> it.fill(0) } }
    internal val rowKey: ByteArray = ProfileSlotKey.expand(master, "rows")
    internal val rowIdKey: ByteArray = ProfileSlotKey.expand(master, "rowid")

    /** 64 lowercase hex: HMAC-SHA256(rowId, UTF-8(text)). */
    fun keyed(text: String): String {
        val mac = Mac.getInstance("HmacSHA256").apply { init(SecretKeySpec(rowIdKey, "HmacSHA256")) }
        val h = mac.doFinal(text.toByteArray(Charsets.UTF_8))
        return ProfileSlotKey.hex(h, h.size)
    }

    fun rowId(entityType: String, syncId: String) = keyed(entityType + "\n" + syncId)

    fun seal(plain: ByteArray, aad: String): String {
        val nonce = ByteArray(12).also { random.nextBytes(it) }
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(rowKey, "AES"), GCMParameterSpec(128, nonce))
        cipher.updateAAD(aad.toByteArray(Charsets.UTF_8))
        return Base64Text.encode(nonce + cipher.doFinal(plain))
    }

    /** Throws [GeneralSecurityException] when [sealed] was not sealed with these keys and this [aad]. */
    fun open(sealed: String, aad: String): ByteArray {
        val data = try { Base64Text.decode(sealed) } catch (e: IllegalArgumentException) { throw GeneralSecurityException("not sealed") }
        if (data.size < 28) throw GeneralSecurityException("not sealed")
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, SecretKeySpec(rowKey, "AES"), GCMParameterSpec(128, data, 0, 12))
        cipher.updateAAD(aad.toByteArray(Charsets.UTF_8))
        return cipher.doFinal(data, 12, data.size - 12)
    }

    fun sealLabel(name: String, label: String) = seal(label.toByteArray(Charsets.UTF_8), "label\n$name")

    fun openLabel(name: String, sealed: String?): String? =
        if (sealed.isNullOrEmpty()) null else runCatching { String(open(sealed, "label\n$name"), Charsets.UTF_8) }.getOrNull()

    private companion object {
        val random = SecureRandom()
    }
}

/** Standard base64 with padding (java.util.Base64 is API 26+). */
internal object Base64Text {
    private const val ALPHABET = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/"

    fun encode(b: ByteArray): String {
        val sb = StringBuilder((b.size + 2) / 3 * 4)
        var i = 0
        while (i < b.size) {
            val n = minOf(3, b.size - i)
            val v = ((b[i].toInt() and 0xff) shl 16) or ((if (n > 1) b[i + 1].toInt() and 0xff else 0) shl 8) or (if (n > 2) b[i + 2].toInt() and 0xff else 0)
            sb.append(ALPHABET[v ushr 18 and 63]).append(ALPHABET[v ushr 12 and 63])
            sb.append(if (n > 1) ALPHABET[v ushr 6 and 63] else '=').append(if (n > 2) ALPHABET[v and 63] else '=')
            i += 3
        }
        return sb.toString()
    }

    fun decode(s: String): ByteArray {
        require(s.length % 4 == 0) { "bad base64" }
        val pad = s.takeLastWhile { it == '=' }.length
        require(pad <= 2) { "bad base64" }
        val full = ByteArray(s.length / 4 * 3)
        var o = 0
        for (i in s.indices step 4) {
            var v = 0
            for (k in 0 until 4) {
                val ch = s[i + k]
                require(ch != '=' || i + k >= s.length - pad) { "bad base64" }
                val d = if (ch == '=') 0 else ALPHABET.indexOf(ch).also { require(it >= 0) { "bad base64" } }
                v = (v shl 6) or d
            }
            full[o++] = (v ushr 16).toByte(); full[o++] = (v ushr 8).toByte(); full[o++] = v.toByte()
        }
        return full.copyOf(full.size - pad)
    }
}

/** One object of the store: [label] opened (null when absent or not sealed with these keys). */
class CacheObject(val name: String, val size: Long, val hash: String, val label: String?)

/**
 * A slot's keyed store on the hub (the hub's ComputeCache.cs), with this phone's usual token; same wire as the PC's
 * AkashicRecords.Sync.CacheClient. Objects are encrypted by the caller (SlotFile bytes). Rows: each mutation of the
 * engine goes sealed as { m = keyed("m\n" + mutationId), k = rowId(type, syncId), base, blob = seal(envelope, aad = k),
 * del }, the envelope being the JSON {"t": type, "s": syncId, "p": payload or null, "d": device label}; [push] and
 * [pull] answer in the shape of the hub's /sync routes, so the engine is the same. Blocking: call from Dispatchers.IO.
 */
class CacheClient(hubUrl: String, private val token: String, val keys: CacheKeys, private val device: String) : RowTransport {
    private val base = hubUrl.trim().trimEnd('/')

    // ------------------------------------------------------------------ objects

    fun put(name: String, bytes: ByteArray, label: String?) {
        val conn = open("PUT", "/compute/cache/objects/$name?hash=${sha256(bytes)}", 120_000)
        try {
            conn.doOutput = true
            conn.setFixedLengthStreamingMode(bytes.size)
            conn.setRequestProperty("Content-Type", "application/octet-stream")
            if (label != null) conn.setRequestProperty("X-Cache-Label", keys.sealLabel(name, label))
            conn.outputStream.use { it.write(bytes) }
            check(conn)
        } catch (e: IOException) {
            throw HubException("Serveur injoignable (${e.message ?: e.javaClass.simpleName}).")
        } finally {
            conn.disconnect()
        }
    }

    /** Stores the file [file] (already encrypted) under [name], streamed from disk; [hash] = [sha256] of the file. */
    fun putFile(name: String, file: java.io.File, hash: String, label: String?) {
        val length = file.length()
        val conn = open("PUT", "/compute/cache/objects/$name?hash=$hash", 600_000)
        try {
            conn.doOutput = true
            conn.setFixedLengthStreamingMode(length)
            conn.setRequestProperty("Content-Type", "application/octet-stream")
            if (label != null) conn.setRequestProperty("X-Cache-Label", keys.sealLabel(name, label))
            file.inputStream().use { input -> conn.outputStream.use { input.copyTo(it, 64 * 1024) } }
            check(conn)
        } catch (e: IOException) {
            throw HubException("Serveur injoignable (${e.message ?: e.javaClass.simpleName}).")
        } finally {
            conn.disconnect()
        }
    }

    /** [length] bytes of the object [name] from [offset] (HTTP Range); null when the hub does not have it. */
    fun getRange(name: String, offset: Long, length: Int): ByteArray? {
        val conn = open("GET", "/compute/cache/objects/$name", 30_000)
        try {
            conn.setRequestProperty("Range", "bytes=$offset-${offset + length - 1}")
            val status = conn.responseCode
            if (status == 404) return null
            check(conn)
            val out = ByteArray(length)
            conn.inputStream.use { input ->
                if (status == 200) { // the range was not applied: skip to it
                    var skip = offset
                    while (skip > 0) { val s = input.skip(skip); if (s <= 0) throw IOException("short body"); skip -= s }
                }
                var done = 0
                while (done < length) {
                    val n = input.read(out, done, length - done)
                    if (n < 0) throw IOException("short body")
                    done += n
                }
            }
            return out
        } catch (e: IOException) {
            throw HubException("Serveur injoignable (${e.message ?: e.javaClass.simpleName}).")
        } finally {
            conn.disconnect()
        }
    }

    /** The object [name] streamed into [target] and checked against the hash the hub gives; false when it is absent. */
    fun download(name: String, target: java.io.File): Boolean {
        val conn = open("GET", "/compute/cache/objects/$name", 60_000)
        try {
            if (conn.responseCode == 404) return false
            check(conn)
            val sha = MessageDigest.getInstance("SHA-256")
            conn.inputStream.use { input ->
                target.outputStream().use { out ->
                    val buffer = ByteArray(64 * 1024)
                    while (true) {
                        val n = input.read(buffer)
                        if (n < 0) break
                        sha.update(buffer, 0, n)
                        out.write(buffer, 0, n)
                    }
                }
            }
            val tag = conn.getHeaderField("ETag")?.trim('"')
            val actual = sha.digest().let { ProfileSlotKey.hex(it, it.size) }
            if (tag != null && tag != actual) { target.delete(); throw HubException("Fichier reçu différent de son empreinte : ignoré.") }
            return true
        } catch (e: IOException) {
            target.delete()
            throw HubException("Serveur injoignable (${e.message ?: e.javaClass.simpleName}).")
        } finally {
            conn.disconnect()
        }
    }

    /** (size, sha256) of what the hub holds under [name], or null. */
    fun head(name: String): Pair<Long, String>? = transfer("HEAD", "/compute/cache/objects/$name", 20_000) { conn ->
        val tag = conn.getHeaderField("ETag")?.trim('"')
        val size = conn.getHeaderField("Content-Length")?.toLongOrNull()
        if (tag == null || size == null) null else size to tag
    }

    /** The object in memory, checked against the hash the hub gives; null when the hub does not have it. */
    fun get(name: String, timeoutMs: Int = 20_000): ByteArray? = transfer("GET", "/compute/cache/objects/$name", timeoutMs) { conn ->
        val bytes = conn.inputStream.use { it.readBytes() }
        val tag = conn.getHeaderField("ETag")?.trim('"')
        if (tag != null && tag != sha256(bytes)) throw HubException("Fichier reçu différent de son empreinte : ignoré.")
        bytes
    }

    fun delete(name: String) { call("DELETE", "/compute/cache/objects/$name", null) }

    /**
     * Removes the whole store on the hub (objects, rows, its folder): from then on the hub answers 410 to these keys,
     * for good ([isGone]). Throws [HubException] when the hub cannot be reached or refuses.
     */
    fun removeStore() { call("DELETE", "/compute/cache", null) }

    /** Asks the hub, within a few seconds, whether this store was removed. False for anything else (a store not
     *  created yet, a hub that cannot be reached: nothing is concluded then). */
    fun isRemoved(): Boolean = try {
        val conn = open("GET", "/compute/cache/objects?limit=1", 4_000)
        try { conn.responseCode == 410 } finally { conn.disconnect() }
    } catch (e: IOException) {
        false
    } catch (e: HubException) {
        false
    }

    fun list(): List<CacheObject> {
        val all = ArrayList<CacheObject>()
        var after: String? = null
        while (true) {
            val page = call("GET", "/compute/cache/objects?limit=1000" + (after?.let { "&after=$it" } ?: ""), null)
            val objects = page.getJSONArray("objects")
            for (i in 0 until objects.length()) {
                val o = objects.getJSONObject(i)
                val name = o.getString("name")
                all += CacheObject(name, o.getLong("size"), o.getString("hash"), keys.openLabel(name, if (o.isNull("label")) null else o.getString("label")))
            }
            if (!page.optBoolean("has_more") || page.isNull("next")) break
            after = page.getString("next")
        }
        return all
    }

    // ------------------------------------------------------------------ rows

    private class Envelope(val type: String, val syncId: String, val payload: JSONObject?, val device: String)

    private fun sealRow(k: String, type: String, syncId: String, payload: JSONObject?): String {
        val json = JSONObject().put("t", type).put("s", syncId).put("p", payload ?: JSONObject.NULL).put("d", device)
        val plain = json.toString().toByteArray(Charsets.UTF_8)
        try { return keys.seal(plain, k) } finally { plain.fill(0) }
    }

    private fun openRow(k: String, blob: String): Envelope {
        val plain = try { keys.open(blob, k) } catch (e: GeneralSecurityException) { throw HubException("Ligne illisible reçue du serveur : ignorée.") }
        try {
            val o = JSONObject(String(plain, Charsets.UTF_8))
            val type = o.getString("t")
            val syncId = o.getString("s")
            if (keys.rowId(type, syncId) != k) throw HubException("Ligne reçue sous un autre nom : ignorée.")
            return Envelope(type, syncId, o.optJSONObject("p"), o.optString("d", ""))
        } finally {
            plain.fill(0)
        }
    }

    override fun push(mutations: JSONArray): JSONObject {
        val sealed = JSONArray()
        val ks = ArrayList<String>()
        for (i in 0 until mutations.length()) {
            val m = mutations.getJSONObject(i)
            val type = m.getString("entity_type")
            val syncId = m.getString("entity_id")
            val deleted = m.optBoolean("deleted")
            val k = keys.rowId(type, syncId)
            ks += k
            sealed.put(
                JSONObject()
                    .put("m", keys.keyed("m\n" + m.getString("mutation_id")))
                    .put("k", k)
                    .put("base", m.getLong("base_rev"))
                    .put("blob", sealRow(k, type, syncId, if (deleted) null else m.optJSONObject("payload")))
                    .put("del", deleted),
            )
        }
        val body = call("POST", "/compute/cache/rows/push", JSONObject().put("mutations", sealed))
        val results = body.getJSONArray("results")
        if (results.length() != mutations.length()) throw HubException("Réponse incomplète du serveur.")
        val out = JSONArray()
        for (i in 0 until results.length()) {
            val r = results.getJSONObject(i)
            val res = JSONObject()
                .put("mutation_id", mutations.getJSONObject(i).getString("mutation_id"))
                .put("status", r.getString("status"))
                .put("rev", r.getLong("rev"))
            val current = r.optJSONObject("current")
            if (current != null) {
                val e = openRow(ks[i], current.getString("blob"))
                val del = current.optBoolean("del")
                res.put("current", JSONObject().put("rev", current.getLong("rev")).put("deleted", del)
                    .put("payload", if (del) JSONObject.NULL else (e.payload ?: JSONObject.NULL)).put("last_device", e.device))
            }
            out.put(res)
        }
        return JSONObject().put("results", out).put("head_seq", body.optLong("head_seq"))
    }

    override fun pull(since: Long, limit: Int): JSONObject {
        val body = call("GET", "/compute/cache/rows/pull?since=$since&limit=$limit", null)
        val rows = body.getJSONArray("rows")
        val out = JSONArray()
        for (i in 0 until rows.length()) {
            val r = rows.getJSONObject(i)
            val e = openRow(r.getString("k"), r.getString("blob"))
            val del = r.optBoolean("del")
            out.put(
                JSONObject().put("seq", r.getLong("seq")).put("entity_type", e.type).put("entity_id", e.syncId).put("rev", r.getLong("rev"))
                    .put("device_id", e.device).put("deleted", del).put("payload", if (del) JSONObject.NULL else (e.payload ?: JSONObject.NULL)),
            )
        }
        return JSONObject().put("rows", out).put("next_cursor", body.getLong("next_cursor"))
            .put("has_more", body.getBoolean("has_more")).put("head_seq", body.getLong("head_seq"))
    }

    // ------------------------------------------------------------------ plumbing

    private fun open(method: String, path: String, readTimeout: Int): HttpURLConnection = try {
        (URL(base + path).openConnection() as HttpURLConnection).apply {
            requestMethod = method
            connectTimeout = 4_000
            this.readTimeout = readTimeout
            setRequestProperty("Authorization", "Bearer $token")
            setRequestProperty("X-Cache-Id", keys.storeId)
            setRequestProperty("X-Cache-Key", keys.proof)
        }
    } catch (e: IOException) {
        throw HubException("Serveur injoignable (${e.message ?: e.javaClass.simpleName}).")
    } catch (e: IllegalArgumentException) {
        throw HubException("Adresse du serveur invalide.")
    }

    private fun check(conn: HttpURLConnection): Int {
        val status = conn.responseCode
        if (status == 401) throw HubException("Le serveur refuse ce jeton : appareil non relié ou révoqué.", 401)
        if (status == 410) throw HubException("Ce stockage n'existe plus sur le serveur.", 410)
        if (status !in 200..299) throw HubException("Le serveur a répondu $status.", status)
        return status
    }

    private fun <T> transfer(method: String, path: String, readTimeout: Int, read: (HttpURLConnection) -> T?): T? {
        val conn = open(method, path, readTimeout)
        try {
            if (conn.responseCode == 404) return null
            check(conn)
            return read(conn)
        } catch (e: IOException) {
            throw HubException("Serveur injoignable (${e.message ?: e.javaClass.simpleName}).")
        } finally {
            conn.disconnect()
        }
    }

    private fun call(method: String, path: String, body: JSONObject?): JSONObject {
        val conn = open(method, path, 30_000)
        try {
            conn.setRequestProperty("Accept", "application/json")
            if (body != null) {
                conn.doOutput = true
                conn.setRequestProperty("Content-Type", "application/json; charset=utf-8")
                conn.outputStream.use { it.write(body.toString().toByteArray(Charsets.UTF_8)) }
            }
            check(conn)
            val text = conn.inputStream.use { it.readBytes().toString(Charsets.UTF_8) }
            return try { JSONObject(text) } catch (e: org.json.JSONException) { throw HubException("Réponse illisible du serveur.") }
        } catch (e: IOException) {
            throw HubException("Serveur injoignable (${e.message ?: e.javaClass.simpleName}).")
        } finally {
            conn.disconnect()
        }
    }

    companion object {
        /** True when the hub said this store was removed (from another device, or earlier from this one). */
        fun isGone(e: Throwable): Boolean = e is HubException && e.status == 410

        fun sha256(bytes: ByteArray): String {
            val h = MessageDigest.getInstance("SHA-256").digest(bytes)
            return ProfileSlotKey.hex(h, h.size)
        }

        /** [sha256] of a file's content, read by blocks. */
        fun sha256(file: java.io.File): String {
            val sha = MessageDigest.getInstance("SHA-256")
            file.inputStream().use { input ->
                val buffer = ByteArray(64 * 1024)
                while (true) {
                    val n = input.read(buffer)
                    if (n < 0) break
                    sha.update(buffer, 0, n)
                }
            }
            val h = sha.digest()
            return ProfileSlotKey.hex(h, h.size)
        }
    }
}
