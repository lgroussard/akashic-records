package com.akashicrecords.media

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * « Versions » in the editor's bar: the line from the original to the current picture (numbered), then the other
 * tries, as small thumbnails. A tap on one gives it to [onPick] (the current one only with [allowCurrent]); a version only on the
 * hub shows ☁ instead of its picture. The border marks [selected] when given, else the current version.
 * [colors] are the editor's: the classic Palette, or the calling section's tokens in the Nouveau look.
 */
@Composable
internal fun VersionStrip(versions: List<ImageEdits.Version>, enabled: Boolean, allowCurrent: Boolean = false, selected: String? = null, colors: VersionStripColors = VersionStripColors(), onPick: (ImageEdits.Version) -> Unit) {
    LazyRow(contentPadding = PaddingValues(horizontal = 8.dp, vertical = 4.dp)) {
        items(versions, key = { it.path }) { v ->
            val thumb by produceState<ImageBitmap?>(null, v.path) {
                value = withContext(Dispatchers.IO) {
                    v.file?.let { f -> runCatching { ImageEdits.decodeUpright(f, 192)?.asImageBitmap() }.getOrNull() }
                }
            }
            Column(
                Modifier.padding(end = 6.dp)
                    .border(BorderStroke(2.dp, if (if (selected != null) v.path == selected else v.current) colors.accent else Color.Transparent), RoundedCornerShape(4.dp))
                    .clickable(enabled = enabled && (allowCurrent || !v.current)) { onPick(v) }
                    .padding(3.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                Box(Modifier.size(64.dp).background(colors.tile), contentAlignment = Alignment.Center) {
                    val t = thumb
                    if (t != null) Image(t, null, Modifier.size(64.dp), contentScale = ContentScale.Fit)
                    else Text(if (v.file == null) "☁" else "…", color = colors.faint)
                }
                Text(
                    when { v.step == 0 -> "Original"; v.step > 0 -> "Étape ${v.step}"; else -> "Essai" },
                    fontSize = 12.sp, color = if (v.current) colors.accent else colors.muted,
                )
            }
        }
    }
}

/** The strip's colours (defaults: the classic Palette). */
internal data class VersionStripColors(
    val accent: Color = Palette.Accent,
    val tile: Color = Palette.Surface2,
    val muted: Color = Palette.TextMuted,
    val faint: Color = Palette.TextFaint,
)
