package com.akashicrecords.data

import com.akashicrecords.sync.JvmDb
import com.akashicrecords.sync.SyncValues
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.LocalDateTime

/**
 * The « Corbeille Akashic » on the phone: the SQL of data/AkashicBin.kt on a real SQLite (the tables reduced to the
 * columns it reads), and the sync rule « an edit beats the bin » (SyncValues.merge). Same cases as the desktop's
 * Storage smoke test and the sync smoke test's scenario 21.
 */
class AkashicBinTest {
    private val jvm = JvmDb()
    private val s = jvm.db
    private val now = LocalDateTime.of(2026, 12, 3, 10, 0, 0)

    init {
        listOf(
            "JournalEntry (Id INTEGER PRIMARY KEY, Title TEXT NOT NULL DEFAULT '', EntryDate TEXT NOT NULL, Text TEXT NOT NULL DEFAULT '', Tags TEXT NOT NULL DEFAULT '', DeletedAt TEXT)",
            "QuickNote (Id INTEGER PRIMARY KEY, Text TEXT NOT NULL DEFAULT '', DeletedAt TEXT)",
            "CalendarEvent (Id INTEGER PRIMARY KEY, Title TEXT NOT NULL DEFAULT '', Kind INTEGER NOT NULL DEFAULT 0, Date TEXT NOT NULL DEFAULT '', CreatedAt TEXT NOT NULL DEFAULT '', DeletedAt TEXT)",
            "Birthday (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL DEFAULT '', Day INTEGER NOT NULL DEFAULT 1, Month INTEGER NOT NULL DEFAULT 1, DeletedAt TEXT)",
            "Recipe (Id INTEGER PRIMARY KEY, Title TEXT NOT NULL DEFAULT '', Category TEXT, CoverImagePath TEXT, DeletedAt TEXT)",
            "Recueil (Id INTEGER PRIMARY KEY, Title TEXT NOT NULL DEFAULT '', Summary TEXT, DeletedAt TEXT)",
            "Poem (Id INTEGER PRIMARY KEY, Title TEXT NOT NULL DEFAULT '', Text TEXT NOT NULL DEFAULT '', ImagePath TEXT, RecueilId INTEGER, DeletedAt TEXT)",
            "Artwork (Id INTEGER PRIMARY KEY, Title TEXT NOT NULL DEFAULT '', Category INTEGER NOT NULL DEFAULT 0, Tier INTEGER NOT NULL DEFAULT 0, CreatedAt TEXT NOT NULL DEFAULT '', CoverImagePath TEXT, DeletedAt TEXT)",
            "WatchlistItem (Id INTEGER PRIMARY KEY, Title TEXT NOT NULL DEFAULT '', CoverImagePath TEXT, DeletedAt TEXT)",
            "Photo (Id INTEGER PRIMARY KEY, Title TEXT NOT NULL DEFAULT '', ImagePath TEXT NOT NULL DEFAULT '', TakenDate TEXT, ImportedAt TEXT, AlbumId INTEGER, VersionOfId INTEGER, DeletedAt TEXT)",
            "PhotoAlbum (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL, CreatedAt TEXT NOT NULL DEFAULT '', DeletedAt TEXT, HiddenAt TEXT)",
            "RefImage (Id INTEGER PRIMARY KEY, Title TEXT NOT NULL DEFAULT '', ImagePath TEXT NOT NULL DEFAULT '', Author TEXT, DeletedAt TEXT)",
            "PersonalProject (Id INTEGER PRIMARY KEY, Title TEXT NOT NULL DEFAULT '', Description TEXT, DeletedAt TEXT)",
            "ProjectTask (Id INTEGER PRIMARY KEY, ProjectId INTEGER NOT NULL, StageId INTEGER, Text TEXT NOT NULL DEFAULT '', DeletedAt TEXT)",
            "`Transition` (Id INTEGER PRIMARY KEY, Title TEXT NOT NULL DEFAULT '', Description TEXT, DeletedAt TEXT)",
            "TransitionStep (Id INTEGER PRIMARY KEY, TransitionId INTEGER NOT NULL, Text TEXT NOT NULL DEFAULT '', DeletedAt TEXT)",
            "JournalPhoto (Id INTEGER PRIMARY KEY, EntryId INTEGER NOT NULL, ImagePath TEXT NOT NULL, DeletedAt TEXT)",
            "Observation (Id INTEGER PRIMARY KEY, ArtworkId INTEGER NOT NULL DEFAULT 0, Subject TEXT NOT NULL DEFAULT '', Content TEXT NOT NULL DEFAULT '', CreatedAt TEXT NOT NULL DEFAULT '', OwnerKind TEXT NOT NULL, OwnerId INTEGER NOT NULL, DeletedAt TEXT)",
            "Reference (Id INTEGER PRIMARY KEY, ObservationId INTEGER NOT NULL, ProjectId INTEGER NOT NULL DEFAULT 0)",
            "ArtisticProject (Id INTEGER PRIMARY KEY, Title TEXT NOT NULL, CreatedAt TEXT NOT NULL, DeletedAt TEXT)",
            "CanvasElement (Id INTEGER PRIMARY KEY, ProjectId INTEGER NOT NULL, Type INTEGER NOT NULL, X REAL NOT NULL, Y REAL NOT NULL, ImagePath TEXT, ObservationId INTEGER)",
            "CanvasConnector (Id INTEGER PRIMARY KEY, ProjectId INTEGER NOT NULL, FromElementId INTEGER NOT NULL, ToElementId INTEGER NOT NULL)",
            "Book (Id INTEGER PRIMARY KEY, Title TEXT NOT NULL, Author TEXT NOT NULL, FilePath TEXT NOT NULL, CoverPath TEXT, AddedAt TEXT NOT NULL, Progress REAL NOT NULL, DeletedAt TEXT)",
            "BookHighlight (Id INTEGER PRIMARY KEY, BookId INTEGER NOT NULL, Chapter INTEGER NOT NULL, Text TEXT NOT NULL, Note TEXT NOT NULL, Locator TEXT NOT NULL, CreatedAt TEXT NOT NULL, ObservationId INTEGER, DeletedAt TEXT)",
            "Ticket (Id INTEGER PRIMARY KEY, Title TEXT NOT NULL, FilePath TEXT NOT NULL, MimeType TEXT NOT NULL, Date TEXT NOT NULL, EventId INTEGER, EventTitle TEXT NOT NULL, CreatedAt TEXT NOT NULL, DeletedAt TEXT)",
            "LearnWord (Id INTEGER PRIMARY KEY, Word TEXT NOT NULL, Definition TEXT NOT NULL, Example TEXT, Source TEXT, CreatedAt TEXT NOT NULL, UpdatedAt TEXT NOT NULL, DeletedAt TEXT)",
            "LearnCard (Id INTEGER PRIMARY KEY, Game TEXT NOT NULL, ItemKey TEXT NOT NULL, Due TEXT, IntervalDays REAL NOT NULL, Ease REAL NOT NULL, Reps INTEGER NOT NULL, Lapses INTEGER NOT NULL, LastSeen TEXT, UpdatedAt TEXT NOT NULL)",
            "ArtworkEvaluation (Id INTEGER PRIMARY KEY, ArtworkId INTEGER NOT NULL)",
            "WishItem (Id INTEGER PRIMARY KEY, List TEXT NOT NULL, Title TEXT NOT NULL, Kind TEXT NOT NULL, Priority INTEGER NOT NULL, CoverImagePath TEXT, Note TEXT NOT NULL, CreatedAt TEXT NOT NULL, UpdatedAt TEXT NOT NULL, DeletedAt TEXT)",
            "Inspiration (Id INTEGER PRIMARY KEY, Kind TEXT NOT NULL, Title TEXT NOT NULL, Body TEXT NOT NULL, Author TEXT, Tags TEXT NOT NULL, CreatedAt TEXT NOT NULL, UpdatedAt TEXT NOT NULL, DeletedAt TEXT)",
            "SketchSession (Id INTEGER PRIMARY KEY, CreatedAt TEXT NOT NULL, Seconds INTEGER NOT NULL, Boards TEXT NOT NULL, SheetPath TEXT, DeletedAt TEXT)",
            "SketchShot (Id INTEGER PRIMARY KEY, SessionId INTEGER NOT NULL, ImageId INTEGER NOT NULL, Position INTEGER NOT NULL, SeenAt TEXT NOT NULL)",
            "Contact (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL, Address TEXT NOT NULL, Phone TEXT NOT NULL, Email TEXT NOT NULL, Notes TEXT NOT NULL, CreatedAt TEXT NOT NULL, DeletedAt TEXT)",
            "CalendarEventLink (Id INTEGER PRIMARY KEY, OwnerType TEXT NOT NULL DEFAULT 'Event', OwnerId INTEGER NOT NULL DEFAULT 0, Kind TEXT NOT NULL DEFAULT '', Section TEXT NOT NULL DEFAULT '', Title TEXT NOT NULL DEFAULT '', PrimaryId INTEGER NOT NULL DEFAULT 0, SecondaryId INTEGER)",
        ).forEach { jvm.exec("CREATE TABLE $it") }
    }

    @After
    fun close() = jvm.conn.close()

    private fun count(sql: String) = jvm.strings(sql).single().toInt()
    private fun at(daysAgo: Long) = AkashicBin.stamp(now.minusDays(daysAgo))

    @Test
    fun everyKindOfTheBinHasItsTableAndColumn() {
        // list() reads every kind: one query per table, all of them valid on this schema.
        assertTrue(AkashicBin.list(s).isEmpty())
        assertEquals(27, AkashicBin.TABLES.size)
        assertEquals(6, AkashicBin.V22_TABLES.size)
        assertEquals(15, AkashicBin.V13_TABLES.size)
    }

    @Test
    fun putHidesRestoreBringsBack() {
        jvm.exec("INSERT INTO Recipe (Id, Title, Category) VALUES (1, 'Taboulé', 'Salade')")
        AkashicBin.put(s, "Recipe", 1, at(0))
        val e = AkashicBin.list(s).single()
        assertEquals("Recette", e.kind)
        assertEquals("Taboulé", e.title)
        assertEquals(30L, e.daysLeft(now.toLocalDate()))
        // Twice in the bin keeps the first time (the 30 days are not started again).
        AkashicBin.put(s, "Recipe", 1, at(-1))
        assertEquals(at(0), AkashicBin.list(s).single().deletedAt)
        assertNull(AkashicBin.restore(s, "Recipe", 1))
        assertTrue(AkashicBin.list(s).isEmpty())
        assertEquals(1, count("SELECT COUNT(*) FROM Recipe WHERE DeletedAt IS NULL"))
    }

    @Test
    fun aTaskComesBackWithItsProject() {
        jvm.exec("INSERT INTO PersonalProject (Id, Title) VALUES (1, 'Déménager')")
        jvm.exec("INSERT INTO ProjectTask (Id, ProjectId, Text) VALUES (1, 1, 'Cartons'), (2, 1, 'Clés')")
        AkashicBin.put(s, "ProjectTask", 1, at(0))
        AkashicBin.put(s, "PersonalProject", 1, at(0))
        // The project's other task is not in the bin: it follows its project, untouched.
        assertEquals(2, AkashicBin.list(s).size)
        assertEquals("Projet « Déménager »", AkashicBin.list(s).first { it.table == "ProjectTask" }.detail)
        AkashicBin.restore(s, "ProjectTask", 1)
        assertTrue(AkashicBin.list(s).isEmpty())
    }

    @Test
    fun anAlbumGoesWithItsPhotosAndComesBackWithThem() {
        jvm.exec("INSERT INTO PhotoAlbum (Id, Name) VALUES (1, 'Atelier')")
        jvm.exec("INSERT INTO Photo (Id, Title, ImagePath, AlbumId) VALUES (1, 'un', 'archive/1.jpg', 1), (2, 'deux', 'archive/2.jpg', 1), (3, 'trois', 'archive/3.jpg', 1)")
        AkashicBin.put(s, "Photo", 3, at(1)) // deleted before, on its own
        AkashicBin.put(s, "PhotoAlbum", 1, at(0))
        // One item for the album (its 2 photos with it), the photo deleted before on its own.
        val listed = AkashicBin.list(s)
        assertEquals(2, listed.size)
        assertEquals("2 photo(s)", listed.single { it.table == "PhotoAlbum" }.detail)
        assertEquals(3, listed.single { it.table == "Photo" }.id)
        assertEquals(0, count("SELECT COUNT(*) FROM Photo WHERE DeletedAt IS NULL"))
        assertNull(AkashicBin.restore(s, "PhotoAlbum", 1))
        assertEquals(listOf("1", "2"), jvm.strings("SELECT Id FROM Photo WHERE DeletedAt IS NULL ORDER BY Id"))
        assertEquals(1, AkashicBin.list(s).size)
        // Removed for good: its photos and their files; the photo deleted before stays in the bin, without an album.
        AkashicBin.put(s, "PhotoAlbum", 1, at(0))
        val files = mutableListOf<String>()
        AkashicBin.purge(s, "PhotoAlbum", 1, files)
        assertEquals(listOf("archive/1.jpg", "archive/2.jpg"), files.sorted())
        assertEquals(listOf("3"), jvm.strings("SELECT Id FROM Photo WHERE AlbumId IS NULL AND DeletedAt IS NOT NULL"))
        assertEquals(0, count("SELECT COUNT(*) FROM PhotoAlbum"))
    }

    @Test
    fun aPhotoComesBackWithItsAlbum() {
        jvm.exec("INSERT INTO PhotoAlbum (Id, Name) VALUES (1, 'Atelier')")
        jvm.exec("INSERT INTO Photo (Id, Title, ImagePath, AlbumId) VALUES (1, 'un', 'archive/1.jpg', 1)")
        AkashicBin.put(s, "PhotoAlbum", 1, at(0))
        AkashicBin.restore(s, "Photo", 1)
        assertEquals(0, count("SELECT COUNT(*) FROM PhotoAlbum WHERE DeletedAt IS NOT NULL"))
    }

    @Test
    fun aJournalDayHoldsOneEntry() {
        jvm.exec("INSERT INTO JournalEntry (Id, EntryDate, Text) VALUES (1, '2026-12-01T00:00:00', 'ancienne')")
        AkashicBin.put(s, "JournalEntry", 1, at(0))
        jvm.exec("INSERT INTO JournalEntry (Id, EntryDate, Text) VALUES (2, '2026-12-01T00:00:00', 'nouvelle')")
        assertNotNull(AkashicBin.restore(s, "JournalEntry", 1))
        assertEquals(1, AkashicBin.list(s).size)
        assertEquals("Journal du 1 décembre 2026", AkashicBin.list(s).single().title)
    }

    @Test
    fun purgeAfterThirtyDaysTakesChildrenAndFiles() {
        jvm.exec("INSERT INTO JournalEntry (Id, EntryDate, Text) VALUES (1, '2026-10-01T00:00:00', 'vieux'), (2, '2026-11-20T00:00:00', 'récent')")
        jvm.exec("INSERT INTO JournalPhoto (Id, EntryId, ImagePath) VALUES (1, 1, 'journal/a.jpg'), (2, 2, 'journal/b.jpg')")
        jvm.exec("INSERT INTO Observation (Id, OwnerKind, OwnerId) VALUES (1, 'JournalEntry', 1)")
        jvm.exec("INSERT INTO Reference (Id, ObservationId) VALUES (1, 1)")
        jvm.exec("INSERT INTO CalendarEventLink (Id, Kind, PrimaryId) VALUES (1, 'JournalEntry', 1)")
        AkashicBin.put(s, "JournalEntry", 1, at(31))
        AkashicBin.put(s, "JournalEntry", 2, at(29))
        val files = mutableListOf<String>()
        assertEquals(1, AkashicBin.purgeExpired(s, now, files))
        assertEquals(listOf("journal/a.jpg"), files)
        assertEquals(listOf("2"), jvm.strings("SELECT Id FROM JournalEntry"))
        assertEquals(listOf("2"), jvm.strings("SELECT Id FROM JournalPhoto"))
        assertEquals(0, count("SELECT COUNT(*) FROM Observation") + count("SELECT COUNT(*) FROM Reference") + count("SELECT COUNT(*) FROM CalendarEventLink"))
    }

    @Test
    fun purgeLeavesAnItemInUseAlone() {
        jvm.exec("INSERT INTO PersonalProject (Id, Title) VALUES (1, 'Vivant')")
        jvm.exec("INSERT INTO ProjectTask (Id, ProjectId, Text) VALUES (1, 1, 'Une tâche')")
        val files = mutableListOf<String>()
        AkashicBin.purge(s, "PersonalProject", 1, files)
        assertEquals(1, count("SELECT COUNT(*) FROM PersonalProject"))
        // In the bin: gone with its tasks.
        AkashicBin.put(s, "PersonalProject", 1, at(0))
        AkashicBin.purge(s, "PersonalProject", 1, files)
        assertEquals(0, count("SELECT COUNT(*) FROM PersonalProject") + count("SELECT COUNT(*) FROM ProjectTask"))
    }

    @Test
    fun aBinnedRecueilLetsItsPoemsGoFreeWhenPurged() {
        jvm.exec("INSERT INTO Recueil (Id, Title) VALUES (1, 'Hiver')")
        jvm.exec("INSERT INTO Poem (Id, Title, RecueilId) VALUES (1, 'Neige', 1)")
        AkashicBin.put(s, "Recueil", 1, at(0))
        assertEquals(listOf("1"), jvm.strings("SELECT RecueilId FROM Poem"))
        AkashicBin.purge(s, "Recueil", 1, mutableListOf())
        assertEquals(1, count("SELECT COUNT(*) FROM Poem WHERE RecueilId IS NULL"))
    }

    /** The cascades of v22 (observations, journal photos, books and highlights, tickets, words): the SAME cases as the
     * desktop's Storage smoke test, from tests/bin-purge.tsv. */
    @Test
    fun sharedPurgeFixture() {
        val file = generateSequence(java.io.File("").absoluteFile) { it.parentFile }.map { java.io.File(it, "tests/bin-purge.tsv") }.first { it.exists() }
        val lines = file.readLines(Charsets.UTF_8).filter { it.isNotBlank() && !it.startsWith("#") }.map { it.split('\t') }
        val base = lines.first { it[0] == "SETUP_BASE" }[1]
        val wipe = listOf("CanvasConnector", "CanvasElement", "Reference", "Observation", "ArtisticProject", "JournalPhoto", "JournalEntry", "BookHighlight", "Book", "Ticket", "LearnCard", "LearnWord", "CalendarEventLink", "CalendarEvent", "Artwork", "WishItem", "Inspiration")
        val cases = lines.filter { it[0] != "SETUP_BASE" }
        assertTrue(cases.size >= 15)
        for (p in cases) {
            wipe.forEach { jvm.exec("DELETE FROM `$it`") }
            (if (p[1] == "BASE") base else p[1]).split(';').map { it.trim() }.filter { it.isNotEmpty() }.forEach { jvm.exec(it) }
            for (step in p[2].split(';').map { it.trim() }.filter { it.isNotEmpty() }) {
                val w = step.split(' ')
                when (w[0]) {
                    "put" -> AkashicBin.put(s, w[1], w[2].toInt(), at(w[3].toLong()))
                    "restore" -> AkashicBin.restore(s, w[1], w[2].toInt())
                    "purge" -> AkashicBin.purge(s, w[1], w[2].toInt(), mutableListOf())
                    "expire" -> AkashicBin.purgeExpired(s, now, mutableListOf())
                    else -> error("étape inconnue « $step »")
                }
            }
            for (check in p[3].split(" | ")) {
                val (sql, expected) = check.split(" => ")
                val got = if (sql == "LIST") AkashicBin.list(s).size else count(sql)
                assertEquals("[${p[0]}] $sql", expected.toInt(), got)
            }
        }
    }

    @Test
    fun purgeWaitsForASyncOfThisRunWhenPaired() {
        val start = 1_000_000L
        assertTrue(AkashicBin.purgeAllowed(false, null, start))
        assertFalse(AkashicBin.purgeAllowed(true, null, start))
        assertFalse(AkashicBin.purgeAllowed(true, start - 1, start))
        assertTrue(AkashicBin.purgeAllowed(true, start + 1, start))
    }

    // ---- The sync: the column travels; an edit made elsewhere at the same time beats the bin. ----

    private val ancestor = mapOf<String, Any?>("Title" to "Taboulé", "DeletedAt" to null)

    @Test
    fun theBinAndTheRestoreTravel() {
        val binned = ancestor + ("DeletedAt" to "2026-12-03T10:00:00")
        assertEquals("2026-12-03T10:00:00", SyncValues.merge(ancestor, binned, ancestor).take["DeletedAt"])
        val m = SyncValues.merge(binned, ancestor, binned)
        assertTrue(m.take.containsKey("DeletedAt"))
        assertNull(m.take["DeletedAt"])
    }

    @Test
    fun anEditBeatsTheBin() {
        val binned = ancestor + ("DeletedAt" to "2026-12-03T10:00:00")
        val edited = ancestor + ("Title" to "Taboulé libanais")
        // We binned it, they edited it: it comes out of our bin, with their edit.
        val ours = SyncValues.merge(binned, edited, ancestor)
        assertEquals("Taboulé libanais", ours.take["Title"])
        assertTrue(ours.take.containsKey("DeletedAt"))
        assertNull(ours.take["DeletedAt"])
        // We edited it, they binned it: their bin is not taken.
        val theirs = SyncValues.merge(edited, binned, ancestor)
        assertFalse(theirs.take.containsKey("DeletedAt"))
    }
}
