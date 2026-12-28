package com.akashicrecords.music

import android.content.Context
import android.net.Uri
import android.widget.Toast
import androidx.annotation.OptIn
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.LifecycleOwner
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import androidx.media3.extractor.DefaultExtractorsFactory
import com.akashicrecords.ClassicMaterial
import com.akashicrecords.Palette
import com.akashicrecords.R
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.BlindTestResult
import com.akashicrecords.data.MusicTrack
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.media.LocalImage
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.slot.DataFiles
import com.akashicrecords.slot.findActivity
import com.akashicrecords.sortedByFrench
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext

// Musique › « Blind test » (mockups docs/blind-test): the choices, then ten songs to recognise from 1, 2, 4, 8 and 15
// seconds, each answer in turn, then the ten songs to hear again. The rules are in BlindTest.kt. It has a player of its
// own: nothing heard here counts as a listen. One set of screens for both looks: only the pieces at the bottom differ.
// Same feature on the PC (Views/BlindTestWindow.cs).

private const val SETUP = 0
private const val LIVE = 1
private const val END = 2

private const val FROM_LIBRARY = 0
private const val FROM_ARTIST = 1
private const val FROM_MOOD = 2

/** The game being played, kept while the screen is made again (rotation). Gone with the app: back to the choices. */
private object Running {
    var game: BlindTestGame? = null
    var source = ""
    var name = ""
    var hard = false
    var heard: Any? = null // the excerpt already played by itself: not again after a rotation
    var record: String? = null // the end: said once the game is written
    var resumeMusic = false
}

/** The player of the game: one song at a time, stopped at [until]. */
@OptIn(UnstableApi::class)
private class BlindSound(context: Context) {
    var playing by mutableStateOf(false)
        private set
    var songId by mutableIntStateOf(0)
        private set
    /** Where the excerpt stops, in ms (null: the song goes on). */
    var until by mutableStateOf<Long?>(null)
        private set
    var onUnreadable: () -> Unit = {}
    private var start = 0L
    private var hard = false
    private var spot: Double? = null
    private var length = 0 // seconds asked, to play once the song is open
    private var opened = false

    private val exo = ExoPlayer.Builder(context)
        .setAudioAttributes(AudioAttributes.Builder().setUsage(C.USAGE_MEDIA).setContentType(C.AUDIO_CONTENT_TYPE_MUSIC).build(), true)
        .setHandleAudioBecomingNoisy(true)
        // An MP3 without a table of its own can be started from inside too.
        .setMediaSourceFactory(DefaultMediaSourceFactory(context, DefaultExtractorsFactory().setConstantBitrateSeekingEnabled(true)).setDataSourceFactory(HubStream.factory(context)))
        .build().apply {
            addListener(object : Player.Listener {
                override fun onIsPlayingChanged(isPlaying: Boolean) { playing = isPlaying }
                override fun onPlayerError(error: PlaybackException) = onUnreadable()
                override fun onPlaybackStateChanged(state: Int) {
                    if (state != Player.STATE_READY || opened) return
                    opened = true
                    spot?.let { if (duration > 0) start = (BlindTest.startAt(duration / 1000.0, hard, it) * 1000).toLong() }
                    if (length > 0) excerpt(length)
                }
            })
        }

    /** [spot]: where the excerpts are taken (null: the song from its beginning). */
    fun load(id: Int, uri: Uri, hard: Boolean, spot: Double?) {
        exo.playWhenReady = false
        opened = false
        songId = id
        start = 0
        length = 0
        until = null
        this.hard = hard
        this.spot = spot
        exo.setMediaItem(MediaItem.fromUri(uri))
        exo.prepare()
    }

    fun holds(id: Int, spot: Double) = songId == id && this.spot == spot

    fun excerpt(seconds: Int) {
        length = seconds
        if (!opened) return
        exo.seekTo(start)
        until = start + seconds * 1000L
        exo.play()
    }

    /** The song goes on from where it is. */
    fun goOn() {
        length = 0
        until = null
        if (exo.playbackState == Player.STATE_ENDED) exo.seekTo(0)
        exo.play()
    }

    fun hush() { length = 0; exo.pause() }
    fun stopAtEnd() { until?.let { if (exo.currentPosition >= it) exo.pause() } }
    fun release() = exo.release()
}

/** The whole game over the app. [tracks]: the library. The music pauses for it, and goes on after. */
@Composable
internal fun BlindTestScreen(db: AkashicDatabase, library: MusicLibrary, player: PlayerConnection, tracks: List<MusicTrack>, onClose: () -> Unit) {
    LaunchedEffect(player.controller) {
        player.controller?.let { if (it.isPlaying) { Running.resumeMusic = true; it.pause() } }
    }
    val close = {
        Running.game = null
        if (Running.resumeMusic) player.controller?.play()
        Running.resumeMusic = false
        onClose()
    }
    if (isNewLook()) ProvideMusicLook { BlindPages(db, library, tracks, close) }
    else ClassicMaterial { BlindPages(db, library, tracks, close) }
}

@Composable
private fun BlindPages(db: AkashicDatabase, library: MusicLibrary, tracks: List<MusicTrack>, onClose: () -> Unit) {
    val context = LocalContext.current
    var page by rememberSaveable { mutableIntStateOf(SETUP) }
    if (page != SETUP && Running.game == null) page = SETUP // the app was put away for good meanwhile
    var version by remember { mutableIntStateOf(0) } // the game moved on: it is drawn again
    var failures by remember { mutableIntStateOf(0) }
    val byId = remember(tracks) { tracks.associateBy { it.Id } }

    val sound = remember { BlindSound(context.applicationContext) }
    DisposableEffect(sound) { onDispose { sound.release() } }
    LaunchedEffect(sound.playing, sound.until) {
        while (sound.playing && sound.until != null) { sound.stopAtEnd(); delay(15) }
    }
    val lifecycle = (context.findActivity() as? LifecycleOwner)?.lifecycle
    DisposableEffect(lifecycle) {
        val observer = LifecycleEventObserver { _, e -> if (e == Lifecycle.Event.ON_STOP) sound.hush() }
        lifecycle?.addObserver(observer)
        onDispose { lifecycle?.removeObserver(observer) }
    }

    val playable by produceState<List<BlindSong>?>(null, tracks) {
        value = withContext(Dispatchers.Default) {
            BlindTest.pool(tracks.filter { library.uriFor(it) != null }.map { BlindSong(it.Id, it.Title, it.Artist, it.DurationSeconds) })
        }
    }

    fun stop() {
        sound.hush()
        val game = Running.game
        page = if (game != null && game.played.isNotEmpty()) END else SETUP
    }
    sound.onUnreadable = {
        val game = Running.game
        if (page == LIVE && game?.current?.done == false) {
            // Unreadable: another song takes its place. Several in a row: the server is out of reach.
            if (++failures >= 5) {
                Toast.makeText(context, "Ces morceaux ne se lisent pas : vérifie la connexion.", Toast.LENGTH_LONG).show()
                stop()
            } else {
                game.replace()
                if (game.over) page = END
                version++
            }
        } else if (page == END) notOnPhone(context)
    }

    val back = { if (page == LIVE) stop() else onClose() }
    Dialog(onDismissRequest = back, properties = DialogProperties(usePlatformDefaultWidth = false, dismissOnClickOutside = false)) {
        PageColumn {
            when (page) {
                SETUP -> SetupPage(db, library, byId, playable, onClose) { game ->
                    Running.game = game
                    Running.heard = null
                    Running.record = null
                    failures = 0
                    page = LIVE
                }
                LIVE -> Running.game?.let { game ->
                    val round = game.current ?: return@let
                    LaunchedEffect(round) {
                        val uri = byId[round.song.id]?.let(library::uriFor)
                        if (uri == null) { sound.onUnreadable(); return@LaunchedEffect }
                        if (!sound.holds(round.song.id, round.spot)) sound.load(round.song.id, uri, Running.hard, round.spot)
                        // The first excerpt comes by itself.
                        if (!round.done && Running.heard != round to 0 && round.step == 0) {
                            Running.heard = round to 0
                            sound.excerpt(BlindTest.STEPS[0])
                        }
                    }
                    key(version) {
                        GameHead(game) { stop() }
                        if (round.done) AnswerPage(round, byId[round.song.id], last = game.index == game.rounds.lastIndex) {
                            sound.hush()
                            game.next()
                            if (game.over) page = END
                            version++
                        }
                    }
                    if (!round.done) RoundPage(round, version, sound, playable.orEmpty()) { song ->
                        failures = 0
                        round.answer(song)
                        if (round.done) sound.goOn() else sound.excerpt(BlindTest.STEPS[round.step])
                        version++
                    }
                }
                else -> Running.game?.let { game ->
                    EndPage(db, game, byId, sound, library, onAgain = { sound.hush(); Running.game = null; page = SETUP }, onClose = onClose)
                }
            }
        }
    }
}

// ---- 1. The choices ----

@kotlin.OptIn(ExperimentalLayoutApi::class)
@Composable
private fun ColumnScope.SetupPage(
    db: AkashicDatabase, library: MusicLibrary, byId: Map<Int, MusicTrack>, playable: List<BlindSong>?,
    onClose: () -> Unit, onStart: (BlindTestGame) -> Unit,
) {
    val c = blindColors()
    // The choices stay as they were for the next game.
    var from by rememberSaveable { mutableIntStateOf(Setup.from) }
    var artist by rememberSaveable { mutableStateOf(Setup.artist) }
    var mood by rememberSaveable { mutableStateOf(Setup.mood) }
    var hard by rememberSaveable { mutableStateOf(Setup.hard) }
    var typed by rememberSaveable { mutableStateOf("") }
    SideEffect { Setup.from = from; Setup.artist = artist; Setup.mood = mood; Setup.hard = hard }

    val songs = playable.orEmpty()
    val moods by produceState<List<Pair<String, List<BlindSong>>>?>(null, playable) {
        if (playable == null) return@produceState
        value = withContext(Dispatchers.IO) {
            // By track, not by song: a song in two files counts for the ambiances of both.
            db.moodDao().getAll().sortedByFrench { it.Name }.map { m ->
                m.Name to BlindTest.pool(db.trackMoodDao().trackIdsForMood(m.Id).mapNotNull(byId::get).filter { library.uriFor(it) != null }.map { BlindSong(it.Id, it.Title, it.Artist, it.DurationSeconds) })
            }.filter { it.second.isNotEmpty() }
        }
    }
    val pool = remember(songs, moods, from, artist, mood) {
        when (from) {
            FROM_LIBRARY -> songs
            FROM_ARTIST -> if (artist.isEmpty()) emptyList() else MusicPicker.artistKey(artist).let { k -> songs.filter { it.artistKey == k } }
            else -> moods?.firstOrNull { it.first == mood }?.second.orEmpty()
        }
    }
    val source = when (from) { FROM_LIBRARY -> BlindTest.LIBRARY; FROM_ARTIST -> BlindTest.artistSource(artist); else -> BlindTest.moodSource(mood) }
    val asked = minOf(pool.size, BlindTest.SONGS_PER_GAME)
    val record by produceState<Int?>(null, source, hard, asked) { value = withContext(Dispatchers.IO) { db.blindTestDao().record(source, hard, asked) } }
    val here = remember(pool) { pool.count { s -> byId[s.id]?.let(library::isLocal) == true } }

    Row(Modifier.fillMaxWidth().padding(start = 20.dp, end = 8.dp, top = 12.dp, bottom = 4.dp), verticalAlignment = Alignment.CenterVertically) {
        if (isNewLook()) Text("Blind test", style = LocalSectionStyle.current.displayText(27.sp), modifier = Modifier.weight(1f))
        else Text("Blind test", fontSize = 22.sp, fontWeight = FontWeight.Bold, color = c.ink, modifier = Modifier.weight(1f))
        QuietButton("Fermer", onClose)
    }
    Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(horizontal = 20.dp)) {
        SectionLabel("Morceaux")
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            ChoiceChip("Toute la bibliothèque", from == FROM_LIBRARY) { from = FROM_LIBRARY }
            ChoiceChip("Un artiste", from == FROM_ARTIST) { from = FROM_ARTIST }
            ChoiceChip("Une ambiance", from == FROM_MOOD) { from = FROM_MOOD }
        }
        if (from == FROM_ARTIST) {
            Spacer(Modifier.height(8.dp))
            InputField(typed, "Chercher un artiste") { typed = it }
            Spacer(Modifier.height(6.dp))
            val artists = remember(songs, typed) { BlindTest.artists(songs, typed, 12) }
            FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                artists.forEach { (name, count) -> ChoiceChip("$name · $count", MusicPicker.artistKey(name) == MusicPicker.artistKey(artist)) { artist = name } }
            }
            if (playable != null && artists.isEmpty()) Muted("Aucun artiste avec au moins ${BlindTest.MIN_ARTIST_SONGS} morceaux.")
        } else if (from == FROM_MOOD) {
            Spacer(Modifier.height(4.dp))
            FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                moods?.forEach { (name, list) -> ChoiceChip("$name · ${list.size}", name == mood) { mood = name } }
            }
            if (moods?.isEmpty() == true) Muted("Aucun morceau n'a encore d'ambiance.")
        }
        Row(
            Modifier.fillMaxWidth().padding(top = 16.dp).clickable(role = Role.Switch) { hard = !hard }.padding(vertical = 4.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Column(Modifier.weight(1f)) {
                Text("Mode difficile", fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = c.ink)
                Muted("L'extrait est pris n'importe où, même dans l'intro ou à la fin.")
            }
            Switch(
                checked = hard, onCheckedChange = { hard = it },
                colors = SwitchDefaults.colors(
                    checkedThumbColor = c.onAccent, checkedTrackColor = c.accent, checkedBorderColor = c.accent,
                    uncheckedThumbColor = c.ink, uncheckedTrackColor = c.track, uncheckedBorderColor = c.line,
                ),
            )
        }
        SectionLabel("Points")
        Muted("Trouvé en 1 s : 10 points, puis 8, 6, 4 et 2." + if (from == FROM_ARTIST) "" else "\nLe bon artiste seul : la moitié.")
        Spacer(Modifier.height(14.dp))
        if (playable != null) Muted(
            when {
                pool.isEmpty() && from == FROM_ARTIST -> "Choisis un artiste."
                pool.isEmpty() && from == FROM_MOOD && moods?.isNotEmpty() == true -> "Choisis une ambiance."
                else -> BlindTest.poolText(pool.size) + when {
                    here == pool.size -> ""
                    here == 0 -> "\nAucun n'est sur ce téléphone : ils viennent du serveur."
                    here == 1 -> "\n1 est sur ce téléphone : il passe d'abord."
                    else -> "\n$here sont sur ce téléphone : ils passent d'abord."
                }
            },
        )
        Spacer(Modifier.height(16.dp))
    }
    Column(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 12.dp), horizontalAlignment = Alignment.CenterHorizontally) {
        record?.let { Muted("Ton record ici : $it sur ${asked * BlindTest.POINTS[0]}"); Spacer(Modifier.height(8.dp)) }
        MainButton("Commencer", Modifier.fillMaxWidth(), enabled = pool.isNotEmpty()) {
            Running.source = source
            Running.name = when (from) { FROM_LIBRARY -> "toute la bibliothèque"; FROM_ARTIST -> artist; else -> mood }
            Running.hard = hard
            onStart(BlindTestGame(BlindTest.draw(pool) { s -> byId[s.id]?.let(library::isLocal) == true }, artistCounts = from != FROM_ARTIST))
        }
    }
}

private object Setup {
    var from = FROM_LIBRARY
    var artist = ""
    var mood = ""
    var hard = false
}

// ---- 2. A song to find ----

@Composable
private fun GameHead(game: BlindTestGame, onStop: () -> Unit) {
    val c = blindColors()
    Row(Modifier.fillMaxWidth().padding(start = 20.dp, end = 8.dp, top = 10.dp), verticalAlignment = Alignment.CenterVertically) {
        Text("Morceau ${game.index + 1} sur ${game.rounds.size}", fontSize = 17.sp, fontWeight = FontWeight.SemiBold, color = c.ink, modifier = Modifier.weight(1f))
        Text(BlindTest.pointsText(game.score), fontSize = 15.sp, color = c.ink)
        QuietButton("Arrêter", onStop)
    }
}

/** [version]: moves with every answer; what is typed is cleared, the keyboard stays. */
@Composable
private fun ColumnScope.RoundPage(round: BlindRound, version: Int, sound: BlindSound, songs: List<BlindSong>, onAnswer: (BlindSong?) -> Unit) {
    val c = blindColors()
    var typed by rememberSaveable(round, version) { mutableStateOf("") }
    val step = key(version) { round.step }
    val guesses = key(version) { round.guesses.toList() }
    val seconds = BlindTest.STEPS[step]
    val found by produceState(emptyList<BlindSong>(), typed, version, songs) {
        val tried = guesses.mapNotNull { it.song }
        value = withContext(Dispatchers.Default) { BlindTest.suggest(songs, typed, 5) { s -> tried.any { it.sameTitle(s) } } }
    }
    Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(horizontal = 20.dp)) {
        Row(Modifier.fillMaxWidth().padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            BlindTest.STEPS.forEachIndexed { i, s ->
                Column(Modifier.weight(1f), horizontalAlignment = Alignment.CenterHorizontally) {
                    Box(Modifier.fillMaxWidth().height(6.dp).clip(RoundedCornerShape(3.dp)).background(if (i <= step) c.ink else c.track))
                    Text("$s s", fontSize = 12.sp, fontWeight = if (i == step) FontWeight.SemiBold else null, color = if (i == step) c.ink else c.muted, modifier = Modifier.padding(top = 4.dp))
                }
            }
        }
        Row(Modifier.fillMaxWidth().padding(vertical = 10.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(
                Modifier.size(76.dp).clip(CircleShape).background(c.accent)
                    .clickable(role = Role.Button) { if (sound.playing) sound.hush() else sound.excerpt(seconds) }
                    .semantics { contentDescription = if (sound.playing) "Pause" else "Réécouter $seconds s" },
                contentAlignment = Alignment.Center,
            ) { Icon(painterResource(if (sound.playing) R.drawable.ic_pause else R.drawable.ic_play), null, Modifier.size(36.dp), tint = c.onAccent) }
            Column(Modifier.weight(1f).padding(horizontal = 14.dp)) {
                Text(if (sound.playing) "Extrait de $seconds s" else "Réécouter $seconds s", fontSize = 16.sp, fontWeight = FontWeight.SemiBold, color = c.ink)
                Muted("${BlindTest.pointsText(BlindTest.POINTS[step])} si tu trouves")
            }
            SecondButton("Passer", Modifier) { onAnswer(null) }
        }
        guesses.forEach { g ->
            Text(
                buildAnnotatedString {
                    append("${BlindTest.STEPS[g.step]} s   ")
                    if (g.song == null) append("Passé") else withStyle(SpanStyle(color = c.ink, fontWeight = FontWeight.SemiBold)) { append(g.song.title) }
                    if (g.goodArtist) withStyle(SpanStyle(color = GOOD)) { append("   bon artiste") }
                },
                fontSize = 14.sp, color = c.muted, modifier = Modifier.padding(vertical = 2.dp),
            )
        }
        Spacer(Modifier.height(8.dp))
        InputField(typed, "Tape un titre ou un artiste") { typed = it }
        Spacer(Modifier.height(6.dp))
        if (typed.isNotBlank()) Column(Modifier.fillMaxWidth().clip(RoundedCornerShape(c.radius)).background(c.card)) {
            found.forEach { song ->
                Column(Modifier.fillMaxWidth().clickable { onAnswer(song) }.heightIn(min = 48.dp).padding(horizontal = 14.dp, vertical = 6.dp), verticalArrangement = Arrangement.Center) {
                    Text(song.title, fontSize = 15.sp, color = c.ink, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    if (song.artist.isNotBlank()) Text(song.artist, fontSize = 13.sp, color = c.muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
            }
        }
        Spacer(Modifier.height(12.dp))
    }
}

// ---- 3. The answer; the song goes on ----

@Composable
private fun ColumnScope.AnswerPage(round: BlindRound, track: MusicTrack?, last: Boolean, onNext: () -> Unit) {
    val c = blindColors()
    val keyboard = LocalSoftwareKeyboardController.current
    LaunchedEffect(Unit) { keyboard?.hide() }
    Column(
        Modifier.weight(1f).fillMaxWidth().verticalScroll(rememberScrollState()).padding(horizontal = 20.dp, vertical = 16.dp),
        horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center,
    ) {
        Cover(track, 230.dp)
        Text(round.song.title, fontSize = 24.sp, lineHeight = 30.sp, fontWeight = FontWeight.Bold, color = c.ink, textAlign = TextAlign.Center, modifier = Modifier.padding(top = 20.dp))
        Text(round.song.artist, fontSize = 16.sp, color = c.muted, textAlign = TextAlign.Center)
        Text(round.resultText, fontSize = 18.sp, fontWeight = FontWeight.SemiBold, color = if (round.points > 0) GOOD else c.ink, modifier = Modifier.padding(top = 16.dp))
    }
    MainButton(if (last) "Voir le résultat" else "Morceau suivant", Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 12.dp), onClick = onNext)
}

// ---- 4. The end ----

@Composable
private fun ColumnScope.EndPage(
    db: AkashicDatabase, game: BlindTestGame, byId: Map<Int, MusicTrack>, sound: BlindSound, library: MusicLibrary,
    onAgain: () -> Unit, onClose: () -> Unit,
) {
    val context = LocalContext.current
    val c = blindColors()
    val played = game.played
    var record by remember { mutableStateOf(Running.record.orEmpty()) }
    LaunchedEffect(game) {
        if (Running.record != null) return@LaunchedEffect // already written (rotation)
        Running.record = if (!game.over) "Partie arrêtée" else if (played.isEmpty()) "" else withContext(NonCancellable + Dispatchers.IO) {
            val best = db.blindTestDao().record(Running.source, Running.hard, played.size)
            db.blindTestDao().add(BlindTestResult(PlayedAt = nowIso(), Source = Running.source, Hard = Running.hard, Songs = played.size, Score = game.score))
            if (best == null) "" else if (game.score > best) NEW_RECORD else "Ton record : $best"
        }
        record = Running.record.orEmpty()
    }
    Row(Modifier.fillMaxWidth().padding(start = 20.dp, end = 20.dp, top = 18.dp, bottom = 8.dp), verticalAlignment = Alignment.Bottom) {
        Column(Modifier.weight(1f)) {
            Muted("Blind test · ${Running.name}" + if (Running.hard) " · difficile" else "")
            Text(
                buildAnnotatedString {
                    withStyle(SpanStyle(fontSize = 52.sp, fontWeight = FontWeight.Bold)) { append("${game.score}") }
                    withStyle(SpanStyle(fontSize = 20.sp, fontWeight = FontWeight.SemiBold)) { append(" sur ${if (game.over) game.maxScore else played.size * BlindTest.POINTS[0]}") }
                },
                color = c.ink, lineHeight = 58.sp,
            )
        }
        Text(record, fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = if (record == NEW_RECORD) GOOD else c.ink, modifier = Modifier.padding(bottom = 10.dp))
    }
    Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(horizontal = 12.dp)) {
        if (played.isEmpty()) Muted("Aucun de ces morceaux n'a pu être lu.")
        played.forEach { r ->
            val on = sound.playing && sound.songId == r.song.id
            Row(
                Modifier.fillMaxWidth().clip(RoundedCornerShape(c.radius))
                    .clickable(onClickLabel = if (on) "Arrêter" else "Écouter") {
                        val uri = byId[r.song.id]?.let(library::uriFor)
                        when {
                            on -> sound.hush()
                            uri == null -> notOnPhone(context)
                            else -> { if (sound.songId != r.song.id) sound.load(r.song.id, uri, false, null); sound.goOn() }
                        }
                    }.padding(horizontal = 8.dp, vertical = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Cover(byId[r.song.id], 40.dp)
                Column(Modifier.weight(1f).padding(horizontal = 12.dp)) {
                    Text(r.song.title, fontSize = 15.sp, color = c.ink, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(listOf(r.song.artist, r.shortText).filter { it.isNotBlank() }.joinToString(" · "), fontSize = 13.sp, color = c.muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
                Text("${r.points}", fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = c.ink)
                Icon(painterResource(if (on) R.drawable.ic_pause else R.drawable.ic_play), null, Modifier.padding(start = 12.dp).size(22.dp), tint = c.ink)
            }
        }
    }
    Row(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 12.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        SecondButton("Rejouer", Modifier.weight(1f), onAgain)
        MainButton("Terminer", Modifier.weight(1f), onClick = onClose)
    }
}

private const val NEW_RECORD = "Nouveau record"

// ---- The pieces, each in the two looks ----

private val GOOD = Color(0xFF8FE0B0)

private class BlindColors(
    val page: Brush, val card: Color, val ink: Color, val muted: Color, val track: Color, val accent: Color, val onAccent: Color, val line: Color, val radius: Dp,
)

@Composable
private fun blindColors(): BlindColors =
    if (isNewLook()) LocalSectionStyle.current.let {
        BlindColors(Brush.verticalGradient(0f to it.deep, 0.34f to it.pageAlt, 0.78f to it.page, 1f to it.page), it.card, it.ink, it.inkMuted, it.deepTrack, it.accent, it.onAccent, it.inkMuted, 14.dp)
    } else BlindColors(SolidColor(Palette.AppBg), Palette.Surface1, Palette.Text, Palette.TextMuted, Palette.Surface3, Palette.Accent, Palette.AppBg, Palette.BorderStrong, 8.dp)

@Composable
private fun PageColumn(content: @Composable ColumnScope.() -> Unit) {
    val text = if (isNewLook()) TextStyle(fontFamily = LocalSectionStyle.current.base.body) else LocalTextStyle.current.copy(lineHeight = androidx.compose.ui.unit.TextUnit.Unspecified)
    CompositionLocalProvider(LocalTextStyle provides text) {
        Column(Modifier.fillMaxSize().background(blindColors().page).imePadding(), content = content)
    }
}

@Composable
private fun SectionLabel(text: String) =
    Text(text, fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = blindColors().ink, modifier = Modifier.padding(top = 16.dp, bottom = 6.dp))

@Composable
private fun Muted(text: String) = Text(text, fontSize = 14.sp, lineHeight = 20.sp, color = blindColors().muted)

@Composable
private fun ChoiceChip(text: String, selected: Boolean, onClick: () -> Unit) {
    if (isNewLook()) PillChip(text, selected = selected, onClick = onClick)
    else FilterChip(selected = selected, onClick = onClick, label = { Text(text) })
}

@Composable
private fun MainButton(text: String, modifier: Modifier, enabled: Boolean = true, onClick: () -> Unit) {
    if (isNewLook()) PillButton(text, onClick, modifier, enabled = enabled)
    else Button(onClick, modifier.heightIn(min = 48.dp), enabled = enabled) { Text(text) }
}

@Composable
private fun SecondButton(text: String, modifier: Modifier, onClick: () -> Unit) {
    if (isNewLook()) PillButton(text, onClick, modifier, primary = false)
    else OutlinedButton(onClick, modifier.heightIn(min = 48.dp)) { Text(text, maxLines = 1) }
}

@Composable
private fun QuietButton(text: String, onClick: () -> Unit) {
    // White: pink on the top of the page would be hard to read.
    if (isNewLook()) TextAction(text, onClick, color = LocalSectionStyle.current.ink) else TextButton(onClick, Modifier.heightIn(min = 48.dp)) { Text(text) }
}

@Composable
private fun InputField(value: String, hint: String, onChange: (String) -> Unit) {
    val c = blindColors()
    BasicTextField(
        value, onChange, singleLine = true, cursorBrush = SolidColor(c.ink),
        textStyle = LocalTextStyle.current.copy(fontSize = 16.sp, color = c.ink),
        modifier = Modifier.fillMaxWidth().semantics { contentDescription = hint },
        decorationBox = { inner ->
            Box(
                Modifier.fillMaxWidth().height(50.dp).clip(RoundedCornerShape(c.radius)).background(c.card)
                    .border(1.dp, c.line, RoundedCornerShape(c.radius)).padding(horizontal = 14.dp),
                contentAlignment = Alignment.CenterStart,
            ) {
                if (value.isEmpty()) Text(hint, fontSize = 16.sp, color = c.muted, maxLines = 1)
                inner()
            }
        },
    )
}

/** The song's cover, or the album's gradient; cropped to a square. */
@Composable
private fun Cover(track: MusicTrack?, size: Dp) {
    val context = LocalContext.current
    val path = track?.CoverImagePath?.takeIf { it.isNotBlank() }
    val here = remember(path) { path != null && MediaFiles.resolve(context, path)?.let(DataFiles::exists) == true }
    val colours = MusicAlbumGradients[Math.floorMod(track?.Album.orEmpty().hashCode(), MusicAlbumGradients.size)]
    Box(Modifier.size(size).clip(RoundedCornerShape(if (size > 100.dp) 14.dp else 7.dp)).background(Brush.linearGradient(colours))) {
        if (here) LocalImage(path!!, Modifier.fillMaxSize(), maxSide = if (size > 100.dp) 800 else 160)
    }
}
