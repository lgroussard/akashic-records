package com.akashicrecords.slot

import androidx.compose.foundation.background
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.PhotoAlbum
import com.akashicrecords.data.Style
import com.akashicrecords.data.matchingStyles
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** The sizes offered, as on the PC: name, width, height. */
private val formats = listOf(Triple("Portrait", 896, 1152), Triple("Carré", 1024, 1024), Triple("Paysage", 1152, 896))

/**
 * « Générer une image… » on an album or with none (« Tout »), in a profile slot: a sentence, a format, a number of tries, sent to the PC
 * (SlotJobs.generate: through the box, or to the PC opened on the profile); the pictures come into [album], or with no album when null.
 */
@Composable
fun SlotGenerateScreen(album: PhotoAlbum?, onClose: () -> Unit) {
    val into = if (album == null) "dans « Tout »" else "dans l'album"
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var prompt by remember { mutableStateOf("") }
    var format by remember { mutableIntStateOf(0) }
    var tries by remember { mutableIntStateOf(2) }
    var busy by remember { mutableStateOf(false) }
    var sent by remember { mutableStateOf(false) }
    var message by remember { mutableStateOf<String?>(null) }
    var styles by remember { mutableStateOf<List<Style>>(emptyList()) }
    LaunchedEffect(Unit) {
        styles = withContext(Dispatchers.IO) { runCatching { AkashicDatabase.get(context).styleDao().getAll() }.getOrDefault(emptyList()) }
    }
    val called = matchingStyles(prompt, styles)

    fun send() {
        val (_, w, h) = formats[format]
        busy = true
        message = null
        scope.launch {
            val outcome = runCatching { SlotJobs.generate(context, album?.Id, prompt, w, h, tries, called.map { it.Name }) }
                .getOrElse { SlotJobs.Outcome(it.message ?: "Échec de l'envoi.") }
            busy = false
            if (outcome.failure == null) {
                sent = true
                message = if (outcome.viaProfile)
                    "Envoyé, en attente : le PC ne fait pas encore cette demande (ouvre une fois le profil sur le PC, ou mets Akashic à jour). Les images arriveront ensuite $into."
                else "Envoyé au PC : les images arriveront $into dans quelques minutes, dès qu'Akashic y tourne."
            } else message = outcome.failure
        }
    }

    Dialog(onDismissRequest = onClose, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Column(Modifier.fillMaxSize().background(Palette.AppBg)) {
            Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = onClose) { Text("Fermer") }
                Text("Générer une image", fontWeight = FontWeight.Bold, textAlign = TextAlign.Center, modifier = Modifier.weight(1f))
                TextButton(enabled = !busy && !sent && prompt.isNotBlank(), onClick = { send() }) {
                    Text(if (busy) "Envoi…" else "Envoyer au PC")
                }
            }
            Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 14.dp)) {
                Text(
                    (if (album == null) "Sans album" else "Album « ${album.Name} »") + " · Qwen Image 2.1, à partir de la phrase seule. Le PC fait les images, elles arrivent $into.",
                    fontSize = 12.sp, color = Palette.TextMuted, modifier = Modifier.padding(vertical = 8.dp),
                )
                OutlinedTextField(
                    prompt, { prompt = it; if (sent) { sent = false; message = null } }, enabled = !busy, minLines = 3, maxLines = 6,
                    label = { Text("Ce que l'image doit montrer (en anglais de préférence)") },
                    modifier = Modifier.fillMaxWidth(),
                )
                // The profile's styles the sentence calls (same matching as the editor): the PC puts their words in.
                if (called.isNotEmpty()) {
                    Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(top = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                        for (s in called) Text(
                            "✓ ${s.Name}", fontSize = 13.sp, color = Palette.Accent,
                            modifier = Modifier.padding(end = 6.dp)
                                .background(Palette.Accent.copy(alpha = 0.12f), RoundedCornerShape(10.dp))
                                .padding(horizontal = 8.dp, vertical = 3.dp),
                        )
                    }
                }
                Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(top = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text("Format", fontSize = 13.sp, color = Palette.TextMuted)
                    formats.forEachIndexed { i, (name, w, h) ->
                        TextButton(enabled = !busy, onClick = { format = i }) {
                            Text(
                                (if (format == i) "✓ " else "") + "$name ($w×$h)",
                                color = if (format == i) Palette.Accent else Palette.Text,
                            )
                        }
                    }
                }
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Text("Essais", fontSize = 13.sp, color = Palette.TextMuted)
                    for (n in listOf(1, 2, 4)) TextButton(enabled = !busy, onClick = { tries = n }) {
                        Text(if (tries == n) "✓$n" else "$n", color = if (tries == n) Palette.Accent else Palette.Text)
                    }
                }
                message?.let {
                    Text(
                        it, fontSize = 13.sp, color = if (sent) Palette.TextMuted else Color(0xFFF87171),
                        modifier = Modifier.padding(vertical = 10.dp),
                    )
                }
            }
        }
    }
}
