package com.akashicrecords.music

import android.content.ContentUris
import android.content.Context
import android.net.Uri
import android.os.Build
import android.provider.MediaStore
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import kotlinx.coroutines.flow.collectLatest
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.MusicTrack
import com.akashicrecords.sync.FileSync
import com.akashicrecords.sync.SyncService
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter

// Mobile counterpart of the desktop MusicLibraryScanner.
//
// The desktop scans <exe>/music/ and stores FilePath as "music\<album>\<file>.mp3".
// Here the scanned folder is a shared-storage folder (default Music/Akashic) read through
// MediaStore, and the SAME relative FilePath format is stored. That keeps rows imported from
// the PC database (with their ambiances) matched to files copied onto the phone, and keeps
// the path key stable for the future server sync.
//
// Difference with the desktop: rows whose file is not on the phone are NOT pruned. The phone
// only holds a user-chosen subset of the files; the other tracks of the catalogue are played
// from the hub (HubStream) when it holds them.
class MusicLibrary(private val context: Context, private val db: AkashicDatabase) {

    data class LocalFile(val uri: Uri, val relativePath: String, val album: String, val title: String, val artist: String, val durationMs: Long, val size: Long = 0)

    // Normalized FilePath -> playable content Uri, rebuilt on each scan.
    @Volatile
    var available: Map<String, Uri> = emptyMap()
        private set

    // The catalogue as of the last scan: shown at once when the music section opens again, while a new scan runs.
    @Volatile
    var lastTracks: List<MusicTrack> = emptyList()
        private set

    // The library tab's lists as last worked out (see MusicLists), shown at once on the next visit.
    @Volatile
    var lastLists: MusicLists? = null

    /** What went wrong at the last scan (the first file skipped and why), for the screen to say; null when all went in. */
    @Volatile
    var lastFailure: String? = null
        private set

    private fun noteFailure(what: String, e: Throwable) {
        android.util.Log.w("MusicLibrary", "scan: $what", e)
        if (lastFailure == null) lastFailure = "$what : ${e.javaClass.simpleName} ${e.message ?: ""}".take(300)
    }

    suspend fun scanAndSync(folder: String): List<MusicTrack> {
        lastFailure = null
        // Tracks deleted everywhere whose file could not go yet (MusicRemoval): tried again, never listed again.
        val removed = MusicRemoval.pending(context)
        val files = queryFolder(folder).filter { MusicRemoval.key(it.relativePath) !in removed }
        val dao = db.musicTrackDao()
        val existing = dao.getAll().associateBy { normalize(it.FilePath) }
        val now = LocalDateTime.now().format(DateTimeFormatter.ISO_LOCAL_DATE_TIME)
        // A new file's name (the YouTube video's) is tidied into a title and an artist, as on the PC (MusicTitles).
        val knownArtists = existing.values.map { it.Artist }.filter { it.isNotEmpty() }.distinct()
        // A file the scan cannot take (an odd name, a refused write) is skipped, never the whole scan (as on the PC);
        // the first failure is kept for the screen to say.
        val relinked = runCatching { relinkMovedFiles(files, existing) }.onFailure { noteFailure("déplacements", it) }.getOrDefault(emptySet())

        // A track moved to another album elsewhere (the PC) leaves this phone's copy in the old folder: that copy is the
        // same song (same file name, a YouTube id in it), not a new one. It follows the track into its folder (or stays
        // put when it cannot move), never a second row that the sync would spread everywhere (2026-12-22).
        val present = files.mapTo(HashSet()) { normalize(it.relativePath) }
        val byName = existing.values.groupBy { fileName(it.FilePath) }.filterValues { it.size == 1 }.mapValues { it.value.first() }
        val moved = HashMap<String, Uri>()

        for (f in files) try {
            val key = normalize(f.relativePath)
            val row = existing[key]
            if (key in relinked) continue
            val twin = if (row == null) byName[fileName(f.relativePath)] else null
            if (twin != null) {
                val twinKey = normalize(twin.FilePath)
                if (twinKey !in present && moveInto(folder, f, twin.FilePath)) moved[twinKey] = f.uri
                continue
            }
            if (row == null) {
                val (title, artist) = MusicTitles.tidy(f.title, f.artist, f.album, knownArtists)
                dao.add(
                    MusicTrack(
                        FilePath = f.relativePath,
                        Title = title,
                        Artist = artist,
                        DurationSeconds = if (f.durationMs > 0) f.durationMs / 1000.0 else null,
                        CoverImagePath = null,
                        Album = f.album,
                        AddedAt = now,
                    ),
                )
            } else {
                if (row.Album != f.album) dao.updateAlbum(row.Id, f.album)
                if (row.DurationSeconds == null && f.durationMs > 0) dao.updateDuration(row.Id, f.durationMs / 1000.0)
            }
        } catch (e: kotlinx.coroutines.CancellationException) {
            throw e
        } catch (e: Throwable) { // an Error too: a pattern that fails to load is an ExceptionInInitializerError
            noteFailure(f.relativePath, e)
        }
        available = files.associate { normalize(it.relativePath) to it.uri } + moved
        remote = loadRemote()
        return dao.getAll().also { lastTracks = it }
    }

    private fun fileName(path: String) = path.replace('\\', '/').substringAfterLast('/').lowercase()

    // Moves this phone's file into the folder of the catalogue's path ("music\<album>\<file>"), under the scanned
    // root. Android 10+ only (MediaStore's RELATIVE_PATH); false when it cannot (older Android, a file this app did
    // not write).
    private fun moveInto(folder: String, f: LocalFile, catalogPath: String): Boolean {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return false
        val segments = catalogPath.replace('\\', '/').split('/').filter { it.isNotEmpty() }
        if (segments.size < 2) return false
        val dirs = segments.drop(1).dropLast(1) // without "music" and the file name
        val target = (listOf(folder.trim().trim('/')) + dirs).joinToString("/") + "/"
        return runCatching {
            val values = android.content.ContentValues().apply { put(MediaStore.MediaColumns.RELATIVE_PATH, target) }
            context.contentResolver.update(f.uri, values, null, null) > 0
        }.onFailure { noteFailure(f.relativePath, it) }.getOrDefault(false)
    }

    // Desktop RelinkMovedFiles: a file moved to another folder of the phone shows up as a new file while its row points
    // at a path that is gone. Instead of a second row (the first one keeping the moods, the typed title/artist), the
    // row is moved onto the new file when the match is unambiguous (see MusicRelink). Only rows whose file was on
    // this phone are taken: on a paired phone the other rows are the catalogue's tracks kept elsewhere. Returns the
    // keys of the new files now carried by an existing row.
    private suspend fun relinkMovedFiles(files: List<LocalFile>, existing: Map<String, MusicTrack>): Set<String> {
        val newFiles = files.filter { normalize(it.relativePath) !in existing }
        if (newFiles.isEmpty()) return emptySet()
        val present = files.mapTo(HashSet()) { normalize(it.relativePath) }
        val paired = SyncService.credentials(context) != null
        // Sizes of the files the sync saw on this phone (catalogue key -> bytes).
        val localSizes: Map<String, Long> = if (!paired) emptyMap() else runCatching {
            val sql = db.openHelper.writableDatabase
            FileSync.ensureSchema(sql)
            sql.query("SELECT path, size FROM sync_file_local").use { c ->
                buildMap { while (c.moveToNext()) put(normalize(c.getString(0)), c.getLong(1)) }
            }
        }.getOrDefault(emptyMap())
        val wasHere = available.keys
        val vanished = existing.filter { (key, _) -> key !in present && (!paired || key in localSizes || key in wasHere) }
        if (vanished.isEmpty()) return emptySet()

        val pairs = MusicRelink.pairs(
            newFiles.map { MusicRelink.Candidate(it.relativePath, it.size, if (it.durationMs > 0) it.durationMs / 1000.0 else null) },
            vanished.map { (key, row) -> MusicRelink.Candidate(row.FilePath, localSizes[key] ?: 0, row.DurationSeconds, row.Id) },
        )
        val byPath = newFiles.associateBy { it.relativePath }
        val rows = vanished.values.associateBy { it.Id }
        val done = HashSet<String>()
        for ((rowId, path) in pairs) {
            val f = byPath[path] ?: continue
            val row = rows[rowId] ?: continue
            runCatching { db.musicTrackDao().update(row.copy(FilePath = f.relativePath, Album = f.album)) }
                .onSuccess { done += normalize(f.relativePath) }
        }
        return done
    }

    // Catalogue key -> hash of the file on the hub, for the tracks the hub holds (empty when not paired).
    @Volatile
    private var remote: Map<String, String> = emptyMap()

    private fun loadRemote(): Map<String, String> {
        if (SyncService.credentials(context) == null) return emptyMap()
        return runCatching {
            val sql = db.openHelper.writableDatabase
            FileSync.ensureSchema(sql)
            sql.query("SELECT Path, Hash FROM sync_file").use { c ->
                buildMap { while (c.moveToNext()) FileSync.normalize(c.getString(0))?.takeIf(FileSync::isMusic)?.let { put(normalize(it), c.getString(1).lowercase()) } }
            }
        }.getOrDefault(emptyMap())
    }

    /** The hub's file for a catalogue key, or null when the hub does not hold it. */
    fun hashOf(key: String): String? {
        if (remote.isEmpty()) remote = loadRemote()
        return remote[key]?.takeIf { h -> h.length == 64 && h.all { it.isDigit() || it in 'a'..'f' } }
    }

    /** Whether the track's file is on this phone (playable without network). */
    fun isLocal(track: MusicTrack) = normalize(track.FilePath) in available

    /** What the player opens for a track: its file on this phone, else the hub's copy (streamed), else null. */
    fun uriFor(track: MusicTrack): Uri? {
        val key = normalize(track.FilePath)
        return available[key] ?: if (key in remote && hubReachable) HubStream.uri(key) else null
    }

    private fun queryFolder(folder: String): List<LocalFile> {
        val root = folder.trim().trim('/')
        if (root.isEmpty()) return emptyList()
        val collection = MediaStore.Audio.Media.EXTERNAL_CONTENT_URI
        val modern = Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q

        @Suppress("DEPRECATION")
        val pathColumn = if (modern) MediaStore.Audio.Media.RELATIVE_PATH else MediaStore.Audio.Media.DATA
        val projection = arrayOf(
            MediaStore.Audio.Media._ID,
            MediaStore.Audio.Media.DISPLAY_NAME,
            MediaStore.Audio.Media.ARTIST,
            MediaStore.Audio.Media.DURATION,
            MediaStore.Audio.Media.SIZE,
            pathColumn,
        )
        val selection = "$pathColumn LIKE ?"
        val arg = if (modern) "$root/%" else "%/$root/%"

        val out = ArrayList<LocalFile>()
        try {
            context.contentResolver.query(collection, projection, selection, arrayOf(arg), null)?.use { c ->
                val idCol = c.getColumnIndexOrThrow(MediaStore.Audio.Media._ID)
                val nameCol = c.getColumnIndexOrThrow(MediaStore.Audio.Media.DISPLAY_NAME)
                val artistCol = c.getColumnIndexOrThrow(MediaStore.Audio.Media.ARTIST)
                val durCol = c.getColumnIndexOrThrow(MediaStore.Audio.Media.DURATION)
                val sizeCol = c.getColumnIndexOrThrow(MediaStore.Audio.Media.SIZE)
                val pathCol = c.getColumnIndexOrThrow(pathColumn)
                while (c.moveToNext()) {
                    val name = c.getString(nameCol) ?: continue
                    val rawPath = c.getString(pathCol) ?: continue
                    // Directory of the file, relative to the scanned root ("" or "Album/Sub").
                    val dir = if (modern) {
                        rawPath.trimEnd('/').removePrefix(root).trim('/')
                    } else {
                        val i = rawPath.indexOf("/$root/")
                        if (i < 0) continue
                        rawPath.substring(i + root.length + 2).substringBeforeLast('/', "")
                    }
                    val segments = dir.split('/').filter { it.isNotEmpty() }
                    // Same layout as the desktop: "music\<dir>\<file>", album = top-level subfolder.
                    val relative = (listOf("music") + segments + name).joinToString("\\")
                    val artist = c.getString(artistCol)?.takeIf { it.isNotBlank() && it != "<unknown>" } ?: ""
                    out += LocalFile(
                        uri = ContentUris.withAppendedId(collection, c.getLong(idCol)),
                        relativePath = relative,
                        album = segments.firstOrNull() ?: "",
                        title = name.substringBeforeLast('.'),
                        artist = artist,
                        durationMs = c.getLong(durCol),
                        size = c.getLong(sizeCol),
                    )
                }
            }
        } catch (_: SecurityException) {
            // Permission not granted yet: the library is just empty.
        }
        return out
    }

    companion object {
        /** Whether the phone has a network right now (without one, the server's tracks are not offered). */
        fun online(context: Context): Boolean {
            val cm = context.getSystemService(Context.CONNECTIVITY_SERVICE) as android.net.ConnectivityManager
            return cm.getNetworkCapabilities(cm.activeNetwork)?.hasCapability(android.net.NetworkCapabilities.NET_CAPABILITY_INTERNET) == true
        }

        /** Last answer of the hub (see [probe]). Android's own "connected" is not enough: Tailscale's VPN stays up
         * with mobile data and Wi-Fi off, so the phone looks online while nothing gets through. Read for every track of a
         * list: a plain field, never a call to the system (3000 of those took seconds). */
        @Volatile
        var hubReachable = true
            private set

        /** Asks the hub whether it answers (3 s at most); remembers and returns the result. */
        suspend fun probe(context: Context): Boolean = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
            // The hub's address straight from the pairing: a profile slot reports itself unpaired but still reads its
            // files from the hub, so "online" must not depend on that.
            val url = context.getSharedPreferences("sync", Context.MODE_PRIVATE).getString("hubUrl", "").orEmpty().trimEnd('/')
            val ok = online(context) && url.isNotEmpty() && runCatching {
                val conn = java.net.URL("$url/health").openConnection() as java.net.HttpURLConnection
                conn.connectTimeout = 3000
                conn.readTimeout = 3000
                try { conn.responseCode == 200 } finally { conn.disconnect() }
            }.getOrDefault(false)
            hubReachable = ok
            ok
        }

        // Desktop compares paths with '\' -> '/' and case-insensitively; same here.
        fun normalize(path: String) = path.replace('\\', '/').lowercase()

        @Volatile
        private var instance: MusicLibrary? = null

        fun get(context: Context): MusicLibrary =
            instance ?: synchronized(this) {
                instance ?: MusicLibrary(context.applicationContext, AkashicDatabase.get(context)).also { instance = it }
            }
    }
}

/** True while the hub answers: checked at once, at every network change and every 15 s, so the library hides the
 * server's tracks when they cannot be played. */
@androidx.compose.runtime.Composable
fun rememberOnline(): Boolean {
    val context = androidx.compose.ui.platform.LocalContext.current.applicationContext
    var online by androidx.compose.runtime.remember { androidx.compose.runtime.mutableStateOf(MusicLibrary.hubReachable) }
    val changes = androidx.compose.runtime.remember { kotlinx.coroutines.flow.MutableStateFlow(0) }
    androidx.compose.runtime.DisposableEffect(Unit) {
        val cm = context.getSystemService(Context.CONNECTIVITY_SERVICE) as android.net.ConnectivityManager
        val callback = object : android.net.ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: android.net.Network) { changes.value++ }
            override fun onLost(network: android.net.Network) { changes.value++ }
        }
        runCatching { cm.registerDefaultNetworkCallback(callback) }
        onDispose { runCatching { cm.unregisterNetworkCallback(callback) } }
    }
    // On screen only: a request to the hub every 15 s kept the radio awake behind the music.
    com.akashicrecords.WhileOnScreen {
        changes.collectLatest {
            while (true) {
                online = MusicLibrary.probe(context)
                kotlinx.coroutines.delay(15_000)
            }
        }
    }
    return online
}
