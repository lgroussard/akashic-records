package com.akashicrecords.archives

import android.content.Context
import android.media.ExifInterface
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.provider.OpenableColumns
import java.time.LocalDateTime
import java.time.ZoneId
import java.time.format.DateTimeFormatter

/**
 * When a picture or video was taken, for the Archives' import: the date inside the file first (EXIF « prise de vue »
 * for photos; the recording date for videos), else the date in its file name (PhotoNameDate), else none. Same order as
 * the PC (Views/PhotoTakenDate.cs). Returned as stored in Photo.TakenDate ("yyyy-MM-ddTHH:mm:ss"). Off the main thread.
 */
object PhotoTakenDate {
    private val stored = DateTimeFormatter.ofPattern("yyyy-MM-dd'T'HH:mm:ss")
    private val exif = DateTimeFormatter.ofPattern("yyyy:MM:dd HH:mm:ss")
    private val video = DateTimeFormatter.ofPattern("yyyyMMdd'T'HHmmss")

    fun read(context: Context, uri: Uri): String? =
        (inside(context, uri) ?: displayName(context, uri)?.let(PhotoNameDate::parse))?.format(stored)

    private fun inside(context: Context, uri: Uri): LocalDateTime? {
        val type = context.contentResolver.getType(uri).orEmpty()
        if (type.startsWith("video/")) return runCatching {
            val r = MediaMetadataRetriever()
            try {
                r.setDataSource(context, uri)
                // "20240512T143322.000Z": in UTC, shown in this phone's time.
                val raw = r.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DATE) ?: return null
                LocalDateTime.parse(raw.take(15), video).atZone(ZoneId.of("UTC"))
                    .withZoneSameInstant(ZoneId.systemDefault()).toLocalDateTime()
            } finally { r.release() }
        }.getOrNull()?.takeIf { it.year >= 1990 }
        return runCatching {
            context.contentResolver.openInputStream(uri)!!.use { s ->
                val e = ExifInterface(s)
                (e.getAttribute(ExifInterface.TAG_DATETIME_ORIGINAL) ?: e.getAttribute(ExifInterface.TAG_DATETIME))
                    ?.let { LocalDateTime.parse(it.trim().take(19), exif) }
            }
        }.getOrNull()?.takeIf { it.year >= 1990 }
    }

    private fun displayName(context: Context, uri: Uri): String? = runCatching {
        context.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { c ->
            if (c.moveToFirst()) c.getString(0) else null
        }
    }.getOrNull() ?: uri.lastPathSegment
}
