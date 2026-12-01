package com.akashicrecords.widgets

import android.content.Context
import androidx.compose.runtime.Composable
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.glance.GlanceModifier
import androidx.glance.action.clickable
import androidx.glance.appwidget.GlanceAppWidgetReceiver
import androidx.glance.appwidget.action.actionStartActivity
import androidx.glance.appwidget.cornerRadius
import androidx.glance.background
import androidx.glance.layout.Alignment
import androidx.glance.layout.Box
import androidx.glance.layout.Column
import androidx.glance.layout.fillMaxHeight
import androidx.glance.layout.fillMaxSize
import androidx.glance.layout.Row
import androidx.glance.layout.Spacer
import androidx.glance.layout.fillMaxWidth
import androidx.glance.layout.height
import androidx.glance.layout.padding
import androidx.glance.layout.size
import androidx.glance.layout.width
import androidx.glance.text.FontWeight
import androidx.glance.text.Text
import androidx.glance.text.TextStyle
import androidx.glance.unit.ColorProvider
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.lerp
import com.akashicrecords.calendar.Agenda
import com.akashicrecords.calendar.AgendaItem
import com.akashicrecords.data.AkashicDatabase
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale

private val WEEKDAY_LONG = DateTimeFormatter.ofPattern("EEEE", Locale.FRENCH)
private val MONTH = DateTimeFormatter.ofPattern("MMMM", Locale.FRENCH)
private val HEADER = DateTimeFormatter.ofPattern("EEEE d MMMM", Locale.FRENCH)
private val SHORT = DateTimeFormatter.ofPattern("EEE d", Locale.FRENCH)

data class AgendaData(val today: LocalDate, val todays: List<AgendaItem>, val next: List<AgendaItem>)

// "Aujourd'hui" + the next two weeks, from the same agenda as the app.
class AgendaWidget : AkashicWidget<AgendaData>() {
    override suspend fun load(context: Context, shift: Int): AgendaData {
        val today = LocalDate.now()
        val all = runCatching { Agenda.range(AkashicDatabase.default(context), today, today.plusDays(14)) }.getOrDefault(emptyList())
            .filter { !it.isSpanContinuation || it.date == today }
        return AgendaData(today, all.filter { it.date == today }, all.filter { it.date > today }.take(4))
    }

    // Calendrier's look (Inter bold ≈ the system sans in bold): a white card (navy night in the dark). On the left the
    // weekday in blue capitals, the day number large, the month; on the right the day's times, each event as a pill
    // tinted with its kind's colour and a bar of it on the left; the next days on one quiet line below.
    @Composable
    override fun Content(context: Context, data: AgendaData) {
        WidgetCard(Material.AGENDA, GlanceModifier.clickable(actionStartActivity(W.open(context, "Calendrier"))), padded = false, dark = Material.AGENDA_DARK) {
            Row(GlanceModifier.fillMaxSize().padding(14.dp)) {
                Column(GlanceModifier.width(78.dp)) {
                    Text(data.today.format(WEEKDAY_LONG).uppercase(), style = TextStyle(color = W.accent, fontSize = 12.sp, fontWeight = FontWeight.Bold), maxLines = 1)
                    Text(data.today.dayOfMonth.toString(), style = TextStyle(color = W.text, fontSize = 44.sp, fontWeight = FontWeight.Bold), maxLines = 1)
                    Text(data.today.format(MONTH), style = TextStyle(color = W.muted, fontSize = 14.sp), maxLines = 1)
                }
                Spacer(GlanceModifier.width(10.dp))
                Column(GlanceModifier.defaultWeight()) {
                    if (data.todays.isEmpty()) {
                        Text("Journée libre", style = TextStyle(color = W.muted, fontSize = 15.sp, fontWeight = FontWeight.Medium))
                    } else {
                        data.todays.take(3).forEach { Line(it) }
                        if (data.todays.size > 3) Text("+ ${data.todays.size - 3}", style = TextStyle(color = W.faint, fontSize = 12.sp))
                    }
                    if (data.next.isNotEmpty()) {
                        Spacer(GlanceModifier.height(4.dp))
                        Text(
                            data.next.take(3).joinToString(" · ") { it.date.format(SHORT) + " · " + it.title },
                            style = TextStyle(color = W.faint, fontSize = 12.sp), maxLines = 2,
                        )
                    }
                }
            }
        }
    }

    // One event of the day: its time, then a pill tinted with its colour (a light wash by day, a deep one by night).
    @Composable
    private fun Line(item: AgendaItem) {
        val c = item.color
        val wash = dn(lerp(c, Color.White, 0.88f), lerp(c, Color(0xFF0E1422), 0.72f))
        val bar = dn(c, lerp(c, Color.White, 0.25f))
        Row(GlanceModifier.fillMaxWidth().padding(bottom = 5.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(item.timeText.ifEmpty { "—" }, style = TextStyle(color = W.faint, fontSize = 12.sp), modifier = GlanceModifier.width(40.dp), maxLines = 1)
            Row(GlanceModifier.defaultWeight().height(26.dp).cornerRadius(8.dp).background(wash), verticalAlignment = Alignment.CenterVertically) {
                Box(GlanceModifier.width(3.dp).height(26.dp).background(bar)) {}
                Text(
                    item.title, style = TextStyle(color = W.text, fontSize = 13.sp, fontWeight = FontWeight.Medium),
                    maxLines = 1, modifier = GlanceModifier.defaultWeight().padding(horizontal = 8.dp),
                )
            }
        }
    }

    // « Classique »: the dark card, the date as a title, a coloured dot per line, « À VENIR » below.
    @Composable
    override fun Classic(context: Context, data: AgendaData) {
        ClassicCard(GlanceModifier.clickable(actionStartActivity(W.open(context, "Calendrier")))) {
            ClassicHeader(data.today.format(HEADER).replaceFirstChar { it.uppercase() })
            Spacer(GlanceModifier.height(4.dp))
            if (data.todays.isEmpty()) {
                Text("Rien aujourd'hui", style = TextStyle(color = W.muted, fontSize = 13.sp))
            } else {
                data.todays.take(3).forEach { ClassicLine(it, null) }
                if (data.todays.size > 3) Text("+${data.todays.size - 3}", style = TextStyle(color = W.faint, fontSize = 11.sp))
            }
            if (data.next.isNotEmpty()) {
                Spacer(GlanceModifier.height(6.dp))
                Text("À VENIR", style = TextStyle(color = W.faint, fontSize = 10.sp, fontWeight = FontWeight.Bold))
                data.next.forEach { ClassicLine(it, it.date.format(SHORT)) }
            }
        }
    }

    @Composable
    private fun ClassicLine(item: AgendaItem, day: String?) {
        Row(GlanceModifier.fillMaxWidth().padding(vertical = 2.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(GlanceModifier.size(8.dp).cornerRadius(4.dp).background(ColorProvider(item.color))) {}
            Spacer(GlanceModifier.width(8.dp))
            val prefix = listOfNotNull(day, item.timeText.takeIf { it.isNotEmpty() }).joinToString(" ")
            Text((if (prefix.isNotEmpty()) "$prefix  " else "") + item.title, style = TextStyle(color = W.text, fontSize = 13.sp), maxLines = 1)
        }
    }
}

class AgendaWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget = AgendaWidget()
}
