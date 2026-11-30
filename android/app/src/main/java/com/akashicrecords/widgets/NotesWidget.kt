package com.akashicrecords.widgets

import android.content.Context
import android.net.Uri
import androidx.compose.runtime.Composable
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.glance.GlanceModifier
import androidx.glance.action.clickable
import androidx.glance.appwidget.GlanceAppWidgetReceiver
import androidx.glance.appwidget.action.actionStartActivity
import androidx.glance.appwidget.lazy.LazyColumn
import androidx.glance.appwidget.lazy.items
import androidx.glance.layout.Alignment
import androidx.glance.layout.Column
import androidx.glance.layout.Row
import androidx.glance.layout.Spacer
import androidx.glance.layout.fillMaxWidth
import androidx.glance.layout.height
import androidx.glance.layout.padding
import androidx.glance.text.FontWeight
import androidx.glance.text.Text
import androidx.glance.text.TextStyle
import com.akashicrecords.Launch
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.QuickNote
import com.akashicrecords.data.preview
import com.akashicrecords.journaux.NEW_LIST
import com.akashicrecords.journaux.NEW_NOTE

// ---- Notes: the latest quick notes on the home screen (pinned first), and a new note or list in one tap ----
//
// « ＋ Note » / « ＋ Liste » open the app straight on a new one; a tap on a note opens it; the title opens the list.

class NotesWidget : AkashicWidget<List<QuickNote>>() {
    override suspend fun load(context: Context, shift: Int): List<QuickNote> =
        runCatching { AkashicDatabase.default(context).quickNoteDao().getAll().take(12) }.getOrDefault(emptyList())

    // Each intent gets its own data so the launcher does not merge them into one (extras alone do not tell them apart).
    private fun open(context: Context, item: Int?) = W.open(context, "Journaux", "Notes").apply {
        if (item != null) putExtra(Launch.EXTRA_ITEM, item)
        data = Uri.parse("akashic://notes/" + (item ?: 0))
    }

    @Composable
    override fun Content(context: Context, data: List<QuickNote>) {
        WidgetCard(WidgetLook.NOTES) {
            Row(GlanceModifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text(
                    titled("Notes"), style = TextStyle(color = W.accent, fontSize = 12.sp, fontWeight = FontWeight.Bold),
                    modifier = GlanceModifier.defaultWeight().clickable(actionStartActivity(open(context, null))),
                )
                Text(
                    "＋ Note", style = TextStyle(color = W.text, fontSize = 13.sp, fontWeight = FontWeight.Bold),
                    modifier = GlanceModifier.padding(start = 8.dp).clickable(actionStartActivity(open(context, NEW_NOTE))),
                )
                Text(
                    "＋ Liste", style = TextStyle(color = W.text, fontSize = 13.sp, fontWeight = FontWeight.Bold),
                    modifier = GlanceModifier.padding(start = 10.dp).clickable(actionStartActivity(open(context, NEW_LIST))),
                )
            }
            Spacer(GlanceModifier.height(4.dp))
            if (data.isEmpty()) {
                Text("Aucune note pour l'instant.", style = TextStyle(color = W.muted, fontSize = 13.sp))
                return@WidgetCard
            }
            LazyColumn {
                items(data, itemId = { it.Id.toLong() }) { note ->
                    val (title, rest) = note.preview()
                    Column(GlanceModifier.fillMaxWidth().padding(vertical = 5.dp).clickable(actionStartActivity(open(context, note.Id)))) {
                        Text((if (note.IsPinned) "📌 " else "") + title, style = TextStyle(color = W.text, fontSize = 14.sp, fontWeight = FontWeight.Medium), maxLines = 1)
                        if (rest.isNotEmpty()) Text(rest, style = TextStyle(color = W.faint, fontSize = 11.sp), maxLines = 1)
                    }
                }
            }
        }
    }
}

class NotesWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget = NotesWidget()
}
