package com.akashicrecords.widgets

import android.content.Context
import androidx.compose.runtime.Composable
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.glance.GlanceModifier
import androidx.glance.action.clickable
import androidx.glance.appwidget.GlanceAppWidgetReceiver
import androidx.glance.appwidget.action.actionStartActivity
import androidx.glance.background
import androidx.glance.layout.Box
import androidx.glance.layout.Column
import androidx.glance.layout.Row
import androidx.glance.layout.fillMaxHeight
import androidx.glance.layout.fillMaxSize
import androidx.glance.layout.padding
import androidx.glance.layout.width
import androidx.glance.layout.Spacer
import androidx.glance.layout.fillMaxWidth
import androidx.glance.text.FontFamily
import androidx.glance.layout.height
import androidx.glance.text.FontStyle
import androidx.glance.text.FontWeight
import androidx.glance.text.Text
import androidx.glance.text.TextStyle
import com.akashicrecords.calendar.Agenda
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.JournalEntry
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale

data class JournalData(val today: LocalDate, val entry: JournalEntry?)

// Today's journal page: its title and first lines if written, an invitation otherwise.
class JournalWidget : AkashicWidget<JournalData>() {
    override suspend fun load(context: Context, shift: Int): JournalData {
        val today = LocalDate.now()
        val entry = runCatching {
            AkashicDatabase.default(context).journalEntryDao().getAll().firstOrNull { Agenda.day(it.EntryDate) == today }
        }.getOrNull()
        return JournalData(today, entry)
    }

    // A cream paper page: blue rules across it and a red margin line, the date as an italic serif heading in ink, the
    // day's text in serif; an empty day shows the invitation.
    @Composable
    override fun Content(context: Context, data: JournalData) {
        val entry = data.entry
        WidgetCard(Material.PAPER, GlanceModifier.clickable(actionStartActivity(W.open(context, "Journaux", "Personal"))), padded = false) {
            Box(GlanceModifier.fillMaxSize()) {
                // The paper: rules every 22dp under the heading, the margin line.
                Column(GlanceModifier.fillMaxSize().padding(top = 50.dp)) {
                    repeat(12) {
                        Box(GlanceModifier.fillMaxWidth().height(1.dp).padding(horizontal = 10.dp).background(W.tile)) {}
                        Spacer(GlanceModifier.height(21.dp))
                    }
                }
                Row(GlanceModifier.fillMaxSize()) {
                    Spacer(GlanceModifier.width(30.dp))
                    Box(GlanceModifier.width(1.dp).fillMaxHeight().background(W.accent)) {}
                }
                // The writing.
                Column(GlanceModifier.fillMaxSize().padding(start = 40.dp, end = 12.dp, top = 12.dp)) {
                    Text(
                        data.today.format(DateTimeFormatter.ofPattern("EEEE d MMMM", Locale.FRENCH)).replaceFirstChar { it.uppercase() },
                        style = TextStyle(color = W.text, fontSize = 18.sp, fontFamily = FontFamily.Serif, fontStyle = FontStyle.Italic),
                        maxLines = 1,
                    )
                    Spacer(GlanceModifier.height(12.dp))
                    if (entry == null || (entry.Title.isBlank() && entry.Text.isBlank())) {
                        Text("Écrire la journée…", style = TextStyle(color = W.faint, fontSize = 15.sp, fontFamily = FontFamily.Serif, fontStyle = FontStyle.Italic))
                    } else {
                        if (entry.Title.isNotBlank()) Text(entry.Title, style = TextStyle(color = W.text, fontSize = 15.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Serif), maxLines = 1)
                        if (entry.Text.isNotBlank()) Text(entry.Text.trim(), style = TextStyle(color = W.muted, fontSize = 15.sp, fontFamily = FontFamily.Serif), maxLines = 7)
                    }
                }
            }
        }
    }

    // « Classique »: the dark card, « Journal · date » as the title, the entry's title and its first lines.
    @Composable
    override fun Classic(context: Context, data: JournalData) {
        val entry = data.entry
        ClassicCard(GlanceModifier.clickable(actionStartActivity(W.open(context, "Journaux", "Personal")))) {
            ClassicHeader("Journal · " + data.today.format(DateTimeFormatter.ofPattern("d MMMM", Locale.FRENCH)))
            Spacer(GlanceModifier.height(4.dp))
            if (entry == null || (entry.Title.isBlank() && entry.Text.isBlank())) {
                Text("Écrire la journée…", style = TextStyle(color = W.muted, fontSize = 14.sp, fontStyle = FontStyle.Italic))
            } else {
                if (entry.Title.isNotBlank()) Text(entry.Title, style = TextStyle(color = W.text, fontSize = 14.sp, fontWeight = FontWeight.Bold), maxLines = 1)
                if (entry.Text.isNotBlank()) Text(entry.Text.trim(), style = TextStyle(color = W.muted, fontSize = 12.sp), maxLines = 4)
            }
        }
    }
}

class JournalWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget = JournalWidget()
}
