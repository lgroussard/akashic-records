package com.akashicrecords.widgets

import android.app.AlarmManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.Build
import androidx.compose.runtime.Composable
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.glance.GlanceModifier
import androidx.glance.action.clickable
import androidx.glance.appwidget.GlanceAppWidgetManager
import androidx.glance.appwidget.GlanceAppWidgetReceiver
import androidx.glance.appwidget.action.actionStartActivity
import androidx.glance.appwidget.cornerRadius
import androidx.glance.appwidget.lazy.LazyColumn
import androidx.glance.appwidget.lazy.items
import androidx.glance.background
import androidx.glance.layout.Alignment
import androidx.glance.layout.Box
import androidx.glance.layout.Column
import androidx.glance.layout.Row
import androidx.glance.layout.Spacer
import androidx.glance.layout.fillMaxHeight
import androidx.glance.layout.fillMaxSize
import androidx.glance.layout.fillMaxWidth
import androidx.glance.layout.height
import androidx.glance.layout.padding
import androidx.glance.layout.width
import androidx.glance.text.FontWeight
import androidx.glance.text.Text
import androidx.glance.text.TextStyle
import androidx.glance.unit.ColorProvider
import androidx.compose.ui.graphics.Color
import com.akashicrecords.Launch
import com.akashicrecords.calendar.TicketColor
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Ticket
import com.akashicrecords.tickets.ticketDay
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.ZoneId

// The tickets of the day, one row each, a tap on a row opens that ticket full screen. Which day: today, as long as
// one of its tickets is still to come (a timed one stays until half an hour after its time, the inspector comes after
// the departure, as in TicketStore.currentIndex; one without a time stays all day); otherwise the next day that has
// tickets. The ticket leaving within the hour is lit up. No ticket ahead: an empty ticket stub saying so.
// It changes on its own: an alarm is armed for the next moment it has to (a ticket lit up or dropped, midnight),
// re-armed on every render; edits, syncs and the 15-min reminder work refresh it too.
object NextTicket {
    const val BEFORE_MINUTES = 60L
    const val AFTER_MINUTES = 30L

    fun startOf(t: Ticket): LocalDateTime? {
        val h = t.Hour ?: return null
        val day = runCatching { LocalDate.parse(t.Date) }.getOrNull() ?: return null
        return day.atTime(h, t.Minute ?: 0)
    }

    data class Row(val ticket: Ticket, val at: LocalDateTime?, val soon: Boolean)
    data class State(val day: LocalDate?, val rows: List<Row>, val next: LocalDateTime?)

    suspend fun state(db: AkashicDatabase, now: LocalDateTime = LocalDateTime.now()): State {
        val ahead = db.ticketDao().from(now.minusMinutes(AFTER_MINUTES).toLocalDate().toString())
            .map { t -> t to startOf(t) }
            .filter { (t, at) -> if (at != null) now.isBefore(at.plusMinutes(AFTER_MINUTES)) else t.Date >= now.toLocalDate().toString() }
        val day = ahead.minOfOrNull { it.first.Date }
        val rows = ahead.filter { it.first.Date == day }
            .sortedWith(compareBy({ it.second == null }, { it.second }))
            .map { (t, at) -> Row(t, at, at != null && !now.isBefore(at.minusMinutes(BEFORE_MINUTES))) }
        val changes = ahead.flatMap { (_, at) -> listOfNotNull(at?.minusMinutes(BEFORE_MINUTES), at?.plusMinutes(AFTER_MINUTES)) } +
            now.toLocalDate().plusDays(1).atStartOfDay()
        val next = if (ahead.isEmpty()) null else changes.filter { it.isAfter(now) }.minOrNull()
        return State(day?.let { runCatching { LocalDate.parse(it) }.getOrNull() }, rows, next)
    }

    // Exact when Android lets the app (USE_EXACT_ALARM, declared for this), else as close as it allows.
    fun arm(context: Context, at: LocalDateTime?) {
        val alarms = context.getSystemService(AlarmManager::class.java)
        val intent = PendingIntent.getBroadcast(
            context, 7, Intent(context, TicketWidgetAlarmReceiver::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        if (at == null) { alarms.cancel(intent); return }
        val ms = at.atZone(ZoneId.systemDefault()).toInstant().toEpochMilli() + 2_000 // just past the minute
        runCatching {
            if (Build.VERSION.SDK_INT < 31 || alarms.canScheduleExactAlarms()) alarms.setExactAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, ms, intent)
            else alarms.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, ms, intent)
        }.onFailure { alarms.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, ms, intent) }
    }

    suspend fun hasWidget(context: Context) =
        runCatching { GlanceAppWidgetManager(context).getGlanceIds(TicketWidget::class.java).isNotEmpty() }.getOrDefault(false)
}

class TicketWidget : AkashicWidget<NextTicket.State>() {
    override suspend fun load(context: Context, shift: Int): NextTicket.State {
        val s = runCatching { NextTicket.state(AkashicDatabase.default(context)) }.getOrDefault(NextTicket.State(null, emptyList(), null))
        NextTicket.arm(context.applicationContext, s.next)
        return s
    }

    @Composable
    override fun Content(context: Context, data: NextTicket.State) {
        if (data.day == null || data.rows.isEmpty()) {
            EmptyStub(context)
            return
        }
        Day(context, data, Material.DARK)
    }

    // « Classique »: the same rows on the original card; no ticket ahead, the original barely-there frame (a faint 🎫,
    // tapping it opens the list of tickets).
    @Composable
    override fun Classic(context: Context, data: NextTicket.State) {
        if (data.day == null || data.rows.isEmpty()) {
            Box(
                GlanceModifier.fillMaxSize().clickable(actionStartActivity(W.open(context, Launch.TICKETS))),
                contentAlignment = Alignment.Center,
            ) {
                Text("🎫", style = TextStyle(color = W.faint, fontSize = 14.sp))
            }
            return
        }
        Day(context, data, Material.CLASSIC)
    }

    @Composable
    private fun Day(context: Context, data: NextTicket.State, material: Material) {
        val day = data.day ?: return
        WidgetCard(material) {
            Text(
                "🎫 BILLETS · " + ticketDay(day).uppercase(),
                style = TextStyle(color = ColorProvider(TicketColor), fontSize = 12.sp, fontWeight = FontWeight.Bold),
                modifier = GlanceModifier.clickable(actionStartActivity(W.open(context, Launch.TICKETS))),
            )
            Spacer(GlanceModifier.height(4.dp))
            LazyColumn(GlanceModifier.fillMaxWidth().defaultWeight()) {
                items(data.rows, itemId = { it.ticket.Id.toLong() }) { row -> TicketRow(context, row) }
            }
        }
    }

    // No ticket ahead: an empty ticket stub, readable, rather than a barely-there frame. The body says so in plain words,
    // a dashed perforation, the stub with its 🎫; a tap opens the tickets.
    @Composable
    private fun EmptyStub(context: Context) {
        WidgetCard(Material.DARK, GlanceModifier.clickable(actionStartActivity(W.open(context, Launch.TICKETS))), padded = false) {
            Row(GlanceModifier.fillMaxSize(), verticalAlignment = Alignment.CenterVertically) {
                Column(GlanceModifier.defaultWeight().padding(start = 16.dp, end = 10.dp)) {
                    Text("BILLETS", style = TextStyle(color = ColorProvider(TicketColor), fontSize = 12.sp, fontWeight = FontWeight.Bold))
                    Text("Aucun billet à venir", style = TextStyle(color = W.text, fontSize = 17.sp, fontWeight = FontWeight.Bold), maxLines = 2)
                    Text("Les billets reçus par mail arrivent ici", style = TextStyle(color = W.muted, fontSize = 12.sp), maxLines = 1)
                }
                Column(GlanceModifier.fillMaxHeight().padding(vertical = 8.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                    repeat(8) {
                        Box(GlanceModifier.width(2.dp).height(6.dp).background(W.faint)) {}
                        Spacer(GlanceModifier.height(5.dp))
                    }
                }
                Box(GlanceModifier.width(64.dp).fillMaxHeight(), contentAlignment = Alignment.Center) {
                    Text("🎫", style = TextStyle(color = W.text, fontSize = 26.sp))
                }
            }
        }
    }

    @Composable
    private fun TicketRow(context: Context, row: NextTicket.Row) {
        val t = row.ticket
        val open = W.open(context, Launch.TICKETS).putExtra(Launch.EXTRA_ITEM, t.Id)
        Column(GlanceModifier.fillMaxWidth().padding(vertical = 2.dp)) {
            Row(
                GlanceModifier.fillMaxWidth().cornerRadius(10.dp)
                    .background(if (row.soon) SOON_BG else ROW_BG)
                    .clickable(actionStartActivity(open)).padding(horizontal = 10.dp, vertical = 7.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column(GlanceModifier.defaultWeight()) {
                    Text(t.Title, style = TextStyle(color = W.text, fontSize = 14.sp, fontWeight = FontWeight.Bold), maxLines = 1)
                    if (t.EventTitle.isNotBlank()) Text(t.EventTitle, style = TextStyle(color = W.muted, fontSize = 11.sp), maxLines = 1)
                }
                if (t.timeText.isNotEmpty()) {
                    Spacer(GlanceModifier.width(8.dp))
                    Text(
                        t.timeText,
                        style = TextStyle(color = if (row.soon) ColorProvider(TicketColor) else W.text, fontSize = 14.sp, fontWeight = FontWeight.Bold),
                    )
                }
            }
        }
    }

    private companion object {
        val ROW_BG = ColorProvider(Color(0x14FFFFFF))
        val SOON_BG = ColorProvider(Color(0x332DD4BF))
    }
}

class TicketWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget = TicketWidget()
}

// The moment a ticket comes into or out of view: the widget is drawn again (which arms the next one).
class TicketWidgetAlarmReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val pending = goAsync()
        CoroutineScope(Dispatchers.IO).launch {
            try {
                Widgets.refreshTicket(context.applicationContext)
            } finally {
                pending.finish()
            }
        }
    }
}
