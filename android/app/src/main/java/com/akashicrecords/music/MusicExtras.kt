package com.akashicrecords.music

import com.akashicrecords.style.*
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.ui.graphics.Color
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.Dp
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.DownloadFolder
import com.akashicrecords.data.DownloadItem
import com.akashicrecords.data.MusicTrack
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// "SIMILAIRES" for the playing track (desktop panel under the player). Rows: see RemoteTrackList.
@Composable
internal fun SimilarPanel(
    db: AkashicDatabase,
    player: PlayerConnection,
    library: List<MusicTrack>,
    onPlayLocal: (MusicTrack) -> Unit,
) {
    val ui = player.ui
    // Seed = what is playing: a library track or a suggestion (chained or not), with the
    // suggestion's clean title/artist. Only a title started from this list keeps the current list
    // (tapping a row must not swap the list under the finger) — unless there is no list yet.
    var seed by remember { mutableStateOf<Pair<String, String>?>(null) }
    var album by remember { mutableStateOf("") }
    LaunchedEffect(ui.title, ui.artist, ui.fromSimilarTab) {
        if (ui.title.isBlank()) return@LaunchedEffect
        if (ui.fromSimilarTab && seed != null) return@LaunchedEffect
        seed = (ui.suggestionTitle ?: ui.title) to (ui.suggestionArtist ?: ui.artist)
        album = ui.album
    }
    var list by remember { mutableStateOf<List<SimilarTrack>>(emptyList()) }
    var loading by remember { mutableStateOf(false) }

    // Seconds until iTunes lets requests through again, when the list came back empty because of its limit.
    var limitedFor by remember { mutableStateOf(0L) }
    Recommendations.keepIdsIn(androidx.compose.ui.platform.LocalContext.current)
    LaunchedEffect(seed) {
        val (t, a) = seed ?: return@LaunchedEffect
        loading = true
        limitedFor = 0
        // Empty because of the iTunes limit (not an unknown title): says so, waits, tries again — twice at most.
        repeat(3) { attempt ->
            val refusals = ItunesGate.refusalCount()
            list = withContext(Dispatchers.IO) { Recommendations.similar(t, a, userAsked = true) }
            val wait = ItunesGate.searchWaitMs()
            if (list.isNotEmpty() || ItunesGate.refusalCount() == refusals || attempt == 2) { loading = false; limitedFor = 0; return@LaunchedEffect }
            loading = false
            val until = System.currentTimeMillis() + maxOf(wait, 5_000)
            while (System.currentTimeMillis() < until) {
                limitedFor = (until - System.currentTimeMillis() + 999) / 1000
                kotlinx.coroutines.delay(1_000)
            }
            limitedFor = 0
            loading = true
        }
    }

    val s = seed
    if (s == null) {
        Text("Lance une piste : les titres similaires apparaissent ici.", color = MusicInk.textMuted, modifier = Modifier.padding(12.dp))
        return
    }
    Column(Modifier.fillMaxSize()) {
        Row(Modifier.padding(horizontal = 12.dp), verticalAlignment = Alignment.CenterVertically) {
            // The song as it was searched (a file name brought back to title — artist).
            val shown = remember(s) { Recommendations.seed(s.first, s.second).let { (t, a) -> if (a.isBlank()) t else "$t — $a" } }
            Text("Autour de « $shown »", fontSize = 12.sp, color = MusicInk.textFaint, modifier = Modifier.weight(1f), maxLines = 1, overflow = TextOverflow.Ellipsis)
            TextButton(onClick = { seed = s.copy() }, enabled = !loading) { Text("⟳") }
        }
        // The artist on MusicBrainz: the close artists (ListenBrainz) need it. Said plainly, with a button to look it
        // up again when it was not found or MusicBrainz did not answer.
        val linkArtist = remember(s) { Recommendations.seed(s.first, s.second).second }
        if (linkArtist.isNotBlank()) {
            var link by remember(s) { mutableStateOf(Recommendations.artistLink(linkArtist)) }
            var finding by remember(s) { mutableStateOf(false) }
            LaunchedEffect(loading) { if (!loading) link = Recommendations.artistLink(linkArtist) }
            val linkScope = rememberCoroutineScope()
            Row(Modifier.padding(horizontal = 12.dp), verticalAlignment = Alignment.CenterVertically) {
                val text = when {
                    finding -> "Recherche de « $linkArtist » sur MusicBrainz…"
                    link.state == Recommendations.LinkState.FOUND ->
                        "Artistes proches : « $linkArtist » reconnu sur MusicBrainz" +
                            (link.name?.takeIf { !it.equals(linkArtist, ignoreCase = true) }?.let { " (comme « $it »)" } ?: "")
                    link.state == Recommendations.LinkState.NOT_FOUND -> "« $linkArtist » introuvable sur MusicBrainz : pas d'artistes proches"
                    link.state == Recommendations.LinkState.NO_ANSWER -> "MusicBrainz n'a pas répondu : pas d'artistes proches"
                    else -> "Artistes proches : « $linkArtist » pas encore cherché sur MusicBrainz"
                }
                Text(text, fontSize = 12.sp, color = MusicInk.textFaint, modifier = Modifier.weight(1f))
                if (!finding && link.state != Recommendations.LinkState.FOUND) {
                    TextButton(onClick = {
                        finding = true
                        linkScope.launch {
                            link = withContext(Dispatchers.IO) { Recommendations.findArtist(linkArtist, forced = true) }
                            finding = false
                            if (link.state == Recommendations.LinkState.FOUND) seed = s.copy() // the list again, with its close artists
                        }
                    }) { Text("Chercher") }
                }
            }
        }
        when {
            loading -> Text("Recherche…", color = MusicInk.textMuted, modifier = Modifier.padding(12.dp))
            limitedFor > 0 -> Text("Trop de demandes à iTunes cette minute : nouvel essai dans $limitedFor s.", color = MusicInk.textMuted, modifier = Modifier.padding(12.dp))
            list.isEmpty() -> Text("Aucune suggestion (pas de réseau, ou titre inconnu des catalogues).", color = MusicInk.textMuted, modifier = Modifier.padding(12.dp))
        }
        // Suggestions go into the folder of the album that is playing (they are "around" it).
        RemoteTrackList(db, player, library, list, albumFor = { album }, onPlayLocal = onPlayLocal, modifier = Modifier.weight(1f))
    }
}

// "RECHERCHER", Spotify-style: best match, then songs (re-ranked, see SearchRanking), artists and albums.
// Tapping an artist or an album opens its songs; "← Résultats" comes back. Song rows: see RemoteTrackRow.
@Composable
internal fun SearchPanel(
    db: AkashicDatabase,
    player: PlayerConnection,
    library: List<MusicTrack>,
    onPlayLocal: (MusicTrack) -> Unit,
) {
    // The query survives tab swipes and visits for the life of the app; its results come back from the cache.
    var query by rememberSaveable { mutableStateOf("") }
    // yt-dlp ready before the first tap (unpacking, daily update): the tap only has the song to fetch.
    val warmContext = androidx.compose.ui.platform.LocalContext.current
    // A little later: yt-dlp's start-up is heavy and would compete with the music section opening.
    LaunchedEffect(Unit) { kotlinx.coroutines.delay(4_000); Downloader.warmUp(warmContext) }
    var tracks by remember { mutableStateOf<List<SimilarTrack>?>(null) }
    var extras by remember { mutableStateOf<OnlineExtras?>(null) }
    var extrasFor by remember { mutableStateOf("") }
    var loading by remember { mutableStateOf(false) }
    var showAllTracks by remember { mutableStateOf(false) }
    var openArtist by remember { mutableStateOf<OnlineArtist?>(null) }
    var openAlbum by remember { mutableStateOf<OnlineAlbum?>(null) }
    var detail by remember { mutableStateOf<List<SimilarTrack>?>(null) }
    // Seconds before the search may ask iTunes again (0 = free); the screen says so instead of "no result".
    var limitedSeconds by remember { mutableStateOf(0L) }
    val keyboard = LocalSoftwareKeyboardController.current
    // A song was chosen and plays: back to an empty search, as in any search bar (the artist/album page closes too).
    val resetSearch: () -> Unit = { query = ""; openArtist = null; openAlbum = null; keyboard?.hide() }
    val actions = rememberRemoteActions(db, player)
    val libraryArtists = remember(library) { library.mapTo(HashSet()) { SearchRanking.norm(it.Artist) } }

    // Search as you type. Each keystroke restarts this effect, which cancels the pending search: songs come
    // 700 ms after the last key (1 request), artists + albums once the typing has paused ~1.7 s (2 requests) —
    // iTunes allows ~20 requests a minute. The previous results stay on screen until the new ones arrive.
    LaunchedEffect(query) {
        val q = query.trim()
        showAllTracks = false
        limitedSeconds = 0
        if (q.length < 2) { tracks = null; extras = null; loading = false; return@LaunchedEffect }
        delay(700)
        openArtist = null; openAlbum = null
        loading = true
        try {
            tracks = retryWhenLimited({ limitedSeconds = it }) { OnlineSearch.tracks(q, libraryArtists) }
        } finally {
            loading = false
        }
        delay(1_000)
        extras = retryWhenLimited({ limitedSeconds = it }, need = 2) { OnlineSearch.extras(q) }
        extrasFor = q
    }
    LaunchedEffect(openArtist, openAlbum) {
        detail = null
        detail = retryWhenLimited({ limitedSeconds = it }) {
            openArtist?.let { OnlineSearch.artistTracks(it) } ?: openAlbum?.let { OnlineSearch.albumTracks(it) }
        }
    }

    Column(Modifier.fillMaxSize()) {
        MusicSearchBox(query, { query = it }, "Titre, artiste, album", Modifier.fillMaxWidth().padding(horizontal = musicSide), onDone = { keyboard?.hide() })
        // Thin bar while a search is on its way (the old results stay visible meanwhile).
        if (limitedSeconds > 0) {
            Text(
                "Trop de recherches d'affilée pour iTunes : reprise automatique dans $limitedSeconds s. Les suggestions restent prioritaires.",
                fontSize = 12.sp, color = MusicInk.textMuted, modifier = Modifier.padding(horizontal = 12.dp, vertical = 4.dp),
            )
        }
        Box(Modifier.fillMaxWidth().height(2.dp).padding(horizontal = 12.dp)) {
            if (loading) LinearProgressIndicator(Modifier.fillMaxSize(), color = MusicInk.accent)
        }

        // --- Artist / album page ---
        val artist = openArtist
        val album = openAlbum
        if (artist != null || album != null) {
            BackHandler { openArtist = null; openAlbum = null }
            Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                MusicTextAction("← Résultats", { openArtist = null; openAlbum = null })
            }
            Row(Modifier.padding(horizontal = 12.dp, vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                if (album != null) RemoteImage(album.artwork, Modifier.size(64.dp).clip(RoundedCornerShape(6.dp)))
                else ArtistBadge(artist!!.name, 64.dp)
                Spacer(Modifier.width(12.dp))
                Column {
                    Text(album?.title ?: artist!!.name, fontWeight = FontWeight.Bold, fontSize = 17.sp, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    Text(
                        if (album != null) listOfNotNull(album.artist, album.year).joinToString(" · ")
                        else listOfNotNull("Artiste", artist!!.genre).joinToString(" · "),
                        fontSize = 12.sp, color = MusicInk.textMuted,
                    )
                }
            }
            val tracks = detail
            if (tracks == null) Text("Chargement…", color = MusicInk.textMuted, modifier = Modifier.padding(12.dp))
            else if (tracks.isEmpty()) Text("Aucun titre trouvé.", color = MusicInk.textMuted, modifier = Modifier.padding(12.dp))
            LazyColumn(Modifier.fillMaxWidth().weight(1f)) {
                items(tracks.orEmpty(), key = { it.title + "|" + it.artist + "|" + it.album }) { t ->
                    // An album's songs go to that album's folder; an artist's to each song's own album.
                    RemoteTrackRow(t, actions, library, album?.title ?: t.album.orEmpty(), showAlbum = album == null, onPlayLocal = onPlayLocal, onPicked = resetSearch)
                }
            }
            return@Column
        }

        // --- Results ---
        val found = tracks
        // Artists/albums may still be those of a few letters ago while the typing goes on; the artist only takes
        // the best-match slot once they belong to the current query.
        val artists = extras?.artists.orEmpty()
        val albums = extras?.albums.orEmpty()
        val topArtist = extras?.topArtist?.takeIf { extrasFor == query.trim() }
        when {
            found == null -> Text(
                "Tape un titre, un artiste ou un album : les résultats arrivent pendant que tu écris. Touche un titre pour l'écouter en entier, ⤓ pour le télécharger dans la bibliothèque.",
                color = MusicInk.textMuted, fontSize = 13.sp, modifier = Modifier.padding(12.dp),
            )
            !loading && found.isEmpty() && artists.isEmpty() && albums.isEmpty() ->
                Text("Aucun résultat (ou pas de réseau).", color = MusicInk.textMuted, modifier = Modifier.padding(12.dp))
        }
        if (found == null) return@Column

        // Best match: the artist when the query is exactly their name, else the best-ranked song.
        val topTrack = if (topArtist == null) found.firstOrNull() else null
        val others = if (topTrack != null) found.drop(1) else found
        val shown = if (showAllTracks) others else others.take(6)

        LazyColumn(Modifier.fillMaxWidth().weight(1f)) {
            if (topArtist != null || topTrack != null) {
                item { SectionTitle("MEILLEUR RÉSULTAT") }
                item {
                    if (topArtist != null && musicNewLook) {
                        // The mockup's card: the badge, the name large, « Artiste · toucher pour ses titres ».
                        val st = com.akashicrecords.style.LocalSectionStyle.current
                        Row(
                            Modifier.fillMaxWidth().padding(horizontal = musicSide).clip(st.cardShape).background(st.card)
                                .clickable { openArtist = topArtist }.padding(horizontal = st.base.grid * 1.5f, vertical = st.base.grid * 1.5f),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            ArtistBadge(topArtist.name, 56.dp)
                            Spacer(Modifier.width(st.base.grid * 1.75f))
                            Column(Modifier.weight(1f)) {
                                Text(topArtist.name, style = androidx.compose.ui.text.TextStyle(fontFamily = st.base.body, fontSize = st.base.headingSize, fontWeight = FontWeight.Bold, color = st.ink), maxLines = 1, overflow = TextOverflow.Ellipsis)
                                Text(
                                    listOfNotNull("Artiste", topArtist.genre).joinToString(" · ") + " · toucher pour ses titres",
                                    style = androidx.compose.ui.text.TextStyle(fontFamily = st.base.body, fontSize = st.base.smallSize, color = st.inkMuted),
                                    maxLines = 1, overflow = TextOverflow.Ellipsis,
                                )
                            }
                        }
                    } else if (topArtist != null) {
                        Row(
                            Modifier.fillMaxWidth().clickable { openArtist = topArtist }.padding(horizontal = 12.dp, vertical = 6.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            ArtistBadge(topArtist.name, 72.dp)
                            Spacer(Modifier.width(12.dp))
                            Column {
                                Text(topArtist.name, fontWeight = FontWeight.Bold, fontSize = 18.sp)
                                Text(listOfNotNull("Artiste", topArtist.genre).joinToString(" · "), fontSize = 12.sp, color = MusicInk.textMuted)
                            }
                        }
                    } else if (topTrack != null) {
                        RemoteTrackRow(topTrack, actions, library, topTrack.album.orEmpty(), showAlbum = true, onPlayLocal = onPlayLocal, coverSize = 72.dp, onPicked = resetSearch)
                    }
                }
            }
            if (shown.isNotEmpty()) {
                item { SectionTitle("TITRES") }
                items(shown, key = { "t|" + it.title + "|" + it.artist + "|" + it.album }) { t ->
                    RemoteTrackRow(t, actions, library, t.album.orEmpty(), showAlbum = true, onPlayLocal = onPlayLocal, onPicked = resetSearch)
                }
                if (others.size > shown.size || showAllTracks) item {
                    MusicTextAction(
                        if (showAllTracks) "Moins de titres" else "Tous les titres (${others.size})",
                        { showAllTracks = !showAllTracks }, Modifier.padding(horizontal = musicSide - 8.dp),
                    )
                }
            }
            if (artists.isNotEmpty()) {
                item { SectionTitle("ARTISTES") }
                item {
                    LazyRow(contentPadding = PaddingValues(horizontal = 12.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        items(artists, key = { it.id }) { a ->
                            Column(Modifier.width(84.dp).clickable { openArtist = a }, horizontalAlignment = Alignment.CenterHorizontally) {
                                ArtistBadge(a.name, 72.dp)
                                Text(a.name, fontSize = 12.sp, maxLines = 2, overflow = TextOverflow.Ellipsis, textAlign = TextAlign.Center)
                                // Homonyms are common in iTunes (several "Angèle"): the genre tells them apart.
                                a.genre?.let { Text(it, fontSize = 10.sp, color = MusicInk.textMuted, maxLines = 1, overflow = TextOverflow.Ellipsis, textAlign = TextAlign.Center) }
                            }
                        }
                    }
                }
            }
            if (albums.isNotEmpty()) {
                item { SectionTitle("ALBUMS") }
                item {
                    LazyRow(contentPadding = PaddingValues(horizontal = 12.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        items(albums, key = { it.id }) { al ->
                            Column(Modifier.width(112.dp).clickable { openAlbum = al }) {
                                RemoteImage(al.artwork, Modifier.size(112.dp).clip(RoundedCornerShape(6.dp)))
                                Text(al.title, fontSize = 12.sp, maxLines = 2, overflow = TextOverflow.Ellipsis)
                                Text(listOfNotNull(al.artist, al.year).joinToString(" · "), fontSize = 10.sp, color = MusicInk.textMuted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            }
                        }
                    }
                }
                item { Spacer(Modifier.height(16.dp)) }
            }
        }
    }
}

// Runs a search step; when the iTunes limit holds it back, reports the wait (in seconds, counting down), sleeps it
// and tries again — the screen keeps its previous results meanwhile. Cancelled with the calling effect (new keystroke).
// `need` = the step's iTunes requests: it starts only once they all fit, so the countdown runs once, down to 0,
// instead of restarting at a new value after each single request.
private suspend fun <T> retryWhenLimited(onWait: (Long) -> Unit, need: Int = 1, block: suspend () -> T): T {
    while (true) {
        val deadline = System.currentTimeMillis() + ItunesGate.searchWaitMs(need)
        countdownTo(deadline, onWait)
        try {
            return block().also { onWait(0) }
        } catch (e: ItunesRateLimited) {
            countdownTo(System.currentTimeMillis() + maxOf(e.waitMs, ItunesGate.searchWaitMs(need), 1_000), onWait)
        }
    }
}

// Shows the whole seconds left until `deadline`, ticking on the clock (no drift), then returns.
private suspend fun countdownTo(deadline: Long, onWait: (Long) -> Unit) {
    while (true) {
        val left = deadline - System.currentTimeMillis()
        if (left <= 0) return
        onWait((left + 999) / 1_000)
        delay(left % 1_000 + if (left % 1_000 == 0L) 1_000 else 0)
    }
}

@Composable
private fun SectionTitle(text: String) = MusicKicker(text)

// iTunes has no artist pictures: a round badge with the initial stands in.
@Composable
private fun ArtistBadge(name: String, size: Dp) = MusicArtistBadge(name, size)

// What the rows do, shared by every row of a list: ▶ fetches the full track through yt-dlp (desktop "Écouter le
// titre entier"), the 30 s clip if that fails; ⤓ queues it in Téléchargements. One fetch at a time.
internal class RemoteActions(
    private val db: AkashicDatabase,
    private val player: PlayerConnection,
    private val context: android.content.Context,
) {
    var queued by mutableStateOf<Set<String>>(emptySet())

    // The song being looked up, shared by every list (Rechercher, Similaires) and kept when the music section closes:
    // the lookup runs on the app's scope, so the song still plays if the user leaves before the sound starts.
    fun isFetching(t: SimilarTrack) = Fetch.track?.let { it.title == t.title && it.artist == t.artist } == true

    private object Fetch {
        var track by mutableStateOf<SimilarTrack?>(null)
        var job: kotlinx.coroutines.Job? = null
    }

    suspend fun refreshQueued() {
        queued = withContext(Dispatchers.IO) { db.downloadItemDao().getAll().filter { it.Status == Downloader.QUEUED }.map { it.Url }.toSet() }
    }

    // The full track from its beginning, as soon as possible: played while it streams (only yt-dlp's YouTube search
    // stands before the sound), else downloaded first, else — nothing found — a short message (no 30 s clip any more:
    // a cut-off song was more frustrating than nothing).
    // A new tap drops the lookup still running for the previous song (a second tap on the same song, title and
    // artist, is ignored). [onStarted] runs once something plays.
    fun listen(t: SimilarTrack, album: String, onStarted: () -> Unit = {}) {
        if (isFetching(t)) return
        Fetch.track?.let { previous -> Downloader.cancelStream(previous.title) }
        Fetch.job?.cancel()
        Fetch.track = t
        val app = context.applicationContext
        Fetch.job = com.akashicrecords.journaux.AppScope.launch(Dispatchers.Main) {
            val uri = Downloader.streamUrl(app, t.title, t.artist)?.let { android.net.Uri.parse(it) }
                ?: if (isActive) Downloader.fetchStream(app, t.title, t.artist)?.let { android.net.Uri.fromFile(it) } else null
            if (isActive) {
                when {
                    uri != null -> { player.playSuggestion(t, uri, album, full = true); onStarted() }
                    // No 30 s clip any more (too frustrating): said plainly instead.
                    else -> android.widget.Toast.makeText(app, "« ${t.title} » introuvable en entier.", android.widget.Toast.LENGTH_SHORT).show()
                }
            }
            if (Fetch.track === t) Fetch.track = null
        }
    }

    fun download(t: SimilarTrack, album: String) {
        val url = Downloader.searchQuery(t.title, t.artist)
        com.akashicrecords.journaux.AppScope.launch(Dispatchers.Main) {
            withContext(Dispatchers.IO) { Downloader.enqueue(db, url, "${t.title} — ${t.artist}", album) }
            queued = queued + url
        }
    }
}

@Composable
internal fun rememberRemoteActions(db: AkashicDatabase, player: PlayerConnection): RemoteActions {
    val context = LocalContext.current
    val actions = remember { RemoteActions(db, player, context) }
    LaunchedEffect(Unit) { actions.refreshQueued() }
    return actions
}

// One online song. Tap: the local copy if the title is already in the library, else listen. ⤓ downloads into the
// album folder [album]. With [coverSize], the iTunes cover is shown on the left.
@Composable
internal fun RemoteTrackRow(
    t: SimilarTrack,
    actions: RemoteActions,
    library: List<MusicTrack>,
    album: String,
    onPlayLocal: (MusicTrack) -> Unit,
    showAlbum: Boolean = false,
    coverSize: Dp? = 44.dp,
    // Called once the chosen song plays (the search uses it to reset itself). ⤓ never calls it.
    onPicked: () -> Unit = {},
    // Similaires only: a long press offers « Ne plus proposer cet artiste ».
    onBlockArtist: ((String) -> Unit)? = null,
) {
    var blockMenu by remember { mutableStateOf(false) }
    val local = remember(t, library) { library.firstOrNull { Recommendations.matches(it.Title, it.Artist, t.title, t.artist) } }
    val url = Downloader.searchQuery(t.title, t.artist)
    // The song tapped is being looked up (yt-dlp, several seconds): the row says so plainly until the sound starts.
    val loading = actions.isFetching(t)
    Row(
        Modifier.fillMaxWidth().padding(horizontal = 6.dp, vertical = 2.dp).clip(RoundedCornerShape(8.dp))
            .background(if (loading) MusicInk.accent.copy(alpha = 0.12f) else Color.Transparent)
            .padding(horizontal = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (coverSize != null && t.artwork != null) {
            Box(contentAlignment = Alignment.Center) {
                RemoteImage(t.artwork, Modifier.size(coverSize).clip(RoundedCornerShape(4.dp)))
                if (loading) {
                    Box(Modifier.size(coverSize).clip(RoundedCornerShape(4.dp)).background(Color.Black.copy(alpha = 0.45f)))
                    CircularProgressIndicator(Modifier.size(coverSize * 0.5f), color = Color.White, strokeWidth = 2.5.dp)
                }
            }
            Spacer(Modifier.width(10.dp))
        }
        val where = listOfNotNull(t.artist, t.album?.takeIf { showAlbum && it.isNotBlank() }).joinToString(" · ")
        val play = { if (local != null) { onPlayLocal(local); onPicked() } else actions.listen(t, album, onPicked) }
        Column(Modifier.weight(1f).then(
            if (onBlockArtist != null && t.artist.isNotBlank()) Modifier.combinedClickable(onClick = play, onLongClick = { blockMenu = true })
            else Modifier.clickable(onClick = play),
        ).padding(vertical = 6.dp)) {
            if (onBlockArtist != null) DropdownMenu(expanded = blockMenu, onDismissRequest = { blockMenu = false }) {
                DropdownMenuItem(text = { Text("Ne plus proposer « ${t.artist} »") }, onClick = { blockMenu = false; onBlockArtist(t.artist) })
            }
            MusicTwoLines(
                t.title,
                if (loading) "Chargement du titre…" else where + if (local != null) " · dans la bibliothèque" else "",
                bold = coverSize != null && coverSize > 60.dp, subAccent = loading,
            )
            if (loading) LinearProgressIndicator(Modifier.fillMaxWidth().padding(top = 4.dp).height(2.dp), color = MusicInk.accent)
        }
        when {
            // No cover to put it on (Similaires list): the spinner takes the ⤓ slot.
            loading && (coverSize == null || t.artwork == null) ->
                CircularProgressIndicator(Modifier.padding(12.dp).size(20.dp), color = MusicInk.accent, strokeWidth = 2.dp)
            local != null -> Text("✓", color = MusicInk.textFaint, modifier = Modifier.padding(12.dp))
            url in actions.queued -> Text("En file", fontSize = 11.sp, color = MusicInk.textFaint, modifier = Modifier.padding(12.dp))
            else -> TextButton(onClick = { actions.download(t, album) }) { Text("⤓", fontSize = 18.sp, color = if (musicNewLook) MusicInk.textMuted else androidx.compose.ui.graphics.Color.Unspecified) }
        }
    }
}

// Plain list of online songs (Similaires).
@Composable
internal fun RemoteTrackList(
    db: AkashicDatabase,
    player: PlayerConnection,
    library: List<MusicTrack>,
    tracks: List<SimilarTrack>,
    albumFor: (SimilarTrack) -> String,
    onPlayLocal: (MusicTrack) -> Unit,
    modifier: Modifier = Modifier,
) {
    val actions = rememberRemoteActions(db, player)
    LaunchedEffect(tracks) { actions.refreshQueued() }
    val blockScope = rememberCoroutineScope()
    // Blocked artists left out (ArtistBlocks.version changes with them, so the list redraws at once).
    val blocksVersion = ArtistBlocks.version
    val shown = remember(tracks, blocksVersion) { tracks.filter { !ArtistBlocks.isBlocked(it.artist) } }
    LazyColumn(modifier.fillMaxWidth()) {
        items(shown, key = { it.title + "|" + it.artist + "|" + it.album }) { t ->
            RemoteTrackRow(t, actions, library, albumFor(t), onPlayLocal, coverSize = null, onBlockArtist = { artist ->
                blockScope.launch {
                    withContext(Dispatchers.IO) { ArtistBlocks.block(db, artist) }
                    player.dropBlockedSuggestions()
                }
            })
        }
    }
}

// Online cover (iTunes artworkUrl100), downloaded once and kept in a small memory cache.
@Composable
internal fun RemoteImage(url: String?, modifier: Modifier) {
    val bitmap by produceState(RemoteImages.cached(url), url) {
        if (value == null && url != null) value = RemoteImages.load(url)
    }
    val b = bitmap
    if (b != null) Image(b.asImageBitmap(), contentDescription = null, contentScale = ContentScale.Crop, modifier = modifier)
    else Box(modifier.background(MusicInk.surface3))
}

internal object RemoteImages {
    private val cache = android.util.LruCache<String, android.graphics.Bitmap>(120)
    fun cached(url: String?): android.graphics.Bitmap? = url?.let { cache.get(it) }
    suspend fun load(url: String): android.graphics.Bitmap? = withContext(Dispatchers.IO) {
        try {
            val c = java.net.URL(url).openConnection() as java.net.HttpURLConnection
            c.connectTimeout = 8_000
            c.readTimeout = 10_000
            try {
                c.inputStream.use { android.graphics.BitmapFactory.decodeStream(it) }?.also { cache.put(url, it) }
            } finally {
                c.disconnect()
            }
        } catch (_: Exception) {
            null
        }
    }
}

// Desktop Téléchargements board, in list form: zones (album folders), queued / done / failed items,
// manual add (link or "title artist"), run, yt-dlp update.
@Composable
internal fun DownloadsPanel(db: AkashicDatabase, musicFolder: String, onLibraryChanged: () -> Unit) {
    // Paired: the board the hub keeps for every device (the hub downloads). Otherwise this phone downloads itself.
    val sync by com.akashicrecords.sync.SyncService.state.collectAsState()
    if (sync.paired) {
        HubDownloadsPanel(onLibraryChanged)
        return
    }
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val state by Downloader.state.collectAsState()
    var items by remember { mutableStateOf<List<DownloadItem>>(emptyList()) }
    var zones by remember { mutableStateOf<List<DownloadFolder>>(emptyList()) }
    var input by remember { mutableStateOf("") }
    var zoneForNew by remember { mutableStateOf<String?>(null) }
    var zoneMenu by remember { mutableStateOf(false) }

    suspend fun reload() = withContext(Dispatchers.IO) {
        items = db.downloadItemDao().getAll()
        zones = db.downloadFolderDao().getAll()
    }
    LaunchedEffect(Unit) { reload() }
    // Refresh the list after each item and at the end of a run.
    LaunchedEffect(state.current, state.running) { reload() }

    val zoneName = zones.associate { it.Id to (it.Name.ifBlank { it.Subfolder ?: "" }) }
    val queued = items.count { it.Status == Downloader.QUEUED }

    val add: () -> Unit = add@{
        // Several links pasted at once: one track each.
        val requests = DownloadInput.requests(input)
        if (requests.isEmpty()) return@add
        scope.launch {
            withContext(Dispatchers.IO) {
                for (r in requests) Downloader.enqueue(db, r.query, r.label, zoneForNew)
            }
            input = ""
            reload()
        }
    }
    Column(Modifier.fillMaxSize().padding(horizontal = musicSide)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            MusicSearchBox(input, { input = it }, "Lien, ou « titre artiste »", Modifier.weight(1f), search = false, onDone = add)
            Spacer(Modifier.width(6.dp))
            MusicAction(if (musicNewLook) "Ajouter" else "+", add, primary = true, classicFilled = true)
        }
        Box {
            TextButton(onClick = { zoneMenu = true }) {
                Text("Dossier : " + (zoneForNew?.let { "$musicFolder/$it" } ?: "$musicFolder (racine)") + " ▾", fontSize = 12.sp)
            }
            DropdownMenu(expanded = zoneMenu, onDismissRequest = { zoneMenu = false }) {
                DropdownMenuItem(text = { Text("Racine (sans album)") }, onClick = { zoneForNew = null; zoneMenu = false })
                zones.mapNotNull { it.Subfolder?.takeIf { s -> s.isNotBlank() } }.distinct().forEach { z ->
                    DropdownMenuItem(text = { Text(z) }, onClick = { zoneForNew = z; zoneMenu = false })
                }
            }
        }

        Row(verticalAlignment = Alignment.CenterVertically) {
            MusicAction("Télécharger ($queued)", { Downloader.runQueue(context, db, musicFolder, onLibraryChanged) }, primary = true, enabled = !state.running && queued > 0, classicFilled = true)
            Spacer(Modifier.width(8.dp))
            MusicTextAction("Mettre à jour yt-dlp", { Downloader.updateTool(context) }, enabled = !state.running)
        }
        if (state.running) {
            Text(state.current?.let { "En cours : $it" } ?: (state.message ?: "…"), fontSize = 12.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
            LinearProgressIndicator(progress = { state.progress }, modifier = Modifier.fillMaxWidth().padding(vertical = 4.dp))
        } else {
            state.message?.let { Text(it, fontSize = 12.sp, color = MusicInk.textMuted) }
        }
        state.toolVersion?.let { Text("yt-dlp $it", fontSize = 10.sp, color = MusicInk.textFaint) }

        if (items.isEmpty()) {
            Text(
                "File vide. Ajoute un titre ici, ou depuis l'onglet Similaires (⤓).",
                color = MusicInk.textMuted,
                modifier = Modifier.padding(vertical = 12.dp),
            )
        }
        LazyColumn(Modifier.fillMaxWidth().weight(1f)) {
            val order = listOf(Downloader.QUEUED, Downloader.FAILED, Downloader.DONE)
            order.forEach { status ->
                val group = items.filter { it.Status == status }
                if (group.isEmpty()) return@forEach
                item(key = "h$status") {
                    Text(
                        when (status) { Downloader.QUEUED -> "EN FILE"; Downloader.FAILED -> "ÉCHECS"; else -> "TERMINÉS" },
                        fontSize = 10.sp, fontWeight = FontWeight.Bold, color = MusicInk.textFaint,
                        modifier = Modifier.padding(top = 10.dp, bottom = 2.dp),
                    )
                }
                items(group, key = { it.Id }) { d ->
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f).padding(vertical = 4.dp)) {
                            Text(d.Title.ifBlank { d.Url }, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Text(
                                "→ " + (d.FolderId?.let { zoneName[it] }?.takeIf { it.isNotBlank() } ?: "racine"),
                                fontSize = 11.sp, color = MusicInk.textFaint,
                            )
                        }
                        if (d.Status == Downloader.FAILED) {
                            TextButton(onClick = {
                                scope.launch { withContext(Dispatchers.IO) { db.downloadItemDao().update(d.copy(Status = Downloader.QUEUED)) }; reload() }
                            }, enabled = !state.running) { Text("↻") }
                        }
                        // Removes the queue row only; a downloaded file stays in the music folder.
                        TextButton(onClick = {
                            scope.launch { withContext(Dispatchers.IO) { db.downloadItemDao().deleteById(d.Id) }; reload() }
                        }, enabled = !state.running || d.Status != Downloader.QUEUED) { Text("✕") }
                    }
                }
            }
        }
    }
}

// « Fidélité à l'artiste » in the « Enchaîner » dialog of both looks: how often the run's starting artist comes back
// (0 = never, 10 = every other song). Saved when the thumb is let go; the chain reads it at each pick.
@Composable
internal fun ArtistFidelitySlider(config: com.akashicrecords.data.ConfigStore, labelStyle: androidx.compose.ui.text.TextStyle, muted: Color) {
    var value by remember { mutableStateOf(config.artistFidelity().toFloat()) }
    Column(Modifier.fillMaxWidth().padding(top = 12.dp)) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text("Fidélité à l'artiste", style = labelStyle, modifier = Modifier.weight(1f))
            Text(MusicPicker.fidelityLabel(value.toInt()), style = labelStyle.copy(color = muted))
        }
        Slider(
            value = value,
            onValueChange = { value = Math.round(it).toFloat() },
            onValueChangeFinished = { config.saveArtistFidelity(value.toInt()) },
            valueRange = 0f..10f,
            steps = 9,
        )
        Text("À gauche, l'artiste de départ ne revient plus ; à droite, un titre sur deux est de lui.", fontSize = 12.sp, color = muted)
    }
}

// « Artistes bloqués » in the « Enchaîner » dialog of both looks: the artists never suggested (ArtistBlocks, synced
// with the PC), each with « Débloquer ».
@Composable
internal fun BlockedArtistsList(db: AkashicDatabase, labelStyle: androidx.compose.ui.text.TextStyle, muted: Color) {
    val scope = rememberCoroutineScope()
    LaunchedEffect(Unit) { withContext(Dispatchers.IO) { ArtistBlocks.load(db) } }
    @Suppress("UNUSED_VARIABLE") val v = ArtistBlocks.version // redrawn when the list changes
    val names = ArtistBlocks.names
    Column(Modifier.fillMaxWidth().padding(top = 12.dp)) {
        Text("Artistes bloqués", style = labelStyle)
        if (names.isEmpty()) Text("Aucun. Appui long sur une suggestion : « Ne plus proposer… ».", fontSize = 12.sp, color = muted)
        names.forEach { artist ->
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text(artist, style = labelStyle, modifier = Modifier.weight(1f), maxLines = 1, overflow = TextOverflow.Ellipsis)
                TextButton(onClick = { scope.launch { withContext(Dispatchers.IO) { ArtistBlocks.unblock(db, artist) } } }) { Text("Débloquer") }
            }
        }
    }
}

// Long press on an « À suivre » line that came from the suggestions (both looks): « Ne plus proposer « artiste » ».
// Shown inside the row (the menu opens there); [onClose] when chosen or dismissed.
@Composable
internal fun QueueBlockMenu(player: PlayerConnection, index: Int, open: Boolean, onClose: () -> Unit) {
    val artist = remember(open, index) { if (open) player.suggestionArtistAt(index) else null } ?: return
    val ctx = androidx.compose.ui.platform.LocalContext.current
    val db = remember { AkashicDatabase.get(ctx.applicationContext) }
    val scope = rememberCoroutineScope()
    DropdownMenu(expanded = open, onDismissRequest = onClose) {
        DropdownMenuItem(text = { Text("Ne plus proposer « $artist »") }, onClick = {
            onClose()
            scope.launch {
                withContext(Dispatchers.IO) { ArtistBlocks.block(db, artist) }
                player.dropBlockedSuggestions()
            }
        })
    }
}
