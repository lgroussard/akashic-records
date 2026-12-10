package com.akashicrecords.sync

import android.os.SystemClock
import androidx.sqlite.db.SupportSQLiteDatabase
import java.io.File
import java.io.InputStream
import java.security.MessageDigest

class FileSyncReport {
    var uploaded = 0
    var downloaded = 0
    var downloadedMusic = 0
    var missing = 0  // listed, wanted, asked for at this run and answered « not found »
    var missingOnHub = 0 // listed, wanted, but the hub does not hold the content: not « à recevoir », not asked for each run
    var resent = 0   // files of this phone sent again because the hub had lost them
    var toSend = 0   // left for the next run (time budget reached)
    var toFetch = 0
    var toSendMusic = 0 // of those, music tracks (« Musique : 12 fichiers à envoyer »)
    var toFetchMusic = 0
    var failed = 0   // could not be written here (see lastFailure); the others still move
    var lastFailure: String? = null
    var listed = 0   // files of this phone newly listed (their content already on the hub)

    /** « 3 fichiers manquent sur le serveur » for the settings, null when none (same words as the desktop). */
    val missingLine: String?
        get() = when (missingOnHub) {
            0 -> null
            1 -> "1 fichier manque sur le serveur : il reviendra si un autre appareil l'a encore."
            else -> "$missingOnHub fichiers manquent sur le serveur : ils reviendront si un autre appareil les a encore."
        }
}

/**
 * The files the rows point at (covers, photos, tickets, books, music). Same method as the desktop's
 * src/AkashicRecords.Sync/FileSync.cs (see there for the reasoning), kept in step with it by hand:
 *
 *  - `sync_file` lists, for each path, the SHA-256 and size of its content; it is an ordinary synchronised
 *    table (entity type "MediaFile");
 *  - before the rows are synchronised, every file present here and not listed yet is hashed, its content sent
 *    to the hub, and listed;
 *  - after, the listed files missing here and wanted here are fetched from the hub.
 *
 * Paths are relative to the app's files folder, in the same form as on the PC ("media\covers\x.jpg",
 * "books\x.epub", "references/x.jpg"). Music is apart on two counts: its files live in the phone's shared Music
 * folder (through [music]), and the phone only fetches the tracks chosen for it (`sync_keep`). A track whose
 * file was here and has been removed is remembered as "not kept here" instead of being fetched again.
 *
 * Each call works for a limited time ([budgetMs]) and picks up where it stopped at the next one.
 * A file is never deleted nor overwritten by this.
 */
class FileSync(
    private val db: SupportSQLiteDatabase,
    private val baseDir: File,
    private val cacheDir: File,
    private val hub: HubClient,
    private val columns: List<Pair<String, String>>,
    private val music: MusicFiles?,
    private val budgetMs: Long = 25_000,
    private val nowMs: () -> Long = System::currentTimeMillis,
) {
    private fun file(normalized: String) = File(baseDir, normalized)

    private class Candidate(val path: String, val size: Long, val modified: Long, val open: () -> InputStream)

    /** Hashes, sends and lists the files that are here. Run BEFORE the row engine. */
    fun publish(report: FileSyncReport) {
        val start = SystemClock.elapsedRealtime()
        val resend = auditSent()
        val done = db.query("SELECT l.path FROM sync_file_local l JOIN sync_file f ON f.Path = l.path WHERE l.uploaded = 1")
            .use { c -> buildSet { while (c.moveToNext()) add(c.getString(0)) } }

        val todo = ArrayList<Candidate>()
        for (path in referencedPaths()) {
            if (path in done || isMusic(path)) continue
            val f = file(path)
            if (f.isFile) todo += Candidate(path, f.length(), f.lastModified()) { f.inputStream() }
        }
        // Then this phone's music, when the network allows it (never on mobile data).
        if (music != null && music.allowedNow) {
            for (m in music.local()) if (m.path !in done) todo += Candidate(m.path, m.size, m.modified) { music.open(m) }
        }

        var handled = 0
        for ((i, c) in todo.withIndex()) {
            // At least one file per call, whatever the budget: a run always moves forward.
            if (handled++ > 0 && SystemClock.elapsedRealtime() - start > budgetMs) {
                report.toSend = todo.size - i
                report.toSendMusic = todo.drop(i).count { isMusic(it.path) }
                return
            }
            try {
                publishOne(c, resend, report)
            } catch (e: HubException) {
                if (e.status == 401) throw e // this phone is no longer paired: stop here
                report.failed++
                report.lastFailure = "${c.path} : ${e.message}"
                if (e.offline && runCatching { hub.health() }.isFailure) return // the hub is gone: the rest waits too
            } catch (e: Exception) {
                // One file that cannot be read or sent must not stop the others, nor the rows (same as the desktop).
                report.failed++
                report.lastFailure = "${c.path} : ${e.message ?: e.javaClass.simpleName}"
            }
        }
    }

    private fun publishOne(c: Candidate, resend: Set<String>, report: FileSyncReport) {
        var hash: String? = null
        var uploaded = false
        db.query("SELECT hash, uploaded FROM sync_file_local WHERE path = ? AND size = ? AND modified = ?", arrayOf<Any?>(c.path, c.size, c.modified)).use { cur ->
            if (cur.moveToFirst()) {
                hash = cur.getString(0)
                uploaded = cur.getLong(1) != 0L
            }
        }
        val known = hash ?: sha256(c.open).also {
            db.execSQL("INSERT OR REPLACE INTO sync_file_local(path, size, modified, hash, uploaded) VALUES (?, ?, ?, ?, 0)", arrayOf<Any?>(c.path, c.size, c.modified, it))
            uploaded = false
        }
        if (!uploaded) {
            // The content first, the listing after: a device that sees the listing can fetch at once.
            if (!hub.hasFile(known)) {
                hub.uploadStream(c.size, known, c.open)
                report.uploaded++
                if (known.lowercase() in resend) report.resent++
            }
            db.execSQL("UPDATE sync_file_local SET uploaded = 1 WHERE path = ?", arrayOf<Any?>(c.path))
        }
        // Listed once, unless the catalogue already lists that path (the PC may spell its case differently).
        val listed = db.query("SELECT COUNT(*) FROM sync_file WHERE lower(Path) = ?", arrayOf<Any?>(c.path.lowercase())).use { cur -> cur.moveToFirst() && cur.getLong(0) > 0 }
        if (!listed) { db.execSQL("INSERT OR IGNORE INTO sync_file(Path, Hash, Size) VALUES (?, ?, ?)", arrayOf<Any?>(c.path, known, c.size)); report.listed++ }
    }

    private fun state(key: String): String? =
        db.query("SELECT value FROM sync_state WHERE key = ?", arrayOf<Any?>(key)).use { c -> if (c.moveToFirst()) c.getString(0) else null }

    /**
     * Once a day, the files this phone sent (or received) are checked against the hub, in one question: a content the
     * hub no longer holds is marked « not sent » here, so this run sends it again. Nothing happens with a hub too old
     * to answer. Same as the desktop's FileSync.AuditSentAsync. Returns the contents found lost.
     */
    private fun auditSent(): Set<String> {
        val now = nowMs()
        val last = state("files_audit_at")?.toLongOrNull()
        if (last != null && now - last * 1000 < MISSING_RETRY_MS) return emptySet()
        val hashes = db.query("SELECT DISTINCT hash FROM sync_file_local WHERE uploaded = 1").use { c -> buildSet { while (c.moveToNext()) add(c.getString(0).lowercase()) } }
        val lost = if (hashes.isEmpty()) emptySet() else hub.missingFiles(hashes).orEmpty()
        for (h in lost) db.execSQL("UPDATE sync_file_local SET uploaded = 0 WHERE lower(hash) = ?", arrayOf<Any?>(h))
        db.execSQL(
            "INSERT INTO sync_state(key, value) VALUES ('files_audit_at', ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            arrayOf<Any?>((now / 1000).toString()),
        )
        return lost
    }

    /** Fetches the listed files that are missing here and wanted here. Run AFTER the row engine. */
    fun fetch(report: FileSyncReport) {
        val start = SystemClock.elapsedRealtime()
        class Listed(val path: String, val hash: String, val wasHere: Boolean, val keep: Long?)

        applyKeptLists(db)
        // Paths are compared in Kotlin: SQLite's lower() only folds ASCII, "É" would never match its key.
        val wasHere = db.query("SELECT path FROM sync_file_local").use { c -> buildSet { while (c.moveToNext()) add(MusicFiles.key(c.getString(0))) } }
        val keeps = db.query("SELECT path, keep FROM sync_keep").use { c -> buildMap { while (c.moveToNext()) put(c.getString(0), c.getLong(1)) } }
        val listed = db.query("SELECT Path, Hash FROM sync_file ORDER BY Path").use { c ->
            buildList {
                while (c.moveToNext()) {
                    val key = MusicFiles.key(c.getString(0))
                    add(Listed(c.getString(0), c.getString(1), key in wasHere, keeps[key]))
                }
            }
        }
        val musicHere = music?.local()?.map { MusicFiles.key(it.path) }?.toSet() ?: emptySet()
        val musicAllowed = music != null && music.allowedNow

        // Only files a row here still points to (rows in the bin included: a restore needs its file). A file whose
        // row was purged for good stays listed on the hub but is not fetched back.
        val referenced = referencedPaths().map { it.lowercase() }.toHashSet()
        val wanted = ArrayList<Listed>()
        for (l in listed) {
            val path = normalize(l.path) ?: continue
            if (l.hash.length != 64 || !l.hash.all { it.isDigit() || it.lowercaseChar() in 'a'..'f' }) continue // not something to write to disk
            if (!isMusic(path) && path.lowercase() !in referenced) continue
            if (isMusic(path)) {
                if (music == null || MusicFiles.key(path) in musicHere) continue
                if (l.keep == 0L) continue
                if (l.wasHere && l.keep != 1L) {
                    // It was here and is gone: removed from this phone on purpose. Remembered, not undone
                    // (unless it is explicitly asked for again: keep = 1).
                    db.execSQL("INSERT INTO sync_keep(path, keep) VALUES (?, 0) ON CONFLICT(path) DO UPDATE SET keep = 0", arrayOf<Any?>(MusicFiles.key(path)))
                    continue
                }
                if (l.keep != 1L) continue // the phone only holds the tracks chosen for it
                if (!musicAllowed) {
                    report.toFetch++
                    report.toFetchMusic++
                    continue
                }
            } else if (file(path).exists()) {
                continue
            } else if (isOnDemand(path) && l.keep != 1L) {
                continue // an Archives photo: seen from the hub, fetched only when kept here
            }
            wanted += Listed(path, l.hash.lowercase(), l.wasHere, l.keep)
        }

        // Files the hub does not hold: not « à recevoir », not asked for at each run (see [planMissing]).
        val nowSec = nowMs() / 1000
        val marks = db.query("SELECT path, hash, checked_at FROM sync_file_missing").use { c ->
            buildMap { while (c.moveToNext()) put(c.getString(0), c.getString(1) to c.getLong(2)) }
        }
        val lacking = if (wanted.isEmpty()) emptySet() else hub.missingFiles(wanted.map { it.hash }.distinct())
        val plan = planMissing(wanted.map { it.path to it.hash }, marks, lacking, nowSec)
        for (p in plan.unmark) db.execSQL("DELETE FROM sync_file_missing WHERE path = ?", arrayOf<Any?>(p))
        fun mark(path: String, hash: String) = db.execSQL(
            "INSERT INTO sync_file_missing(path, hash, checked_at) VALUES (?, ?, ?) ON CONFLICT(path) DO UPDATE SET hash = excluded.hash, checked_at = excluded.checked_at",
            arrayOf<Any?>(path, hash, nowSec),
        )
        for ((p, h) in plan.mark) mark(p, h)
        report.missingOnHub += plan.skip.size
        // A file that failed lately goes after the others (fetchOrder): one that fails slowly every time no longer eats
        // the time budget of the ones after it.
        fun key(p: String) = baseDir.path + "|" + p
        val byPath = wanted.filter { it.path !in plan.skip }.associateBy { it.path }
        val failed = byPath.keys.mapNotNull { p -> failedUntil[key(p)]?.let { p to it } }.toMap()
        val asked = fetchOrder(byPath.keys.toList(), failed, nowMs()).map { byPath.getValue(it) }

        for ((i, w) in asked.withIndex()) {
            if (i > 0 && SystemClock.elapsedRealtime() - start > budgetMs) {
                report.toFetch += asked.size - i
                report.toFetchMusic += asked.drop(i).count { isMusic(it.path) }
                return
            }
            try {
            if (isMusic(w.path)) {
                val temp = File(cacheDir, "sync-music-${w.hash}.part")
                try {
                    if (!hub.downloadFile(w.hash, temp)) {
                        mark(w.path, w.hash); report.missing++; report.missingOnHub++
                        continue
                    }
                    music!!.save(w.path, temp)
                    db.execSQL("INSERT OR REPLACE INTO sync_file_local(path, size, modified, hash, uploaded) VALUES (?, ?, 0, ?, 1)", arrayOf<Any?>(w.path, temp.length(), w.hash))
                    report.downloaded++
                    report.downloadedMusic++
                    failedUntil.remove(key(w.path))
                    db.execSQL("DELETE FROM sync_file_missing WHERE path = ?", arrayOf<Any?>(w.path))
                } finally {
                    temp.delete()
                }
            } else {
                val target = file(w.path)
                makeFolders(target.parentFile)
                if (hub.downloadFile(w.hash, target)) {
                    db.execSQL(
                        "INSERT OR REPLACE INTO sync_file_local(path, size, modified, hash, uploaded) VALUES (?, ?, ?, ?, 1)",
                        arrayOf<Any?>(w.path, target.length(), target.lastModified(), w.hash),
                    )
                    report.downloaded++
                    failedUntil.remove(key(w.path))
                    db.execSQL("DELETE FROM sync_file_missing WHERE path = ?", arrayOf<Any?>(w.path))
                } else {
                    // Not on the hub: said in the settings, asked for again later (see [planMissing]).
                    mark(w.path, w.hash); report.missing++; report.missingOnHub++
                }
            }
            } catch (e: HubException) {
                if (e.status == 401) throw e // this phone is no longer paired: stop here
                failedUntil[key(w.path)] = nowMs() + FAILED_RETRY_MS // after the others next time (fetchOrder)
                report.failed++
                report.lastFailure = "${w.path} : ${e.message}"
            } catch (e: Exception) {
                // One file that cannot be written here must not stop the others, nor the rows of this sync; it waits
                // after them next time (fetchOrder).
                failedUntil[key(w.path)] = nowMs() + FAILED_RETRY_MS
                report.failed++
                report.lastFailure = "${w.path} : ${e.message ?: e.javaClass.simpleName}"
            }
        }
    }

    /**
     * Creates the folders of a file to write. A plain file where a folder must be is moved aside first: an early
     * import of the PC's data left an empty file named "media/archive" on phones, and every picture of that
     * folder then failed ("Not a directory"). An empty one is just removed.
     */
    private fun makeFolders(dir: File?) {
        if (dir == null) return
        var cur: File? = dir
        val chain = ArrayList<File>()
        while (cur != null && cur != baseDir && cur.path.startsWith(baseDir.path)) { chain.add(0, cur); cur = cur.parentFile }
        for (d in chain) {
            if (d.isFile) {
                if (d.length() == 0L) d.delete() else d.renameTo(File(d.path + ".ancien"))
            }
            if (!d.exists()) d.mkdirs()
        }
    }

    private fun referencedPaths(): List<String> {
        val paths = sortedSetOf<String>()
        for ((table, column) in columns) {
            val exists = db.query("SELECT COUNT(*) FROM pragma_table_info(?) WHERE name = ?", arrayOf<Any?>(table, column)).use { c -> c.moveToFirst() && c.getLong(0) > 0 }
            if (!exists) continue
            db.query("SELECT DISTINCT `$column` FROM `$table` WHERE `$column` IS NOT NULL AND `$column` <> ''").use { c ->
                while (c.moveToNext()) normalize(c.getString(0))?.let(paths::add)
            }
        }
        return paths.toList()
    }

    private fun sha256(open: () -> InputStream): String {
        val sha = MessageDigest.getInstance("SHA-256")
        open().use { input ->
            val buffer = ByteArray(81920)
            while (true) {
                val n = input.read(buffer)
                if (n < 0) break
                sha.update(buffer, 0, n)
            }
        }
        return sha.digest().joinToString("") { "%02x".format(it) }
    }

    companion object {
        /** The index of files, synchronised with the rest (added to the engine's tables). */
        val indexTable = SyncTable("MediaFile", "sync_file", matchColumns = listOf("Path"))

        /** Only these top folders hold synchronised files. */
        private val roots = listOf("media/", "books/", "references/", "music/")

        /** How often a file the hub does not hold is asked for again by download when the hub is too old to say which
         * contents it holds, and how often this phone checks that the hub still holds what it sent (the desktop's
         * FileSync.MissingRetry). */
        const val MISSING_RETRY_MS = 24 * 3_600_000L

        /** How long a file that could not be fetched waits at the back of the queue (see [fetchOrder]). */
        const val FAILED_RETRY_MS = 10 * 60_000L

        /** Files that failed to come in (folder|path → until when they wait at the back, ms). In memory: a restart gives
         * every file its normal place again. */
        private val failedUntil = java.util.concurrent.ConcurrentHashMap<String, Long>()

        /**
         * The order files are fetched in: pictures and books before music, and a file that failed lately (a time out,
         * a folder that cannot be written) after everything else, until [failed] says it may take its place again. A
         * file that fails every time (slowly, eating the time budget) then no longer holds back the ones after it. Same
         * as the desktop's FileSync.FetchOrder.
         */
        fun fetchOrder(paths: List<String>, failed: Map<String, Long>, nowMs: Long): List<String> =
            paths.withIndex().sortedWith(
                compareBy<IndexedValue<String>>(
                    { (failed[it.value] ?: 0L) > nowMs },
                    { failed[it.value]?.takeIf { until -> until > nowMs } ?: Long.MIN_VALUE },
                    { isMusic(it.value) },
                    { it.index },
                ),
            ).map { it.value }

        /** What [planMissing] decides: the wanted files not asked for at this run ([skip]), the marks to drop and
         * the marks to write (path to hash). */
        class MissingPlan(val skip: Set<String>, val unmark: Set<String>, val mark: Map<String, String>)

        /**
         * Files the hub does not hold (a device listed them and never sent the content, or the server lost it) are not
         * counted as « à recevoir » and not asked for at each run, which would keep the count up forever. [lacking] is
         * the hub's answer to « which of these do you lack? » (null: a hub too old to answer, then a marked file is
         * asked for again once a day). A mark whose listing changed (another content) or that is no longer wanted goes:
         * a new content is asked for at once. [marks]: path to (hash, checked at, Unix seconds). Same rules as the
         * desktop's FileSync.FetchAsync.
         */
        fun planMissing(wanted: List<Pair<String, String>>, marks: Map<String, Pair<String, Long>>, lacking: Set<String>?, nowSec: Long): MissingPlan {
            val stillMarked = wanted.filter { (p, h) -> marks[p]?.first == h }.map { it.first }.toSet()
            val skip = HashSet<String>()
            val mark = HashMap<String, String>()
            for ((p, h) in wanted) {
                val marked = p in stillMarked
                val lacks = if (lacking != null) h in lacking else marked && nowSec - marks.getValue(p).second < MISSING_RETRY_MS / 1000
                if (!lacks) continue
                skip += p
                if (!marked) mark[p] = h
            }
            return MissingPlan(skip, marks.keys - stillMarked, mark)
        }

        /** Creates `sync_file` and this phone's own tables. Call before the row engine loads its tables. */
        fun ensureSchema(db: SupportSQLiteDatabase) {
            db.execSQL("CREATE TABLE IF NOT EXISTS sync_file(Id INTEGER PRIMARY KEY AUTOINCREMENT, Path TEXT NOT NULL UNIQUE, Hash TEXT NOT NULL, Size INTEGER NOT NULL)")
            // This phone only: listed files the hub said it does not hold (checked_at: Unix seconds, UTC).
            db.execSQL("CREATE TABLE IF NOT EXISTS sync_file_missing(path TEXT PRIMARY KEY, hash TEXT NOT NULL, checked_at INTEGER NOT NULL)")
            db.execSQL("CREATE TABLE IF NOT EXISTS sync_state(key TEXT PRIMARY KEY, value TEXT NOT NULL)")
            db.execSQL(
                "CREATE TABLE IF NOT EXISTS sync_file_local(path TEXT PRIMARY KEY, size INTEGER NOT NULL, modified INTEGER NOT NULL, " +
                    "hash TEXT NOT NULL, uploaded INTEGER NOT NULL DEFAULT 0)",
            )
            // This phone only: music wanted here (1) or not (0), by catalogue key (lower case, forward slashes).
            db.execSQL("CREATE TABLE IF NOT EXISTS sync_keep(path TEXT PRIMARY KEY, keep INTEGER NOT NULL)")
            // This phone only: whole lists kept here (kind "album": name = the album; kind "mood": name = the
            // ambiance's Id). Their tracks, present and future, are wanted here unless one was removed by hand.
            db.execSQL("CREATE TABLE IF NOT EXISTS sync_keep_list(kind TEXT NOT NULL, name TEXT NOT NULL, PRIMARY KEY(kind, name))")
        }

        /** "media\covers\x.jpg" -> "media/covers/x.jpg"; null for anything that is not a plain path under one of
         * the synchronised folders. */
        fun normalize(path: String?): String? {
            if (path.isNullOrBlank()) return null
            val clean = path.replace('\\', '/').trimStart('/')
            if (clean.split('/').any { it.isEmpty() || it == "." || it == ".." }) return null
            return if (roots.any { clean.startsWith(it, ignoreCase = true) }) clean else null
        }

        fun isMusic(normalized: String) = normalized.startsWith("music/", ignoreCase = true)

        /** The Archives' photos: like the music, shown from the hub and only stored here when kept ("Garder"). */
        fun isOnDemand(normalized: String) = normalized.startsWith("media/archive/", ignoreCase = true)

        fun setKeepList(db: SupportSQLiteDatabase, kind: String, name: String, keep: Boolean) {
            ensureSchema(db)
            if (keep) db.execSQL("INSERT OR IGNORE INTO sync_keep_list(kind, name) VALUES (?, ?)", arrayOf<Any?>(kind, name))
            else db.execSQL("DELETE FROM sync_keep_list WHERE kind = ? AND name = ?", arrayOf<Any?>(kind, name))
        }

        fun keptLists(db: SupportSQLiteDatabase, kind: String): Set<String> {
            ensureSchema(db)
            return db.query("SELECT name FROM sync_keep_list WHERE kind = ?", arrayOf<Any?>(kind)).use { c -> buildSet { while (c.moveToNext()) add(c.getString(0)) } }
        }

        /** The tracks of the kept lists that this phone has no choice for yet become wanted here: that is how a
         * title added to a kept album or ambiance (on any device) arrives by itself. A track removed by hand
         * (keep = 0) stays removed. */
        fun applyKeptLists(db: SupportSQLiteDatabase) {
            ensureSchema(db)
            val paths = runCatching {
                db.query(
                    "SELECT FilePath FROM MusicTrack WHERE Album IN (SELECT name FROM sync_keep_list WHERE kind = 'album') " +
                        "OR Id IN (SELECT TrackId FROM TrackMood WHERE CAST(MoodId AS TEXT) IN (SELECT name FROM sync_keep_list WHERE kind = 'mood'))",
                ).use { c -> buildList { while (c.moveToNext()) add(c.getString(0)) } }
            }.getOrDefault(emptyList()) + runCatching {
                // Photo albums kept here, by name (album ids differ from one device to the other).
                db.query(
                    "SELECT ImagePath FROM Photo WHERE AlbumId IN (SELECT Id FROM PhotoAlbum WHERE Name IN (SELECT name FROM sync_keep_list WHERE kind = 'photoalbum'))",
                ).use { c -> buildList { while (c.moveToNext()) add(c.getString(0)) } }
            }.getOrDefault(emptyList())
            for (p in paths) db.execSQL("INSERT OR IGNORE INTO sync_keep(path, keep) VALUES (?, 1)", arrayOf<Any?>(MusicFiles.key(p)))
        }

        /** The phone's choice for a track: keep its file here, or not. */
        fun setKeep(db: SupportSQLiteDatabase, path: String, keep: Boolean) {
            ensureSchema(db)
            db.execSQL(
                "INSERT INTO sync_keep(path, keep) VALUES (?, ?) ON CONFLICT(path) DO UPDATE SET keep = excluded.keep",
                arrayOf<Any?>(MusicFiles.key(path), if (keep) 1 else 0),
            )
        }
    }
}
