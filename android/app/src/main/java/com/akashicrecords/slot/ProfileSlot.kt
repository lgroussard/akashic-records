package com.akashicrecords.slot

import android.content.Context
import com.akashicrecords.data.AkashicDatabase
import java.io.File
import java.util.concurrent.ConcurrentHashMap

/**
 * The data root of this process: the default one (filesDir, plain Room `akashic.db`, media under their own names),
 * or a profile slot, chosen once when the process starts (MainActivity, after [ProfileSlotSession] handed the key
 * over) and never changed afterwards: leaving a slot restarts the process.
 *
 * A slot lives in `filesDir/compute/models/.cache/<slotId>/`, as on the PC under `<exe>\compute\models\.cache\`:
 * its database is `d` (SQLCipher, see AkashicDatabase), every other file is stored under a keyed name: the
 * relative path it would have in the default layout ("media\photos\x.jpg") becomes `<hh>/<62 hex>`, the 64 hex
 * being HMAC-SHA256(nameKey, normalised path) (ProfileSlotKey.keyedName), and its content is in the SlotFile
 * format (DataFiles). Since those names say nothing, the slot database lists the stored relative paths
 * (`file_index`, same table as the PC's) for the few callers that look through a folder.
 *
 * The key is only ever in this process's memory: never in a file, a preference or an intent.
 */
object ProfileSlot {
    @Volatile
    private var key: ProfileSlotKey? = null

    val active: Boolean get() = key != null

    internal fun key(): ProfileSlotKey? = key

    fun slotsFolder(context: Context) = File(context.applicationContext.filesDir, "compute/models/.cache")

    fun folder(context: Context, slotId: String) = File(slotsFolder(context), slotId)

    fun databaseFile(context: Context, k: ProfileSlotKey) = File(folder(context, k.slotId), "d")

    /** A slot exists once its folder holds its database. */
    fun exists(context: Context, k: ProfileSlotKey) = databaseFile(context, k).isFile

    /** Selects the slot for this process. Only once, before any data is read or written. */
    @Synchronized
    fun enter(context: Context, k: ProfileSlotKey) {
        check(key == null) { "data root already chosen" }
        folder(context, k.slotId).mkdirs()
        key = k
    }

    // Full paths handed out in the slot, back to the relative path they stand for (their names are keyed).
    private val storedPaths = ConcurrentHashMap<String, String>()

    /** The keyed file of a relative path of the default layout. Only in a slot. */
    fun file(context: Context, relative: String): File {
        val k = checkNotNull(key)
        val name = k.keyedName(relative)
        val f = File(File(folder(context, k.slotId), name.substring(0, 2)), name.substring(2))
        storedPaths[f.path] = relative
        return f
    }

    /** The relative path a slot file was resolved from, or null (not in a slot, or not one of its files). */
    fun storedPathOf(file: File): String? = if (key == null) null else storedPaths[file.path]

    /** The name a file has in the app (its extension, its edit markers), whatever its name on disk. */
    fun displayName(file: File): String =
        storedPathOf(file)?.replace('\\', '/')?.substringAfterLast('/') ?: file.name

    // ---- file_index (slot only) -------------------------------------------------------------------------

    internal const val INDEX_DDL = "CREATE TABLE IF NOT EXISTS file_index (key TEXT PRIMARY KEY, path TEXT NOT NULL)"

    /** Records a stored relative path (see [listStored]). No-op outside a slot. */
    fun register(context: Context, relative: String) {
        if (key == null) return
        AkashicDatabase.get(context).openHelper.writableDatabase
            .execSQL("INSERT OR REPLACE INTO file_index (key, path) VALUES (?, ?)", arrayOf<Any?>(ProfileSlotKey.normalise(relative), relative))
        SlotObjects.notePending(relative)
    }

    fun unregister(context: Context, relative: String) {
        if (key == null) return
        AkashicDatabase.get(context).openHelper.writableDatabase
            .execSQL("DELETE FROM file_index WHERE key = ?", arrayOf<Any?>(ProfileSlotKey.normalise(relative)))
    }

    /**
     * In a slot: the stored relative paths that are in [folder] (as stored, ending with a separator, or empty) and
     * whose name starts with [namePrefix] (case ignored), as folder + name. Empty outside a slot.
     */
    fun listStored(context: Context, folder: String, namePrefix: String): List<String> {
        if (key == null) return emptyList()
        val want = ProfileSlotKey.normalise(folder)
        val result = ArrayList<String>()
        AkashicDatabase.get(context).openHelper.readableDatabase.query("SELECT path FROM file_index").use { c ->
            while (c.moveToNext()) {
                val stored = c.getString(0)
                val normalised = ProfileSlotKey.normalise(stored)
                val cut = normalised.lastIndexOf('/') + 1
                if (normalised.substring(0, cut) != want) continue
                val name = stored.replace('\\', '/').substringAfterLast('/')
                if (name.startsWith(namePrefix, ignoreCase = true)) result.add(folder + name)
            }
        }
        return result
    }
}
