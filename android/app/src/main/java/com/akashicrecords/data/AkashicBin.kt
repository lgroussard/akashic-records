package com.akashicrecords.data

import android.content.Context
import androidx.sqlite.db.SupportSQLiteDatabase
import com.akashicrecords.media.MediaFiles
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter
import java.time.temporal.ChronoUnit

/**
 * « Corbeille Akashic »: deleted items wait here 30 days before they are removed for good. Same bin as the desktop's
 * (src/.../Persistence/AkashicBin.cs): change both together.
 *
 * An item in the bin is its own row with `DeletedAt` set (when it was deleted); every list of the app leaves such rows
 * out (the DAOs' queries). Nothing else changes: its children (a journal entry's photos and observations, a project's
 * tasks, a transition's steps, an artwork's evaluations...) and its files stay as they are, so restoring is emptying
 * `DeletedAt` and everything is back. The column travels like any other: put in the bin or restored on one device, the
 * same on every device; an edit made elsewhere at the same time wins (SyncValues.keepEditOutOfBin). Only [purge]
 * deletes rows and files (what the delete buttons used to do at once), and that delete travels as a delete.
 *
 * In a profile slot [AkashicDatabase.get] is the slot's database: the slot has its own bin.
 */
object AkashicBin {
    const val KEEP_DAYS = 30L

    /** The column that puts a row in the bin (the sync knows it as SyncValues.BIN_COLUMN). */
    const val COLUMN = "DeletedAt"

    /** The line under every question whose item goes to the bin (the desktop shows the same one). */
    const val BIN_LINE = "Direction la corbeille Akashic (récupérable 30 jours)."

    /** What the bin knows of one kind of item: its table, its French name, the SQL of its title and of a short line. */
    data class Kind(val table: String, val name: String, val titleSql: String, val detailSql: String)

    val KINDS = listOf(
        Kind("JournalEntry", "Entrée de journal", "CASE WHEN trim(Title) <> '' THEN Title ELSE 'Journal du ' || substr(EntryDate, 1, 10) END", "substr(Text, 1, 120)"),
        Kind("QuickNote", "Note rapide", "Text", "''"),
        Kind("CalendarEvent", "Événement", "Title", "substr(Date, 1, 10)"),
        Kind("Birthday", "Anniversaire", "Name", "printf('%02d/%02d', Day, Month)"),
        Kind("Recipe", "Recette", "Title", "Category"),
        Kind("Recueil", "Recueil", "Title", "Summary"),
        Kind("Poem", "Poème", "Title", "substr(Text, 1, 120)"),
        Kind("Artwork", "Œuvre", "Title", "''"),
        Kind("WatchlistItem", "À voir", "Title", "''"),
        Kind("Photo", "Photo", "CASE WHEN trim(Title) <> '' THEN Title ELSE ImagePath END", "COALESCE(substr(TakenDate, 1, 10), substr(ImportedAt, 1, 10), '')"),
        Kind("RefImage", "Image de référence", "CASE WHEN trim(Title) <> '' THEN Title ELSE ImagePath END", "Author"),
        Kind("PersonalProject", "Projet", "Title", "substr(Description, 1, 120)"),
        Kind("ProjectTask", "Tâche", "Text", "COALESCE((SELECT 'Projet « ' || p.Title || ' »' FROM PersonalProject p WHERE p.Id = ProjectId), '')"),
        Kind("Transition", "Transition", "Title", "substr(Description, 1, 120)"),
        Kind("TransitionStep", "Étape", "Text", "COALESCE((SELECT 'Transition « ' || t.Title || ' »' FROM `Transition` t WHERE t.Id = TransitionId), '')"),
        // Since v15: an album goes to the bin with its photos (the same stamp); the bin lists it as one item.
        Kind("PhotoAlbum", "Album photo", "Name", "(SELECT COUNT(*) FROM Photo p WHERE p.AlbumId = PhotoAlbum.Id AND p.DeletedAt = PhotoAlbum.DeletedAt) || ' photo(s)'"),
    )

    /** The tables carrying `DeletedAt` (the desktop's SchemaInitializer adds the same). */
    val TABLES: List<String> = KINDS.map { it.table }

    /** The tables given `DeletedAt` by the v13 migration (PhotoAlbum got it in v15). Written out, not taken from [KINDS]:
     * migrations never change, and a kind added later has no table at v13. */
    val V13_TABLES: List<String> = listOf(
        "JournalEntry", "QuickNote", "CalendarEvent", "Birthday", "Recipe", "Recueil", "Poem", "Artwork", "WatchlistItem",
        "Photo", "RefImage", "PersonalProject", "ProjectTask", "Transition", "TransitionStep",
    )

    /** The rows of a kind the bin shows on their own: a photo that went with its album (same stamp, album still in
     * the bin) is shown, restored and removed with the album. Same filter on the desktop. */
    private fun shown(table: String) =
        if (table == "Photo") " AND NOT EXISTS (SELECT 1 FROM PhotoAlbum a WHERE a.Id = Photo.AlbumId AND a.DeletedAt = Photo.DeletedAt)" else ""

    /** One item in the bin. [deletedAt] as stored ("yyyy-MM-ddTHH:mm:ss", local time). */
    data class Entry(val table: String, val id: Int, val kind: String, val title: String, val detail: String, val deletedAt: String) {
        val deletedTime: LocalDateTime? get() = parse(deletedAt)
        /** Whole days left before it goes for good (0 = today). */
        fun daysLeft(today: LocalDate = LocalDate.now()): Long =
            deletedTime?.toLocalDate()?.plusDays(KEEP_DAYS)?.let { ChronoUnit.DAYS.between(today, it).coerceAtLeast(0) } ?: 0
    }

    private val STAMP = DateTimeFormatter.ofPattern("yyyy-MM-dd'T'HH:mm:ss")

    /** The value written in `DeletedAt`: local time, the same text form as the desktop's, so texts sort as times do. */
    fun stamp(now: LocalDateTime = LocalDateTime.now()): String = now.format(STAMP)

    fun parse(text: String): LocalDateTime? = runCatching { LocalDateTime.parse(text.take(19), STAMP) }.getOrNull()

    private fun kindOf(table: String) = KINDS.firstOrNull { it.table == table } ?: error("« $table » ne va pas dans la corbeille Akashic.")

    private fun sql(db: AkashicDatabase): SupportSQLiteDatabase = db.openHelper.writableDatabase

    /** After a write here: the raw database goes around Room, whose invalidation tracker only looks when asked. Asked now,
     * so the sync sees the change at once (its 30 s loop runs only on a change) and open lists refresh. */
    private fun changed(db: AkashicDatabase) = db.invalidationTracker.refreshVersionsAsync()

    /** Puts an item in the bin. Its children and files stay as they are. */
    suspend fun put(db: AkashicDatabase, table: String, id: Int, now: LocalDateTime = LocalDateTime.now()) = withContext(Dispatchers.IO) {
        kindOf(table)
        put(sql(db), table, id, stamp(now))
        changed(db)
    }

    internal fun put(s: SupportSQLiteDatabase, table: String, id: Int, at: String) {
        s.beginTransaction()
        try {
            // An album takes its photos along, with the same stamp: restoring it brings back those, not the ones deleted before.
            if (table == "PhotoAlbum")
                s.execSQL(
                    "UPDATE Photo SET DeletedAt = ? WHERE AlbumId = ? AND DeletedAt IS NULL AND EXISTS (SELECT 1 FROM PhotoAlbum WHERE Id = ? AND DeletedAt IS NULL)",
                    arrayOf<Any?>(at, id, id),
                )
            s.execSQL("UPDATE `$table` SET DeletedAt = ? WHERE Id = ? AND DeletedAt IS NULL", arrayOf<Any?>(at, id))
            s.setTransactionSuccessful()
        } finally {
            s.endTransaction()
        }
    }

    /**
     * Takes an item out of the bin, with what goes with it. A task or a step comes back with its project or transition
     * when that is in the bin too. Returns a sentence for the user when it could not be done (another entry already holds
     * that day of the journal), null when done.
     */
    suspend fun restore(db: AkashicDatabase, table: String, id: Int): String? = withContext(Dispatchers.IO) {
        kindOf(table)
        restore(sql(db), table, id).also { if (it == null) changed(db) }
    }

    internal fun restore(s: SupportSQLiteDatabase, table: String, id: Int): String? {
        if (table == "JournalEntry" && s.query(
                "SELECT o.Id FROM JournalEntry o, JournalEntry b WHERE b.Id = ? AND o.Id <> b.Id AND o.DeletedAt IS NULL " +
                    "AND substr(o.EntryDate, 1, 10) = substr(b.EntryDate, 1, 10)", arrayOf<Any?>(id),
            ).use { it.moveToFirst() }
        ) return "Une autre entrée existe déjà pour ce jour-là dans le journal. Supprime-la d'abord (elle ira dans la corbeille), puis restaure celle-ci."
        s.beginTransaction()
        try {
            // An album: the photos that went with it (same stamp) come back too. A photo: its album too when that is in
            // the bin (or the photo would stay out of sight).
            if (table == "PhotoAlbum")
                s.execSQL("UPDATE Photo SET DeletedAt = NULL WHERE AlbumId = ? AND DeletedAt = (SELECT DeletedAt FROM PhotoAlbum WHERE Id = ?)", arrayOf<Any?>(id, id))
            if (table == "Photo")
                s.execSQL("UPDATE PhotoAlbum SET DeletedAt = NULL WHERE Id = (SELECT AlbumId FROM Photo WHERE Id = ?) AND DeletedAt IS NOT NULL", arrayOf<Any?>(id))
            s.execSQL("UPDATE `$table` SET DeletedAt = NULL WHERE Id = ?", arrayOf<Any?>(id))
            if (table == "ProjectTask")
                s.execSQL("UPDATE PersonalProject SET DeletedAt = NULL WHERE Id = (SELECT ProjectId FROM ProjectTask WHERE Id = ?)", arrayOf<Any?>(id))
            if (table == "TransitionStep")
                s.execSQL("UPDATE `Transition` SET DeletedAt = NULL WHERE Id = (SELECT TransitionId FROM TransitionStep WHERE Id = ?)", arrayOf<Any?>(id))
            s.setTransactionSuccessful()
        } finally {
            s.endTransaction()
        }
        return null
    }

    /** Everything in the bin, the latest deleted first. */
    suspend fun list(db: AkashicDatabase): List<Entry> = withContext(Dispatchers.IO) { list(sql(db)) }

    internal fun list(s: SupportSQLiteDatabase): List<Entry> {
        val out = mutableListOf<Entry>()
        for (k in KINDS) {
            s.query("SELECT Id, DeletedAt, COALESCE(${k.titleSql}, ''), COALESCE(${k.detailSql}, '') FROM `${k.table}` WHERE DeletedAt IS NOT NULL${shown(k.table)}").use { c ->
                while (c.moveToNext()) out += Entry(k.table, c.getInt(0), k.name, longDay(clean(c.getString(2))), clean(c.getString(3)), c.getString(1))
            }
        }
        return out.sortedWith(compareByDescending<Entry> { it.deletedAt }.thenBy { it.kind })
    }

    // « Journal du 2026-11-26 » (an untitled entry) reads « Journal du 26 novembre 2026 ».
    private fun longDay(title: String): String {
        if (!title.startsWith("Journal du ")) return title
        val day = runCatching { LocalDate.parse(title.removePrefix("Journal du ")) }.getOrNull() ?: return title
        return "Journal du " + day.format(DateTimeFormatter.ofPattern("d MMMM yyyy", java.util.Locale.FRENCH))
    }

    suspend fun count(db: AkashicDatabase): Int = withContext(Dispatchers.IO) {
        val s = sql(db)
        KINDS.sumOf { k -> s.query("SELECT COUNT(*) FROM `${k.table}` WHERE DeletedAt IS NOT NULL${shown(k.table)}").use { c -> if (c.moveToFirst()) c.getInt(0) else 0 } }
    }

    /** Removes for good what has been in the bin for [KEEP_DAYS] days. Returns how many items went. */
    suspend fun purgeExpired(context: Context, db: AkashicDatabase, now: LocalDateTime = LocalDateTime.now()): Int = withContext(Dispatchers.IO) {
        val files = mutableListOf<String>()
        val n = purgeExpired(sql(db), now, files)
        if (n > 0) changed(db)
        deleteFiles(context, files)
        n
    }

    internal fun purgeExpired(s: SupportSQLiteDatabase, now: LocalDateTime, files: MutableList<String>): Int {
        val limit = stamp(now.minusDays(KEEP_DAYS))
        val expired = mutableListOf<Pair<String, Int>>()
        for (k in KINDS)
            s.query("SELECT Id FROM `${k.table}` WHERE DeletedAt IS NOT NULL AND DeletedAt < ?", arrayOf<Any?>(limit)).use { c ->
                while (c.moveToNext()) expired += k.table to c.getInt(0)
            }
        expired.forEach { (table, id) -> purge(s, table, id, files) }
        return expired.size
    }

    /** « Vider la corbeille »: everything in it removed for good. Returns how many items went. */
    suspend fun empty(context: Context, db: AkashicDatabase): Int = withContext(Dispatchers.IO) {
        val s = sql(db)
        val all = list(s)
        val files = mutableListOf<String>()
        all.forEach { purge(s, it.table, it.id, files) }
        if (all.isNotEmpty()) changed(db)
        deleteFiles(context, files)
        all.size
    }

    /** « Supprimer définitivement »: one item removed for good (only an item in the bin; one in use is left alone). */
    suspend fun purge(context: Context, db: AkashicDatabase, table: String, id: Int) = withContext(Dispatchers.IO) {
        kindOf(table)
        val files = mutableListOf<String>()
        purge(sql(db), table, id, files)
        changed(db)
        deleteFiles(context, files)
    }

    /**
     * The rows of a final removal, with what the delete buttons used to remove along with the item: its children, its
     * observations (and their project references), the calendar links to it. The paths of its files are added to
     * [files], deleted once the rows are gone. Same steps as the desktop's AkashicBin.Purge.
     */
    internal fun purge(s: SupportSQLiteDatabase, table: String, id: Int, files: MutableList<String>) {
        val binned = s.query("SELECT DeletedAt FROM `$table` WHERE Id = ?", arrayOf<Any?>(id)).use { c -> c.moveToFirst() && !c.isNull(0) }
        if (!binned) return
        // An album: first the photos that went to the bin with it (each removed as a photo is, files included).
        if (table == "PhotoAlbum") {
            val withIt = s.query(
                "SELECT p.Id FROM Photo p, PhotoAlbum a WHERE a.Id = ? AND p.AlbumId = a.Id AND p.DeletedAt = a.DeletedAt", arrayOf<Any?>(id),
            ).use { c -> buildList { while (c.moveToNext()) add(c.getInt(0)) } }
            withIt.forEach { purge(s, "Photo", it, files) }
        }
        fun filesOf(q: String) = s.query(q, arrayOf<Any?>(id)).use { c -> while (c.moveToNext()) if (!c.isNull(0)) files += c.getString(0) }
        fun run(q: String) = s.execSQL(q, arrayOf<Any?>(id))
        fun observations(owner: String) {
            s.execSQL("DELETE FROM Reference WHERE ObservationId IN (SELECT Id FROM Observation WHERE OwnerKind = ? AND OwnerId = ?)", arrayOf<Any?>(owner, id))
            s.execSQL("DELETE FROM Observation WHERE OwnerKind = ? AND OwnerId = ?", arrayOf<Any?>(owner, id))
        }
        fun linksTo(kind: String) = s.execSQL("DELETE FROM CalendarEventLink WHERE Kind = ? AND PrimaryId = ?", arrayOf<Any?>(kind, id))
        s.beginTransaction()
        try {
            when (table) {
                "JournalEntry" -> {
                    filesOf("SELECT ImagePath FROM JournalPhoto WHERE EntryId = ?")
                    run("DELETE FROM JournalPhoto WHERE EntryId = ?")
                    observations("JournalEntry"); linksTo("JournalEntry")
                }
                "CalendarEvent" -> run("DELETE FROM CalendarEventLink WHERE OwnerType = 'Event' AND OwnerId = ?")
                "Birthday" -> run("DELETE FROM CalendarEventLink WHERE OwnerType = 'Birthday' AND OwnerId = ?")
                "Recipe" -> { filesOf("SELECT CoverImagePath FROM Recipe WHERE Id = ?"); observations("Recipe"); linksTo("Recipe") }
                // Its poems stay, without a collection.
                "Recueil" -> { run("UPDATE Poem SET RecueilId = NULL WHERE RecueilId = ?"); linksTo("Recueil") }
                "Poem" -> { filesOf("SELECT ImagePath FROM Poem WHERE Id = ?"); observations("Poem"); linksTo("Poem") }
                "Artwork" -> {
                    filesOf("SELECT CoverImagePath FROM Artwork WHERE Id = ?")
                    run("DELETE FROM ArtworkEvaluation WHERE ArtworkId = ?")
                    observations("Artwork"); linksTo("Artwork")
                }
                "WatchlistItem" -> filesOf("SELECT CoverImagePath FROM WatchlistItem WHERE Id = ?")
                "Photo" -> {
                    filesOf("SELECT ImagePath FROM Photo WHERE Id = ?")
                    run("UPDATE Photo SET VersionOfId = NULL WHERE VersionOfId = ?")
                    observations("Photo"); linksTo("Photo")
                }
                // Photos still in use (moved in after, or restored on their own) stay, without an album.
                "PhotoAlbum" -> run("UPDATE Photo SET AlbumId = NULL WHERE AlbumId = ?")
                "RefImage" -> { filesOf("SELECT ImagePath FROM RefImage WHERE Id = ?"); observations("RefImage"); linksTo("RefImage") }
                "PersonalProject" -> { run("DELETE FROM ProjectTask WHERE ProjectId = ?"); linksTo("PersonalProject") }
                "Transition" -> { run("DELETE FROM TransitionStep WHERE TransitionId = ?"); linksTo("Transition") }
            }
            run("DELETE FROM `$table` WHERE Id = ?")
            s.setTransactionSuccessful()
        } finally {
            s.endTransaction()
        }
    }

    private fun deleteFiles(context: Context, files: List<String>) {
        files.filter { it.isNotBlank() }.distinct().forEach { runCatching { MediaFiles.delete(context, it) } }
    }

    private fun clean(s: String): String {
        var line = s.replace("\r", "").split('\n').map { it.trim() }.firstOrNull { it.isNotEmpty() } ?: ""
        if (line.startsWith("[ ]") || line.startsWith("[x]", ignoreCase = true)) line = line.substring(3).trimStart()
        return if (line.length > 120) line.take(119) + "…" else line
    }
}
