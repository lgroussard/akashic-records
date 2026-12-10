package com.akashicrecords.journaux

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.akashicrecords.calendar.MONTH_TITLE
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.JournalEntry
import com.akashicrecords.data.JournalPhoto
import com.akashicrecords.media.LocalImage
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.LocalDate
import java.time.YearMonth
import java.time.format.DateTimeFormatter
import java.util.Locale

// The personal journal in the new look (« Style de l'app » = Nouveau; Classique = PersonalJournal.kt): a cream,
// ruled page with the day's text as the hero. Same features as the classic page: opens on today, ‹ › step
// through the days that have an entry, the date opens the month (days written are marked), title, text, tags,
// photos (opened large with zoom), observations, delete, « Importer… » in a profile slot. The actions are in a
// bar at the foot of the screen, below the page (never over it). Same writes, through EntryEditor.

private val SHORT_DAY = DateTimeFormatter.ofPattern("EEE d", Locale.FRENCH)
private val SHORT_DAY_MONTH = DateTimeFormatter.ofPattern("EEE d MMM", Locale.FRENCH)
private val DAY_TITLE = DateTimeFormatter.ofPattern("EEEE d MMMM", Locale.FRENCH)

private fun dayTitle(d: LocalDate): String =
    d.format(DAY_TITLE).replaceFirstChar { it.uppercase() } + if (d.year != LocalDate.now().year) " ${d.year}" else ""

private fun shortDay(d: LocalDate, from: LocalDate): String =
    (if (YearMonth.from(d) == YearMonth.from(from)) d.format(SHORT_DAY) else d.format(SHORT_DAY_MONTH)) +
        if (d.year != from.year) " ${d.year}" else ""

@Composable
internal fun PersonalJournalNew(db: AkashicDatabase, startDate: LocalDate? = null) {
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

    ProvideSectionStyle(JournalStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        // Sideways: two panes, the day (date, arrows, calendar, title, photos…) on the left and the writing on the
        // right at full height — instead of one line of text between the header and the bar.
        val landscape = com.akashicrecords.isLandscape()
        val header: @Composable () -> Unit = {
            SectionTitle(
                dayTitle(date),
                Modifier.padding(start = s.pageInsetStart, end = s.base.gutter, top = s.base.titleTop),
                onClick = { showCalendar = !showCalendar },
            )
            Row(
                Modifier.fillMaxWidth().padding(start = s.pageInsetStart - g, end = s.base.gutter - g),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                TextAction(prev?.let { "‹ " + shortDay(it, date) } ?: "‹", { prev?.let(::go) }, enabled = prev != null, color = s.inkMuted, size = s.base.chipText)
                Spacer(Modifier.weight(1f))
                if (date != LocalDate.now()) TextAction("Aujourd'hui", { go(LocalDate.now()) }, size = s.base.chipText)
                Spacer(Modifier.weight(1f))
                TextAction(next?.let { shortDay(it, date) + " ›" } ?: "›", { next?.let(::go) }, enabled = next != null, color = s.inkMuted, size = s.base.chipText)
            }
            if (showCalendar) {
                JournalCalendar(month, date, byDate.keys, onMonth = { month = it }) { go(it); showCalendar = false }
            }
        }
        // « Chercher » (in the bar): the journal's search and tags take the page's place, header included.
        if (search.open) {
            Box(Modifier.fillMaxSize().background(s.page)) {
                JournalSearchNew(entries, search) { go(it); search.open = false }
            }
            return@ProvideSectionStyle
        }
        Column(Modifier.fillMaxSize().background(s.page)) {
            if (!landscape) header()
            Box(Modifier.weight(1f)) {
                page?.takeIf { it.first == date }?.let { built -> key(built) {
                    EntryPageNew(
                        db, date, byDate[date],
                        pastYears = sameDayPastYears(byDate, date),
                        tagsInUse = tagsInUse,
                        onSearchTag = { t -> search.query = ""; search.tag = t; search.open = true },
                        onGo = ::go,
                        calendarOpen = showCalendar,
                        onToggleCalendar = { showCalendar = !showCalendar },
                        onSearch = { search.open = true },
                        onImport = if (com.akashicrecords.slot.ProfileSlot.active) ({ intake = true }) else null,
                        onChanged = { scope.launch { reload() } },
                        context = context,
                        sideHeader = if (landscape) header else null,
                        synced = synced,
                    )
                } }
            }
        }
    }
}

@Composable
private fun EntryPageNew(
    db: AkashicDatabase,
    date: LocalDate,
    existing: JournalEntry?,
    pastYears: List<Pair<Int, JournalEntry>>,
    tagsInUse: List<String>,
    onSearchTag: (String) -> Unit,
    onGo: (LocalDate) -> Unit,
    calendarOpen: Boolean,
    onToggleCalendar: () -> Unit,
    onSearch: () -> Unit,
    onImport: (() -> Unit)?,
    onChanged: () -> Unit,
    context: android.content.Context,
    /** Landscape: the day's header, put at the top of the left pane (the writing takes the right one). */
    sideHeader: (@Composable () -> Unit)? = null,
    synced: Int = 0,
) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val scope = rememberCoroutineScope()
    val ed = rememberEntryEditor(db, date, existing, onChanged, context, synced)
    var editingTags by remember { mutableStateOf(false) }
    var confirmPhoto by remember { mutableStateOf<JournalPhoto?>(null) }
    var confirmEntry by remember { mutableStateOf(false) }
    var viewing by rememberSaveable { mutableStateOf<Int?>(null) } // index of the photo opened large

    val pickPhoto = rememberLauncherForActivityResult(ActivityResultContracts.PickMultipleVisualMedia()) { uris ->
        if (uris.isNotEmpty()) scope.launch { ed.addPhotos(uris) }
    }
    val small = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.inkFaint)

    val bar: @Composable () -> Unit = {
        ActionBar {
            BarItem("Photo", { pickPhoto.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageAndVideo)) })
            BarItem("Tags", { editingTags = !editingTags }, active = editingTags)
            BarItem("Calendrier", onToggleCalendar, active = calendarOpen)
            BarItem("Chercher", onSearch)
            if (onImport != null) BarItem("Importer…", onImport)
        }
    }
    val top: @Composable ColumnScope.() -> Unit = {
        val tags = ed.tags.split(',').map { it.trim() }.filter { it.isNotEmpty() }
        if (tags.isNotEmpty() && !editingTags) {
            Row(
                Modifier.padding(top = g / 2).horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(g),
            ) { tags.forEach { t -> PillChip(t, onClick = { onSearchTag(t) }) } } // a tap: the pages with this tag; « Tags » edits them
        }
        if (editingTags) {
            TagsWithSuggestions(ed.tags, { ed.tags = it }, tagsInUse, Modifier.padding(top = g / 2))
        }
        Spacer(Modifier.height(g * 1.5f))
        TokenTextField(
            ed.title, { ed.title = it },
            placeholder = "Un titre pour la journée (facultatif)",
            textStyle = s.displayText(s.base.headingSize),
            singleLine = true,
            filled = false,
        )
    }
    val details: @Composable ColumnScope.() -> Unit = {
        if (ed.photos.isNotEmpty()) {
            Spacer(Modifier.height(g * 2))
            Row(Modifier.horizontalScroll(rememberScrollState()).padding(vertical = g), horizontalArrangement = Arrangement.spacedBy(g * 1.5f)) {
                ed.photos.forEachIndexed { i, p ->
                    Column(horizontalAlignment = Alignment.CenterHorizontally) {
                        val shape = RoundedCornerShape(g / 2)
                        Box(
                            Modifier.rotate(if (i % 2 == 0) -2f else 1.5f)
                                .size(width = g * 15, height = g * 11.25f)
                                .shadow(s.base.cardShadow * 2, shape)
                                .clip(shape)
                                .background(s.pageAlt)
                                .clickable { viewing = i },
                        ) {
                            LocalImage(p.ImagePath, Modifier.fillMaxSize(), maxSide = 400)
                            if (com.akashicrecords.media.Videos.isVideo(p.ImagePath))
                                Text("▶", style = s.displayText(s.base.headingSize, color = s.onPhoto), modifier = Modifier.align(Alignment.Center))
                        }
                        TextAction("Retirer", { confirmPhoto = p }, color = s.inkFaint, size = s.base.smallSize)
                    }
                }
            }
            Text(if (ed.photos.size == 1) "1 photo" else "${ed.photos.size} photos", style = small)
        }
        ed.entryId?.let { StyledObservations(rememberObservations(db, "JournalEntry", it)) }
        // « Ce jour-là »: this day in every past year that has a page, the most recent first; a tap opens it.
        pastYears.forEachIndexed { i, (years, old) ->
            Spacer(Modifier.height(if (i == 0) g * 3 else g))
            StyleCard(Modifier.clickable { onGo(date.minusYears(years.toLong())) }) {
                Text(
                    "${yearsAgoLabel(years)} : « ${old.Text.ifBlank { old.Title }.trim().take(160)}${if (old.Text.length > 160) "…" else ""} »",
                    style = s.displayText(s.base.bodySize, italic = true, color = s.inkMuted).copy(lineHeight = s.base.bodyLineHeight),
                    maxLines = 4,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
        if (ed.entryId != null) {
            Spacer(Modifier.height(g * 2))
            TextAction("Supprimer cette entrée", { confirmEntry = true }, Modifier.offset(x = -g), color = s.inkFaint, size = s.base.smallSize)
        }
        Spacer(Modifier.height(g * 2))
    }

    if (sideHeader != null) {
        Row(Modifier.fillMaxSize()) {
            Column(Modifier.fillMaxHeight().fillMaxWidth(0.4f)) {
                Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(end = g)) {
                    sideHeader()
                    Column(Modifier.padding(start = s.pageInsetStart, end = g)) { top(); details() }
                }
                bar()
            }
            Column(Modifier.weight(1f).fillMaxHeight().verticalScroll(rememberScrollState()).padding(start = g * 2, end = s.base.gutter, top = s.base.titleTop)) {
                RuledWriting(ed.text) { ed.text = it }
            }
        }
    } else {
        Column(Modifier.fillMaxSize()) {
            Column(
                Modifier.weight(1f).verticalScroll(rememberScrollState())
                    .padding(start = s.pageInsetStart, end = s.base.gutter),
            ) {
                top()
                Spacer(Modifier.height(g))
                RuledWriting(ed.text) { ed.text = it }
                details()
            }
            bar()
        }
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

/** The day's text on ruled lines: one rule under every line of text, and on down the empty page. */
@Composable
private fun RuledWriting(value: String, onChange: (String) -> Unit) {
    val s = LocalSectionStyle.current
    var layout by remember { mutableStateOf<TextLayoutResult?>(null) }
    val style = s.displayText(s.writingSize, color = s.inkSoft).copy(lineHeight = s.writingLineHeight)
    BasicTextField(
        value = value,
        onValueChange = onChange,
        textStyle = style,
        minLines = 12,
        cursorBrush = SolidColor(s.accentInk),
        keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences),
        onTextLayout = { layout = it },
        modifier = Modifier.fillMaxWidth().drawBehind {
            val l = layout ?: return@drawBehind
            val step = s.writingLineHeight.toPx()
            val stroke = 1.dp.toPx()
            var y = 0f
            for (i in 0 until l.lineCount) {
                y = l.getLineBottom(i)
                drawLine(s.rule, Offset(0f, y), Offset(size.width, y), stroke)
            }
            y += step
            while (y <= size.height) {
                drawLine(s.rule, Offset(0f, y), Offset(size.width, y), stroke)
                y += step
            }
        },
        decorationBox = { inner ->
            Box {
                if (value.isEmpty()) Text("Écrire la journée…", style = style.copy(color = s.inkFaint))
                inner()
            }
        },
    )
}

@Composable
private fun JournalCalendar(
    month: YearMonth,
    selected: LocalDate,
    marked: Set<LocalDate>,
    onMonth: (YearMonth) -> Unit,
    onPick: (LocalDate) -> Unit,
) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val today = LocalDate.now()
    StyleCard(Modifier.padding(start = s.base.gutter, end = s.base.gutter, bottom = g)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            TextAction("‹", { onMonth(month.minusMonths(1)) }, color = s.inkMuted)
            Text(
                month.format(MONTH_TITLE).replaceFirstChar { it.uppercase() },
                style = s.displayText(s.base.headingSize).copy(textAlign = TextAlign.Center),
                modifier = Modifier.weight(1f),
            )
            TextAction("›", { onMonth(month.plusMonths(1)) }, color = s.inkMuted)
        }
        Row(Modifier.padding(top = g / 2)) {
            listOf("L", "M", "M", "J", "V", "S", "D").forEach {
                Text(it, Modifier.weight(1f), style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkFaint, textAlign = TextAlign.Center))
            }
        }
        // Monday-first grid; days of adjacent months are left blank (as on the desktop).
        val offset = month.atDay(1).dayOfWeek.value - 1
        val cells = offset + month.lengthOfMonth()
        for (week in 0 until (cells + 6) / 7) {
            Row {
                for (dow in 0 until 7) {
                    val dayNum = week * 7 + dow - offset + 1
                    Box(Modifier.weight(1f).height(g * 5).padding(g / 4), contentAlignment = Alignment.Center) {
                        if (dayNum in 1..month.lengthOfMonth()) {
                            val d = month.atDay(dayNum)
                            val isSel = d == selected
                            Column(
                                Modifier.fillMaxSize().clip(RoundedCornerShape(g * 0.75f))
                                    .background(if (isSel) s.accent else s.card)
                                    .clickable { onPick(d) },
                                horizontalAlignment = Alignment.CenterHorizontally,
                                verticalArrangement = Arrangement.Center,
                            ) {
                                Text(
                                    "$dayNum",
                                    style = TextStyle(
                                        fontFamily = s.base.body, fontSize = s.base.chipText,
                                        fontWeight = if (d == today) FontWeight.Bold else FontWeight.Normal,
                                        color = when { isSel -> s.onAccent; d == today -> s.accentInk; else -> s.ink },
                                    ),
                                )
                                Box(
                                    Modifier.padding(top = g / 4).size(g * 0.6f).clip(CircleShape)
                                        .background(if (d in marked) s.mark else s.card.copy(alpha = 0f)),
                                )
                            }
                        }
                    }
                }
            }
        }
        val written = marked.count { YearMonth.from(it) == month }
        var streak = 0
        var day = if (today in marked) today else today.minusDays(1)
        while (day in marked) { streak++; day = day.minusDays(1) }
        val summary = listOfNotNull(
            if (written == 1) "1 page écrite ce mois" else "$written pages écrites ce mois",
            streak.takeIf { it >= 2 }?.let { "série de $it jours" },
        ).joinToString(" · ")
        Text(summary, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.inkMuted), modifier = Modifier.padding(top = g))
    }
}
