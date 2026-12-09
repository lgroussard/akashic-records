package com.akashicrecords.reading

import android.graphics.BitmapFactory
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.sizeIn
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.media.ZoomableBitmap
import com.akashicrecords.media.rememberZoomState

/** The screen stays on while a book is open; back to the phone's own timeout once it closes. */
@Composable
internal fun KeepScreenOnWhileReading() {
    val view = LocalView.current
    DisposableEffect(view) {
        view.keepScreenOn = true
        onDispose { view.keepScreenOn = false }
    }
}

/** While shown and [enabled], the volume keys turn pages: [onTurn] gets +1 (volume down) or -1 (volume up). */
@Composable
internal fun VolumeKeysTurnPages(enabled: Boolean, onTurn: (Int) -> Unit) {
    val turn by rememberUpdatedState(onTurn)
    DisposableEffect(enabled) {
        val handler: (Int) -> Unit = { step -> turn(step) }
        ReaderKeys.turn = if (enabled) handler else null
        onDispose { if (ReaderKeys.turn === handler) ReaderKeys.turn = null }
    }
}

/** « Touches de volume pour tourner les pages », a row with a switch, for the reader's own menus. */
@Composable
internal fun VolumeKeysRow(on: Boolean, onChange: (Boolean) -> Unit) {
    Row(
        Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable { onChange(!on) }.padding(vertical = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(Modifier.weight(1f)) {
            Text("Touches de volume", fontSize = 14.sp, color = Palette.Text)
            Text("Volume bas : page suivante · volume haut : page précédente", fontSize = 12.sp, color = Palette.TextMuted)
        }
        Switch(checked = on, onCheckedChange = onChange, colors = SwitchDefaults.colors(checkedTrackColor = Palette.Accent))
    }
}

/** The bookmarks of a book, in reading order: a tap goes there, ✕ takes the bookmark away. */
@Composable
internal fun BookmarkRows(list: List<Bookmark>, onOpen: (Bookmark) -> Unit, onDelete: (Bookmark) -> Unit) {
    Text("Signets", fontSize = 14.sp, fontWeight = FontWeight.SemiBold, color = Palette.Text, modifier = Modifier.padding(start = 20.dp, end = 20.dp, top = 4.dp, bottom = 4.dp))
    if (list.isEmpty()) {
        Text(
            "Aucun signet. ☆ dans la barre du haut marque la page affichée.",
            fontSize = 13.sp, color = Palette.TextMuted, modifier = Modifier.padding(horizontal = 20.dp, vertical = 6.dp),
        )
        return
    }
    list.forEach { m ->
        Row(Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable { onOpen(m) }.padding(start = 20.dp, end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text(m.label.ifBlank { "Signet" }, fontSize = 14.sp, color = Palette.Text, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text("${(m.overall * 100).toInt()} % du livre", fontSize = 12.sp, color = Palette.TextMuted)
            }
            TextButton(onClick = { onDelete(m) }, modifier = Modifier.sizeIn(minWidth = 48.dp, minHeight = 48.dp)) { Text("✕", color = Palette.TextMuted) }
        }
    }
}

/** A picture of the book shown alone, full screen: pinch / double tap to zoom, drag to move; « ✕ Fermer » in the top bar. */
@Composable
internal fun ReaderImageViewer(image: ImageBitmap, onClose: () -> Unit) {
    BackHandler(onBack = onClose)
    val zoom = rememberZoomState(image)
    Column(Modifier.fillMaxSize().background(Color(0xFF0E0E12)).pointerInput(Unit) { awaitPointerEventScope { while (true) awaitPointerEvent() } }) {
        // (Taken as touched everywhere, so nothing reaches the page underneath.)
        Row(Modifier.fillMaxWidth().background(Palette.Surface1).padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            TextButton(onClick = onClose, modifier = Modifier.sizeIn(minWidth = 48.dp, minHeight = 48.dp)) { Text("✕ Fermer", color = Palette.Text) }
            Text("Deux doigts ou double tap pour zoomer", fontSize = 12.sp, color = Palette.TextMuted, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f).padding(start = 8.dp))
        }
        Box(Modifier.fillMaxWidth().weight(1f)) {
            ZoomableBitmap(image, zoom, Modifier.fillMaxSize(), contentDescription = "Image du livre")
        }
    }
}

/** A picture's bytes decoded with its long side at most [maxSide] px; null when it is not a bitmap (SVG…). */
internal fun decodeBookImage(bytes: ByteArray, maxSide: Int = 2048): ImageBitmap? = runCatching {
    val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
    BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
    if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return null
    var sample = 1
    while (maxOf(bounds.outWidth, bounds.outHeight) / (sample * 2) >= maxSide) sample *= 2
    BitmapFactory.decodeByteArray(bytes, 0, bytes.size, BitmapFactory.Options().apply { inSampleSize = sample })?.asImageBitmap()
}.getOrNull()

/** The PDF / comic reader's ☰ menu: its bookmarks, and the volume-keys setting. */
@OptIn(androidx.compose.material3.ExperimentalMaterial3Api::class)
@Composable
internal fun PageReaderMenu(
    bookmarks: List<Bookmark>,
    volumeOn: Boolean,
    onVolume: (Boolean) -> Unit,
    onOpen: (Bookmark) -> Unit,
    onDelete: (Bookmark) -> Unit,
    onDismiss: () -> Unit,
) {
    androidx.compose.material3.ModalBottomSheet(onDismissRequest = onDismiss, containerColor = Palette.Surface1) {
        Column(Modifier.padding(bottom = 24.dp).verticalScroll(rememberScrollState())) {
            BookmarkRows(bookmarks, onOpen, onDelete)
            androidx.compose.material3.HorizontalDivider(Modifier.padding(vertical = 8.dp), color = Palette.Surface3)
            Box(Modifier.padding(horizontal = 20.dp)) { VolumeKeysRow(volumeOn, onVolume) }
        }
    }
}
