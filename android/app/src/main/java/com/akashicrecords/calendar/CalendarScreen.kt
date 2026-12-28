package com.akashicrecords.calendar

import com.akashicrecords.style.chipRowScroll
import com.akashicrecords.style.keepInView
import com.akashicrecords.style.rememberChipRowState
import android.app.DatePickerDialog
import android.app.TimePickerDialog
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.SwipeInList
import com.akashicrecords.SwipePages
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Birthday
import com.akashicrecords.data.CalendarEvent
import com.akashicrecords.data.CalendarEventLink
import com.akashicrecords.data.Ticket
import com.akashicrecords.tickets.AttachTicketsSheet
import com.akashicrecords.tickets.TicketChip
import com.akashicrecords.tickets.TicketStore
import com.akashicrecords.tickets.TicketViewer
import com.akashicrecords.tickets.rememberTicketPicker
import com.akashicrecords.journaux.dateIso
import com.akashicrecords.journaux.nowIso
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.LocalDate
import java.time.YearMonth
import java.time.temporal.ChronoUnit
import java.time.format.DateTimeFormatter
import java.time.format.TextStyle
import java.util.Locale

// Calendar pager size: 200 years of months, today in the middle.
private const val MONTH_PAGES = 2400
private val DAY_HEADER = DateTimeFormatter.ofPattern("EEEE d MMMM", Locale.FRENCH)
private val SHORT_DAY = DateTimeFormatter.ofPattern("EEE d MMM", Locale.FRENCH)
// "décembre 2026": the format form. TextStyle.FULL_STANDALONE gave an empty name for December.
internal val MONTH_TITLE: DateTimeFormatter = DateTimeFormatter.ofPattern("MMMM yyyy", Locale.FRENCH)

internal sealed interface Editing {
    data class Event(val event: CalendarEvent?, val day: LocalDate, val title: String = "", val hour: Int? = null, val minute: Int? = null) : Editing
    data class Bday(val birthday: Birthday?, val day: LocalDate) : Editing
}

/**
 * The open sheet, kept through a rotation (the activity is made anew): saved as what names it, "E|id|day|hour|minute|title"
 * or "B|id|day" (id -1 = a new one), and opened again from that, the event or birthday read anew from the database.
 * What was typed in the sheet itself is kept by its own fields (rememberSaveable in the editors).
 */
@Composable
internal fun rememberEditing(db: AkashicDatabase): MutableState<Editing?> {
    var saved by rememberSaveable { mutableStateOf<String?>(null) }
    val editing = remember { mutableStateOf<Editing?>(null) }
    LaunchedEffect(Unit) {
        saved?.let { text -> editing.value = withContext(Dispatchers.IO) { runCatching { readEditing(db, text) }.getOrNull() } }
        snapshotFlow { editing.value }.collect { e -> saved = e?.let(::writeEditing) }
    }
    return editing
}

private fun writeEditing(e: Editing): String = when (e) {
    is Editing.Event -> "E|${e.event?.Id ?: -1}|${e.day}|${e.hour ?: ""}|${e.minute ?: ""}|${e.title}"
    is Editing.Bday -> "B|${e.birthday?.Id ?: -1}|${e.day}"
}

private suspend fun readEditing(db: AkashicDatabase, text: String): Editing? {
    val p = text.split('|', limit = 6)
    val id = p[1].toInt()
    val day = LocalDate.parse(p[2])
    return when (p[0]) {
        "E" -> {
            val event = if (id < 0) null else db.calendarEventDao().getAll().firstOrNull { it.Id == id } ?: return null
            Editing.Event(event, day, p[5], p[3].toIntOrNull(), p[4].toIntOrNull())
        }
        "B" -> {
            val birthday = if (id < 0) null else db.birthdayDao().getAll().firstOrNull { it.Id == id } ?: return null
            Editing.Bday(birthday, day)
        }
        else -> null
    }
}

// « Style de l'app »: Nouveau = CalendarNew.kt, Classique = the screen below.
@Composable
fun CalendarSection(
    db: AkashicDatabase,
    openDate: LocalDate? = null,
    onOpenLink: (CalendarEventLink) -> Unit = {},
    onOpenTickets: () -> Unit = {},
) {
    var contacts by rememberSaveable { mutableStateOf(false) } // « Carnet », open again after a rotation
    LaunchedEffect(ContactsLink.wanted) { if (ContactsLink.wanted != null) contacts = true }
    if (com.akashicrecords.style.isNewLook()) CalendarSectionNew(db, openDate, onOpenLink, onOpenTickets, onOpenContacts = { contacts = true })
    else CalendarSectionClassic(db, openDate, onOpenLink, onOpenTickets, onOpenContacts = { contacts = true })
    if (contacts) ContactsScreen(db) { contacts = false }
}

// Desktop CalendarView, phone layout: compact month grid with colored dots, the selected day's
// items under it, then "Prochainement" (next 30 days). + adds an event or a birthday; tapping an
// item edits it. Project deadlines are shown (edited in Organisation on the PC).
@Composable
private fun CalendarSectionClassic(
    db: AkashicDatabase,
    openDate: LocalDate? = null,
    onOpenLink: (CalendarEventLink) -> Unit = {},
    onOpenTickets: () -> Unit = {},
    onOpenContacts: () -> Unit = {},
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var month by remember { mutableStateOf(YearMonth.from(openDate ?: LocalDate.now())) }
    var selected by remember { mutableStateOf(openDate ?: LocalDate.now()) }
    var monthItems by remember { mutableStateOf<List<AgendaItem>>(emptyList()) }
    var upcoming by remember { mutableStateOf<List<AgendaItem>>(emptyList()) }
    var version by remember { mutableStateOf(0) }
    // Rows arrived from another device: the month, the day and « Prochainement » are read again in place (an open
    // editor stays open, its untouched fields follow; EventEditor).
    com.akashicrecords.OnSynced { version++ }
    var editing by rememberEditing(db) // open again after a rotation
    var addMenu by remember { mutableStateOf(false) }
    var remindersPanel by remember { mutableStateOf(false) }
    // Links made on the PC (an event or a birthday → a poem, a recipe, a fiche…), by owner "Event:12" / "Birthday:12".
    var links by remember { mutableStateOf<Map<String, List<CalendarEventLink>>>(emptyMap()) }
    // Billets (phone only): attached to an event, or to a day alone (also when their event is gone after a PC import).
    var tickets by remember { mutableStateOf<List<Ticket>>(emptyList()) }
    var eventIds by remember { mutableStateOf<Set<Int>>(emptySet()) }
    var viewingTickets by remember { mutableStateOf<Pair<List<Ticket>, Int>?>(null) }
    var addingTickets by remember { mutableStateOf<List<TicketStore.Incoming>?>(null) }
    val pickTickets = rememberTicketPicker { addingTickets = it }
    LaunchedEffect(version, TicketStore.changes) {
        withContext(Dispatchers.IO) {
            // An event moved on the PC: its tickets follow (an edit made here already moved them).
            com.akashicrecords.tickets.TicketStore.followEvents(context, db)
            tickets = db.ticketDao().getAll()
            eventIds = db.calendarEventDao().getAll().map { it.Id }.toSet()
        }
    }
    fun ticketsOf(item: AgendaItem) =
        if (item.source == AgendaSource.Event) tickets.filter { it.EventId == item.refId } else emptyList()
    fun showTickets(list: List<Ticket>, day: LocalDate) {
        if (list.isNotEmpty()) viewingTickets = list to list.indexOfFirst { it.Date == day.toString() }.coerceAtLeast(0)
    }

    LaunchedEffect(month, version, TicketStore.changes) {
        monthItems = withContext(Dispatchers.IO) { Agenda.month(db, month) }
        val today = LocalDate.now()
        upcoming = withContext(Dispatchers.IO) { Agenda.range(db, today, today.plusDays(30)) }
        links = withContext(Dispatchers.IO) { db.calendarEventLinkDao().getAll().groupBy { "${it.OwnerType}:${it.OwnerId}" } }
    }
    fun linksOf(item: AgendaItem) = when (item.source) {
        AgendaSource.Event -> links["Event:${item.refId}"]
        AgendaSource.Birthday -> links["Birthday:${item.refId}"]
        AgendaSource.Deadline, AgendaSource.Ticket -> null
    }.orEmpty()

    // Another month (arrows or swipe): the selected day follows, on the same day of the month where it exists,
    // as in Nouveau — otherwise the list under the grid still shows the old month's day.
    fun goToMonth(m: YearMonth) {
        if (m == month) return
        month = m
        selected = m.atDay(selected.dayOfMonth.coerceAtMost(m.lengthOfMonth()))
    }

    fun open(item: AgendaItem) {
        // A ticket's row shows the ticket, among the others of its day.
        if (item.source == AgendaSource.Ticket) {
            val ofDay = tickets.filter { it.Date == item.date.toString() }
            if (ofDay.isNotEmpty()) viewingTickets = ofDay to ofDay.indexOfFirst { it.Id == item.refId }.coerceAtLeast(0)
            return
        }
        scope.launch {
            editing = withContext(Dispatchers.IO) {
                when (item.source) {
                    AgendaSource.Event -> db.calendarEventDao().getAll().firstOrNull { it.Id == item.refId }?.let { Editing.Event(it, item.date) }
                    AgendaSource.Birthday -> db.birthdayDao().getAll().firstOrNull { it.Id == item.refId }?.let { Editing.Bday(it, item.date) }
                    AgendaSource.Deadline, AgendaSource.Ticket -> null
                }
            }
        }
    }

    Box(Modifier.fillMaxSize()) {
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(bottom = 16.dp)) {
            item {
                MonthHeader(month, onPrev = { goToMonth(month.minusMonths(1)) }, onNext = { goToMonth(month.plusMonths(1)) }) {
                    month = YearMonth.now()
                    selected = LocalDate.now()
                }
                // Swipe left/right to change month: the grid follows the finger (SwipePages). Pages are
                // months counted from a fixed origin, ±100 years around it.
                val origin = remember { YearMonth.now() }
                SwipePages(
                    count = MONTH_PAGES,
                    page = MONTH_PAGES / 2 + ChronoUnit.MONTHS.between(origin, month).toInt(),
                    onPageChange = { goToMonth(origin.plusMonths((it - MONTH_PAGES / 2).toLong())) },
                    modifier = SwipeInList,
                ) { p ->
                    val shown = origin.plusMonths((p - MONTH_PAGES / 2).toLong())
                    // Each month loads its own dots, so the neighbour already has them when it slides in.
                    val items by produceState(emptyList<AgendaItem>(), shown, version, TicketStore.changes) {
                        value = withContext(Dispatchers.IO) { Agenda.month(db, shown) }
                    }
                    MonthGrid(shown, selected, items) { selected = it }
                }
                Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(start = 16.dp, top = 6.dp, end = 4.dp)) {
                    Text(
                        selected.format(DAY_HEADER).replaceFirstChar { it.uppercase() },
                        fontWeight = FontWeight.Bold,
                        modifier = Modifier.weight(1f),
                    )
                    // All the tickets, coming up and past.
                    val tight = PaddingValues(horizontal = 8.dp)
                    TextButton(onClick = onOpenContacts, contentPadding = tight) { Text("Carnet", fontSize = 13.sp) }
                    TextButton(onClick = { remindersPanel = true }, contentPadding = tight) { Text("Rappels", fontSize = 13.sp) }
                    TextButton(onClick = onOpenTickets, contentPadding = tight) { Text("🎫 Billets", fontSize = 13.sp) }
                    // « + » in the layout (no floating button over the list): adds on the selected day.
                    Box {
                        IconButton(onClick = { addMenu = true }) {
                            Icon(Icons.Filled.Add, contentDescription = "Ajouter", tint = Palette.Accent)
                        }
                        DropdownMenu(expanded = addMenu, onDismissRequest = { addMenu = false }) {
                            DropdownMenuItem(text = { Text("Événement") }, onClick = { addMenu = false; editing = Editing.Event(null, selected) })
                            DropdownMenuItem(text = { Text("Anniversaire") }, onClick = { addMenu = false; editing = Editing.Bday(null, selected) })
                            DropdownMenuItem(text = { Text("Billet (PDF, image)") }, onClick = { addMenu = false; pickTickets() })
                        }
                    }
                }
                // Tickets of this day that belong to no (remaining) event and have no time (those are rows below).
                val dayTickets = tickets.filter { it.Date == selected.toString() && it.Hour == null && (it.EventId == null || it.EventId !in eventIds) }
                if (dayTickets.isNotEmpty()) {
                    TicketChip(dayTickets.size, Modifier.padding(start = 16.dp, bottom = 4.dp)) { showTickets(dayTickets, selected) }
                }
            }
            val ofDay = monthItems.filter { it.date == selected }
            if (ofDay.isEmpty()) {
                item { Text("Rien ce jour-là.", color = Palette.TextFaint, fontSize = 13.sp, modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp)) }
            }
            items(ofDay, key = { "d:" + it.notificationKey }) { AgendaRow(it, showDate = false, linksOf(it), onOpenLink, ticketsOf(it).size, { showTickets(ticketsOf(it), it.date) }) { open(it) } }

            item {
                Text(
                    "PROCHAINEMENT",
                    fontSize = 11.sp, fontWeight = FontWeight.Bold, color = Palette.TextFaint,
                    modifier = Modifier.padding(start = 16.dp, top = 16.dp, bottom = 2.dp),
                )
            }
            val next = upcoming.filter { !it.isSpanContinuation }
            if (next.isEmpty()) {
                item { Text("Rien dans les 30 prochains jours.", color = Palette.TextFaint, fontSize = 13.sp, modifier = Modifier.padding(horizontal = 16.dp)) }
            }
            items(next, key = { "u:" + it.notificationKey }) { AgendaRow(it, showDate = true, linksOf(it), onOpenLink, ticketsOf(it).size, { showTickets(ticketsOf(it), it.date) }) { open(it) } }
        }
    }

    when (val e = editing) {
        is Editing.Event -> EventEditor(db, e.event, e.day, onDone = { editing = null; version++; Reminders.checkNow(context) })
        is Editing.Bday -> BirthdayEditor(db, e.birthday, e.day, onDone = { editing = null; version++; Reminders.checkNow(context) })
        null -> {}
    }
    viewingTickets?.let { (list, i) -> TicketViewer(db, list, i, onClose = { viewingTickets = null }) }
    if (remindersPanel) RemindersPanel { remindersPanel = false }
    addingTickets?.let { items -> AttachTicketsSheet(db, items, day = selected) { addingTickets = null } }
}

@Composable
private fun MonthHeader(month: YearMonth, onPrev: () -> Unit, onNext: () -> Unit, onToday: () -> Unit) {
    // Month on the left on one line, controls on the right: "Décembre 2026" never wraps (it used
    // to, squeezed by "Auj.", and only "2026" stayed visible).
    Row(Modifier.fillMaxWidth().padding(start = 16.dp, end = 4.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(
            month.format(MONTH_TITLE).replaceFirstChar { it.uppercase() },
            fontWeight = FontWeight.Bold,
            fontSize = 18.sp,
            maxLines = 1,
            softWrap = false,
            modifier = Modifier.weight(1f),
        )
        if (month != YearMonth.now()) TextButton(onClick = onToday) { Text("Auj.") }
        TextButton(onClick = onPrev) { Text("‹", fontSize = 22.sp) }
        TextButton(onClick = onNext) { Text("›", fontSize = 22.sp) }
    }
}

// Monday-first grid; each day shows up to 3 colored dots (one per item). Adjacent months blank.
@Composable
private fun MonthGrid(month: YearMonth, selected: LocalDate, items: List<AgendaItem>, onPick: (LocalDate) -> Unit) {
    val byDay = items.groupBy { it.date }
    val today = LocalDate.now()
    val offset = month.atDay(1).dayOfWeek.value - 1
    val cells = offset + month.lengthOfMonth()
    Column(Modifier.padding(horizontal = 8.dp)) {
        Row {
            listOf("L", "M", "M", "J", "V", "S", "D").forEach {
                Text(it, Modifier.weight(1f), textAlign = TextAlign.Center, fontSize = 11.sp, color = Palette.TextFaint)
            }
        }
        for (week in 0 until (cells + 6) / 7) {
            Row {
                for (dow in 0 until 7) {
                    val n = week * 7 + dow - offset + 1
                    Box(Modifier.weight(1f).height(46.dp).padding(1.5.dp), contentAlignment = Alignment.Center) {
                        if (n in 1..month.lengthOfMonth()) {
                            val d = month.atDay(n)
                            val dayItems = byDay[d].orEmpty()
                            Column(
                                Modifier.fillMaxSize()
                                    .clip(RoundedCornerShape(8.dp))
                                    .background(if (d == selected) Palette.AccentSoft else Palette.Surface1)
                                    .then(if (d == today) Modifier.border(BorderStroke(1.dp, Palette.Accent), RoundedCornerShape(8.dp)) else Modifier)
                                    .clickable { onPick(d) },
                                horizontalAlignment = Alignment.CenterHorizontally,
                                verticalArrangement = Arrangement.Center,
                            ) {
                                Text("$n", fontSize = 13.sp, fontWeight = if (d == today) FontWeight.Bold else FontWeight.Normal)
                                Row(Modifier.height(8.dp), verticalAlignment = Alignment.CenterVertically) {
                                    dayItems.take(3).forEach {
                                        Box(Modifier.padding(horizontal = 1.dp).size(5.dp).clip(CircleShape).background(it.color))
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun AgendaRow(
    item: AgendaItem,
    showDate: Boolean,
    links: List<CalendarEventLink> = emptyList(),
    onOpenLink: (CalendarEventLink) -> Unit = {},
    ticketCount: Int = 0,
    onOpenTickets: () -> Unit = {},
    onClick: () -> Unit,
) {
    Row(
        Modifier.fillMaxWidth().clickable(enabled = item.source != AgendaSource.Deadline, onClick = onClick)
            .padding(horizontal = 16.dp, vertical = 7.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(Modifier.size(10.dp).clip(CircleShape).background(item.color))
        Spacer(Modifier.width(10.dp))
        Column(Modifier.weight(1f)) {
            Text(item.title, maxLines = 1, overflow = TextOverflow.Ellipsis)
            val label = when (item.source) {
                AgendaSource.Birthday -> "Anniversaire"
                AgendaSource.Deadline -> "Échéance"
                AgendaSource.Event -> item.kind?.label ?: ""
                AgendaSource.Ticket -> "🎫 Billet"
            }
            val sub = listOf(label, item.subtitle).filter { it.isNotBlank() }.joinToString(" · ")
            Text(sub, fontSize = 11.sp, color = Palette.TextMuted, maxLines = 1, overflow = TextOverflow.Ellipsis)
            // Items linked on the PC (a poem for a birthday…): a tap opens them in their module.
            links.forEach { link ->
                Text(
                    "↗ " + link.Title.ifBlank { link.Kind },
                    fontSize = 12.sp, color = Palette.Accent, maxLines = 1, overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.padding(top = 3.dp).clip(RoundedCornerShape(6.dp))
                        .clickable { onOpenLink(link) }
                        .background(Palette.Accent.copy(alpha = 0.12f)).padding(horizontal = 6.dp, vertical = 2.dp),
                )
            }
            if (ticketCount > 0) TicketChip(ticketCount, Modifier.padding(top = 3.dp), onClick = onOpenTickets)
        }
        Column(horizontalAlignment = Alignment.End) {
            if (showDate) Text(relativeDay(item.date), fontSize = 12.sp, color = Palette.TextMuted)
            if (item.timeText.isNotEmpty()) Text(item.timeText, fontSize = 12.sp, color = Palette.Text)
        }
    }
}

internal fun relativeDay(d: LocalDate): String {
    val today = LocalDate.now()
    return when (d) {
        today -> "Aujourd'hui"
        today.plusDays(1) -> "Demain"
        else -> d.format(SHORT_DAY)
    }
}

// ---- Editors ----

@Composable
private fun pickDate(initial: LocalDate, onPicked: (LocalDate) -> Unit): () -> Unit {
    val context = LocalContext.current
    return {
        DatePickerDialog(context, { _, y, m, d -> onPicked(LocalDate.of(y, m + 1, d)) }, initial.year, initial.monthValue - 1, initial.dayOfMonth).show()
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun EventEditor(
    db: AkashicDatabase,
    existing: CalendarEvent?,
    day: LocalDate,
    onDone: () -> Unit,
    initialTitle: String = "",
    // A time read from the add field (« ven 19h30 dîner »): the new event starts on it.
    initialHour: Int? = null,
    initialMinute: Int? = null,
    // Closed without saving (swiped down, tapped outside, « Annuler »): gets the title as typed, so a new event's
    // text is not lost.
    onCancel: (title: String) -> Unit = { onDone() },
) = com.akashicrecords.ClassicMaterial {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var title by rememberSaveable { mutableStateOf(existing?.Title ?: initialTitle) }
    // A new event from the add field: « rdv … », « dentiste … » start as a Rendez-vous.
    var kind by rememberSaveable { mutableStateOf(existing?.let { EventKind.of(it.Kind) } ?: QuickAdd.guessKind(initialTitle) ?: EventKind.Sortie) }
    var date by rememberSaveable { mutableStateOf(existing?.let { Agenda.day(it.Date) } ?: day) }
    var endDate by rememberSaveable { mutableStateOf(existing?.let { Agenda.day(it.EndDate) }) }
    var hour by rememberSaveable { mutableStateOf(existing?.StartHour ?: initialHour) }
    var minute by rememberSaveable { mutableStateOf(existing?.StartMinute ?: initialMinute?.takeIf { initialHour != null }) }
    var yearly by rememberSaveable { mutableStateOf(existing?.RecurringYearly ?: false) }
    var location by rememberSaveable { mutableStateOf(existing?.Location ?: "") }
    var notes by rememberSaveable { mutableStateOf(existing?.Notes ?: "") }
    var confirmDelete by remember { mutableStateOf(false) }
    // « Enregistrer » touched twice: one save (a new event is added once).
    var saving by remember { mutableStateOf(false) }

    // The event as the editor last read it. Rows arrive from another device while it is open: it stays open, the fields
    // not touched here take the new values (what was changed here stays); « Enregistrer » writes only what was changed.
    var base by remember { mutableStateOf(existing) }
    if (existing != null) {
        val synced = com.akashicrecords.LocalShownSync.current
        LaunchedEffect(synced) {
            val b = base ?: return@LaunchedEffect
            val fresh = withContext(Dispatchers.IO) { db.calendarEventDao().getAll().firstOrNull { it.Id == existing.Id } } ?: return@LaunchedEffect
            if (fresh == b) return@LaunchedEffect
            title = com.akashicrecords.keepEdit(b.Title, title, fresh.Title)
            kind = com.akashicrecords.keepEdit(EventKind.of(b.Kind), kind, EventKind.of(fresh.Kind))
            date = com.akashicrecords.keepEdit(Agenda.day(b.Date) ?: day, date, Agenda.day(fresh.Date) ?: day)
            endDate = com.akashicrecords.keepEdit(Agenda.day(b.EndDate), endDate, Agenda.day(fresh.EndDate))
            hour = com.akashicrecords.keepEdit(b.StartHour, hour, fresh.StartHour)
            minute = com.akashicrecords.keepEdit(b.StartMinute, minute, fresh.StartMinute)
            yearly = com.akashicrecords.keepEdit(b.RecurringYearly, yearly, fresh.RecurringYearly)
            location = com.akashicrecords.keepEdit(b.Location, location, fresh.Location)
            notes = com.akashicrecords.keepEdit(b.Notes, notes, fresh.Notes)
            base = fresh
        }
    }

    val chooseDate = pickDate(date) { date = it; if (endDate != null && endDate!! < it) endDate = it }
    val chooseEnd = pickDate(endDate ?: date) { endDate = if (it > date) it else null }

    fun save() {
        if (saving) return
        saving = true
        val edited = eventRow(existing?.Id ?: 0, existing?.CreatedAt ?: nowIso(), title, kind, date, endDate, hour, minute, yearly, location, notes)
        val b = base
        scope.launch {
            val gone = withContext(Dispatchers.IO) {
                if (existing == null || b == null) { db.calendarEventDao().add(edited); return@withContext false }
                // Moved to the bin on another device meanwhile: not brought back by this save.
                val current = db.calendarEventDao().getAll().firstOrNull { it.Id == existing.Id } ?: return@withContext true
                val row = mergeEvent(asEdited(b, day), edited, current)
                if (row != current) db.calendarEventDao().update(row)
                // Its tickets move with it (same number of days) and take its new name.
                com.akashicrecords.tickets.TicketStore.followEvents(context, db, Agenda.day(current.Date)?.let { mapOf(existing.Id to com.akashicrecords.tickets.TicketStore.Span.of(it, Agenda.day(current.EndDate))) }.orEmpty())
                false
            }
            if (gone) android.widget.Toast.makeText(context, "Cet événement a été supprimé sur un autre appareil : rien n'a été enregistré.", android.widget.Toast.LENGTH_LONG).show()
            onDone()
        }
    }

    ModalBottomSheet(onDismissRequest = { onCancel(title) }, containerColor = Palette.Surface1) {
        // « Annuler » and « Enregistrer » at the top, in sight with the keyboard open (the fields scroll below).
        Row(Modifier.fillMaxWidth().padding(start = 16.dp, end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(if (existing == null) "Nouvel événement" else "Événement", fontWeight = FontWeight.Bold, fontSize = 17.sp, modifier = Modifier.weight(1f))
            TextButton(onClick = { onCancel(title) }) { Text("Annuler") }
            Button(onClick = ::save, enabled = !saving) { Text("Enregistrer") }
        }
        Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(horizontal = 16.dp).padding(bottom = 24.dp)) {
            OutlinedTextField(title, { title = it }, label = { Text("Titre") }, singleLine = true, modifier = Modifier.fillMaxWidth())
            // A new event whose title names a day or a time (« demain 8h café »): offered, applied on a touch.
            if (existing == null) {
                val understood = remember(title) { QuickAdd.parse(title) }
                if (understood.understood) Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(top = 4.dp)) {
                    Text("Compris : " + QuickAdd.describe(understood), fontSize = 13.sp, color = Palette.TextMuted, modifier = Modifier.weight(1f))
                    TextButton(onClick = {
                        title = understood.title
                        understood.date?.let { date = it; if (endDate != null && endDate!! < it) endDate = null }
                        understood.hour?.let { hour = it; minute = understood.minute ?: 0 }
                    }) { Text("Appliquer") }
                }
            }
            val chipRow = rememberChipRowState()
            Row(Modifier.chipRowScroll(chipRow).padding(vertical = 6.dp)) {
                EventKind.entries.forEach { k ->
                    FilterChip(
                        selected = k == kind,
                        onClick = { kind = k },
                        label = { Text(k.label) },
                        leadingIcon = { Box(Modifier.size(8.dp).clip(CircleShape).background(k.color)) },
                        modifier = Modifier.keepInView(chipRow, k == kind),
                    )
                    Spacer(Modifier.width(4.dp))
                }
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                OutlinedButton(onClick = chooseDate) { Text(date.format(SHORT_DAY)) }
                Spacer(Modifier.width(8.dp))
                OutlinedButton(onClick = chooseEnd) { Text(endDate?.let { "→ " + it.format(SHORT_DAY) } ?: "+ jour de fin") }
                if (endDate != null) TextButton(onClick = { endDate = null }) { Text("✕") }
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text("Toute la journée", modifier = Modifier.weight(1f))
                Switch(checked = hour == null, onCheckedChange = { allDay ->
                    if (allDay) { hour = null; minute = null } else {
                        TimePickerDialog(context, { _, h, m -> hour = h; minute = m }, 20, 0, true).show()
                    }
                })
            }
            if (hour != null) {
                TextButton(onClick = {
                    TimePickerDialog(context, { _, h, m -> hour = h; minute = m }, hour ?: 20, minute ?: 0, true).show()
                }) { Text("À %02d:%02d".format(hour, minute ?: 0)) }
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text("Tous les ans", modifier = Modifier.weight(1f))
                Switch(checked = yearly, onCheckedChange = { yearly = it })
            }
            OutlinedTextField(location, { location = it }, label = { Text("Lieu") }, singleLine = true, modifier = Modifier.fillMaxWidth())
            OutlinedTextField(notes, { notes = it }, label = { Text("Notes") }, minLines = 2, modifier = Modifier.fillMaxWidth())
            Spacer(Modifier.height(10.dp))
            if (existing != null) TextButton(onClick = { confirmDelete = true }) { Text("Supprimer", color = Palette.TextMuted) }
        }
    }

    if (confirmDelete && existing != null) {
        com.akashicrecords.corbeille.ConfirmToBin("« ${existing.Title} »", onConfirm = {
            scope.launch {
                com.akashicrecords.corbeille.BinUndo.put(db, "CalendarEvent", existing.Id)
                onDone()
            }
        }, onDismiss = { confirmDelete = false })
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun BirthdayEditor(db: AkashicDatabase, existing: Birthday?, day: LocalDate, onDone: () -> Unit) = com.akashicrecords.ClassicMaterial {
    val scope = rememberCoroutineScope()
    var name by rememberSaveable { mutableStateOf(existing?.Name ?: "") }
    var monthDay by rememberSaveable { mutableStateOf(existing?.let { Agenda.safeDate(2024, it.Month, it.Day) } ?: day.withYear(2024)) }
    var year by rememberSaveable { mutableStateOf(existing?.BirthYear?.toString() ?: "") }
    var notes by rememberSaveable { mutableStateOf(existing?.Notes ?: "") }
    var confirmDelete by remember { mutableStateOf(false) }
    val choose = pickDate(monthDay.withYear(LocalDate.now().year)) { monthDay = Agenda.safeDate(2024, it.monthValue, it.dayOfMonth) }

    ModalBottomSheet(onDismissRequest = onDone, containerColor = Palette.Surface1) {
        Column(Modifier.fillMaxWidth().padding(horizontal = 16.dp).padding(bottom = 24.dp)) {
            Text(if (existing == null) "Nouvel anniversaire" else "Anniversaire", fontWeight = FontWeight.Bold, fontSize = 17.sp)
            OutlinedTextField(name, { name = it }, label = { Text("Prénom / nom") }, singleLine = true, modifier = Modifier.fillMaxWidth())
            Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(vertical = 6.dp)) {
                OutlinedButton(onClick = choose) { Text(monthDay.format(DateTimeFormatter.ofPattern("d MMMM", Locale.FRENCH))) }
                Spacer(Modifier.width(8.dp))
                OutlinedTextField(
                    year, { v -> year = v.filter { it.isDigit() }.take(4) },
                    label = { Text("Année (facultatif)") }, singleLine = true, modifier = Modifier.weight(1f),
                )
            }
            OutlinedTextField(notes, { notes = it }, label = { Text("Notes (idées cadeau…)") }, minLines = 2, modifier = Modifier.fillMaxWidth())
            Spacer(Modifier.height(10.dp))
            Row {
                if (existing != null) TextButton(onClick = { confirmDelete = true }) { Text("Supprimer", color = Palette.TextMuted) }
                Spacer(Modifier.weight(1f))
                TextButton(onClick = onDone) { Text("Annuler") }
                Button(onClick = {
                    val n = name.trim()
                    if (n.isEmpty()) return@Button
                    scope.launch {
                        withContext(Dispatchers.IO) {
                            val row = Birthday(
                                Id = existing?.Id ?: 0, Name = n, Month = monthDay.monthValue, Day = monthDay.dayOfMonth,
                                BirthYear = year.toIntOrNull()?.takeIf { it in 1900..LocalDate.now().year }, Notes = notes.trim(),
                            )
                            if (existing == null) db.birthdayDao().add(row) else db.birthdayDao().update(row)
                        }
                        onDone()
                    }
                }) { Text("Enregistrer") }
            }
        }
    }

    if (confirmDelete && existing != null) {
        com.akashicrecords.corbeille.ConfirmToBin("l'anniversaire de ${existing.Name}", onConfirm = {
            scope.launch {
                com.akashicrecords.corbeille.BinUndo.put(db, "Birthday", existing.Id)
                onDone()
            }
        }, onDismiss = { confirmDelete = false })
    }
}
