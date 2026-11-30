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
import androidx.glance.appwidget.lazy.LazyColumn
import androidx.glance.appwidget.lazy.items
import androidx.compose.ui.graphics.Color
import androidx.glance.layout.Box
import androidx.glance.layout.fillMaxHeight
import androidx.glance.unit.ColorProvider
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

    // Yellow sticky notes straight on the wallpaper (the first four, pinned first), each with its darker glue strip at
    // the top, and a round translucent ＋ for a new note (☑ for a list).
    @Composable
    override fun Content(context: Context, data: List<QuickNote>) {
        WidgetCard(Material.STICKY, padded = false) {
            val notes = data.take(4)
            val cells: List<QuickNote?> = notes + listOf(null) // the last cell holds the buttons
            cells.chunked(2).forEach { pair ->
                Row(GlanceModifier.fillMaxWidth().defaultWeight().padding(bottom = 6.dp)) {
                    Cell(context, pair[0], GlanceModifier.defaultWeight().fillMaxHeight())
                    Spacer(GlanceModifier.width(6.dp))
                    if (pair.size > 1) Cell(context, pair[1], GlanceModifier.defaultWeight().fillMaxHeight()) else Spacer(GlanceModifier.defaultWeight())
                }
            }
        }
    }

    @Composable
    private fun Cell(context: Context, note: QuickNote?, modifier: GlanceModifier) {
        if (note == null) {
            Row(modifier, verticalAlignment = Alignment.CenterVertically, horizontalAlignment = Alignment.CenterHorizontally) {
                RoundButton("＋", actionStartActivity(open(context, NEW_NOTE)))
                Spacer(GlanceModifier.width(10.dp))
                RoundButton("☑", actionStartActivity(open(context, NEW_LIST)))
            }
            return
        }
        val (title, rest) = note.preview()
        Column(modifier.cornerRadius(2.dp).background(W.tile).clickable(actionStartActivity(open(context, note.Id)))) {
            Box(GlanceModifier.fillMaxWidth().height(10.dp).background(W.accent)) {}
            Column(GlanceModifier.padding(horizontal = 10.dp, vertical = 6.dp)) {
                Text(title, style = TextStyle(color = W.text, fontSize = 15.sp, fontWeight = FontWeight.Bold), maxLines = 2)
                if (rest.isNotEmpty()) Text(rest, style = TextStyle(color = W.muted, fontSize = 13.sp), maxLines = 3)
            }
        }
    }

    @Composable
    private fun RoundButton(label: String, action: androidx.glance.action.Action) {
        Box(
            // Dark glass, white sign: readable on a light wallpaper too (white on translucent white was not).
            GlanceModifier.size(48.dp).cornerRadius(24.dp).background(ColorProvider(Color(0xB3000000))).clickable(action),
            contentAlignment = Alignment.Center,
        ) { Text(label, style = TextStyle(color = ColorProvider(Color.White), fontSize = 20.sp, fontWeight = FontWeight.Bold)) }
    }

    // « Classique »: the dark card, « ＋ Note » / « ＋ Liste » beside the title, then the notes as a scrolling list.
    @Composable
    override fun Classic(context: Context, data: List<QuickNote>) {
        ClassicCard {
            Row(GlanceModifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text(
                    "Notes", style = TextStyle(color = W.accent, fontSize = 12.sp, fontWeight = FontWeight.Bold),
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
                return@ClassicCard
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
