package com.akashicrecords.journaux

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Search
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.JournalEntry
import com.akashicrecords.data.JournalPhoto
import com.akashicrecords.calendar.MONTH_TITLE
import com.akashicrecords.media.LocalImage
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.style.bodyText
import com.akashicrecords.style.cardShape
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.time.LocalDate
import java.time.YearMonth
import java.time.format.TextStyle
import java.util.Locale

// Desktop "Journal personnel": calendar + one entry page. Opens on today; no row is created
// until something is typed (EnsureSelectedEntryExists); Préc./Suiv. step through the entries
// that actually exist; the calendar tints the days that have one.
// « Style de l'app »: Nouveau = PersonalJournalNew.kt, Classique = the screens below.
@Composable
internal fun PersonalJournal(db: AkashicDatabase, startDate: LocalDate? = null) {
    if (com.akashicrecords.style.isNewLook()) PersonalJournalNew(db, startDate) else PersonalJournalClassic(db, startDate)
}

@Composable
private fun PersonalJournalClassic(db: AkashicDatabase, startDate: LocalDate? = null) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var entries by remember { mutableStateOf<List<JournalEntry>>(emptyList()) }
    // Kept across a rotation (LocalDate / YearMonth are Serializable): the day shown stays, not back to today.
    var date by androidx.compose.runtime.saveable.rememberSaveable(startDate) { mutableStateOf(startDate ?: LocalDate.now()) }
    var month by androidx.compose.runtime.saveable.rememberSaveable(startDate) { mutableStateOf(YearMonth.from(startDate ?: LocalDate.now())) }
    var showCalendar by remember { mutableStateOf(false) }
    var intake by remember { mutableStateOf(false) }
    var intakeDone by remember { mutableStateOf(0) }
    val search = rememberJournalSearch()

    suspend fun reload() {
        entries = withContext(Dispatchers.IO) { db.journalEntryDao().getAll() }
    }
    // The page is built from a fresh read of the database: on every date change and after an intake ([page] = the
    // day and intake it was read for; until then the old page stays or nothing shows). A sync only reads the list
    // again (arrows, calendar): the open page refreshes itself in place from the database (EntryEditor.refreshFromDb),
    // never from this list, so what is being typed is neither reverted nor saved over with an older copy.
    var page by remember { mutableStateOf<Pair<LocalDate, Int>?>(null) }
    val synced by com.akashicrecords.sync.SyncService.dataVersion.collectAsState()
    LaunchedEffect(date, intakeDone) {
        awaitPendingWrites()
        reload()
        page = date to intakeDone
    }
    LaunchedEffect(synced) { awaitPendingWrites(); reload() }
    // The search reads every entry: again when it opens, after the page left has saved its last keystrokes.
    LaunchedEffect(search.open) { if (search.open) { awaitPendingWrites(); reload() } }
    if (intake) {
        com.akashicrecords.slot.IntakePicker(com.akashicrecords.slot.IntakeKind.Entries) { moved -> intake = false; if (moved > 0) { page = null; intakeDone++ } }
        return
    }

    val byDate = entriesByDay(entries)
    val tagsInUse = remember(entries) { JournalSearch.tagsInUse(entries.sortedByDescending { it.EntryDate }.map { it.Tags }) }
    val datesWithEntries = byDate.keys.sorted()
    val prev = datesWithEntries.lastOrNull { it < date }
    val next = datesWithEntries.firstOrNull { it > date }

    fun go(d: LocalDate) {
        date = d
        month = YearMonth.from(d)
    }

    Column(Modifier.fillMaxSize()) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            TextButton(onClick = { prev?.let(::go) }, enabled = prev != null) { Text("‹") }
            // One row: tapping the date opens/closes the month picker (▾/▴), "Auj." jumps back.
            Text(
                frenchDate(date) + if (showCalendar) "  ▴" else "  ▾",
                fontWeight = FontWeight.Bold,
                textAlign = TextAlign.Center,
                modifier = Modifier.weight(1f).clickable { showCalendar = !showCalendar }.padding(vertical = 8.dp),
            )
            if (date != LocalDate.now()) TextButton(onClick = { go(LocalDate.now()) }) { Text("Auj.") }
            TextButton(onClick = { next?.let(::go) }, enabled = next != null) { Text("›") }
            // Search in the journal (title, text, tags) and filter by tag: it takes the page's place while open.
            IconToggleButton(checked = search.open, onCheckedChange = { search.open = it }) {
                Icon(
                    Icons.Default.Search,
                    contentDescription = if (search.open) "Fermer la recherche" else "Chercher dans le journal",
                    tint = if (search.open) Palette.Accent else Palette.TextMuted,
                )
            }
            if (com.akashicrecords.slot.ProfileSlot.active) TextButton(onClick = { intake = true }) { Text("Importer…") }
        }
        if (search.open) {
            JournalSearchClassic(entries, search) { go(it); search.open = false }
            return@Column
        }
        if (showCalendar) {
            MonthCalendar(month, date, byDate.keys, onMonth = { month = it }) { go(it); showCalendar = false }
        }

        page?.takeIf { it.first == date }?.let { built -> key(built) {
            EntryPage(
                db, date, byDate[date], onChanged = { scope.launch { reload() } }, context = context, synced = synced,
                tagsInUse = tagsInUse, pastYears = sameDayPastYears(byDate, date), onGo = ::go,
            )
        } }
    }
}

@Composable
private fun EntryPage(
    db: AkashicDatabase,
    date: LocalDate,
    existing: JournalEntry?,
    onChanged: () -> Unit,
    context: android.content.Context,
    synced: Int = 0,
    tagsInUse: List<String> = emptyList(),
    pastYears: List<Pair<Int, JournalEntry>> = emptyList(),
    onGo: (LocalDate) -> Unit = {},
) {
    val scope = rememberCoroutineScope()
    val ed = rememberEntryEditor(db, date, existing, onChanged, context, synced)
    var confirmPhoto by remember { mutableStateOf<JournalPhoto?>(null) }
    var confirmEntry by remember { mutableStateOf(false) }
    var viewing by remember { mutableStateOf<Int?>(null) } // index of the photo opened large

    val pickPhoto = rememberLauncherForActivityResult(ActivityResultContracts.PickMultipleVisualMedia()) { uris ->
        if (uris.isNotEmpty()) scope.launch { ed.addPhotos(uris) }
    }

    // The day's text; sideways it fills the right of the screen from top to bottom, title, tags and photos stay at its left.
    val writing: @Composable (Modifier, Int) -> Unit = { modifier, lines ->
        OutlinedTextField(
            value = ed.text,
            onValueChange = { ed.text = it },
            placeholder = { Text("Écrire la journée…") },
            minLines = lines,
            modifier = modifier,
        )
    }
    val landscape = com.akashicrecords.isLandscape()
    Row(Modifier.fillMaxSize()) {
    Column(
        (if (landscape) Modifier.weight(0.4f) else Modifier.weight(1f)).fillMaxHeight().verticalScroll(rememberScrollState()).padding(horizontal = 12.dp),
    ) {
        Field("Titre", ed.title, { ed.title = it })
        if (!landscape) writing(Modifier.fillMaxWidth().padding(vertical = 3.dp), 10)
        TagsWithSuggestions(ed.tags, { ed.tags = it }, tagsInUse)

        Row(Modifier.horizontalScroll(rememberScrollState()).padding(vertical = 6.dp)) {
            ed.photos.forEachIndexed { i, p ->
                Box(Modifier.padding(end = 6.dp)) {
                    LocalImage(p.ImagePath, Modifier.size(110.dp).clip(RoundedCornerShape(8.dp)).clickable { viewing = i }, maxSide = 400)
                    if (com.akashicrecords.media.Videos.isVideo(p.ImagePath))
                        Text("▶", fontSize = 20.sp, color = androidx.compose.ui.graphics.Color.White.copy(alpha = 0.9f), modifier = Modifier.align(Alignment.Center))
                    Text(
                        "✕",
                        fontSize = 12.sp,
                        modifier = Modifier.align(Alignment.TopEnd).padding(3.dp)
                            .clip(CircleShape).background(Palette.AppBg).clickable { confirmPhoto = p }
                            .padding(horizontal = 6.dp, vertical = 2.dp),
                    )
                }
            }
            OutlinedButton(
                onClick = { pickPhoto.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageAndVideo)) },
                modifier = Modifier.size(110.dp),
                shape = RoundedCornerShape(8.dp),
            ) { Text("+ Photo") }
        }
        ed.entryId?.let { ObservationsBlock(db, "JournalEntry", it) }
        // « Ce jour-là »: this day in every past year that has a page, the most recent first; a tap opens it.
        pastYears.forEach { (years, old) ->
            Text(
                "${yearsAgoLabel(years)} : « ${old.Text.ifBlank { old.Title }.trim().take(160)}${if (old.Text.length > 160) "…" else ""} »",
                fontSize = 13.sp, color = Palette.TextMuted, maxLines = 4,
                modifier = Modifier.fillMaxWidth().padding(vertical = 3.dp).clip(RoundedCornerShape(8.dp)).background(Palette.Surface1)
                    .clickable { onGo(date.minusYears(years.toLong())) }.padding(10.dp),
            )
        }
        if (ed.entryId != null) {
            TextButton(onClick = { confirmEntry = true }) { Text("Supprimer cette entrée", color = Palette.TextMuted) }
        }
        Spacer(Modifier.height(24.dp))
    }
    if (landscape) writing(Modifier.weight(0.6f).fillMaxHeight().padding(end = 12.dp, top = 3.dp, bottom = 12.dp), 3)
    }

    viewing?.let { i -> PhotoViewer(
        ed.photos.map { it.ImagePath }, i, onDismiss = { viewing = null }, table = "JournalPhoto", ids = ed.photos.map { it.Id },
        onChanged = { scope.launch { ed.reloadPhotos() } },
    ) }

    confirmPhoto?.let { p ->
        com.akashicrecords.corbeille.ConfirmToBin("cette photo", onConfirm = { scope.launch { ed.deletePhoto(p) } }, onDismiss = { confirmPhoto = null })
    }
    if (confirmEntry) {
        com.akashicrecords.corbeille.ConfirmToBin("l'entrée du ${frenchDate(date)}", onConfirm = {
            if (ed.entryId != null) scope.launch { ed.deleteEntry() }
        }, onDismiss = { confirmEntry = false })
    }
}

/**
 * The day's entry being edited, shared by the classic and the redesigned page: its fields, its photos, and the
 * writes (auto-save, first-need creation of the row, photos added or removed, deletion).
 */
internal class EntryEditor(
    private val db: AkashicDatabase,
    private val date: LocalDate,
    private val existing: JournalEntry?,
    private val onChanged: () -> Unit,
    private val context: android.content.Context,
) {
    var entryId by mutableStateOf(existing?.Id)
    var title by mutableStateOf(existing?.Title ?: "")
    var text by mutableStateOf(existing?.Text ?: "")
    var tags by mutableStateOf(existing?.Tags ?: "")
    var photos by mutableStateOf<List<JournalPhoto>>(emptyList())
    private val lock = Mutex()
    private var entryDate: String? = existing?.EntryDate
    // What the database holds for this page as far as the page knows: read at opening, then every save.
    private var lastSaved = EntryFields(title, text, tags)

    fun fields() = EntryFields(title, text, tags)

    /**
     * After a sync: reads the day's entry from the database (never the list read before the typing) and takes it only
     * when the page holds nothing unsaved (refreshedFields). Being written, the page keeps its text.
     */
    suspend fun refreshFromDb() {
        val fresh = withContext(Dispatchers.IO) {
            val dao = db.journalEntryDao()
            entryId?.let { dao.getById(it) } ?: pickDayEntry(dao.getAll().filter { datePart(it.EntryDate) == date })
        }
        val inDb = fresh?.let { EntryFields(it.Title, it.Text, it.Tags) } ?: EntryFields("", "", "")
        val adopt = refreshedFields(fields(), lastSaved, inDb)
        if (adopt != null || (fresh != null && entryId == null && fields() == lastSaved)) {
            entryId = fresh?.Id
            entryDate = fresh?.EntryDate
            lastSaved = inDb
            title = inDb.title; text = inDb.text; tags = inDb.tags
        }
        reloadPhotos()
    }

    // Creates the row on first need (typing or adding a photo), never just by browsing.
    // One row per day. Not cancellable: the auto-save calling this is cancelled by the next keystroke, and a
    // cancellation landing during the insert used to leave the row written but its Id unknown here, so the next
    // save inserted a second row for the same day (seen: an entry holding only the title beside the real one).
    // The day's row is also looked up first, so a row this page does not know about is reused, never doubled.
    suspend fun ensureEntry(t: String, x: String, g: String): Int = lock.withLock {
        entryId ?: withContext(NonCancellable + Dispatchers.IO) {
            val dao = db.journalEntryDao()
            pickDayEntry(dao.getAll().filter { datePart(it.EntryDate) == date })?.also { entryDate = it.EntryDate }?.Id
                ?: dao.add(JournalEntry(Title = t, Text = x, EntryDate = dateIso(date), Tags = g)).toInt()
        }.also { entryId = it; onChanged() }
    }

    suspend fun save(t: String, x: String, g: String) {
        val id = entryId
        val value = EntryFields(t, x, g)
        if (id == null) {
            if (t.isBlank() && x.isBlank() && g.isBlank()) return
            val newId = ensureEntry(t, x, g)
            withContext(Dispatchers.IO) {
                db.journalEntryDao().update(JournalEntry(Id = newId, Title = t, Text = x, EntryDate = entryDate ?: dateIso(date), Tags = g))
            }
            lastSaved = value
        } else {
            // Unchanged from the database (e.g. just taken from it after a sync): nothing to write, nothing to send.
            if (value == lastSaved) return
            withContext(Dispatchers.IO) {
                db.journalEntryDao().update(JournalEntry(Id = id, Title = t, Text = x, EntryDate = entryDate ?: dateIso(date), Tags = g))
            }
            lastSaved = value
        }
    }

    suspend fun reloadPhotos() {
        entryId?.let { id -> photos = withContext(Dispatchers.IO) { db.journalPhotoDao().forEntry(id) } }
    }

    /** Several photos chosen at once: added in the order given. */
    suspend fun addPhotos(uris: List<android.net.Uri>) {
        val id = ensureEntry(title, text, tags)
        withContext(Dispatchers.IO) {
            for (uri in uris) {
                val rel = runCatching { MediaFiles.import(context, uri, "photos") }.getOrNull() ?: continue
                db.journalPhotoDao().add(JournalPhoto(EntryId = id, ImagePath = rel))
            }
        }
        photos = withContext(Dispatchers.IO) { db.journalPhotoDao().forEntry(id) }
    }

    // To the Akashic bin (schema v22): the row first, the file only when the bin lets it go (AkashicBin.purge).
    suspend fun deletePhoto(p: JournalPhoto) {
        com.akashicrecords.corbeille.BinUndo.put(db, "JournalPhoto", p.Id) // with « Annuler », as the other deletes
        photos = photos - p
    }

    suspend fun deleteEntry() {
        val id = entryId ?: return
        // To the Akashic bin: its photos and their files stay with it until the bin lets it go (AkashicBin.purge).
        com.akashicrecords.corbeille.BinUndo.put(db, "JournalEntry", id)
        entryId = null
        title = ""; text = ""; tags = ""; photos = emptyList()
        lastSaved = EntryFields("", "", ""); entryDate = null
        onChanged()
    }
}

@Composable
internal fun rememberEntryEditor(
    db: AkashicDatabase, date: LocalDate, existing: JournalEntry?, onChanged: () -> Unit, context: android.content.Context,
    /** SyncService.dataVersion: when it moves, the page reads its entry again from the database (refreshFromDb). */
    synced: Int = 0,
): EntryEditor {
    val latestOnChanged by rememberUpdatedState(onChanged)
    // Keyed by the day only: a sync never rebuilds the editor from an older copy, it refreshes it in place.
    val ed = remember(date) { EntryEditor(db, date, existing, { latestOnChanged() }, context) }
    LaunchedEffect(ed.entryId) { ed.reloadPhotos() }
    val openedAt = remember(date) { synced }
    LaunchedEffect(synced) {
        if (synced == openedAt) return@LaunchedEffect
        awaitPendingWrites()
        ed.refreshFromDb()
    }
    AutoSave(Triple(ed.title, ed.text, ed.tags)) { (t, x, g) -> ed.save(t, x, g) }
    return ed
}

@Composable
private fun MonthCalendar(
    month: YearMonth,
    selected: LocalDate,
    marked: Set<LocalDate>,
    onMonth: (YearMonth) -> Unit,
    onPick: (LocalDate) -> Unit,
) {
    Column(Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 4.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            TextButton(onClick = { onMonth(month.minusMonths(1)) }) { Text("‹") }
            Text(
                month.format(MONTH_TITLE).replaceFirstChar { it.uppercase() },
                textAlign = TextAlign.Center,
                modifier = Modifier.weight(1f),
            )
            TextButton(onClick = { onMonth(month.plusMonths(1)) }) { Text("›") }
        }
        Row {
            listOf("L", "M", "M", "J", "V", "S", "D").forEach {
                Text(it, Modifier.weight(1f), textAlign = TextAlign.Center, fontSize = 11.sp, color = Palette.TextFaint)
            }
        }
        // Monday-first grid; days of adjacent months are left blank (as on the desktop).
        val offset = month.atDay(1).dayOfWeek.value - 1
        val cells = offset + month.lengthOfMonth()
        val today = LocalDate.now()
        for (week in 0 until (cells + 6) / 7) {
            Row {
                for (dow in 0 until 7) {
                    val dayNum = week * 7 + dow - offset + 1
                    Box(Modifier.weight(1f).aspectRatio(1.2f).padding(2.dp), contentAlignment = Alignment.Center) {
                        if (dayNum in 1..month.lengthOfMonth()) {
                            val d = month.atDay(dayNum)
                            val isSel = d == selected
                            Box(
                                Modifier.fillMaxSize()
                                    .clip(RoundedCornerShape(6.dp))
                                    .background(if (d in marked) Palette.AccentSoft else Palette.Surface1)
                                    .then(if (isSel) Modifier.border(BorderStroke(1.5.dp, Palette.Accent), RoundedCornerShape(6.dp)) else Modifier)
                                    .clickable { onPick(d) },
                                contentAlignment = Alignment.Center,
                            ) {
                                Text(
                                    "$dayNum",
                                    fontSize = 13.sp,
                                    fontWeight = if (d == today) FontWeight.Bold else FontWeight.Normal,
                                    color = if (d == today) Palette.Accent else Palette.Text,
                                )
                            }
                        }
                    }
                }
            }
        }
    }
}
/** The three typed fields of a journal page, compared as one value. */
internal data class EntryFields(val title: String, val text: String, val tags: String)

/**
 * What the open page takes after a sync landed: the database's copy of its entry when the page holds nothing unsaved
 * and that copy differs; null = the page stays as it is. Being written (what is on the page differs from what was last
 * read or saved), the page keeps what is typed: it is the newest text and the next auto-save writes it. Never the
 * in-memory list of entries read before the typing (it reverted the page and the next keystroke saved the old text).
 */
internal fun refreshedFields(onPage: EntryFields, lastSaved: EntryFields, inDb: EntryFields): EntryFields? =
    if (onPage != lastSaved || inDb == onPage) null else inDb

/**
 * The page's Tags field (both looks) with the tags already used in the journal offered while one is typed
 * (JournalSearch.suggestTags): a tap completes it and puts the cursor at the end, ready for the next one.
 */
@Composable
internal fun TagsWithSuggestions(tags: String, onTags: (String) -> Unit, inUse: List<String>, modifier: Modifier = Modifier) {
    var field by remember { mutableStateOf(androidx.compose.ui.text.input.TextFieldValue(tags, androidx.compose.ui.text.TextRange(tags.length))) }
    if (field.text != tags) field = androidx.compose.ui.text.input.TextFieldValue(tags, androidx.compose.ui.text.TextRange(tags.length))
    val suggestions = remember(tags, inUse) { JournalSearch.suggestTags(tags, inUse) }
    val pick: (String) -> Unit = { t -> onTags(JournalSearch.completeTag(tags, t)) }
    val change: (androidx.compose.ui.text.input.TextFieldValue) -> Unit = { v -> field = v; if (v.text != tags) onTags(v.text) }
    Column(modifier.fillMaxWidth()) {
        if (com.akashicrecords.style.isNewLook()) {
            val s = com.akashicrecords.style.LocalSectionStyle.current
            val g = s.base.grid
            Text(
                "Tags (séparés par des virgules)",
                style = androidx.compose.ui.text.TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, fontWeight = FontWeight.SemiBold, color = s.inkMuted),
                modifier = Modifier.padding(bottom = g / 2),
            )
            androidx.compose.foundation.text.BasicTextField(
                value = field, onValueChange = change, singleLine = true,
                textStyle = s.bodyText(),
                cursorBrush = androidx.compose.ui.graphics.SolidColor(s.accentInk),
                modifier = Modifier.fillMaxWidth(),
                decorationBox = { inner ->
                    Box(
                        Modifier.clip(s.cardShape).background(s.card).padding(horizontal = g * 1.5f, vertical = g * 1.25f).fillMaxWidth()
                            .defaultMinSize(minHeight = s.base.buttonHeight - g * 2.5f),
                        contentAlignment = Alignment.CenterStart,
                    ) {
                        if (field.text.isEmpty()) Text("paisible, pluie…", style = s.bodyText(s.inkFaint), maxLines = 1)
                        inner()
                    }
                },
            )
            if (suggestions.isNotEmpty()) Row(
                Modifier.padding(top = g / 2).horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(g),
            ) { suggestions.forEach { t -> com.akashicrecords.style.PillChip(t, onClick = { pick(t) }) } }
        } else {
            OutlinedTextField(
                value = field, onValueChange = change, singleLine = true,
                label = { Text("Tags (séparés par des virgules)") },
                modifier = Modifier.fillMaxWidth().padding(vertical = 3.dp),
            )
            if (suggestions.isNotEmpty()) Row(Modifier.horizontalScroll(rememberScrollState())) {
                suggestions.forEach { t ->
                    SuggestionChip(onClick = { pick(t) }, label = { Text(t) }, modifier = Modifier.padding(end = 6.dp))
                }
            }
        }
    }
}
