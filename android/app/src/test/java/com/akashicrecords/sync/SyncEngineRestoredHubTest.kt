package com.akashicrecords.sync

import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * The server lost and put back from last night's backup while the PC and the phone survive (GUIDE-REPRISE.md §6).
 * The restored journal hands out again sequence numbers the devices have already read past: once one device has sent
 * its rows again, the hub's head passes the other's cursor and "the hub is behind me" no longer shows. The journal's
 * id, renewed by the restore, tells each device to start over on its own. Same scenario as the desktop smoke test's
 * "25. Serveur remis depuis la sauvegarde, PC et telephone intacts", on the phone's engine.
 */
class SyncEngineRestoredHubTest {
    private val recipe = SyncTable("Recipe", "Recipe", matchColumn = "Title")
    private val tables = listOf(recipe)
    private val dbs = mutableListOf<JvmDb>()

    @After
    fun close() = dbs.forEach { it.conn.close() }

    private fun device(): JvmDb = JvmDb().also {
        dbs += it
        it.exec("CREATE TABLE Recipe (Id INTEGER PRIMARY KEY AUTOINCREMENT, Title TEXT NOT NULL, Notes TEXT NOT NULL DEFAULT '')")
    }

    private fun JvmDb.titles() = strings("SELECT Title FROM Recipe ORDER BY Title")

    @Test
    fun devicesStartOverWithARestoredHub() {
        val hub = FakeHub().apply { journalId = "journal-1" }
        val pc = device()
        val phone = device()
        val pcHub = hub.client("pc")
        val phoneHub = hub.client("phone")
        fun sync(d: JvmDb) = SyncEngine(d.db, if (d === pc) pcHub else phoneHub, tables).run()

        for (t in listOf("Houmous", "Taboule", "Falafels")) pc.exec("INSERT INTO Recipe (Title) VALUES ('$t')")
        sync(pc); sync(phone)
        val backup = hub.backup()

        // After the backup: the phone adds and edits, the PC receives part of it; then the server dies.
        phone.exec("INSERT INTO Recipe (Title) VALUES ('Moutabal')")
        phone.exec("UPDATE Recipe SET Notes = 'plus de tahini' WHERE Title = 'Houmous'")
        sync(phone); sync(pc)
        phone.exec("INSERT INTO Recipe (Title) VALUES ('Fattouche')") // the PC never sees it before the crash
        sync(phone)
        pc.exec("INSERT INTO Recipe (Title) VALUES ('Mjadara')")
        sync(pc)

        hub.restore(backup)

        // The PC reaches the restored hub first, with a lot to say: the hub's head goes past the phone's cursor.
        for (i in 1..15) pc.exec("INSERT INTO Recipe (Title) VALUES ('Mezze $i')")
        val first = sync(pc)
        assertTrue("the PC starts over on its own [$first]", first.hubRestored)

        sync(phone); sync(pc); sync(phone)
        val expected = (listOf("Falafels", "Fattouche", "Houmous", "Mjadara", "Moutabal", "Taboule") + (1..15).map { "Mezze $it" }).sorted()
        assertEquals("the PC has everything, the phone's rows too", expected, pc.titles().sorted())
        assertEquals("the phone has everything, what the PC sent to the restored hub too", expected, phone.titles().sorted())
        assertEquals("plus de tahini", pc.strings("SELECT Notes FROM Recipe WHERE Title = 'Houmous'").single())
        assertTrue("then nothing left to exchange", sync(pc).nothingToDo && sync(phone).nothingToDo)
    }

    @Test
    fun aHubWithoutJournalIdKeepsTheOldCheck() {
        val hub = FakeHub() // no journal id: an older hub
        val pc = device()
        pc.exec("INSERT INTO Recipe (Title) VALUES ('Houmous')")
        val pcHub = hub.client("pc")
        SyncEngine(pc.db, pcHub, tables).run()
        val backup = hub.backup()
        pc.exec("INSERT INTO Recipe (Title) VALUES ('Taboule')")
        SyncEngine(pc.db, pcHub, tables).run()
        hub.restore(backup, newJournal = false)
        val stopped = runCatching { SyncEngine(pc.db, pcHub, tables).run() }.exceptionOrNull()
        assertTrue("an older hub behind this device: the sync stops as before ($stopped)", stopped is SyncSafetyException)
    }
}
