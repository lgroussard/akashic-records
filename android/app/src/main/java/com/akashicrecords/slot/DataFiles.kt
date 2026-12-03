package com.akashicrecords.slot

import android.os.Build
import android.os.ParcelFileDescriptor
import android.system.Os
import android.system.OsConstants
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.FileInputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream

/**
 * Reads and writes of data files by [File]. Outside a slot these are plain java.io calls (callers keep their own
 * code for that case). In a profile slot every write is in the SlotFile format and decrypted bytes stay in
 * memory; a read decrypts any file in that format, and reads a file that is not (one picked outside the app) as
 * it is. As the PC's DataFiles.
 */
object DataFiles {
    private val fileKey: ByteArray? get() = ProfileSlot.key()?.fileKey

    // In a slot, a catalogue file not on disk is on the hub only (SlotObjects): read into memory from there.
    private fun remote(file: File) = fileKey != null && !file.isFile && SlotObjects.nameOf(file) != null

    fun openRead(file: File): InputStream {
        val k = fileKey
        if (k != null && SlotFile.hasHeader(file)) return SlotFile.openRead(file, k)
        if (remote(file)) return SlotObjects.openRemote(file) ?: throw java.io.FileNotFoundException("Fichier indisponible pour l'instant (serveur injoignable).")
        return FileInputStream(file)
    }

    /** In a slot: the decrypted content as a seekable stream (on disk, or read by ranges from the hub); else null. */
    fun openSeekable(file: File): SlotFile.SlotInputStream? {
        val k = fileKey ?: return null
        if (SlotFile.hasHeader(file)) return SlotFile.openRead(file, k)
        if (remote(file)) return SlotObjects.openRemote(file)
        return null
    }

    fun readBytes(file: File): ByteArray {
        val k = fileKey
        if (k != null && SlotFile.hasHeader(file)) return SlotFile.readBytes(file, k)
        if (remote(file)) return openRead(file).use { it.readBytes() }
        return file.readBytes()
    }

    /** Size of the content (the plaintext length of a slot file). */
    fun length(file: File): Long {
        val k = fileKey
        if (k != null && remote(file)) return SlotObjects.plainLength(file).coerceAtLeast(0)
        if (k == null || !SlotFile.hasHeader(file)) return file.length()
        return runCatching { SlotFile.openRead(file, k).use { it.length } }.getOrDefault(0L)
    }

    /** file.isFile, plus (in a slot) the files kept on the hub only. */
    fun exists(file: File): Boolean = if (fileKey == null) file.isFile else SlotObjects.exists(file)

    /** Deletes a stored file; in a slot the hub's copy goes too (at the next pass). */
    fun delete(file: File) {
        if (fileKey == null) file.delete() else SlotObjects.delete(file)
    }

    /** Copies a stored file to another stored path (same key: the bytes stay valid; in a slot the source may be on the hub only). */
    fun copy(from: File, to: File) {
        if (fileKey == null) from.copyTo(to, overwrite = true) else SlotObjects.copy(from, to)
    }

    fun writeBytes(file: File, bytes: ByteArray) {
        file.parentFile?.mkdirs()
        val k = fileKey
        if (k != null) SlotFile.writeBytes(file, bytes, k) else file.writeBytes(bytes)
    }

    /** Copies [input] to [file] (encrypted in a slot; read whole into memory first when its length is unknown). */
    fun copyIn(input: InputStream, file: File, length: Long = -1) {
        file.parentFile?.mkdirs()
        val k = fileKey
        if (k == null) {
            file.outputStream().use { input.copyTo(it) }
            return
        }
        if (length >= 0) {
            file.outputStream().buffered().use { SlotFile.encrypt(input, length, it, k) }
        } else {
            val bytes = input.readBytes()
            try { SlotFile.writeBytes(file, bytes, k) } finally { bytes.fill(0) }
        }
    }

    /** A stream to write [file]; in a slot the content is kept in memory and stored encrypted on close. */
    fun create(file: File): OutputStream {
        file.parentFile?.mkdirs()
        val k = fileKey ?: return file.outputStream()
        return object : ByteArrayOutputStream() {
            private var stored = false
            override fun close() {
                if (stored) return
                stored = true
                val bytes = toByteArray()
                try { SlotFile.writeBytes(file, bytes, k) } finally { bytes.fill(0); buf.fill(0) }
            }
        }
    }

    // ---- Decrypted views for the readers that need a real file (ZipFile, PdfRenderer) ----------------------

    private class View(val pfd: ParcelFileDescriptor, val modified: Long, val size: Long)

    private val views = object : LinkedHashMap<String, View>(8, 0.75f, true) {
        override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, View>): Boolean =
            (size > 3).also { if (it) runCatching { eldest.value.pfd.close() } }
    }

    /**
     * [file] as a path a ZipFile or a ParcelFileDescriptor can open. Outside a slot: [file] itself. In a slot: the
     * decrypted content in an anonymous memory file (`/proc/self/fd/<n>`, Android 11+), kept for the next calls
     * (the last three). Throws IOException where that is not possible.
     */
    fun readable(file: File): File {
        if (fileKey == null || (!SlotFile.hasHeader(file) && !remote(file))) return file
        if (Build.VERSION.SDK_INT < 30) throw IOException("Indisponible sur cette version d'Android.")
        synchronized(views) {
            views[file.path]?.takeIf { it.modified == file.lastModified() }?.let { return File("/proc/self/fd/${it.pfd.fd}") }
            views.remove(file.path)?.let { runCatching { it.pfd.close() } }
        }
        val pfd = memory()
        try {
            val fd = pfd.fileDescriptor
            val buffer = ByteArray(64 * 1024)
            var size = 0L
            openRead(file).use { input ->
                while (true) {
                    val n = input.read(buffer)
                    if (n < 0) break
                    var off = 0
                    while (off < n) off += Os.write(fd, buffer, off, n - off)
                    size += n
                }
            }
            buffer.fill(0)
            Os.lseek(fd, 0, OsConstants.SEEK_SET)
            synchronized(views) { views[file.path] = View(pfd, file.lastModified(), size) }
            return File("/proc/self/fd/${pfd.fd}")
        } catch (e: Exception) {
            runCatching { pfd.close() }
            throw if (e is IOException) e else IOException(e.message, e)
        }
    }

    /**
     * An empty file in memory to download or copy into before the content is known (a book being fetched),
     * as a path; [release] frees it. Outside a slot callers keep their own temporary file.
     */
    fun scratch(): File {
        if (Build.VERSION.SDK_INT < 30) throw IOException("Indisponible sur cette version d'Android.")
        val pfd = memory()
        val path = File("/proc/self/fd/${pfd.fd}")
        synchronized(scratches) { scratches[path.path] = pfd }
        return path
    }

    private val scratches = HashMap<String, ParcelFileDescriptor>()

    fun isScratch(file: File) = synchronized(scratches) { file.path in scratches }

    /** Frees a [scratch] file (no-op for any other file). */
    fun release(file: File) {
        synchronized(scratches) { scratches.remove(file.path) }?.let { runCatching { it.close() } }
    }

    @androidx.annotation.RequiresApi(30)
    private fun memory(): ParcelFileDescriptor {
        if (Build.VERSION.SDK_INT < 30) throw IOException("Indisponible sur cette version d'Android.")
        val raw = Os.memfd_create("m", 0)
        try {
            return ParcelFileDescriptor.dup(raw)
        } finally {
            Os.close(raw)
        }
    }
}
