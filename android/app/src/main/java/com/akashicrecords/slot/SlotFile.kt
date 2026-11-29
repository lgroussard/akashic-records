package com.akashicrecords.slot

import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.EOFException
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.io.RandomAccessFile
import java.security.GeneralSecurityException
import java.security.SecureRandom
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * At-rest format of a file kept in a profile slot, identical to the PC's SlotFile
 * (AkashicRecords.Infrastructure/Storage/SlotFile.cs). Chunked AES-256-GCM, integers little-endian unless said otherwise:
 * ```
 * header, 32 bytes:
 *   0..3    magic  "AKPS"
 *   4       version = 1
 *   5..7    zero
 *   8..19   file nonce, 12 random bytes (new for every write)
 *   20..27  plaintext length, uint64 LE
 *   28..31  chunk size, uint32 LE (65536 when written here; readers take it from the header, 1..16 MiB)
 * then ceil(length / chunkSize) chunks, chunk i = ciphertext (chunkSize bytes, the last one shorter) || 16-byte tag
 *   key   = fileKey, nonce = file nonce with bytes 8..11 XORed with uint32 BIG-endian i, AAD = the 32 header bytes
 * ```
 * An empty file is the header alone. Chunk i starts at 32 + i * (chunkSize + 16).
 */
object SlotFile {
    const val HEADER_SIZE = 32
    const val TAG_SIZE = 16
    const val DEFAULT_CHUNK_SIZE = 64 * 1024
    const val VERSION: Byte = 1
    private const val MAX_CHUNK_SIZE = 16 * 1024 * 1024
    private val MAGIC = byteArrayOf(0x41, 0x4B, 0x50, 0x53)
    private val random = SecureRandom()

    /** Not in this format, cut, tampered with, or another key. */
    class FormatException(message: String, cause: Throwable? = null) : IOException(message, cause)

    /** True when the file exists and starts with this format's magic and version. */
    fun hasHeader(file: File): Boolean = try {
        RandomAccessFile(file, "r").use { f ->
            val head = ByteArray(5)
            f.length() >= 5 && run { f.readFully(head); true } && isHeader(head)
        }
    } catch (e: IOException) {
        false
    }

    private fun isHeader(head: ByteArray) =
        head.size >= 5 && head[0] == MAGIC[0] && head[1] == MAGIC[1] && head[2] == MAGIC[2] && head[3] == MAGIC[3] && head[4] == VERSION

    fun encryptedSize(length: Long, chunkSize: Int = DEFAULT_CHUNK_SIZE): Long =
        HEADER_SIZE + length + ((length + chunkSize - 1) / chunkSize) * TAG_SIZE

    /** Encrypts exactly [length] bytes of [source] into [destination], chunk by chunk. */
    fun encrypt(source: InputStream, length: Long, destination: OutputStream, key: ByteArray) {
        require(length >= 0)
        val header = ByteArray(HEADER_SIZE)
        MAGIC.copyInto(header)
        header[4] = VERSION
        val nonce = ByteArray(12).also { random.nextBytes(it) }
        nonce.copyInto(header, 8)
        putLongLe(header, 20, length)
        putIntLe(header, 28, DEFAULT_CHUNK_SIZE)
        destination.write(header)

        val secret = SecretKeySpec(key, "AES")
        val plain = ByteArray(DEFAULT_CHUNK_SIZE)
        var done = 0L
        var i = 0
        try {
            while (done < length) {
                val n = minOf(DEFAULT_CHUNK_SIZE.toLong(), length - done).toInt()
                readFully(source, plain, n)
                val cipher = Cipher.getInstance("AES/GCM/NoPadding")
                cipher.init(Cipher.ENCRYPT_MODE, secret, GCMParameterSpec(TAG_SIZE * 8, chunkNonce(header, i)))
                cipher.updateAAD(header)
                destination.write(cipher.doFinal(plain, 0, n)) // ciphertext || tag
                done += n
                i++
            }
        } finally {
            plain.fill(0)
        }
    }

    fun encrypt(plain: ByteArray, key: ByteArray): ByteArray {
        val out = ByteArrayOutputStream(encryptedSize(plain.size.toLong()).toInt())
        encrypt(ByteArrayInputStream(plain), plain.size.toLong(), out, key)
        return out.toByteArray()
    }

    /** Writes [plain] encrypted at [file] (replacing it). */
    fun writeBytes(file: File, plain: ByteArray, key: ByteArray) = file.writeBytes(encrypt(plain, key))

    /** The decrypted content as a stream (seekable through [SlotInputStream.seek]). Throws [FormatException]. */
    fun openRead(file: File, key: ByteArray): SlotInputStream = SlotInputStream(FileSource(RandomAccessFile(file, "r")), key)

    /** The same over bytes already in memory (an object fetched from the hub, see SlotObjects). */
    fun openRead(bytes: ByteArray, key: ByteArray): SlotInputStream = SlotInputStream(BytesSource(bytes), key)

    fun readBytes(bytes: ByteArray, key: ByteArray): ByteArray = openRead(bytes, key).use { s ->
        ByteArray(s.length.toInt()).also { readFully(s, it, it.size) }
    }

    /** Where a [SlotInputStream] reads its encrypted bytes. */
    internal interface Source {
        fun length(): Long
        fun seek(pos: Long)
        fun readFully(b: ByteArray, off: Int = 0, len: Int = b.size)
        fun close()
    }

    private class FileSource(private val f: RandomAccessFile) : Source {
        override fun length() = f.length()
        override fun seek(pos: Long) = f.seek(pos)
        override fun readFully(b: ByteArray, off: Int, len: Int) = f.readFully(b, off, len)
        override fun close() = f.close()
    }

    private class BytesSource(private val bytes: ByteArray) : Source {
        private var at = 0L
        override fun length() = bytes.size.toLong()
        override fun seek(pos: Long) { at = pos }
        override fun readFully(b: ByteArray, off: Int, len: Int) {
            if (at + len > bytes.size) throw EOFException("source ended early")
            System.arraycopy(bytes, at.toInt(), b, off, len)
            at += len
        }
        override fun close() {}
    }

    fun readBytes(file: File, key: ByteArray): ByteArray = openRead(file, key).use { s ->
        if (s.length > Int.MAX_VALUE - 16) throw FormatException("too large")
        ByteArray(s.length.toInt()).also { readFully(s, it, it.size) }
    }

    internal fun chunkNonce(header: ByteArray, index: Int): ByteArray {
        val nonce = header.copyOfRange(8, 20)
        nonce[8] = (nonce[8].toInt() xor (index ushr 24)).toByte()
        nonce[9] = (nonce[9].toInt() xor (index ushr 16)).toByte()
        nonce[10] = (nonce[10].toInt() xor (index ushr 8)).toByte()
        nonce[11] = (nonce[11].toInt() xor index).toByte()
        return nonce
    }

    private fun readFully(s: InputStream, into: ByteArray, n: Int) {
        var off = 0
        while (off < n) {
            val r = s.read(into, off, n - off)
            if (r < 0) throw EOFException("source ended early")
            off += r
        }
    }

    private fun putLongLe(b: ByteArray, at: Int, v: Long) { for (k in 0 until 8) b[at + k] = (v ushr (8 * k)).toByte() }
    private fun putIntLe(b: ByteArray, at: Int, v: Int) { for (k in 0 until 4) b[at + k] = (v ushr (8 * k)).toByte() }
    private fun longLe(b: ByteArray, at: Int): Long { var v = 0L; for (k in 7 downTo 0) v = (v shl 8) or (b[at + k].toLong() and 0xff); return v }
    private fun intLe(b: ByteArray, at: Int): Long { var v = 0L; for (k in 3 downTo 0) v = (v shl 8) or (b[at + k].toLong() and 0xff); return v }

    /** Read-only decrypting view of a slot file; each chunk is authenticated before any of its bytes is returned. */
    class SlotInputStream internal constructor(private val file: Source, key: ByteArray) : InputStream() {
        private val header = ByteArray(HEADER_SIZE)
        private val chunkSize: Int
        val length: Long
        private val secret = SecretKeySpec(key, "AES")
        private val cipherBuf: ByteArray
        private var plain: ByteArray = ByteArray(0)
        private var loadedChunk = -1L
        private var position = 0L
        private var mark = 0L

        init {
            try {
                if (file.length() < HEADER_SIZE) throw FormatException("not a slot file")
                file.readFully(header)
                if (!isHeader(header)) throw FormatException("not a slot file")
                length = longLe(header, 20)
                val size = intLe(header, 28)
                if (size <= 0 || size > MAX_CHUNK_SIZE || length < 0) throw FormatException("bad slot file header")
                chunkSize = size.toInt()
                if (file.length() != encryptedSize(length, chunkSize)) throw FormatException("slot file truncated")
                cipherBuf = ByteArray(chunkSize + TAG_SIZE)
            } catch (e: Exception) {
                file.close()
                throw if (e is IOException) e else FormatException("unreadable", e)
            }
        }

        val positionInPlain: Long get() = position

        fun seek(to: Long) {
            require(to >= 0)
            position = to
        }

        override fun read(): Int {
            val one = ByteArray(1)
            return if (read(one, 0, 1) <= 0) -1 else one[0].toInt() and 0xff
        }

        override fun read(b: ByteArray, off: Int, len: Int): Int {
            if (len == 0) return 0
            if (position >= length) return -1
            var total = 0
            var o = off
            var left = len
            while (left > 0 && position < length) {
                val chunk = position / chunkSize
                load(chunk)
                val inChunk = (position - chunk * chunkSize).toInt()
                val n = minOf(left, plain.size - inChunk)
                System.arraycopy(plain, inChunk, b, o, n)
                o += n; left -= n; total += n; position += n
            }
            return total
        }

        override fun skip(n: Long): Long {
            if (n <= 0) return 0
            val to = minOf(length, position + n)
            val skipped = to - position
            position = to
            return skipped
        }

        override fun available(): Int = minOf(Int.MAX_VALUE.toLong(), length - position).toInt()

        override fun markSupported() = true
        override fun mark(readlimit: Int) { mark = position }
        override fun reset() { position = mark }

        private fun load(chunk: Long) {
            if (chunk == loadedChunk) return
            val n = minOf(chunkSize.toLong(), length - chunk * chunkSize).toInt()
            file.seek(HEADER_SIZE + chunk * (chunkSize + TAG_SIZE.toLong()))
            file.readFully(cipherBuf, 0, n + TAG_SIZE)
            loadedChunk = -1
            plain.fill(0)
            plain = try {
                val cipher = Cipher.getInstance("AES/GCM/NoPadding")
                cipher.init(Cipher.DECRYPT_MODE, secret, GCMParameterSpec(TAG_SIZE * 8, chunkNonce(header, chunk.toInt())))
                cipher.updateAAD(header)
                cipher.doFinal(cipherBuf, 0, n + TAG_SIZE)
            } catch (e: GeneralSecurityException) {
                throw FormatException("slot file refused", e)
            }
            loadedChunk = chunk
        }

        override fun close() {
            plain.fill(0)
            file.close()
        }
    }
}
