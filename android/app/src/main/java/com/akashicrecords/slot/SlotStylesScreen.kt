package com.akashicrecords.slot

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Style
import com.akashicrecords.data.layerCount
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** « Styles » in a profile slot: the list only, read from the slot's database; they are added and changed on the PC. */
@Composable
fun SlotStylesScreen(onClose: () -> Unit) {
    val context = LocalContext.current
    var styles by remember { mutableStateOf<List<Style>?>(null) }
    LaunchedEffect(Unit) {
        styles = withContext(Dispatchers.IO) { runCatching { AkashicDatabase.get(context).styleDao().getAll() }.getOrDefault(emptyList()) }
    }
    Dialog(onDismissRequest = onClose, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Column(Modifier.fillMaxSize().background(Palette.AppBg)) {
            Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = onClose) { Text("Fermer") }
                Text("Styles", fontWeight = FontWeight.Bold, textAlign = TextAlign.Center, modifier = Modifier.weight(1f))
                Spacer(Modifier.width(72.dp))
            }
            Column(Modifier.fillMaxSize().padding(horizontal = 14.dp)) {
                Text("Les styles se gèrent sur le PC.", fontSize = 12.sp, color = Palette.TextMuted, modifier = Modifier.padding(vertical = 8.dp))
                LazyColumn(Modifier.fillMaxWidth().weight(1f)) {
                    if (styles?.isEmpty() == true) item {
                        Text(
                            "Aucun style. Ajoute-les depuis le PC (Paramètres › Profil › Styles).",
                            color = Palette.TextMuted, modifier = Modifier.padding(vertical = 12.dp),
                        )
                    }
                    items(styles ?: emptyList(), key = { it.Id }) { s ->
                        Column(
                            Modifier.fillMaxWidth().padding(vertical = 3.dp).clip(RoundedCornerShape(10.dp)).background(Palette.Surface1)
                                .padding(horizontal = 12.dp, vertical = 8.dp),
                        ) {
                            Text(s.Name, fontWeight = FontWeight.Bold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Text(
                                "${s.layerCount()} fichier(s)" + if (s.Trigger.isNotBlank()) " · ${s.Trigger}" else "",
                                fontSize = 12.sp, color = Palette.TextMuted, maxLines = 2, overflow = TextOverflow.Ellipsis,
                            )
                        }
                    }
                }
            }
        }
    }
}
