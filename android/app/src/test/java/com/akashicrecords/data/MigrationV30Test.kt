package com.akashicrecords.data

import com.akashicrecords.sync.JvmDb
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

/**
 * Room v29 → v30: the address book (Contact). The table the migration makes has exactly the
 * columns v30 expects (name, type, not null, default): Room refuses to open the database otherwise.
 */
class MigrationV30Test {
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
        val tables = listOf("Contact")
        tables.forEach { new.exec(createSql(30, it)) }
        AkashicDatabase.MIGRATION_29_30.migrate(old.db)
        tables.forEach { table ->
            val columns = "SELECT name || ' ' || type || ' ' || \"notnull\" || ' ' || pk || ' ' || ifnull(dflt_value, '-') FROM pragma_table_info('$table') ORDER BY name"
            assertTrue(new.strings(columns).isNotEmpty())
            assertEquals(new.strings(columns), old.strings(columns))
        }
    }
}
