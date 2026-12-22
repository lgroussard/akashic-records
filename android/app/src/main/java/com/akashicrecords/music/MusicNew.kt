package com.akashicrecords.music

import com.akashicrecords.style.chipRowScroll
import com.akashicrecords.style.keepInView
import com.akashicrecords.style.rememberChipRowState
import com.akashicrecords.sortedByFrench
import android.content.pm.PackageManager
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import com.akashicrecords.Palette
import com.akashicrecords.SwipePages
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.ConfigStore
import com.akashicrecords.data.Mood
import com.akashicrecords.data.MusicTrack
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// The music section in the new look (« Style de l'app » = Nouveau; Classique = MusicScreen.kt), in the personality
// of the full player (MusicStyles: a plum night, Inter bold, a white play button; designed dark, the same in both
// modes; Musique-Bibliotheque.dc.html). « Musique » and « ⤓ Téléchargements » on top, the tabs as pills
// (Bibliothèque / Rechercher / Hors ligne, still swipeable), then in the library: the search field, « Sur ce
// téléphone », the ambiances and « + Ambiance » / « 🗑 Supprimer « … » », a quiet line for the folder, « Rescanner »
// and « Enchaîner les suggestions », and the albums (▶ plays the album, the row opens it) or, filtered, a flat
// list. A track: tap plays it from there, ⇥ plays it next, ✎ opens its title / artist / ambiances. Rechercher, Hors
// ligne and the downloads sheet are the same panels as the classic screen, drawn with these tokens (MusicInk and a
// Material scheme built from them). Same actions as the classic screen.

// ---- The panels shared with the classic screen read their colours through MusicInk: Palette in Classique, the
// Musique tokens here. ----

@Immutable
internal data class MusicInkSet(
    val textMuted: Color,
    val textFaint: Color,
    val accent: Color,
    val surface2: Color,
    val surface3: Color,
    val border: Color,
)

internal val LocalMusicInk = staticCompositionLocalOf {
    MusicInkSet(Palette.TextMuted, Palette.TextFaint, Palette.Accent, Palette.Surface2, Palette.Surface3, Palette.BorderStrong)
}

/** True inside the Nouveau music screens: the panels shared with Classique (Rechercher, Hors ligne, Téléchargements)
 * then take the mockup's layout (MusicLookParts.kt); Classique keeps its own. */
internal val LocalMusicNewLook = staticCompositionLocalOf { false }

internal object MusicInk {
    val textMuted: Color @Composable @ReadOnlyComposable get() = LocalMusicInk.current.textMuted
    val textFaint: Color @Composable @ReadOnlyComposable get() = LocalMusicInk.current.textFaint
    val accent: Color @Composable @ReadOnlyComposable get() = LocalMusicInk.current.accent
    val surface2: Color @Composable @ReadOnlyComposable get() = LocalMusicInk.current.surface2
    val surface3: Color @Composable @ReadOnlyComposable get() = LocalMusicInk.current.surface3
    val border: Color @Composable @ReadOnlyComposable get() = LocalMusicInk.current.border
}

/**
 * The Musique tokens for [content]: the section style, MusicInk for the shared panels, and a Material scheme built
 * from the same tokens (chips, buttons, fields and progress bars of those panels turn plum and pink).
 */
@Composable
internal fun ProvideMusicLook(content: @Composable () -> Unit) = ProvideSectionStyle(MusicStyles) {
    val s = LocalSectionStyle.current
    val scheme = darkColorScheme(
        primary = s.accentInk,
        onPrimary = s.onAccent,
        secondary = s.accentInk,
        onSecondary = s.onAccent,
        secondaryContainer = s.accentInk,
        onSecondaryContainer = s.onAccent,
        background = s.page,
        onBackground = s.ink,
        surface = s.card,
        onSurface = s.ink,
        surfaceVariant = s.chip,
        onSurfaceVariant = s.inkMuted,
        surfaceContainer = s.card,
        surfaceContainerHigh = s.card,
        surfaceContainerLow = s.card,
        outline = s.outline,
        outlineVariant = s.divider,
    )
    MaterialTheme(colorScheme = scheme, typography = MaterialTheme.typography) {
        CompositionLocalProvider(
            LocalMusicInk provides MusicInkSet(s.inkMuted, s.inkFaint, s.accentInk, s.card, s.chip, s.divider),
            LocalMusicNewLook provides true,
            LocalContentColor provides s.ink,
            content = content,
        )
    }
}

// The « Enchaîner les suggestions » choices (ConfigStore.suggestionChain), in the order shown.
private val chainModesNew = listOf(
    ConfigStore.CHAIN_ALWAYS to "Toujours",
    ConfigStore.CHAIN_WIFI to "Wi-Fi",
    ConfigStore.CHAIN_NEVER to "Jamais",
)

private fun audioPermissionNew() =
    if (android.os.Build.VERSION.SDK_INT >= 33) android.Manifest.permission.READ_MEDIA_AUDIO else android.Manifest.permission.READ_EXTERNAL_STORAGE

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun MusicSectionNew(db: AkashicDatabase, config: ConfigStore, player: PlayerConnection, initialTab: String?, onOpenPlayer: (similar: Boolean) -> Unit) {
    val context = LocalContext.current
    val library = remember { MusicLibrary.get(context) }
    val scope = rememberCoroutineScope()

    var granted by remember {
        mutableStateOf(ContextCompat.checkSelfPermission(context, audioPermissionNew()) == PackageManager.PERMISSION_GRANTED)
    }
    val askPermission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted = it }

    var folder by remember { mutableStateOf(config.musicFolder()) }
    var tracks by remember { mutableStateOf(library.lastTracks) }
    var moods by remember { mutableStateOf<List<Mood>>(emptyList()) }
    var selectedMood by remember { mutableStateOf<Int?>(null) }
    var moodTrackIds by remember { mutableStateOf<Set<Int>>(emptySet()) }
    var search by remember { mutableStateOf("") }
    var scanning by remember { mutableStateOf(false) }
    // The old tabs arrive from links: Queue / Similar open the full player, Downloads its sheet.
    var tab by remember { mutableStateOf(if (initialTab == "Search") "Search" else "Library") }
    var showDownloads by remember { mutableStateOf(initialTab == "Downloads") }
    LaunchedEffect(initialTab) { if (initialTab == "Queue" || initialTab == "Similar") onOpenPlayer(initialTab == "Similar") }
    var editingFolder by remember { mutableStateOf(false) }
    var chainMode by remember { mutableStateOf(config.suggestionChain()) }
    var editingChain by remember { mutableStateOf(false) }
    var creatingMood by remember { mutableStateOf(false) }
    var confirmDeleteMood by remember { mutableStateOf<Mood?>(null) }

    suspend fun reloadMoods() {
        moods = withContext(Dispatchers.IO) { db.moodDao().getAll() }.sortedByFrench { it.Name }
        if (selectedMood != null && moods.none { it.Id == selectedMood }) selectedMood = null
    }

    fun rescan() = scope.launch {
        scanning = true
        // A scan that fails says why on screen instead of closing the app (the first skipped file too).
        try {
            tracks = withContext(Dispatchers.IO) { library.scanAndSync(folder) }
            reloadMoods()
        } catch (e: kotlinx.coroutines.CancellationException) {
            throw e
        } catch (e: Throwable) {
            android.util.Log.e("MusicScreen", "scan failed", e)
            android.widget.Toast.makeText(context, "Scan interrompu : ${e.javaClass.simpleName} ${e.message ?: ""}".take(300), android.widget.Toast.LENGTH_LONG).show()
        }
        library.lastFailure?.let { android.widget.Toast.makeText(context, "Fichier ignoré — $it", android.widget.Toast.LENGTH_LONG).show() }
        scanning = false
    }

    LaunchedEffect(granted, folder) { if (granted) rescan() }
    val libraryVersion by Downloader.libraryVersion.collectAsState()
    LaunchedEffect(libraryVersion) { if (granted && libraryVersion > 0) rescan() }
    val syncedVersion by com.akashicrecords.sync.SyncService.dataVersion.collectAsState()
    LaunchedEffect(syncedVersion) { if (granted && syncedVersion > 0) rescan() }
    var offlineOnly by remember { mutableStateOf(false) }
    // « Récents »: most recently added first, an album's tracks in arrival order (same key as the classic look).
    val sortPrefs = remember { context.getSharedPreferences("akashic_music", android.content.Context.MODE_PRIVATE) }
    var recentFirst by remember { mutableStateOf(sortPrefs.getBoolean("sort_recent", false)) }
    LaunchedEffect(selectedMood, tracks) {
        moodTrackIds = selectedMood?.let { id -> withContext(Dispatchers.IO) { db.trackMoodDao().trackIdsForMood(id).toSet() } } ?: emptySet()
    }

    val online = rememberOnline()
    val lists by produceState(library.lastLists ?: MusicLists.EMPTY, tracks, online, offlineOnly, selectedMood, moodTrackIds, search, recentFirst) {
        value = withContext(Dispatchers.Default) {
            MusicLists.of(library, tracks, online, offlineOnly, selectedMood, moodTrackIds, search, recentFirst)
        }.also { library.lastLists = it }
    }
    val playable = lists.playable
    val filtered = lists.filtered
    val albums = lists.albums

    fun play(list: List<MusicTrack>, index: Int) {
        player.playFrom(context, library, list, index)
    }

    ProvideMusicLook {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        val downloads by Downloader.state.collectAsState()
        Column(Modifier.fillMaxSize().background(Brush.verticalGradient(0f to s.pageAlt, 0.3f to s.page, 1f to s.page))) {
            // « Musique » and « ⤓ Téléchargements » (a pink dot while a run is going).
            Row(
                Modifier.fillMaxWidth().padding(start = s.base.gutter, end = g * 2, top = s.base.titleTop),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                SectionTitle("Musique", Modifier.weight(1f))
                Box {
                    Text(
                        "⤓ Téléchargements",
                        style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, fontWeight = FontWeight.Medium, color = s.chipInk),
                        modifier = Modifier.padding(top = g / 2, end = g / 2).clip(s.pillShape).background(s.chip)
                            .clickable { showDownloads = true }.padding(horizontal = g * 1.5f, vertical = g),
                    )
                    if (downloads.running) {
                        Box(Modifier.align(Alignment.TopEnd).size(g * 1.5f).clip(CircleShape).background(s.accentInk))
                    }
                }
            }
            if (!granted) {
                Column(Modifier.padding(horizontal = s.base.gutter, vertical = g * 2)) {
                    Text("L'accès aux fichiers audio est nécessaire pour lire le dossier « $folder ».", style = s.bodyText(s.inkMuted))
                    Spacer(Modifier.height(g * 2))
                    PillButton("Autoriser", { askPermission.launch(audioPermissionNew()) })
                }
                return@Column
            }

            val tabs = listOf("Bibliothèque" to "Library", "Rechercher" to "Search", "Hors ligne" to "Server")
            val chipRow = rememberChipRowState()
            Row(
                Modifier.fillMaxWidth().chipRowScroll(chipRow).padding(horizontal = g * 2, vertical = g * 1.5f),
                horizontalArrangement = Arrangement.spacedBy(g / 2),
            ) {
                tabs.forEach { (label, tag) -> TabPill(label, tag == tab, Modifier.keepInView(chipRow, tag == tab)) { tab = tag } }
            }

            SwipePages(
                count = tabs.size,
                page = tabs.indexOfFirst { it.second == tab }.coerceAtLeast(0),
                onPageChange = { tab = tabs[it].second },
                modifier = Modifier.fillMaxWidth().weight(1f),
            ) { page ->
                Column(Modifier.fillMaxSize()) {
                    when (tabs[page].second) {
                        "Search" -> {
                            SearchPanel(db, player, playable) { t -> player.playNow(context, library, t) }
                            return@Column
                        }
                        "Server" -> {
                            ServerCatalogPanel(db, folder)
                            return@Column
                        }
                    }
                    LibraryPage(
                        db = db, player = player, library = library, lists = lists, moods = moods, selectedMood = selectedMood,
                        onMood = { selectedMood = if (selectedMood == it) null else it },
                        search = search, onSearch = { search = it },
                        offlineOnly = offlineOnly, onOfflineOnly = { offlineOnly = !offlineOnly },
                        recentFirst = recentFirst, onRecentFirst = { recentFirst = !recentFirst; sortPrefs.edit().putBoolean("sort_recent", recentFirst).apply() },
                        folder = folder, scanning = scanning, chainMode = chainMode,
                        onEditFolder = { editingFolder = true }, onRescan = { rescan() }, onEditChain = { editingChain = true },
                        onCreateMood = { creatingMood = true },
                        onDeleteMood = { confirmDeleteMood = moods.firstOrNull { m -> m.Id == selectedMood } },
                        play = ::play, onSaved = { rescan() },
                    )
                }
            }
        }

        if (showDownloads) {
            ModalBottomSheet(
                onDismissRequest = { showDownloads = false },
                sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
                containerColor = s.page,
                contentColor = s.ink,
                dragHandle = { Box(Modifier.padding(vertical = g * 1.25f).size(width = g * 4, height = 4.dp).clip(s.pillShape).background(s.chip)) },
            ) {
                Text(
                    "Téléchargements",
                    style = s.displayText(22.sp),
                    modifier = Modifier.padding(start = g * 2, bottom = g),
                )
                Column(Modifier.fillMaxWidth().fillMaxHeight(0.85f)) { DownloadsPanel(db, folder) { rescan() } }
            }
        }

        if (editingFolder) {
            var value by remember { mutableStateOf(folder) }
            MusicDialog(
                title = "Dossier de musique",
                onDismiss = { editingFolder = false },
                confirm = "Enregistrer" to {
                    config.saveMusicFolder(value)
                    folder = config.musicFolder()
                    editingFolder = false
                },
            ) {
                Text("Chemin depuis la racine du stockage du téléphone.", style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted))
                Spacer(Modifier.height(g))
                MusicField(value, { value = it })
            }
        }

        if (editingChain) {
            MusicDialog(
                title = "Enchaîner les suggestions",
                onDismiss = { editingChain = false },
                confirm = null,
                dismissLabel = "Fermer",
            ) {
                Text(
                    "Quand la file se termine, des titres similaires sont téléchargés et joués à la suite.",
                    style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
                )
                Spacer(Modifier.height(g))
                listOf(
                    ConfigStore.CHAIN_ALWAYS to "Toujours",
                    ConfigStore.CHAIN_WIFI to "En Wi-Fi seulement",
                    ConfigStore.CHAIN_NEVER to "Jamais",
                ).forEach { (mode, label) ->
                    Row(
                        Modifier.fillMaxWidth().clip(s.cardShape).clickable {
                            config.saveSuggestionChain(mode)
                            chainMode = mode
                            editingChain = false
                        }.padding(vertical = g * 1.25f, horizontal = g / 2),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        val on = mode == chainMode
                        Box(
                            Modifier.size(g * 2.5f).clip(CircleShape)
                                .then(if (on) Modifier.background(s.accentInk) else Modifier.border(2.dp, s.inkFaint, CircleShape)),
                        )
                        Spacer(Modifier.width(g * 1.5f))
                        Text(label, style = s.bodyText())
                    }
                }
                // Last.fm (free key): the suggestions then come from what its listeners play together. Saved as typed.
                var lastFm by remember { mutableStateOf(config.lastFmKey()) }
                Spacer(Modifier.height(g))
                com.akashicrecords.style.TokenTextField(
                    lastFm, { lastFm = it; config.saveLastFmKey(it); Recommendations.lastFmKey = it.trim() },
                    label = "Clé Last.fm (facultatif)", placeholder = "Gratuite sur last.fm/api/account/create", singleLine = true,
                )
                Text(
                    "Sans clé : iTunes et MusicBrainz. La même clé que sur le PC.",
                    style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
                )
            }
        }

        if (creatingMood) {
            var name by remember { mutableStateOf("") }
            MusicDialog(
                title = "Nouvelle ambiance",
                onDismiss = { creatingMood = false },
                confirm = "Créer" to {
                    val n = name.trim()
                    creatingMood = false
                    if (n.isNotEmpty()) scope.launch {
                        withContext(Dispatchers.IO) { db.moodDao().add(Mood(Name = n)) }
                        reloadMoods()
                    }
                },
            ) { MusicField(name, { name = it }, placeholder = "Cuisine, Route, Calme…") }
        }

        confirmDeleteMood?.let { m ->
            MusicDialog(
                title = "Supprimer l'ambiance « ${m.Name} » ?",
                onDismiss = { confirmDeleteMood = null },
                confirm = "Supprimer" to {
                    confirmDeleteMood = null
                    scope.launch {
                        withContext(Dispatchers.IO) {
                            db.moodDao().deleteLinksForMood(m.Id)
                            db.moodDao().deleteById(m.Id)
                        }
                        reloadMoods()
                    }
                },
            ) {
                Text("Les pistes ne sont pas supprimées, seulement leur rattachement à cette ambiance.", style = s.bodyText(s.inkSoft))
            }
        }
    }
}

/** A tab as a pill: the open one white with plum ink. */
@Composable
private fun TabPill(label: String, on: Boolean, modifier: Modifier = Modifier, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Text(
        label,
        style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, fontWeight = FontWeight.SemiBold, color = if (on) s.onAccent else s.inkSoft),
        modifier = modifier.clip(s.pillShape).background(if (on) s.accent else Color.Transparent)
            .clickable(onClick = onClick).padding(horizontal = g * 1.5f, vertical = g),
    )
}

/** A chip of the library: filled pink when on, an outlined one for an action (« + Ambiance »). */
@Composable
internal fun MusicChip(label: String, on: Boolean = false, outlined: Boolean = false, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Text(
        label,
        style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, fontWeight = if (on) FontWeight.SemiBold else FontWeight.Normal, color = if (on) s.onAccent else s.chipInk),
        maxLines = 1,
        modifier = Modifier.clip(s.pillShape)
            .then(
                when {
                    on -> Modifier.background(s.accentInk)
                    outlined -> Modifier.border(s.base.outlineWidth, s.outline, s.pillShape)
                    else -> Modifier.background(s.chip)
                },
            )
            .clickable(onClick = onClick).padding(horizontal = g * 1.5f, vertical = g * 0.75f),
    )
}

/** The square standing in for an album's cover: a gradient picked by its name. */
@Composable
internal fun AlbumSquare(album: String, size: Dp, cover: String? = null) {
    val s = LocalSectionStyle.current
    val colors = MusicAlbumGradients[Math.floorMod(album.hashCode(), MusicAlbumGradients.size)]
    Box(Modifier.size(size).clip(RoundedCornerShape(s.base.photoRadius)).background(Brush.linearGradient(colors))) {
        // The album's cover when it has one (its tracks share it), cropped to the square over the gradient.
        // Only when the picture is on the phone: a missing one keeps the gradient, not an « image absente » tile.
        val context = androidx.compose.ui.platform.LocalContext.current
        val here = androidx.compose.runtime.remember(cover) { !cover.isNullOrBlank() && com.akashicrecords.media.MediaFiles.resolve(context, cover)?.let { com.akashicrecords.slot.DataFiles.exists(it) } == true }
        if (here) com.akashicrecords.media.LocalImage(cover, Modifier.fillMaxSize(), maxSide = 160)
    }
}

@Composable
private fun LibraryPage(
    db: AkashicDatabase,
    player: PlayerConnection,
    library: MusicLibrary,
    lists: MusicLists,
    moods: List<Mood>,
    selectedMood: Int?,
    onMood: (Int) -> Unit,
    search: String,
    onSearch: (String) -> Unit,
    offlineOnly: Boolean,
    onOfflineOnly: () -> Unit,
    recentFirst: Boolean,
    onRecentFirst: () -> Unit,
    folder: String,
    scanning: Boolean,
    chainMode: String,
    onEditFolder: () -> Unit,
    onRescan: () -> Unit,
    onEditChain: () -> Unit,
    onCreateMood: () -> Unit,
    onDeleteMood: () -> Unit,
    play: (List<MusicTrack>, Int) -> Unit,
    onSaved: () -> Unit,
) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val small = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkFaint)
    Column(Modifier.fillMaxSize()) {
        // Search field.
        SearchField(search, onSearch, "Rechercher titre, artiste, album", Modifier.padding(horizontal = g * 2))
        // « Sur ce téléphone », the ambiances.
        Row(
            Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(start = g * 2, end = g * 2, top = g * 1.25f),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(g * 0.75f),
        ) {
            MusicChip("Récents", on = recentFirst, onClick = onRecentFirst)
            if (lists.hasStreamed) MusicChip("📱 Sur ce téléphone", on = offlineOnly, onClick = onOfflineOnly)
            Text(
                "AMBIANCES",
                style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, fontWeight = FontWeight.Bold, letterSpacing = 0.12.em, color = s.inkFaint),
                modifier = Modifier.padding(horizontal = g / 2),
            )
            moods.forEach { m -> MusicChip(m.Name, on = m.Id == selectedMood) { onMood(m.Id) } }
        }
        Row(
            Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(start = g * 2, end = g * 2, top = g),
            horizontalArrangement = Arrangement.spacedBy(g * 0.75f),
        ) {
            MusicChip("+ Ambiance", outlined = true, onClick = onCreateMood)
            moods.firstOrNull { it.Id == selectedMood }?.let { m -> MusicChip("🗑 Supprimer « ${m.Name} »", outlined = true, onClick = onDeleteMood) }
        }
        // The quiet line: folder, rescan, suggestions.
        Row(
            Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(horizontal = g * 1.5f, vertical = g / 2),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(
                "📁 " + folder.substringAfterLast('/').ifBlank { folder },
                style = small,
                modifier = Modifier.heightIn(min = MIN_TOUCH).clip(s.pillShape).clickable(onClick = onEditFolder).wrapContentHeight().padding(horizontal = g / 2),
            )
            Text(
                if (scanning) "· Scan…" else "· ⟳ Rescanner",
                style = small.copy(color = if (scanning) s.inkFaint else s.accentInk),
                modifier = Modifier.heightIn(min = MIN_TOUCH).clip(s.pillShape).clickable(enabled = !scanning, onClick = onRescan).wrapContentHeight().padding(horizontal = g / 2),
            )
            Spacer(Modifier.width(g))
            Text(
                "Enchaîner les suggestions : " + (chainModesNew.firstOrNull { it.first == chainMode }?.second ?: "") + " ▾",
                style = small,
                modifier = Modifier.heightIn(min = MIN_TOUCH).clip(s.pillShape).clickable(onClick = onEditChain).wrapContentHeight().padding(horizontal = g / 2),
            )
        }

        if (lists.playable.isEmpty() && lists !== MusicLists.EMPTY) {
            Text(
                if (scanning) "Scan en cours…"
                else if (offlineOnly) "Aucun titre gardé sur ce téléphone. L'onglet « Hors ligne » sert à en garder."
                else "Aucune piste sur ce téléphone. Copie des fichiers audio dans « $folder » " +
                    "(un sous-dossier = un album, comme le dossier music/ du PC), puis « Rescanner ».",
                style = s.bodyText(s.inkMuted),
                modifier = Modifier.padding(horizontal = s.base.gutter, vertical = g * 2),
            )
            return@Column
        }

        val showAlbums = selectedMood == null && search.isBlank()
        var expandedAlbum by remember { mutableStateOf<String?>(null) }
        var openTrack by rememberSaveable { mutableStateOf<Int?>(null) }
        val ui = player.ui
        val trackRow: @Composable (MusicTrack, List<MusicTrack>, Int) -> Unit = { t, list, i ->
            TrackRowNew(
                db, t, moods, local = library.isLocal(t), playing = ui.currentIndex >= 0 && ui.title == t.Title && ui.artist == t.Artist,
                open = openTrack == t.Id,
                onToggleOpen = { openTrack = if (openTrack == t.Id) null else t.Id },
                onPlay = { play(list, i) },
                onPlayNext = { library.uriFor(t)?.let { player.playNext(t, it) } },
                onSaved = onSaved,
            )
        }

        LazyColumn(Modifier.fillMaxWidth().weight(1f), contentPadding = PaddingValues(top = g, bottom = g * 2)) {
            if (showAlbums) {
                lists.albums.forEach { (album, albumTracks) ->
                    val open = expandedAlbum == album
                    item(key = "album:$album") {
                        Row(
                            Modifier.fillMaxWidth().padding(horizontal = g * 1.5f, vertical = g / 2)
                                .clip(s.cardShape).background(if (open) s.card else Color.Transparent)
                                .clickable { expandedAlbum = if (open) null else album }
                                .padding(horizontal = g, vertical = g),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            AlbumSquare(album, g * 6, albumTracks.firstNotNullOfOrNull { it.CoverImagePath?.takeIf(String::isNotBlank) })
                            Spacer(Modifier.width(g * 1.5f))
                            Column(Modifier.weight(1f)) {
                                Text(
                                    album.ifEmpty { "Sans album" },
                                    style = TextStyle(fontFamily = s.base.body, fontSize = s.base.bodySize, fontWeight = FontWeight.SemiBold, color = s.ink),
                                    maxLines = 1, overflow = TextOverflow.Ellipsis,
                                )
                                Text(
                                    if (albumTracks.size == 1) "1 titre" else "${albumTracks.size} titres",
                                    style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
                                )
                            }
                            PlayCircle { play(albumTracks, 0) }
                            Text(
                                if (open) "▴" else "▾",
                                style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkFaint),
                                modifier = Modifier.padding(start = g * 1.5f, end = g / 2),
                            )
                        }
                    }
                    if (open) {
                        itemsIndexed(albumTracks, key = { _, t -> "t:${t.Id}" }) { i, t -> trackRow(t, albumTracks, i) }
                    }
                }
            } else {
                itemsIndexed(lists.filtered, key = { _, t -> "t:${t.Id}" }) { i, t -> trackRow(t, lists.filtered, i) }
                if (lists.filtered.isEmpty()) item {
                    Text("Aucun résultat.", style = s.bodyText(s.inkMuted), modifier = Modifier.padding(horizontal = s.base.gutter, vertical = g * 1.5f))
                }
            }
        }
    }
}

/** The white round ▶ (plum ink), as on the full player. */
@Composable
internal fun PlayCircle(size: Dp = 36.dp, label: String = "▶", onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    TapTarget(onClick, visual = Modifier.size(size).background(s.accent)) {
        Text(label, style = TextStyle(fontFamily = s.base.body, fontSize = (size.value * 0.36f).sp, fontWeight = FontWeight.Bold, color = s.onAccent))
    }
}

@Composable
internal fun SearchField(value: String, onValueChange: (String) -> Unit, placeholder: String, modifier: Modifier = Modifier) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    BasicTextField(
        value = value,
        onValueChange = onValueChange,
        singleLine = true,
        textStyle = s.bodyText(),
        cursorBrush = SolidColor(s.accentInk),
        modifier = modifier.fillMaxWidth(),
        decorationBox = { inner ->
            Row(
                Modifier.fillMaxWidth().height(s.base.buttonHeight).clip(s.pillShape).background(s.card).padding(horizontal = g * 2),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text("⌕", style = s.bodyText(s.inkFaint))
                Spacer(Modifier.width(g))
                Box(Modifier.weight(1f)) {
                    if (value.isEmpty()) Text(placeholder, style = s.bodyText(s.inkFaint), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    inner()
                }
                if (value.isNotEmpty()) {
                    TapTarget({ onValueChange("") }) { Text("✕", style = s.bodyText(s.inkFaint)) }
                }
            }
        },
    )
}

/** A text field on a dialog or the edit card: a rounded box on the page's night, small label above. */
@Composable
private fun MusicField(value: String, onValueChange: (String) -> Unit, modifier: Modifier = Modifier, label: String? = null, placeholder: String = "") {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    BasicTextField(
        value = value,
        onValueChange = onValueChange,
        singleLine = true,
        textStyle = s.bodyText(),
        cursorBrush = SolidColor(s.accentInk),
        keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences),
        modifier = modifier.fillMaxWidth(),
        decorationBox = { inner ->
            Column(
                Modifier.fillMaxWidth().clip(RoundedCornerShape(s.base.photoRadius)).background(s.page)
                    .padding(horizontal = g * 1.25f, vertical = g),
            ) {
                if (label != null) Text(label, style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, color = s.inkFaint))
                Box {
                    if (value.isEmpty() && placeholder.isNotEmpty()) Text(placeholder, style = s.bodyText(s.inkFaint), maxLines = 1)
                    inner()
                }
            }
        },
    )
}

/** A dialog in the Musique tokens: card colour, ink, pink actions. [confirm] null = only the dismiss action. */
@Composable
private fun MusicDialog(
    title: String,
    onDismiss: () -> Unit,
    confirm: Pair<String, () -> Unit>?,
    dismissLabel: String = "Annuler",
    content: @Composable ColumnScope.() -> Unit,
) {
    val s = LocalSectionStyle.current
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = s.card,
        titleContentColor = s.ink,
        textContentColor = s.inkSoft,
        title = { Text(title, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.headingSize, fontWeight = FontWeight.Bold, color = s.ink)) },
        text = { Column(content = content) },
        confirmButton = { confirm?.let { (label, action) -> TextAction(label, action) } },
        dismissButton = { TextAction(dismissLabel, onDismiss, color = s.inkMuted) },
    )
}

@Composable
private fun TrackRowNew(
    db: AkashicDatabase,
    track: MusicTrack,
    moods: List<Mood>,
    local: Boolean,
    playing: Boolean,
    open: Boolean,
    onToggleOpen: () -> Unit,
    onPlay: () -> Unit,
    onPlayNext: () -> Unit,
    onSaved: () -> Unit,
) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val scope = rememberCoroutineScope()
    Column(Modifier.fillMaxWidth().padding(start = g * 1.5f, end = g * 1.5f)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            // ♪ marks the track playing.
            Text(
                if (playing) "♪" else "",
                style = TextStyle(fontFamily = s.base.body, fontSize = s.base.bodySize, color = s.accentInk),
                modifier = Modifier.width(g * 3.5f).padding(start = g),
            )
            Column(Modifier.weight(1f).clickable(onClick = onPlay).padding(vertical = g * 0.75f)) {
                Text(
                    track.Title.ifBlank { "(sans titre)" },
                    style = TextStyle(fontFamily = s.base.body, fontSize = s.base.bodySize, fontWeight = if (playing) FontWeight.SemiBold else FontWeight.Normal, color = if (playing) s.accentInk else s.ink),
                    maxLines = 1, overflow = TextOverflow.Ellipsis,
                )
                // ☁ = not on this phone: played from the server, needs the network.
                val sub = listOfNotNull(if (local) null else "☁", track.Artist.takeIf { it.isNotBlank() }, track.DurationSeconds?.let(::formatTime)).joinToString(" · ")
                if (sub.isNotEmpty()) Text(sub, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = if (playing) s.accentInk.copy(alpha = 0.8f) else s.inkMuted), maxLines = 1)
            }
            TextAction("⇥", onPlayNext, color = s.inkMuted, size = 16.sp)
            TextAction(if (open) "▴" else "✎", onToggleOpen, color = s.inkMuted, size = 15.sp)
        }
        if (open) {
            var title by remember(track.Id) { mutableStateOf(track.Title) }
            var artist by remember(track.Id) { mutableStateOf(track.Artist) }
            var applied by remember(track.Id) { mutableStateOf<Set<Int>>(emptySet()) }
            LaunchedEffect(track.Id) {
                applied = withContext(Dispatchers.IO) { db.trackMoodDao().forTrack(track.Id).map { it.MoodId }.toSet() }
            }
            Column(
                Modifier.fillMaxWidth().padding(start = g * 3.5f, top = g / 2, bottom = g)
                    .clip(s.cardShape).background(s.card).styleOutline(s, s.cardShape).padding(g * 1.25f),
            ) {
                Row(horizontalArrangement = Arrangement.spacedBy(g)) {
                    MusicField(title, { title = it }, Modifier.weight(1.4f), label = "Titre")
                    MusicField(artist, { artist = it }, Modifier.weight(1f), label = "Artiste")
                }
                Spacer(Modifier.height(g * 1.25f))
                if (moods.isEmpty()) {
                    Text("Aucune ambiance définie.", style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkFaint))
                } else {
                    Row(Modifier.horizontalScroll(rememberScrollState()), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(g * 0.75f)) {
                        Text("Ambiances :", style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkFaint))
                        moods.forEach { m ->
                            val on = m.Id in applied
                            MusicChip(m.Name, on = on) {
                                applied = if (on) applied - m.Id else applied + m.Id
                                scope.launch(Dispatchers.IO) {
                                    if (on) db.trackMoodDao().unlink(track.Id, m.Id) else db.trackMoodDao().link(track.Id, m.Id)
                                }
                            }
                        }
                    }
                }
                Spacer(Modifier.height(g * 1.25f))
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
                    DeleteEverywhereAction(track, db, onSaved) { ask -> PillButton("Supprimer partout…", ask) }
                    Spacer(Modifier.width(g))
                    PillButton("Enregistrer", {
                        scope.launch {
                            withContext(Dispatchers.IO) { db.musicTrackDao().updateMetadata(track.Id, title.trim(), artist.trim()) }
                            onSaved()
                        }
                    })
                }
            }
        }
    }
}

// ---- The docked mini player, Nouveau: in the bottom bar (never over the page), in the Musique tokens. ----

/** Folded (⌄): the slim strip, the song and ❚❚/▶, the playhead under it. Same actions as [MiniStrip]. */
@Composable
internal fun MiniStripNew(player: PlayerConnection, onExpand: () -> Unit) = ProvideMusicLook {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val ui = player.ui
    Column(Modifier.fillMaxWidth().background(s.bar)) {
        Row(Modifier.fillMaxWidth().height(g * 3.5f), verticalAlignment = Alignment.CenterVertically) {
            Row(
                Modifier.weight(1f).fillMaxHeight().clickable(onClick = onExpand).padding(horizontal = g * 1.5f),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text("⌃", style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.inkFaint))
                Spacer(Modifier.width(g))
                Text(
                    listOf(ui.title.ifBlank { "Aucune piste" }, ui.artist).filter { it.isNotBlank() }.joinToString(" — "),
                    style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkSoft),
                    maxLines = 1, overflow = TextOverflow.Ellipsis,
                )
            }
            Box(Modifier.fillMaxHeight().width(52.dp).clickable { player.togglePlay() }, contentAlignment = Alignment.Center) {
                Text(if (ui.isPlaying) "❚❚" else "▶", style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.accentInk))
            }
        }
        PlayheadLineNew(player, Modifier.fillMaxWidth().height(2.dp))
    }
}

/** Unfolded: ⌄, the cover square, the song (opens the full player), ⤓ on a suggestion, ⏮ ❚❚ ⏭ and ✕. Same actions as [MiniPlayer]. */
@Composable
internal fun MiniPlayerNew(
    player: PlayerConnection,
    saveUrl: String?,
    saved: Boolean,
    onSave: () -> Unit,
    onCollapse: () -> Unit,
    onOpen: () -> Unit,
) = ProvideMusicLook {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val ui = player.ui
    val control = TextStyle(fontFamily = s.base.body, fontSize = 18.sp, color = s.ink)
    Column(Modifier.fillMaxWidth().background(s.bar)) {
        PlayheadLineNew(player, Modifier.fillMaxWidth().height(2.dp))
        Row(Modifier.fillMaxWidth().padding(end = g, top = g * 0.75f, bottom = g * 0.75f), verticalAlignment = Alignment.CenterVertically) {
            TapTarget(onCollapse) {
                Text("⌄", style = TextStyle(fontFamily = s.base.body, fontSize = 18.sp, color = s.inkFaint))
            }
            Row(Modifier.weight(1f).clickable(onClick = onOpen), verticalAlignment = Alignment.CenterVertically) {
                Box(Modifier.size(g * 5).clip(RoundedCornerShape(s.base.photoRadius)).background(Brush.linearGradient(MusicArtGradient)))
                Spacer(Modifier.width(g * 1.25f))
                Column(Modifier.weight(1f)) {
                    Text(
                        ui.title.ifBlank { "Aucune piste" },
                        style = TextStyle(fontFamily = s.base.body, fontSize = s.base.bodySize, fontWeight = FontWeight.Bold, color = s.ink),
                        maxLines = 1, overflow = TextOverflow.Ellipsis,
                    )
                    val sub = listOfNotNull(if (ui.suggestionTitle != null) "suggestion" else null, ui.artist.takeIf { it.isNotBlank() }).joinToString(" · ")
                    if (sub.isNotEmpty()) Text(sub, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted), maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
            }
            if (saveUrl != null) {
                TapTarget(onSave, enabled = !saved) { Text(if (saved) "✓" else "⤓", style = control.copy(color = if (saved) s.inkFaint else s.ink)) }
            }
            TapTarget({ player.previous() }) { Text("⏮", style = control) }
            PlayCircle(size = g * 5, label = if (ui.isPlaying) "❚❚" else "▶") { player.togglePlay() }
            TapTarget({ player.next() }) { Text("⏭", style = control) }
            // Stop listening: empties the queue, the bar disappears.
            TapTarget({ player.stop() }) { Text("✕", style = control.copy(fontSize = 15.sp, color = s.inkFaint)) }
        }
    }
}

@Composable
private fun PlayheadLineNew(player: PlayerConnection, modifier: Modifier) {
    val s = LocalSectionStyle.current
    val known by remember { derivedStateOf { player.playhead.durationMs > 0 } }
    if (!known) { Box(modifier.background(s.bar)); return }
    androidx.compose.material3.LinearProgressIndicator(
        progress = { player.playhead.let { (it.positionMs.toFloat() / it.durationMs).coerceIn(0f, 1f) } },
        modifier = modifier, color = s.accentInk, trackColor = s.divider, drawStopIndicator = {}, gapSize = 0.dp,
    )
}
