package com.akashicrecords.data

import com.akashicrecords.sync.JvmDb
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

/**
 * Room v26 → v27: a project's stages and a transition's levels. The tables made by v26 then migrated have exactly the
 * columns v27 expects (name, type, not null, default): Room refuses to open the database otherwise.
 */
class MigrationV27Test {
    private val old = JvmDb()
    private val new = JvmDb()

    @After
    fun close() { old.conn.close(); new.conn.close() }

    private fun createSql(version: Int, table: String): String {
        val json = generateSequence(File("").absoluteFile) { it.parentFile }
            .flatMap { sequenceOf(File(it, "schemas/com.akashicrecords.data.AkashicDatabase/$version.json"), File(it, "app/schemas/com.akashicrecords.data.AkashicDatabase/$version.json")) }
            .first { it.exists() }.readText()
        return Regex("\"tableName\": \"$table\",\\s*\"createSql\": \"([^\"]*)\"").find(json)!!.groupValues[1].replace("\${TABLE_NAME}", table)
    }

    @Test
    fun migratedTablesAreTheOnesRoomExpects() {
        val tables = listOf("ProjectTask", "TransitionStep")
        tables.forEach { old.exec(createSql(26, it)); new.exec(createSql(27, it)) }
        old.exec("INSERT INTO ProjectTask (ProjectId, Text, IsDone, SortOrder) VALUES (1, 'cartons', 0, 0)")
        AkashicDatabase.MIGRATION_26_27.migrate(old.db)
        tables.forEach { table ->
            val columns = "SELECT name || ' ' || type || ' ' || \"notnull\" || ' ' || ifnull(dflt_value, '-') FROM pragma_table_info('$table') ORDER BY name"
            assertEquals(new.strings(columns), old.strings(columns))
        }
        assertTrue(old.strings("SELECT name FROM pragma_table_info('ProjectTask')").contains("StageId"))
        assertEquals(listOf("cartons 0"), old.strings("SELECT Text || ' ' || IsStage FROM ProjectTask WHERE StageId IS NULL"))
    }
}
