package com.akashicrecords.slot

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.security.GeneralSecurityException
import java.security.SecureRandom

/**
 * The keys and formats of a slot's keyed store on the hub against the PC's (src/AkashicRecords.Storage.SmokeTest
 * prints these vectors; the sealed samples were written by the PC's CacheKeys).
 */
class SlotCacheFormatTest {
    private val keys by lazy { ProfileSlotKey.derive("correct horse battery staple").cacheKeys }

    private fun hex(b: ByteArray) = ProfileSlotKey.hex(b, b.size)

    @Test
    fun keysMatchThePcVectors() {
        assertEquals("c339fdcd79335ea4d761b07900832044", keys.storeId)
        assertEquals("c6067dd649e27a431c721471b4fc558369cf34c7818217e37db48266efe86af7", keys.proof)
        assertEquals("c56c8f365ef2edfccc2ea76805279fd1a6b2ae2eb914f8963c030f00bf207065", hex(keys.rowKey))
        assertEquals("e07d5884f7ee141fb5b49a6311651cc852e2cb4073004903b708328d32aa77d4", hex(keys.rowIdKey))
        assertEquals("7646b3dd3e910ac18008db45e8cdf5e80e794a68b280738039005c69e2c8e163", keys.rowId("Recipe", "s1"))
    }

    @Test
    fun opensWhatThePcSealed() {
        assertEquals("{\"t\":1}", String(keys.open("xtkbVwNSWqMxJcrJEw+2W7Z5CzsYmXMNMgOxcAyGQGJGB6k=", "k"), Charsets.UTF_8))
        assertEquals("media/a.jpg", keys.openLabel("n", "wr6S0kc6LS3Yon+mahTUq+3zjaqqgHOCO7rtN+L+8k66dwTgJjAW"))
        assertNull("a label is bound to its object", keys.openLabel("other", "wr6S0kc6LS3Yon+mahTUq+3zjaqqgHOCO7rtN+L+8k66dwTgJjAW"))
    }

    @Test
    fun sealedTextIsBoundToItsAadAndKey() {
        val sealed = keys.seal("payload".toByteArray(), "a")
        assertEquals("payload", String(keys.open(sealed, "a")))
        try { keys.open(sealed, "b"); fail("other aad accepted") } catch (e: GeneralSecurityException) { }
        val other = ProfileSlotKey.derive("another one").cacheKeys
        try { other.open(sealed, "a"); fail("other key accepted") } catch (e: GeneralSecurityException) { }
        assertTrue("a new nonce every time", keys.seal("x".toByteArray(), "a") != keys.seal("x".toByteArray(), "a"))
    }

    @Test
    fun base64MatchesTheStandard() {
        val r = SecureRandom()
        for (n in 0..40) {
            val b = ByteArray(n).also { r.nextBytes(it) }
            val text = Base64Text.encode(b)
            assertEquals(java.util.Base64.getEncoder().encodeToString(b), text)
            assertArrayEquals(b, Base64Text.decode(text))
        }
        try { Base64Text.decode("ab=c"); fail("bad padding accepted") } catch (e: IllegalArgumentException) { }
    }

    @Test
    fun slotFileReadsFromMemory() {
        val key = ByteArray(32).also { SecureRandom().nextBytes(it) }
        val plain = ByteArray(150_000).also { SecureRandom().nextBytes(it) }
        val bytes = SlotFile.encrypt(plain, key)
        assertArrayEquals(plain, SlotFile.readBytes(bytes, key))
        SlotFile.openRead(bytes, key).use { s ->
            s.seek(100_000)
            val part = ByteArray(1000)
            var off = 0
            while (off < part.size) off += s.read(part, off, part.size - off)
            assertArrayEquals(plain.copyOfRange(100_000, 101_000), part)
        }
        bytes[SlotFile.HEADER_SIZE + 70_000] = (bytes[SlotFile.HEADER_SIZE + 70_000].toInt() xor 1).toByte()
        try { SlotFile.readBytes(bytes, key); fail("changed byte accepted") } catch (e: java.io.IOException) { }
    }

    @Test
    fun hubOnlyKinds() {
        assertTrue(SlotObjects.isHubOnly("media\\archive\\x.jpg"))
        assertTrue(SlotObjects.isHubOnly("/Books/a.epub"))
        assertTrue(SlotObjects.isHubOnly("tickets/t.pdf"))
        assertTrue(SlotObjects.isHubOnly("references/r.jpg"))
        assertFalse(SlotObjects.isHubOnly("config\\config.json"))
        assertFalse(SlotObjects.isHubOnly("mediathing/x"))
    }
}
