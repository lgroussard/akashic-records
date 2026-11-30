package com.akashicrecords.papers

import com.akashicrecords.slot.CacheKeys
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.nio.file.Files

/** The phone's documents store on its own (no hub): sealed on disk, read back, changed, deleted; another phrase sees nothing. */
class PapersStoreTest {
    @Test
    fun sealedReadBackChangedAndDeleted() = runBlocking {
        val dir = Files.createTempDirectory("papers").toFile()
        try {
            val keys = CacheKeys(PapersKey.derive("une phrase de test"))
            val store = PapersStore(dir, keys) { null }
            val content = "%PDF-1.4 passeport de test".toByteArray()
            val doc = store.add(content, "Passeport", "Identité", ".PDF", "2031-05-02", "")
            assertEquals(".pdf", doc.ext)
            assertTrue(dir.listFiles()!!.all { f -> !String(f.readBytes(), Charsets.ISO_8859_1).contains("asseport") })

            val again = PapersStore(dir, CacheKeys(PapersKey.derive("une phrase de test"))) { null }
            assertEquals(listOf("Passeport"), again.docs.map { it.title })
            assertArrayEquals(content, again.read(again.docs[0]))

            again.update(again.docs[0].copy(title = "Passeport (renouvelé)"))
            assertEquals("Passeport (renouvelé)", PapersStore(dir, keys) { null }.docs[0].title)

            assertTrue(PapersStore(dir, CacheKeys(PapersKey.derive("une autre phrase"))) { null }.docs.isEmpty())

            again.delete(doc.id)
            assertTrue(PapersStore(dir, keys) { null }.docs.isEmpty())
            assertFalse(dir.listFiles()!!.any { it.name == keys.keyed("file\n" + doc.file) })
        } finally {
            dir.deleteRecursively()
        }
    }
}
