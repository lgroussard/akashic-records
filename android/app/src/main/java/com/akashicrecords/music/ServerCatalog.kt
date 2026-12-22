package com.akashicrecords.music

import com.akashicrecords.style.*
import com.akashicrecords.sortedByFrench
import android.content.Context
import android.net.Uri
import android.os.Build
import android.provider.MediaStore
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.IntentSenderRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.clickable
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.ui.draw.clip
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.MusicTrack
import com.akashicrecords.sync.FileSync
import com.akashicrecords.sync.MusicFiles
import com.akashicrecords.sync.SyncService
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** One track of the shared catalogue, seen from this phone. */
class CatalogTrack(
    val track: MusicTrack,
    val key: String,
    val uri: Uri?,          // its file on this phone, when it is here
    val onServer: Boolean,  // the hub holds its file: it can be fetched
    val wanted: Boolean,    // chosen for this phone, not here yet
) {
    val onPhone get() = uri != null
}

class CatalogMood(val id: Int, val name: String, val trackIds: Set<Int>)

/** The music catalogue (every track known to the hub) and this phone's choice for each one. */
object MusicCatalog {
    fun load(context: Context, db: AkashicDatabase, folder: String): List<CatalogTrack> {
        val sql = db.openHelper.writableDatabase
        FileSync.ensureSchema(sql)
        val local = MusicFiles(context, folder).local().associate { MusicFiles.key(it.path) to it.uri }
        // Keys are folded in Kotlin (SQLite's lower() leaves accented capitals alone).
        val listed = sql.query("SELECT Path FROM sync_file").use { c -> buildSet { while (c.moveToNext()) add(MusicFiles.key(c.getString(0))) } }
        val keep = sql.query("SELECT path FROM sync_keep WHERE keep = 1").use { c -> buildSet { while (c.moveToNext()) add(c.getString(0)) } }
        return db.openHelper.readableDatabase.let {
            sql.query("SELECT Id, FilePath, Title, Artist, DurationSeconds, CoverImagePath, Album, AddedAt FROM MusicTrack").use { c ->
                buildList {
                    while (c.moveToNext()) {
                        val t = MusicTrack(
                            Id = c.getInt(0), FilePath = c.getString(1), Title = c.getString(2), Artist = c.getString(3),
                            DurationSeconds = if (c.isNull(4)) null else c.getDouble(4), CoverImagePath = if (c.isNull(5)) null else c.getString(5),
                            Album = c.getString(6), AddedAt = c.getString(7),
                        )
                        val key = MusicFiles.key(t.FilePath)
                        val uri = local[key]
                        add(CatalogTrack(t, key, uri, key in listed, key in keep && uri == null))
                    }
                }
            }
        }
    }

    fun setKeep(db: AkashicDatabase, keys: List<String>, keep: Boolean) {
        val sql = db.openHelper.writableDatabase
        keys.forEach { FileSync.setKeep(sql, it, keep) }
    }

    /** The ambiances, each with the ids of its tracks. */
    fun moods(db: AkashicDatabase): List<CatalogMood> {
        val sql = db.openHelper.writableDatabase
        val links = sql.query("SELECT MoodId, TrackId FROM TrackMood").use { c ->
            buildMap<Int, MutableSet<Int>> { while (c.moveToNext()) getOrPut(c.getInt(0)) { mutableSetOf() }.add(c.getInt(1)) }
        }
        return sql.query("SELECT Id, Name FROM Mood ORDER BY Name").use { c ->
            buildList { while (c.moveToNext()) add(CatalogMood(c.getInt(0), c.getString(1), links[c.getInt(0)] ?: emptySet())) }
        }
    }

    /** Whole lists kept on this phone: albums by name, ambiances by id (see FileSync.applyKeptLists). */
    fun keptAlbums(db: AkashicDatabase) = FileSync.keptLists(db.openHelper.writableDatabase, "album")
    fun keptMoods(db: AkashicDatabase) = FileSync.keptLists(db.openHelper.writableDatabase, "mood").mapNotNull { it.toIntOrNull() }.toSet()
    fun setKeepAlbum(db: AkashicDatabase, album: String, keep: Boolean) = FileSync.setKeepList(db.openHelper.writableDatabase, "album", album, keep)
    fun setKeepMood(db: AkashicDatabase, id: Int, keep: Boolean) = FileSync.setKeepList(db.openHelper.writableDatabase, "mood", id.toString(), keep)
}

// The "Hors ligne" tab of the music section: every track of the catalogue, and for each one whether its file lives
// on this phone. Any track the hub holds can be played without being here (HubStream); "Garder" fetches it (on
// Wi-Fi) so it also plays without network, "Retirer" takes it off this phone only. A whole album or ambiance
// can be kept: the choice is remembered and covers the titles added to it later.
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun ServerCatalogPanel(db: AkashicDatabase, folder: String) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var items by remember { mutableStateOf<List<CatalogTrack>>(emptyList()) }
    var search by remember { mutableStateOf("") }
    var here by remember { mutableStateOf(false) }
    var open by remember { mutableStateOf<Set<String>>(emptySet()) }
    val sync by SyncService.state.collectAsState()
    val synced by SyncService.dataVersion.collectAsState()
    val library by Downloader.libraryVersion.collectAsState()

    var moods by remember { mutableStateOf<List<CatalogMood>>(emptyList()) }
    var keptAlbums by remember { mutableStateOf<Set<String>>(emptySet()) }
    var keptMoods by remember { mutableStateOf<Set<Int>>(emptySet()) }

    suspend fun reload() {
        class Loaded(val items: List<CatalogTrack>, val moods: List<CatalogMood>, val albums: Set<String>, val moodIds: Set<Int>)
        val l = withContext(Dispatchers.IO) {
            runCatching { Loaded(MusicCatalog.load(context, db, folder), MusicCatalog.moods(db), MusicCatalog.keptAlbums(db), MusicCatalog.keptMoods(db)) }.getOrNull()
        } ?: return
        items = l.items; moods = l.moods; keptAlbums = l.albums; keptMoods = l.moodIds
    }
    LaunchedEffect(synced, library, sync.busy, folder) { reload() }

    // Removing a file that the app did not create itself needs the system's own confirmation. The tracks stop
    // being kept only once it is given: refused, they stay on the phone and stay kept (sync would not fetch them
    // back otherwise, and the list would say « Garder » for a file still there).
    var pendingForget by remember { mutableStateOf<List<String>>(emptyList()) }
    val confirmDelete = rememberLauncherForActivityResult(ActivityResultContracts.StartIntentSenderForResult()) { result ->
        val keys = pendingForget
        pendingForget = emptyList()
        scope.launch {
            if (result.resultCode == android.app.Activity.RESULT_OK && keys.isNotEmpty())
                withContext(Dispatchers.IO) { MusicCatalog.setKeep(db, keys, false) }
            Downloader.notifyLibraryChanged()
            reload()
        }
    }

    fun keep(list: List<CatalogTrack>) = scope.launch {
        withContext(Dispatchers.IO) { MusicCatalog.setKeep(db, list.map { it.key }, true) }
        reload()
        // Straight away, without waiting for the background scheduler; what does not fit in one run is
        // carried on by it (SyncService re-queues itself while tracks are left to fetch).
        SyncService.run(context)
        SyncService.requestSoon(context)
        reload()
    }

    fun forget(list: List<CatalogTrack>) = scope.launch {
        val uris = list.mapNotNull { it.uri }
        if (uris.isNotEmpty() && Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            // Not on the phone (only wanted): no file to confirm, no longer kept at once.
            val notHere = list.filter { it.uri == null }.map { it.key }
            if (notHere.isNotEmpty()) withContext(Dispatchers.IO) { MusicCatalog.setKeep(db, notHere, false) }
            pendingForget = list.filter { it.uri != null }.map { it.key }
            confirmDelete.launch(IntentSenderRequest.Builder(MediaStore.createDeleteRequest(context.contentResolver, uris).intentSender).build())
            reload()
            return@launch
        }
        withContext(Dispatchers.IO) { MusicCatalog.setKeep(db, list.map { it.key }, false) }
        if (uris.isNotEmpty()) {
            withContext(Dispatchers.IO) { uris.forEach { runCatching { context.contentResolver.delete(it, null, null) } } }
            Downloader.notifyLibraryChanged()
        }
        reload()
    }

    // A whole list: remembered, so the titles added to it later arrive by themselves.
    fun keepAlbum(album: String, tracks: List<CatalogTrack>) = scope.launch {
        withContext(Dispatchers.IO) { MusicCatalog.setKeepAlbum(db, album, true) }
        keep(tracks.filter { !it.onPhone })
    }

    fun keepMood(m: CatalogMood) = scope.launch {
        withContext(Dispatchers.IO) { MusicCatalog.setKeepMood(db, m.id, true) }
        keep(items.filter { it.track.Id in m.trackIds && !it.onPhone })
    }

    // No longer kept: its tracks leave this phone, except those another kept list still holds.
    fun unkeep(album: String?, mood: CatalogMood?) = scope.launch {
        withContext(Dispatchers.IO) {
            album?.let { MusicCatalog.setKeepAlbum(db, it, false) }
            mood?.let { MusicCatalog.setKeepMood(db, it.id, false) }
        }
        val albumsLeft = keptAlbums - setOfNotNull(album)
        val moodIdsLeft = moods.filter { it.id in keptMoods && it.id != mood?.id }.flatMap { it.trackIds }.toSet()
        forget(items.filter { (album != null && it.track.Album == album) || (mood != null && it.track.Id in mood.trackIds) }
            .filter { it.track.Album !in albumsLeft && it.track.Id !in moodIdsLeft })
    }

    val shown = items
        .filter { it.onPhone == here }
        .filter { search.isBlank() || it.track.Title.contains(search, true) || it.track.Artist.contains(search, true) || it.track.Album.contains(search, true) }
    val albums = shown.groupBy { it.track.Album.ifBlank { "Sans album" } }.toSortedMap(String.CASE_INSENSITIVE_ORDER)
    val waiting = items.count { it.wanted }
    val wifi = remember(sync.busy) { MusicFiles(context, folder).allowedNow }

    val newLook = musicNewLook
    val gap = if (newLook) com.akashicrecords.style.LocalSectionStyle.current.base.grid else 4.dp
    Column(Modifier.fillMaxSize().padding(horizontal = musicSide)) {
        val status = when {
            !sync.paired -> "Ce téléphone n'est pas relié au serveur (Plus → Réglages → Synchronisation)."
            waiting > 0 && !wifi -> "$waiting titre(s) à récupérer : en attente d'une connexion."
            waiting > 0 -> "$waiting titre(s) en cours de récupération…"
            else -> "${items.count { it.onPhone }} titre(s) gardé(s) sur ce téléphone, ${items.size} au catalogue. Les autres se lisent depuis le serveur."
        }
        // Classique: the state on top. Nouveau (mockup): the search first, the state as a quiet line under the filters.
        if (!newLook) MusicNote(status)
        MusicSearchBox(search, { search = it }, "Titre, artiste, album", Modifier.fillMaxWidth())
        Row(Modifier.padding(top = gap), verticalAlignment = Alignment.CenterVertically) {
            MusicFilter("Pas sur ce téléphone", !here) { here = false }
            Spacer(Modifier.width(8.dp))
            MusicFilter("Sur ce téléphone", here) { here = true }
        }
        if (moods.isNotEmpty()) {
            Row(Modifier.fillMaxWidth().padding(top = gap).horizontalScroll(rememberScrollState()), verticalAlignment = Alignment.CenterVertically) {
                MusicNote("Ambiances gardées :")
                moods.forEach { m ->
                    Spacer(Modifier.width(6.dp))
                    val kept = m.id in keptMoods
                    MusicFilter("${m.name} (${m.trackIds.size})", kept) { if (kept) unkeep(null, m) else keepMood(m) }
                }
            }
        }
        if (newLook) MusicNote(status, Modifier.padding(top = gap))

        if (newLook) {
            OfflineListNew(
                albums, keptAlbums, open, here,
                onToggle = { album -> open = if (album in open) open - album else open + album },
                onKeepAlbum = { raw, tracks -> keepAlbum(raw, tracks) },
                onUnkeepAlbum = { raw -> unkeep(raw, null) },
                onKeep = { keep(listOf(it)) },
                onForget = { forget(it) },
            )
            return@Column
        }

        LazyColumn(Modifier.fillMaxSize()) {
            albums.forEach { (album, tracks) ->
                item(key = "album:$album") {
                    val raw = tracks.first().track.Album
                    val kept = raw in keptAlbums
                    Row(Modifier.fillMaxWidth().clickable { open = if (album in open) open - album else open + album }, verticalAlignment = Alignment.CenterVertically) {
                        Text(
                            (if (album in open) "▾ " else "▸ ") + (if (kept) "★ " else "") + album + "  (${tracks.size})",
                            fontWeight = FontWeight.Bold, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f),
                        )
                        when {
                            kept -> TextButton(onClick = { unkeep(raw, null) }) { Text("Ne plus garder") }
                            here -> Row {
                                TextButton(onClick = { keepAlbum(raw, tracks) }) { Text("Garder l'album") }
                                TextButton(onClick = { forget(tracks) }) { Text("Retirer") }
                            }
                            else -> TextButton(onClick = { keepAlbum(raw, tracks) }) { Text("Garder l'album") }
                        }
                    }
                }
                if (album in open) {
                    tracks.sortedByFrench { it.track.Title }.forEach { t ->
                        item(key = "track:${t.track.Id}") {
                            Row(Modifier.fillMaxWidth().padding(start = 14.dp), verticalAlignment = Alignment.CenterVertically) {
                                Column(Modifier.weight(1f)) {
                                    Text(t.track.Title, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                    if (t.track.Artist.isNotBlank()) Text(t.track.Artist, fontSize = 11.sp, color = MusicInk.textMuted, maxLines = 1)
                                }
                                when {
                                    t.onPhone -> TextButton(onClick = { forget(listOf(t)) }) { Text("Retirer") }
                                    t.wanted -> TextButton(onClick = { forget(listOf(t)) }) { Text("En attente ✕") }
                                    t.onServer -> TextButton(onClick = { keep(listOf(t)) }) { Text("Garder") }
                                    else -> Text("pas encore sur le serveur", fontSize = 11.sp, color = MusicInk.textFaint)
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

// Hors ligne in the Nouveau look (Musique-Bibliotheque.dc.html, 4th phone): each album with its cover square,
// « 12 titres · 4 sur ce téléphone » (or « gardé sur ce téléphone » in pink), its action as a pill; opened, its titles
// with « Garder » (white), « Retirer » / « En attente ✕ » (outlined) or « pas encore sur le serveur ».
@Composable
private fun ColumnScope.OfflineListNew(
    albums: Map<String, List<CatalogTrack>>,
    keptAlbums: Set<String>,
    open: Set<String>,
    here: Boolean,
    onToggle: (String) -> Unit,
    onKeepAlbum: (String, List<CatalogTrack>) -> Unit,
    onUnkeepAlbum: (String) -> Unit,
    onKeep: (CatalogTrack) -> Unit,
    onForget: (List<CatalogTrack>) -> Unit,
) {
    val s = com.akashicrecords.style.LocalSectionStyle.current
    val g = s.base.grid
    LazyColumn(Modifier.fillMaxWidth().weight(1f), contentPadding = androidx.compose.foundation.layout.PaddingValues(top = g, bottom = g * 2)) {
        if (albums.isEmpty()) item {
            MusicNote(if (here) "Rien de gardé sur ce téléphone pour l'instant." else "Tout le catalogue est déjà sur ce téléphone.", Modifier.padding(vertical = g * 2))
        }
        albums.forEach { (album, tracks) ->
            val isOpen = album in open
            item(key = "album:$album") {
                val raw = tracks.first().track.Album
                val kept = raw in keptAlbums
                val onPhone = tracks.count { it.onPhone }
                Row(
                    Modifier.fillMaxWidth().padding(vertical = g / 2).clip(s.cardShape)
                        .background(if (isOpen) s.card else androidx.compose.ui.graphics.Color.Transparent)
                        .clickable { onToggle(album) }.padding(g),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    AlbumSquare(album, g * 6, tracks.firstNotNullOfOrNull { it.track.CoverImagePath?.takeIf(String::isNotBlank) })
                    Spacer(Modifier.width(g * 1.5f))
                    MusicTwoLines(
                        album,
                        if (kept) "gardé sur ce téléphone"
                        else (if (tracks.size == 1) "1 titre" else "${tracks.size} titres") + if (onPhone in 1 until tracks.size) " · $onPhone sur ce téléphone" else "",
                        Modifier.weight(1f), bold = true, subAccent = kept,
                    )
                    Spacer(Modifier.width(g))
                    when {
                        kept -> MusicAction("Ne plus garder", { onUnkeepAlbum(raw) })
                        here -> Row(horizontalArrangement = Arrangement.spacedBy(g / 2)) {
                            MusicAction("Retirer", { onForget(tracks) })
                            MusicAction("Garder", { onKeepAlbum(raw, tracks) }, primary = true)
                        }
                        else -> MusicAction("Garder l'album", { onKeepAlbum(raw, tracks) }, primary = true)
                    }
                }
            }
            if (isOpen) {
                tracks.sortedByFrench { it.track.Title }.forEach { t ->
                    item(key = "track:${t.track.Id}") {
                        Row(Modifier.fillMaxWidth().padding(start = g * 2, end = g, top = g / 4, bottom = g / 4), verticalAlignment = Alignment.CenterVertically) {
                            val length = t.track.DurationSeconds?.toInt()?.let { "%d:%02d".format(it / 60, it % 60) }
                            MusicTwoLines(t.track.Title, listOfNotNull(t.track.Artist.takeIf { it.isNotBlank() }, length).joinToString(" · ").ifEmpty { null }, Modifier.weight(1f))
                            Spacer(Modifier.width(g))
                            when {
                                t.onPhone -> MusicAction("Retirer", { onForget(listOf(t)) })
                                t.wanted -> MusicAction("En attente ✕", { onForget(listOf(t)) })
                                t.onServer -> MusicAction("Garder", { onKeep(t) }, primary = true)
                                else -> MusicNote("pas encore sur le serveur")
                            }
                        }
                    }
                }
            }
        }
    }
}
