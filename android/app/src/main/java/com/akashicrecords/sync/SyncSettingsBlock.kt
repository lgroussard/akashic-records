package com.akashicrecords.sync

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import kotlinx.coroutines.launch

// The "Synchronisation" block of the settings dialog: pairing with the hub, state of the last sync.
@Composable
fun SyncSettingsBlock() {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val state by SyncService.state.collectAsState()
    var url by remember { mutableStateOf(state.hubUrl) }
    var code by remember { mutableStateOf("") }
    var pairing by remember { mutableStateOf(false) }
    var message by remember { mutableStateOf<String?>(null) }
    var confirmReset by remember { mutableStateOf(false) }
    var confirmRepair by remember { mutableStateOf(false) }

    Text("Synchronisation", fontSize = 15.sp)
    Spacer(Modifier.height(4.dp))
    Text(
        "Relie ce téléphone au serveur de la maison : notes, journal, recettes, photos, calendrier et le reste suivent " +
            "entre le PC et le téléphone ; la musique se télécharge à la demande. " +
            "L'adresse et le code s'obtiennent sur le serveur ; le code ne sert qu'une fois. Fonctionne sur le Wi-Fi de la maison.",
        fontSize = 12.sp,
        color = Palette.TextMuted,
    )
    Spacer(Modifier.height(6.dp))
    // A fixed height (the text scrolls inside when longer): the fields and buttons below no longer move when the text
    // changes (« Synchronisation… » → a long report), so a tap cannot land on « Relier à nouveau » by surprise.
    Box(Modifier.fillMaxWidth().height(84.dp).verticalScroll(rememberScrollState())) {
        Text(message ?: state.text, fontSize = 12.sp, color = if (message == null && !state.isError) Palette.Text else Palette.TextMuted)
    }
    Spacer(Modifier.height(6.dp))

    // Versions set aside by a conflict (same field changed here and on another device): readable, selectable to
    // copy back by hand, and forgotten once read.
    val aside by SyncService.conflicts.collectAsState()
    LaunchedEffect(Unit) { SyncService.refreshConflicts(context) }
    aside.take(20).forEach { c ->
        val kind = AkashicCatalog.frenchName(c.entityType)
        val field = when (c.field) {
            "Text" -> "texte"; "Title" -> "titre"; "Notes" -> "notes"; "Ingredients" -> "ingrédients"
            "Instructions" -> "étapes"; "Tags" -> "étiquettes"; "Category" -> "catégorie"; "Servings" -> "portions"
            "Name" -> "nom"; "Description" -> "description"; "Content" -> "contenu"
            else -> c.field
        }
        val label = if (c.label.length > 10 && c.label[4] == '-' && c.label[7] == '-') c.label.take(10) else c.label // a journal day
        // lost_device says whose text was not kept: this phone's ("cet appareil") or another device's.
        val whose = if (c.lostDevice == "cet appareil") "ta version (cet appareil) n'a pas été retenue" else "version d'un autre appareil non retenue"
        // A row without a title is labelled by its type (« QuickNote »): the French name alone then.
        val what = if (label.isBlank() || label == c.entityType) kind else "$kind « $label »"
        Text("$what, $field : $whose (${c.createdAt})", fontSize = 12.sp, color = Palette.TextMuted)
        SelectionContainer { Text(c.lostValue.orEmpty(), fontSize = 12.sp, maxLines = 8) }
        TextButton(onClick = { scope.launch { SyncService.dismissConflict(context, c.id) } }) { Text("Lu, effacer") }
    }

    OutlinedTextField(
        url, { url = it },
        label = { Text("Adresse du serveur") },
        placeholder = { Text("http://192.168.1.200:5199") },
        singleLine = true,
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri),
        modifier = Modifier.fillMaxWidth(),
    )
    OutlinedTextField(
        code, { code = it },
        label = { Text("Code de liaison") },
        singleLine = true,
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
        modifier = Modifier.fillMaxWidth(),
    )
    Spacer(Modifier.height(8.dp))
    // Two lines: three buttons side by side do not fit the dialog's width.
    fun pair() {
        pairing = true
        message = "Liaison en cours…"
        scope.launch {
            message = try {
                SyncService.pair(context, url, code)
                code = "" // used up
                null
            } catch (e: HubException) {
                "Liaison impossible : " + if (e.message == UNREACHABLE && !com.akashicrecords.music.MusicLibrary.online(context)) OFFLINE else e.message
            } catch (e: Exception) {
                android.util.Log.e("Sync", "pairing failed", e)
                "Liaison impossible : erreur inattendue. Vérifie l'adresse et réessaie."
            }
            pairing = false
        }
    }
    run {
        Button(
            enabled = !pairing && !state.busy,
            onClick = {
                if (url.isBlank() || code.isBlank()) {
                    message = "Il faut l'adresse du serveur et le code affiché par le serveur."
                    return@Button
                }
                // Already paired: asked first (it replaces the pairing in use).
                if (state.paired) confirmRepair = true else pair()
            },
        ) { Text(if (state.paired) "Relier à nouveau" else "Relier") }
        if (state.paired) {
            Row {
                TextButton(enabled = !state.busy, onClick = { message = null; scope.launch { SyncService.run(context) } }) { Text("Synchroniser maintenant") }
                Spacer(Modifier.width(8.dp))
                TextButton(enabled = !state.busy, onClick = { message = null; SyncService.unpair(context) }) { Text("Dissocier") }
            }
            TextButton(enabled = !state.busy, onClick = { confirmReset = true }) { Text("Réinitialiser la synchro") }
        }
    }
    if (confirmRepair) {
        AlertDialog(
            onDismissRequest = { confirmRepair = false },
            title = { Text("Relier à nouveau ?") },
            text = {
                Text(
                    "Ce téléphone est déjà relié à ${state.hubUrl}. La liaison actuelle sera remplacée par celle du " +
                        "serveur ${url.trim()} avec le code saisi. Rien n'est supprimé.",
                )
            },
            confirmButton = { TextButton(onClick = { confirmRepair = false; pair() }) { Text("Relier") } },
            dismissButton = { TextButton(onClick = { confirmRepair = false }) { Text("Annuler") } },
        )
    }
    if (confirmReset) {
        AlertDialog(
            onDismissRequest = { confirmReset = false },
            title = { Text("Réinitialiser la synchro ?") },
            text = {
                Text(
                    "À faire si le serveur est nouveau, a été remis à zéro ou restauré depuis une ancienne sauvegarde " +
                        "(la synchro dit alors « le serveur est en retard »).\n\n" +
                        "Le téléphone relit tout ce que le serveur contient, puis lui renvoie tout ce qu'il a. " +
                        "Rien n'est supprimé, ni ici ni sur le serveur. Si un même texte a changé des deux côtés, " +
                        "la version écartée reste lisible ici.",
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    confirmReset = false
                    message = null
                    scope.launch { SyncService.resetSync(context) }
                }) { Text("Réinitialiser") }
            },
            dismissButton = { TextButton(onClick = { confirmReset = false }) { Text("Annuler") } },
        )
    }
}
