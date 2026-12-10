package com.akashicrecords.archives

import android.content.Context
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.UnusedMedia
import com.akashicrecords.media.ImageEdits
import com.akashicrecords.slot.ProfileSlot
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import java.util.concurrent.atomic.AtomicBoolean

/**
 * A photo removed for good on another device (its 30 days in the bin over, « Supprimer définitivement ») arrives here
 * as a pulled delete: its row goes, its file stayed. After a sync this removes, from the default store's
 * media/archive folder only, the files no row names any more (UnusedMedia.sweepTargets says which, with its
 * safeguards). Never in a profile slot, never outside that folder.
 */
object ArchiveSweep {
    private const val FOLDER = "media/archive/"
    private val running = AtomicBoolean(false)

    suspend fun runSoon(context: Context) = withContext(Dispatchers.IO) {
        if (ProfileSlot.active) return@withContext
        if (!running.compareAndSet(false, true)) return@withContext
        try {
            runCatching {
                val app = context.applicationContext
                val s = AkashicDatabase.default(app).openHelper.writableDatabase
                // A kept album renamed on another device stays kept; a photo moved out of one is no longer kept for it.
                if (runCatching { HubPhotos.followKeptAlbums(s) }.getOrDefault(false)) com.akashicrecords.sync.SyncService.runNow(app)
                val dir = File(app.filesDir, FOLDER).takeIf { it.isDirectory } ?: return@runCatching
                val canonical = dir.canonicalFile
                val files = dir.listFiles()?.filter { it.isFile }?.map { it.name to it.lastModified() } ?: return@runCatching
                val gone = UnusedMedia.sweepTargets(s, ImageEdits.imageColumns, FOLDER, files, System.currentTimeMillis())
                for (name in gone) {
                    val f = File(dir, name)
                    if (f.canonicalFile.parentFile == canonical && f.isFile) f.delete()
                }
                if (gone.isNotEmpty()) android.util.Log.i("ArchiveSweep", "${gone.size} fichier(s) de photos supprimées ailleurs retirés")
            }
        } finally {
            running.set(false)
        }
    }
}
