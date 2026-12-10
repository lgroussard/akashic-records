package com.akashicrecords.data

import com.akashicrecords.sync.JvmDb
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** Which picture files nothing uses any more (UnusedMedia): the removal for good and the sweep after a pulled delete. */
class UnusedMediaTest {
    private val jvm = JvmDb()
    private val s = jvm.db
    private val columns = listOf("Photo" to "ImagePath", "JournalPhoto" to "ImagePath", "Recipe" to "CoverImagePath")
    private val now = 10L * 24 * 3600 * 1000
    private val old = now - 2 * UnusedMedia.MIN_AGE_MS

    init {
        jvm.exec("CREATE TABLE Photo (Id INTEGER PRIMARY KEY, ImagePath TEXT NOT NULL, DeletedAt TEXT)")
        jvm.exec("CREATE TABLE JournalPhoto (Id INTEGER PRIMARY KEY, ImagePath TEXT NOT NULL)")
        jvm.exec("CREATE TABLE sync_file (Id INTEGER PRIMARY KEY AUTOINCREMENT, Path TEXT NOT NULL UNIQUE, Hash TEXT NOT NULL, Size INTEGER NOT NULL)")
    }

    @After
    fun close() = jvm.conn.close()

    private fun list(vararg paths: String) = paths.forEach { jvm.exec("INSERT INTO sync_file (Path, Hash, Size) VALUES (?, 'h', 1)", arrayOf(it)) }

    @Test
    fun rootKeyJoinsTheVersionsOfAPicture() {
        assertEquals("media/archive/abc.heic", UnusedMedia.rootKey("media\\archive\\abc.heic.edit-1a2b3c4d.jpg"))
        assertEquals("media/archive/abc.heic", UnusedMedia.rootKey("media\\archive\\ABC.heic.edit-9f8e7d6c.from-1a2b3c4d.jpg"))
        assertEquals("media/archive/abc-x4.jpg", UnusedMedia.rootKey("media/archive/abc-x4.jpg"))
    }

    @Test
    fun aPurgeTakesEveryVersionUnlessARowStillUsesThePicture() {
        jvm.exec("INSERT INTO Photo (Id, ImagePath) VALUES (2, 'media\\archive\\other.jpg.edit-00000001.jpg')")
        jvm.exec("INSERT INTO Photo (Id, ImagePath, DeletedAt) VALUES (3, 'media\\archive\\binned.jpg', '2026-12-01T00:00:00')")
        val folder = listOf(
            "abc.jpg", "abc.jpg.edit-1a2b3c4d.jpg", "abc.jpg.edit-9f8e7d6c.from-1a2b3c4d.jpg", "abc-x4.jpg", "abcd.jpg",
            "other.jpg", "other.jpg.edit-00000001.jpg", "binned.jpg",
        )
        val used = UnusedMedia.usedRoots(s, columns)
        val gone = UnusedMedia.purgeTargets(
            listOf("media\\archive\\abc.jpg.edit-9f8e7d6c.from-1a2b3c4d.jpg", "media\\archive\\other.jpg", "media\\archive\\binned.jpg", ""),
            used,
        ) { dir -> if (dir == "media\\archive\\") folder else emptyList() }
        assertEquals(
            listOf("media\\archive\\abc.jpg.edit-9f8e7d6c.from-1a2b3c4d.jpg", "media\\archive\\abc.jpg", "media\\archive\\abc.jpg.edit-1a2b3c4d.jpg"),
            gone,
        )
    }

    @Test
    fun theSweepRemovesOnlyListedOldFilesNoRowNames() {
        jvm.exec("INSERT INTO Photo (Id, ImagePath) VALUES (1, 'media\\archive\\kept.jpg.edit-11111111.jpg')")
        jvm.exec("INSERT INTO Photo (Id, ImagePath, DeletedAt) VALUES (2, 'media\\archive\\inbin.jpg', '2026-12-01T00:00:00')")
        jvm.exec("INSERT INTO JournalPhoto (Id, ImagePath) VALUES (1, 'media/archive/journal.jpg')")
        list(
            "media/archive/kept.jpg", "media/archive/kept.jpg.edit-11111111.jpg", "media/archive/inbin.jpg", "media/archive/journal.jpg",
            "media/archive/gone.jpg", "media/archive/gone.jpg.edit-22222222.jpg", "media/archive/fresh.jpg",
        )
        val files = listOf(
            "kept.jpg" to old, "kept.jpg.edit-11111111.jpg" to old, "inbin.jpg" to old, "journal.jpg" to old,
            "gone.jpg" to old, "gone.jpg.edit-22222222.jpg" to old,
            "fresh.jpg" to now - 1000, // a download or an edit under way
            "local-only.jpg" to old, // never sent: not the sweep's to judge
            "gone.jpg.part" to old,
        )
        assertEquals(listOf("gone.jpg", "gone.jpg.edit-22222222.jpg"), UnusedMedia.sweepTargets(s, columns, "media/archive/", files, now))
    }

    @Test
    fun theSweepDoesNothingOnAnEmptyDatabaseOrAMassRemoval() {
        val names = (1..30).map { "p$it.jpg" }
        list(*names.map { "media/archive/$it" }.toTypedArray())
        val files = names.map { it to old }
        assertTrue("empty Photo table", UnusedMedia.sweepTargets(s, columns, "media/archive/", files, now).isEmpty())
        jvm.exec("INSERT INTO Photo (Id, ImagePath) VALUES (1, 'media/archive/p1.jpg')")
        assertTrue("29 of 30 at once", UnusedMedia.sweepTargets(s, columns, "media/archive/", files, now).isEmpty())
        (2..20).forEach { jvm.exec("INSERT INTO Photo (Id, ImagePath) VALUES (?, ?)", arrayOf<Any?>(it, "media/archive/p$it.jpg")) }
        assertEquals((21..30).map { "p$it.jpg" }, UnusedMedia.sweepTargets(s, columns, "media/archive/", files, now))
    }
}
