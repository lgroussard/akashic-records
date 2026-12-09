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
import androidx.glance.layout.fillMaxSize
import androidx.glance.layout.fillMaxWidth
import androidx.glance.layout.padding
import androidx.glance.layout.height
import androidx.glance.layout.size
import androidx.glance.layout.width
import androidx.glance.text.FontFamily
import androidx.glance.text.FontStyle
import androidx.glance.text.FontWeight
import androidx.glance.text.Text
import androidx.glance.text.TextStyle
import com.akashicrecords.Launch
import com.akashicrecords.crossword.CrosswordLogic
import com.akashicrecords.crossword.PlayMeta
import com.akashicrecords.crossword.Puzzle
import com.akashicrecords.crossword.Thumbnail
import com.akashicrecords.data.AkashicDatabase

// ---- Jeux → Mots croisés: today's grid (« Grille du jour ») when there is one, else the grid in progress ----
//
// Its picture (squares already filled in blue), name, progress and the clue where it was left (« 4 horiz. · … (5) »);
// a tap opens it there. With no grid, a tap opens the crosswords to start a new one.
data class CrosswordData(
    val id: Int?, val title: String, val share: Float, val thumb: Bitmap?, val finishedCount: Int,
    val clue: String? = null, val done: String? = null,
)

class CrosswordWidget : AkashicWidget<CrosswordData>() {
    override suspend fun load(context: Context, shift: Int): CrosswordData {
        val games = runCatching { AkashicDatabase.default(context).crosswordGameDao().getAll() }.getOrDefault(emptyList())
        val finished = games.count { it.CompletedAt != null }
        val today = java.time.LocalDate.now()
        val g = games.firstOrNull { CrosswordLogic.isDailyOf(it.Source, it.CreatedAt, today) }
            ?: games.firstOrNull { it.CompletedAt == null } ?: return CrosswordData(null, "", 0f, null, finished)
        val puzzle = runCatching { Puzzle.fromJson(g.PuzzleJson) }.getOrNull()
        // « Classique »: the app's own thumbnail, as it first was; otherwise the newspaper grid, in the current theme's
        // inks (a bitmap in several colours cannot be a day / night pair: drawn for the theme of the moment).
        val thumb = runCatching {
            if (classicLook(context)) Thumbnail.render(puzzle!!, g.Progress, 270) else newsprint(puzzle!!, g.Progress, 300, widgetIsDark(context))
        }.getOrNull()
        val meta = PlayMeta.read(g.PuzzleJson)
        val clue = if (g.CompletedAt != null || puzzle == null) null else runCatching {
            val lines = g.Progress.split('\n')
            val letters = (0 until puzzle.rows).flatMap { r -> (0 until puzzle.cols).map { c -> lines.getOrNull(r)?.getOrNull(c) ?: '.' } }
            CrosswordLogic.clueOf(puzzle, CrosswordLogic.resume(puzzle, letters, meta.cursor))?.let(CrosswordLogic::clueLine)
        }.getOrNull()
        val done = if (g.CompletedAt != null) CrosswordLogic.finishedLabel(meta) else null
        return CrosswordData(g.Id, g.Title, Thumbnail.filled(g.Progress), thumb, finished, clue, done)
    }

    companion object {
        /** Redrawn after a grid was played (the play screen calls it on leaving). */
        suspend fun refresh(context: Context) {
            runCatching {
                androidx.glance.appwidget.GlanceAppWidgetManager(context).getGlanceIds(CrosswordWidget::class.java).forEach { id ->
                    androidx.glance.appwidget.state.updateAppWidgetState(context, id) { it[TICK] = System.nanoTime() }
                    CrosswordWidget().update(context, id)
                }
            }
        }
    }

    // Mots croisés' newspaper: white card (near black at night), the grid as printed, then « MOTS CROISÉS », the
    // share filled large and the grid's name in italic — both in Fraunces, drawn with the bundled font.
    @Composable
    override fun Content(context: Context, data: CrosswordData) {
        val open = W.open(context, "Jeux", "Crosswords").apply { data.id?.let { putExtra(Launch.EXTRA_ITEM, it) } }
        WidgetCard(Material.CROSSWORD, GlanceModifier.clickable(actionStartActivity(open)), dark = Material.CROSSWORD_DARK) {
            if (data.id == null) {
                WidgetHeader("Mots croisés", color = W.muted)
                Spacer(GlanceModifier.height(6.dp))
                DisplayTitle(context, "Pas de grille en cours", Face.FRAUNCES, 18f, W.text, maxWidthDp = 240)
                Text(
                    if (data.finishedCount > 0) "${data.finishedCount} grille(s) terminée(s) · touche pour en commencer une"
                    else "Touche pour commencer une grille",
                    style = TextStyle(color = W.muted, fontSize = 13.sp),
                )
                return@WidgetCard
            }
            Row(GlanceModifier.fillMaxSize(), verticalAlignment = Alignment.CenterVertically) {
                data.thumb?.let {
                    Image(ImageProvider(it), contentDescription = null, contentScale = ContentScale.Fit, modifier = GlanceModifier.size(116.dp))
                    Spacer(GlanceModifier.width(14.dp))
                }
                Column(GlanceModifier.defaultWeight()) {
                    WidgetHeader("Mots croisés", color = W.muted)
                    DisplayTitle(context, if (data.done != null) "✓" else "${(data.share * 100).toInt()} %", Face.FRAUNCES, 36f, W.text, maxWidthDp = 140)
                    if (data.title.isNotBlank()) DisplayTitle(context, data.title, Face.FRAUNCES_ITALIC, 14f, W.muted, maxWidthDp = 170)
                    Text(data.clue ?: data.done ?: "toucher pour reprendre", style = TextStyle(color = W.muted, fontSize = 12.sp), maxLines = 2, modifier = GlanceModifier.padding(top = 6.dp))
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
                    Text(data.done ?: data.clue ?: "${(data.share * 100).toInt()} % rempli · touche pour reprendre", style = TextStyle(color = W.muted, fontSize = 12.sp), maxLines = 2)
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

/** The grid as printed in a newspaper: black lines and squares, white squares, the letters already found in blue ink;
 *  [dark]: grey lines, near-black squares, charcoal squares to fill, the letters in a lighter blue. */
private fun newsprint(puzzle: Puzzle, progress: String, sizePx: Int, dark: Boolean): Bitmap {
    val cell = sizePx / maxOf(puzzle.rows, puzzle.cols)
    val bitmap = Bitmap.createBitmap(cell * puzzle.cols + 2, cell * puzzle.rows + 2, Bitmap.Config.ARGB_8888)
    val canvas = android.graphics.Canvas(bitmap)
    val fill = android.graphics.Paint(android.graphics.Paint.ANTI_ALIAS_FLAG)
    val letter = android.graphics.Paint(android.graphics.Paint.ANTI_ALIAS_FLAG).apply {
        color = (if (dark) 0xFF8FB0FF else 0xFF1E4FB0).toInt(); textAlign = android.graphics.Paint.Align.CENTER; textSize = cell * 0.62f
        typeface = android.graphics.Typeface.DEFAULT_BOLD
    }
    val lines = progress.split('\n')
    canvas.drawColor((if (dark) 0xFF8A8F96 else 0xFF111111).toInt())
    for (r in 0 until puzzle.rows) for (c in 0 until puzzle.cols) {
        val black = puzzle.isBlack(r, c)
        if (black && !dark) continue
        fill.color = (if (black) 0xFF07080A else if (dark) 0xFF23262B else 0xFFFFFFFF).toInt()
        val left = c * cell + 2f
        val top = r * cell + 2f
        canvas.drawRect(left, top, left + cell - 2f, top + cell - 2f, fill)
        if (black) continue
        val ch = lines.getOrNull(r)?.getOrNull(c) ?: '.'
        if (ch in 'A'..'Z') canvas.drawText(ch.toString(), left + (cell - 2f) / 2, top + cell * 0.75f, letter)
    }
    return bitmap
}
