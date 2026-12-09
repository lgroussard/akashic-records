package com.akashicrecords.archives

import android.content.Context
import android.net.Uri
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.sync.MusicFiles
import com.akashicrecords.slot.DataFiles
import com.akashicrecords.slot.ProfileSlot
import com.akashicrecords.sync.FileSync
import java.io.InputStream
import java.security.MessageDigest

/**
 * « Déjà dans les Archives ? »: the content fingerprints (SHA-256) of the photos in the Archives (not those in the
 * Corbeille), so an import skips a picture already there, whatever its name. The sync's own fingerprint of a file is
 * used when it has one (photos kept on the server only included), the others are read once. Same check as the PC
 * (Persistence/ArchiveDuplicates.cs). Build it off the main thread.
 */
class ArchiveDuplicates private constructor(private val hashes: MutableSet<String>) {
    operator fun contains(hash: String) = hash in hashes

    /** After an import: the same picture twice in one batch is kept once. */
    fun add(hash: String) { hashes += hash }

    companion object {
        suspend fun load(context: Context, db: AkashicDatabase): ArchiveDuplicates {
            val known = HashMap<String, String>()
            // In a profile slot the files are stored encrypted: their own content is read instead.
            if (!ProfileSlot.active) runCatching {
                val sql = db.openHelper.writableDatabase
                FileSync.ensureSchema(sql)
                sql.query("SELECT Path, Hash FROM sync_file").use { c ->
                    while (c.moveToNext()) {
                        val path = FileSync.normalize(c.getString(0)) ?: continue
                        known[MusicFiles.key(path)] = c.getString(1).lowercase()
                    }
                }
            }
            val hashes = HashSet<String>()
            for (photo in db.photoDao().getAll()) {
                known[MusicFiles.key(photo.ImagePath)]?.let { hashes += it; continue }
                val file = MediaFiles.resolve(context, photo.ImagePath) ?: continue
                runCatching { if (DataFiles.exists(file)) DataFiles.openRead(file).use { hashes += hashOf(it) } }
            }
            return ArchiveDuplicates(hashes)
        }

        fun hashOf(input: InputStream): String {
            val digest = MessageDigest.getInstance("SHA-256")
            val buffer = ByteArray(64 * 1024)
            while (true) {
                val n = input.read(buffer)
                if (n < 0) break
                digest.update(buffer, 0, n)
            }
            return digest.digest().joinToString("") { "%02x".format(it) }
        }

        /** The fingerprint of a picture about to be imported; null when it cannot be read. */
        fun hashOf(context: Context, uri: Uri): String? =
            runCatching { context.contentResolver.openInputStream(uri)!!.use { hashOf(it) } }.getOrNull()
    }
}
