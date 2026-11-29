package com.akashicrecords.slot

import java.io.EOFException
import java.io.IOException

/**
 * The encrypted bytes of a large object on the hub, read by ranges (HTTP Range) instead of whole: a [SlotFile.Source]
 * for [SlotFile.SlotInputStream], which decrypts and checks each 64 KiB chunk it needs. The object is cut into blocks
 * of [chunksPerBlock] whole chunks (the 32-byte header apart), so one request brings whole chunks; the last [keep]
 * blocks stay in memory (about 1 MiB each). A seek costs at most one request; nothing is written to disk.
 *
 * [fetch] (offset, length) returns exactly that many bytes of the object or throws IOException.
 */
internal class RangeSource(
    private val size: Long,
    private val fetch: (Long, Int) -> ByteArray,
    chunkSize: Int = SlotFile.DEFAULT_CHUNK_SIZE,
    chunksPerBlock: Int = 16,
    private val keep: Int = 4,
) : SlotFile.Source {
    private val blockSize: Long = (chunkSize + SlotFile.TAG_SIZE).toLong() * chunksPerBlock
    private var position = 0L
    private val blocks = object : LinkedHashMap<Long, ByteArray>(8, 0.75f, true) {
        override fun removeEldestEntry(eldest: MutableMap.MutableEntry<Long, ByteArray>) = size > keep
    }

    /** Requests made so far (tests). */
    var requests = 0
        private set

    override fun length() = size

    override fun seek(pos: Long) { position = pos }

    override fun readFully(b: ByteArray, off: Int, len: Int) {
        if (position < 0 || position + len > size) throw EOFException("source ended early")
        var o = off
        var left = len
        while (left > 0) {
            val (index, start) = blockOf(position)
            val block = block(index, start)
            val inBlock = (position - start).toInt()
            val n = minOf(left, block.size - inBlock)
            System.arraycopy(block, inBlock, b, o, n)
            o += n; left -= n; position += n
        }
    }

    // Block -1 is the header; block i >= 0 starts at 32 + i * blockSize.
    private fun blockOf(pos: Long): Pair<Long, Long> =
        if (pos < SlotFile.HEADER_SIZE) -1L to 0L
        else ((pos - SlotFile.HEADER_SIZE) / blockSize).let { it to SlotFile.HEADER_SIZE + it * blockSize }

    private fun block(index: Long, start: Long): ByteArray {
        blocks[index]?.let { return it }
        val n = if (index < 0) minOf(SlotFile.HEADER_SIZE.toLong(), size).toInt() else minOf(blockSize, size - start).toInt()
        requests++
        val bytes = fetch(start, n)
        if (bytes.size != n) throw IOException("range of ${bytes.size} bytes instead of $n")
        blocks[index] = bytes
        return bytes
    }

    override fun close() { blocks.clear() }
}
