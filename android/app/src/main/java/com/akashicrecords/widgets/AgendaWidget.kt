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
import com.akashicrecords.calendar.Agenda
import com.akashicrecords.calendar.AgendaItem
import com.akashicrecords.data.AkashicDatabase
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale

private val WEEKDAY = DateTimeFormatter.ofPattern("EEE", Locale.FRENCH)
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

    // Smoked glass over the wallpaper (bare white type was lost on light, busy wallpapers), white type. The weekday small, the day number very large with the month
    // beside it, then the day's times and titles; the next days dimmer.
    @Composable
    override fun Content(context: Context, data: AgendaData) {
        WidgetCard(Material.WALLPAPER, GlanceModifier.clickable(actionStartActivity(W.open(context, "Calendrier"))), padded = false) {
            Column(GlanceModifier.fillMaxSize().padding(horizontal = 16.dp, vertical = 12.dp)) {
                Text(data.today.format(WEEKDAY).uppercase(), style = TextStyle(color = W.muted, fontSize = 13.sp, fontWeight = FontWeight.Bold))
                Row(verticalAlignment = Alignment.Bottom) {
                    Text(data.today.dayOfMonth.toString(), style = TextStyle(color = W.text, fontSize = 52.sp))
                    Spacer(GlanceModifier.width(10.dp))
                    Text(data.today.format(MONTH), style = TextStyle(color = W.muted, fontSize = 20.sp), modifier = GlanceModifier.padding(bottom = 10.dp))
                }
                if (data.todays.isEmpty()) {
                    Text("Journée libre", style = TextStyle(color = W.muted, fontSize = 16.sp))
                } else {
                    data.todays.take(3).forEach { Line(it, null, bright = true) }
                    if (data.todays.size > 3) Text("+ ${data.todays.size - 3}", style = TextStyle(color = W.faint, fontSize = 13.sp))
                }
                if (data.next.isNotEmpty()) {
                    Spacer(GlanceModifier.height(6.dp))
                    data.next.take(3).forEach { Line(it, it.date.format(SHORT), bright = false) }
                }
            }
        }
    }

    @Composable
    private fun Line(item: AgendaItem, day: String?, bright: Boolean) {
        Row(GlanceModifier.fillMaxWidth().padding(vertical = 2.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(
                day ?: item.timeText.ifEmpty { "—" },
                style = TextStyle(color = if (bright) W.text else W.muted, fontSize = if (bright) 16.sp else 14.sp, fontWeight = if (bright) FontWeight.Medium else FontWeight.Normal),
                modifier = GlanceModifier.width(if (bright) 62.dp else 60.dp),
                maxLines = 1,
            )
            Text(
                item.title, style = TextStyle(color = if (bright) W.text else W.muted, fontSize = if (bright) 16.sp else 14.sp),
                maxLines = if (bright) 2 else 1, modifier = GlanceModifier.defaultWeight(),
            )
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
