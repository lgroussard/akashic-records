package com.akashicrecords.widgets

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Typeface
import android.text.Layout
import android.text.StaticLayout
import android.text.TextPaint
import android.text.TextUtils
import android.util.LruCache
import androidx.compose.runtime.Composable
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.res.ResourcesCompat
import androidx.glance.ColorFilter
import androidx.glance.GlanceModifier
import androidx.glance.Image
import androidx.glance.ImageProvider
import androidx.glance.layout.ContentScale
import androidx.glance.layout.height
import androidx.glance.text.FontFamily
import androidx.glance.text.FontStyle
import androidx.glance.text.Text
import androidx.glance.text.TextStyle
import androidx.glance.unit.ColorProvider
import com.akashicrecords.R
import kotlin.math.ceil

/**
 * Short display titles in the app's bundled fonts (Glance only knows the system families): the text is drawn once in
 * white into a small bitmap, then shown tinted with the section's ink — one bitmap serves light and dark (the tint is
 * a day / night pair). Sized for the screen density and the system font scale, cached (a few hundred KB at most).
 * Longer text (verses, the day's page, lists) stays in the system serif / sans, which can wrap and scale.
 */
internal enum class Face(val font: Int, val italic: Boolean, val fallback: FontFamily) {
    YOUNG_SERIF(R.font.young_serif_regular, false, FontFamily.Serif),
    FRAUNCES(R.font.fraunces_regular, false, FontFamily.Serif),
    /** No italic file is bundled: slanted like the platform's synthetic italic (as the app does). */
    FRAUNCES_ITALIC(R.font.fraunces_regular, true, FontFamily.Serif),
}

internal object TitleArt {
    class Art(val bitmap: Bitmap, val heightDp: Float)

    private val cache = object : LruCache<String, Art>(1024 * 1024) {
        override fun sizeOf(key: String, value: Art) = value.bitmap.byteCount
    }
    private val faces = HashMap<Int, Typeface>()

    private fun typeface(context: Context, res: Int): Typeface? = synchronized(faces) {
        faces[res] ?: runCatching { ResourcesCompat.getFont(context, res) }.getOrNull()?.also { faces[res] = it }
    }

    /** [text] in [face] at [sizeSp], at most [maxWidthDp] wide on [maxLines] lines (ellipsised); null if it can't be drawn. */
    fun render(context: Context, text: String, face: Face, sizeSp: Float, maxWidthDp: Int, maxLines: Int = 1): Art? {
        if (text.isBlank()) return null
        val metrics = context.resources.displayMetrics
        val density = metrics.density
        // The user's text size, within reason (the bitmap does not reflow like text would).
        val scale = context.resources.configuration.fontScale.coerceIn(0.85f, 1.3f)
        val key = "${face.name}|$sizeSp|$maxWidthDp|$maxLines|$density|$scale|$text"
        cache.get(key)?.let { return it }
        return runCatching {
            val tf = typeface(context, face.font) ?: return null
            val paint = TextPaint(TextPaint.ANTI_ALIAS_FLAG).apply {
                color = android.graphics.Color.WHITE
                typeface = tf
                textSize = sizeSp * density * scale
                if (face.italic) textSkewX = -0.2f
            }
            val maxW = (maxWidthDp * density).toInt().coerceAtLeast(1)
            val layout = StaticLayout.Builder.obtain(text, 0, text.length, paint, maxW)
                .setAlignment(Layout.Alignment.ALIGN_NORMAL)
                .setIncludePad(true)
                .setMaxLines(maxLines)
                .setEllipsize(TextUtils.TruncateAt.END)
                .build()
            // Room for the slant of a synthetic italic on the right.
            val slant = if (face.italic) paint.textSize * 0.22f else 0f
            var w = 0f
            for (i in 0 until layout.lineCount) w = maxOf(w, layout.getLineWidth(i))
            val bw = ceil(w + slant).toInt().coerceIn(1, maxW + slant.toInt() + 1)
            val bh = layout.height.coerceAtLeast(1)
            val bitmap = Bitmap.createBitmap(bw, bh, Bitmap.Config.ARGB_8888)
            layout.draw(Canvas(bitmap))
            Art(bitmap, bh / density).also { cache.put(key, it) }
        }.getOrNull()
    }
}

/**
 * A display title drawn in the bundled [face] (see [TitleArt]), tinted [color]. Falls back to the system [Face.fallback]
 * in Glance text when it can't be drawn.
 */
@Composable
internal fun DisplayTitle(
    context: Context, text: String, face: Face, sizeSp: Float, color: ColorProvider,
    modifier: GlanceModifier = GlanceModifier, maxWidthDp: Int = 260, maxLines: Int = 1,
) {
    val art = TitleArt.render(context, text, face, sizeSp, maxWidthDp, maxLines)
    if (art == null) {
        Text(
            text, maxLines = maxLines, modifier = modifier,
            style = TextStyle(color = color, fontSize = sizeSp.sp, fontFamily = face.fallback, fontStyle = if (face.italic) FontStyle.Italic else FontStyle.Normal),
        )
        return
    }
    // Wrap width (the bitmap's own, capped by the parent: Fit then scales it down), the height of the drawn lines.
    Image(
        ImageProvider(art.bitmap), contentDescription = text, contentScale = ContentScale.Fit,
        colorFilter = ColorFilter.tint(color), modifier = modifier.height(art.heightDp.dp),
    )
}
