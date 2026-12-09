package com.akashicrecords.data

import com.akashicrecords.sync.JvmDb
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

/**
 * Room v22 → v23: Collections' « Envies » (WishItem) and Art › Inspirations (Inspiration), with exactly the desktop's
 * columns (SchemaInitializer); the exported schema (schemas/.../23.json) says the same.
 */
class MigrationV23Test {
    private val jvm = JvmDb()

    @After
    fun close() = jvm.conn.close()

    private fun columns(table: String) = jvm.strings("SELECT name FROM pragma_table_info('$table')")

    @Test
    fun migrationAddsTheTwoTables() {
        AkashicDatabase.MIGRATION_22_23.migrate(jvm.db)
        assertEquals(listOf("Id", "List", "Title", "Kind", "Priority", "CoverImagePath", "Note", "CreatedAt", "UpdatedAt", "DeletedAt"), columns("WishItem"))
        assertEquals(listOf("Id", "Kind", "Title", "Body", "Author", "Tags", "CreatedAt", "UpdatedAt", "DeletedAt"), columns("Inspiration"))
        jvm.exec("INSERT INTO WishItem (List, Title, Kind, Priority, Note, CreatedAt, UpdatedAt) VALUES ('Lire', 'Dune', 'Livre', 2, '', 'c', 'u')")
        jvm.exec("INSERT INTO Inspiration (Kind, Title, Body, Tags, CreatedAt, UpdatedAt) VALUES ('Citation', '', 'texte', '', 'c', 'u')")
        assertEquals(listOf("1"), jvm.strings("SELECT COUNT(*) FROM WishItem WHERE DeletedAt IS NULL"))
        // The same columns as the desktop's SchemaInitializer (read from the source).
        val pc = generateSequence(File("").absoluteFile) { it.parentFile }
            .map { File(it, "src/AkashicRecords.Infrastructure/Persistence/SchemaInitializer.cs") }.first { it.exists() }.readText()
            .replace(Regex("\\s+"), " ").replace("( ", "(")
        assertTrue(pc.contains("CREATE TABLE IF NOT EXISTS WishItem (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, List TEXT NOT NULL, Title TEXT NOT NULL, Kind TEXT NOT NULL, Priority INTEGER NOT NULL, CoverImagePath TEXT, Note TEXT NOT NULL, CreatedAt TEXT NOT NULL, UpdatedAt TEXT NOT NULL"))
        assertTrue(pc.contains("CREATE TABLE IF NOT EXISTS Inspiration (Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, Kind TEXT NOT NULL, Title TEXT NOT NULL, Body TEXT NOT NULL, Author TEXT, Tags TEXT NOT NULL, CreatedAt TEXT NOT NULL, UpdatedAt TEXT NOT NULL"))
    }

    @Test
    fun exportedSchemaIsVersion23WithTheTwoTables() {
        val json = generateSequence(File("").absoluteFile) { it.parentFile }
            .map { File(it, "schemas/com.akashicrecords.data.AkashicDatabase/23.json") }
            .plus(generateSequence(File("").absoluteFile) { it.parentFile }.map { File(it, "app/schemas/com.akashicrecords.data.AkashicDatabase/23.json") })
            .first { it.exists() }.readText()
        assertTrue(json.contains("\"version\": 23"))
        assertTrue(json.contains("\"tableName\": \"WishItem\""))
        assertTrue(json.contains("\"tableName\": \"Inspiration\""))
    }
}
