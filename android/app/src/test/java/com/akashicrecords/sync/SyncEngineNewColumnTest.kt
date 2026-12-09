package com.akashicrecords.sync

import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * A column added by an update of the app (TransitionStep.DoneAt, 9 December 2026): the device updated first fills it; the
 * other one edits the row while still old (the hub keeps the value), then gets the update: its new, empty column is not
 * an edit, nothing is sent over the value, and the column is filled from the hub. Same scenario as the desktop smoke
 * test's "26. Une colonne ajoutee par une mise a jour".
 */
class SyncEngineNewColumnTest {
    private val tables = listOf(SyncTable("Recipe", "Recipe", matchColumn = "Title"))
    private val dbs = mutableListOf<JvmDb>()

    @After
    fun close() = dbs.forEach { it.conn.close() }

    private fun device(withServings: Boolean): JvmDb = JvmDb().also {
        dbs += it
        it.exec("CREATE TABLE Recipe (Id INTEGER PRIMARY KEY AUTOINCREMENT, Title TEXT NOT NULL, Notes TEXT NOT NULL DEFAULT '')")
        if (withServings) it.exec("ALTER TABLE Recipe ADD COLUMN Servings INTEGER NOT NULL DEFAULT 0")
    }

    @Test
    fun anAddedColumnNeverWipesTheOtherDevicesValue() {
        val hub = FakeHub()
        val pc = device(withServings = true)
        val old = device(withServings = false)
        val pcHub = hub.client("pc")
        val oldHub = hub.client("old")
        fun sync(d: JvmDb) = SyncEngine(d.db, if (d === pc) pcHub else oldHub, tables).run()
        fun servings(d: JvmDb) = d.strings("SELECT Title || '=' || Servings FROM Recipe ORDER BY Title")

        for (t in listOf("Falafels", "Houmous", "Taboule")) pc.exec("INSERT INTO Recipe (Title) VALUES ('$t')")
        sync(pc); sync(old)
        pc.exec("UPDATE Recipe SET Servings = CASE Title WHEN 'Falafels' THEN 4 WHEN 'Houmous' THEN 6 ELSE 2 END")
        sync(pc); sync(old)

        old.exec("UPDATE Recipe SET Notes = 'plus de citron' WHERE Title = 'Houmous'")
        sync(old)
        val witness = device(withServings = true)
        SyncEngine(witness.db, hub.client("witness"), tables).run()
        assertEquals("an old device's edit keeps the column it does not know", listOf("Falafels=4", "Houmous=6", "Taboule=2"), servings(witness))

        old.exec("ALTER TABLE Recipe ADD COLUMN Servings INTEGER NOT NULL DEFAULT 0")
        old.exec("UPDATE Recipe SET Notes = 'persil plat' WHERE Title = 'Taboule'")
        assertEquals("only the real edit is waiting", 1, SyncEngine(old.db, oldHub, tables).pendingCount())
        val r = sync(old)
        sync(pc)
        assertEquals("[$r]", 1, r.pushed)
        assertEquals("the PC keeps its values", listOf("Falafels=4", "Houmous=6", "Taboule=2"), servings(pc))
        assertEquals("the updated device gets them", listOf("Falafels=4", "Houmous=6", "Taboule=2"), servings(old))
        assertEquals(listOf("persil plat"), pc.strings("SELECT Notes FROM Recipe WHERE Title = 'Taboule'"))
        assertTrue(sync(old).nothingToDo && sync(pc).nothingToDo)

        old.exec("UPDATE Recipe SET Servings = 8 WHERE Title = 'Falafels'")
        sync(old); sync(pc)
        assertEquals(listOf("Falafels=8", "Houmous=6", "Taboule=2"), servings(pc))
    }
}
