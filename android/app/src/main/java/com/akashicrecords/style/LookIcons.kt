package com.akashicrecords.style

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.util.Base64
import androidx.compose.foundation.Image
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.vector.PathParser
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import java.io.ByteArrayOutputStream

/**
 * « Personnalisation », part 2 (docs/look-tweaks/SPEC.md §7.2): the icons a section or a button can take. A value is
 * « app:<name> » (one of [all], the same path data as the PC's LookIcons.cs), « emoji:<text> » or « img:<base64 PNG> »
 * (the user's own picture, 96×96).
 */
object LookIcons {
    data class AppIcon(val name: String, val label: String, val path: String)

    /** 24×24, drawn as strokes (keep in step with LookIcons.cs). */
    val all = listOf(
        AppIcon("livre", "Livre", "M4 19V6a2 2 0 0 1 2-2h12v15H6a2 2 0 0 0-2 2M8 8h6"),
        AppIcon("cuisine", "Cuisine", "M12 3v18M5 8c0 4 3 6 7 6c4 0 7-2 7-6M8 21h8"),
        AppIcon("horloge", "Horloge", "M20 12a8 8 0 1 1-16 0a8 8 0 1 1 16 0M12 7v5l3 2"),
        AppIcon("courbe", "Courbe", "M3 20l6-6l4 4l8-9M15 9h6v6"),
        AppIcon("calendrier", "Calendrier", "M6 5h12a2 2 0 0 1 2 2v11a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2zM4 10h16M9 3v4M15 3v4"),
        AppIcon("musique", "Musique", "M9 18V6l11-2v12M9 18a3 3 0 1 1-6 0a3 3 0 1 1 6 0M20 16a3 3 0 1 1-6 0a3 3 0 1 1 6 0"),
        AppIcon("photo", "Photo", "M5 6h14a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2zM15.5 12.5a3.5 3.5 0 1 1-7 0a3.5 3.5 0 1 1 7 0M8 6l1.5-2h5L16 6"),
        AppIcon("coeur", "Cœur", "M12 21C12 21 5 16.5 5 11a4 4 0 0 1 7-2.5a4 4 0 0 1 7 2.5c0 5.5-7 10-7 10z"),
        AppIcon("grille", "Grille", "M4 4h16v16H4zM4 9h16M9 9v11"),
        AppIcon("etoile", "Étoile", "M12 3l2.6 5.6l6 0.7l-4.5 4l1.3 6L12 16.4l-5.4 2.9l1.3-6l-4.5-4l6-0.7z"),
        AppIcon("feuille", "Feuille", "M5 20c8 0 14-6 14-16C9 4 5 10 5 20zM5 20l8-8"),
        AppIcon("document", "Document", "M6 3h9l4 4v14H6zM14 3v5h5M9 13h7M9 17h5"),
        AppIcon("sourire", "Sourire", "M21 12a9 9 0 1 1-18 0a9 9 0 1 1 18 0M8 14c1 1.3 2.3 2 4 2c1.7 0 3-0.7 4-2M9 9h0.01M15 9h0.01"),
        AppIcon("maison", "Maison", "M3 11l9-7l9 7v9H3zM9 20v-6h6v6"),
        AppIcon("eclat", "Éclat", "M12 2v4M12 18v4M2 12h4M18 12h4M5 5l3 3M16 16l3 3M5 19l3-3M16 8l3-3"),
        AppIcon("tasse", "Tasse", "M4 8h12v6a5 5 0 0 1-5 5H9a5 5 0 0 1-5-5zM16 10h2a2 2 0 0 1 0 4h-2M8 3v2M12 3v2"),
    )

    const val IMAGE_SIZE = 96
    const val MAX_IMAGE_CHARS = 48 * 1024

    fun valid(value: String?): Boolean = when {
        value == null -> false
        value.startsWith("app:") -> all.any { it.name == value.substring(4) }
        value.startsWith("emoji:") -> value.length in 7..(6 + 16)
        value.startsWith("img:") -> value.length in 5..(4 + MAX_IMAGE_CHARS)
        else -> false
    }

    private val vectors = HashMap<String, ImageVector>()

    fun vector(name: String): ImageVector? = vectors.getOrPut(name) {
        val icon = all.firstOrNull { it.name == name } ?: return null
        ImageVector.Builder(name = name, defaultWidth = 24.dp, defaultHeight = 24.dp, viewportWidth = 24f, viewportHeight = 24f)
            .addPath(
                pathData = PathParser().parsePathString(icon.path).toNodes(),
                fill = null, stroke = SolidColor(Color.Black), strokeLineWidth = 1.8f,
                strokeLineCap = StrokeCap.Round, strokeLineJoin = StrokeJoin.Round,
            ).build()
    }

    /** « Ma propre image » : the picture's centre square as a 96×96 PNG, « img: » value; null when too large anyway. */
    fun fromBitmap(full: Bitmap): String? {
        val side = minOf(full.width, full.height)
        if (side <= 0) return null
        val square = Bitmap.createBitmap(full, (full.width - side) / 2, (full.height - side) / 2, side, side)
        for (target in listOf(IMAGE_SIZE, 72, 56)) {
            val small = Bitmap.createScaledBitmap(square, target, target, true)
            val bytes = ByteArrayOutputStream().use { out -> small.compress(Bitmap.CompressFormat.PNG, 100, out); out.toByteArray() }
            if (small !== square) small.recycle()
            val text = Base64.encodeToString(bytes, Base64.NO_WRAP)
            if (text.length <= MAX_IMAGE_CHARS) return "img:$text"
        }
        return null
    }
}

/** An icon value drawn [size] square: app icons in [tint], emoji and pictures in their own colours. Nothing when the
 * value isn't one this version knows. */
@Composable
fun LookIcon(value: String?, tint: Color, size: Dp, modifier: Modifier = Modifier) {
    if (!LookIcons.valid(value)) return
    val v = value!!
    when {
        v.startsWith("app:") -> LookIcons.vector(v.substring(4))?.let { Icon(it, contentDescription = null, tint = tint, modifier = modifier.size(size)) }
        v.startsWith("emoji:") -> Box(modifier.size(size), contentAlignment = Alignment.Center) {
            val sp = with(LocalDensity.current) { (size * 0.8f).toSp() }
            Text(v.substring(6), fontSize = sp, maxLines = 1)
        }
        else -> {
            val image = remember(v) {
                runCatching {
                    val bytes = Base64.decode(v.substring(4), Base64.DEFAULT)
                    BitmapFactory.decodeByteArray(bytes, 0, bytes.size)?.asImageBitmap()
                }.getOrNull()
            } ?: return
            Image(image, contentDescription = null, contentScale = ContentScale.Crop, modifier = modifier.size(size).clip(RoundedCornerShape(size * 0.22f)))
        }
    }
}
