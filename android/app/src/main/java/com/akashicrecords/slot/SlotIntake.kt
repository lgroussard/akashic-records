package com.akashicrecords.slot

import android.content.ContentValues
import android.content.Context
import android.database.Cursor
import android.database.sqlite.SQLiteDatabase
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import androidx.sqlite.db.SupportSQLiteDatabase
import com.akashicrecords.data.AkashicBin
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.sync.HubClient
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.util.UUID

/** One thing the hub is asked to remove: a row (entity type + hub id) and/or a content (hash). */
data class PurgeItem(val entity: String?, val syncId: String?, val hash: String?)

/** The rules of the intake that need no Android: path keys, edit versions, the request sent to the hub. */
object IntakeRules {
    const val EDIT_MARKER = ".edit-"
    const val PENDING_DDL = "CREATE TABLE IF NOT EXISTS intake_pending (id INTEGER PRIMARY KEY AUTOINCREMENT, entity TEXT, sync_id TEXT, hash TEXT)"

    /** "Media\Archive\X.jpg" → "media/archive/x.jpg". */
    fun key(path: String): String = path.replace('\\', '/').trim('/').lowercase()

    /** "…/x.jpg.edit-1a2b3c4d.from-….jpg" → "…/x.jpg" (the original's key or name). */
    fun rootOf(key: String): String = key.indexOf(EDIT_MARKER).let { if (it < 0) key else key.substring(0, it) }

    /** A file of the same folder that is the original [rootName] or one of its edit versions. */
    fun isVersion(fileName: String, rootName: String): Boolean =
        fileName.equals(rootName, ignoreCase = true) || fileName.startsWith(rootName + EDIT_MARKER, ignoreCase = true)

    /** For LIKE … ESCAPE '!'. */
    fun like(s: String): String = s.replace("!", "!!").replace("%", "!%").replace("_", "!_")

    /** The parts of a relative path of the default layout; null for anything that could leave it. */
    fun parts(relative: String): List<String>? {
        if (relative.isBlank() || relative.startsWith("/") || relative.startsWith("\\") || relative.contains(':')) return null
        val parts = relative.split('\\', '/')
        return if (parts.any { it.isEmpty() || it == "." || it == ".." }) null else parts
    }

    /** A new relative path for the carried picture: same kind of folder, same extension, fresh name. */
    fun newRelative(normalPath: String, folder: String, id: String): String {
        val name = normalPath.replace('\\', '/').substringAfterLast('/')
        var ext = name.substringAfterLast('.', "").lowercase()
        if (ext.isEmpty() || ext.length > 9 || !ext.all { it.isLetterOrDigit() }) ext = "jpg"
        return "media\\$folder\\$id.$ext"
    }

    fun firstLine(text: String): String = text.lineSequence().map { it.trim() }.firstOrNull { it.isNotEmpty() }.orEmpty()

    fun isHash(s: String?): Boolean = s != null && s.length == 64 && s.all { it in '0'..'9' || it in 'a'..'f' }

    /** The body item list of POST /media/purge: only entity, sync_id and hash. */
    fun purgeJson(items: List<PurgeItem>): JSONArray = JSONArray().apply {
        for (i in items) put(JSONObject().put("entity", i.entity ?: JSONObject.NULL).put("sync_id", i.syncId ?: JSONObject.NULL).put("hash", i.hash ?: JSONObject.NULL))
    }
}

/**
 * Intake: carries Archives photos and journal entries from the default data root into the profile slot this process
 * runs on, as on the PC (SlotIntake.cs). Only in a slot. The default database `akashic.db` is opened with the plain
 * android.database.sqlite (not Room's slot instance); a picture is read from filesDir when it is there, else fetched
 * from the hub with the default root's pairing (prefs "sync", read as they are: the sync stays off) into memory only.
 *
 * Per item: (1) the picture is written into the slot (keyed, SlotFile) and read back to check it, then the row is
 * inserted with its owned rows (album by name, an entry's photos, observations); edit versions are not carried, only
 * the picture the row shows; (2) it is deleted from the default database (secure_delete; owned observations, their
 * references, calendar links, file listings, remembered sync values) and its files, edit versions and cached hub
 * copies included; (3) the hub is asked to remove the same rows and contents everywhere (POST /media/purge), or the
 * request waits in the slot database (`intake_pending`) until the next intake or slot start.
 */
object SlotIntake {
    data class AlbumChoice(val id: Int, val name: String)
    data class PhotoChoice(val id: Int, val albumId: Int?, val title: String, val imagePath: String, val takenDate: String?, val importedAt: String, val hash: String?)
    data class EntryChoice(val id: Int, val entryDate: String, val title: String, val firstLine: String, val photos: Int)
    data class Outcome(val moved: Int, val failed: List<String>, val hubDone: Boolean, val hubPending: Int, val paired: Boolean)

    private val FILE_COLUMNS = listOf(
        "Recipe" to "CoverImagePath", "Artwork" to "CoverImagePath", "WatchlistItem" to "CoverImagePath",
        "Poem" to "ImagePath", "JournalPhoto" to "ImagePath", "Photo" to "ImagePath", "CanvasElement" to "ImagePath",
        "RefImage" to "ImagePath", "Book" to "FilePath", "Book" to "CoverPath", "Ticket" to "FilePath",
        "MusicTrack" to "FilePath", "MusicTrack" to "CoverImagePath", "SketchSession" to "SheetPath",
    )

    private fun normalDbFile(context: Context): File = context.applicationContext.getDatabasePath("akashic.db")

    fun available(context: Context): Boolean = ProfileSlot.active && normalDbFile(context).isFile

    private fun openNormal(context: Context): SQLiteDatabase {
        check(ProfileSlot.active) { "intake only runs in a profile slot" }
        val db = SQLiteDatabase.openDatabase(normalDbFile(context).path, null, SQLiteDatabase.OPEN_READWRITE or SQLiteDatabase.ENABLE_WRITE_AHEAD_LOGGING)
        db.rawQuery("PRAGMA secure_delete = ON", null).use { it.moveToFirst() } // what is deleted is overwritten
        return db
    }

    private fun normalHub(context: Context): HubClient? {
        val p = context.applicationContext.getSharedPreferences("sync", Context.MODE_PRIVATE)
        val url = p.getString("hubUrl", "").orEmpty()
        val token = p.getString("token", "").orEmpty()
        return if (url.isEmpty() || token.isEmpty()) null else HubClient(url, token)
    }

    // ------------------------------------------------------------------ what can be picked

    fun albums(context: Context): List<AlbumChoice> = openNormal(context).use { db ->
        if (!hasTable(db, "PhotoAlbum")) return emptyList()
        db.rawQuery("SELECT Id, Name FROM PhotoAlbum" + live(db, "PhotoAlbum", " WHERE ") + " ORDER BY Name COLLATE NOCASE", null).use { c ->
            buildList { while (c.moveToNext()) add(AlbumChoice(c.getInt(0), c.getString(1))) }
        }
    }

    fun photos(context: Context): List<PhotoChoice> = openNormal(context).use { db ->
        if (!hasTable(db, "Photo")) return emptyList()
        val hashes = fileHashIndex(db)
        db.rawQuery("SELECT Id, AlbumId, Title, ImagePath, TakenDate, ImportedAt FROM Photo" + live(db, "Photo", " WHERE ") + " ORDER BY COALESCE(TakenDate, ImportedAt) DESC", null).use { c ->
            buildList {
                while (c.moveToNext()) {
                    val path = c.getString(3)
                    add(PhotoChoice(c.getInt(0), if (c.isNull(1)) null else c.getInt(1), c.getString(2).orEmpty(), path,
                        c.getString(4), c.getString(5).orEmpty(), hashes[IntakeRules.key(path)]))
                }
            }
        }
    }

    fun entries(context: Context): List<EntryChoice> = openNormal(context).use { db ->
        if (!hasTable(db, "JournalEntry")) return emptyList()
        db.rawQuery(
            "SELECT e.Id, e.EntryDate, e.Title, e.Text, (SELECT COUNT(*) FROM JournalPhoto p WHERE p.EntryId = e.Id) FROM JournalEntry e" + live(db, "JournalEntry", " WHERE e.") + " ORDER BY e.EntryDate DESC, e.Id DESC",
            null,
        ).use { c ->
            buildList { while (c.moveToNext()) add(EntryChoice(c.getInt(0), c.getString(1), c.getString(2).orEmpty(), IntakeRules.firstLine(c.getString(3).orEmpty()), c.getInt(4))) }
        }
    }

    /** The default root's file of a relative path (it may be absent: the photo is then only on the hub). */
    fun normalFile(context: Context, relative: String): File? =
        IntakeRules.parts(relative)?.fold(context.applicationContext.filesDir) { dir, part -> File(dir, part) }

    /** A small preview, decoded in memory: from the file here, else from the hub's preview. Blocking (IO). */
    fun thumb(context: Context, imagePath: String, hash: String?, maxSide: Int): Bitmap? {
        normalFile(context, imagePath)?.takeIf { it.isFile }?.let { f ->
            if (com.akashicrecords.media.Videos.isVideo(imagePath)) return runCatching {
                val r = android.media.MediaMetadataRetriever()
                try {
                    r.setDataSource(f.path)
                    val frame = r.getFrameAtTime(1_000_000, android.media.MediaMetadataRetriever.OPTION_CLOSEST_SYNC) ?: r.getFrameAtTime(0)
                    frame?.let { val s = maxSide.toFloat() / maxOf(it.width, it.height); if (s < 1f) Bitmap.createScaledBitmap(it, maxOf(1, (it.width * s).toInt()), maxOf(1, (it.height * s).toInt()), true) else it }
                } finally { r.release() }
            }.getOrNull()
            return runCatching {
                val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
                BitmapFactory.decodeFile(f.path, bounds)
                var sample = 1
                while (bounds.outWidth / (sample * 2) >= maxSide && bounds.outHeight / (sample * 2) >= maxSide) sample *= 2
                BitmapFactory.decodeFile(f.path, BitmapFactory.Options().apply { inSampleSize = sample })
            }.getOrNull()
        }
        if (!IntakeRules.isHash(hash)) return null
        val bytes = runCatching { normalHub(context)?.readBytes(hash!!, thumb = true) }.getOrNull() ?: return null
        return try { BitmapFactory.decodeByteArray(bytes, 0, bytes.size) } finally { bytes.fill(0) }
    }

    // ------------------------------------------------------------------ moves

    fun movePhotos(context: Context, ids: Collection<Int>): Outcome = move(context, ids, ::movePhoto)

    fun moveEntries(context: Context, ids: Collection<Int>): Outcome = move(context, ids, ::moveEntry)

    private fun move(context: Context, ids: Collection<Int>, one: (Context, SQLiteDatabase, SupportSQLiteDatabase, Int, MutableList<PurgeItem>) -> String?): Outcome {
        val failed = ArrayList<String>()
        val purge = ArrayList<PurgeItem>()
        var moved = 0
        openNormal(context).use { normal ->
            val slot = AkashicDatabase.get(context).openHelper.writableDatabase
            for (id in ids.distinct()) {
                val problem = one(context, normal, slot, id, purge)
                if (problem == null) moved++ else if (problem.isNotEmpty()) failed.add(problem)
            }
            if (moved > 0) runCatching { normal.rawQuery("PRAGMA wal_checkpoint(TRUNCATE)", null).use { it.moveToFirst() } }
        }
        val hub = normalHub(context)
        val (done, pending) = sendPending(context, purge, hub)
        return Outcome(moved, failed, done, pending, hub != null)
    }

    private fun label(title: String?, fallback: String) = title?.trim()?.takeIf { it.isNotEmpty() } ?: fallback.replace('\\', '/').substringAfterLast('/')

    private fun movePhoto(context: Context, normal: SQLiteDatabase, slot: SupportSQLiteDatabase, id: Int, purge: MutableList<PurgeItem>): String? {
        val row = readRow(normal, "SELECT * FROM Photo WHERE Id = ?", id) ?: return ""
        val path = row["ImagePath"] as? String ?: ""
        val label = label(row["Title"] as? String, path)
        val hashes = fileHashIndex(normal)
        var stored: String? = null
        try {
            stored = carry(context, path, hashes[IntakeRules.key(path)], "archive") ?: return "$label : copie illisible"
            slot.beginTransaction()
            try {
                row["ImagePath"] = stored
                row["AlbumId"] = (row["AlbumId"] as? Long)?.let { slotAlbum(normal, slot, it) }
                // The picture it came from is a row of the default root: its id means nothing in the slot.
                if (row.containsKey("VersionOfId")) row["VersionOfId"] = null
                val newId = insert(slot, "Photo", row)
                copyObservations(normal, slot, "Photo", id.toLong(), newId)
                slot.setTransactionSuccessful()
            } finally {
                slot.endTransaction()
            }
        } catch (e: Exception) {
            stored?.let { runCatching { MediaFiles.delete(context, it) } }
            return "$label : ${e.message ?: e.javaClass.simpleName}"
        }

        normal.beginTransaction()
        try {
            purge += purgeItemsOf(normal, "Photo", id.toLong(), listOf(path))
            deleteOwned(normal, "Photo", id.toLong())
            forgetFiles(normal, listOf(path))
            if (hasColumn(normal, "Photo", "VersionOfId")) normal.execSQL("UPDATE Photo SET VersionOfId = NULL WHERE VersionOfId = ?", arrayOf<Any?>(id))
            normal.execSQL("DELETE FROM Photo WHERE Id = ?", arrayOf<Any?>(id))
            normal.setTransactionSuccessful()
        } finally {
            normal.endTransaction()
        }
        deleteNormalFiles(context, normal, listOf(path), hashes)
        return null
    }

    private fun moveEntry(context: Context, normal: SQLiteDatabase, slot: SupportSQLiteDatabase, id: Int, purge: MutableList<PurgeItem>): String? {
        val row = readRow(normal, "SELECT * FROM JournalEntry WHERE Id = ?", id) ?: return ""
        val label = label(row["Title"] as? String, row["EntryDate"] as? String ?: "")
        val photos = readRows(normal, "SELECT * FROM JournalPhoto WHERE EntryId = ?", id)
        val paths = photos.map { it["ImagePath"] as? String ?: "" }
        val hashes = fileHashIndex(normal)
        val stored = ArrayList<String>()
        try {
            for ((photo, path) in photos.zip(paths)) {
                val s = try { carry(context, path, hashes[IntakeRules.key(path)], "photos") } catch (e: java.io.FileNotFoundException) { null }
                    ?: return "$label : une photo est absente ou illisible"
                stored += s
                photo["ImagePath"] = s
            }
            slot.beginTransaction()
            try {
                val newId = insert(slot, "JournalEntry", row)
                for (photo in photos) {
                    photo["EntryId"] = newId
                    insert(slot, "JournalPhoto", photo)
                }
                copyObservations(normal, slot, "JournalEntry", id.toLong(), newId)
                slot.setTransactionSuccessful()
            } finally {
                slot.endTransaction()
            }
            stored.clear() // kept
        } catch (e: Exception) {
            return "$label : ${e.message ?: e.javaClass.simpleName}"
        } finally {
            for (s in stored) runCatching { MediaFiles.delete(context, s) } // nothing half-done left in the slot
        }

        normal.beginTransaction()
        try {
            purge += purgeItemsOf(normal, "JournalEntry", id.toLong(), emptyList())
            for ((photo, path) in photos.zip(paths)) {
                val photoId = (photo["Id"] as Number).toLong()
                purge += purgeItemsOf(normal, "JournalPhoto", photoId, listOf(path))
                normal.execSQL("DELETE FROM JournalPhoto WHERE Id = ?", arrayOf<Any?>(photoId))
            }
            deleteOwned(normal, "JournalEntry", id.toLong())
            forgetFiles(normal, paths)
            normal.execSQL("DELETE FROM JournalEntry WHERE Id = ?", arrayOf<Any?>(id))
            normal.setTransactionSuccessful()
        } finally {
            normal.endTransaction()
        }
        deleteNormalFiles(context, normal, paths, hashes)
        return null
    }

    /**
     * Writes the picture or video into the slot under a new name, streamed (from the file here, else from the hub,
     * checked against its hash), then reads it back and compares SHA-256; its relative path, or null when the copy
     * does not read back the same. Throws FileNotFoundException when there is nothing to carry.
     */
    private fun carry(context: Context, normalPath: String, hash: String?, folder: String): String? {
        val relative = IntakeRules.newRelative(normalPath, folder, UUID.randomUUID().toString().replace("-", ""))
        val target = requireNotNull(MediaFiles.resolve(context, relative))
        val local = normalFile(context, normalPath)?.takeIf { it.isFile }
        val expected: String
        try {
            if (local != null) {
                val sha = java.security.MessageDigest.getInstance("SHA-256")
                java.security.DigestInputStream(local.inputStream().buffered(64 * 1024), sha).use { DataFiles.copyIn(it, target, local.length()) }
                expected = hex(sha.digest())
            } else {
                if (!IntakeRules.isHash(hash)) throw java.io.FileNotFoundException("fichier absent")
                val hub = normalHub(context) ?: throw java.io.FileNotFoundException("fichier absent")
                val sha = java.security.MessageDigest.getInstance("SHA-256")
                hub.readStream(hash!!) { length, input ->
                    java.security.DigestInputStream(input.buffered(64 * 1024), sha).use { DataFiles.copyIn(it, target, length) }
                } ?: throw java.io.FileNotFoundException("fichier absent")
                expected = hex(sha.digest())
                if (expected != hash) { target.delete(); return null }
            }
        } catch (e: com.akashicrecords.sync.HubException) {
            target.delete()
            throw java.io.FileNotFoundException("fichier absent (${e.message})")
        } catch (e: Exception) {
            target.delete()
            throw e
        }
        ProfileSlot.register(context, relative)
        val back = java.security.MessageDigest.getInstance("SHA-256")
        val same = runCatching {
            DataFiles.openRead(target).use { s ->
                val buffer = ByteArray(64 * 1024)
                while (true) { val n = s.read(buffer); if (n < 0) break; back.update(buffer, 0, n) }
                buffer.fill(0)
            }
            hex(back.digest()) == expected
        }.getOrDefault(false)
        if (same) return relative
        runCatching { MediaFiles.delete(context, relative) }
        return null
    }

    private fun hex(b: ByteArray) = ProfileSlotKey.hex(b, b.size)

    private fun slotAlbum(normal: SQLiteDatabase, slot: SupportSQLiteDatabase, normalAlbumId: Long): Long? {
        val album = readRow(normal, "SELECT * FROM PhotoAlbum WHERE Id = ?", normalAlbumId) ?: return null
        val name = album["Name"] as? String ?: return null
        slot.query("SELECT Id FROM PhotoAlbum WHERE Name = ? ORDER BY Id LIMIT 1", arrayOf<Any?>(name)).use { c -> if (c.moveToFirst()) return c.getLong(0) }
        album.remove("HiddenAt"); album.remove("DeletedAt") // a new album of the slot, in view
        return insert(slot, "PhotoAlbum", album)
    }

    private fun copyObservations(normal: SQLiteDatabase, slot: SupportSQLiteDatabase, kind: String, oldId: Long, newId: Long) {
        if (!hasTable(normal, "Observation")) return
        for (obs in readRows(normal, "SELECT * FROM Observation WHERE OwnerKind = ? AND OwnerId = ?", kind, oldId)) {
            obs["OwnerId"] = newId
            insert(slot, "Observation", obs)
        }
    }

    // ------------------------------------------------------------------ the default database

    private fun purgeItemsOf(db: SQLiteDatabase, table: String, id: Long, paths: List<String>): List<PurgeItem> {
        val items = ArrayList<PurgeItem>()
        val hasMap = hasTable(db, "sync_map")
        fun synced(type: String, localId: Long) {
            if (!hasMap) return
            db.rawQuery("SELECT sync_id FROM sync_map WHERE entity_type = ? AND local_id = ? AND deleted = 0", arrayOf(type, localId.toString())).use { c ->
                while (c.moveToNext()) items += PurgeItem(type, c.getString(0), null)
            }
            clearSynced(db, type, localId)
        }
        val hashes = fileHashes(db, paths)
        synced(table, id)
        for (obs in ownedObservations(db, table, id)) {
            synced("Observation", obs)
            if (hasTable(db, "Reference")) for (r in ids(db, "SELECT Id FROM Reference WHERE ObservationId = ?", obs)) synced("Reference", r)
        }
        if (hasTable(db, "CalendarEventLink")) for (l in ids(db, "SELECT Id FROM CalendarEventLink WHERE Kind = ? AND PrimaryId = ?", table, id)) synced("CalendarEventLink", l)
        hashes.forEach { items += PurgeItem(null, null, it) }
        return items
    }

    private fun ownedObservations(db: SQLiteDatabase, kind: String, id: Long): List<Long> =
        if (hasTable(db, "Observation")) ids(db, "SELECT Id FROM Observation WHERE OwnerKind = ? AND OwnerId = ?", kind, id) else emptyList()

    private fun deleteOwned(db: SQLiteDatabase, kind: String, id: Long) {
        val observations = ownedObservations(db, kind, id)
        if (hasTable(db, "Reference")) observations.forEach { db.execSQL("DELETE FROM Reference WHERE ObservationId = ?", arrayOf<Any?>(it)) }
        if (observations.isNotEmpty()) db.execSQL("DELETE FROM Observation WHERE OwnerKind = ? AND OwnerId = ?", arrayOf<Any?>(kind, id))
        if (hasTable(db, "CalendarEventLink")) db.execSQL("DELETE FROM CalendarEventLink WHERE Kind = ? AND PrimaryId = ?", arrayOf<Any?>(kind, id))
    }

    private const val NORM = "lower(replace(%s, '\\', '/'))"
    private fun matches(column: String) = NORM.format(column).let { "($it = ? OR $it = ? OR $it LIKE ? ESCAPE '!')" }
    private fun matchArgs(key: String): Array<String> = IntakeRules.rootOf(key).let { root -> arrayOf(key, root, IntakeRules.like(root) + ".edit-%") }

    private fun forgetFiles(db: SQLiteDatabase, paths: List<String>) {
        for (key in paths.map(IntakeRules::key).filter { it.isNotEmpty() }) {
            if (hasTable(db, "sync_file")) {
                for (fileId in ids(db, "SELECT Id FROM sync_file WHERE ${matches("Path")}", *matchArgs(key))) {
                    clearSynced(db, "MediaFile", fileId)
                    db.execSQL("DELETE FROM sync_file WHERE Id = ?", arrayOf<Any?>(fileId))
                }
            }
            if (hasTable(db, "sync_file_local")) db.execSQL("DELETE FROM sync_file_local WHERE ${matches("path")}", matchArgs(key))
            if (hasTable(db, "sync_keep")) db.execSQL("DELETE FROM sync_keep WHERE ${NORM.format("path")} = ?", arrayOf(key))
        }
    }

    /** The engine keeps the row's ids and revision (to send or receive the deletion), no longer its values. */
    private fun clearSynced(db: SQLiteDatabase, type: String, localId: Long) {
        if (!hasTable(db, "sync_map")) return
        db.execSQL("UPDATE sync_map SET synced_values = NULL WHERE entity_type = ? AND local_id = ?", arrayOf<Any?>(type, localId))
        if (hasTable(db, "sync_conflict")) db.execSQL("DELETE FROM sync_conflict WHERE entity_type = ? AND local_id = ?", arrayOf<Any?>(type, localId))
    }

    /** Path key → hash, from the file listing. */
    private fun fileHashIndex(db: SQLiteDatabase): Map<String, String> {
        if (!hasTable(db, "sync_file")) return emptyMap()
        return db.rawQuery("SELECT Path, Hash FROM sync_file", null).use { c ->
            buildMap { while (c.moveToNext()) { val h = c.getString(1)?.lowercase(); if (IntakeRules.isHash(h)) put(IntakeRules.key(c.getString(0)), h!!) } }
        }
    }

    private fun fileHashes(db: SQLiteDatabase, paths: List<String>): List<String> {
        val hashes = LinkedHashSet<String>()
        for (key in paths.map(IntakeRules::key).filter { it.isNotEmpty() }) {
            if (hasTable(db, "sync_file"))
                db.rawQuery("SELECT Hash FROM sync_file WHERE ${matches("Path")}", matchArgs(key)).use { c -> while (c.moveToNext()) c.getString(0)?.lowercase()?.takeIf(IntakeRules::isHash)?.let(hashes::add) }
            if (hasTable(db, "sync_file_local"))
                db.rawQuery("SELECT hash FROM sync_file_local WHERE ${matches("path")} AND uploaded = 1", matchArgs(key)).use { c -> while (c.moveToNext()) c.getString(0)?.lowercase()?.takeIf(IntakeRules::isHash)?.let(hashes::add) }
        }
        return hashes.toList()
    }

    /** The picture and its versions (original, ".edit-" files) in its folder of filesDir, unless another row still
     *  uses that file; and the hub copies the gallery cached for those contents. */
    private fun deleteNormalFiles(context: Context, db: SQLiteDatabase, paths: List<String>, hashes: Map<String, String>) {
        val referenced = referencedKeys(db)
        for (path in paths) {
            val key = IntakeRules.key(path)
            val prefix = key.substring(0, key.lastIndexOf('/') + 1)
            val file = normalFile(context, path) ?: continue
            val rootName = IntakeRules.rootOf(file.name)
            val candidates = LinkedHashSet<File>().apply {
                add(file)
                file.parentFile?.listFiles()?.filter { it.isFile && IntakeRules.isVersion(it.name, rootName) }?.let(::addAll)
            }
            for (f in candidates) if (prefix + f.name.lowercase() !in referenced) runCatching { f.delete() }
        }
        val cache = File(context.applicationContext.cacheDir, "photos")
        for (path in paths) {
            val root = IntakeRules.rootOf(IntakeRules.key(path))
            for ((k, h) in hashes) if (IntakeRules.rootOf(k) == root) {
                File(cache, "t-$h.jpg").delete()
                File(cache, "o-$h").delete()
            }
        }
    }

    private fun referencedKeys(db: SQLiteDatabase): Set<String> {
        val set = HashSet<String>()
        for ((table, column) in FILE_COLUMNS) {
            if (!hasTable(db, table) || !hasColumn(db, table, column)) continue
            db.rawQuery("SELECT \"$column\" FROM \"$table\" WHERE \"$column\" IS NOT NULL", null).use { c ->
                while (c.moveToNext()) c.getString(0)?.takeIf { it.isNotEmpty() }?.let { set += IntakeRules.key(it) }
            }
        }
        return set
    }

    // ------------------------------------------------------------------ the hub

    private fun sendPending(context: Context, fresh: List<PurgeItem>, hub: HubClient?): Pair<Boolean, Int> {
        val slot = AkashicDatabase.get(context).openHelper.writableDatabase
        slot.execSQL(IntakeRules.PENDING_DDL)
        if (fresh.isNotEmpty()) {
            slot.beginTransaction()
            try {
                for (i in fresh.distinct()) slot.execSQL("INSERT INTO intake_pending (entity, sync_id, hash) VALUES (?, ?, ?)", arrayOf<Any?>(i.entity, i.syncId, i.hash))
                slot.setTransactionSuccessful()
            } finally {
                slot.endTransaction()
            }
        }
        val pending = slot.query("SELECT id, entity, sync_id, hash FROM intake_pending ORDER BY id").use { c ->
            buildList { while (c.moveToNext()) add(c.getLong(0) to PurgeItem(c.getString(1), c.getString(2), c.getString(3))) }
        }
        if (pending.isEmpty()) return true to 0
        if (hub == null) return false to pending.size
        var sent = 0
        for (batch in pending.chunked(500)) {
            try {
                hub.purge(IntakeRules.purgeJson(batch.map { it.second }))
            } catch (e: Exception) {
                break
            }
            slot.beginTransaction()
            try {
                for ((id, _) in batch) slot.execSQL("DELETE FROM intake_pending WHERE id = ?", arrayOf<Any?>(id))
                slot.setTransactionSuccessful()
            } finally {
                slot.endTransaction()
            }
            sent += batch.size
        }
        return (sent == pending.size) to (pending.size - sent)
    }

    /** At slot start: removal requests the hub did not get last time. Returns how many remain. Blocking (IO). */
    fun retryPending(context: Context): Int {
        if (!ProfileSlot.active) return 0
        return runCatching { sendPending(context, emptyList(), normalHub(context)).second }.getOrDefault(-1)
    }

    // ------------------------------------------------------------------ rows

    private fun readRow(db: SQLiteDatabase, sql: String, vararg args: Any): MutableMap<String, Any?>? = readRows(db, sql, *args).firstOrNull()

    private fun readRows(db: SQLiteDatabase, sql: String, vararg args: Any): List<MutableMap<String, Any?>> =
        db.rawQuery(sql, args.map { it.toString() }.toTypedArray()).use { c ->
            buildList {
                while (c.moveToNext()) {
                    val row = LinkedHashMap<String, Any?>()
                    for (i in 0 until c.columnCount) row[c.getColumnName(i)] = value(c, i)
                    add(row)
                }
            }
        }

    private fun value(c: Cursor, i: Int): Any? = when (c.getType(i)) {
        Cursor.FIELD_TYPE_NULL -> null
        Cursor.FIELD_TYPE_INTEGER -> c.getLong(i)
        Cursor.FIELD_TYPE_FLOAT -> c.getDouble(i)
        Cursor.FIELD_TYPE_BLOB -> c.getBlob(i)
        else -> c.getString(i)
    }

    /** The row's values for the columns the slot table has (its own id excepted); the new id. */
    private fun insert(slot: SupportSQLiteDatabase, table: String, row: Map<String, Any?>): Long {
        val columns = slot.query("SELECT name FROM pragma_table_info('$table')").use { c -> buildList { while (c.moveToNext()) add(c.getString(0)) } }
        val values = ContentValues()
        for (col in columns) {
            if (col.equals("Id", ignoreCase = true) || !row.containsKey(col)) continue
            when (val v = row[col]) {
                null -> values.putNull(col)
                is Long -> values.put(col, v)
                is Int -> values.put(col, v)
                is Double -> values.put(col, v)
                is ByteArray -> values.put(col, v)
                else -> values.put(col, v.toString())
            }
        }
        val id = slot.insert(table, SQLiteDatabase.CONFLICT_ABORT, values)
        check(id > 0) { "insert into $table failed" }
        return id
    }

    private fun hasTable(db: SQLiteDatabase, table: String): Boolean =
        db.rawQuery("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = ?", arrayOf(table)).use { it.moveToFirst() && it.getLong(0) > 0 }

    // Items in the Akashic bin are not offered (data/AkashicBin.kt); a database from before v13 has no such column.
    private fun live(db: SQLiteDatabase, table: String, prefix: String): String =
        if (hasColumn(db, table, AkashicBin.COLUMN)) "$prefix${AkashicBin.COLUMN} IS NULL" else ""

    private fun hasColumn(db: SQLiteDatabase, table: String, column: String): Boolean =
        db.rawQuery("SELECT COUNT(*) FROM pragma_table_info('$table') WHERE name = ?", arrayOf(column)).use { it.moveToFirst() && it.getLong(0) > 0 }

    private fun ids(db: SQLiteDatabase, sql: String, vararg args: Any): List<Long> =
        db.rawQuery(sql, args.map { it.toString() }.toTypedArray()).use { c -> buildList { while (c.moveToNext()) add(c.getLong(0)) } }

}
