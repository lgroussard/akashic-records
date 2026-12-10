package com.akashicrecords.collections

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.room.withTransaction
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Artwork
import com.akashicrecords.data.WishItem
import com.akashicrecords.data.WishLists
import com.akashicrecords.journaux.AppScope
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.media.LocalImage
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.sortedByFrench
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.LocalDate

// ---- Collections' other « Envies »: À lire, À jouer, À acheter (WishItem, data/Wishes.kt), as the PC's tabs. ----

/** The chips of the three lists, after « À voir » (-1): negative ordinals, not Artwork categories. */
internal val WISH_TABS: List<Pair<Int, String>> = listOf(-2 to WishLists.READ, -3 to WishLists.PLAY, -4 to WishLists.BUY)

internal fun wishListOfTab(ord: Int): String? = WISH_TABS.firstOrNull { it.first == ord }?.second

internal fun wishTabOf(list: String): Int = WISH_TABS.firstOrNull { it.second == list }?.first ?: -2

/** The module / saved-tab key of a list tab (as the PC's Tags: ToRead, ToPlay, ToBuy). */
fun wishTabKey(ord: Int): String? = when (wishListOfTab(ord)) {
    WishLists.READ -> "ToRead"; WishLists.PLAY -> "ToPlay"; WishLists.BUY -> "ToBuy"; else -> null
}

fun wishTabOfKey(key: String): Int? = when (key) { "ToRead" -> -2; "ToPlay" -> -3; "ToBuy" -> -4; else -> null }

/** The chips of the « Envies » for the Collections strip (label, ordinal). */
fun wishTabChips(): List<Pair<String, Int>> = WISH_TABS.map { (ord, list) -> WishLists.label(list) to ord }

/** Where a cover is looked up for a kind: books and BD as books, manga as anime/manga, video games as games. */
internal fun wishCoverCategory(kind: String): Int = when (kind) {
    WishLists.LIVRE, WishLists.BD, WishLists.ARTBOOK -> 3
    WishLists.MANGA -> 2
    WishLists.JEU_VIDEO -> 4
    else -> -1
}

/** « Autre chose » for a list: one shift per phone, list and day (not synced), like the films' FilmPickShift. */
object WishPickShift {
    private fun prefs(context: android.content.Context) =
        context.applicationContext.getSharedPreferences("akashic_config", android.content.Context.MODE_PRIVATE)

    fun get(context: android.content.Context, list: String): Int {
        val p = prefs(context)
        return FilmPickShift.shiftFor(p.getString("WishPickShiftDay.$list", null), p.getInt("WishPickShift.$list", 0), LocalDate.now().toString())
    }

    fun next(context: android.content.Context, list: String): Int {
        val shift = get(context, list) + 1
        prefs(context).edit().putInt("WishPickShift.$list", shift).putString("WishPickShiftDay.$list", LocalDate.now().toString()).apply()
        return shift
    }
}

/** The work « Lu ✓ » / « Joué ✓ » makes: same title, the list's ranked category, the tier chosen, the SAME cover file. */
internal fun wishArtwork(w: WishItem, category: Int, tier: Int, now: String): Artwork =
    Artwork(Title = w.Title, Category = category, Tier = tier, CreatedAt = now, CoverImagePath = w.CoverImagePath, WatchPriority = 0)

/**
 * In one transaction: the wish row removed for good (not binned: the purge would take the cover), the work added.
 * Returns the work's id, or null when the wish is no longer there (already filed or removed on another device): then
 * nothing is added (no second work).
 */
internal suspend fun markWishDone(db: AkashicDatabase, w: WishItem, category: Int, tier: Int): Int? = withContext(Dispatchers.IO) {
    db.withTransaction {
        if (db.wishItemDao().getById(w.Id) == null) return@withTransaction null
        db.wishItemDao().remove(w.Id)
        db.artworkDao().add(wishArtwork(w, category, tier, nowIso())).toInt()
    }
}

internal suspend fun unmarkWishDone(db: AkashicDatabase, w: WishItem, artworkId: Int) = withContext(Dispatchers.IO) {
    db.withTransaction {
        db.artworkDao().deleteById(artworkId)
        db.wishItemDao().add(w)
    }
}

private fun listName(category: Int) = when (category) { 2 -> "Anime / manga"; 3 -> "Livres"; 4 -> "Jeux vidéo"; else -> "Collections" }

/**
 * The done action of [item] (null: none): « Lu ✓ » / « Joué ✓ » ask the tier and file it (« Ouvrir » / « Annuler » in
 * the bottom strip); « Acheté ✓ » on a book, a manga or a BD asks whether it goes to « À lire », otherwise (or « Non »)
 * the line goes to the Akashic bin (« Annuler » there too).
 */
@Composable
internal fun WishDoneFlow(db: AkashicDatabase, item: WishItem?, onDismiss: () -> Unit, onChanged: () -> Unit, onOpenWork: (Int) -> Unit) {
    val scope = rememberCoroutineScope()
    val context = LocalContext.current.applicationContext
    val w = item ?: return
    val category = WishLists.doneCategory(w.List, w.Kind)
    if (category != null) {
        WatchedTierDialog(w.Title, onDismiss, verb = WishLists.doneLabel(w.List)) { tier ->
            onDismiss()
            scope.launch {
                val id = markWishDone(db, w, category, tier)
                if (id == null) {
                    android.widget.Toast.makeText(context, "« ${w.Title} » n'est plus dans la liste (déjà rangé ou retiré sur un autre appareil).", android.widget.Toast.LENGTH_LONG).show()
                    onChanged()
                    return@launch
                }
                onChanged()
                com.akashicrecords.corbeille.BinUndo.offer("« ${w.Title} » rangé dans ${listName(category)} (tier ${TIER_LETTERS.getOrElse(tier) { "?" }})", action = "Ouvrir" to { onOpenWork(id) }) {
                    runCatching { unmarkWishDone(db, w, id) }
                    onChanged()
                }
            }
        }
        return
    }
    fun toBin() = scope.launch { com.akashicrecords.corbeille.BinUndo.put(db, "WishItem", w.Id); onChanged() }
    if (!WishLists.offersToRead(w.List, w.Kind)) { LaunchedEffect(w.Id) { onDismiss(); toBin() }; return }
    fun toRead() = scope.launch {
        withContext(Dispatchers.IO) { db.wishItemDao().update(w.copy(List = WishLists.READ, UpdatedAt = nowIso())) }
        onChanged()
        com.akashicrecords.corbeille.BinUndo.offer("« ${w.Title} » passé dans À lire") {
            withContext(Dispatchers.IO) { db.wishItemDao().getById(w.Id)?.let { db.wishItemDao().update(it.copy(List = w.List, UpdatedAt = nowIso())) } }
            onChanged()
        }
    }
    val question = "Acheté ! Le mettre dans « À lire » ?"
    if (isNewLook()) ProvideSectionStyle(CollectionsStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        androidx.compose.ui.window.Dialog(onDismissRequest = onDismiss) {
            Column(Modifier.fillMaxWidth().clip(s.cardShape).background(s.card).padding(g * 2.5f)) {
                Text("« ${w.Title} »", style = s.displayText(s.base.headingSize), maxLines = 3, overflow = TextOverflow.Ellipsis)
                Spacer(Modifier.height(g * 1.5f))
                Text(question, style = s.bodyText(s.inkMuted))
                Spacer(Modifier.height(g * 2))
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End, verticalAlignment = Alignment.CenterVertically) {
                    TextAction("Non, le retirer", { onDismiss(); toBin() }, color = s.inkMuted)
                    Spacer(Modifier.width(g))
                    PillButton("Oui, À lire", { onDismiss(); toRead() })
                }
            }
        }
    } else com.akashicrecords.ClassicMaterial {
        AlertDialog(
            onDismissRequest = onDismiss,
            title = { Text("« ${w.Title} »") },
            text = { Text(question) },
            confirmButton = { TextButton(onClick = { onDismiss(); toRead() }) { Text("Oui, À lire") } },
            dismissButton = { TextButton(onClick = { onDismiss(); toBin() }) { Text("Non, le retirer") } },
        )
    }
}

/**
 * One « Envies » list on the phone, as the PC's tab: add a title (its kind, its priority; the cover is looked up online at
 * once), change the priority (a tap goes round the three), a cover from the phone or online (a tap on it: large, zoomable),
 * the done action, ✕ to the bin. [header] (Nouveau): the hero above the list, given the rows and the done action.
 */
@Composable
internal fun WishesScreen(
    db: AkashicDatabase, list: String, onOpenWork: ((Int) -> Unit)? = null,
    header: (@Composable (items: List<WishItem>, onDone: (WishItem) -> Unit, version: Int) -> Unit)? = null,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var items by remember(list) { mutableStateOf<List<WishItem>>(emptyList()) }
    var version by remember { mutableStateOf(0) }
    // Rows arrived from another device: the list is read again in place (an open fiche reads its own row).
    com.akashicrecords.OnSynced { version++ }
    var title by remember(list) { mutableStateOf("") }
    val kinds = WishLists.kinds(list)
    var kind by remember(list) { mutableStateOf(kinds.first()) }
    var priority by remember(list) { mutableStateOf(2) }
    var removing by remember { mutableStateOf<WishItem?>(null) }
    var coverFor by remember { mutableStateOf<WishItem?>(null) }
    var done by remember { mutableStateOf<WishItem?>(null) }
    var openWork by remember { mutableStateOf<Int?>(null) }
    var looking by remember { mutableStateOf(setOf<Int>()) }
    var viewing by remember { mutableStateOf<WishItem?>(null) }
    var duplicate by remember { mutableStateOf<String?>(null) }
    LaunchedEffect(version, list) {
        items = withContext(Dispatchers.IO) { db.wishItemDao().byList(list) }.sortedByFrench { it.Title }.sortedByDescending { it.Priority }
    }
    fun lookUp(id: Int, t: String, k: String, replace: Boolean) {
        looking = looking + id
        val app = context.applicationContext
        AppScope.launch {
            val path = CoverSearch.findAndStore(app, t, wishCoverCategory(k))
            withContext(Dispatchers.IO) {
                val row = db.wishItemDao().getById(id)
                if (path != null && row != null && (replace || row.CoverImagePath == null)) {
                    db.wishItemDao().update(row.copy(CoverImagePath = path, UpdatedAt = nowIso()))
                    if (row.CoverImagePath != null && row.CoverImagePath != path) MediaFiles.delete(app, row.CoverImagePath)
                } else if (path != null) MediaFiles.delete(app, path)
            }
            withContext(Dispatchers.Main) {
                looking = looking - id
                version++
                if (path == null && replace) android.widget.Toast.makeText(app, "Aucune image trouvée pour « $t ».", android.widget.Toast.LENGTH_LONG).show()
            }
        }
    }
    fun add(force: Boolean = false) {
        val t = title.trim()
        if (t.isEmpty()) return
        if (!force) {
            val key = com.akashicrecords.search.SearchCore.fold(t)
            if (items.any { com.akashicrecords.search.SearchCore.fold(it.Title.trim()) == key }) { duplicate = "« $t » est déjà dans la liste ${WishLists.label(list)}. L'ajouter quand même ?"; return }
        }
        val (k, p) = kind to priority
        title = ""
        scope.launch {
            val now = nowIso()
            val id = withContext(Dispatchers.IO) { db.wishItemDao().add(WishItem(List = list, Title = t, Kind = k, Priority = p, CreatedAt = now, UpdatedAt = now)).toInt() }
            version++
            lookUp(id, t, k, replace = false)
        }
    }
    fun update(item: WishItem) = scope.launch { withContext(Dispatchers.IO) { db.wishItemDao().update(item.copy(UpdatedAt = nowIso())) }; version++ }
    val pickCover = rememberLauncherForActivityResult(ActivityResultContracts.GetContent()) { uri ->
        val item = coverFor
        coverFor = null
        // On the app's scope, on the row as it is now (a priority or title changed meanwhile stays).
        val app = context.applicationContext
        if (uri != null && item != null) AppScope.launch {
            val path = runCatching { MediaFiles.import(app, uri, "covers") }.getOrNull() ?: return@launch
            val row = db.wishItemDao().getById(item.Id)
            if (row == null) { MediaFiles.delete(app, path); return@launch }
            db.wishItemDao().update(row.copy(CoverImagePath = path, UpdatedAt = nowIso()))
            if (row.CoverImagePath != path) MediaFiles.delete(app, row.CoverImagePath)
            withContext(Dispatchers.Main) { version++ }
        }
    }
    viewing?.let { w ->
        PosterViewer(w.Title, w.CoverImagePath, listOf(
            "Choisir une image" to { viewing = null; coverFor = w; pickCover.launch("image/*") },
            "Chercher en ligne" to { viewing = null; lookUp(w.Id, w.Title, w.Kind, replace = true) },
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
    WishDoneFlow(db, done, onDismiss = { done = null }, onChanged = { version++ }, onOpenWork = { id -> if (onOpenWork != null) onOpenWork(id) else openWork = id })
    openWork?.let { id -> ArtworkPage(db, id, onBack = { openWork = null; version++ }); return }

    val noun = when (list) { WishLists.READ -> "à lire"; WishLists.PLAY -> "à jouer"; else -> "à acheter" }
    val count = if (items.size == 1) "1 envie" else "${items.size} envies"
    val empty = "Rien $noun pour l'instant : ajoute un titre ci-dessus."
    val priorities = listOf(2 to "Envie", 3 to "Absolument", 1 to "Un jour")

    if (isNewLook()) ProvideSectionStyle(CollectionsStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = s.pageInsetStart, end = s.base.gutter, bottom = g * 3)) {
            if (header != null) item(key = "header") { Column { header(items, { done = it }, version) } }
            item(key = "add") {
                Column {
                    TokenTextField(title, { title = it }, label = "Ajouter ${WishLists.label(list).lowercase().replaceFirstChar { it.lowercase() }}", placeholder = "Titre", singleLine = true)
                    Spacer(Modifier.height(g))
                    Row(Modifier.horizontalScroll(androidx.compose.foundation.rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(g / 2)) {
                        kinds.forEach { k -> PillChip(WishLists.kindLabel(k), selected = kind == k, onClick = { kind = k }) }
                    }
                    Spacer(Modifier.height(g / 2))
                    Row(horizontalArrangement = Arrangement.spacedBy(g / 2)) {
                        priorities.forEach { (p, label) -> PillChip(label, selected = priority == p, onClick = { priority = p }) }
                    }
                    PillButton("Ajouter", { add() }, Modifier.padding(top = g), enabled = title.isNotBlank())
                    Spacer(Modifier.height(g * 2))
                    Kicker(count, color = s.inkFaint)
                    Spacer(Modifier.height(g))
                }
            }
            if (items.isEmpty()) item(key = "empty") { Text(empty, style = s.bodyText(s.inkMuted)) }
            items(items, key = { it.Id }) { w ->
                Row(Modifier.fillMaxWidth().padding(vertical = g), verticalAlignment = Alignment.CenterVertically) {
                    Box(Modifier.width(56.dp).aspectRatio(2f / 3f).clip(s.photoShape).background(s.card).clickable { viewing = w }, contentAlignment = Alignment.Center) {
                        WishCover(w, looking = w.Id in looking)
                    }
                    Spacer(Modifier.width(g * 1.5f))
                    Column(Modifier.weight(1f)) {
                        Text(w.Title, style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold), maxLines = 2, overflow = TextOverflow.Ellipsis)
                        Text(WishLists.kindLabel(w.Kind), style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted))
                    }
                    PillChip(priorityLabel(w.Priority), selected = w.Priority >= 3, onClick = { update(w.copy(Priority = nextPriority(w.Priority))) })
                    TapTarget({ done = w }) { Text(WishLists.doneLabel(w.List), style = s.bodyText(s.accentInk).copy(fontWeight = FontWeight.SemiBold), maxLines = 1) }
                    TapTarget({ removing = w }) { Text("✕", style = s.bodyText(s.inkMuted)) }
                }
            }
        }
    } else {
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 12.dp, end = 12.dp, bottom = 24.dp)) {
            item(key = "add") {
                Column(Modifier.padding(top = 4.dp)) {
                    OutlinedTextField(title, { title = it }, label = { Text("Ajouter (titre)") }, singleLine = true, modifier = Modifier.fillMaxWidth())
                    Row(Modifier.horizontalScroll(androidx.compose.foundation.rememberScrollState()), verticalAlignment = Alignment.CenterVertically) {
                        kinds.forEach { k -> FilterChip(selected = kind == k, onClick = { kind = k }, label = { Text(WishLists.kindLabel(k)) }, modifier = Modifier.padding(end = 4.dp)) }
                    }
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        priorities.forEach { (p, label) -> FilterChip(selected = priority == p, onClick = { priority = p }, label = { Text(label) }, modifier = Modifier.padding(end = 4.dp)) }
                    }
                    Button(onClick = { add() }, enabled = title.isNotBlank()) { Text("Ajouter") }
                    Text(count.uppercase(), fontSize = 11.sp, fontWeight = FontWeight.Bold, color = Palette.TextFaint, modifier = Modifier.padding(top = 12.dp, bottom = 4.dp))
                }
            }
            if (items.isEmpty()) item(key = "empty") { Text(empty, color = Palette.TextMuted) }
            items(items, key = { it.Id }) { w ->
                Row(Modifier.fillMaxWidth().padding(vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    Box(Modifier.width(52.dp).aspectRatio(2f / 3f).clip(RoundedCornerShape(6.dp)).background(Palette.Surface2).clickable { viewing = w }, contentAlignment = Alignment.Center) {
                        WishCover(w, looking = w.Id in looking)
                    }
                    Spacer(Modifier.width(10.dp))
                    Column(Modifier.weight(1f)) {
                        Text(w.Title, fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
                        Text(WishLists.kindLabel(w.Kind), fontSize = 12.sp, color = Palette.TextMuted)
                    }
                    FilterChip(selected = w.Priority >= 3, onClick = { update(w.copy(Priority = nextPriority(w.Priority))) }, label = { Text(priorityLabel(w.Priority)) })
                    TextButton(onClick = { done = w }) { Text(WishLists.doneLabel(w.List)) }
                    TextButton(onClick = { removing = w }) { Text("✕", color = Palette.TextMuted) }
                }
            }
        }
    }

    removing?.let { w ->
        com.akashicrecords.corbeille.ConfirmToBin("« ${w.Title} » de la liste ${WishLists.label(w.List)}", onConfirm = {
            removing = null
            scope.launch { com.akashicrecords.corbeille.BinUndo.put(db, "WishItem", w.Id); version++ }
        }, onDismiss = { removing = null })
    }
}

/** A wish's cover, « … » while it is looked up, « + image » when there is none (a tap picks one). */
@Composable
private fun WishCover(w: WishItem, looking: Boolean) {
    val muted = if (isNewLook()) LocalSectionStyle.current.inkMuted else Palette.TextMuted
    when {
        w.CoverImagePath != null -> LocalImage(w.CoverImagePath, Modifier.fillMaxSize(), maxSide = 200)
        looking -> Text("…", color = muted, fontSize = 12.sp)
        else -> Text("+ image", color = muted, fontSize = 12.sp, textAlign = TextAlign.Center, lineHeight = 14.sp)
    }
}
