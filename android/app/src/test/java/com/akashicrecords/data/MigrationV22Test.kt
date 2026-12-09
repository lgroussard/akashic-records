package com.akashicrecords.data

import com.akashicrecords.sync.JvmDb
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

/**
 * Room v21 → v22: `DeletedAt` on the five tables that now go to the Corbeille Akashic, and the two tables of the
 * learning games (LearnWord, LearnCard with its unique Game + ItemKey). Run on a real SQLite holding the v21 shapes of
 * those tables; the exported schema (schemas/.../22.json, what Room checks the migrated file against) says the same.
 */
class MigrationV22Test {
    private val jvm = JvmDb()

    @After
    fun close() = jvm.conn.close()

    private fun columns(table: String) = jvm.strings("SELECT name FROM pragma_table_info('$table')")

    @Test
    fun migrationAddsTheBinColumnAndTheLearningTables() {
        listOf(
            "Observation (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, ArtworkId INTEGER NOT NULL, Subject TEXT NOT NULL, Content TEXT NOT NULL, CreatedAt TEXT NOT NULL, OwnerKind TEXT NOT NULL DEFAULT 'Artwork', OwnerId INTEGER NOT NULL DEFAULT 0)",
            "JournalPhoto (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, EntryId INTEGER NOT NULL, ImagePath TEXT NOT NULL)",
            "Book (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, Title TEXT NOT NULL)",
            "BookHighlight (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, BookId INTEGER NOT NULL)",
            "Ticket (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, Title TEXT NOT NULL)",
            "ArtisticProject (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, Title TEXT NOT NULL, CreatedAt TEXT NOT NULL)",
        ).forEach { jvm.exec("CREATE TABLE $it") }
        jvm.exec("INSERT INTO Ticket (Id, Title) VALUES (1, 'Train')")

        AkashicDatabase.MIGRATION_21_22.migrate(jvm.db)

        for (t in AkashicBin.V22_TABLES) assertTrue("$t.DeletedAt", "DeletedAt" in columns(t))
        assertEquals(listOf("1"), jvm.strings("SELECT COUNT(*) FROM Ticket WHERE DeletedAt IS NULL")) // rows kept, in use
        assertEquals(listOf("Id", "Word", "Definition", "Example", "Source", "CreatedAt", "UpdatedAt", "DeletedAt"), columns("LearnWord"))
        assertEquals(listOf("Id", "Game", "ItemKey", "Due", "IntervalDays", "Ease", "Reps", "Lapses", "LastSeen", "UpdatedAt"), columns("LearnCard"))
        jvm.exec("INSERT INTO LearnCard (Game, ItemKey, IntervalDays, Ease, Reps, Lapses, UpdatedAt) VALUES ('mots', 'k', 0, 2.5, 0, 0, 'now')")
        val duplicate = runCatching { jvm.exec("INSERT INTO LearnCard (Game, ItemKey, IntervalDays, Ease, Reps, Lapses, UpdatedAt) VALUES ('mots', 'k', 0, 2.5, 0, 0, 'now')") }
        assertTrue("one card per Game + ItemKey", duplicate.isFailure)
    }

    @Test
    fun exportedSchemaIsVersion22WithTheSameShape() {
        val json = generateSequence(File("").absoluteFile) { it.parentFile }
            .map { File(it, "schemas/com.akashicrecords.data.AkashicDatabase/22.json") }
            .plus(generateSequence(File("").absoluteFile) { it.parentFile }.map { File(it, "app/schemas/com.akashicrecords.data.AkashicDatabase/22.json") })
            .first { it.exists() }.readText()
        assertTrue(json.contains("\"version\": 22"))
        assertTrue(json.contains("\"tableName\": \"LearnWord\""))
        assertTrue(json.contains("\"tableName\": \"LearnCard\""))
        assertTrue(json.contains("index_LearnCard_Game_ItemKey"))
    }
}
