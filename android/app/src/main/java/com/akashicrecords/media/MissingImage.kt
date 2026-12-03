package com.akashicrecords.media

import android.content.Context
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.slot.ProfileSlot
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.isNewLook
import com.akashicrecords.sync.FileSync
import com.akashicrecords.sync.HubClient
import com.akashicrecords.sync.MusicFiles
import com.akashicrecords.sync.SyncService
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File

/**
 * What a picture shows when its file is not on this phone (a PC import without its media, an Archives photo seen
 * from the server…): in the colours of the page it sits on (new look: the section's paper and muted ink; Classique:
 * its surface), « Pas sur ce téléphone » in readable size, and — when the phone is paired and [relativePath] is
 * known — « Toucher pour la récupérer »: the file is fetched from the server at once, then [onFetched] redraws it.
 * Small tiles (under 120 dp) say it shorter, tiny ones (under 80 dp) in two words.
 */
@Composable
internal fun MissingImage(relativePath: String?, modifier: Modifier, onFetched: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val newLook = isNewLook()
    val s = LocalSectionStyle.current
    val bg = if (newLook) s.pageAlt else Palette.Surface3
    val ink = if (newLook) s.inkMuted else Palette.TextMuted
    val action = if (newLook) s.accentInk else Palette.Accent
    val canFetch = relativePath != null && remember { SyncService.credentials(context) != null }
    var state by remember(relativePath) { mutableStateOf<String?>(null) } // null = idle, "…" = fetching, else a message
    BoxWithConstraints(
        modifier.background(bg).then(
            if (canFetch && state != "…") Modifier.clickable {
                state = "…"
                scope.launch {
                    val problem = MediaFetch.fromHub(context, relativePath!!)
                    if (problem == null) { forgetCachedImages(relativePath); state = null; onFetched() } else state = problem
                }
            } else Modifier,
        ),
        contentAlignment = Alignment.Center,
    ) {
        val tiny = maxWidth < 80.dp || maxHeight < 56.dp
        val small = maxWidth < 120.dp || maxHeight < 80.dp
        val text = TextStyle(fontSize = 12.sp, color = ink, textAlign = TextAlign.Center, lineHeight = 16.sp)
        Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(4.dp), modifier = Modifier.padding(6.dp)) {
            when {
                state == "…" -> Text("Récupération…", style = text, maxLines = 2)
                tiny -> Text(if (canFetch) "↓ Pas ici" else "Pas ici", style = text.copy(color = if (canFetch) action else ink), maxLines = 2)
                small -> {
                    Text("Pas sur ce téléphone", style = text, maxLines = 3, overflow = TextOverflow.Ellipsis)
                    if (canFetch) Text("↓ Récupérer", style = text.copy(color = action, fontWeight = FontWeight.SemiBold), maxLines = 1)
                }
                else -> {
                    Text("Image pas sur ce téléphone", style = text, maxLines = 3, overflow = TextOverflow.Ellipsis)
                    if (state != null) Text(state!!, style = text, maxLines = 3, overflow = TextOverflow.Ellipsis)
                    else if (canFetch) Text("Toucher pour la récupérer", style = text.copy(color = action, fontWeight = FontWeight.SemiBold), maxLines = 2)
                }
            }
        }
    }
}

/** One picture fetched from the server on demand (the placeholder's « Toucher pour la récupérer »). */
object MediaFetch {
    /**
     * Downloads [relativePath] from the hub into its place in the default data root, as the sync would (listed as
     * here and already sent, so it is not sent back). Null when done, else what went wrong, in plain words.
     * Never in a profile slot (not synchronised), never over an existing file.
     */
    suspend fun fromHub(context: Context, relativePath: String): String? = withContext(Dispatchers.IO) {
        if (ProfileSlot.active) return@withContext "Pas de serveur dans cet espace."
        val (url, token) = SyncService.credentials(context) ?: return@withContext "Ce téléphone n'est pas relié au serveur."
        val path = FileSync.normalize(relativePath) ?: return@withContext "Chemin d'image inconnu."
        val target = File(context.filesDir, path)
        if (target.isFile) return@withContext null
        runCatching {
            val sql = AkashicDatabase.default(context).openHelper.writableDatabase
            FileSync.ensureSchema(sql)
            val want = MusicFiles.key(path)
            val hash = sql.query("SELECT Path, Hash FROM sync_file").use { c ->
                var found: String? = null
                while (found == null && c.moveToNext()) {
                    if (FileSync.normalize(c.getString(0))?.let(MusicFiles::key) == want) found = c.getString(1).lowercase()
                }
                found
            } ?: return@withContext "Le serveur n'a pas cette image non plus."
            if (!HubClient(url, token).downloadFile(hash, target)) return@withContext "Le serveur n'a pas encore reçu cette image."
            sql.execSQL(
                "INSERT OR REPLACE INTO sync_file_local(path, size, modified, hash, uploaded) VALUES (?, ?, ?, ?, 1)",
                arrayOf<Any?>(path, target.length(), target.lastModified(), hash),
            )
            null
        }.getOrElse { "Serveur injoignable : réessaie plus tard." }
    }
}
