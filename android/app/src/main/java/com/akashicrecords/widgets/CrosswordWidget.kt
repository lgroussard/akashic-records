package com.akashicrecords.widgets

import android.content.Context
import android.graphics.Bitmap
import androidx.compose.runtime.Composable
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.glance.GlanceModifier
import androidx.glance.Image
import androidx.glance.ImageProvider
import androidx.glance.action.clickable
import androidx.glance.appwidget.GlanceAppWidgetReceiver
import androidx.glance.appwidget.LinearProgressIndicator
import androidx.glance.appwidget.action.actionStartActivity
import androidx.glance.appwidget.cornerRadius
import androidx.glance.layout.Alignment
import androidx.glance.layout.Column
import androidx.glance.layout.ContentScale
import androidx.glance.layout.Row
import androidx.glance.layout.Spacer
import androidx.glance.layout.fillMaxWidth
import androidx.glance.layout.height
import androidx.glance.layout.size
import androidx.glance.layout.width
import androidx.glance.text.FontFamily
import androidx.glance.text.FontStyle
import androidx.glance.text.FontWeight
import androidx.glance.text.Text
import androidx.glance.text.TextStyle
import com.akashicrecords.Launch
import com.akashicrecords.crossword.Puzzle
import com.akashicrecords.crossword.Thumbnail
import com.akashicrecords.data.AkashicDatabase

// ---- Jeux → Mots croisés: the grid in progress, at a glance ----
//
// Its picture (squares already filled in blue), name and progress; a tap opens it where it was left. With no grid in
// progress, a tap opens the crosswords to start a new one.
data class CrosswordData(val id: Int?, val title: String, val share: Float, val thumb: Bitmap?, val finishedCount: Int)

class CrosswordWidget : AkashicWidget<CrosswordData>() {
    override suspend fun load(context: Context, shift: Int): CrosswordData {
        val games = runCatching { AkashicDatabase.default(context).crosswordGameDao().getAll() }.getOrDefault(emptyList())
        val finished = games.count { it.CompletedAt != null }
        val g = games.firstOrNull { it.CompletedAt == null } ?: return CrosswordData(null, "", 0f, null, finished)
        // « Classique »: the app's own thumbnail, as it first was; otherwise the newspaper grid.
        val thumb = runCatching {
            val puzzle = Puzzle.fromJson(g.PuzzleJson)
            if (classicLook(context)) Thumbnail.render(puzzle, g.Progress, 270) else newsprint(puzzle, g.Progress, 300)
        }.getOrNull()
        return CrosswordData(g.Id, g.Title, Thumbnail.filled(g.Progress), thumb, finished)
    }

    @Composable
    override fun Content(context: Context, data: CrosswordData) {
        val open = W.open(context, "Jeux", "Crosswords").apply { data.id?.let { putExtra(Launch.EXTRA_ITEM, it) } }
        WidgetCard(Material.NEWSPRINT, GlanceModifier.clickable(actionStartActivity(open))) {
            WidgetHeader("Mots croisés")
            Spacer(GlanceModifier.height(6.dp))
            if (data.id == null) {
                Text("Pas de grille en cours", style = TextStyle(color = W.text, fontSize = 15.sp))
                Text(
                    if (data.finishedCount > 0) "${data.finishedCount} grille(s) terminée(s) · touche pour en commencer une"
                    else "Touche pour commencer une grille",
                    style = TextStyle(color = W.muted, fontSize = 13.sp),
                )
                return@WidgetCard
            }
            Row(GlanceModifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                data.thumb?.let {
                    Image(ImageProvider(it), contentDescription = null, contentScale = ContentScale.Fit, modifier = GlanceModifier.size(104.dp).cornerRadius(6.dp))
                    Spacer(GlanceModifier.width(12.dp))
                }
                Column(GlanceModifier.defaultWeight()) {
                    Text("${(data.share * 100).toInt()} %", style = TextStyle(color = W.text, fontSize = 32.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Serif))
                    Text(data.title, style = TextStyle(color = W.muted, fontSize = 13.sp, fontFamily = FontFamily.Serif, fontStyle = FontStyle.Italic), maxLines = 1)
                    Text("touche pour reprendre", style = TextStyle(color = W.muted, fontSize = 12.sp), maxLines = 1)
                    Spacer(GlanceModifier.height(6.dp))
                    LinearProgressIndicator(progress = data.share, modifier = GlanceModifier.fillMaxWidth().height(4.dp), color = W.accent, backgroundColor = W.tile)
                }
            }
        }
    }

    // « Classique »: the dark card, a small thumbnail beside the name and the percentage in words.
    @Composable
    override fun Classic(context: Context, data: CrosswordData) {
        val open = W.open(context, "Jeux", "Crosswords").apply { data.id?.let { putExtra(Launch.EXTRA_ITEM, it) } }
        ClassicCard(GlanceModifier.clickable(actionStartActivity(open))) {
            ClassicHeader("Mots croisés")
            Spacer(GlanceModifier.height(6.dp))
            if (data.id == null) {
                Text("Pas de grille en cours", style = TextStyle(color = W.text, fontSize = 15.sp))
                Text(
                    if (data.finishedCount > 0) "${data.finishedCount} grille(s) terminée(s) · touche pour en commencer une"
                    else "Touche pour commencer une grille",
                    style = TextStyle(color = W.muted, fontSize = 12.sp),
                )
                return@ClassicCard
            }
            Row(GlanceModifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                data.thumb?.let {
                    Image(ImageProvider(it), contentDescription = null, contentScale = ContentScale.Fit, modifier = GlanceModifier.size(72.dp).cornerRadius(6.dp))
                    Spacer(GlanceModifier.width(12.dp))
                }
                Column(GlanceModifier.defaultWeight()) {
                    Text(data.title, style = TextStyle(color = W.text, fontSize = 15.sp, fontWeight = FontWeight.Bold), maxLines = 1)
                    Text("${(data.share * 100).toInt()} % rempli · touche pour reprendre", style = TextStyle(color = W.muted, fontSize = 12.sp), maxLines = 2)
                    Spacer(GlanceModifier.height(6.dp))
                    LinearProgressIndicator(progress = data.share, modifier = GlanceModifier.fillMaxWidth().height(4.dp), color = W.accent, backgroundColor = W.faint)
                }
            }
        }
    }
}

class CrosswordWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget = CrosswordWidget()
}

/** The grid as printed in a newspaper: black lines and squares, white squares, the letters already found in ink. */
private fun newsprint(puzzle: Puzzle, progress: String, sizePx: Int): Bitmap {
    val cell = sizePx / maxOf(puzzle.rows, puzzle.cols)
    val bitmap = Bitmap.createBitmap(cell * puzzle.cols + 2, cell * puzzle.rows + 2, Bitmap.Config.ARGB_8888)
    val canvas = android.graphics.Canvas(bitmap)
    val fill = android.graphics.Paint(android.graphics.Paint.ANTI_ALIAS_FLAG)
    val letter = android.graphics.Paint(android.graphics.Paint.ANTI_ALIAS_FLAG).apply {
        color = 0xFF22224A.toInt(); textAlign = android.graphics.Paint.Align.CENTER; textSize = cell * 0.7f
        typeface = android.graphics.Typeface.create(android.graphics.Typeface.SERIF, android.graphics.Typeface.BOLD)
    }
    val lines = progress.split('\n')
    canvas.drawColor(0xFF1A1A1A.toInt())
    for (r in 0 until puzzle.rows) for (c in 0 until puzzle.cols) {
        if (puzzle.isBlack(r, c)) continue
        fill.color = 0xFFFFFFFF.toInt()
        val left = c * cell + 2f
        val top = r * cell + 2f
        canvas.drawRect(left, top, left + cell - 2f, top + cell - 2f, fill)
        val ch = lines.getOrNull(r)?.getOrNull(c) ?: '.'
        if (ch in 'A'..'Z') canvas.drawText(ch.toString(), left + (cell - 2f) / 2, top + cell * 0.75f, letter)
    }
    return bitmap
}
