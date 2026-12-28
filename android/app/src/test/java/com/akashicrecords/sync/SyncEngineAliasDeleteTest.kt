package com.akashicrecords.sync

import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * A row the hub knows under two entities (two devices each sent "the same" one): deleting it deletes both, or it stays
 * on the device that knows it under the second one. Same scenario as the desktop smoke test's "14b".
 */
class SyncEngineAliasDeleteTest {
    private val tables = listOf(SyncTable("Recipe", "Recipe", matchColumn = "Title"))
    private val dbs = mutableListOf<JvmDb>()

    @After
    fun close() = dbs.forEach { it.conn.close() }

    private fun device(vararg titles: String): JvmDb = JvmDb().also { d ->
        dbs += d
        d.exec("CREATE TABLE Recipe (Id INTEGER PRIMARY KEY AUTOINCREMENT, Title TEXT NOT NULL, Notes TEXT NOT NULL DEFAULT '')")
        titles.forEach { d.exec("INSERT INTO Recipe (Title) VALUES ('$it')") }
    }

    private fun JvmDb.titles() = strings("SELECT Title FROM Recipe ORDER BY Title")
    private fun JvmDb.notes() = strings("SELECT Title || '=' || Notes FROM Recipe ORDER BY Title")

    @Test
    fun deletingARowDeletesItsSecondEntityToo() {
        val hub = FakeHub()
        val phone = device("Falafels", "Houmous", "Taboule")
        val other = device("Falafels", "Houmous", "Taboule")
        val phoneHub = hub.client("phone")
        val otherHub = hub.client("other")
        fun sync(d: JvmDb) = SyncEngine(d.db, if (d === phone) phoneHub else otherHub, tables).run()

        sync(phone); sync(other)
        // The other device forgets its links but not how far it read: it sends the same rows as new ones.
        other.exec("DELETE FROM sync_map")
        sync(other); sync(phone)
        assertEquals(listOf("3"), phone.strings("SELECT COUNT(*) FROM sync_map WHERE alias = 1 AND deleted = 0"))

        phone.exec("DELETE FROM Recipe WHERE Title = 'Taboule'")
        assertEquals(2, sync(phone).pushedDeletes)
        sync(other)
        assertEquals(listOf("Falafels", "Houmous"), other.titles())

        // What an older version left behind: the row and its own entity gone, the alias still alive.
        phone.exec("DELETE FROM Recipe WHERE Title = 'Falafels'")
        phone.exec("UPDATE sync_map SET deleted = 1, local_id = NULL WHERE alias = 0 AND deleted = 0 AND local_id NOT IN (SELECT Id FROM Recipe)")
        sync(phone); sync(other)
        assertEquals(listOf("Houmous"), other.titles())

        // Deleted here, edited there meanwhile: both devices end up saying the same thing.
        other.exec("UPDATE Recipe SET Notes = 'plus de cumin' WHERE Title = 'Houmous'")
        sync(other)
        phone.exec("DELETE FROM Recipe WHERE Title = 'Houmous'")
        sync(phone); sync(other); sync(phone); sync(other)
        assertEquals(other.notes(), phone.notes())
        assertTrue("then nothing left to exchange", sync(phone).nothingToDo && sync(other).nothingToDo)
        val fresh = device()
        SyncEngine(fresh.db, hub.client("fresh"), tables).run()
        assertEquals("nothing deleted comes back on a new device", phone.notes(), fresh.notes())
    }
}
