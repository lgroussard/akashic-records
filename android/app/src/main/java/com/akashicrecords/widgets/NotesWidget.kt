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
import androidx.glance.appwidget.cornerRadius
import androidx.glance.background
import androidx.glance.layout.Alignment
import androidx.glance.layout.Box
import androidx.glance.layout.size
import androidx.glance.layout.width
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

    // Tiles, two per row like notes pinned to a board (the first six, pinned first), and two round buttons for a
    // new note or list.
    @Composable
    override fun Content(context: Context, data: List<QuickNote>) {
        WidgetCard {
            Row(GlanceModifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                WidgetHeader("Notes", GlanceModifier.defaultWeight().clickable(actionStartActivity(open(context, null))))
                RoundButton("＋", actionStartActivity(open(context, NEW_NOTE)))
                Spacer(GlanceModifier.width(8.dp))
                RoundButton("☑", actionStartActivity(open(context, NEW_LIST)))
            }
            Spacer(GlanceModifier.height(8.dp))
            if (data.isEmpty()) {
                Text("Aucune note. ＋ pour en écrire une.", style = TextStyle(color = W.muted, fontSize = 13.sp))
                return@WidgetCard
            }
            data.take(6).chunked(2).forEach { pair ->
                Row(GlanceModifier.fillMaxWidth().padding(bottom = 6.dp)) {
                    Tile(context, pair[0], GlanceModifier.defaultWeight())
                    Spacer(GlanceModifier.width(6.dp))
                    if (pair.size > 1) Tile(context, pair[1], GlanceModifier.defaultWeight()) else Spacer(GlanceModifier.defaultWeight())
                }
            }
        }
    }

    @Composable
    private fun RoundButton(label: String, action: androidx.glance.action.Action) {
        Box(
            GlanceModifier.size(32.dp).cornerRadius(16.dp).background(W.tile).clickable(action),
            contentAlignment = Alignment.Center,
        ) { Text(label, style = TextStyle(color = W.text, fontSize = 16.sp, fontWeight = FontWeight.Bold)) }
    }

    @Composable
    private fun Tile(context: Context, note: QuickNote, modifier: GlanceModifier) {
        val (title, rest) = note.preview()
        Column(modifier.height(72.dp).cornerRadius(12.dp).background(W.tile).padding(horizontal = 10.dp, vertical = 8.dp).clickable(actionStartActivity(open(context, note.Id)))) {
            Text((if (note.IsPinned) "• " else "") + title, style = TextStyle(color = W.text, fontSize = 13.sp, fontWeight = FontWeight.Bold), maxLines = 1)
            if (rest.isNotEmpty()) Text(rest, style = TextStyle(color = W.muted, fontSize = 11.sp), maxLines = 2)
        }
    }
}

class NotesWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget = NotesWidget()
}
