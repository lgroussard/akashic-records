package com.akashicrecords.media

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import android.util.LruCache
import android.webkit.MimeTypeMap
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.material3.Text
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import java.util.UUID
import com.akashicrecords.slot.DataFiles
import com.akashicrecords.slot.ProfileSlot

// Mobile counterpart of the desktop MediaStorage. The app files dir plays the role of the
// desktop <exe> folder: media lives in <filesDir>/media/<sub>/<guid>.<ext>, and the DB stores
// the same relative form as the desktop ("media\photos\<guid>.jpg"), so paths imported from
// the PC resolve as soon as the matching media files are imported too.
object MediaFiles {
    // In a profile slot the same relative paths are stored in the database, but the files are under keyed names
    // with keyed content (slot.ProfileSlot, slot.DataFiles): read them through openRead / decode, write them
    // through store / DataFiles.
    fun resolve(context: Context, relative: String?): File? {
        if (relative.isNullOrBlank()) return null
        if (ProfileSlot.active) return ProfileSlot.file(context, relative)
        return resolveDefault(context, relative)
    }

    /** Where [relative] is in the default data root, whatever this process's root (the home-screen widgets). */
    fun resolveDefault(context: Context, relative: String?): File? {
        if (relative.isNullOrBlank()) return null
        val clean = relative.replace('\\', '/').trimStart('/')
        return File(context.filesDir, clean)
    }

    /** The content of a stored file (decrypted in a slot). */
    fun openRead(file: File): java.io.InputStream = DataFiles.openRead(file)

    /** The name the file has in the app (in a slot, from the relative path it was resolved from). */
    fun nameOf(file: File): String = ProfileSlot.displayName(file)

    /**
     * Writes a stored file at [relative] by [write] (a JPEG being encoded, a copy): the default root writes
     * `<file>.part` then renames it, as before; a slot encrypts it in memory and records it in its file index.
     */
    fun store(context: Context, relative: String, write: (java.io.OutputStream) -> Unit): File {
        val target = requireNotNull(resolve(context, relative))
        target.parentFile?.mkdirs()
        if (ProfileSlot.active) {
            DataFiles.create(target).use(write)
            ProfileSlot.register(context, relative)
            return target
        }
        val part = File(target.path + ".part")
        part.outputStream().use(write)
        if (!part.renameTo(target)) { part.delete(); error("Impossible d'écrire le fichier.") }
        return target
    }

    /**
     * The files of the folder of [relative] whose name starts with [prefix], as (name, file). Default root: the
     * folder listing; slot: its file index.
     */
    fun listNear(context: Context, relative: String, prefix: String): List<Pair<String, File>> {
        val i = maxOf(relative.lastIndexOf('\\'), relative.lastIndexOf('/'))
        val dir = relative.substring(0, i + 1)
        if (ProfileSlot.active) {
            return ProfileSlot.listStored(context, dir, prefix).mapNotNull { rel -> resolve(context, rel)?.let { rel.substring(dir.length) to it } }
        }
        return resolve(context, relative)?.parentFile?.listFiles()?.filter { it.name.startsWith(prefix) }?.map { it.name to it } ?: emptyList()
    }

    private val knownExtensions = setOf("jpg", "jpeg", "png", "webp", "gif", "bmp", "heic", "heif", "tif", "tiff", "avif", "pdf") + Videos.EXTENSIONS

    /** The extension (with its dot) a picked file is stored under: its name's, else its MIME type's, else its first bytes'. */
    private fun extensionOf(context: Context, source: Uri): String {
        val resolver = context.contentResolver
        val name = runCatching {
            resolver.query(source, arrayOf(android.provider.OpenableColumns.DISPLAY_NAME), null, null, null)?.use { c ->
                if (c.moveToFirst() && !c.isNull(0)) c.getString(0) else null
            }
        }.getOrNull() ?: source.lastPathSegment
        name?.substringAfterLast('.', "")?.lowercase()?.takeIf { it in knownExtensions }?.let { return ".$it" }
        val mime = resolver.getType(source)
        Videos.extensionOfMime(mime)?.let { return ".$it" }
        if (mime != null && !mime.startsWith("video/")) MimeTypeMap.getSingleton().getExtensionFromMimeType(mime)?.let { return ".$it" }
        val head = runCatching {
            resolver.openInputStream(source)?.use { s -> ByteArray(64).let { b -> val n = s.read(b); if (n > 0) b.copyOf(n) else ByteArray(0) } }
        }.getOrNull() ?: ByteArray(0)
        Videos.extensionOfHead(head)?.let { return ".$it" }
        return ".jpg"
    }

    /** The size of a picked file, or -1 when the provider does not say it. */
    private fun sizeOf(context: Context, source: Uri): Long = runCatching {
        context.contentResolver.query(source, arrayOf(android.provider.OpenableColumns.SIZE), null, null, null)?.use { c ->
            if (c.moveToFirst() && !c.isNull(0)) c.getLong(0) else null
        }
    }.getOrNull() ?: -1L

    // Copies a picked image or video into media/<sub>/ and returns the relative path for the DB. Streamed: a video of
    // a few GB is never held in memory.
    fun import(context: Context, source: Uri, sub: String): String {
        val resolver = context.contentResolver
        val ext = extensionOf(context, source)
        if (ProfileSlot.active) {
            val relative = "media\\$sub\\" + UUID.randomUUID().toString().replace("-", "") + ext
            val target = requireNotNull(resolve(context, relative))
            // The encrypted format states the length first: counted by a first read when the provider does not say it.
            var length = sizeOf(context, source)
            if (length < 0) length = resolver.openInputStream(source)!!.use { s -> var n = 0L; val b = ByteArray(64 * 1024); while (true) { val r = s.read(b); if (r < 0) break; n += r }; n }
            resolver.openInputStream(source)!!.use { input -> DataFiles.copyIn(input, target, length) }
            ProfileSlot.register(context, relative)
            return relative
        }
        // An early import of the PC's data could leave an empty FILE where this folder goes: moved aside first.
        for (d in listOf(File(context.filesDir, "media"), File(context.filesDir, "media/$sub"))) {
            if (d.isFile) { if (d.length() == 0L) d.delete() else d.renameTo(File(d.path + ".ancien")) }
        }
        val dir = File(context.filesDir, "media/$sub").apply { mkdirs() }
        val name = UUID.randomUUID().toString().replace("-", "") + ext
        resolver.openInputStream(source)!!.use { input ->
            File(dir, name).outputStream().use { input.copyTo(it) }
        }
        return "media\\$sub\\$name"
    }

    fun delete(context: Context, relative: String?) {
        resolve(context, relative)?.let { f -> if (ProfileSlot.active) DataFiles.delete(f) else if (f.isFile) f.delete() }
        if (relative != null && ProfileSlot.active) ProfileSlot.unregister(context, relative)
    }

    // Default root: the file read by path, as always. Slot: read through the decrypting stream.
    internal fun decodeFile(file: File, options: BitmapFactory.Options): Bitmap? =
        if (!ProfileSlot.active) BitmapFactory.decodeFile(file.path, options)
        else runCatching { DataFiles.openRead(file).buffered(64 * 1024).use { BitmapFactory.decodeStream(it, null, options) } }.getOrNull()

    // Downsampled decode, like the desktop's DecodePixelWidth.
    fun decode(file: File, maxSide: Int): Bitmap? {
        // A grid tile of a picture kept on the hub only: its small preview, when it has one.
        if (ProfileSlot.active && maxSide <= 400 && !file.isFile) {
            com.akashicrecords.slot.SlotObjects.readThumbnail(file)?.let { b -> BitmapFactory.decodeByteArray(b, 0, b.size)?.let { return it } }
        }
        if (!DataFiles.exists(file)) return null
        if (Videos.isVideo(nameOf(file))) return Videos.poster(file, maxSide)
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        decodeFile(file, bounds)
        var sample = 1
        while (bounds.outWidth / (sample * 2) >= maxSide || bounds.outHeight / (sample * 2) >= maxSide) sample *= 2
        return decodeFile(file, BitmapFactory.Options().apply { inSampleSize = sample })?.let { upright(file, it) }
    }

    /** The EXIF orientation of a stored picture (1 = normal), read from its header (decrypted in a slot). */
    fun orientation(file: File): Int = runCatching {
        val e = if (!ProfileSlot.active) android.media.ExifInterface(file.path) else DataFiles.openRead(file).use { android.media.ExifInterface(it) }
        e.getAttributeInt(android.media.ExifInterface.TAG_ORIENTATION, android.media.ExifInterface.ORIENTATION_NORMAL)
    }.getOrDefault(android.media.ExifInterface.ORIENTATION_NORMAL)

    /** [bmp] decoded from [file] as stored, turned upright when the camera tagged a rotation (the bitmap itself when not). */
    fun upright(file: File, bmp: Bitmap): Bitmap {
        val turn = ExifTurn.of(orientation(file)) ?: return bmp
        val m = android.graphics.Matrix()
        if (turn.degrees != 0) m.postRotate(turn.degrees.toFloat())
        if (turn.mirror) m.postScale(-1f, 1f)
        val turned = runCatching { Bitmap.createBitmap(bmp, 0, 0, bmp.width, bmp.height, m, true) }.getOrNull() ?: return bmp
        if (turned !== bmp) bmp.recycle()
        return turned
    }

    /**
     * A decode of [file] of at most [maxPixels] pixels (halving the size until it fits), or null when that would
     * not give a long side above [longerThan] (no gain over what is already shown).
     */
    fun decodeWithin(file: File, maxPixels: Long, longerThan: Int): Bitmap? {
        if (!DataFiles.exists(file)) return null
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        decodeFile(file, bounds)
        if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return null
        var sample = 1
        while ((bounds.outWidth.toLong() / sample) * (bounds.outHeight.toLong() / sample) > maxPixels) sample *= 2
        if (maxOf(bounds.outWidth, bounds.outHeight) / sample <= longerThan) return null
        return decodeFile(file, BitmapFactory.Options().apply { inSampleSize = sample })?.let { upright(file, it) }
    }
}

// Decoded images kept in memory, so a cover or a photo is read and decoded once instead of every time it
// scrolls back into view or its screen is reopened. Keyed by path + size; the file's modification time rides
// along so a replaced file (same path) is decoded again. Bounded to an eighth of the app's heap (48 MB at
// most): the least recently shown images are dropped first.
private class CachedImage(val image: ImageBitmap, val bytes: Int, val modified: Long)

private val imageCache = object : LruCache<String, CachedImage>(
    (Runtime.getRuntime().maxMemory() / 8).coerceAtMost(48L * 1024 * 1024).toInt(),
) {
    override fun sizeOf(key: String, value: CachedImage) = value.bytes
}

// Shows a media image stored under a desktop-style relative path, or a placeholder when the
// file is not on the phone (e.g. a PC-imported entry whose media were not imported).
@Composable
fun LocalImage(relativePath: String?, modifier: Modifier = Modifier, maxSide: Int = 1024, crop: Boolean = true) {
    val context = LocalContext.current
    // No picture at all (nothing stored): a plain tile, not « pas sur ce téléphone ».
    if (relativePath.isNullOrBlank()) {
        Box(modifier.background(if (com.akashicrecords.style.isNewLook()) com.akashicrecords.style.LocalSectionStyle.current.pageAlt else Palette.Surface3))
        return
    }
    FileImage("$relativePath", modifier, maxSide, crop, relativePath = relativePath) { MediaFiles.resolve(context, relativePath) }
}

/** Drops the memory-cached images of the file [relativePath] (any size; `\` and `/` alike, case ignored). */
fun forgetCachedImages(relativePath: String) {
    val want = relativePath.replace('\\', '/').trimStart('/').lowercase()
    for (key in imageCache.snapshot().keys) {
        if (key.substringBeforeLast('|').replace('\\', '/').trimStart('/').lowercase() == want) imageCache.remove(key)
    }
}

/** The memory-cached image of [name] at [maxSide], if it was shown recently (no file access). */
fun cachedImage(name: String, maxSide: Int): ImageBitmap? = imageCache.get("$name|$maxSide")?.image

/**
 * [name] at [maxSide] from the memory cache, else read from the file that [file] finds, decoded and cached.
 * Null when there is no such file.
 */
internal suspend fun loadCachedImage(name: String, maxSide: Int, file: suspend () -> File?): ImageBitmap? =
    withContext(Dispatchers.IO) {
        val key = "$name|$maxSide"
        val f = runCatching { file() }.getOrNull()?.takeIf { DataFiles.exists(it) } ?: return@withContext null
        val modified = f.lastModified()
        (imageCache.get(key)?.takeIf { it.modified == modified }
            ?: MediaFiles.decode(f, maxSide)?.let { CachedImage(it.asImageBitmap(), it.byteCount, modified) }
                ?.also { imageCache.put(key, it) })?.image
    }

/**
 * An image read from a file that [file] finds (possibly fetching it first), decoded once and kept in memory
 * under [name]. [placeholder] shows while nothing is decoded yet (null: an empty tile, then "image absente").
 */
@Composable
fun FileImage(
    name: String,
    modifier: Modifier = Modifier,
    maxSide: Int = 1024,
    crop: Boolean = true,
    placeholder: ImageBitmap? = null,
    /** The picture's stored path: lets the placeholder fetch it from the server when it is not here. */
    relativePath: String? = null,
    file: suspend () -> File?,
) {
    val key = "$name|$maxSide"
    var attempt by remember(key) { mutableStateOf(0) }
    // Starts on the cached image when there is one: no placeholder flash, no decode.
    var image by remember(key) { mutableStateOf(imageCache.get(key)?.image) }
    var missing by remember(key) { mutableStateOf(false) }
    LaunchedEffect(key, attempt) {
        image = loadCachedImage(name, maxSide, file)
        missing = image == null
    }
    val shown = image ?: placeholder
    if (shown != null) {
        Image(
            shown,
            contentDescription = null,
            contentScale = if (crop) ContentScale.Crop else ContentScale.Fit,
            modifier = modifier,
        )
    } else {
        if (missing) MissingImage(relativePath, modifier) { attempt++ }
        else Box(modifier.background(if (com.akashicrecords.style.isNewLook()) com.akashicrecords.style.LocalSectionStyle.current.pageAlt else Palette.Surface3))
    }
}
