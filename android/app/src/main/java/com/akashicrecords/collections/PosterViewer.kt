package com.akashicrecords.collections

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.media.ZoomableLocalImage
import com.akashicrecords.media.rememberZoomState

/**
 * A poster or cover shown large (pinch, double tap, drag), the title and « Fermer » in the bar above, the actions
 * ([actions]: label → what it does, e.g. « Choisir une image », « Chercher en ligne ») in the bar under it — never over
 * the picture. With no picture yet ([path] null), only the bars: the actions are how one gets a picture.
 * The same in both looks (a dark viewer, light ink: well over 4.5:1).
 */
@Composable
internal fun PosterViewer(title: String, path: String?, actions: List<Pair<String, () -> Unit>>, onDismiss: () -> Unit) {
    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Column(Modifier.fillMaxSize().background(Color(0xFF0E0E14))) {
            Row(Modifier.fillMaxWidth().statusBarsPadding().padding(horizontal = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                Text(
                    title, color = Color.White, fontWeight = FontWeight.SemiBold, fontSize = 16.sp, maxLines = 2,
                    overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f).padding(start = 8.dp),
                )
                TextButton(onClick = onDismiss, modifier = Modifier.heightIn(min = 48.dp)) { Text("✕ Fermer", color = Color.White) }
            }
            Box(Modifier.weight(1f).fillMaxWidth(), contentAlignment = Alignment.Center) {
                if (path != null) ZoomableLocalImage(path, rememberZoomState(path), Modifier.fillMaxSize())
                else Text("Pas encore d'affiche.", color = Color(0xFFCCCCD6))
            }
            Row(
                Modifier.fillMaxWidth().navigationBarsPadding().padding(8.dp),
                horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.CenterHorizontally),
            ) {
                actions.forEach { (label, action) ->
                    TextButton(onClick = action, modifier = Modifier.heightIn(min = 48.dp)) { Text(label, color = Color(0xFF9CC2FF), fontWeight = FontWeight.SemiBold) }
                }
            }
        }
    }
}
