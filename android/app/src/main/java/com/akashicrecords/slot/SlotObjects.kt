package com.akashicrecords.slot

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Matrix
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.sync.HubException
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.InputStream

/**
 * In a profile slot the files of the catalogue (media, books, tickets) are kept on the hub only, in the slot's keyed
 * store (CacheClient, the hub's ComputeCache): this phone keeps none of them on disk. Same rules as the PC's
 * SlotObjects:
 *  - an object is the file's SlotFile bytes (encrypted with the slot's file key), named on the hub by its keyed name
 *    (the 64 hex of its keyed path), labelled with its sealed relative path;
 *  - a new file is written keyed on disk only until [runPass] has put it on the hub, checked what the hub holds
 *    (size, SHA-256) and deleted it here; a picture also gets a small JPEG preview (relative path + "#thumb");
 *  - a read of a file not on disk fetches it into memory (an LRU of encrypted bytes, an eighth of the heap at most
 *    32 MB, decrypted as read); the hub unreachable, reads fail at once for 20 s and screens show their placeholder;
 *  - the slot database lists what the hub holds (slot_object) and the deletions still to send (slot_object_gone).
 */
object SlotObjects {
    private const val DDL_OBJECTS = "CREATE TABLE IF NOT EXISTS slot_object (name TEXT PRIMARY KEY, path TEXT NOT NULL, size INTEGER NOT NULL, hash TEXT NOT NULL)"
    private const val DDL_GONE = "CREATE TABLE IF NOT EXISTS slot_object_gone (name TEXT PRIMARY KEY)"
    const val THUMB_SUFFIX = "#thumb"
    private const val OFFLINE_PAUSE_MS = 20_000L
    private const val PREVIEW_SIDE = 320
    /** Objects larger than this are read by ranges, and sent streamed from disk. */
    const val RANGED_FROM = 16L * 1024 * 1024

    @Volatile private var client: CacheClient? = null
    @Volatile private var offlineUntil = 0L
    @Volatile private var known: HashMap<String, Pair<String, Long>>? = null
    private lateinit var appContext: Context

    /** Called when a hub-only file was written here (it waits on disk to be sent). */
    @Volatile var pendingAdded: (() -> Unit)? = null

    fun configure(context: Context, c: CacheClient?) {
        appContext = context.applicationContext
        client = c
        offlineUntil = 0
    }

    val offline: Boolean get() = client == null || System.currentTimeMillis() < offlineUntil

    /** The kinds of files kept on the hub only: the catalogue's (media\…, books\…, tickets\…), not the settings. */
    fun isHubOnly(relative: String): Boolean {
        val p = ProfileSlotKey.normalise(relative)
        return p.startsWith("media/") || p.startsWith("books/") || p.startsWith("tickets/") || p.startsWith("references/")
    }

    /** The object name of a slot file (`<slot>/hh/<62 hex>`), else null. */
    fun nameOf(file: File): String? {
        val k = ProfileSlot.key() ?: return null
        val dir = file.parentFile ?: return null
        if (file.name.length != 62 || dir.name.length != 2 || dir.parentFile?.name != k.slotId) return null
        val name = (dir.name + file.name).lowercase()
        return if (name.all { it in '0'..'9' || it in 'a'..'f' }) name else null
    }

    fun thumbName(relative: String): String = checkNotNull(ProfileSlot.key()).keyedName(relative + THUMB_SUFFIX)

    internal fun notePending(relative: String) {
        if (ProfileSlot.active && isHubOnly(relative)) pendingAdded?.invoke()
    }

    // ------------------------------------------------------------------ what the hub holds

    private fun db() = AkashicDatabase.get(appContext).openHelper.writableDatabase.also {
        it.execSQL(DDL_OBJECTS)
        it.execSQL(DDL_GONE)
        it.execSQL(ProfileSlot.INDEX_DDL)
    }

    @Synchronized
    private fun known(): HashMap<String, Pair<String, Long>> {
        known?.let { return it }
        val map = HashMap<String, Pair<String, Long>>()
        db().query("SELECT name, path, size FROM slot_object").use { c -> while (c.moveToNext()) map[c.getString(0)] = c.getString(1) to c.getLong(2) }
        known = map
        return map
    }

    /** On disk (waiting to be sent) or on the hub. */
    fun exists(file: File): Boolean {
        if (file.isFile) return true
        if (!ProfileSlot.active || !::appContext.isInitialized) return false
        val name = nameOf(file) ?: return false
        return synchronized(this) { known().containsKey(name) }
    }

    /** Content size (plaintext) of a hub-only file, or -1. */
    fun plainLength(file: File): Long {
        val name = nameOf(file) ?: return -1
        val size = synchronized(this) { known()[name]?.second } ?: return -1
        val chunks = (size - SlotFile.HEADER_SIZE + SlotFile.DEFAULT_CHUNK_SIZE + SlotFile.TAG_SIZE - 1) / (SlotFile.DEFAULT_CHUNK_SIZE + SlotFile.TAG_SIZE)
        return maxOf(0, size - SlotFile.HEADER_SIZE - chunks * SlotFile.TAG_SIZE)
    }

    // ------------------------------------------------------------------ memory

    private val budget = (Runtime.getRuntime().maxMemory() / 8).coerceAtMost(32L * 1024 * 1024)
    private val lru = object : LinkedHashMap<String, ByteArray>(32, 0.75f, true) {}
    private var lruBytes = 0L

    private fun cached(name: String): ByteArray? = synchronized(lru) { lru[name] }

    private fun remember(name: String, bytes: ByteArray) = synchronized(lru) {
        forget(name)
        if (bytes.size > budget / 2) return@synchronized
        lru[name] = bytes
        lruBytes += bytes.size
        val it = lru.entries.iterator()
        while (lruBytes > budget && it.hasNext()) { val e = it.next(); lruBytes -= e.value.size; it.remove() }
    }

    private fun forget(name: String) = synchronized(lru) { lru.remove(name)?.let { lruBytes -= it.size } }

    /** How many objects, and bytes, the memory cache holds now (« Espace »). */
    val memoryUse: Pair<Int, Long> get() = synchronized(lru) { lru.size to lruBytes }

    /** The link to the hub of this process (null: not paired, or the store is gone). */
    internal val hubClient: CacheClient? get() = client

    fun clearMemory() = synchronized(lru) { lru.clear(); lruBytes = 0 }

    /** Encrypted bytes of an object, from memory or from the hub (blocking: never on the main thread). */
    fun fetch(name: String): ByteArray? {
        cached(name)?.let { return it }
        val c = client ?: return null
        if (System.currentTimeMillis() < offlineUntil) return null
        if (android.os.Looper.myLooper() == android.os.Looper.getMainLooper()) return null // no network on the main thread: placeholder
        return try {
            c.get(name)?.also { remember(name, it) }
        } catch (e: Exception) { // HubException, or a call made on the main thread
            offlineUntil = System.currentTimeMillis() + OFFLINE_PAUSE_MS
            null
        }
    }

    /**
     * The decrypted content of a hub-only file, seekable; null when unavailable. Up to [RANGED_FROM] bytes the object
     * is fetched whole into memory; above (a video), only the ranges read are fetched (RangeSource).
     */
    fun openRemote(file: File): SlotFile.SlotInputStream? {
        val k = ProfileSlot.key() ?: return null
        val name = nameOf(file) ?: return null
        cached(name)?.let { return SlotFile.openRead(it, k.fileKey) }
        val size = synchronized(this) { known()[name]?.second }
        if (size != null && size > RANGED_FROM) {
            val c = client ?: return null
            if (System.currentTimeMillis() < offlineUntil) return null
            if (android.os.Looper.myLooper() == android.os.Looper.getMainLooper()) return null
            val source = RangeSource(size, { offset, length ->
                try {
                    c.getRange(name, offset, length) ?: throw java.io.FileNotFoundException("Fichier absent du serveur.")
                } catch (e: HubException) {
                    offlineUntil = System.currentTimeMillis() + OFFLINE_PAUSE_MS
                    throw java.io.IOException(e.message, e)
                }
            })
            return try { SlotFile.SlotInputStream(source, k.fileKey) } catch (e: java.io.IOException) { null }
        }
        val bytes = fetch(name) ?: return null
        return SlotFile.openRead(bytes, k.fileKey)
    }

    /** The small preview of a picture (decrypted JPEG bytes), or null. */
    fun readThumbnail(file: File): ByteArray? {
        val k = ProfileSlot.key() ?: return null
        val name = nameOf(file) ?: return null
        val path = synchronized(this) { known()[name]?.first } ?: return null
        val bytes = fetch(thumbName(path)) ?: return null
        return runCatching { SlotFile.readBytes(bytes, k.fileKey) }.getOrNull()
    }

    /** A copy of a stored file (same key: the encrypted bytes stay valid), as a file waiting to be sent. */
    fun copy(from: File, to: File) {
        to.parentFile?.mkdirs()
        if (from.isFile) { from.copyTo(to, overwrite = true); return }
        val name = nameOf(from)
        val size = name?.let { synchronized(this) { known()[it]?.second } }
        val c = client
        if (name != null && size != null && size > RANGED_FROM && c != null) {
            val ok = try { c.download(name, to) } catch (e: HubException) { false }
            if (!ok) throw java.io.FileNotFoundException("Fichier indisponible (serveur injoignable).")
            return
        }
        val bytes = name?.let { fetch(it) } ?: throw java.io.FileNotFoundException("Fichier indisponible (serveur injoignable).")
        to.writeBytes(bytes)
    }

    /** A stored file goes: here now, on the hub (with its preview) at the next pass. */
    fun delete(file: File) {
        if (file.isFile) file.delete()
        if (!ProfileSlot.active) return
        val name = nameOf(file) ?: return
        val path = synchronized(this) { known().remove(name)?.first } ?: ProfileSlot.storedPathOf(file)
        forget(name)
        val db = db()
        db.beginTransaction()
        try {
            db.execSQL("DELETE FROM slot_object WHERE name = ?", arrayOf<Any?>(name))
            db.execSQL("INSERT OR IGNORE INTO slot_object_gone(name) VALUES (?)", arrayOf<Any?>(name))
            if (path != null) {
                forget(thumbName(path))
                db.execSQL("INSERT OR IGNORE INTO slot_object_gone(name) VALUES (?)", arrayOf<Any?>(thumbName(path)))
            }
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
    }

    // ------------------------------------------------------------------ the pass

    /** [gone]: the hub said the store was removed (another device's « Détruire »). */
    class PassReport { var sent = 0; var removed = 0; var listed = 0; var error: String? = null; var gone = false }

    private val pictureExtensions = setOf("jpg", "jpeg", "png", "webp", "bmp", "gif", "heic", "heif")

    @Synchronized
    fun runPass(): PassReport {
        val report = PassReport()
        val c = client ?: return report
        if (ProfileSlot.key() == null) return report
        try {
            sendDeletions(c, report)
            sendPending(c, report)
            refresh(c, report)
            offlineUntil = 0
        } catch (e: HubException) {
            report.error = e.message
            report.gone = CacheClient.isGone(e)
            offlineUntil = System.currentTimeMillis() + OFFLINE_PAUSE_MS
        }
        return report
    }

    private fun localOf(name: String): File {
        val k = checkNotNull(ProfileSlot.key())
        return File(File(ProfileSlot.folder(appContext, k.slotId), name.substring(0, 2)), name.substring(2))
    }

    /**
     * The copies left on disk of files the hub already holds (a delete after upload that failed): checked against the
     * hub's size and SHA-256, then deleted. Files still waiting are kept. Returns (files, bytes).
     */
    fun removeLeftovers(): Pair<Int, Long> {
        if (ProfileSlot.key() == null || !::appContext.isInitialized) return 0 to 0L
        val held = ArrayList<Triple<String, Long, String>>()
        db().query("SELECT name, size, hash FROM slot_object").use { cur -> while (cur.moveToNext()) held += Triple(cur.getString(0), cur.getLong(1), cur.getString(2)) }
        var files = 0
        var bytes = 0L
        for ((name, size, hash) in held) {
            val local = localOf(name)
            if (!local.isFile || local.length() != size) continue
            if (runCatching { CacheClient.sha256(local) }.getOrNull() != hash) continue // changed here: sent again at the next pass
            if (local.delete()) { files++; bytes += size }
        }
        return files to bytes
    }

    private fun sendDeletions(c: CacheClient, report: PassReport) {
        val gone = ArrayList<String>()
        db().query("SELECT name FROM slot_object_gone").use { cur -> while (cur.moveToNext()) gone += cur.getString(0) }
        for (name in gone) {
            if (localOf(name).isFile) continue // written again since: it will be sent again
            c.delete(name)
            db().execSQL("DELETE FROM slot_object_gone WHERE name = ?", arrayOf<Any?>(name))
            report.removed++
        }
    }

    private fun sendPending(c: CacheClient, report: PassReport) {
        val k = checkNotNull(ProfileSlot.key())
        val stored = ArrayList<String>()
        db().query("SELECT path FROM file_index").use { cur -> while (cur.moveToNext()) stored += cur.getString(0) }
        for (relative in stored) {
            if (!isHubOnly(relative)) continue
            val file = ProfileSlot.file(appContext, relative)
            if (!file.isFile) continue
            val modified = file.lastModified()
            if (modified > System.currentTimeMillis() - 2_000) continue // still being written
            if (!SlotFile.hasHeader(file)) continue
            val name = nameOf(file) ?: continue
            val video = com.akashicrecords.media.Videos.isVideo(relative)
            // A large file (a video) is never read whole: hashed and sent from disk.
            val bytes = if (video || file.length() > RANGED_FROM) null else file.readBytes()
            val size = bytes?.size?.toLong() ?: file.length()
            val ext = relative.substringAfterLast('.', "").lowercase()
            val jpeg = when {
                bytes != null && ext in pictureExtensions -> preview(bytes, k.fileKey)
                video -> videoPreview(file, k.fileKey)
                else -> null
            }
            jpeg?.let {
                val thumb = SlotFile.encrypt(it, k.fileKey)
                it.fill(0)
                c.put(thumbName(relative), thumb, relative + THUMB_SUFFIX)
                remember(thumbName(relative), thumb)
            }
            val hash = if (bytes != null) CacheClient.sha256(bytes) else CacheClient.sha256(file)
            if (bytes != null) c.put(name, bytes, relative) else c.putFile(name, file, hash, relative)
            val held = c.head(name)
            if (held == null || held.first != size || held.second != hash)
                throw HubException("Le serveur ne garde pas ce qui lui a été envoyé : la copie locale reste.")
            val db = db()
            db.beginTransaction()
            try {
                db.execSQL("INSERT OR REPLACE INTO slot_object(name, path, size, hash) VALUES (?, ?, ?, ?)", arrayOf<Any?>(name, relative, size, hash))
                db.execSQL("DELETE FROM slot_object_gone WHERE name = ?", arrayOf<Any?>(name))
                db.setTransactionSuccessful()
            } finally {
                db.endTransaction()
            }
            synchronized(this) { known()[name] = relative to size }
            if (bytes != null) remember(name, bytes)
            if (file.lastModified() == modified) file.delete() // the hub holds exactly this: the local copy goes
            report.sent++
        }
    }

    /** A small upright JPEG of an encrypted picture, decoded in memory only. */
    private fun preview(encrypted: ByteArray, fileKey: ByteArray): ByteArray? = runCatching {
        val plain = SlotFile.readBytes(encrypted, fileKey)
        try {
            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            BitmapFactory.decodeByteArray(plain, 0, plain.size, bounds)
            var sample = 1
            while (bounds.outWidth / (sample * 2) >= PREVIEW_SIDE && bounds.outHeight / (sample * 2) >= PREVIEW_SIDE) sample *= 2
            val decoded = BitmapFactory.decodeByteArray(plain, 0, plain.size, BitmapFactory.Options().apply { inSampleSize = sample }) ?: return@runCatching null
            val rotation = runCatching {
                when (android.media.ExifInterface(java.io.ByteArrayInputStream(plain)).getAttributeInt(
                    android.media.ExifInterface.TAG_ORIENTATION, 1)) {
                    6 -> 90f; 3 -> 180f; 8 -> 270f; else -> 0f
                }
            }.getOrDefault(0f)
            val scale = minOf(1f, PREVIEW_SIDE.toFloat() / maxOf(decoded.width, decoded.height))
            val m = Matrix().apply { postScale(scale, scale); postRotate(rotation) }
            val small = Bitmap.createBitmap(decoded, 0, 0, decoded.width, decoded.height, m, true)
            val out = ByteArrayOutputStream()
            small.compress(Bitmap.CompressFormat.JPEG, 80, out)
            if (small !== decoded) small.recycle()
            decoded.recycle()
            out.toByteArray()
        } finally {
            plain.fill(0)
        }
    }.getOrNull()

    /** A small JPEG of a frame of an encrypted video file (at about 1 s), read through the decrypting stream. */
    private fun videoPreview(file: File, fileKey: ByteArray): ByteArray? = runCatching {
        val frame = com.akashicrecords.media.Videos.frameOf(SlotFile.openRead(file, fileKey), PREVIEW_SIDE) ?: return@runCatching null
        val out = ByteArrayOutputStream()
        frame.compress(Bitmap.CompressFormat.JPEG, 80, out)
        frame.recycle()
        out.toByteArray()
    }.getOrNull()

    private fun refresh(c: CacheClient, report: PassReport) {
        val objects = c.list()
        report.listed = objects.size
        val db = db()
        val gone = HashSet<String>()
        db.query("SELECT name FROM slot_object_gone").use { cur -> while (cur.moveToNext()) gone += cur.getString(0) }
        val onHub = HashSet<String>()
        db.beginTransaction()
        try {
            for (o in objects) {
                val label = o.label ?: continue
                // Previews and requests for work (SlotJobs) are objects of the store too, not files of the catalogue.
                if (label.endsWith(THUMB_SUFFIX) || label.startsWith(SlotJobs.LABEL_PREFIX) || label.startsWith(SlotJobs.StyleCopies.LABEL_PREFIX) || o.name in gone) continue
                onHub += o.name
                db.execSQL("INSERT OR REPLACE INTO slot_object(name, path, size, hash) VALUES (?, ?, ?, ?)", arrayOf<Any?>(o.name, label, o.size, o.hash))
                db.execSQL("INSERT OR IGNORE INTO file_index(key, path) VALUES (?, ?)", arrayOf<Any?>(ProfileSlotKey.normalise(label), label))
            }
            val stale = ArrayList<Pair<String, String>>()
            db.query("SELECT name, path FROM slot_object").use { cur -> while (cur.moveToNext()) stale += cur.getString(0) to cur.getString(1) }
            for ((name, path) in stale) {
                if (name in onHub || localOf(name).isFile) continue
                db.execSQL("DELETE FROM slot_object WHERE name = ?", arrayOf<Any?>(name))
                db.execSQL("DELETE FROM file_index WHERE key = ?", arrayOf<Any?>(ProfileSlotKey.normalise(path)))
                forget(name)
            }
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
        synchronized(this) { known = null }
    }
}
