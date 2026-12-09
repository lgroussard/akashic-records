package com.akashicrecords.collections

import com.akashicrecords.sortedByFrench
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Artwork
import com.akashicrecords.data.ArtworkEvaluation
import com.akashicrecords.data.Observation
import com.akashicrecords.data.deleteObservation
import com.akashicrecords.journaux.AppScope
import com.akashicrecords.journaux.AutoSave
import com.akashicrecords.journaux.awaitPendingWrites
import com.akashicrecords.journaux.ConfirmDelete
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.media.LocalImage
import com.akashicrecords.media.MediaFiles
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private val TIERS = listOf("S", "A", "B", "C", "D")

// Collections on the phone: one category's works as a grid of covers, grouped by tier; a tap opens the fiche
// (cover, title, tier, scores, observations); + adds a work. (Same tables as the PC: a PC import replaces them,
// until the server syncs both ways.)
@Composable
fun CollectionGrid(db: AkashicDatabase, category: Int, categoryLabel: String = "Collections") {
    val scope = rememberCoroutineScope()
    var open by remember { mutableStateOf<Int?>(null) }
    var works by remember { mutableStateOf<List<Artwork>>(emptyList()) }
    var version by remember { mutableStateOf(0) }
    var fresh by remember { mutableStateOf<Int?>(null) }
    DropUntouchedOnLeave(db) { fresh }
    LaunchedEffect(version, open, category) {
        if (open != null) return@LaunchedEffect
        fresh?.let { dropIfUntouched(db, it); fresh = null }
        works = withContext(Dispatchers.IO) { db.artworkDao().getAll() }.filter { it.Category == category }
    }

    open?.let { id -> ArtworkPage(db, id, autoCover = id == fresh, onBack = { open = null; version++ }); return }

    Box(Modifier.fillMaxSize()) {
        if (works.isEmpty()) Text("Rien dans cette catégorie. Touche + pour ajouter une œuvre.", color = Palette.TextMuted, modifier = Modifier.padding(16.dp))
        LazyVerticalGrid(
            columns = GridCells.Adaptive(104.dp),
            contentPadding = PaddingValues(start = 10.dp, end = 10.dp, bottom = 88.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
            modifier = Modifier.fillMaxSize(),
        ) {
            TIERS.forEachIndexed { tier, name ->
                val inTier = works.filter { it.Tier == tier }.sortedByFrench { it.Title }
                if (inTier.isEmpty()) return@forEachIndexed
                item(span = { GridItemSpan(maxLineSpan) }, key = "tier$tier") {
                    // The tier as a badge in its colour, dark ink on it (>= 4.6:1 for all five; the greys fail as text on the navy page).
                    Row(Modifier.padding(top = 10.dp, start = 2.dp), verticalAlignment = Alignment.CenterVertically) {
                        Text(
                            if (name == "D") "D Nostalgie" else name, fontWeight = FontWeight.Bold, color = Palette.TierInk,
                            modifier = Modifier.clip(RoundedCornerShape(6.dp)).background(Palette.tierColors.getOrElse(tier) { Palette.Accent })
                                .padding(horizontal = 8.dp, vertical = 2.dp),
                        )
                        Text("· ${inTier.size}", fontWeight = FontWeight.Bold, color = Palette.TextMuted, modifier = Modifier.padding(start = 8.dp))
                    }
                }
                items(inTier, key = { it.Id }) { w -> CoverTile(w) { open = w.Id } }
            }
        }
        // The title (and tier) first, in a small dialog; then the fiche of a real work.
        var adding by remember { mutableStateOf(false) }
        if (adding) AddWorkDialog(categoryLabel, onDismiss = { adding = false }) { title, tier ->
            adding = false
            scope.launch {
                val id = addWork(db, category, title, tier)
                fresh = id
                open = id
            }
        }
        FloatingActionButton(
            onClick = { adding = true },
            containerColor = Palette.Accent,
            modifier = Modifier.align(Alignment.BottomEnd).padding(16.dp),
        ) { Text("+", fontSize = 24.sp) }
    }
}

// What « + » adds: a work to fill in from its fiche.
internal const val NEW_ARTWORK_TITLE = "Nouvelle œuvre"
internal fun newArtwork(category: Int) =
    Artwork(Title = NEW_ARTWORK_TITLE, Category = category, Tier = 2, CreatedAt = nowIso(), CoverImagePath = null, WatchPriority = 0)

// A work just added with « + » and left as it came (same title and tier, no cover, scores or observations) is removed
// when its fiche closes, so opening « + » and backing out adds nothing. Called from the list once the fiche has left,
// after its last auto-save has landed.
internal suspend fun dropIfUntouched(db: AkashicDatabase, id: Int) {
    awaitPendingWrites()
    withContext(Dispatchers.IO) {
        val w = db.artworkDao().getById(id) ?: return@withContext
        val untouched = w.Title == NEW_ARTWORK_TITLE && w.Tier == 2 && w.CoverImagePath == null && w.WatchPriority == 0 &&
            db.observationDao().forArtwork(id).isEmpty() && db.artworkEvaluationDao().forArtwork(id).isEmpty()
        if (untouched) db.artworkDao().deleteById(id)
    }
}

// The list side of [dropIfUntouched]: [fresh] is the work « + » just added. Leaving Collections while its fiche is
// open cleans up the same way (on the main thread, so after the fiche's own last save is under way).
@Composable
internal fun DropUntouchedOnLeave(db: AkashicDatabase, fresh: () -> Int?) = DropUntouchedOnLeave(fresh) { dropIfUntouched(db, it) }

// The same for any screen whose « + » creates a row at once (recipes, poems): [drop] removes it if still as created.
@Composable
internal fun DropUntouchedOnLeave(fresh: () -> Int?, drop: suspend (Int) -> Unit) {
    val latest by rememberUpdatedState(fresh)
    val dropLatest by rememberUpdatedState(drop)
    DisposableEffect(Unit) {
        onDispose { latest()?.let { id -> AppScope.launch(Dispatchers.Main) { dropLatest(id) } } }
    }
}

// A cover (2:3), or the title on a tinted card when there is none.
@Composable
private fun CoverTile(w: Artwork, onClick: () -> Unit) {
    // A cover whose file is not on this phone (imported without its media) shows the title, like no cover.
    val context = LocalContext.current
    val hasCover = remember(w.CoverImagePath) { MediaFiles.resolve(context, w.CoverImagePath)?.let { com.akashicrecords.slot.DataFiles.exists(it) } == true }
    Column(Modifier.clickable(onClick = onClick)) {
        Box(Modifier.fillMaxWidth().aspectRatio(2f / 3f).clip(RoundedCornerShape(8.dp)).background(Palette.Surface2), contentAlignment = Alignment.Center) {
            if (hasCover) LocalImage(w.CoverImagePath, Modifier.fillMaxSize(), maxSide = 400)
            else Text(w.Title, fontSize = 13.sp, textAlign = TextAlign.Center, color = Palette.TextMuted, modifier = Modifier.padding(8.dp), maxLines = 5, overflow = TextOverflow.Ellipsis)
        }
        Text(w.Title, fontSize = 12.sp, maxLines = 2, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(top = 3.dp))
    }
}

@Composable
internal fun ArtworkPage(db: AkashicDatabase, id: Int, autoCover: Boolean = false, onBack: () -> Unit) = com.akashicrecords.ClassicMaterial {
    BackHandler(onBack = onBack)
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var work by remember { mutableStateOf<Artwork?>(null) }
    var scores by remember { mutableStateOf<List<Pair<String, Int>>>(emptyList()) }
    var observations by remember { mutableStateOf<List<Observation>>(emptyList()) }
    var confirm by remember { mutableStateOf(false) }
    var removingObservation by remember { mutableStateOf<Observation?>(null) }
    var subject by remember { mutableStateOf("") }
    var content by remember { mutableStateOf("") }
    // Online cover: [autoPath] is the cover the automatic lookup put there (replaced if the title changes; one the user
    // chose never is), [tried] the titles already looked up, [alive] false once the fiche has left.
    var autoPath by remember { mutableStateOf<String?>(null) }
    val tried = remember { mutableSetOf<String>() }
    var searching by remember { mutableStateOf(false) }
    val current by rememberUpdatedState(work)
    val alive = remember { java.util.concurrent.atomic.AtomicBoolean(true) }
    DisposableEffect(Unit) { onDispose { alive.set(false) } }

    suspend fun reloadObservations() { observations = withContext(Dispatchers.IO) { db.observationDao().forArtwork(id) } }
    LaunchedEffect(id) {
        withContext(Dispatchers.IO) {
            work = db.artworkDao().getById(id)
            val axes = db.evaluationAxisDao().getAll().associate { it.Id to it.Name }
            scores = db.artworkEvaluationDao().forArtwork(id).map { (axes[it.AxisId] ?: "Axe") to it.Score }
        }
        reloadObservations()
    }
    val w = work ?: return@ClassicMaterial
    AutoSave(w) { v -> withContext(Dispatchers.IO) { db.artworkDao().update(v) } }
    // A cover found for [title] (on the main thread): taken while the fiche is open and the work still has that title and
    // no cover of the user's; once the fiche has left, written to the work directly (after its last save), same rule.
    fun applyFoundCover(title: String, path: String, replaceable: String?) {
        val cur = current
        if (alive.get() && cur != null) {
            val old = cur.CoverImagePath
            if ((old == null || old == replaceable) && cur.Title.trim() == title) {
                work = cur.copy(CoverImagePath = path)
                autoPath = path
                if (old != null) AppScope.launch { MediaFiles.delete(context, old) }
            } else AppScope.launch { MediaFiles.delete(context, path) }
            return
        }
        AppScope.launch {
            awaitPendingWrites()
            val row = db.artworkDao().getById(id)
            val old = row?.CoverImagePath
            if (row != null && (old == null || old == replaceable) && row.Title.trim() == title) {
                db.artworkDao().update(row.copy(CoverImagePath = path))
                if (old != null) MediaFiles.delete(context, old)
            } else MediaFiles.delete(context, path)
        }
    }
    // A work just added: its cover is looked up online at once with the title it was added with (as the desktop does on
    // « Ajouter »), and again once a changed title is left alone a moment. Offline or nothing found: nothing happens.
    val firstLookup = remember { booleanArrayOf(true) }
    if (autoCover) LaunchedEffect(w.Title) {
        val title = w.Title.trim()
        if (title.isEmpty() || title == NEW_ARTWORK_TITLE) return@LaunchedEffect
        if (w.CoverImagePath != null && w.CoverImagePath != autoPath) return@LaunchedEffect
        if (!firstLookup[0]) delay(1500)
        firstLookup[0] = false
        if (!tried.add(title.lowercase())) return@LaunchedEffect
        val replaceable = autoPath
        val appContext = context.applicationContext
        AppScope.launch {
            val path = CoverSearch.findAndStore(appContext, title, w.Category) ?: return@launch
            withContext(Dispatchers.Main) { applyFoundCover(title, path, replaceable) }
        }
    }
    val pickCover = rememberLauncherForActivityResult(ActivityResultContracts.GetContent()) { uri ->
        if (uri != null) scope.launch {
            val path = withContext(Dispatchers.IO) { runCatching { MediaFiles.import(context, uri, "covers") }.getOrNull() }
            if (path != null) work = w.copy(CoverImagePath = path)
        }
    }

    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 16.dp)) {
        TextButton(onClick = onBack) { Text("← Collection") }
        Row {
            Box(
                Modifier.width(120.dp).aspectRatio(2f / 3f).clip(RoundedCornerShape(8.dp)).background(Palette.Surface2).clickable { pickCover.launch("image/*") },
                contentAlignment = Alignment.Center,
            ) {
                if (MediaFiles.resolve(context, w.CoverImagePath)?.let { com.akashicrecords.slot.DataFiles.exists(it) } == true) LocalImage(w.CoverImagePath, Modifier.fillMaxSize(), maxSide = 600)
                else Text("+ Couverture", fontSize = 12.sp, color = Palette.TextMuted)
            }
            Spacer(Modifier.width(14.dp))
            Column(Modifier.weight(1f)) {
                BasicTextField(
                    value = w.Title, onValueChange = { work = w.copy(Title = it) },
                    textStyle = TextStyle(color = Palette.Text, fontSize = 20.sp, fontWeight = FontWeight.Bold),
                    cursorBrush = SolidColor(Palette.Accent), modifier = Modifier.fillMaxWidth(),
                )
                Spacer(Modifier.height(10.dp))
                Text("TIER", fontSize = 11.sp, color = Palette.TextFaint, fontWeight = FontWeight.Bold)
                Row {
                    TIERS.forEachIndexed { i, name ->
                        val color = Palette.tierColors.getOrElse(i) { Palette.Accent }
                        // 36 dp to see, 48 dp to touch.
                        Box(
                            Modifier.size(48.dp).clip(RoundedCornerShape(8.dp)).clickable { work = w.copy(Tier = i) },
                            contentAlignment = Alignment.Center,
                        ) {
                            // Chosen: filled with the tier colour, dark ink. Others: ringed in their colour, light ink
                            // (the S and D colours fall under 4.5:1 as text on Surface3).
                            val chosen = w.Tier == i
                            Box(
                                Modifier.size(36.dp).clip(RoundedCornerShape(8.dp))
                                    .background(if (chosen) color else Palette.Surface3)
                                    .border(2.dp, color, RoundedCornerShape(8.dp)),
                                contentAlignment = Alignment.Center,
                            ) { Text(name, fontWeight = FontWeight.Bold, color = if (chosen) Palette.TierInk else Palette.Text) }
                        }
                    }
                }
                // As the desktop's « Chercher en ligne »: looks the cover up again and replaces the current one.
                TextButton(
                    enabled = !searching && w.Title.isNotBlank() && w.Title != NEW_ARTWORK_TITLE,
                    onClick = {
                        val title = w.Title.trim()
                        searching = true
                        scope.launch {
                            val path = CoverSearch.findAndStore(context, title, w.Category)
                            searching = false
                            val cur = current
                            if (path == null || cur == null || !alive.get()) {
                                if (path == null) android.widget.Toast.makeText(context, "Aucune couverture trouvée pour « $title ». Vérifie l'orthographe ou la connexion.", android.widget.Toast.LENGTH_LONG).show()
                                else AppScope.launch { MediaFiles.delete(context, path) }
                                return@launch
                            }
                            val old = cur.CoverImagePath
                            work = cur.copy(CoverImagePath = path)
                            autoPath = null
                            if (old != null) AppScope.launch { MediaFiles.delete(context, old) }
                        }
                    },
                ) { Text(if (searching) "Recherche…" else "Chercher en ligne", fontSize = 12.sp) }
                if (w.CoverImagePath != null) TextButton(onClick = { work = w.copy(CoverImagePath = null) }) { Text("Retirer la couverture", fontSize = 12.sp, color = Palette.TextMuted) }
            }
        }

        if (scores.isNotEmpty()) {
            Text("NOTES", fontSize = 11.sp, color = Palette.TextFaint, fontWeight = FontWeight.Bold, modifier = Modifier.padding(top = 16.dp, bottom = 4.dp))
            scores.forEach { (axis, score) -> Text("$axis : $score", color = Palette.TextMuted) }
        }

        Text("OBSERVATIONS", fontSize = 11.sp, color = Palette.TextFaint, fontWeight = FontWeight.Bold, modifier = Modifier.padding(top = 16.dp, bottom = 4.dp))
        observations.forEach { o ->
            Row(Modifier.fillMaxWidth().padding(vertical = 4.dp).clip(RoundedCornerShape(8.dp)).background(Palette.Surface1).padding(10.dp)) {
                Column(Modifier.weight(1f)) {
                    if (o.Subject.isNotBlank()) Text(o.Subject, fontWeight = FontWeight.SemiBold)
                    Text(o.Content, color = Palette.TextMuted, fontSize = 14.sp)
                }
                TextButton(onClick = { removingObservation = o }) {
                    Text("✕", color = Palette.TextFaint)
                }
            }
        }
        OutlinedTextField(subject, { subject = it }, label = { Text("Sujet") }, singleLine = true, modifier = Modifier.fillMaxWidth())
        OutlinedTextField(content, { content = it }, label = { Text("Observation") }, minLines = 2, modifier = Modifier.fillMaxWidth().padding(top = 4.dp))
        TextButton(
            enabled = content.isNotBlank(),
            onClick = {
                val s = subject.trim()
                val c = content.trim()
                subject = ""; content = ""
                scope.launch {
                    withContext(Dispatchers.IO) { db.observationDao().add(Observation.ofArtwork(id, s, c, nowIso())) }
                    reloadObservations()
                }
            },
        ) { Text("Ajouter l'observation") }

        TextButton(onClick = { confirm = true }, modifier = Modifier.padding(top = 16.dp)) { Text("Supprimer l'œuvre", color = Palette.TextMuted) }
        Spacer(Modifier.height(32.dp))
    }
    if (confirm) com.akashicrecords.corbeille.ConfirmToBin("« ${w.Title} »", onConfirm = {
        confirm = false
        scope.launch {
            // To the Akashic bin with its notes, observations and cover (removed together by AkashicBin.purge).
            com.akashicrecords.corbeille.BinUndo.put(db, "Artwork", id)
            onBack()
        }
    }, onDismiss = { confirm = false })
    // An observation has no bin (no DeletedAt column, here or on the PC): asked first, then removed for good with its
    // project links and canvas boxes (deleteObservation).
    removingObservation?.let { o ->
        ConfirmDelete(if (o.Subject.isNotBlank()) "l'observation « ${o.Subject} »" else "cette observation", onConfirm = {
            removingObservation = null
            scope.launch {
                withContext(Dispatchers.IO) { db.deleteObservation(o.Id) }
                reloadObservations()
            }
        }, onDismiss = { removingObservation = null })
    }
}
