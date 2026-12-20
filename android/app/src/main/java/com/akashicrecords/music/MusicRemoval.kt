package com.akashicrecords.music

import android.content.Context
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.ConfigStore
import com.akashicrecords.sync.MusicFiles
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import kotlinx.coroutines.launch

// « Supprimer partout »: a track leaves the catalogue of every device. Here its row goes (the delete travels with the
// sync) and the phone's copy of its file, when it has one; a device that receives the delete removes its own copy
// (SyncReport.removedMusic). The hub keeps the audio 30 days once no device lists it, then removes it. A file that
// cannot go now (Android refuses: a file this app did not write) is remembered: the scan does not list it again and
// tries again. Same rules as the desktop's MusicRemoval.cs.
object MusicRemoval {
    private const val PREFS = "akashic_music_removed"

    fun key(path: String) = path.replace('\\', '/').trimStart('/').lowercase()

    /** Deletes the rows (the track with its ambiances and observations), then this phone's copy of each file. */
    fun deleteEverywhere(context: Context, db: AkashicDatabase, tracks: List<com.akashicrecords.data.MusicTrack>) {
        val w = db.openHelper.writableDatabase
        for (t in tracks) {
            w.beginTransaction()
            try {
                w.execSQL("DELETE FROM TrackMood WHERE TrackId = ?", arrayOf(t.Id))
                w.execSQL("DELETE FROM PlaylistTrack WHERE TrackId = ?", arrayOf(t.Id))
                w.execSQL("DELETE FROM Reference WHERE ObservationId IN (SELECT Id FROM Observation WHERE OwnerKind = 'MusicTrack' AND OwnerId = ?)", arrayOf(t.Id))
                w.execSQL("DELETE FROM Observation WHERE OwnerKind = 'MusicTrack' AND OwnerId = ?", arrayOf(t.Id))
                w.execSQL("DELETE FROM MusicTrack WHERE Id = ?", arrayOf(t.Id))
                w.setTransactionSuccessful()
            } finally {
                w.endTransaction()
            }
        }
        removeFiles(context, tracks.map { it.FilePath })
    }

    /** This phone's copies of deleted tracks: deleted, or remembered until they can go. */
    fun removeFiles(context: Context, paths: List<String>) {
        if (paths.isEmpty()) return
        val wanted = paths.map(::key).toSet()
        val here = runCatching { MusicFiles(context, ConfigStore(context).musicFolder()).local() }.getOrDefault(emptyList())
            .filter { key(it.path) in wanted }
        val left = here.filter { f -> runCatching { context.contentResolver.delete(f.uri, null, null) > 0 }.getOrDefault(false).not() }
        if (left.isNotEmpty()) prefs(context).edit().putStringSet("paths", pendingRaw(context) + left.map { key(it.path) }).apply()
        Downloader.notifyLibraryChanged()
    }

    /** Keys the scan must leave out; their files are tried again first. */
    fun pending(context: Context): Set<String> {
        val keys = pendingRaw(context)
        if (keys.isEmpty()) return keys
        val here = runCatching { MusicFiles(context, ConfigStore(context).musicFolder()).local() }.getOrDefault(emptyList())
            .filter { key(it.path) in keys }
        val left = here.filter { f -> runCatching { context.contentResolver.delete(f.uri, null, null) > 0 }.getOrDefault(false).not() }
            .map { key(it.path) }.toSet()
        if (left != keys) prefs(context).edit().putStringSet("paths", left).apply()
        return left
    }

    private fun prefs(context: Context) = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
    private fun pendingRaw(context: Context): Set<String> = prefs(context).getStringSet("paths", emptySet())!!.toSet()
}

/** « Supprimer partout… » in a track's edit panel: asks first, then deletes everywhere and calls [onDone]. */
@androidx.compose.runtime.Composable
internal fun DeleteEverywhereAction(
    track: com.akashicrecords.data.MusicTrack,
    db: AkashicDatabase,
    onDone: () -> Unit,
    button: @androidx.compose.runtime.Composable (onClick: () -> Unit) -> Unit,
) {
    val context = androidx.compose.ui.platform.LocalContext.current
    val scope = androidx.compose.runtime.rememberCoroutineScope()
    var asking by androidx.compose.runtime.remember { androidx.compose.runtime.mutableStateOf(false) }
    button { asking = true }
    if (asking) androidx.compose.material3.AlertDialog(
        onDismissRequest = { asking = false },
        title = { androidx.compose.material3.Text("Supprimer partout ?") },
        text = {
            androidx.compose.material3.Text(
                "« ${track.Title.ifBlank { "(sans titre)" }} » quitte la musique du téléphone, du PC et du serveur " +
                    "(effacé pour de bon au bout de 30 jours). Ambiances et observations partent avec.",
            )
        },
        confirmButton = {
            androidx.compose.material3.TextButton(onClick = {
                asking = false
                scope.launch {
                    kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) { MusicRemoval.deleteEverywhere(context, db, listOf(track)) }
                    com.akashicrecords.sync.SyncService.requestSoon(context)
                    onDone()
                }
            }) { androidx.compose.material3.Text("Supprimer partout") }
        },
        dismissButton = { androidx.compose.material3.TextButton(onClick = { asking = false }) { androidx.compose.material3.Text("Annuler") } },
    )
}
