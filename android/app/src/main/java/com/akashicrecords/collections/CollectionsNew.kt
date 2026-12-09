@file:OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)

package com.akashicrecords.collections

import com.akashicrecords.style.chipRowScroll
import com.akashicrecords.style.keepInView
import com.akashicrecords.style.rememberChipRowState
import com.akashicrecords.sortedByFrench
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Artwork
import com.akashicrecords.data.WatchlistItem
import com.akashicrecords.media.LocalImage
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private val TIER_NAMES = listOf("S", "A", "B", "C", "D")

// Collections in the new look (« Style de l'app » = Nouveau; Classique = CollectionGrid in CollectionsScreen.kt and
// the chips in MainActivity): a cinema at night. The categories as chips, then — for films and animated films,
// when « À voir » has something — « Ce soir »: the pick of the day from that list as a large poster (« Autre chose »
// moves to the next pick, as the widget's ↻), and the following picks under « À voir ensuite ». Then the works as
// shelves, one per tier, scrolling sideways. A tap on a work opens its fiche (the same page as Classique); « + »
// next to the title adds a work (in the layout, never over the covers).

@Composable
fun CollectionsNew(
    db: AkashicDatabase,
    categories: List<Pair<String, Int>>,
    category: Int,
    openWork: Int? = null, // a work opened from a search hit or a link
    onCategory: (Int) -> Unit,
) {
    val scope = rememberCoroutineScope()
<<<<<<< HEAD
    var open by rememberSaveable { mutableStateOf<Int?>(null) }
    // A fiche asked from outside (CollectionsLink: « Rechercher » → a work or one of its observations).
    var focusObservation by remember { mutableStateOf<Int?>(null) }
    LaunchedEffect(Unit) { CollectionsLink.take()?.let { open = it.artworkId; focusObservation = it.observationId } }
=======
    var open by rememberSaveable { mutableStateOf(openWork) }
>>>>>>> feat/shell-review
    var works by remember { mutableStateOf<List<Artwork>>(emptyList()) }
    var watch by remember { mutableStateOf<List<WatchlistItem>>(emptyList()) }
    // The phone's shift of the day, shared with the widget's ↻ (FilmPickShift): « Autre chose » here moves both.
    val appContext = LocalContext.current.applicationContext
    var shift by remember { mutableStateOf(FilmPickShift.get(appContext)) }
    var version by remember { mutableStateOf(0) }
    var fresh by remember { mutableStateOf<Int?>(null) }
    var watched by remember { mutableStateOf<WatchlistItem?>(null) } // « Vu ✓ » on « Ce soir »: asking its tier
    val filters = remember { mutableStateMapOf<Int, String>() }
    var menuFor by remember { mutableStateOf<Int?>(null) } // the work whose long-press tier menu is open
    DropUntouchedOnLeave(db) { fresh }
    LaunchedEffect(version, open, category) {
        if (open != null) return@LaunchedEffect
        if (category == WATCHLIST_TAB) return@LaunchedEffect
        fresh?.let { dropIfUntouched(db, it); fresh = null }
        shift = FilmPickShift.get(appContext) // the widget's ↻ may have moved it meanwhile
        withContext(Dispatchers.IO) {
            works = db.artworkDao().getAll().filter { it.Category == category }
            // « À voir » holds films (0) and animated films (1), the same ordinals as these two categories.
            watch = if (category <= 1) runCatching { db.watchlistItemDao().getAll() }.getOrDefault(emptyList()).filter { it.Category == category } else emptyList()
        }
    }

    WatchedFlow(db, watched, onDismiss = { watched = null }, onChanged = { version++ }, onOpenWork = { open = it })
    open?.let { id -> ArtworkPage(db, id, autoCover = id == fresh, focusObservation = focusObservation, onBack = { open = null; focusObservation = null; version++ }); return }

    // « + Œuvre » / the « + » of a shelf: the title (and tier) first, in a small dialog; then the fiche.
    var adding by remember { mutableStateOf<Int?>(null) } // the tier to add into
    fun add(tier: Int = 2) { adding = tier }
    adding?.let { tier ->
        AddWorkDialog(categories.firstOrNull { it.second == category }?.first ?: "Collections", tier, onDismiss = { adding = null }) { title, t ->
            adding = null
            scope.launch {
                val id = addWork(db, category, title, t)
                fresh = id
                open = id
            }
        }
    }

    ProvideSectionStyle(CollectionsStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        val chips: @Composable () -> Unit = {
            val chipRow = rememberChipRowState()
            Row(
                Modifier.fillMaxWidth().chipRowScroll(chipRow).padding(horizontal = g * 2, vertical = g),
                horizontalArrangement = Arrangement.spacedBy(g),
            ) {
                categories.forEach { (label, ord) -> PillChip(label, selected = ord == category, modifier = Modifier.keepInView(chipRow, ord == category), onClick = { onCategory(ord) }) }
            }
        }
        if (category == WATCHLIST_TAB) {
            Column(Modifier.fillMaxSize().background(s.page)) {
                chips()
                SectionTitle("À voir", Modifier.padding(start = s.pageInsetStart, end = s.base.gutter, top = s.base.titleTop, bottom = g * 2))
                WatchlistScreen(db, onOpenWork = { open = it })
            }
            return@ProvideSectionStyle
        }
        val filter = filters[category].orEmpty()
        val shown = filterByTitle(works, filter)
        val tonight = TonightPick.pick(watch, shift = shift)
        LazyColumn(Modifier.fillMaxSize().background(s.page), contentPadding = PaddingValues(bottom = g * 3)) {
            item(key = "chips") { chips() }
            item(key = "title") {
                Row(
                    Modifier.fillMaxWidth().padding(start = s.pageInsetStart, end = s.base.gutter - g, top = s.base.titleTop, bottom = g),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    SectionTitle(if (tonight != null) "Ce soir" else categories.firstOrNull { it.second == category }?.first ?: "Collections", Modifier.weight(1f))
                    PillButton("+ Œuvre", { add() }, primary = false)
                }
            }
            if (tonight != null) {
                item(key = "tonight") { Tonight(tonight, onOther = if (watch.size > 1) ({ shift = FilmPickShift.next(appContext); com.akashicrecords.journaux.AppScope.launch { com.akashicrecords.widgets.Widgets.refreshWatchlist(appContext) } }) else null, onWatched = { watched = tonight }) }
                val next = (1..3).mapNotNull { TonightPick.pick(watch, shift = shift + it) }.distinct().filter { it != tonight }
                if (next.isNotEmpty()) {
                    item(key = "next") {
                        Kicker("À voir ensuite", Modifier.padding(start = s.pageInsetStart, top = g * 2.5f, bottom = g), color = s.inkFaint)
                        Row(Modifier.padding(horizontal = s.pageInsetStart), horizontalArrangement = Arrangement.spacedBy(g * 1.25f)) {
                            next.forEach { w -> Poster(w.CoverImagePath, w.Title, Modifier.width(90.dp)) }
                        }
                    }
                }
            }
            if (works.isNotEmpty()) {
                // The title filter of this category (each keeps its own while Collections is open), in the layout.
                item(key = "filter") {
                    TokenTextField(
                        filter, { filters[category] = it },
                        Modifier.fillMaxWidth().padding(start = s.pageInsetStart, end = s.base.gutter, top = g * 2),
                        placeholder = "Filtrer par titre", singleLine = true,
                    )
                }
            }
            if (works.isEmpty()) {
                item(key = "empty") {
                    Text(
                        "Rien dans cette catégorie. Touche « + Œuvre » pour en ajouter une.",
                        style = s.bodyText(s.inkMuted),
                        modifier = Modifier.padding(horizontal = s.pageInsetStart, vertical = g * 2),
                    )
                }
            }
            TIER_NAMES.forEachIndexed { tier, name ->
                // Every tier is shown, empty ones too (as on the PC), each with a « + » at its end to add straight into it.
                val inTier = shown.filter { it.Tier == tier }.sortedByFrench { it.Title }
                item(key = "tier$tier") {
                    Row(Modifier.padding(start = s.pageInsetStart, top = g * 3, bottom = g), verticalAlignment = Alignment.Bottom) {
                        Text(if (name == "D") "D Nostalgie" else name, style = s.displayText(s.base.headingSize * 1.2f, color = CollectionsTierColors.getOrElse(tier) { s.accent }))
                        Spacer(Modifier.width(g * 1.25f))
                        Text(
                            when (inTier.size) { 0 -> "vide"; 1 -> "1 œuvre"; else -> "${inTier.size} œuvres" },
                            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkFaint),
                            modifier = Modifier.padding(bottom = 3.dp),
                        )
                    }
                    // A fresh row when the works arrive (or the category changes): otherwise the row keeps the « + » it first
                    // showed in view and opens scrolled to its end.
                    androidx.compose.runtime.key(category, inTier.isEmpty()) {
                        LazyRow(contentPadding = PaddingValues(horizontal = s.pageInsetStart), horizontalArrangement = Arrangement.spacedBy(g * 1.5f)) {
                            items(inTier, key = { it.Id }) { w ->
                                // A tap opens the fiche; a long press changes the tier without opening it.
                                Box {
                                    Column(Modifier.width(104.dp).combinedClickable(onClick = { open = w.Id }, onLongClick = { menuFor = w.Id }, onLongClickLabel = "Changer le tier")) {
                                        Poster(w.CoverImagePath, w.Title, Modifier.fillMaxWidth())
                                        Text(
                                            w.Title,
                                            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkSoft),
                                            maxLines = 1, overflow = TextOverflow.Ellipsis,
                                            modifier = Modifier.padding(top = g * 0.75f),
                                        )
                                    }
                                    TierMenu(menuFor == w.Id, w.Tier, onDismiss = { menuFor = null }) { t ->
                                        scope.launch { setWorkTier(db, w, t); version++ }
                                    }
                                }
                            }
                            item(key = "add$tier") { AddTile(name) { add(tier) } }
                        }
                    }
                }
            }
        }
    }
}

/** A cover at 2:3, or the title on a card when there is none (or its file is not on this phone). */
@Composable
private fun Poster(path: String?, title: String, modifier: Modifier) {
    val s = LocalSectionStyle.current
    val context = LocalContext.current
    val hasCover = remember(path) { MediaFiles.resolve(context, path)?.let { com.akashicrecords.slot.DataFiles.exists(it) } == true }
    Box(modifier.aspectRatio(2f / 3f).clip(s.photoShape).background(s.card), contentAlignment = Alignment.Center) {
        if (hasCover) LocalImage(path, Modifier.fillMaxSize(), maxSide = 400)
        else Text(
            title,
            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted, textAlign = TextAlign.Center),
            maxLines = 5, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(s.base.grid),
        )
    }
}

/** « Ce soir »: the pick as a large poster, its title over the darkened foot; « Vu ✓ » and « Autre chose » under it. */
@Composable
private fun Tonight(item: WatchlistItem, onOther: (() -> Unit)?, onWatched: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val context = LocalContext.current
    val hasCover = remember(item.CoverImagePath) { MediaFiles.resolve(context, item.CoverImagePath)?.let { com.akashicrecords.slot.DataFiles.exists(it) } == true }
    Column(Modifier.padding(horizontal = s.pageInsetStart)) {
        Box(
            Modifier.fillMaxWidth().aspectRatio(if (hasCover) 2f / 3f else 16f / 9f).clip(s.cardShape).background(s.card),
            contentAlignment = Alignment.BottomStart,
        ) {
            if (hasCover) LocalImage(item.CoverImagePath, Modifier.fillMaxSize(), maxSide = 1200)
            Box(Modifier.matchParentSize().background(Brush.verticalGradient(0.45f to Color.Transparent, 1f to CollectionsScrim)))
            Column(Modifier.padding(g * 2.25f)) {
                Text(item.Title, style = s.displayText(s.base.titleSize * 1.2f, color = s.onPhoto), maxLines = 3, overflow = TextOverflow.Ellipsis)
                Text(
                    "Dans ta liste « À voir »",
                    style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.onPhoto.copy(alpha = 0.8f)),
                    modifier = Modifier.padding(top = g * 0.75f),
                )
            }
        }
        Spacer(Modifier.height(g * 2))
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(g)) {
            PillButton("Vu ✓", onWatched, Modifier.weight(1f))
            if (onOther != null) PillButton("Autre chose", onOther, Modifier.weight(1f), primary = false)
        }
    }
}

/** The « + » at the end of a shelf: a poster-sized tile that adds a work straight into that tier. */
@Composable
private fun AddTile(tier: String, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    Column(Modifier.width(104.dp).clickable(onClick = onClick)) {
        Box(
            Modifier.fillMaxWidth().aspectRatio(2f / 3f).clip(s.photoShape).background(s.pageAlt).styleOutline(s, s.photoShape),
            contentAlignment = Alignment.Center,
        ) {
            Text("+", style = s.displayText(s.base.titleSize, color = s.inkMuted))
        }
        Text(
            "Ajouter en $tier",
            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
            maxLines = 1, overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(top = s.base.grid * 0.75f),
        )
    }
}
