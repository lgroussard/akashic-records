package com.akashicrecords.slot

import com.akashicrecords.media.Videos
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.io.IOException
import java.util.Random

/** Ranged reads of a large slot object (RangeSource under SlotInputStream), against an object kept in memory. */
class SlotRangesTest {
    private val key = ByteArray(32) { (it * 7 + 1).toByte() }

    private fun sample(size: Int) = ByteArray(size).also { Random(42).nextBytes(it) }

    private class Hub(val bytes: ByteArray) {
        var fetched = 0L
        val ranges = ArrayList<Pair<Long, Int>>()
        fun fetch(offset: Long, length: Int): ByteArray {
            ranges += offset to length
            fetched += length
            return bytes.copyOfRange(offset.toInt(), offset.toInt() + length)
        }
    }

    @Test
    fun readsAnyRangeWithoutFetchingTheWhole() {
        val plain = sample(5 * 1024 * 1024 + 12345) // 5 MiB and a short last chunk
        val hub = Hub(SlotFile.encrypt(plain, key))
        val source = RangeSource(hub.bytes.size.toLong(), hub::fetch)
        SlotFile.SlotInputStream(source, key).use { s ->
            assertEquals(plain.size.toLong(), s.length)
            val random = Random(7)
            repeat(40) {
                val at = random.nextInt(plain.size)
                val n = minOf(1 + random.nextInt(200_000), plain.size - at)
                s.seek(at.toLong())
                val got = ByteArray(n)
                var done = 0
                while (done < n) { val r = s.read(got, done, n - done); assertTrue(r > 0); done += r }
                assertArrayEquals(plain.copyOfRange(at, at + n), got)
            }
            // The end of the file (where an mp4 often keeps its index), then the start again.
            s.seek(plain.size - 10L)
            val tail = ByteArray(10)
            assertEquals(10, s.read(tail))
            assertArrayEquals(plain.copyOfRange(plain.size - 10, plain.size), tail)
            assertEquals(-1, s.read(ByteArray(1)))
        }
        // Each request is the header or whole chunks: 32 + i * 16 * (64 KiB + 16).
        val stride = (SlotFile.DEFAULT_CHUNK_SIZE + SlotFile.TAG_SIZE).toLong()
        for ((offset, length) in hub.ranges) {
            if (offset == 0L) assertEquals(32, length)
            else {
                assertEquals(0L, (offset - SlotFile.HEADER_SIZE) % (16 * stride))
                assertTrue(length <= 16 * stride)
            }
        }
    }

    @Test
    fun sequentialReadFetchesEachBlockOnce() {
        val plain = sample(3 * 1024 * 1024)
        val hub = Hub(SlotFile.encrypt(plain, key))
        val source = RangeSource(hub.bytes.size.toLong(), hub::fetch)
        val back = SlotFile.SlotInputStream(source, key).use { it.readBytes() }
        assertArrayEquals(plain, back)
        assertEquals(hub.bytes.size.toLong(), hub.fetched)
        assertEquals(1 + (hub.bytes.size - 32 + 16 * 65552 - 1) / (16 * 65552), source.requests)
    }

    @Test
    fun tamperedChunkIsRefused() {
        val plain = sample(400_000)
        val bytes = SlotFile.encrypt(plain, key)
        bytes[32 + 3 * 65552 + 5] = (bytes[32 + 3 * 65552 + 5].toInt() xor 1).toByte()
        val hub = Hub(bytes)
        SlotFile.SlotInputStream(RangeSource(bytes.size.toLong(), hub::fetch), key).use { s ->
            s.seek(0)
            s.read(ByteArray(1000)) // chunk 0 fine
            s.seek(3L * 65536)
            try { s.read(ByteArray(10)); fail("tampered chunk read") } catch (e: IOException) { }
        }
    }

    @Test
    fun videoKinds() {
        assertTrue(Videos.isVideo("media\\archive\\a.MP4"))
        assertTrue(Videos.isVideo("media/photos/b.mkv"))
        assertFalse(Videos.isVideo("media\\archive\\a.jpg"))
        assertFalse(Videos.isVideo("media\\x.mp4\\a"))
        assertEquals("mov", Videos.extensionOfHead(byteArrayOf(0, 0, 0, 20) + "ftypqt  ".toByteArray()))
        assertEquals("mp4", Videos.extensionOfHead(byteArrayOf(0, 0, 0, 20) + "ftypisom".toByteArray()))
        assertNull(Videos.extensionOfHead(byteArrayOf(0, 0, 0, 20) + "ftypheic".toByteArray()))
        assertEquals("webm", Videos.extensionOfHead(byteArrayOf(0x1A, 0x45, 0xDF.toByte(), 0xA3.toByte()) + "....webm".toByteArray()))
        assertEquals("mkv", Videos.extensionOfMime("video/x-matroska"))
    }
}
