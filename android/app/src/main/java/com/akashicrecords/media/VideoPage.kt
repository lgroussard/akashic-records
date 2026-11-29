package com.akashicrecords.media

import android.net.Uri
import android.view.TextureView
import androidx.annotation.OptIn
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Slider
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.VideoSize
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.BaseDataSource
import androidx.media3.datasource.DataSource
import androidx.media3.datasource.DataSourceException
import androidx.media3.datasource.DataSpec
import androidx.media3.datasource.DefaultDataSource
import androidx.media3.datasource.DefaultHttpDataSource
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.source.ProgressiveMediaSource
import com.akashicrecords.Palette
import com.akashicrecords.slot.DataFiles
import com.akashicrecords.slot.ProfileSlot
import com.akashicrecords.slot.SlotFile
import kotlinx.coroutines.delay
import java.io.File
import java.io.IOException

/**
 * A stored file read through DataFiles (in a slot: decrypted as read, from disk or by ranges from the hub), for the
 * player. The Uri is the file's path (file://).
 */
@OptIn(UnstableApi::class)
internal class StoredFileDataSource : BaseDataSource(true) {
    private var stream: SlotFile.SlotInputStream? = null
    private var uri: Uri? = null
    private var left = 0L
    private var opened = false

    override fun open(dataSpec: DataSpec): Long {
        uri = dataSpec.uri
        transferInitializing(dataSpec)
        val file = File(requireNotNull(dataSpec.uri.path))
        val s = DataFiles.openSeekable(file) ?: throw IOException("Fichier indisponible pour l'instant.")
        stream = s
        if (dataSpec.position > s.length) throw DataSourceException(PlaybackException.ERROR_CODE_IO_READ_POSITION_OUT_OF_RANGE)
        s.seek(dataSpec.position)
        left = if (dataSpec.length != C.LENGTH_UNSET.toLong()) minOf(dataSpec.length, s.length - dataSpec.position) else s.length - dataSpec.position
        opened = true
        transferStarted(dataSpec)
        return left
    }

    override fun read(buffer: ByteArray, offset: Int, length: Int): Int {
        if (length == 0) return 0
        if (left == 0L) return C.RESULT_END_OF_INPUT
        val n = requireNotNull(stream).read(buffer, offset, minOf(length.toLong(), left).toInt())
        if (n < 0) return C.RESULT_END_OF_INPUT
        left -= n
        bytesTransferred(n)
        return n
    }

    override fun getUri(): Uri? = uri

    override fun close() {
        uri = null
        try { stream?.close() } finally {
            stream = null
            if (opened) { opened = false; transferEnded() }
        }
    }
}

/** Where a video page reads from: a stored file (relative path), or the hub's copy of it by hash. */
sealed class VideoSource {
    data class Stored(val relativePath: String) : VideoSource()
    data class Hub(val url: String, val token: String, val hash: String) : VideoSource()
}

private fun clock(ms: Long): String {
    val s = (ms / 1000).coerceAtLeast(0)
    return if (s >= 3600) "%d:%02d:%02d".format(s / 3600, s / 60 % 60, s % 60) else "%d:%02d".format(s / 60, s % 60)
}

/**
 * A video in a viewer page, with its controls in a bar under it (play/pause, seek, sound). Paused when the page is
 * no longer [active]; released when it leaves. No zoom.
 */
@OptIn(UnstableApi::class)
@Composable
fun VideoPage(source: VideoSource, active: Boolean, modifier: Modifier = Modifier) {
    val context = LocalContext.current
    val player = remember(source) {
        val (factory: DataSource.Factory, uri: Uri?) = when (source) {
            is VideoSource.Stored -> {
                val file = MediaFiles.resolve(context, source.relativePath)
                if (ProfileSlot.active) DataSource.Factory { StoredFileDataSource() } to file?.let { Uri.fromFile(it) }
                else DefaultDataSource.Factory(context) to file?.let { Uri.fromFile(it) }
            }
            is VideoSource.Hub -> DefaultHttpDataSource.Factory()
                .setDefaultRequestProperties(mapOf("Authorization" to "Bearer ${source.token}"))
                .setConnectTimeoutMs(5_000).setReadTimeoutMs(30_000) to Uri.parse("${source.url.trimEnd('/')}/media/${source.hash}")
        }
        ExoPlayer.Builder(context).build().apply {
            setAudioAttributes(AudioAttributes.Builder().setUsage(C.USAGE_MEDIA).setContentType(C.AUDIO_CONTENT_TYPE_MOVIE).build(), true)
            if (uri != null) {
                setMediaSource(ProgressiveMediaSource.Factory(factory).createMediaSource(MediaItem.fromUri(uri)))
                prepare()
            }
        }
    }
    var playing by remember(player) { mutableStateOf(false) }
    var position by remember(player) { mutableLongStateOf(0L) }
    var duration by remember(player) { mutableLongStateOf(0L) }
    var ratio by remember(player) { mutableFloatStateOf(16f / 9f) }
    var muted by remember(player) { mutableStateOf(false) }
    var error by remember(player) { mutableStateOf<String?>(null) }
    var seeking by remember(player) { mutableStateOf<Float?>(null) }

    DisposableEffect(player) {
        val listener = object : Player.Listener {
            override fun onIsPlayingChanged(isPlaying: Boolean) { playing = isPlaying }
            override fun onVideoSizeChanged(videoSize: VideoSize) {
                if (videoSize.width > 0 && videoSize.height > 0) ratio = videoSize.width * videoSize.pixelWidthHeightRatio / videoSize.height
            }
            override fun onPlayerError(e: PlaybackException) { error = "Lecture impossible (${e.errorCodeName})." }
            override fun onPlaybackStateChanged(state: Int) {
                if (player.duration != C.TIME_UNSET) duration = player.duration
                if (state == Player.STATE_ENDED) { player.pause(); player.seekTo(0) }
            }
        }
        player.addListener(listener)
        onDispose {
            player.removeListener(listener)
            player.release()
        }
    }
    LaunchedEffect(active) { if (!active) player.pause() }
    LaunchedEffect(player, playing) {
        while (true) {
            if (seeking == null) position = player.currentPosition
            if (player.duration != C.TIME_UNSET) duration = player.duration
            if (!playing) break
            delay(250)
        }
    }

    Column(modifier) {
        Box(Modifier.weight(1f).fillMaxWidth(), contentAlignment = Alignment.Center) {
            AndroidView(
                factory = { TextureView(it).also { v -> player.setVideoTextureView(v) } },
                modifier = Modifier.fillMaxWidth().aspectRatio(ratio.coerceIn(0.2f, 5f), matchHeightConstraintsFirst = ratio < 1f),
            )
            error?.let { Text(it, fontSize = 13.sp, color = Palette.TextMuted, modifier = Modifier.padding(16.dp)) }
        }
        Row(Modifier.fillMaxWidth().background(Color(0xFF07070A)).padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            TextButton(onClick = { if (player.isPlaying) player.pause() else { error = null; player.play() } }) {
                Text(if (playing) "❚❚" else "▶", fontSize = 18.sp)
            }
            Slider(
                value = seeking ?: if (duration > 0) position.toFloat() / duration else 0f,
                onValueChange = { seeking = it },
                onValueChangeFinished = {
                    seeking?.let { f -> if (duration > 0) { position = (f * duration).toLong(); player.seekTo(position) } }
                    seeking = null
                },
                modifier = Modifier.weight(1f),
            )
            Text("${clock(position)} / ${clock(duration)}", fontSize = 11.sp, color = Palette.TextMuted, modifier = Modifier.padding(horizontal = 6.dp))
            TextButton(onClick = { muted = !muted; player.volume = if (muted) 0f else 1f }) { Text(if (muted) "🔇" else "🔊", fontSize = 16.sp) }
        }
    }
}
