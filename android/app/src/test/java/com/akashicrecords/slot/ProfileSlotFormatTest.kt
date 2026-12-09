package com.akashicrecords.slot

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.io.File
import java.security.SecureRandom
import javax.crypto.SecretKeyFactory
import javax.crypto.spec.PBEKeySpec

/**
 * The phone's slot keys and file format against the PC's (src/AkashicRecords.Storage.SmokeTest prints these
 * vectors; src/test/resources/slot/pc-*.bin were written by the PC's SlotFile with the vector's fileKey).
 */
class ProfileSlotFormatTest {
    private val vector by lazy { ProfileSlotKey.derive("correct horse battery staple") }

    private fun hex(b: ByteArray) = ProfileSlotKey.hex(b, b.size)

    @Test
    fun keysMatchThePcVectors() {
        assertEquals("8da6cc7f9a97ea5bf1a587d761a9ed5948d42963ee3e4e0ad98cfaadd059440f", hex(vector.master))
        assertEquals("5e6703e23f9bdb28d4ba6186bed14a81a19ee8ccba1d082fd0033aab9053ab6e", vector.dbKeyHex)
        assertEquals("182f21d0da519ee239f48f9e7d97fc5b4891da50385d8c558fb50281d91dc25e", hex(vector.fileKey))
        assertEquals("9d7511df01482db4a2c7c5df954a4553e667731025ea8aa892b3c3be4bef0cfe", hex(vector.nameKey))
        assertEquals("7ae99b9d8840186272b60ceb", vector.slotId)
        assertEquals("23a72910338946c9e7182c7014dfa5798ab6f3b91ac7759f147c89313b797f2d", vector.keyedName("media\\covers\\a.jpg"))
    }

    @Test
    fun namesIgnoreCaseAndSeparator() {
        assertEquals(vector.keyedName("Media\\Covers\\A.jpg"), vector.keyedName("media/covers/a.jpg"))
        assertEquals(vector.keyedName("/media/covers/a.jpg"), vector.keyedName("media/covers/a.jpg"))
    }

    @Test
    fun keysReExpandFromTheMaster() {
        val again = ProfileSlotKey.fromMaster(vector.master)
        assertEquals(vector.dbKeyHex, again.dbKeyHex)
        assertEquals(vector.slotId, again.slotId)
        assertTrue(again.sameAs(vector))
    }

    @Test
    fun ownPbkdf2MatchesTheJdkOne() {
        // A non-ASCII passphrase too: the JDK's PBKDF2WithHmacSHA256 encodes chars as UTF-8, as the PC does.
        for (pass in listOf("correct horse battery staple", "pâte à crêpes ☕", "")) {
            val salt = ProfileSlotKey.SALT.toByteArray()
            val ours = ProfileSlotKey.pbkdf2Sha256(pass.toByteArray(Charsets.UTF_8), salt, 1000)
            if (pass.isEmpty()) continue // the JDK refuses an empty PBEKeySpec password
            val jdk = SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256")
                .generateSecret(PBEKeySpec(pass.toCharArray(), salt, 1000, 256)).encoded
            assertArrayEquals(jdk, ours)
        }
        assertNotEquals(ProfileSlotKey.derive("correct horse battery stapl").slotId, vector.slotId)
    }

    private fun pattern(n: Int) = ByteArray(n) { i -> ((i * 31 + 7) and 0xff).toByte() }

    @Test
    fun readsFilesWrittenByThePc() {
        val pc = resource("pc-slotfile.bin")
        assertTrue(SlotFile.hasHeader(pc))
        assertArrayEquals(pattern(150_000), SlotFile.readBytes(pc, vector.fileKey))
        assertEquals(0, SlotFile.readBytes(resource("pc-empty.bin"), vector.fileKey).size)
        // Seek across a chunk boundary, as the PC's stream does.
        SlotFile.openRead(pc, vector.fileKey).use { s ->
            s.seek(130_000)
            val part = ByteArray(10_000)
            assertEquals(10_000, s.readNBytes(part, 0, 10_000))
            assertArrayEquals(pattern(150_000).copyOfRange(130_000, 140_000), part)
        }
    }

    @Test
    fun roundTripAndLayout() {
        val key = ByteArray(32).also { SecureRandom().nextBytes(it) }
        val dir = java.nio.file.Files.createTempDirectory("tmp").toFile()
        try {
            for (size in listOf(0, 1, 65_535, 65_536, 65_537, 200_000)) {
                val plain = ByteArray(size).also { SecureRandom().nextBytes(it) }
                val f = File(dir, "f$size")
                SlotFile.writeBytes(f, plain, key)
                val chunks = (size + 65_535) / 65_536
                assertEquals(32L + size + chunks * 16L, f.length())
                val raw = f.readBytes()
                assertEquals("AKPS", String(raw, 0, 4, Charsets.US_ASCII))
                assertEquals(1, raw[4].toInt())
                assertEquals(size.toLong(), (0 until 8).fold(0L) { v, k -> v or ((raw[20 + k].toLong() and 0xff) shl (8 * k)) })
                assertEquals(65_536L, (0 until 4).fold(0L) { v, k -> v or ((raw[28 + k].toLong() and 0xff) shl (8 * k)) })
                assertArrayEquals(plain, SlotFile.readBytes(f, key))
            }
            val plain = ByteArray(200_000).also { SecureRandom().nextBytes(it) }
            val f = File(dir, "t")
            SlotFile.writeBytes(f, plain, key)
            val bytes = f.readBytes()
            bytes[32 + 70_000] = (bytes[32 + 70_000].toInt() xor 1).toByte()
            f.writeBytes(bytes)
            refused { SlotFile.readBytes(f, key) }
            f.writeBytes(bytes.copyOf(bytes.size - 5))
            refused { SlotFile.readBytes(f, key) }
            SlotFile.writeBytes(f, plain, key)
            refused { SlotFile.readBytes(f, ByteArray(32).also { SecureRandom().nextBytes(it) }) }
            f.writeBytes("not a slot file at all, long enough".toByteArray())
            assertFalse(SlotFile.hasHeader(f))
        } finally {
            dir.deleteRecursively()
        }
    }

    /** Writes, with the vector's key, the file that the PC check reads back (see the report: phone → PC). */
    @Test
    fun writesWhatThePcReads() {
        val out = File(System.getProperty("java.io.tmpdir"), "phone-slotfile.bin")
        SlotFile.writeBytes(out, pattern(100_000), vector.fileKey)
        assertArrayEquals(pattern(100_000), SlotFile.readBytes(out, vector.fileKey))
    }

    private fun refused(block: () -> Unit) {
        try {
            block(); fail("accepted")
        } catch (e: SlotFile.FormatException) {
        }
    }

    private fun resource(name: String): File =
        File(requireNotNull(javaClass.classLoader!!.getResource("slot/$name")) { "missing $name" }.toURI())
}
