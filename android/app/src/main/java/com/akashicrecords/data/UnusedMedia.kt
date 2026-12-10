package com.akashicrecords.data

import androidx.sqlite.db.SupportSQLiteDatabase

/**
 * Which picture files nothing uses any more (same rules as the desktop's UnusedMediaFiles.cs):
 *  - a picture and its versions (`<root>`, `<root>.edit-*`, media/ImageEdits) belong together: while any row names
 *    one of them (a row in the bin counts), none of them is deleted (the others are its history);
 *  - [purgeTargets]: what a removal for good deletes (AkashicBin): the item's files and every version of them;
 *  - [sweepTargets]: the Archives' files of this device whose photo was removed for good on another device (that
 *    removal arrives as a pulled delete): only files the sync knows (`sync_file`), older than an hour, and never when
 *    the database looks empty or when it would take most of the folder at once.
 */
object UnusedMedia {
    private const val MARK = ".edit-"

    /** The minimum age of a file the sweep removes: an import, an edit or a download under way is never touched. */
    const val MIN_AGE_MS = 60L * 60 * 1000

    fun key(path: String): String = path.replace('\\', '/').trimStart('/').lowercase()

    /** "media\archive\abc.jpg.edit-1a2b3c4d.jpg" → "media/archive/abc.jpg": the key every version of a picture shares. */
    fun rootKey(path: String): String {
        val k = key(path)
        val cut = k.lastIndexOf('/') + 1
        val name = k.substring(cut)
        val i = name.indexOf(MARK)
        return k.substring(0, cut) + if (i >= 0) name.substring(0, i) else name
    }

    /** The roots of every file a row of [columns] names, rows in the bin included. Tables or columns absent are skipped. */
    fun usedRoots(s: SupportSQLiteDatabase, columns: List<Pair<String, String>>): Set<String> {
        val roots = HashSet<String>()
        for ((table, column) in columns.distinct()) {
            val exists = runCatching {
                s.query("SELECT COUNT(*) FROM pragma_table_info(?) WHERE name = ?", arrayOf<Any?>(table, column))
                    .use { c -> c.moveToFirst() && c.getLong(0) > 0 }
            }.getOrDefault(false)
            if (!exists) continue
            s.query("SELECT `$column` FROM `$table` WHERE `$column` IS NOT NULL AND `$column` <> ''").use { c ->
                while (c.moveToNext()) roots.add(rootKey(c.getString(0)))
            }
        }
        return roots
    }

    /**
     * After a removal for good: [files] (as the rows named them) and the other versions of each ([near] lists the file
     * names of a folder, given as stored: "media\archive\"), minus every picture some row still uses. Relative paths.
     */
    fun purgeTargets(files: List<String>, usedRoots: Set<String>, near: (String) -> List<String>): List<String> {
        val out = LinkedHashMap<String, String>()
        for (f in files.filter { it.isNotBlank() }) {
            val root = rootKey(f)
            if (root in usedRoots) continue
            out.putIfAbsent(key(f), f)
            val dir = f.substring(0, maxOf(f.lastIndexOf('\\'), f.lastIndexOf('/')) + 1)
            for (name in near(dir)) {
                val rel = dir + name
                if (rootKey(rel) == root) out.putIfAbsent(key(rel), rel)
            }
        }
        return out.values.toList()
    }

    /**
     * The files of [folder] (relative, "media/archive/") to remove on this device: listed by the sync, named by no row
     * (nor any version of theirs), at least [MIN_AGE_MS] old. [files] = name and last-modified time of each file there.
     * Nothing when the Photo table is empty (a database being restored or imported) or when more than 20 files and
     * more than half the folder would go at once (left for a person to look at, never guessed).
     */
    fun sweepTargets(
        s: SupportSQLiteDatabase, columns: List<Pair<String, String>>, folder: String, files: List<Pair<String, Long>>, nowMs: Long,
    ): List<String> {
        if (files.isEmpty()) return emptyList()
        val photos = runCatching { s.query("SELECT COUNT(*) FROM Photo").use { c -> if (c.moveToFirst()) c.getLong(0) else 0L } }.getOrDefault(0L)
        if (photos == 0L) return emptyList()
        val listed = runCatching {
            s.query("SELECT Path FROM sync_file").use { c -> buildSet { while (c.moveToNext()) add(key(c.getString(0))) } }
        }.getOrNull() ?: return emptyList()
        val used = usedRoots(s, columns)
        val dir = key(folder).trimEnd('/') + "/"
        val gone = files.filter { (name, modified) ->
            name.isNotBlank() && !name.startsWith(".") && !name.endsWith(".part", true) && !name.endsWith(".tmp", true) &&
                nowMs - modified >= MIN_AGE_MS && key(dir + name) in listed && rootKey(dir + name) !in used
        }.map { it.first }
        if (gone.size > 20 && gone.size * 2 > files.size) return emptyList()
        return gone
    }
}
