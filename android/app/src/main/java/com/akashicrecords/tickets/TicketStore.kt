package com.akashicrecords.tickets

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.pdf.PdfRenderer
import android.net.Uri
import android.os.ParcelFileDescriptor
import android.provider.OpenableColumns
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import com.akashicrecords.calendar.Agenda
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.CalendarEvent
import com.akashicrecords.data.Ticket
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.media.MediaFiles
import java.io.File
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.withLock
import java.time.LocalDate
import java.util.UUID

// Billets: files shared from SNCF Connect, Trainline, a mail… copied into media\tickets and attached to a day (and an
// event when there is one). PDFs are drawn as pictures (PdfRenderer), one bitmap per page.
object TicketStore {
    // Bumped on every add / delete, so the calendar's chips follow (wherever the change came from: share, list, viewer).
    var changes by androidx.compose.runtime.mutableIntStateOf(0)
        private set

    // What a shared or picked file is: its type (PDF or image) and a readable default name.
    data class Incoming(val uri: Uri, val mime: String, val name: String)

    // `sharedType` = the type the sharing app announced, used when the file itself does not say.
    fun describe(context: Context, uri: Uri, sharedType: String? = null): Incoming? {
        val resolver = context.contentResolver
        val name = runCatching {
            resolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { c ->
                if (c.moveToFirst()) c.getString(0) else null
            }
        }.getOrNull().orEmpty()
        val mime = resolver.getType(uri) ?: when {
            name.endsWith(".pdf", true) -> "application/pdf"
            name.matches(Regex(".*\\.(jpe?g|png|webp)$", RegexOption.IGNORE_CASE)) -> "image/*"
            sharedType == "application/pdf" || sharedType?.startsWith("image/") == true -> sharedType
            else -> return null
        }
        if (mime != "application/pdf" && !mime.startsWith("image/")) return null
        return Incoming(uri, if (mime == "application/pdf") mime else "image", name.substringBeforeLast('.').trim())
    }

    // Copies the file into the app and adds the ticket. Event = the one it belongs to, or null for the day alone.
    // time = hour to minute of the departure, when known.
    suspend fun add(
        context: Context, db: AkashicDatabase, item: Incoming, title: String, date: LocalDate, event: CalendarEvent?,
        time: Pair<Int, Int>? = null,
    ): Ticket {
        val path = if (item.mime == "application/pdf") copyPdf(context, item.uri) else MediaFiles.import(context, item.uri, "tickets")
        val t = Ticket(
            Title = title.trim(), FilePath = path, MimeType = item.mime, Date = date.toString(),
            EventId = event?.Id, EventTitle = event?.Title.orEmpty(), CreatedAt = nowIso(),
            Hour = time?.first, Minute = time?.second,
        )
        return t.copy(Id = db.ticketDao().add(t).toInt()).also { changed(context) }
    }

    // Sets or clears (null) the time a ticket leaves at.
    suspend fun setTime(context: Context, db: AkashicDatabase, t: Ticket, time: Pair<Int, Int>?): Ticket =
        t.copy(Hour = time?.first, Minute = time?.second).also { db.ticketDao().update(it); changed(context) }

    // The calendar's chips and rows follow, and so do the reminders: a ticket with a time has one.
    private fun changed(context: Context) {
        bump()
        com.akashicrecords.calendar.Reminders.checkNow(context.applicationContext)
        com.akashicrecords.journaux.AppScope.launch { com.akashicrecords.widgets.Widgets.refreshTicket(context.applicationContext) }
    }

    private fun bump() = android.os.Handler(android.os.Looper.getMainLooper()).post { changes++ }

    private fun copyPdf(context: Context, uri: Uri): String {
        val dir = File(context.filesDir, "media/tickets").apply { mkdirs() }
        val name = UUID.randomUUID().toString().replace("-", "") + ".pdf"
        if (com.akashicrecords.slot.ProfileSlot.active) {
            val relative = "media\\tickets\\$name"
            context.contentResolver.openInputStream(uri)!!.use { input -> com.akashicrecords.slot.DataFiles.copyIn(input, requireNotNull(MediaFiles.resolve(context, relative))) }
            com.akashicrecords.slot.ProfileSlot.register(context, relative)
            return relative
        }
        context.contentResolver.openInputStream(uri)!!.use { input -> File(dir, name).outputStream().use { input.copyTo(it) } }
        return "media\\tickets\\$name"
    }

    // To the Akashic bin (schema v22): its file stays until the bin lets it go (AkashicBin.purge). Its reminder goes now
    // (checkNow reads the tickets in use only).
    suspend fun delete(context: Context, db: AkashicDatabase, t: Ticket) {
        com.akashicrecords.data.AkashicBin.put(db, "Ticket", t.Id)
        changed(context)
    }

    // The ticket as pictures: the image itself, or each PDF page drawn on white at about `width` px wide.
    fun render(context: Context, t: Ticket, width: Int): List<Bitmap> {
        val file = MediaFiles.resolve(context, t.FilePath)?.takeIf { com.akashicrecords.slot.DataFiles.exists(it) } ?: return emptyList()
        if (!t.isPdf) return listOfNotNull(MediaFiles.decode(file, 2400))
        return runCatching {
            ParcelFileDescriptor.open(com.akashicrecords.slot.DataFiles.readable(file), ParcelFileDescriptor.MODE_READ_ONLY).use { fd ->
                PdfRenderer(fd).use { pdf ->
                    (0 until minOf(pdf.pageCount, 12)).map { i ->
                        pdf.openPage(i).use { page ->
                            val w = width.coerceIn(600, 2000)
                            val h = (w.toFloat() * page.height / page.width).toInt()
                            Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888).also {
                                it.eraseColor(Color.WHITE)
                                page.render(it, null, null, PdfRenderer.Page.RENDER_MODE_FOR_DISPLAY)
                            }
                        }
                    }
                }
            }
        }.getOrDefault(emptyList())
    }

    // Events a ticket can go with: those not over yet (multi-day ones until their last day), soonest first.
    suspend fun upcomingEvents(db: AkashicDatabase, today: LocalDate = LocalDate.now()): List<Pair<CalendarEvent, LocalDate>> =
        db.calendarEventDao().getAll().mapNotNull { e ->
            val start = Agenda.day(e.Date) ?: return@mapNotNull null
            val end = Agenda.day(e.EndDate)?.takeIf { it > start } ?: start
            when {
                e.RecurringYearly -> null // birthdays-like yearly events: not trips
                end < today -> null
                else -> e to start
            }
        }.sortedBy { it.second }

    // An event's days: its first and its last (the same for a one-day event), and the time it started at when known
    // (kept with the days seen last time, so a ticket at the old departure time takes the new one).
    data class Span(val start: LocalDate, val last: LocalDate, val hour: Int? = null, val minute: Int? = null) {
        operator fun contains(day: LocalDate) = day >= start && day <= last
        companion object {
            fun of(start: LocalDate, end: LocalDate?) = Span(start, end?.takeIf { it > start } ?: start)
        }
    }

    // A ticket's day once its event moved from [old] to [start]..[end]. A ticket inside the event's old days moves by
    // the same number of days and stays inside the new ones (the trip shortened: its first day). One dated outside
    // them (the train the day before a festival) keeps its distance when the move was made here ([edited]); after a
    // move that came from elsewhere it is left alone, and so is a ticket already inside the new days (the server
    // moves the tickets of a booking moved by mail itself). No known old days: nothing moves (followEvents then
    // takes the ticket's own day for them).
    fun followedDate(ticket: LocalDate, start: LocalDate, end: LocalDate?, old: Span?, edited: Boolean = false): LocalDate {
        if (old == null) return ticket
        val now = Span.of(start, end)
        val moved = ticket.plusDays(java.time.temporal.ChronoUnit.DAYS.between(old.start, now.start))
        return when {
            ticket !in old -> if (edited) moved else ticket
            edited -> if (moved in now) moved else now.start
            ticket in now -> ticket
            else -> if (moved in now) moved else now.start
        }
    }

    // A ticket's time once its event's start time changed from [old]'s to [hour]:[minute]: a ticket at the old time (the
    // departure) takes the new one; any other keeps its own. Old time unknown: nothing changes. As the hub and the PC do.
    fun followedTime(ticketHour: Int?, ticketMinute: Int?, old: Span?, hour: Int?, minute: Int?): Pair<Int?, Int?> {
        val oldHour = old?.hour ?: return ticketHour to ticketMinute
        val changed = oldHour != hour || (old.minute ?: 0) != (minute ?: 0)
        return if (changed && ticketHour == oldHour && (ticketMinute ?: 0) == (old.minute ?: 0)) hour to minute else ticketHour to ticketMinute
    }

    // Tickets follow their (one-off) event: its days, its time and its name. [edited] = the old days of events just
    // edited here; for the others (a move that came from the PC), the days the event had the last time this ran, or,
    // never seen (its ticket came since), the ticket's own day: a ticket left outside its event's days joins it.
    // Yearly events are not trips.
    private val following = kotlinx.coroutines.sync.Mutex()

    suspend fun followEvents(context: Context, db: AkashicDatabase, edited: Map<Int, Span> = emptyMap()) = following.withLock {
        val events = db.calendarEventDao().getAll().filter { !it.RecurringYearly }.associateBy { it.Id }
        val seen = seenSpans(context)
        var any = false
        val tickets = db.ticketDao().getAll()
        for (t in tickets) {
            val e = events[t.EventId ?: continue] ?: continue
            val start = Agenda.day(e.Date) ?: continue
            val date = Agenda.day(t.Date) ?: continue
            val old = edited[e.Id] ?: seen[e.Id] ?: Span(date, date)
            val newDate = followedDate(date, start, Agenda.day(e.EndDate), old, e.Id in edited)
            // The old time: the one seen last time (the edit here gives only the days).
            val (hour, minute) = followedTime(t.Hour, t.Minute, edited[e.Id]?.takeIf { it.hour != null } ?: seen[e.Id], e.StartHour, e.StartMinute)
            if (newDate != date || t.EventTitle != e.Title || hour != t.Hour || minute != t.Minute) {
                db.ticketDao().update(t.copy(Date = newDate.toString(), EventTitle = e.Title, Hour = hour, Minute = minute))
                any = true
            }
        }
        // The days (and start time) of the events with tickets, for the next time.
        val withTickets = tickets.mapNotNull { it.EventId }.toSet()
        saveSpans(context, events.values.filter { it.Id in withTickets }.mapNotNull { e ->
            Agenda.day(e.Date)?.let { e.Id to Span.of(it, Agenda.day(e.EndDate)).copy(hour = e.StartHour, minute = e.StartMinute) }
        }.toMap())
        if (any) changed(context)
    }

    // Kept on the phone (in the profile's own settings when a profile is open): "id=start/last;…".
    private fun spanPrefs(context: Context): android.content.SharedPreferences =
        if (com.akashicrecords.slot.ProfileSlot.active) com.akashicrecords.slot.SlotPrefs.get(context)
        else context.applicationContext.getSharedPreferences("akashic_tickets", Context.MODE_PRIVATE)

    private fun seenSpans(context: Context): Map<Int, Span> = decodeSpans(spanPrefs(context).getString("eventDays", null))

    private fun saveSpans(context: Context, spans: Map<Int, Span>) {
        spanPrefs(context).edit().putString("eventDays", encodeSpans(spans)).apply()
    }

    internal fun encodeSpans(spans: Map<Int, Span>) = spans.entries.joinToString(";") { (id, s) ->
        "$id=${s.start}/${s.last}" + (s.hour?.let { h -> "@$h:${s.minute ?: 0}" } ?: "")
    }

    internal fun decodeSpans(raw: String?): Map<Int, Span> = raw.orEmpty().split(';').mapNotNull { part ->
        val id = part.substringBefore('=').toIntOrNull() ?: return@mapNotNull null
        val value = part.substringAfter('=', "")
        val days = value.substringBefore('@').split('/')
        val time = value.substringAfter('@', "").split(':')
        val start = days.getOrNull(0)?.let { runCatching { LocalDate.parse(it) }.getOrNull() } ?: return@mapNotNull null
        val last = days.getOrNull(1)?.let { runCatching { LocalDate.parse(it) }.getOrNull() } ?: start
        val hour = time.getOrNull(0)?.toIntOrNull()
        id to Span(start, last, hour, if (hour != null) time.getOrNull(1)?.toIntOrNull() ?: 0 else null)
    }.toMap()

    // Today's tickets, or else the next day that has some: what the « Billets » shortcut opens on.
    suspend fun current(db: AkashicDatabase, today: LocalDate = LocalDate.now()): List<Ticket> {
        val ahead = db.ticketDao().from(today.toString())
        val first = ahead.firstOrNull()?.Date ?: return emptyList()
        return ahead.filter { it.Date == first }
    }

    // Which of the day's tickets to show first: today, the next one to leave (one that left under half an hour ago
    // still counts: the inspector comes after the departure); tickets without a time come last in the list.
    fun currentIndex(tickets: List<Ticket>, now: java.time.LocalDateTime = java.time.LocalDateTime.now()): Int {
        if (tickets.firstOrNull()?.Date != now.toLocalDate().toString()) return 0
        val limit = now.toLocalTime().minusMinutes(30)
        if (limit > now.toLocalTime()) return 0 // just after midnight: nothing has left yet
        return tickets.indexOfFirst { t -> t.Hour == null || java.time.LocalTime.of(t.Hour, t.Minute ?: 0) >= limit }.coerceAtLeast(0)
    }
}
