package com.akashicrecords.calendar

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.akashicrecords.SwipeInList
import com.akashicrecords.SwipePages
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.CalendarEventLink
import com.akashicrecords.data.ConfigStore
import com.akashicrecords.data.Ticket
import com.akashicrecords.style.*
import com.akashicrecords.tickets.AttachTicketsSheet
import com.akashicrecords.tickets.TicketStore
import com.akashicrecords.tickets.TicketViewer
import com.akashicrecords.tickets.rememberTicketPicker
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.DayOfWeek
import java.time.LocalDate
import java.time.YearMonth
import java.time.format.DateTimeFormatter
import java.time.temporal.ChronoUnit
import java.util.Locale

// The calendar in the new look (« Style de l'app » = Nouveau; Classique = CalendarScreen.kt): the selected day as
// the title, a strip of the week's days (swipe for the next/previous week), the day as a timeline of tinted cards,
// then « Prochainement ». « Semaine | Mois » under the title (kept per phone) swaps the strip for the full month
// grid; the arrows move by a week or a month. Same features as the classic screen: the month grid (swipe through
// months; dots per day), « Aujourd'hui », the Billets list, a day's own tickets, links made on the
// PC, an item's tickets, tapping an item edits it, add an event / a birthday / a ticket. The add field and its
// menu sit in a bar at the foot of the screen, below the list (never over it); what is typed there becomes the
// new event's title.

private const val MONTH_PAGES_NEW = 2400
private const val WEEK_PAGES = 10400 // ±100 years of weeks
private val DAY_TITLE = DateTimeFormatter.ofPattern("EEEE d", Locale.FRENCH)
private val DAY_LETTER = listOf("L", "M", "M", "J", "V", "S", "D")

private fun mondayOf(d: LocalDate): LocalDate = d.minusDays((d.dayOfWeek.value - DayOfWeek.MONDAY.value).toLong())

@Composable
internal fun CalendarSectionNew(
    db: AkashicDatabase,
    openDate: LocalDate?,
    onOpenLink: (CalendarEventLink) -> Unit,
    onOpenTickets: () -> Unit,
    onOpenContacts: () -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var selected by remember { mutableStateOf(openDate ?: LocalDate.now()) }
    var month by remember { mutableStateOf(YearMonth.from(selected)) }
    // « Semaine | Mois », kept per phone: the calendar reopens as it was left.
    var showMonth by remember { mutableStateOf(ConfigStore.calendarView(context) == ConfigStore.CALENDAR_VIEW_MONTH) }
    fun setMonthView(on: Boolean) {
        showMonth = on
        ConfigStore.saveCalendarView(context, if (on) ConfigStore.CALENDAR_VIEW_MONTH else ConfigStore.CALENDAR_VIEW_WEEK)
    }
    var dayItems by remember { mutableStateOf<List<AgendaItem>>(emptyList()) }
    var upcoming by remember { mutableStateOf<List<AgendaItem>>(emptyList()) }
    var version by remember { mutableStateOf(0) }
    // Rows arrived from another device: the month, the day and « Prochainement » are read again in place (an open
    // editor stays open, its untouched fields follow; EventEditor).
    com.akashicrecords.OnSynced { version++ }
    var editing by rememberEditing(db) // open again after a rotation
    var addMenu by remember { mutableStateOf(false) }
    var remindersPanel by remember { mutableStateOf(false) }
    var draft by rememberSaveable { mutableStateOf("") }
    var links by remember { mutableStateOf<Map<String, List<CalendarEventLink>>>(emptyMap()) }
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
    LaunchedEffect(selected, version, TicketStore.changes) {
        dayItems = withContext(Dispatchers.IO) { Agenda.range(db, selected, selected) }
    }
    LaunchedEffect(version, TicketStore.changes) {
        val today = LocalDate.now()
        upcoming = withContext(Dispatchers.IO) { Agenda.range(db, today, today.plusDays(30)) }
        links = withContext(Dispatchers.IO) { db.calendarEventLinkDao().getAll().groupBy { "${it.OwnerType}:${it.OwnerId}" } }
    }

    fun ticketsOf(item: AgendaItem) =
        if (item.source == AgendaSource.Event) tickets.filter { it.EventId == item.refId } else emptyList()
    fun showTickets(list: List<Ticket>, day: LocalDate) {
        if (list.isNotEmpty()) viewingTickets = list to list.indexOfFirst { it.Date == day.toString() }.coerceAtLeast(0)
    }
    fun linksOf(item: AgendaItem) = when (item.source) {
        AgendaSource.Event -> links["Event:${item.refId}"]
        AgendaSource.Birthday -> links["Birthday:${item.refId}"]
        AgendaSource.Deadline, AgendaSource.Ticket -> null
    }.orEmpty()
    fun open(item: AgendaItem) {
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
    fun select(d: LocalDate) {
        selected = d
        month = YearMonth.from(d)
    }
    /** The month before/after: the selection follows, on the same day of the month where it exists. */
    fun moveMonth(by: Long) {
        val m = month.plusMonths(by)
        select(m.atDay(selected.dayOfMonth.coerceAtMost(m.lengthOfMonth())))
    }
    val focus = LocalFocusManager.current
    fun addEvent() {
        // The field lets go of the keyboard: otherwise it takes it back as soon as the sheet closes.
        focus.clearFocus()
        // « ven 19h30 dîner », « demain 8h », « 12/12 anniversaire Léa »: the day and time it names go in the editor.
        val typed = QuickAdd.parse(draft)
        editing = if (typed.understood) Editing.Event(null, typed.date ?: selected, typed.title, typed.hour, typed.minute)
        else Editing.Event(null, selected, draft.trim())
        draft = ""
    }

    ProvideSectionStyle(CalendarStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        val small = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.inkMuted)
        Column(Modifier.fillMaxSize().background(s.page)) {
            LazyColumn(Modifier.weight(1f).fillMaxWidth(), contentPadding = PaddingValues(bottom = g * 2)) {
                item {
                    Row(
                        Modifier.fillMaxWidth().padding(start = s.base.gutter, end = s.base.gutter - g, top = s.base.titleTop),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        SectionTitle(
                            selected.format(DAY_TITLE).replaceFirstChar { it.uppercase() },
                            Modifier.weight(1f),
                        )
                        TextAction("Carnet", onOpenContacts, size = s.base.chipText)
                        // All the tickets, coming up and past.
                        TextAction("Billets", onOpenTickets, size = s.base.chipText)
                        TextAction("Rappels", { remindersPanel = true }, size = s.base.chipText)
                    }
                    // « Semaine | Mois », always in sight; the arrows move by a week or a month, the text says which.
                    Row(
                        Modifier.fillMaxWidth().padding(start = s.base.gutter, end = s.base.gutter - g, top = g / 2, bottom = g / 2),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        ViewSwitch(showMonth) { setMonthView(it) }
                        Spacer(Modifier.weight(1f))
                        Text(
                            if (showMonth) month.format(MONTH_TITLE).replaceFirstChar { it.uppercase() } else weekRange(selected),
                            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, fontWeight = FontWeight.SemiBold, color = s.inkSoft),
                            maxLines = 1,
                        )
                        TextAction("‹", { if (showMonth) moveMonth(-1) else select(selected.minusWeeks(1)) }, color = s.inkSoft)
                        TextAction("›", { if (showMonth) moveMonth(1) else select(selected.plusWeeks(1)) }, color = s.inkSoft)
                    }
                    // « ↩ Aujourd'hui » only away from today.
                    val today = LocalDate.now()
                    if (selected != today || month != YearMonth.from(today)) {
                        Row(Modifier.fillMaxWidth().padding(end = s.base.gutter - g), horizontalArrangement = Arrangement.End) {
                            TextAction("↩ Aujourd'hui", { select(today) }, size = s.base.chipText)
                        }
                    } else {
                        Spacer(Modifier.height(g))
                    }
                    if (showMonth) {
                        MonthPanel(db, month, selected, version, onMonth = { m ->
                            if (m != month) select(m.atDay(selected.dayOfMonth.coerceAtMost(m.lengthOfMonth())))
                        }) { select(it) }
                    } else {
                        WeekStrip(db, selected, version) { select(it) }
                    }
                    // Tickets of this day that belong to no (remaining) event and have no time (those are rows below).
                    val dayTickets = tickets.filter { it.Date == selected.toString() && it.Hour == null && (it.EventId == null || it.EventId !in eventIds) }
                    if (dayTickets.isNotEmpty()) {
                        PillChip(
                            ticketLabel(dayTickets.size),
                            modifier = Modifier.padding(start = s.base.gutter, top = g / 2, bottom = g / 2),
                            onClick = { showTickets(dayTickets, selected) },
                        )
                    }
                    Spacer(Modifier.height(g / 2))
                }
                if (dayItems.isEmpty()) {
                    item { Text("Rien ce jour-là.", style = small, modifier = Modifier.padding(horizontal = s.base.gutter, vertical = g)) }
                }
                items(dayItems, key = { "d:" + it.notificationKey }) {
                    TimelineRow(it, linksOf(it), onOpenLink, ticketsOf(it).size, { showTickets(ticketsOf(it), it.date) }) { open(it) }
                }
                item {
                    Kicker(
                        "Prochainement",
                        Modifier.padding(start = s.base.gutter, top = g * 3, bottom = g),
                        color = s.inkFaint,
                    )
                }
                val next = upcoming.filter { !it.isSpanContinuation }
                if (next.isEmpty()) {
                    item { Text("Rien dans les 30 prochains jours.", style = small, modifier = Modifier.padding(horizontal = s.base.gutter)) }
                }
                items(next, key = { "u:" + it.notificationKey }) {
                    UpcomingRow(it, linksOf(it), onOpenLink, ticketsOf(it).size, { showTickets(ticketsOf(it), it.date) }) { open(it) }
                }
            }

            // The add field: in the layout, under the list.
            Row(
                Modifier.fillMaxWidth().padding(horizontal = g * 2, vertical = g),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                AddField(draft, { draft = it }, onDone = ::addEvent, modifier = Modifier.weight(1f))
                Spacer(Modifier.width(g))
                Box {
                    PillButton(if (draft.isBlank()) "+" else "Ajouter", onClick = { if (draft.isBlank()) addMenu = true else addEvent() })
                    DropdownMenu(expanded = addMenu, onDismissRequest = { addMenu = false }) {
                        DropdownMenuItem(text = { Text("Événement") }, onClick = { addMenu = false; addEvent() })
                        DropdownMenuItem(text = { Text("Anniversaire") }, onClick = { addMenu = false; editing = Editing.Bday(null, selected) })
                        DropdownMenuItem(text = { Text("Billet (PDF, image)") }, onClick = { addMenu = false; pickTickets() })
                    }
                }
            }
        }
    }

    when (val e = editing) {
        is Editing.Event -> EventEditor(
            db, e.event, e.day,
            onDone = { editing = null; version++; Reminders.checkNow(context) },
            initialTitle = e.title,
            initialHour = e.hour,
            initialMinute = e.minute,
            // A new event closed without saving: what was typed goes back to the add field instead of being lost.
            onCancel = { typed -> editing = null; if (e.event == null && draft.isBlank()) draft = typed.trim() },
        )
        is Editing.Bday -> BirthdayEditor(db, e.birthday, e.day, onDone = { editing = null; version++; Reminders.checkNow(context) })
        null -> {}
    }
    viewingTickets?.let { (list, i) -> TicketViewer(db, list, i, onClose = { viewingTickets = null }) }
    if (remindersPanel) RemindersPanel { remindersPanel = false }
    addingTickets?.let { items -> AttachTicketsSheet(db, items, day = selected) { addingTickets = null } }
}

private fun ticketLabel(count: Int) = "🎫 " + if (count == 1) "1 billet" else "$count billets"

@Composable
private fun AddField(value: String, onValueChange: (String) -> Unit, onDone: () -> Unit, modifier: Modifier) {
    val s = LocalSectionStyle.current
    androidx.compose.foundation.text.BasicTextField(
        value = value,
        onValueChange = onValueChange,
        singleLine = true,
        textStyle = s.bodyText(),
        cursorBrush = androidx.compose.ui.graphics.SolidColor(s.accentInk),
        keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences, imeAction = ImeAction.Done),
        keyboardActions = KeyboardActions(onDone = { onDone() }),
        modifier = modifier,
        decorationBox = { inner ->
            Box(
                Modifier.fillMaxWidth().height(s.base.buttonHeight + s.base.grid).clip(RoundedCornerShape(s.base.barRadius))
                    .background(s.bar).styleOutline(s, RoundedCornerShape(s.base.barRadius))
                    .padding(horizontal = s.base.grid * 2),
                contentAlignment = Alignment.CenterStart,
            ) {
                if (value.isEmpty()) Text("Écrire un événement… (ven 19h30 dîner)", style = s.bodyText(s.inkMuted), maxLines = 1, overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis)
                inner()
            }
        },
    )
}

/** The week of [selected] as seven day tiles; a swipe moves to the previous/next week (and the selection with it). */
@Composable
private fun WeekStrip(db: AkashicDatabase, selected: LocalDate, version: Int, onPick: (LocalDate) -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val origin = remember { mondayOf(LocalDate.now()) }
    val week = mondayOf(selected)
    SwipePages(
        count = WEEK_PAGES,
        page = WEEK_PAGES / 2 + ChronoUnit.WEEKS.between(origin, week).toInt(),
        onPageChange = { p ->
            val start = origin.plusWeeks((p - WEEK_PAGES / 2).toLong())
            if (start != mondayOf(selected)) onPick(start.plusDays((selected.dayOfWeek.value - 1).toLong()))
        },
        modifier = SwipeInList,
    ) { p ->
        val start = origin.plusWeeks((p - WEEK_PAGES / 2).toLong())
        val items by produceState(emptyList<AgendaItem>(), start, version, TicketStore.changes) {
            value = withContext(Dispatchers.IO) { Agenda.range(db, start, start.plusDays(6)) }
        }
        val byDay = items.groupBy { it.date }
        val today = LocalDate.now()
        Row(Modifier.fillMaxWidth().padding(horizontal = g * 2), horizontalArrangement = Arrangement.spacedBy(g * 0.75f)) {
            for (i in 0 until 7) {
                val d = start.plusDays(i.toLong())
                val on = d == selected
                val ink = if (on) s.onAccent else s.inkSoft
                Column(
                    Modifier.weight(1f).height(g * 8).clip(s.cardShape)
                        .background(if (on) s.accent else s.chip)
                        .then(if (d == today && !on) Modifier.border(s.base.outlineWidth, s.accentInk, s.cardShape) else Modifier)
                        .clickable { onPick(d) },
                    horizontalAlignment = Alignment.CenterHorizontally,
                    verticalArrangement = Arrangement.Center,
                ) {
                    Text(DAY_LETTER[i], style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = ink))
                    Text("${d.dayOfMonth}", style = TextStyle(fontFamily = s.base.body, fontSize = s.base.bodySize, fontWeight = FontWeight.Bold, color = ink))
                    Row(Modifier.height(g), verticalAlignment = Alignment.CenterVertically) {
                        byDay[d].orEmpty().take(3).forEach {
                            Box(Modifier.padding(horizontal = 1.dp).size(5.dp).clip(CircleShape).background(it.color))
                        }
                    }
                }
            }
        }
    }
}

/** « Semaine | Mois »: a pill with two segments, the chosen one filled. */
@Composable
private fun ViewSwitch(month: Boolean, onMonth: (Boolean) -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Row(Modifier.clip(s.pillShape).background(s.chip).padding(g / 2)) {
        listOf("Semaine" to false, "Mois" to true).forEach { (label, isMonth) ->
            val on = isMonth == month
            Text(
                label,
                style = TextStyle(
                    fontFamily = s.base.body, fontSize = s.base.chipText,
                    fontWeight = if (on) FontWeight.SemiBold else FontWeight.Normal,
                    color = if (on) s.onAccent else s.inkSoft,
                ),
                modifier = Modifier.clip(s.pillShape).background(if (on) s.accent else s.chip)
                    .clickable { onMonth(isMonth) }
                    .padding(horizontal = g * 1.5f, vertical = g * 0.75f),
            )
        }
    }
}

private val SHORT_DAY = DateTimeFormatter.ofPattern("d MMM", Locale.FRENCH)

/** « 30 nov. – 6 déc. »: the week of [d], Monday to Sunday. */
private fun weekRange(d: LocalDate): String {
    val start = mondayOf(d)
    return start.format(SHORT_DAY) + " – " + start.plusDays(6).format(SHORT_DAY)
}

/** The full month grid (« Mois »): swipe for the neighbouring months, up to 3 dots per day, today circled. */
@Composable
private fun MonthPanel(
    db: AkashicDatabase,
    month: YearMonth,
    selected: LocalDate,
    version: Int,
    onMonth: (YearMonth) -> Unit,
    onPick: (LocalDate) -> Unit,
) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val origin = remember { YearMonth.now() }
    Column(Modifier.padding(horizontal = g * 2)) {
        SwipePages(
            count = MONTH_PAGES_NEW,
            page = MONTH_PAGES_NEW / 2 + ChronoUnit.MONTHS.between(origin, month).toInt(),
            onPageChange = { onMonth(origin.plusMonths((it - MONTH_PAGES_NEW / 2).toLong())) },
            modifier = SwipeInList,
        ) { p ->
            val shown = origin.plusMonths((p - MONTH_PAGES_NEW / 2).toLong())
            val items by produceState(emptyList<AgendaItem>(), shown, version, TicketStore.changes) {
                value = withContext(Dispatchers.IO) { Agenda.month(db, shown) }
            }
            val byDay = items.groupBy { it.date }
            val today = LocalDate.now()
            val offset = shown.atDay(1).dayOfWeek.value - 1
            val cells = offset + shown.lengthOfMonth()
            Column {
                Row {
                    DAY_LETTER.forEach {
                        Text(it, Modifier.weight(1f), textAlign = TextAlign.Center, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkFaint))
                    }
                }
                for (week in 0 until (cells + 6) / 7) {
                    Row {
                        for (dow in 0 until 7) {
                            val n = week * 7 + dow - offset + 1
                            Box(Modifier.weight(1f).height(g * 6).padding(g * 0.375f), contentAlignment = Alignment.Center) {
                                if (n in 1..shown.lengthOfMonth()) {
                                    val d = shown.atDay(n)
                                    val on = d == selected
                                    val shape = RoundedCornerShape(s.base.photoRadius)
                                    Column(
                                        Modifier.fillMaxSize().clip(shape)
                                            .background(if (on) s.accent else s.chip)
                                            .then(if (d == today) Modifier.border(s.base.outlineWidth * 1.5f, s.accentInk, shape) else Modifier)
                                            .clickable { onPick(d) },
                                        horizontalAlignment = Alignment.CenterHorizontally,
                                        verticalArrangement = Arrangement.Center,
                                    ) {
                                        Text(
                                            "$n",
                                            style = TextStyle(
                                                fontFamily = s.base.body, fontSize = s.base.chipText,
                                                fontWeight = if (d == today || on) FontWeight.Bold else FontWeight.Normal,
                                                color = if (on) s.onAccent else s.inkSoft,
                                            ),
                                        )
                                        Row(Modifier.height(g), verticalAlignment = Alignment.CenterVertically) {
                                            byDay[d].orEmpty().take(3).forEach {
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
        Text(
            "‹ glisser pour changer de mois ›",
            Modifier.fillMaxWidth().padding(top = g / 2, bottom = g),
            textAlign = TextAlign.Center,
            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkFaint),
        )
    }
}

private fun subLine(item: AgendaItem): String {
    val label = when (item.source) {
        AgendaSource.Birthday -> "Anniversaire"
        AgendaSource.Deadline -> "Échéance"
        AgendaSource.Event -> item.kind?.label ?: ""
        AgendaSource.Ticket -> "🎫 Billet"
    }
    return listOf(label, item.subtitle).filter { it.isNotBlank() }.joinToString(" · ")
}

/** Links made on the PC and the item's tickets, under its title. */
@Composable
private fun ItemExtras(links: List<CalendarEventLink>, onOpenLink: (CalendarEventLink) -> Unit, ticketCount: Int, onOpenTickets: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    links.forEach { link ->
        Text(
            "↗ " + link.Title.ifBlank { link.Kind },
            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.accentInk),
            maxLines = 1, overflow = TextOverflow.Ellipsis,
            modifier = Modifier.heightIn(min = MIN_TOUCH).clickable { onOpenLink(link) }.wrapContentHeight()
                .clip(s.pillShape).background(s.accentSoft).padding(horizontal = g, vertical = 2.dp),
        )
    }
    if (ticketCount > 0) {
        Text(
            ticketLabel(ticketCount),
            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.accentInk),
            modifier = Modifier.heightIn(min = MIN_TOUCH).clickable(onClick = onOpenTickets).wrapContentHeight()
                .clip(s.pillShape).background(s.accentSoft).padding(horizontal = g, vertical = 2.dp),
        )
    }
}

/** One item of the selected day: its time on the left, a card tinted with its colour, a stripe of it at the start. */
@Composable
private fun TimelineRow(
    item: AgendaItem,
    links: List<CalendarEventLink>,
    onOpenLink: (CalendarEventLink) -> Unit,
    ticketCount: Int,
    onOpenTickets: () -> Unit,
    onClick: () -> Unit,
) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Row(Modifier.fillMaxWidth().padding(horizontal = g * 2.25f, vertical = g * 0.625f)) {
        Text(
            item.timeText.ifEmpty { "—" },
            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.inkFaint),
            modifier = Modifier.width(g * 6).padding(top = g * 1.25f),
        )
        Row(
            Modifier.weight(1f).height(IntrinsicSize.Min).clip(RoundedCornerShape(s.base.cardRadius - 2.dp))
                .background(item.color.copy(alpha = 0.14f))
                .clickable(enabled = item.source != AgendaSource.Deadline, onClick = onClick),
        ) {
            Box(Modifier.width(3.dp).fillMaxHeight().background(item.color))
            Column(Modifier.weight(1f).padding(horizontal = g * 1.5f, vertical = g * 1.25f)) {
                Text(
                    item.title,
                    style = TextStyle(fontFamily = s.base.body, fontSize = s.base.bodySize, fontWeight = FontWeight.SemiBold, color = s.ink),
                    maxLines = 2, overflow = TextOverflow.Ellipsis,
                )
                val sub = subLine(item)
                if (sub.isNotEmpty()) {
                    Text(sub, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.inkSoft), maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
                ItemExtras(links, onOpenLink, ticketCount, onOpenTickets)
            }
        }
    }
}

/** One item of « Prochainement »: dot, title and kind, then when. */
@Composable
private fun UpcomingRow(
    item: AgendaItem,
    links: List<CalendarEventLink>,
    onOpenLink: (CalendarEventLink) -> Unit,
    ticketCount: Int,
    onOpenTickets: () -> Unit,
    onClick: () -> Unit,
) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Row(
        Modifier.fillMaxWidth().clickable(enabled = item.source != AgendaSource.Deadline, onClick = onClick)
            .padding(horizontal = s.base.gutter, vertical = g),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(Modifier.size(g + 2.dp).clip(CircleShape).background(item.color))
        Spacer(Modifier.width(g * 1.5f))
        Column(Modifier.weight(1f)) {
            Text(item.title, style = s.bodyText(), maxLines = 1, overflow = TextOverflow.Ellipsis)
            val sub = subLine(item)
            if (sub.isNotEmpty()) {
                Text(sub, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted), maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
            ItemExtras(links, onOpenLink, ticketCount, onOpenTickets)
        }
        Column(horizontalAlignment = Alignment.End) {
            Text(relativeDay(item.date), style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted))
            if (item.timeText.isNotEmpty()) {
                Text(item.timeText, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.ink))
            }
        }
    }
}
