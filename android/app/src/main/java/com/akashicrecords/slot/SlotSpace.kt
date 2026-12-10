package com.akashicrecords.slot

import android.content.Context
import androidx.sqlite.db.SupportSQLiteDatabase
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.media.Videos
import com.akashicrecords.sync.HubException
import java.io.File
import java.io.RandomAccessFile
import java.security.SecureRandom

/**
 * What a profile slot holds and where (« Espace »), and the ways to make it smaller or to end it; same rules as the
 * PC's SlotSpace:
 *  - [measure]: files per kind, on the hub (slot_object) or still waiting on this phone, the slot folder's size, the
 *    memory cache of [SlotObjects];
 *  - [items] / [deleteItems]: photos, videos and journal entries removed for good, rows and files (the hub's copies go
 *    at the next pass, which the caller runs at once; the other device then drops the rows);
 *  - [destroy]: the whole slot, the hub's store first (DELETE /compute/cache), then this folder;
 *  - [checkStore]: at entry, a store removed from another device makes this copy go too.
 * Once the hub has said the store is gone, the slot remembers it (slot_meta): it keeps working on this phone only,
 * its files staying on disk, and is never wiped again for that reason. Blocking: call from Dispatchers.IO.
 */
object SlotSpace {
    enum class Kind { Photos, Videos, JournalPictures, Books, Other }

    class KindUsage(val kind: Kind, val onHub: Int, val hubBytes: Long, val waiting: Int, val waitingBytes: Long)

    class Usage(val kinds: List<KindUsage>, val folderBytes: Long, val databaseBytes: Long, val memoryObjects: Int, val memoryBytes: Long)

    /** One thing that can be removed: a photo or video (Photo row), or a journal entry with its pictures. */
    data class Item(val kind: Kind, val id: Int, val label: String, val date: String, val bytes: Long, val files: Int)

    private const val META_DDL = "CREATE TABLE IF NOT EXISTS slot_meta (k TEXT PRIMARY KEY, v TEXT NOT NULL)"
    private const val OBJECTS_DDL = "CREATE TABLE IF NOT EXISTS slot_object (name TEXT PRIMARY KEY, path TEXT NOT NULL, size INTEGER NOT NULL, hash TEXT NOT NULL)"

    /** The kind of a stored file, from the folder the app puts it in. */
    fun kindOf(relative: String): Kind {
        val p = ProfileSlotKey.normalise(relative)
        return when {
            p.startsWith("media/archive/") -> if (Videos.isVideo(p)) Kind.Videos else Kind.Photos
            p.startsWith("media/photos/") -> Kind.JournalPictures
            p.startsWith("books/") -> Kind.Books
            else -> Kind.Other
        }
    }

    private fun db(context: Context): SupportSQLiteDatabase = AkashicDatabase.get(context).openHelper.writableDatabase.also {
        it.execSQL(META_DDL)
        it.execSQL(OBJECTS_DDL)
        it.execSQL(ProfileSlot.INDEX_DDL)
    }

    // ------------------------------------------------------------------ measuring

    fun measure(context: Context): Usage {
        val k = ProfileSlot.key() ?: return Usage(emptyList(), 0, 0, 0, 0)
        val db = db(context)
        val hub = HashMap<Kind, Pair<Int, Long>>()
        val waiting = HashMap<Kind, Pair<Int, Long>>()
        val listed = HashSet<String>()
        db.query("SELECT name, path, size FROM slot_object").use { c ->
            while (c.moveToNext()) {
                listed += c.getString(0)
                val kind = kindOf(c.getString(1))
                val (n, b) = hub[kind] ?: (0 to 0L)
                hub[kind] = n + 1 to b + c.getLong(2)
            }
        }
        db.query("SELECT path FROM file_index").use { c ->
            while (c.moveToNext()) {
                val relative = c.getString(0)
                if (!SlotObjects.isHubOnly(relative)) continue
                val f = ProfileSlot.file(context, relative)
                if (!f.isFile) continue
                // A copy left on disk of what the hub already holds is not « waiting »: « Vider le cache » takes it.
                if (SlotObjects.nameOf(f)?.let { it in listed } == true) continue
                val kind = kindOf(relative)
                val (n, b) = waiting[kind] ?: (0 to 0L)
                waiting[kind] = n + 1 to b + f.length()
            }
        }
        val kinds = Kind.values().map { kind ->
            val (hn, hb) = hub[kind] ?: (0 to 0L)
            val (wn, wb) = waiting[kind] ?: (0 to 0L)
            KindUsage(kind, hn, hb, wn, wb)
        }
        val folder = ProfileSlot.folder(context, k.slotId)
        var folderBytes = 0L
        var dbBytes = 0L
        folder.walkTopDown().filter { it.isFile }.forEach { f ->
            folderBytes += f.length()
            if (f.parentFile == folder) dbBytes += f.length() // "d" and its journal: the rest is in hh/ folders
        }
        val (objects, memory) = SlotObjects.memoryUse
        return Usage(kinds, folderBytes, dbBytes, objects, memory)
    }

    /** The photos, videos and journal entries of the slot, newest first, with the size of their files. */
    fun items(context: Context): List<Item> {
        if (!ProfileSlot.active) return emptyList()
        val db = db(context)
        val sizes = HashMap<String, Long>()
        db.query("SELECT path, size FROM slot_object").use { c -> while (c.moveToNext()) sizes[ProfileSlotKey.normalise(c.getString(0))] = c.getLong(1) }
        fun sizeOf(relative: String?): Long {
            if (relative.isNullOrEmpty()) return 0
            sizes[ProfileSlotKey.normalise(relative)]?.let { return it }
            val f = ProfileSlot.file(context, relative)
            return if (f.isFile) f.length() else 0
        }
        val items = ArrayList<Item>()
        db.query("SELECT Id, ImagePath, Title, COALESCE(TakenDate, ImportedAt) FROM Photo ORDER BY COALESCE(TakenDate, ImportedAt) DESC").use { c ->
            while (c.moveToNext()) {
                val path = c.getString(1).orEmpty()
                val title = c.getString(2).orEmpty().trim()
                items += Item(
                    if (Videos.isVideo(path)) Kind.Videos else Kind.Photos, c.getInt(0),
                    title.ifEmpty { path.replace('\\', '/').substringAfterLast('/') }, day(c.getString(3).orEmpty()), sizeOf(path), 1,
                )
            }
        }
        val pictures = HashMap<Int, MutableList<String>>()
        db.query("SELECT EntryId, ImagePath FROM JournalPhoto").use { c ->
            while (c.moveToNext()) pictures.getOrPut(c.getInt(0)) { ArrayList() } += c.getString(1).orEmpty()
        }
        db.query("SELECT Id, EntryDate, Title, Text FROM JournalEntry ORDER BY EntryDate DESC").use { c ->
            while (c.moveToNext()) {
                val id = c.getInt(0)
                val title = c.getString(2).orEmpty().trim().ifEmpty { firstLine(c.getString(3).orEmpty()) }
                val files = pictures[id].orEmpty()
                items += Item(Kind.JournalPictures, id, title, day(c.getString(1).orEmpty()), files.sumOf { sizeOf(it) }, files.size)
            }
        }
        return items
    }

    /**
     * Removes items for good: their rows (with their observations and calendar links) and their files, here and, at the
     * next pass, on the hub. The sync then tells the other device. Returns how many went.
     */
    fun deleteItems(context: Context, items: Collection<Item>): Int {
        if (!ProfileSlot.active) return 0
        val db = db(context)
        val files = ArrayList<String>()
        var count = 0
        db.beginTransaction()
        try {
            for (item in items) {
                when (item.kind) {
                    Kind.Photos, Kind.Videos -> {
                        val path = db.query("SELECT ImagePath FROM Photo WHERE Id = ?", arrayOf<Any?>(item.id)).use { c -> if (c.moveToFirst()) c.getString(0) else null } ?: continue
                        files += path
                        db.execSQL("UPDATE Photo SET VersionOfId = NULL WHERE VersionOfId = ?", arrayOf<Any?>(item.id)) // the ones that came from it stay
                        db.execSQL("DELETE FROM Photo WHERE Id = ?", arrayOf<Any?>(item.id))
                        dropOwned(db, "Photo", item.id)
                    }
                    Kind.JournalPictures -> {
                        val exists = db.query("SELECT 1 FROM JournalEntry WHERE Id = ?", arrayOf<Any?>(item.id)).use { it.moveToFirst() }
                        if (!exists) continue
                        db.query("SELECT ImagePath FROM JournalPhoto WHERE EntryId = ?", arrayOf<Any?>(item.id)).use { c -> while (c.moveToNext()) files += c.getString(0) }
                        db.execSQL("DELETE FROM JournalPhoto WHERE EntryId = ?", arrayOf<Any?>(item.id))
                        db.execSQL("DELETE FROM JournalEntry WHERE Id = ?", arrayOf<Any?>(item.id))
                        dropOwned(db, "JournalEntry", item.id)
                    }
                    else -> continue
                }
                count++
            }
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
        // The rows first: a file that cannot go now is only a leftover, never a row pointing at nothing.
        // Every version of each picture goes with it (the original, the earlier edits), when no row names it any more.
        val referenced = referencedKeys(db)
        for (path in unusedVersions(files, { dir, prefix -> ProfileSlot.listStored(context, dir, prefix) }, referenced))
            runCatching { MediaFiles.delete(context, path) }
        return count
    }

    private const val EDIT_MARK = ".edit-"

    /**
     * The files to remove after rows were removed: each of [paths] and every version of its root (the original `root`,
     * its edits `root.edit-*`, as listed by [listStored] (folder, name prefix) → folder + name), minus those a row still
     * names ([referenced], keys of [pathKey]). Same rule as the PC's SlotSpace.UnusedVersions.
     */
    fun unusedVersions(paths: Collection<String>, listStored: (String, String) -> List<String>, referenced: Set<String>): List<String> {
        val result = ArrayList<String>()
        val seen = HashSet<String>()
        fun add(p: String) {
            val k = pathKey(p)
            if (k !in referenced && seen.add(k)) result += p
        }
        for (path in paths) {
            if (path.isEmpty()) continue
            add(path)
            val cut = maxOf(path.lastIndexOf('/'), path.lastIndexOf('\\')) + 1
            val dir = path.substring(0, cut)
            val name = path.substring(cut)
            val at = name.indexOf(EDIT_MARK, ignoreCase = true)
            val root = if (at >= 0) name.substring(0, at) else name
            if (root.isEmpty()) continue
            for (stored in listStored(dir, root)) {
                if (stored.length <= dir.length) continue
                val n = stored.substring(dir.length)
                if (n.equals(root, ignoreCase = true) || n.startsWith(root + EDIT_MARK, ignoreCase = true)) add(stored)
            }
        }
        return result
    }

    /** A path as compared between rows and stored files: forward slashes, no leading one, lower case. */
    fun pathKey(path: String): String = path.replace('\\', '/').trimStart('/').lowercase()

    // Every path a row of the slot still names (rows in the bin included: they come back with their files).
    private fun referencedKeys(db: SupportSQLiteDatabase): Set<String> {
        val keys = HashSet<String>()
        for ((table, column) in com.akashicrecords.sync.AkashicCatalog.fileColumns) {
            if (!hasTable(db, table)) continue
            runCatching {
                db.query("SELECT `$column` FROM `$table` WHERE `$column` IS NOT NULL AND `$column` <> ''").use { c ->
                    while (c.moveToNext()) keys += pathKey(c.getString(0))
                }
            }
        }
        return keys
    }

    // Observations (and their references) and calendar links of a removed item, as the screens do when one is deleted.
    private fun dropOwned(db: SupportSQLiteDatabase, kind: String, id: Int) {
        if (hasTable(db, "Observation")) {
            if (hasTable(db, "Reference"))
                db.execSQL("DELETE FROM Reference WHERE ObservationId IN (SELECT Id FROM Observation WHERE OwnerKind = ? AND OwnerId = ?)", arrayOf<Any?>(kind, id))
            db.execSQL("DELETE FROM Observation WHERE OwnerKind = ? AND OwnerId = ?", arrayOf<Any?>(kind, id))
        }
        if (hasTable(db, "CalendarEventLink"))
            db.execSQL("DELETE FROM CalendarEventLink WHERE Kind = ? AND PrimaryId = ?", arrayOf<Any?>(kind, id))
    }

    /** « Vider le cache »: the memory cache, and the copies left on disk of files the hub already holds. */
    fun clearCache(): Pair<Int, Long> {
        SlotObjects.clearMemory()
        return SlotObjects.removeLeftovers()
    }

    // ------------------------------------------------------------------ the store gone

    /** True once the hub said this slot's store was removed: the slot then stays on this phone only. */
    fun hubGone(context: Context): Boolean {
        val k = ProfileSlot.key() ?: return false
        if (!ProfileSlot.exists(context, k)) return false
        return db(context).query("SELECT v FROM slot_meta WHERE k = 'hub'").use { c -> c.moveToFirst() && c.getString(0) == "gone" }
    }

    /**
     * At entry, before anything of the slot is open (MainActivity): asks the hub whether the store is still there.
     * Removed (the other device's « Détruire »): this copy goes, the slot starts empty and remembers it ([hubGone]).
     * True when that happened. Not paired, unreachable, or already known: nothing happens. Opens the slot database
     * only in that case, or to read the mark.
     */
    fun checkStore(context: Context): Boolean {
        val k = ProfileSlot.key() ?: return false
        val client = SlotSync.pairedClient(context, k) ?: return false
        if (hubGone(context)) return false
        if (!client.isRemoved()) return false
        AkashicDatabase.closeSlot()
        wipeLocal(context, k.slotId)
        ProfileSlot.folder(context, k.slotId).mkdirs()
        db(context).execSQL("INSERT OR REPLACE INTO slot_meta(k, v) VALUES ('hub', 'gone')")
        return true
    }

    // ------------------------------------------------------------------ destroying

    /**
     * « Détruire »: the hub's store goes first (refused with a [HubException] when the hub cannot be reached, refuses,
     * or is not set up: nothing is touched then), then this slot's folder, database included. The caller then leaves
     * the slot (the process ends). With [box] (the compute box), what the store points to there goes before the store:
     * its style copies and the jobs and results of its requests ([ComputeBox.removeLeftovers]).
     */
    fun destroy(context: Context, client: CacheClient?, box: CacheClient? = null) {
        val k = ProfileSlot.key() ?: return
        if (!hubGone(context)) {
            if (client == null) throw HubException("Aucun serveur relié : rien n'a été effacé.")
            if (box != null) ComputeBox.removeLeftovers(client, box)
            client.removeStore()
        }
        SlotObjects.configure(context, null)
        SlotObjects.clearMemory()
        AkashicDatabase.closeSlot()
        wipeLocal(context, k.slotId)
    }

    /** Deletes a slot's folder (database, its journal, waiting files), small files overwritten first. True when nothing is left. */
    fun wipeLocal(context: Context, slotId: String): Boolean {
        val folder = ProfileSlot.folder(context, slotId)
        if (!folder.exists()) return true
        folder.walkTopDown().filter { it.isFile }.forEach { runCatching { scrub(it) } }
        folder.deleteRecursively()
        return !folder.exists()
    }

    private val random = SecureRandom()

    // Random bytes over a small file before it is deleted: its blocks would otherwise stay as they were.
    private fun scrub(f: File) {
        val length = f.length()
        if (length == 0L || length > 64L * 1024 * 1024) return
        RandomAccessFile(f, "rw").use { raf ->
            val block = ByteArray(64 * 1024)
            var done = 0L
            while (done < length) {
                random.nextBytes(block)
                val n = minOf(block.size.toLong(), length - done).toInt()
                raf.write(block, 0, n)
                done += n
            }
            raf.fd.sync()
        }
    }

    // ------------------------------------------------------------------ plumbing

    private fun hasTable(db: SupportSQLiteDatabase, table: String): Boolean =
        db.query("SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = ?", arrayOf<Any?>(table)).use { it.moveToFirst() }

    private fun day(date: String) = if (date.length >= 10) date.substring(0, 10) else date

    private fun firstLine(text: String): String {
        val line = text.lineSequence().map { it.trim() }.firstOrNull { it.isNotEmpty() }.orEmpty()
        return if (line.length > 60) line.substring(0, 60) + "…" else line
    }
}
