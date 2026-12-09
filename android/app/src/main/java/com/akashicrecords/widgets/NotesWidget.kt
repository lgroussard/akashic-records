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
import androidx.glance.text.FontFamily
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

    // Notes' look: sticky papers straight on the wallpaper (the first three, pinned first) in the section's swatches
    // (yellow, white, sage; deep versions at night), each with its glue strip at the top, a serif title (several small
    // titles: the system serif, not bitmaps) and a sans body; the last cell holds « ＋ Note » and « ☑ Liste ».
    @Composable
    override fun Content(context: Context, data: List<QuickNote>) {
        WidgetCard(Material.NOTES, padded = false, dark = Material.NOTES_DARK) {
            val notes = data.take(3)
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
            Column(modifier, verticalAlignment = Alignment.CenterVertically, horizontalAlignment = Alignment.CenterHorizontally) {
                PillButton("＋ Note", actionStartActivity(open(context, NEW_NOTE)))
                Spacer(GlanceModifier.height(8.dp))
                PillButton("☑ Liste", actionStartActivity(open(context, NEW_LIST)))
            }
            return
        }
        val (title, rest) = note.preview()
        // The swatch follows the note (its id), so a note keeps its colour from one redraw to the next.
        val (day, night) = SWATCHES[Math.floorMod(note.Id, SWATCHES.size)]
        Column(modifier.cornerRadius(6.dp).background(dn(day, night)).clickable(actionStartActivity(open(context, note.Id)))) {
            Box(GlanceModifier.fillMaxWidth().height(8.dp).background(W.accent)) {}
            Column(GlanceModifier.padding(start = 10.dp, end = 10.dp, top = 6.dp, bottom = 8.dp)) {
                Text(
                    (if (note.IsPinned) "📌 " else "") + title,
                    style = TextStyle(color = W.text, fontSize = 14.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Serif), maxLines = 2,
                )
                if (rest.isNotEmpty()) Text(rest, style = TextStyle(color = W.muted, fontSize = 12.sp), maxLines = 3, modifier = GlanceModifier.padding(top = 4.dp))
            }
        }
    }

    // Dark glass, white label: readable on any wallpaper.
    @Composable
    private fun PillButton(label: String, action: androidx.glance.action.Action) {
        Box(
            GlanceModifier.height(48.dp).cornerRadius(24.dp).background(dn(0x8C1E190A, 0x8C000000)).clickable(action).padding(horizontal = 14.dp),
            contentAlignment = Alignment.Center,
        ) { Text(label, style = TextStyle(color = ColorProvider(Color.White), fontSize = 14.sp, fontWeight = FontWeight.Medium), maxLines = 1) }
    }

    private companion object {
        /** Notes' swatches: yellow, white, sage (day / night). */
        val SWATCHES = listOf(0xFFFFF1A8 to 0xFF3A3318, 0xFFFFFFFF to 0xFF2A261E, 0xFFDDEFD8 to 0xFF1F2E1D)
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
                // 48 dp tall to touch, the label centred in it.
                Box(GlanceModifier.height(48.dp).padding(horizontal = 8.dp).clickable(actionStartActivity(open(context, NEW_NOTE))), contentAlignment = Alignment.Center) {
                    Text("＋ Note", style = TextStyle(color = W.text, fontSize = 13.sp, fontWeight = FontWeight.Bold))
                }
                Box(GlanceModifier.height(48.dp).padding(horizontal = 8.dp).clickable(actionStartActivity(open(context, NEW_LIST))), contentAlignment = Alignment.Center) {
                    Text("＋ Liste", style = TextStyle(color = W.text, fontSize = 13.sp, fontWeight = FontWeight.Bold))
                }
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
