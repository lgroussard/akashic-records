package com.akashicrecords.music

import android.content.Context
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.net.Uri
import android.os.Bundle
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.Timeline
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.source.ShuffleOrder
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.ConfigStore
import com.akashicrecords.data.MusicTrack
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// Media items shared by the UI and the service. Suggestions carry their original title/artist in
// the extras, for the ⤓ of the mini-player.
object PlayerItems {
    const val REMOTE_PREFIX = "remote:"
    const val EXTRA_TITLE = "akashic.title"
    const val EXTRA_ARTIST = "akashic.artist"
    // A catalogue track read from the hub, not from this phone (☁ in the queue and the players).
    const val EXTRA_STREAMED = "akashic.streamed"

    fun isStreamed(item: MediaItem?) = item?.mediaMetadata?.extras?.getBoolean(EXTRA_STREAMED) == true

    fun local(t: MusicTrack, uri: Uri): MediaItem = MediaItem.Builder()
        .setMediaId(t.Id.toString())
        .setUri(uri)
        .setMediaMetadata(
            MediaMetadata.Builder()
                // ☁ in the title itself: it shows wherever Android shows the track (notification, lock screen,
                // widgets), not only in the app.
                .setTitle((if (HubStream.isStream(uri)) "☁ " else "") + t.Title.ifBlank { "(sans titre)" })
                .setArtist(t.Artist)
                .setAlbumTitle(t.Album)
                .apply { if (HubStream.isStream(uri)) setExtras(Bundle().apply { putBoolean(EXTRA_STREAMED, true) }) }
                .build(),
        )
        .build()

    // [full] = the whole track fetched by yt-dlp; otherwise the 30 s iTunes clip.
    fun suggestion(s: SimilarTrack, uri: Uri, album: String, full: Boolean, prefix: String = REMOTE_PREFIX): MediaItem =
        MediaItem.Builder()
            .setMediaId(prefix + s.title + "|" + s.artist)
            .setUri(uri)
            .setMediaMetadata(
                MediaMetadata.Builder()
                    .setTitle(s.title)
                    .setArtist(if (full) s.artist else "${s.artist} · extrait")
                    .setAlbumTitle(album)
                    .setExtras(Bundle().apply {
                        putString(EXTRA_TITLE, s.title)
                        putString(EXTRA_ARTIST, s.artist)
                    })
                    .build(),
            )
            .build()

    fun isSuggestion(item: MediaItem?) =
        item?.mediaId?.let { it.startsWith(REMOTE_PREFIX) || it.startsWith(PREVIEW_PREFIX) } == true
}

// Media item indices in the order the player really goes through them: the queue order, or the
// shuffled one when [shuffled].
internal fun Timeline.playOrder(shuffled: Boolean): List<Int> {
    val order = ArrayList<Int>(windowCount)
    var i = getFirstWindowIndex(shuffled)
    while (i != C.INDEX_UNSET && order.size < windowCount) {
        order += i
        i = getNextWindowIndex(i, Player.REPEAT_MODE_OFF, shuffled)
    }
    return order
}

// Desktop AdvanceAsync, in the playback service so it also runs with the screen off. As soon as
// fewer than AHEAD (2) tracks follow the current one, suggestions are appended until there are,
// each the next unheard one: the local copy if the title is in the library, else the full track
// fetched by yt-dlp, else its 30 s clip. Keeping two ready means ⏭ always has a target, even
// while the following one loads. When the pool runs dry it is refilled from the newest queued
// track. A new queue (first item changes) restarts the pool, like the desktop PlayQueue.
class SuggestionChain(private val context: Context, private val player: ExoPlayer) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private val db = AkashicDatabase.get(context)
    private val library = MusicLibrary.get(context)

    private var runKey: String? = null
    private var runAlbum = ""
    private val played = ArrayList<Pair<String, String>>()
    private val pool = ArrayList<SimilarTrack>()
    private var job: Job? = null
    private var skipRequested = false

    // ⏭ pressed while the next suggestion is still loading: jump to it once it is appended.
    fun requestSkip() {
        skipRequested = allowed()
    }

    private companion object {
        // Tracks kept ready after the current one, so ⏭ always has somewhere to go.
        const val AHEAD = 2
    }

    private val listener = object : Player.Listener {
        override fun onEvents(p: Player, events: Player.Events) {
            // Shuffle switched: what is left to play after the current track is no longer the same.
            if (events.containsAny(Player.EVENT_MEDIA_ITEM_TRANSITION, Player.EVENT_TIMELINE_CHANGED, Player.EVENT_SHUFFLE_MODE_ENABLED_CHANGED)) onQueueMoved()
        }

        // Unplayable entry (expired stream, bad file): move on instead of stopping.
        override fun onPlayerError(error: PlaybackException) {
            if (player.hasNextMediaItem()) {
                player.seekToNextMediaItem()
                player.prepare()
                player.play()
            }
        }
    }

    init {
        player.addListener(listener)
        // Temp suggestion files of a previous session (app cache only), except the ones still in
        // the saved queue: playback may resume on them (PlaybackService.onPlaybackResumption).
        val kept = SavedQueue.files(context)
        Downloader.streamDir(context).listFiles()?.forEach { if (it.absolutePath !in kept) it.delete() }
    }

    fun release() {
        player.removeListener(listener)
        scope.cancel()
    }

    private fun onQueueMoved() {
        if (player.mediaItemCount == 0) {
            // Listening stopped (queue cleared): forget the run, so no suggestion is appended into the empty queue.
            job?.cancel()
            job = null
            runKey = null
            skipRequested = false
            return
        }
        val first = player.getMediaItemAt(0)
        if (first.mediaId != runKey) {
            runKey = first.mediaId
            runAlbum = first.mediaMetadata.albumTitle?.toString() ?: ""
            played.clear()
            pool.clear()
            skipRequested = false
            job?.cancel()
            job = null
        }
        player.currentMediaItem?.let { played += titleOf(it) to artistOf(it) }
        if (ahead() < AHEAD && job?.isActive != true && allowed()) {
            val key = runKey
            // Tops the queue up one track at a time until AHEAD tracks follow the current one.
            job = scope.launch {
                while (ahead() < AHEAD && key == runKey && allowed()) {
                    if (!appendNext(key)) break
                }
            }
        }
    }

    private fun titleOf(item: MediaItem): String =
        item.mediaMetadata.extras?.getString(PlayerItems.EXTRA_TITLE) ?: item.mediaMetadata.title?.toString() ?: ""

    private fun artistOf(item: MediaItem): String =
        item.mediaMetadata.extras?.getString(PlayerItems.EXTRA_ARTIST)
            ?: item.mediaMetadata.artist?.toString()?.removeSuffix(" · extrait") ?: ""

    // Heard already, or waiting in the queue (desktop Owned/PlayedAlready).
    private fun heard(s: SimilarTrack) =
        played.any { Recommendations.matches(it.first, it.second, s.title, s.artist) } ||
            (0 until player.mediaItemCount).any {
                val item = player.getMediaItemAt(it)
                Recommendations.matches(titleOf(item), artistOf(item), s.title, s.artist)
            }

    // The « Enchaîner des suggestions » setting. Each suggestion is a whole track to download, so
    // "Wi-Fi seulement" means an unmetered network; no network at all counts as not allowed.
    private fun allowed(): Boolean = when (ConfigStore(context).suggestionChain()) {
        ConfigStore.CHAIN_NEVER -> false
        ConfigStore.CHAIN_WIFI -> {
            val cm = context.getSystemService(ConnectivityManager::class.java)
            cm.getNetworkCapabilities(cm.activeNetwork)?.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED) == true
        }
        else -> true
    }

    // Tracks the player will still play after the current one, counted up to AHEAD. Asked to the
    // player rather than computed from the indices: in shuffle the last entry of the queue is not
    // the last one played.
    private fun ahead(): Int {
        val timeline = player.currentTimeline
        if (timeline.isEmpty) return 0
        var count = 0
        var i = player.currentMediaItemIndex
        while (count < AHEAD) {
            i = timeline.getNextWindowIndex(i, player.repeatMode, player.shuffleModeEnabled)
            if (i == C.INDEX_UNSET) break
            count++
        }
        return count
    }

    // Appends one suggestion; false when none could be found or loaded.
    private suspend fun appendNext(key: String?): Boolean {
        if (player.mediaItemCount == 0) return false
        // Pool refills are seeded from the newest queued track, so the run keeps drifting forward.
        val seed = player.getMediaItemAt(player.mediaItemCount - 1)
        val seedTitle = titleOf(seed)
        val seedArtist = artistOf(seed)
        val tracks = withContext(Dispatchers.IO) {
            if (library.available.isEmpty()) library.scanAndSync(ConfigStore(context).musicFolder())
            db.musicTrackDao().getAll().filter { library.uriFor(it) != null }
        }

        var next = takeFromPool()
        if (next == null) {
            val fresh = withContext(Dispatchers.IO) { Recommendations.similar(seedTitle, seedArtist) }
            for (s in fresh) {
                if (Recommendations.matches(seedTitle, seedArtist, s.title, s.artist)) continue
                if (pool.none { Recommendations.matches(it.title, it.artist, s.title, s.artist) }) pool += s
            }
            next = takeFromPool()
        }
        next ?: return false

        val local = tracks.firstOrNull { Recommendations.matches(it.Title, it.Artist, next.title, next.artist) }
        val item = if (local != null) {
            PlayerItems.local(local, library.uriFor(local)!!)
        } else {
            val file = Downloader.fetchStream(context, next.title, next.artist)
            when {
                file != null -> PlayerItems.suggestion(next, Uri.fromFile(file), runAlbum, full = true)
                next.preview != null -> PlayerItems.suggestion(next, Uri.parse(next.preview), runAlbum, full = false)
                else -> return false
            }
        }
        // The user may have started another queue meanwhile: drop the stale suggestion.
        if (key != runKey || player.mediaItemCount == 0) return false
        val ended = player.playbackState == Player.STATE_ENDED
        val wasLast = ahead() == 0
        player.addMediaItem(item)
        // ExoPlayer drops a new entry at a random spot of the shuffled order, possibly before the
        // current track, where it would never play: the suggestion goes last in that order too.
        val added = player.mediaItemCount - 1
        val shuffled = player.currentTimeline.playOrder(shuffled = true).filter { it != added } + added
        player.setShuffleOrder(ShuffleOrder.DefaultShuffleOrder(shuffled.toIntArray(), System.nanoTime()))
        // The fetch outlasted the track, or ⏭ was pressed meanwhile: go to the new entry.
        if (ended || (skipRequested && wasLast)) {
            skipRequested = false
            player.seekToNextMediaItem()
            player.play()
        }
        return true
    }

    // First pooled suggestion not heard yet (desktop NextSuggestion).
    private fun takeFromPool(): SimilarTrack? {
        while (pool.isNotEmpty()) {
            val s = pool.removeAt(0)
            if (!heard(s)) return s
        }
        return null
    }
}
