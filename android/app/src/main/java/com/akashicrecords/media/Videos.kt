package com.akashicrecords.media

import android.graphics.Bitmap
import android.media.MediaDataSource
import android.media.MediaMetadataRetriever
import com.akashicrecords.slot.DataFiles
import com.akashicrecords.slot.ProfileSlot
import com.akashicrecords.slot.SlotFile
import java.io.File

/**
 * Videos are stored like pictures (same folders, same rows): a row is a video when its stored path has a video
 * extension. As the PC's MediaKinds.
 */
object Videos {
    val EXTENSIONS = setOf("mp4", "mov", "m4v", "webm", "mkv", "3gp")

    fun isVideo(path: String?): Boolean {
        if (path.isNullOrBlank()) return false
        val name = path.replace('\\', '/').substringAfterLast('/')
        return name.substringAfterLast('.', "").lowercase() in EXTENSIONS
    }

    /** The extension (without the dot) of a video MIME type, or null. */
    fun extensionOfMime(mime: String?): String? = when (mime?.lowercase()?.substringBefore(';')?.trim()) {
        "video/mp4" -> "mp4"
        "video/quicktime" -> "mov"
        "video/x-m4v" -> "m4v"
        "video/webm" -> "webm"
        "video/x-matroska", "video/mkv" -> "mkv"
        "video/3gpp" -> "3gp"
        else -> null
    }

    /** The extension of a video from its first bytes (ISO BMFF "ftyp", Matroska/WebM EBML), or null. */
    fun extensionOfHead(head: ByteArray): String? {
        if (head.size >= 12 && head[4] == 'f'.code.toByte() && head[5] == 't'.code.toByte() && head[6] == 'y'.code.toByte() && head[7] == 'p'.code.toByte()) {
            val brand = String(head, 8, 4, Charsets.ISO_8859_1)
            return when {
                brand == "qt  " -> "mov"
                brand.startsWith("3g") -> "3gp"
                brand == "M4V " -> "m4v"
                brand.startsWith("hei") || brand.startsWith("mif") || brand.startsWith("avi") -> null // HEIC / AVIF pictures
                else -> "mp4"
            }
        }
        if (head.size >= 4 && head[0] == 0x1A.toByte() && head[1] == 0x45.toByte() && head[2] == 0xDF.toByte() && head[3] == 0xA3.toByte()) {
            return if (String(head, Charsets.ISO_8859_1).contains("webm")) "webm" else "mkv"
        }
        return null
    }

    /** A frame of the video (at about 1 s, else the first) at most [maxSide] pixels on its long side, or null. */
    fun poster(file: File, maxSide: Int): Bitmap? = runCatching {
        if (ProfileSlot.active) {
            val stream = DataFiles.openSeekable(file) ?: return@runCatching null
            frameOf(stream, maxSide)
        } else {
            if (!file.isFile) return@runCatching null
            val r = MediaMetadataRetriever()
            try {
                r.setDataSource(file.path)
                frame(r, maxSide)
            } finally {
                r.release()
            }
        }
    }.getOrNull()

    /** The same from a decrypting stream (closed here); the retriever reads it in place, nothing goes to disk. */
    fun frameOf(stream: SlotFile.SlotInputStream, maxSide: Int): Bitmap? {
        val source = StreamSource(stream)
        val r = MediaMetadataRetriever()
        try {
            r.setDataSource(source)
            return frame(r, maxSide)
        } finally {
            runCatching { r.release() }
            source.close()
        }
    }

    private fun frame(r: MediaMetadataRetriever, maxSide: Int): Bitmap? {
        val f = r.getFrameAtTime(1_000_000, MediaMetadataRetriever.OPTION_CLOSEST_SYNC)
            ?: r.getFrameAtTime(0, MediaMetadataRetriever.OPTION_CLOSEST_SYNC)
            ?: return null
        val scale = maxSide.toFloat() / maxOf(f.width, f.height)
        if (scale >= 1f) return f
        val small = Bitmap.createScaledBitmap(f, maxOf(1, (f.width * scale).toInt()), maxOf(1, (f.height * scale).toInt()), true)
        if (small !== f) f.recycle()
        return small
    }

    /** A seekable decrypted stream as a MediaDataSource (random reads from the retriever's thread). */
    private class StreamSource(private val stream: SlotFile.SlotInputStream) : MediaDataSource() {
        override fun readAt(position: Long, buffer: ByteArray, offset: Int, size: Int): Int = synchronized(this) {
            if (position >= stream.length) return -1
            stream.seek(position)
            stream.read(buffer, offset, size)
        }

        override fun getSize(): Long = stream.length

        override fun close() = synchronized(this) { stream.close() }
    }
}
