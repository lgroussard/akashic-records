package com.akashicrecords.archives

import com.akashicrecords.sync.JvmDb
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** Kept albums follow a rename; a photo kept only for its album stops being kept when it leaves (HubPhotos.followKeptAlbums). */
class KeptAlbumsTest {
    private val jvm = JvmDb()
    private val s = jvm.db

    init {
        jvm.exec("CREATE TABLE PhotoAlbum (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL, DeletedAt TEXT)")
        jvm.exec("CREATE TABLE Photo (Id INTEGER PRIMARY KEY, ImagePath TEXT NOT NULL, AlbumId INTEGER, DeletedAt TEXT)")
        jvm.exec("CREATE TABLE MusicTrack (Id INTEGER PRIMARY KEY, FilePath TEXT NOT NULL, Album TEXT)")
        jvm.exec("CREATE TABLE TrackMood (TrackId INTEGER NOT NULL, MoodId INTEGER NOT NULL)")
        com.akashicrecords.sync.FileSync.ensureSchema(s)
    }

    @After
    fun close() = jvm.conn.close()

    private fun keptAlbums() = jvm.strings("SELECT name FROM sync_keep_list WHERE kind = 'photoalbum' ORDER BY name")
    private fun kept() = jvm.strings("SELECT path FROM sync_keep WHERE keep = 1 ORDER BY path")

    @Test
    fun aKeptAlbumFromBeforeFollowsItsRename() {
        jvm.exec("INSERT INTO PhotoAlbum (Id, Name) VALUES (1, 'Été'), (2, 'Hiver')")
        jvm.exec("INSERT INTO sync_keep_list (kind, name) VALUES ('photoalbum', 'Été')")
        assertFalse(HubPhotos.followKeptAlbums(s)) // adopted by its row, nothing else
        jvm.exec("UPDATE PhotoAlbum SET Name = 'Été 2026' WHERE Id = 1") // renamed here or on the PC
        assertTrue(HubPhotos.followKeptAlbums(s))
        assertEquals(listOf("Été 2026"), keptAlbums())
        assertFalse(HubPhotos.followKeptAlbums(s))
        com.akashicrecords.sync.FileSync.applyKeptLists(s)
    }

    @Test
    fun aPhotoKeptForItsAlbumStopsWhenItLeavesIt() {
        jvm.exec("INSERT INTO PhotoAlbum (Id, Name) VALUES (1, 'Été'), (2, 'Hiver')")
        jvm.exec("INSERT INTO Photo (Id, ImagePath, AlbumId) VALUES (1, 'media\\archive\\a.jpg', 1), (2, 'media\\archive\\b.jpg', 1), (3, 'media\\archive\\c.jpg', 2)")
        jvm.exec("INSERT INTO sync_keep_list (kind, name) VALUES ('photoalbum', 'Été'), ('photo-hand', 'media/archive/b.jpg')")
        com.akashicrecords.sync.FileSync.applyKeptLists(s)
        jvm.exec("INSERT INTO sync_keep (path, keep) VALUES ('media/archive/c.jpg', 1)") // kept by hand before (no mark)
        HubPhotos.followKeptAlbums(s)
        assertEquals(listOf("media/archive/a.jpg", "media/archive/b.jpg", "media/archive/c.jpg"), kept())
        jvm.exec("UPDATE Photo SET AlbumId = 2 WHERE Id IN (1, 2)") // moved to an album not kept
        assertTrue(HubPhotos.followKeptAlbums(s))
        assertEquals(listOf("media/archive/b.jpg", "media/archive/c.jpg"), kept()) // b was kept by hand, c never came from the album
    }
}
