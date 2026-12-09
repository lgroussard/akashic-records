@file:OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)

package com.akashicrecords.collections

import com.akashicrecords.sortedByFrench
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.horizontalScroll
import androidx.compose.ui.layout.positionInParent
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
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
fun CollectionGrid(db: AkashicDatabase, category: Int, categoryLabel: String = "Collections", openWork: Int? = null) {
    val scope = rememberCoroutineScope()
<<<<<<< HEAD
    var open by remember { mutableStateOf<Int?>(null) }
    // A fiche asked from outside (CollectionsLink: « Rechercher » → a work or one of its observations).
    var focusObservation by remember { mutableStateOf<Int?>(null) }
    LaunchedEffect(Unit) { CollectionsLink.take()?.let { open = it.artworkId; focusObservation = it.observationId } }
=======
    var open by remember { mutableStateOf(openWork) } // [openWork]: a work opened from a search hit or a link
>>>>>>> feat/shell-review
    var works by remember { mutableStateOf<List<Artwork>>(emptyList()) }
    var version by remember { mutableStateOf(0) }
    var fresh by remember { mutableStateOf<Int?>(null) }
    DropUntouchedOnLeave(db) { fresh }
    LaunchedEffect(version, open, category) {
        if (open != null) return@LaunchedEffect
        fresh?.let { dropIfUntouched(db, it); fresh = null }
        works = withContext(Dispatchers.IO) { db.artworkDao().getAll() }.filter { it.Category == category }
    }

    open?.let { id -> ArtworkPage(db, id, autoCover = id == fresh, focusObservation = focusObservation, onBack = { open = null; focusObservation = null; version++ }); return }

    // The title filter of each category (kept while Collections is open) and « + Œuvre », in a bar above the covers —
    // never floating over them.
    val filters = remember { mutableStateMapOf<Int, String>() }
    val filter = filters[category].orEmpty()
    val shown = filterByTitle(works, filter)
    var adding by remember { mutableStateOf(false) }
    var menuFor by remember { mutableStateOf<Int?>(null) } // the work whose long-press tier menu is open
    Column(Modifier.fillMaxSize()) {
        Row(Modifier.fillMaxWidth().padding(start = 10.dp, end = 6.dp, top = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            OutlinedTextField(
                filter, { filters[category] = it }, singleLine = true, placeholder = { Text("Filtrer par titre") },
                trailingIcon = if (filter.isNotEmpty()) ({ TextButton(onClick = { filters[category] = "" }) { Text("✕", color = Palette.TextMuted) } }) else null,
                modifier = Modifier.weight(1f),
            )
            Spacer(Modifier.width(8.dp))
            Button(onClick = { adding = true }, modifier = Modifier.heightIn(min = 48.dp)) { Text("+ Œuvre") }
        }
        if (works.isEmpty()) Text("Rien dans cette catégorie. Touche « + Œuvre » pour ajouter une œuvre.", color = Palette.TextMuted, modifier = Modifier.padding(16.dp))
        else if (shown.isEmpty()) Text("Aucun titre ne contient « ${filter.trim()} ».", color = Palette.TextMuted, modifier = Modifier.padding(16.dp))
        LazyVerticalGrid(
            columns = GridCells.Adaptive(104.dp),
            contentPadding = PaddingValues(start = 10.dp, end = 10.dp, bottom = 24.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
            modifier = Modifier.fillMaxSize(),
        ) {
            TIERS.forEachIndexed { tier, name ->
                val inTier = shown.filter { it.Tier == tier }.sortedByFrench { it.Title }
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
                items(inTier, key = { it.Id }) { w ->
                    Box {
                        // A tap opens the fiche; a long press changes the tier without opening it.
                        CoverTile(w, onLongClick = { menuFor = w.Id }) { open = w.Id }
                        TierMenu(menuFor == w.Id, w.Tier, onDismiss = { menuFor = null }) { t ->
                            scope.launch { setWorkTier(db, w, t); version++ }
                        }
                    }
                }
            }
        }
    }
    // The title (and tier) first, in a small dialog; then the fiche of a real work.
    if (adding) AddWorkDialog(categoryLabel, onDismiss = { adding = false }) { title, tier ->
        adding = false
        scope.launch {
            val id = addWork(db, category, title, tier)
            fresh = id
            open = id
        }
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
private fun CoverTile(w: Artwork, onLongClick: () -> Unit, onClick: () -> Unit) {
    // A cover whose file is not on this phone (imported without its media) shows the title, like no cover.
    val context = LocalContext.current
    val hasCover = remember(w.CoverImagePath) { MediaFiles.resolve(context, w.CoverImagePath)?.let { com.akashicrecords.slot.DataFiles.exists(it) } == true }
    Column(Modifier.combinedClickable(onClick = onClick, onLongClick = onLongClick, onLongClickLabel = "Changer le tier")) {
        Box(Modifier.fillMaxWidth().aspectRatio(2f / 3f).clip(RoundedCornerShape(8.dp)).background(Palette.Surface2), contentAlignment = Alignment.Center) {
            if (hasCover) LocalImage(w.CoverImagePath, Modifier.fillMaxSize(), maxSide = 400)
            else Text(w.Title, fontSize = 13.sp, textAlign = TextAlign.Center, color = Palette.TextMuted, modifier = Modifier.padding(8.dp), maxLines = 5, overflow = TextOverflow.Ellipsis)
        }
        Text(w.Title, fontSize = 12.sp, maxLines = 2, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(top = 3.dp))
    }
}

@Composable
/**
 * A work's fiche. [focusObservation]: an observation id to land on (« Rechercher » → an observation): the page scrolls to
 * it once loaded and outlines it a moment.
 */
internal fun ArtworkPage(db: AkashicDatabase, id: Int, autoCover: Boolean = false, focusObservation: Int? = null, onBack: () -> Unit) = com.akashicrecords.ClassicMaterial {
    BackHandler(onBack = onBack)
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var work by remember { mutableStateOf<Artwork?>(null) }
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

    // Editing an observation in place, its project links (Reference rows, as the PC's ObservationsPanel), the observation
    // to land on and where each one sits in the page (to scroll to it).
    var editing by remember { mutableStateOf<Observation?>(null) }
    var editSubject by remember { mutableStateOf("") }
    var editContent by remember { mutableStateOf("") }
    var links by remember { mutableStateOf<Map<Int, List<com.akashicrecords.data.Reference>>>(emptyMap()) }
    var projects by remember { mutableStateOf<List<com.akashicrecords.data.ArtisticProject>>(emptyList()) }
    var linkingFor by remember { mutableStateOf<Int?>(null) }
    var highlighted by remember { mutableStateOf(focusObservation) }
    val observationTops = remember { mutableStateMapOf<Int, Int>() }
    suspend fun reloadObservations() {
        withContext(Dispatchers.IO) {
            val list = db.observationDao().forArtwork(id)
            projects = runCatching { db.artisticProjectDao().getAll() }.getOrDefault(emptyList()).sortedByFrench { it.Title }
            links = list.associate { o -> o.Id to db.referenceDao().forObservation(o.Id) }
            observations = list
        }
    }
    LaunchedEffect(id) {
        withContext(Dispatchers.IO) {
            work = db.artworkDao().getById(id)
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
            // The new file first; the old one is deleted once the work points at the new one (a failed copy keeps it).
            val cur = current ?: return@launch
            if (path != null) {
                val old = cur.CoverImagePath
                work = cur.copy(CoverImagePath = path)
                autoPath = null
                if (old != null && old != path) AppScope.launch { MediaFiles.delete(context, old) } // as « Chercher en ligne »
            } else android.widget.Toast.makeText(context, "Impossible de copier cette image.", android.widget.Toast.LENGTH_LONG).show()
        }
    }

    val pageScroll = rememberScrollState()
    // « Rechercher » → an observation: once it is laid out, scroll so it sits near the top, outline it a few seconds.
    val focusTop = focusObservation?.let { observationTops[it] }
    val landed = remember { booleanArrayOf(false) }
    LaunchedEffect(focusTop) {
        if (landed[0]) return@LaunchedEffect
        val top = focusTop ?: return@LaunchedEffect
        landed[0] = true
        pageScroll.animateScrollTo((top - 120).coerceAtLeast(0))
        delay(3000)
        highlighted = null
    }
    var viewingCover by remember { mutableStateOf(false) }
    if (viewingCover) PosterViewer(w.Title, w.CoverImagePath, listOf("Choisir une image" to { viewingCover = false; pickCover.launch("image/*") }), onDismiss = { viewingCover = false })
    Column(Modifier.fillMaxSize().verticalScroll(pageScroll).padding(horizontal = 16.dp)) {
        TextButton(onClick = onBack) { Text("← Collection") }
        Row {
            Box(
                Modifier.width(120.dp).aspectRatio(2f / 3f).clip(RoundedCornerShape(8.dp)).background(Palette.Surface2)
                    // A cover: shown large (zoomable, « Choisir une image » under it); none yet: pick one.
                    .clickable { if (w.CoverImagePath != null) viewingCover = true else pickCover.launch("image/*") },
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

        ArtworkScores(db, id)

        Text("OBSERVATIONS", fontSize = 11.sp, color = Palette.TextFaint, fontWeight = FontWeight.Bold, modifier = Modifier.padding(top = 16.dp, bottom = 4.dp))
        observations.forEach { o ->
            val focused = o.Id == highlighted
            Column(
                Modifier.fillMaxWidth().padding(vertical = 4.dp)
                    .onGloballyPositioned { observationTops[o.Id] = it.positionInParent().y.toInt() }
                    .clip(RoundedCornerShape(8.dp)).background(Palette.Surface1)
                    .then(if (focused) Modifier.border(2.dp, Palette.Accent, RoundedCornerShape(8.dp)) else Modifier)
                    .padding(10.dp),
            ) {
                if (editing?.Id == o.Id) {
                    // Editing in place: subject and text, « Enregistrer » / « Annuler ».
                    OutlinedTextField(editSubject, { editSubject = it }, label = { Text("Sujet") }, singleLine = true, modifier = Modifier.fillMaxWidth())
                    OutlinedTextField(editContent, { editContent = it }, label = { Text("Observation") }, minLines = 2, modifier = Modifier.fillMaxWidth().padding(top = 4.dp))
                    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
                        TextButton(onClick = { editing = null }) { Text("Annuler", color = Palette.TextMuted) }
                        TextButton(enabled = editContent.isNotBlank(), onClick = {
                            val changed = o.copy(Subject = editSubject.trim(), Content = editContent.trim())
                            editing = null
                            scope.launch {
                                withContext(Dispatchers.IO) { db.observationDao().update(changed) }
                                reloadObservations()
                            }
                        }) { Text("Enregistrer") }
                    }
                } else Row {
                    Column(Modifier.weight(1f)) {
                        if (o.Subject.isNotBlank()) Text(o.Subject, fontWeight = FontWeight.SemiBold)
                        Text(o.Content, color = Palette.TextMuted, fontSize = 14.sp)
                    }
                    TextButton(onClick = { editing = o; editSubject = o.Subject; editContent = o.Content }) { Text("✎", color = Palette.TextMuted) }
                    TextButton(onClick = { removingObservation = o }) {
                        Text("✕", color = Palette.TextFaint)
                    }
                }
                // Its artistic projects as chips (a tap on one unlinks it), « + Projet » links another — as the PC's panel.
                val linked = links[o.Id].orEmpty()
                if (projects.isNotEmpty()) Row(Modifier.horizontalScroll(rememberScrollState()).padding(top = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    linked.forEach { link ->
                        val project = projects.firstOrNull { it.Id == link.ProjectId } ?: return@forEach
                        InputChip(
                            selected = true,
                            onClick = { scope.launch { withContext(Dispatchers.IO) { db.referenceDao().deleteById(link.Id) }; reloadObservations() } },
                            label = { Text(project.Title, maxLines = 1) },
                            trailingIcon = { Text("✕", fontSize = 12.sp) },
                            modifier = Modifier.padding(end = 6.dp),
                        )
                    }
                    val free = projects.filter { p -> linked.none { it.ProjectId == p.Id } }
                    if (free.isNotEmpty()) Box {
                        AssistChip(onClick = { linkingFor = o.Id }, label = { Text("+ Projet") })
                        DropdownMenu(expanded = linkingFor == o.Id, onDismissRequest = { linkingFor = null }) {
                            free.forEach { p ->
                                DropdownMenuItem(text = { Text(p.Title) }, onClick = {
                                    linkingFor = null
                                    scope.launch {
                                        withContext(Dispatchers.IO) { db.referenceDao().add(com.akashicrecords.data.Reference(ObservationId = o.Id, ProjectId = p.Id)) }
                                        reloadObservations()
                                    }
                                })
                            }
                        }
                    }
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
    // To the Akashic bin (schema v22): its project links and canvas boxes stay and come back with it; AkashicBin.purge
    // removes them with it after 30 days.
    removingObservation?.let { o ->
        com.akashicrecords.corbeille.ConfirmToBin(if (o.Subject.isNotBlank()) "l'observation « ${o.Subject} »" else "cette observation", onConfirm = {
            removingObservation = null
            scope.launch {
                db.deleteObservation(o.Id)
                reloadObservations()
            }
        }, onDismiss = { removingObservation = null })
    }
}
