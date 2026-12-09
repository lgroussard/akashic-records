package com.akashicrecords.slot

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.FilterChip
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.Palette
import com.akashicrecords.sync.HubException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private val Warn = Color(0xFFF87171)

/**
 * « Espace », in a profile slot only (Réglages): what the slot holds, on the hub and on this phone, the memory cache;
 * photos, videos and journal entries removed for good; « Vider le cache »; and « Détruire », which ends the whole slot
 * (SlotSpace) and goes back to the default root. Same content as the PC's SlotSpaceWindow.
 */
@Composable
fun SlotSpaceScreen(onClose: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var usage by remember { mutableStateOf<SlotSpace.Usage?>(null) }
    var items by remember { mutableStateOf<List<SlotSpace.Item>>(emptyList()) }
    var kind by remember { mutableStateOf(SlotSpace.Kind.Photos) }
    val selected = remember { mutableStateListOf<Pair<SlotSpace.Kind, Int>>() }
    var busy by remember { mutableStateOf(false) }
    var status by remember { mutableStateOf<String?>(null) }
    var confirmDelete by remember { mutableStateOf(false) }
    var destroying by remember { mutableStateOf(false) }

    suspend fun reload() {
        val (u, list) = withContext(Dispatchers.IO) { SlotSpace.measure(context) to SlotSpace.items(context) }
        usage = u
        items = list
        selected.retainAll { s -> list.any { it.kind to it.id == s } }
    }
    LaunchedEffect(Unit) { reload() }

    val shown = items.filter { it.kind == kind }
    val chosen = items.filter { (it.kind to it.id) in selected }

    Dialog(onDismissRequest = { if (!busy) onClose() }, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Column(Modifier.fillMaxSize().background(Palette.AppBg)) {
            Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = onClose, enabled = !busy) { Text("Fermer") }
                Text("Espace", fontWeight = FontWeight.Bold, textAlign = TextAlign.Center, modifier = Modifier.weight(1f))
                TextButton(onClick = { scope.launch { reload() } }, enabled = !busy) { Text("↻") }
            }
            Column(Modifier.padding(horizontal = 14.dp)) {
                usage?.let { Text(summary(it), fontSize = 13.sp, lineHeight = 18.sp, modifier = Modifier.padding(bottom = 8.dp)) }
                Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    listOf("Photos" to SlotSpace.Kind.Photos, "Vidéos" to SlotSpace.Kind.Videos, "Journal" to SlotSpace.Kind.JournalPictures).forEach { (label, k) ->
                        FilterChip(selected = kind == k, onClick = { kind = k }, label = { Text(label) })
                    }
                }
                Row(verticalAlignment = Alignment.CenterVertically) {
                    TextButton(onClick = {
                        val keys = shown.map { it.kind to it.id }
                        if (keys.all { it in selected }) selected.removeAll(keys) else keys.filter { it !in selected }.forEach { selected += it }
                    }, enabled = !busy && shown.isNotEmpty()) { Text("Tout sélectionner") }
                    if (chosen.isNotEmpty()) Text("${chosen.size} sélectionné(s), ${size(chosen.sumOf { it.bytes })}", fontSize = 12.sp, color = Palette.TextMuted)
                }
            }
            HorizontalDivider(color = Palette.BorderStrong)
            LazyColumn(Modifier.weight(1f).fillMaxWidth()) {
                if (shown.isEmpty()) item { Text("Rien ici.", color = Palette.TextMuted, modifier = Modifier.padding(14.dp)) }
                items(shown, key = { "${it.kind}-${it.id}" }) { item ->
                    val key = item.kind to item.id
                    Row(
                        Modifier.fillMaxWidth().clickable(enabled = !busy) { if (key in selected) selected.remove(key) else selected += key }
                            .padding(horizontal = 8.dp, vertical = 2.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Checkbox(checked = key in selected, onCheckedChange = null)
                        Spacer(Modifier.width(6.dp))
                        Column(Modifier.weight(1f)) {
                            Text(item.label.ifEmpty { "(sans titre)" }, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            val detail = listOfNotNull(
                                item.date.takeIf { it.isNotEmpty() },
                                if (item.kind == SlotSpace.Kind.JournalPictures) "${item.files} photo(s)" else null,
                                size(item.bytes),
                            ).joinToString(" · ")
                            Text(detail, fontSize = 12.sp, color = Palette.TextMuted)
                        }
                    }
                }
            }
            HorizontalDivider(color = Palette.BorderStrong)
            Column(Modifier.padding(horizontal = 14.dp, vertical = 8.dp)) {
                status?.let { Text(it, fontSize = 12.sp, color = Palette.TextMuted, modifier = Modifier.padding(bottom = 6.dp)) }
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(onClick = {
                        busy = true
                        scope.launch {
                            val (files, bytes) = withContext(Dispatchers.IO) { SlotSpace.clearCache() }
                            status = if (files == 0) "Cache vidé." else "Cache vidé ; $files copie(s) locale(s) déjà sur le serveur supprimée(s) (${size(bytes)})."
                            reload()
                            busy = false
                        }
                    }, enabled = !busy) { Text("Vider le cache") }
                    Button(onClick = { confirmDelete = true }, enabled = !busy && chosen.isNotEmpty()) { Text("Supprimer…") }
                }
                TextButton(onClick = { destroying = true }, enabled = !busy) { Text("Détruire ce profil…", color = Warn) }
            }
        }
    }

    if (confirmDelete) {
        AlertDialog(
            onDismissRequest = { confirmDelete = false },
            title = { Text("Supprimer définitivement ?") },
            text = {
                Text(
                    "${chosen.size} élément(s), ${size(chosen.sumOf { it.bytes })}. Ils disparaissent de ce téléphone, du serveur et de " +
                        "l'autre appareil. Cette action est irréversible.",
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    confirmDelete = false
                    val doomed = chosen
                    busy = true
                    status = "Suppression…"
                    scope.launch {
                        val removed = withContext(Dispatchers.IO) { runCatching { SlotSpace.deleteItems(context, doomed) }.getOrNull() }
                        if (removed == null) {
                            status = "Échec : rien n'a été supprimé."
                        } else {
                            selected.removeAll(doomed.map { it.kind to it.id })
                            com.akashicrecords.sync.SyncService.notifyDataChanged()
                            // At once: the hub's copies and the other device's rows follow now rather than at the next pace.
                            status = "$removed supprimé(s). Envoi au serveur…"
                            withContext(Dispatchers.IO) { SlotSync.runOnce(context) }
                            status = if (SlotObjects.offline) "$removed supprimé(s) ici ; le serveur suivra dès qu'il sera joignable." else "$removed supprimé(s)."
                        }
                        reload()
                        busy = false
                    }
                }) { Text("Supprimer", color = Warn) }
            },
            dismissButton = { TextButton(onClick = { confirmDelete = false }) { Text("Annuler") } },
        )
    }

    if (destroying) DestroyDialog(onDismiss = { destroying = false }, onBusy = { busy = it })
}

/** « Détruire »: the passphrase typed again (the same slot, checked by its keys) and a box ticked by hand. */
@Composable
private fun DestroyDialog(onDismiss: () -> Unit, onBusy: (Boolean) -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var text by remember { mutableStateOf("") }
    var understood by remember { mutableStateOf(false) }
    var working by remember { mutableStateOf(false) }
    var message by remember { mutableStateOf<String?>(null) }

    fun go() {
        val entered = text
        text = ""
        val slot = ProfileSlot.key() ?: return
        working = true
        onBusy(true)
        message = "Vérification…"
        scope.launch {
            val typed = withContext(Dispatchers.Default) { ProfileSlotKey.derive(entered) }
            val same = typed.sameAs(slot)
            typed.wipe()
            if (!same) {
                message = "Ce n'est pas la phrase de ce profil : rien n'a été effacé."
                working = false; onBusy(false)
                return@launch
            }
            val client = SlotSync.client
            if (client == null && !withContext(Dispatchers.IO) { SlotSpace.hubGone(context) }) {
                message = "Aucun serveur relié : rien n'a été effacé."
                working = false; onBusy(false)
                return@launch
            }
            message = "Effacement…"
            // What is typed and not saved yet goes now, before the files are deleted (nothing is written after).
            runCatching { kotlinx.coroutines.withTimeout(3_000) { com.akashicrecords.journaux.PendingEdits.flushAll() } }
            SlotSync.halt()
            val failure = withContext(Dispatchers.IO) {
                try { SlotSpace.destroy(context, client, client?.let { ComputeBox.client(context) }); null } catch (e: HubException) { e }
            }
            if (failure != null) {
                // Nothing was touched: the slot goes on as before, its passes too.
                SlotSync.resume()
                message = if (failure.status == null) "Serveur injoignable : rien n'a été effacé. Réessaie quand il le sera."
                else "Le serveur a refusé (${failure.status}) : rien n'a été effacé."
                understood = false
                working = false; onBusy(false)
                return@launch
            }
            context.findActivity()?.let { ProfileSlotSession.leaveNow(it) }
        }
    }

    AlertDialog(
        onDismissRequest = { if (!working) onDismiss() },
        title = { Text("Détruire ce profil") },
        text = {
            Column {
                Text(
                    "Efface tout ce profil, irréversiblement : ce qui est sur le serveur, puis ce qui est sur ce téléphone. Le serveur doit être " +
                        "joignable. Retape la phrase de ce profil pour confirmer.",
                    fontSize = 13.sp,
                )
                OutlinedTextField(
                    value = text, onValueChange = { text = it }, enabled = !working, singleLine = true,
                    visualTransformation = PasswordVisualTransformation(),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password, autoCorrect = false),
                    modifier = Modifier.fillMaxWidth().padding(vertical = 8.dp),
                )
                Row(Modifier.clickable(enabled = !working) { understood = !understood }, verticalAlignment = Alignment.CenterVertically) {
                    Checkbox(checked = understood, onCheckedChange = null)
                    Spacer(Modifier.width(6.dp))
                    Text(
                        "J'ai compris : tout ce profil est effacé, sur ce téléphone, sur le serveur et sur l'autre appareil. Rien ne pourra être récupéré.",
                        fontSize = 12.sp,
                    )
                }
                message?.let { Text(it, fontSize = 12.sp, color = Palette.TextMuted, modifier = Modifier.padding(top = 8.dp)) }
            }
        },
        confirmButton = {
            TextButton(onClick = { go() }, enabled = !working && understood && text.isNotEmpty()) { Text("Détruire définitivement", color = Warn) }
        },
        dismissButton = { TextButton(onClick = onDismiss, enabled = !working) { Text("Annuler") } },
    )
}

private fun summary(u: SlotSpace.Usage): String {
    val lines = ArrayList<String>()
    for (k in u.kinds) {
        if (k.onHub + k.waiting == 0) continue
        var line = "${kindName(k.kind)} : ${k.onHub} sur le serveur (${size(k.hubBytes)})"
        if (k.waiting > 0) line += ", ${k.waiting} en attente ici (${size(k.waitingBytes)})"
        lines += line
    }
    if (lines.isEmpty()) lines += "Aucun fichier."
    lines += "Sur ce téléphone : ${size(u.folderBytes)}, dont la base ${size(u.databaseBytes)}."
    lines += "En mémoire : ${u.memoryObjects} fichier(s), ${size(u.memoryBytes)}."
    lines += when {
        SlotSync.client != null && SlotObjects.hubClient == null -> "Serveur : ce profil n'y est plus, tout reste sur ce téléphone."
        SlotSync.client == null -> "Serveur : non relié, les fichiers attendent ici."
        SlotObjects.offline -> "Serveur : injoignable pour l'instant."
        else -> "Serveur : relié."
    }
    return lines.joinToString("\n")
}

private fun kindName(k: SlotSpace.Kind) = when (k) {
    SlotSpace.Kind.Photos -> "Photos"
    SlotSpace.Kind.Videos -> "Vidéos"
    SlotSpace.Kind.JournalPictures -> "Photos du journal"
    SlotSpace.Kind.Books -> "Livres"
    SlotSpace.Kind.Other -> "Autres"
}

private fun size(bytes: Long): String = when {
    bytes < 1024L * 1024 -> "${(bytes + 1023) / 1024} Ko"
    bytes < 1024L * 1024 * 1024 -> String.format(java.util.Locale.FRANCE, "%.1f Mo", bytes / (1024.0 * 1024))
    else -> String.format(java.util.Locale.FRANCE, "%.2f Go", bytes / (1024.0 * 1024 * 1024))
}
