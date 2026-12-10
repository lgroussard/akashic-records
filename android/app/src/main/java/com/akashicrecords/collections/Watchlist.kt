package com.akashicrecords.collections

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.room.withTransaction
import com.akashicrecords.Palette
import com.akashicrecords.sortedByFrench
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Artwork
import com.akashicrecords.data.WatchlistItem
import com.akashicrecords.journaux.AppScope
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.media.LocalImage
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** The « À voir » chip among the categories (not an Artwork category: the WatchlistItem table). */
internal const val WATCHLIST_TAB = -1

// The desktop's WatchPriority: 1 « À voir un jour », 2 « Envie de voir », 3 « À voir absolument ». The phone adds with
// Envie / Absolument; a tap on a row's chip goes round the three (an « Un jour » set on the PC stays « Un jour »).
private const val PRIORITY_SOMEDAY = 1 // À voir un jour
private const val PRIORITY_WANT = 2   // Envie de voir
private const val PRIORITY_NEED = 3   // À voir absolument

internal fun priorityLabel(p: Int) = when {
    p >= PRIORITY_NEED -> "Absolument"
    p <= PRIORITY_SOMEDAY -> "Un jour"
    else -> "Envie"
}

/** The chip's next priority: Un jour → Envie → Absolument → Un jour. */
internal fun nextPriority(p: Int) = when {
    p <= PRIORITY_SOMEDAY -> PRIORITY_WANT
    p == PRIORITY_WANT -> PRIORITY_NEED
    else -> PRIORITY_SOMEDAY
}
/** « À voir » kinds (WatchlistItem.Category): 0 Film, 1 Film d'animation, 2 Série, 3 Anime — as the PC's WatchlistCategory. */
internal fun watchCategoryLabel(c: Int) = when (c) { 1 -> "Film d'animation"; 2 -> "Série"; 3 -> "Anime"; else -> "Film" }

/** The ranked list (Artwork.Category) « Vu ✓ » files it in: Films, Films d'animation, Séries (5), Anime/manga (2).
 *  The same rule as the PC's WatchlistItem.SeenCategory (tests/collections-rules.tsv, « watchmove »). */
internal fun watchSeenCategory(c: Int) = when (c) { 1 -> 1; 2 -> 5; 3 -> 2; else -> 0 }

/** The ranked list's name, for « rangé dans … ». */
internal fun watchSeenListName(c: Int) = when (c) { 1 -> "Films d'animation"; 2 -> "Séries"; 3 -> "Anime / manga"; else -> "Films" }

/** The « À voir » kind a ranked tab's hero picks from (Artwork.Category → WatchlistItem.Category), null for Livres / Jeux. */
internal fun watchCategoryFor(artworkCategory: Int): Int? = when (artworkCategory) { 0 -> 0; 1 -> 1; 5 -> 2; 2 -> 3; else -> null }

internal val TIER_LETTERS = listOf("S", "A", "B", "C", "D")

/**
 * Adding a work: its title first (and its tier, B unless said otherwise), then the fiche opens on a real work — no
 * « Nouvelle œuvre » to rename — and its cover is looked up at once. [onAdd] gets the title and the tier.
 */
@Composable
internal fun AddWorkDialog(categoryLabel: String, initialTier: Int = 2, onDismiss: () -> Unit, onAdd: (String, Int) -> Unit) {
    var title by remember { mutableStateOf("") }
    var tier by remember { mutableStateOf(initialTier) }
    val focus = remember { FocusRequester() }
    LaunchedEffect(Unit) { runCatching { focus.requestFocus() } }
    fun confirm() { if (title.isNotBlank()) onAdd(title.trim(), tier) }
    if (isNewLook()) ProvideSectionStyle(CollectionsStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        Dialog(onDismissRequest = onDismiss) {
            Column(Modifier.fillMaxWidth().clip(s.cardShape).background(s.card).padding(g * 2.5f)) {
                Text("Ajouter — $categoryLabel", style = s.displayText(s.base.headingSize))
                Spacer(Modifier.height(g * 2))
                TokenTextField(title, { title = it }, Modifier.focusRequester(focus), label = "Titre", placeholder = "Le titre de l'œuvre", singleLine = true)
                Spacer(Modifier.height(g * 2))
                Kicker("Tier", color = s.inkMuted)
                Row(horizontalArrangement = Arrangement.spacedBy(g / 2)) {
                    TIER_LETTERS.forEachIndexed { i, name -> PillChip(name, selected = tier == i, onClick = { tier = i }) }
                }
                Text("La couverture est cherchée en ligne dès l'ajout.", style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted), modifier = Modifier.padding(top = g))
                Spacer(Modifier.height(g * 2))
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End, verticalAlignment = Alignment.CenterVertically) {
                    TextAction("Annuler", onDismiss, color = s.inkMuted)
                    Spacer(Modifier.width(g))
                    PillButton("Ajouter", ::confirm, enabled = title.isNotBlank())
                }
            }
        }
    } else com.akashicrecords.ClassicMaterial {
        AlertDialog(
            onDismissRequest = onDismiss,
            title = { Text("Ajouter — $categoryLabel") },
            text = {
                Column {
                    OutlinedTextField(title, { title = it }, label = { Text("Titre") }, singleLine = true, modifier = Modifier.fillMaxWidth().focusRequester(focus))
                    Text("TIER", fontSize = 11.sp, color = Palette.TextFaint, fontWeight = FontWeight.Bold, modifier = Modifier.padding(top = 12.dp))
                    Row {
                        TIER_LETTERS.forEachIndexed { i, name ->
                            FilterChip(selected = tier == i, onClick = { tier = i }, label = { Text(name, fontWeight = FontWeight.Bold) }, modifier = Modifier.padding(end = 4.dp))
                        }
                    }
                    Text("La couverture est cherchée en ligne dès l'ajout.", fontSize = 12.sp, color = Palette.TextMuted)
                }
            },
            confirmButton = { TextButton(onClick = ::confirm, enabled = title.isNotBlank()) { Text("Ajouter") } },
            dismissButton = { TextButton(onClick = onDismiss) { Text("Annuler") } },
        )
    }
}

/** Adds the work and returns its id (on the caller's scope). */
internal suspend fun addWork(db: AkashicDatabase, category: Int, title: String, tier: Int): Int =
    withContext(Dispatchers.IO) { db.artworkDao().add(newArtwork(category).copy(Title = title, Tier = tier)).toInt() }

/**
 * « À voir » on the phone, like the PC's tab: films and animated films to watch (they feed « Ce soir » and the
 * widget). Add a title (Film / Film d'animation, Envie / Absolument; its poster is looked up online at once), change
 * its priority, give it a poster from the phone, remove it. Same table as the PC (WatchlistItem), synchronised.
 */
@Composable
internal fun WatchlistScreen(
    db: AkashicDatabase, onOpenWork: ((Int) -> Unit)? = null,
    /** Nouveau: the hero above the list (« Ce soir »), given the rows and « Vu ✓ ». */
    header: (@Composable (items: List<WatchlistItem>, onWatched: (WatchlistItem) -> Unit) -> Unit)? = null,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var items by remember { mutableStateOf<List<WatchlistItem>>(emptyList()) }
    var version by remember { mutableStateOf(0) }
    // Rows arrived from another device: the list is read again in place (an open fiche reads its own row).
    com.akashicrecords.OnSynced { version++ }
    var title by remember { mutableStateOf("") }
    var category by remember { mutableStateOf(0) }
    var priority by remember { mutableStateOf(PRIORITY_WANT) }
    var removing by remember { mutableStateOf<WatchlistItem?>(null) }
    var coverFor by remember { mutableStateOf<WatchlistItem?>(null) }
    var watched by remember { mutableStateOf<WatchlistItem?>(null) } // « Vu ✓ »: asking its tier
    var openWork by remember { mutableStateOf<Int?>(null) } // « Ouvrir » with no [onOpenWork]: the fiche here
    var looking by remember { mutableStateOf(setOf<Int>()) }
    LaunchedEffect(version) {
        items = withContext(Dispatchers.IO) { db.watchlistItemDao().getAll() }
            .sortedByFrench { it.Title }.sortedByDescending { it.Priority } // as the PC: priority first, then the title
        // The home-screen widget follows « À voir » at once (an add, a priority, a poster, « Vu ✓ », a removal).
        if (version > 0) AppScope.launch { com.akashicrecords.widgets.Widgets.refreshWatchlist(context.applicationContext) }
    }
    var duplicate by remember { mutableStateOf<String?>(null) } // « déjà là » asked before adding
    fun add(force: Boolean = false) {
        val t = title.trim()
        if (t.isEmpty()) return
        if (!force) {
            scope.launch {
                val seen = withContext(Dispatchers.IO) { db.artworkDao().getAll().filter { it.Category == watchSeenCategory(category) }.map { it.Title } }
                duplicate = watchDuplicate(t, items.map { it.Title }, seen)
                if (duplicate == null) add(force = true)
            }
            return
        }
        val cat = category
        val prio = priority
        title = ""
        scope.launch {
            val id = withContext(Dispatchers.IO) {
                db.watchlistItemDao().add(WatchlistItem(Title = t, Category = cat, Priority = prio, CoverImagePath = null, AddedAt = nowIso())).toInt()
            }
            version++
            // Its poster, as the PC does on « Ajouter » (best effort; offline: nothing).
            looking = looking + id
            val app = context.applicationContext
            AppScope.launch {
                val path = CoverSearch.findAndStore(app, t, watchSeenCategory(cat))
                withContext(Dispatchers.IO) {
                    val row = db.watchlistItemDao().getAll().firstOrNull { it.Id == id }
                    if (path != null && row != null && row.CoverImagePath == null) db.watchlistItemDao().update(row.copy(CoverImagePath = path))
                    else if (path != null) MediaFiles.delete(app, path)
                }
                withContext(Dispatchers.Main) { looking = looking - id; version++ }
            }
        }
    }
    fun update(item: WatchlistItem) = scope.launch { withContext(Dispatchers.IO) { db.watchlistItemDao().update(item) }; version++ }
    val pickCover = rememberLauncherForActivityResult(ActivityResultContracts.GetContent()) { uri ->
        val item = coverFor
        coverFor = null
        // On the app's scope, on the row as it is now (a priority or title changed meanwhile stays; a sync landing
        // while the copy runs no longer loses it).
        val app = context.applicationContext
        if (uri != null && item != null) AppScope.launch {
            val path = runCatching { MediaFiles.import(app, uri, "covers") }.getOrNull() ?: return@launch
            val row = db.watchlistItemDao().getAll().firstOrNull { it.Id == item.Id }
            if (row == null) { MediaFiles.delete(app, path); return@launch }
            db.watchlistItemDao().update(row.copy(CoverImagePath = path))
            if (row.CoverImagePath != path) MediaFiles.delete(app, row.CoverImagePath) // only after the row points at the new file
            withContext(Dispatchers.Main) { version++ }
        }
    }

    // A tap on a poster: it large (zoomable), « Choisir une image » / « Chercher en ligne » in the bar under it.
    var viewing by remember { mutableStateOf<WatchlistItem?>(null) }
    fun searchOnline(w: WatchlistItem) {
        looking = looking + w.Id
        val app = context.applicationContext
        AppScope.launch {
            val path = CoverSearch.findAndStore(app, w.Title, watchSeenCategory(w.Category))
            withContext(Dispatchers.IO) {
                val row = db.watchlistItemDao().getAll().firstOrNull { it.Id == w.Id }
                if (path != null && row != null) {
                    db.watchlistItemDao().update(row.copy(CoverImagePath = path))
                    if (row.CoverImagePath != null && row.CoverImagePath != path) MediaFiles.delete(app, row.CoverImagePath) // after the row moved
                } else if (path != null) MediaFiles.delete(app, path)
            }
            withContext(Dispatchers.Main) {
                looking = looking - w.Id
                version++
                if (path == null) android.widget.Toast.makeText(app, "Aucune affiche trouvée pour « ${w.Title} ».", android.widget.Toast.LENGTH_LONG).show()
            }
        }
    }
    viewing?.let { w ->
        PosterViewer(w.Title, w.CoverImagePath, listOf(
            "Choisir une image" to { viewing = null; coverFor = w; pickCover.launch("image/*") },
            "Chercher en ligne" to { viewing = null; searchOnline(w) },
        ), onDismiss = { viewing = null })
    }
    duplicate?.let { message ->
        com.akashicrecords.ClassicMaterial {
            AlertDialog(
                onDismissRequest = { duplicate = null },
                title = { Text("Déjà présent") },
                text = { Text(message) },
                confirmButton = { TextButton(onClick = { duplicate = null; add(force = true) }) { Text("Ajouter quand même") } },
                dismissButton = { TextButton(onClick = { duplicate = null }) { Text("Annuler") } },
            )
        }
    }

    WatchedFlow(db, watched, onDismiss = { watched = null }, onChanged = { version++ }, onOpenWork = { id ->
        if (onOpenWork != null) onOpenWork(id) else openWork = id
    })
    openWork?.let { id -> ArtworkPage(db, id, onBack = { openWork = null; version++ }); return }

    if (isNewLook()) ProvideSectionStyle(CollectionsStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = s.pageInsetStart, end = s.base.gutter, bottom = g * 3)) {
            if (header != null) item(key = "header") { Column { header(items) { watched = it } } }
            item(key = "add") {
                Column {
                    TokenTextField(title, { title = it }, label = "Ajouter à voir", placeholder = "Titre du film, de la série…", singleLine = true)
                    Spacer(Modifier.height(g))
                    Row(horizontalArrangement = Arrangement.spacedBy(g / 2), verticalAlignment = Alignment.CenterVertically) {
                        PillChip("Film", selected = category == 0, onClick = { category = 0 })
                        PillChip("Animation", selected = category == 1, onClick = { category = 1 })
                        PillChip("Série", selected = category == 2, onClick = { category = 2 })
                        PillChip("Anime", selected = category == 3, onClick = { category = 3 })
                    }
                    Spacer(Modifier.height(g / 2))
                    Row(horizontalArrangement = Arrangement.spacedBy(g / 2), verticalAlignment = Alignment.CenterVertically) {
                        PillChip("Envie", selected = priority == PRIORITY_WANT, onClick = { priority = PRIORITY_WANT })
                        PillChip("Absolument", selected = priority == PRIORITY_NEED, onClick = { priority = PRIORITY_NEED })
                    }
                    PillButton("Ajouter", { add() }, Modifier.padding(top = g), enabled = title.isNotBlank())
                    Spacer(Modifier.height(g * 2))
                    Kicker(if (items.size == 1) "1 titre à voir" else "${items.size} titres à voir", color = s.inkFaint)
                    Spacer(Modifier.height(g))
                }
            }
            if (items.isEmpty()) item(key = "empty") {
                Text("Rien à voir pour l'instant : ajoute un titre ci-dessus.", style = s.bodyText(s.inkMuted))
            }
            items(items, key = { it.Id }) { w ->
                Row(Modifier.fillMaxWidth().padding(vertical = g), verticalAlignment = Alignment.CenterVertically) {
                    Box(Modifier.width(56.dp).aspectRatio(2f / 3f).clip(s.photoShape).background(s.card).clickable { viewing = w }, contentAlignment = Alignment.Center) {
                        WatchCover(w, looking = w.Id in looking, small = true)
                    }
                    Spacer(Modifier.width(g * 1.5f))
                    Column(Modifier.weight(1f)) {
                        Text(w.Title, style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold), maxLines = 2, overflow = TextOverflow.Ellipsis)
                        Text(watchCategoryLabel(w.Category), style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted))
                    }
                    PillChip(priorityLabel(w.Priority), selected = w.Priority >= PRIORITY_NEED, onClick = {
                        update(w.copy(Priority = nextPriority(w.Priority)))
                    })
                    TapTarget({ watched = w }) { Text("Vu ✓", style = s.bodyText(s.accentInk).copy(fontWeight = FontWeight.SemiBold), maxLines = 1) }
                    TapTarget({ removing = w }) { Text("✕", style = s.bodyText(s.inkMuted)) }
                }
            }
        }
    } else {
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 12.dp, end = 12.dp, bottom = 24.dp)) {
            item(key = "add") {
                Column(Modifier.padding(top = 4.dp)) {
                    OutlinedTextField(title, { title = it }, label = { Text("Ajouter à voir (titre)") }, singleLine = true, modifier = Modifier.fillMaxWidth())
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        FilterChip(selected = category == 0, onClick = { category = 0 }, label = { Text("Film") }, modifier = Modifier.padding(end = 4.dp))
                        FilterChip(selected = category == 1, onClick = { category = 1 }, label = { Text("Animation") }, modifier = Modifier.padding(end = 4.dp))
                        FilterChip(selected = category == 2, onClick = { category = 2 }, label = { Text("Série") }, modifier = Modifier.padding(end = 4.dp))
                        FilterChip(selected = category == 3, onClick = { category = 3 }, label = { Text("Anime") }, modifier = Modifier.padding(end = 4.dp))
                    }
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        FilterChip(selected = priority == PRIORITY_WANT, onClick = { priority = PRIORITY_WANT }, label = { Text("Envie") }, modifier = Modifier.padding(end = 4.dp))
                        FilterChip(selected = priority == PRIORITY_NEED, onClick = { priority = PRIORITY_NEED }, label = { Text("Absolument") })
                    }
                    Button(onClick = { add() }, enabled = title.isNotBlank()) { Text("Ajouter") }
                    Text(if (items.size == 1) "1 TITRE À VOIR" else "${items.size} TITRES À VOIR", fontSize = 11.sp, fontWeight = FontWeight.Bold, color = Palette.TextFaint, modifier = Modifier.padding(top = 12.dp, bottom = 4.dp))
                }
            }
            if (items.isEmpty()) item(key = "empty") { Text("Rien à voir pour l'instant : ajoute un titre ci-dessus.", color = Palette.TextMuted) }
            items(items, key = { it.Id }) { w ->
                Row(Modifier.fillMaxWidth().padding(vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    Box(Modifier.width(52.dp).aspectRatio(2f / 3f).clip(RoundedCornerShape(6.dp)).background(Palette.Surface2).clickable { viewing = w }, contentAlignment = Alignment.Center) {
                        WatchCover(w, looking = w.Id in looking, small = true)
                    }
                    Spacer(Modifier.width(10.dp))
                    Column(Modifier.weight(1f)) {
                        Text(w.Title, fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
                        Text(watchCategoryLabel(w.Category), fontSize = 12.sp, color = Palette.TextMuted)
                    }
                    FilterChip(selected = w.Priority >= PRIORITY_NEED, onClick = {
                        update(w.copy(Priority = nextPriority(w.Priority)))
                    }, label = { Text(priorityLabel(w.Priority)) })
                    TextButton(onClick = { watched = w }) { Text("Vu ✓") }
                    TextButton(onClick = { removing = w }) { Text("✕", color = Palette.TextMuted) }
                }
            }
        }
    }

    removing?.let { w ->
        // To the Akashic bin, as on the PC: the poster stays until the item is removed for good (AkashicBin.purge).
        com.akashicrecords.corbeille.ConfirmToBin("« ${w.Title} » de la liste À voir", onConfirm = {
            removing = null
            scope.launch {
                com.akashicrecords.corbeille.BinUndo.put(db, "WatchlistItem", w.Id)
                version++
            }
        }, onDismiss = { removing = null })
    }
}

// ---- « Vu ✓ »: a film of « À voir » seen, filed in Collections with a tier ----

/** The work a film seen becomes: same title, Film or Film d'animation (same ordinals as WatchlistItem.Category), the
 * tier chosen, the SAME poster file (the watchlist row is removed for good, not binned: the bin's purge would delete it). */
internal fun watchedArtwork(w: WatchlistItem, tier: Int, now: String): Artwork =
    Artwork(Title = w.Title, Category = watchSeenCategory(w.Category), Tier = tier, CreatedAt = now, CoverImagePath = w.CoverImagePath, WatchPriority = 0)

/** « « Titre » rangé dans Films (tier A) ». */
internal fun watchedMessage(w: WatchlistItem, tier: Int): String =
    "« ${w.Title} » rangé dans ${watchSeenListName(w.Category)} (tier ${TIER_LETTERS.getOrElse(tier) { "?" }})"

/**
 * In one transaction: the watchlist row deleted, the work added. Returns the work's id, or null when the row is no longer
 * in « À voir » (already filed or removed on another device): then nothing is added (no second work).
 */
internal suspend fun markWatched(db: AkashicDatabase, w: WatchlistItem, tier: Int): Int? = withContext(Dispatchers.IO) {
    db.withTransaction {
        if (db.watchlistItemDao().getAll().none { it.Id == w.Id }) return@withTransaction null
        db.watchlistItemDao().deleteById(w.Id)
        db.artworkDao().add(watchedArtwork(w, tier, nowIso())).toInt()
    }
}

/** « Annuler »: the work removed (not its poster), the watchlist row back as it was (same id, AddedAt, poster). */
internal suspend fun unmarkWatched(db: AkashicDatabase, w: WatchlistItem, artworkId: Int) = withContext(Dispatchers.IO) {
    db.withTransaction {
        db.artworkDao().deleteById(artworkId)
        db.watchlistItemDao().add(w)
    }
}

/** « Vu ✓ »: which tier (S … D); a tap on one files the film at once. */
@Composable
internal fun WatchedTierDialog(title: String, onDismiss: () -> Unit, verb: String = "Vu ✓", onPick: (Int) -> Unit) {
    if (isNewLook()) ProvideSectionStyle(CollectionsStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        Dialog(onDismissRequest = onDismiss) {
            Column(Modifier.fillMaxWidth().clip(s.cardShape).background(s.card).padding(g * 2.5f)) {
                Text("$verb — « $title »", style = s.displayText(s.base.headingSize), maxLines = 3, overflow = TextOverflow.Ellipsis)
                Spacer(Modifier.height(g * 1.5f))
                Text("Dans quel tier le ranger ?", style = s.bodyText(s.inkMuted))
                Spacer(Modifier.height(g))
                Row(horizontalArrangement = Arrangement.spacedBy(g / 2)) {
                    TIER_LETTERS.forEachIndexed { i, name -> PillChip(name, onClick = { onPick(i) }) }
                }
                Spacer(Modifier.height(g * 2))
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) { TextAction("Annuler", onDismiss, color = s.inkMuted) }
            }
        }
    } else com.akashicrecords.ClassicMaterial {
        AlertDialog(
            onDismissRequest = onDismiss,
            title = { Text("$verb — « $title »") },
            text = {
                Column {
                    Text("Dans quel tier le ranger ?", color = Palette.TextMuted)
                    Row(Modifier.padding(top = 8.dp)) {
                        TIER_LETTERS.forEachIndexed { i, name ->
                            FilterChip(selected = false, onClick = { onPick(i) }, label = { Text(name, fontWeight = FontWeight.Bold) }, modifier = Modifier.padding(end = 4.dp))
                        }
                    }
                }
            },
            confirmButton = {},
            dismissButton = { TextButton(onClick = onDismiss) { Text("Annuler") } },
        )
    }
}

/**
 * The tier dialog for [film] (null: none), then the move and « « Titre » rangé dans Films (tier A) · Ouvrir · Annuler »
 * in the bottom strip. [onChanged] reloads the caller's lists; [onOpenWork] opens the new work's fiche.
 */
@Composable
internal fun WatchedFlow(db: AkashicDatabase, film: WatchlistItem?, onDismiss: () -> Unit, onChanged: () -> Unit, onOpenWork: (Int) -> Unit) {
    val appContext = LocalContext.current.applicationContext
    val scope = rememberCoroutineScope()
    val w = film ?: return
    WatchedTierDialog(w.Title, onDismiss) { tier ->
        onDismiss()
        scope.launch {
            val id = markWatched(db, w, tier)
            if (id == null) {
                android.widget.Toast.makeText(appContext, "« ${w.Title} » n'est plus dans À voir (déjà rangé ou retiré sur un autre appareil).", android.widget.Toast.LENGTH_LONG).show()
                onChanged()
                return@launch
            }
            AppScope.launch { com.akashicrecords.widgets.Widgets.refreshWatchlist(appContext) }
            onChanged()
            com.akashicrecords.corbeille.BinUndo.offer(watchedMessage(w, tier), action = "Ouvrir" to { onOpenWork(id) }) {
                runCatching { unmarkWatched(db, w, id) }
                onChanged()
            }
        }
    }
}

/** The poster of a title to watch, « … » while it is looked up, « + affiche » when there is none (a tap picks one). */
@Composable
private fun WatchCover(w: WatchlistItem, looking: Boolean, small: Boolean) {
    val context = LocalContext.current
    val newLook = isNewLook()
    val muted = if (newLook) LocalSectionStyle.current.inkMuted else Palette.TextMuted
    val here = remember(w.CoverImagePath) { MediaFiles.resolve(context, w.CoverImagePath)?.let { com.akashicrecords.slot.DataFiles.exists(it) } == true }
    when {
        here || w.CoverImagePath != null -> LocalImage(w.CoverImagePath, Modifier.fillMaxSize(), maxSide = if (small) 200 else 600)
        looking -> Text("…", color = muted, fontSize = 12.sp)
        else -> Text("+ affiche", color = muted, fontSize = 12.sp, textAlign = TextAlign.Center, lineHeight = 14.sp)
    }
}

/** « « Titre » est déjà … » when [title] is already in « À voir » ([watchTitles]) or already seen ([seenTitles]:
 * Films / Films d'animation); null when it is new. Accents, case and spacing ignored (as the PC's ConfirmDuplicate). */
internal fun watchDuplicate(title: String, watchTitles: List<String>, seenTitles: List<String>): String? {
    val key = com.akashicrecords.search.SearchCore.fold(title.trim())
    fun has(list: List<String>) = list.any { com.akashicrecords.search.SearchCore.fold(it.trim()) == key }
    return when {
        has(watchTitles) -> "« ${title.trim()} » est déjà dans la liste À voir. L'ajouter quand même ?"
        has(seenTitles) -> "« ${title.trim()} » est déjà dans tes Collections (vu). L'ajouter quand même à la liste À voir ?"
        else -> null
    }
}

/** « Une œuvre « Titre » existe déjà. L'ajouter quand même ? » when [title] is already among [titles] (the works of the
 * category it goes in), as the PC asks; null when it is new. Accents, case and spacing ignored. */
internal fun workDuplicate(title: String, titles: List<String>): String? {
    val key = com.akashicrecords.search.SearchCore.fold(title.trim())
    return if (titles.any { com.akashicrecords.search.SearchCore.fold(it.trim()) == key }) "Une œuvre « ${title.trim()} » existe déjà. L'ajouter quand même ?" else null
}

/** « + Œuvre »: the title checked against the works of [category] first; a work already there asks (« Déjà présent »). */
@Composable
internal fun rememberAddWork(db: AkashicDatabase, category: Int, onAdded: (Int) -> Unit): (String, Int) -> Unit {
    val scope = rememberCoroutineScope()
    var asking by remember { mutableStateOf<Triple<String, String, Int>?>(null) } // message, title, tier
    val added by rememberUpdatedState(onAdded)
    fun create(title: String, tier: Int) { scope.launch { added(addWork(db, category, title, tier)) } }
    asking?.let { (message, title, tier) ->
        com.akashicrecords.ClassicMaterial {
            AlertDialog(
                onDismissRequest = { asking = null },
                title = { Text("Déjà présent") },
                text = { Text(message) },
                confirmButton = { TextButton(onClick = { asking = null; create(title, tier) }) { Text("Ajouter quand même") } },
                dismissButton = { TextButton(onClick = { asking = null }) { Text("Annuler") } },
            )
        }
    }
    return { title, tier ->
        scope.launch {
            val titles = withContext(Dispatchers.IO) { db.artworkDao().getAll().filter { it.Category == category }.map { it.Title } }
            val message = workDuplicate(title, titles)
            if (message == null) create(title, tier) else asking = Triple(message, title, tier)
        }
    }
}
