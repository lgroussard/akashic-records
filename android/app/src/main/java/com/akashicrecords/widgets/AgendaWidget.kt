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

    // A date tile on the left (weekday, big day number, month), the day's timeline on the right: the hour in its own
    // column, a coloured mark per kind; then the next days, dimmer.
    @Composable
    override fun Content(context: Context, data: AgendaData) {
        WidgetCard(GlanceModifier.clickable(actionStartActivity(W.open(context, "Calendrier")))) {
            Row(GlanceModifier.fillMaxSize()) {
                Column(
                    GlanceModifier.width(58.dp).fillMaxHeight().background(W.tile).cornerRadius(14.dp).padding(vertical = 8.dp),
                    horizontalAlignment = Alignment.CenterHorizontally,
                ) {
                    Text(data.today.format(WEEKDAY).uppercase(), style = TextStyle(color = W.accent, fontSize = 11.sp, fontWeight = FontWeight.Bold))
                    Text(data.today.dayOfMonth.toString(), style = TextStyle(color = W.text, fontSize = 30.sp, fontWeight = FontWeight.Bold))
                    Text(data.today.format(MONTH), style = TextStyle(color = W.muted, fontSize = 11.sp))
                }
                Spacer(GlanceModifier.width(12.dp))
                Column(GlanceModifier.defaultWeight()) {
                    if (data.todays.isEmpty()) {
                        Text("Journée libre", style = TextStyle(color = W.muted, fontSize = 14.sp))
                    } else {
                        data.todays.take(3).forEach { Line(it, null, bright = true) }
                        if (data.todays.size > 3) Text("+ ${data.todays.size - 3} autres", style = TextStyle(color = W.faint, fontSize = 11.sp))
                    }
                    if (data.next.isNotEmpty()) {
                        Spacer(GlanceModifier.height(8.dp))
                        data.next.forEach { Line(it, it.date.format(SHORT), bright = false) }
                    }
                }
            }
        }
    }

    @Composable
    private fun Line(item: AgendaItem, day: String?, bright: Boolean) {
        Row(GlanceModifier.fillMaxWidth().padding(vertical = 3.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(GlanceModifier.width(3.dp).height(16.dp).cornerRadius(2.dp).background(ColorProvider(item.color))) {}
            Spacer(GlanceModifier.width(8.dp))
            Text(
                day ?: item.timeText.ifEmpty { "Jour" },
                style = TextStyle(color = W.faint, fontSize = 11.sp, fontWeight = FontWeight.Medium),
                modifier = GlanceModifier.width(44.dp),
                maxLines = 1,
            )
            Text(item.title, style = TextStyle(color = if (bright) W.text else W.muted, fontSize = 13.sp), maxLines = 1)
        }
    }
}

class AgendaWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget = AgendaWidget()
}
