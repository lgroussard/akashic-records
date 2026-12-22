package com.akashicrecords.music

import android.content.ComponentName
import android.content.Context
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.core.content.ContextCompat
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import androidx.media3.common.Player
import androidx.media3.session.MediaController
import androidx.media3.session.SessionToken
import com.akashicrecords.data.MusicTrack
import kotlinx.coroutines.delay

// Where the song is. Kept apart from [PlayerUi]: it moves twice a second while playing, and only the progress
// bars read it; everything that reads PlayerUi is then redrawn on real events only.
data class Playhead(val positionMs: Long = 0, val durationMs: Long = 0)

// Snapshot of the player, read by the Compose UI.
data class PlayerUi(
    val title: String = "",
    val artist: String = "",
    val album: String = "",
    val isPreview: Boolean = false, // a suggestion (full track or 30 s clip), not a library track
    val suggestionTitle: String? = null, // original title/artist of a suggestion, for the ⤓
    val suggestionArtist: String? = null,
    val fromSimilarTab: Boolean = false, // started by a tap in Similaires (not chained)
    val isPlaying: Boolean = false,
    val streamed: Boolean = false, // the playing track is read from the server (☁)
    val queue: List<Pair<Int, String>> = emptyList(), // trackId -> label
    val order: List<Int> = emptyList(), // queue indices in the order they play (shuffled in shuffle)
    val currentIndex: Int = -1,
    val shuffle: Boolean = false,
)

// UI-side handle on the PlaybackService, through a MediaController.
class PlayerConnection(context: Context) {
    var controller: MediaController? by mutableStateOf(null)
        private set
    var ui by mutableStateOf(PlayerUi())
        private set
    var playhead by mutableStateOf(Playhead())
        private set

    private val listener = object : Player.Listener {
        override fun onEvents(player: Player, events: Player.Events) = refresh()
    }

    // No playback in a profile slot (Musique is off there): the service is never connected to.
    private val future = if (com.akashicrecords.slot.ProfileSlot.active) null else MediaController.Builder(
        context,
        SessionToken(context, ComponentName(context, PlaybackService::class.java)),
    ).buildAsync().also { f ->
        f.addListener({
            runCatching { f.get() }.getOrNull()?.let {
                it.addListener(listener)
                controller = it
                refresh()
            }
        }, ContextCompat.getMainExecutor(context))
    }

    fun refresh() {
        val c = controller ?: return
        val md = c.mediaMetadata
        ui = PlayerUi(
            title = md.title?.toString() ?: "",
            artist = md.artist?.toString() ?: "",
            album = md.albumTitle?.toString() ?: "",
            isPreview = PlayerItems.isSuggestion(c.currentMediaItem),
            suggestionTitle = if (PlayerItems.isSuggestion(c.currentMediaItem)) md.extras?.getString(PlayerItems.EXTRA_TITLE) ?: md.title?.toString() else null,
            suggestionArtist = if (PlayerItems.isSuggestion(c.currentMediaItem)) md.extras?.getString(PlayerItems.EXTRA_ARTIST) ?: "" else null,
            fromSimilarTab = c.currentMediaItem?.mediaId?.startsWith(PREVIEW_PREFIX) == true,
            isPlaying = c.isPlaying,
            streamed = PlayerItems.isStreamed(c.currentMediaItem),
            queue = (0 until c.mediaItemCount).map { i ->
                val item = c.getMediaItemAt(i)
                (item.mediaId.toIntOrNull() ?: -1) to (item.mediaMetadata.title?.toString() ?: "")
            },
            order = c.currentTimeline.playOrder(c.shuffleModeEnabled),
            currentIndex = if (c.mediaItemCount == 0) -1 else c.currentMediaItemIndex,
            shuffle = c.shuffleModeEnabled,
        )
        refreshPosition()
    }

    // The playhead alone, for the twice-a-second ticker (and at the end of refresh()). refresh() rebuilds everything, the whole queue
    // included (one object per queued track): on a library-sized queue that is thousands of allocations
    // per tick on the main thread, for a value that only moved by half a second.
    fun refreshPosition() {
        val c = controller ?: return
        val position = c.currentPosition.coerceAtLeast(0)
        val duration = c.duration.takeIf { it > 0 } ?: 0
        if (position != playhead.positionMs || duration != playhead.durationMs) playhead = Playhead(position, duration)
    }

    // Replaces the queue with [tracks] and starts at [startIndex] (desktop PlayQueue).
    /** Plays [list] from [index], leaving out the tracks this phone cannot play now (on the server, which cannot be
     * reached): the one touched is the one that plays (the index used to count the left-out tracks too, so another
     * track started), and touching one that cannot play says so instead of doing nothing. */
    fun playFrom(context: Context, library: MusicLibrary, list: List<MusicTrack>, index: Int) {
        val touched = list.getOrNull(index)
        if (touched != null && library.uriFor(touched) == null) return notOnPhone(context)
        val items = list.mapIndexedNotNull { i, t -> library.uriFor(t)?.let { Triple(i, t, it) } }
        playQueue(items.map { it.second to it.third }, items.indexOfFirst { it.first == index }.coerceAtLeast(0))
    }

    fun playQueue(tracks: List<Pair<MusicTrack, android.net.Uri>>, startIndex: Int) {
        val c = controller ?: return
        if (tracks.isEmpty()) return
        c.setMediaItems(tracks.map { (t, uri) -> toItem(t, uri) }, startIndex.coerceIn(0, tracks.size - 1), 0L)
        c.prepare()
        c.play()
    }

    // Inserts right after the current track (desktop PlayNext).
    fun playNext(track: MusicTrack, uri: android.net.Uri) {
        val c = controller ?: return
        if (c.mediaItemCount == 0) return playQueue(listOf(track to uri), 0)
        c.addMediaItem(c.currentMediaItemIndex + 1, toItem(track, uri))
    }

    // Plays [track] at once without replacing the queue: inserted after the current track and started (a search hit).
    fun playNow(track: MusicTrack, uri: android.net.Uri) {
        val c = controller ?: return
        if (c.mediaItemCount == 0) return playQueue(listOf(track to uri), 0)
        playNext(track, uri)
        c.seekTo(c.currentMediaItemIndex + 1, 0)
        c.play()
    }

    /** A library hit touched in Rechercher / Similaires: plays it now, or says it cannot be reached (hub-only, offline). */
    fun playNow(context: Context, library: MusicLibrary, track: MusicTrack) {
        val uri = library.uriFor(track) ?: return notOnPhone(context)
        playNow(track, uri)
    }

    // Plays a suggestion right after the current track (desktop PlayNext on a remote entry):
    // [uri] is the full track fetched by yt-dlp ([full]) or the 30 s clip. [album] keeps the run's
    // album so a ⤓ from it files the download in the same zone.
    fun playSuggestion(s: SimilarTrack, uri: android.net.Uri, album: String, full: Boolean) {
        val c = controller ?: return
        val item = PlayerItems.suggestion(s, uri, album, full, prefix = PREVIEW_PREFIX)
        if (c.mediaItemCount == 0) {
            c.setMediaItem(item)
            c.prepare()
        } else {
            c.addMediaItem(c.currentMediaItemIndex + 1, item)
            c.seekTo(c.currentMediaItemIndex + 1, 0)
        }
        c.play()
    }

    fun togglePlay() {
        val c = controller ?: return
        if (c.isPlaying) c.pause() else {
            if (c.playbackState == Player.STATE_ENDED) c.seekTo(0, 0)
            c.play()
        }
    }

    // ⏮ restarts the track past 3 s, otherwise goes to the previous one (standard behaviour).
    fun previous() = controller?.seekToPrevious()
    fun next() = controller?.seekToNext()
    fun seekTo(ms: Long) = controller?.seekTo(ms)
    fun jumpTo(index: Int) = controller?.let { it.seekTo(index, 0); it.play() }
    fun removeAt(index: Int) = controller?.removeMediaItem(index)
    // The artist of queue item [index] when it came from the suggestions (null for a library song): « À suivre » offers to
    // block it on a long press.
    fun suggestionArtistAt(index: Int): String? = controller?.let { c ->
        if (index !in 0 until c.mediaItemCount) return@let null
        val item = c.getMediaItemAt(index)
        if (!PlayerItems.isSuggestion(item)) return@let null
        (item.mediaMetadata.extras?.getString(PlayerItems.EXTRA_ARTIST) ?: item.mediaMetadata.artist?.toString()?.removeSuffix(" · extrait"))?.takeIf { it.isNotBlank() }
    }

    // The suggestions of a blocked artist waiting after the current song leave the queue (ArtistBlocks).
    fun dropBlockedSuggestions() = controller?.let { c ->
        for (i in c.mediaItemCount - 1 downTo c.currentMediaItemIndex + 1) {
            val item = c.getMediaItemAt(i)
            if (PlayerItems.isSuggestion(item) && ArtistBlocks.isBlocked(item.mediaMetadata.extras?.getString(PlayerItems.EXTRA_ARTIST) ?: item.mediaMetadata.artist?.toString()?.removeSuffix(" · extrait"))) c.removeMediaItem(i)
        }
    }
    // ▲ ▼ in « À suivre »: one place up or down (shuffle off, where the queue order is the play order).
    fun move(index: Int, to: Int) = controller?.let { if (to in 0 until it.mediaItemCount) it.moveMediaItem(index, to) }
    // Stops listening: playback ends and the queue is emptied, so the mini-player and the notification go away.
    fun stop() = controller?.let { it.stop(); it.clearMediaItems() }
    fun toggleShuffle() = controller?.let { it.shuffleModeEnabled = !it.shuffleModeEnabled }

    fun release() {
        controller?.removeListener(listener)
        future?.let { MediaController.releaseFuture(it) }
        controller = null
    }

    private fun toItem(t: MusicTrack, uri: android.net.Uri) = PlayerItems.local(t, uri)
}

internal const val PREVIEW_PREFIX = "preview:"

@Composable
fun rememberPlayerConnection(): PlayerConnection {
    val context = LocalContext.current.applicationContext
    val connection = remember { PlayerConnection(context) }
    DisposableEffect(connection) { onDispose { connection.release() } }
    // Position ticker: the listener does not fire while the playhead simply advances. On screen only: nothing shows it
    // in the background (music playing, app left), where it woke the phone twice a second.
    com.akashicrecords.WhileOnScreen(connection) {
        while (true) {
            if (connection.ui.isPlaying) connection.refreshPosition()
            delay(500)
        }
    }
    return connection
}

/** Said when a track is only on the server and the server cannot be reached (no network, away from home). */
const val NOT_ON_PHONE = "Morceau pas sur ce téléphone (hors ligne)"

/** Said when the server was reached but does not hold the track's file. */
const val NOT_ON_SERVER = "Morceau ni sur ce téléphone ni sur le serveur"

/** Said when a track of the queue cannot be played (file removed, stream expired): the next one follows. */
const val UNPLAYABLE = "Morceau illisible (fichier introuvable) : morceau suivant"

/** Said when the queue comes back after a long pause and a song that was streamed can no longer be found. */
const val STREAM_EXPIRED = "Un morceau écouté en ligne n'est plus disponible : retiré de la file"

/**
 * yt-dlp's stream addresses (Downloader.streamUrl, googlevideo) carry their end of validity, "expire=<unix seconds>",
 * and stop answering a few hours after. iTunes clips have none: they do not expire.
 */
object StreamExpiry {
    private val EXPIRE = Regex("[?&]expire=(\\d+)")

    fun isStream(url: String) = (url.startsWith("http://") || url.startsWith("https://")) && EXPIRE.containsMatchIn(url)

    /** True when [url] is such a stream and less than a minute of it is left. */
    fun expired(url: String, nowMs: Long = System.currentTimeMillis()): Boolean {
        if (!isStream(url)) return false
        val until = EXPIRE.find(url)?.groupValues?.get(1)?.toLongOrNull() ?: return false
        return until * 1000 < nowMs + 60_000
    }
}

@Volatile private var lastNotOnPhone = 0L

fun notOnPhone(context: Context, text: String = NOT_ON_PHONE) {
    // Once for a run of such tracks (the queue skipping several in a row), not a pile of messages.
    val now = android.os.SystemClock.elapsedRealtime()
    if (now - lastNotOnPhone < 4_000) return
    lastNotOnPhone = now
    android.os.Handler(android.os.Looper.getMainLooper()).post {
        android.widget.Toast.makeText(context.applicationContext, text, android.widget.Toast.LENGTH_SHORT).show()
    }
}
