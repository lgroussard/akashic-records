package com.akashicrecords.sync

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.text.KeyboardOptions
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
            "L'adresse et le code s'obtiennent sur le serveur ; le code ne sert qu'une fois. Fonctionne sur le Wi-Fi de la maison. " +
            "Déjà relié ? Change l'adresse sans code pour joindre le même serveur autrement.",
        fontSize = 12.sp,
        color = Palette.TextMuted,
    )
    Spacer(Modifier.height(6.dp))
    // A fixed height (the text scrolls inside when longer): the fields and buttons below no longer move when the text
    // changes (« Synchronisation… » → a long report), so a tap cannot land on « Relier à nouveau » by surprise.
    Box(Modifier.fillMaxWidth().heightIn(min = 84.dp)) {
        Text(message ?: state.text, fontSize = 12.sp, color = if (message == null && !state.isError) Palette.Text else Palette.TextMuted)
    }
    Spacer(Modifier.height(6.dp))

    // What the sync wants read: the « wait before sending » question, the rows this phone refused, the notices
    // (conflicts side by side, items kept by edit-beats-delete), then versions set aside by an older run.
    LaunchedEffect(Unit) { SyncService.refreshConflicts(context) }
    SyncReadingList(state)

    val aside by SyncService.conflicts.collectAsState()
    var asideOpen by remember { mutableStateOf(false) }
    if (aside.isNotEmpty()) TextButton(onClick = { asideOpen = !asideOpen }) {
        Text((if (asideOpen) "▾ " else "▸ ") + (if (aside.size == 1) "1 version mise de côté" else "${aside.size.coerceAtMost(20)} versions mises de côté"), fontSize = 13.sp)
    }
    if (asideOpen) aside.take(20).forEach { c ->
        val kind = AkashicCatalog.frenchName(c.entityType)
        val field = when (c.field) {
            "Text" -> "texte"; "Title" -> "titre"; "Notes" -> "notes"; "Ingredients" -> "ingrédients"
            "Instructions" -> "étapes"; "Tags" -> "étiquettes"; "Category" -> "catégorie"; "Servings" -> "portions"; "VersionName" -> "nom de la version"
            "Name" -> "nom"; "Description" -> "description"; "Content" -> "contenu"
            else -> c.field
        }
        val label = if (c.label.length > 10 && c.label[4] == '-' && c.label[7] == '-') c.label.take(10) else c.label // a journal day
        // lost_device says whose text was not kept: this phone's ("cet appareil") or another device's.
        val whose = if (c.lostDevice == "cet appareil") "ta version (cet appareil) n'a pas été retenue" else "version d'un autre appareil non retenue"
        // A row without a title is labelled by its type (« QuickNote »): the French name alone then.
        val what = if (label.isBlank() || label == c.entityType) kind else "$kind « $label »"
        Text("$what, $field : $whose (${c.createdAt})", fontSize = 12.sp, color = Palette.TextMuted)
        SelectionContainer { Text(SyncNotices.shown(c.lostValue), fontSize = 12.sp, maxLines = 8) }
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
                "Liaison impossible : " + if (e.offline && !com.akashicrecords.music.MusicLibrary.online(context)) OFFLINE else e.message
            } catch (e: Exception) {
                android.util.Log.e("Sync", "pairing failed", e)
                "Liaison impossible : erreur inattendue. Vérifie l'adresse et réessaie."
            }
            pairing = false
        }
    }
    // Paired, a different address typed and no code: the same server reached another way (home ↔ Tailscale).
    val addressChange = state.paired && url.isNotBlank() && code.isBlank() &&
        !SyncService.normalizeUrl(url).equals(state.hubUrl, ignoreCase = true)
    fun changeAddress() {
        pairing = true
        message = "Essai de la nouvelle adresse…"
        scope.launch {
            message = try {
                SyncService.changeAddress(context, url)
                url = SyncService.normalizeUrl(url)
                null
            } catch (e: HubException) {
                "Adresse pas changée : " + if (e.offline && !com.akashicrecords.music.MusicLibrary.online(context)) OFFLINE else e.message
            } catch (e: Exception) {
                android.util.Log.e("Sync", "address change failed", e)
                "Adresse pas changée : erreur inattendue. Vérifie l'adresse et réessaie."
            }
            pairing = false
        }
    }
    run {
        Button(
            enabled = !pairing && !state.busy,
            onClick = {
                if (addressChange) { changeAddress(); return@Button }
                if (url.isBlank() || code.isBlank()) {
                    message = "Il faut l'adresse du serveur et le code affiché par le serveur."
                    return@Button
                }
                // Already paired: asked first (it replaces the pairing in use).
                if (state.paired) confirmRepair = true else pair()
            },
        ) { Text(if (addressChange) "Changer d'adresse" else if (state.paired) "Relier à nouveau" else "Relier") }
        if (state.paired) {
            Row {
                TextButton(enabled = !state.busy, onClick = { message = null; SyncService.runNow(context) }) { Text("Synchroniser maintenant") } // in the service's scope: leaving the screen does not cancel it
                Spacer(Modifier.width(8.dp))
                TextButton(enabled = !state.busy, onClick = { message = null; SyncService.unpair(context) }) { Text("Dissocier") }
            }
            TextButton(enabled = !state.busy, onClick = { confirmReset = true }) { Text("Réinitialiser la synchro") }
            DeviceNameField()
            TakeSettingsField(state.paired)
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

/** The attention colour of the sync line and cards (warm, readable on the dark bars and panels). */
internal val SyncWarm = androidx.compose.ui.graphics.Color(0xFFFFB07F)

// « Nom de cet appareil »: the name the other devices give this phone beside what it wrote.
@Composable
private fun DeviceNameField() {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var name by remember { mutableStateOf(SyncService.deviceName(context)) }
    var note by remember { mutableStateOf<String?>(null) }
    Spacer(Modifier.height(8.dp))
    OutlinedTextField(name, { name = it }, label = { Text("Nom de cet appareil") }, singleLine = true, modifier = Modifier.fillMaxWidth())
    TextButton(onClick = {
        scope.launch { note = SyncService.rename(context, name) ?: "Nom enregistré : les autres appareils l'affichent à côté de ce que celui-ci a écrit." }
    }) { Text("Renommer") }
    Text(
        note ?: "Les autres appareils l'affichent à côté de ce que celui-ci a écrit (versions en conflit, éléments gardés).",
        fontSize = 12.sp, color = Palette.TextMuted,
    )
}

// « Reprendre les réglages d'un autre téléphone »: one line per older phone whose settings the server keeps (SettingsBackup).
// Shown only when there is one: right after pairing a fresh install, that is the old phone.
@Composable
private fun TakeSettingsField(paired: Boolean) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var others by remember { mutableStateOf<List<SavedSettings>>(emptyList()) }
    var asking by remember { mutableStateOf<SavedSettings?>(null) }
    var note by remember { mutableStateOf<String?>(null) }
    LaunchedEffect(paired) { others = if (paired) SyncService.otherSettings(context) else emptyList() }
    if (others.isEmpty()) return

    Spacer(Modifier.height(8.dp))
    Text("Reprendre les réglages d'un autre téléphone", fontSize = 13.sp)
    Text(
        note ?: "Modules, apparence, lecture, barre du bas, rappels et clés, tels que ce téléphone-là les avait. " +
            "Ceux de ce téléphone sont remplacés et Akashic redémarre.",
        fontSize = 12.sp, color = Palette.TextMuted,
    )
    others.forEach { other ->
        TextButton(onClick = { asking = other }) { Text("${other.name}  ·  ${savedDay(other.savedAt)}") }
    }
    asking?.let { other ->
        AlertDialog(
            onDismissRequest = { asking = null },
            title = { Text("Reprendre les réglages ?") },
            text = {
                Text("Ceux de « ${other.name} » (gardés le ${savedDay(other.savedAt)}) remplacent les réglages de ce téléphone. Akashic redémarre pour les prendre.")
            },
            confirmButton = {
                TextButton(onClick = {
                    asking = null
                    scope.launch {
                        val problem = SyncService.takeSettings(context, other.deviceId)
                        if (problem != null) note = problem
                        else (context.findActivity())?.let { com.akashicrecords.slot.ProfileSlotSession.restart(it, null) }
                    }
                }) { Text("Reprendre") }
            },
            dismissButton = { TextButton(onClick = { asking = null }) { Text("Annuler") } },
        )
    }
}

private fun savedDay(iso: String): String = runCatching {
    java.time.Instant.parse(iso).atZone(java.time.ZoneId.systemDefault())
        .format(java.time.format.DateTimeFormatter.ofPattern("d MMMM yyyy", java.util.Locale.FRENCH))
}.getOrDefault(iso)

private tailrec fun android.content.Context.findActivity(): android.app.Activity? = when (this) {
    is android.app.Activity -> this
    is android.content.ContextWrapper -> baseContext.findActivity()
    else -> null
}

/** What the sync wants read, in plain words (sync settings, and the sync screen opened from the bar). */
@Composable
fun SyncReadingList(state: SyncService.State) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val notices by SyncService.notices.collectAsState()
    val failures by SyncService.failures.collectAsState()
    if (state.brakeDeletes > 0) {
        // The delete brake: many rows gone at once looks like a replaced database. The way out when they were deleted on purpose.
        Text(
            "${state.brakeDeletes} éléments ont disparu d'un coup de ce téléphone : rien n'a été envoyé, au cas où ce serait une erreur. " +
                "Si tu les as supprimés exprès, envoie ces suppressions ; sinon « Réinitialiser la synchro » les fait revenir du serveur.",
            fontSize = 12.sp, color = SyncWarm,
        )
        TextButton(onClick = { SyncService.sendDeletesAnyway(context) }) { Text("C'était voulu : envoyer ces suppressions") }
        Spacer(Modifier.height(6.dp))
    }
    state.pushHold?.let { (days, changes) ->
        Text(
            "Ce téléphone n'a pas synchronisé depuis $days jours ; ${if (changes == 1) "1 de ses changements touche" else "$changes de ses changements touchent"} des éléments modifiés depuis " +
                "sur un autre appareil. Ce qui est arrivé est déjà là ; ses changements à lui n'ont pas encore été envoyés.",
            fontSize = 12.sp, color = SyncWarm,
        )
        // « Voir »: the versions met are the cards just below.
        TextButton(onClick = { SyncService.sendAnyway(context) }) { Text("Envoyer quand même") }
        Spacer(Modifier.height(6.dp))
    }
    // Folded by default: each card holds selectable texts, and drawing up to 50 of them in the settings' one long
    // column made the whole Réglages screen lag (2026-12-10).
    val count = failures.size.coerceAtMost(20) + notices.size.coerceAtMost(30)
    var open by remember { mutableStateOf(false) }
    if (count > 0) TextButton(onClick = { open = !open }) {
        Text((if (open) "▾ " else "▸ ") + (if (count == 1) "1 point à relire" else "$count points à relire"), fontSize = 13.sp)
    }
    if (open) failures.take(20).forEach { (f, text) ->
        Text(text, fontSize = 12.sp, color = SyncWarm)
        Row {
            TextButton(onClick = { SyncService.runNow(context) }) { Text("Réessayer") }
            Spacer(Modifier.width(8.dp))
            TextButton(onClick = { scope.launch { SyncService.dropFailure(context, f.id) } }) { Text("Ne pas appliquer") }
        }
        Spacer(Modifier.height(6.dp))
    }
    if (open) notices.take(30).forEach { n ->
        val what = SyncNotices.what(n.entityType, n.label)
        val field = SyncNotices.fieldName(n.field)
        when (n.kind) {
            "revived" -> Text(SyncNotices.revivedLine(n) { SyncService.nameOf(context, it) }, fontSize = 12.sp, color = Palette.Text)
            "lost" -> {
                Text(
                    "$what, $field : écrit sur ${SyncService.nameOf(context, n.lostDevice)} avant que l'élément soit supprimé sur un autre appareil. " +
                        "Le texte est gardé ici pour toi (${n.createdAt}).",
                    fontSize = 12.sp, color = SyncWarm,
                )
                SelectionContainer { Text(SyncNotices.shown(n.lostValue), fontSize = 12.sp, maxLines = 8, color = Palette.Text) }
            }
            else -> {
                Text("$what, $field : modifié sur deux appareils (${SyncNotices.whenText(n.createdAt)}).", fontSize = 12.sp, color = SyncWarm)
                // Both versions side by side: the one the item holds, the one set aside.
                Row(Modifier.fillMaxWidth()) {
                    androidx.compose.foundation.layout.Column(Modifier.weight(1f)) {
                        Text("Gardée — " + if (n.keptDevice.isEmpty()) "l'autre appareil" else SyncService.nameOf(context, n.keptDevice), fontSize = 12.sp, color = Palette.TextMuted)
                        SelectionContainer { Text(SyncNotices.shown(n.keptValue), fontSize = 12.sp, maxLines = 8, color = Palette.Text) }
                    }
                    Spacer(Modifier.width(10.dp))
                    androidx.compose.foundation.layout.Column(Modifier.weight(1f)) {
                        Text("Mise de côté — " + SyncService.nameOf(context, n.lostDevice), fontSize = 12.sp, color = Palette.TextMuted)
                        SelectionContainer { Text(SyncNotices.shown(n.lostValue), fontSize = 12.sp, maxLines = 8, color = Palette.Text) }
                        if (SyncNotices.canUse(n)) TextButton(onClick = { scope.launch { SyncService.useNotice(context, n) } }) { Text("Utiliser celle-ci") }
                    }
                }
            }
        }
        TextButton(onClick = { scope.launch { SyncService.dismissNotice(context, n.id) } }) { Text("Lu, effacer") }
        Spacer(Modifier.height(4.dp))
    }
}

/** In a profile slot (settings, « Espace »): the slot's own sync, its errors included, and its notices. */
@Composable
fun SlotSyncBlock() {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val s by com.akashicrecords.slot.SlotSync.state.collectAsState()
    var notices by remember { mutableStateOf<List<SyncNotice>>(emptyList()) }
    var version by remember { mutableStateOf(0) }
    LaunchedEffect(s, version) {
        notices = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
            runCatching { SyncNotices.list(com.akashicrecords.data.AkashicDatabase.get(context).openHelper.writableDatabase) }.getOrDefault(emptyList())
        }
    }
    Text("Synchronisation de ce profil", fontSize = 15.sp)
    Spacer(Modifier.height(4.dp))
    val client = com.akashicrecords.slot.SlotSync.client()
    val last = s.lastSuccessAt?.let { "Dernière synchro de ce profil : ${SyncNotices.relative(it)}." } ?: "Pas encore synchronisé depuis l'ouverture."
    val text = when {
        client == null -> com.akashicrecords.slot.SlotSync.noLinkText(context)
        s.error == null -> last
        s.offline -> "Hors ligne : le serveur ne répond pas, la synchro de ce profil reprendra seule. $last"
        else -> "Synchro de ce profil arrêtée : ${s.error} $last"
    }
    Text(text, fontSize = 12.sp, color = if (s.error != null && !s.offline) SyncWarm else Palette.Text)
    if (client != null && s.brakeDeletes > 0) {
        // The delete brake, as in normal mode: the way out when they were deleted on purpose (« Espace » → Supprimer).
        Text(
            "${s.brakeDeletes} éléments de ce profil ont disparu d'un coup de ce téléphone : rien n'a été envoyé, au cas où ce serait une erreur. " +
                "Si tu les as supprimés exprès, envoie ces suppressions.",
            fontSize = 12.sp, color = SyncWarm,
        )
        TextButton(onClick = { com.akashicrecords.slot.SlotSync.sendDeletesAnyway(context) }) { Text("C'était voulu : envoyer ces suppressions") }
    }
    val label = com.akashicrecords.slot.SlotSync.ownLabel()
    fun nameOf(d: String) = SyncNotices.deviceName(d, label, "ce téléphone", emptyMap())
    notices.take(20).forEach { n ->
        val line = if (n.kind == "revived") SyncNotices.revivedLine(n, ::nameOf)
        else "${SyncNotices.what(n.entityType, n.label)}, ${SyncNotices.fieldName(n.field)} : version de ${nameOf(n.lostDevice)} mise de côté (${n.createdAt})."
        Text(line, fontSize = 12.sp, color = if (n.kind == "revived") Palette.Text else SyncWarm)
        if (n.kind != "revived") SelectionContainer { Text(SyncNotices.shown(n.lostValue), fontSize = 12.sp, maxLines = 6, color = Palette.Text) }
        TextButton(onClick = {
            scope.launch {
                kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
                    SyncNotices.dismiss(com.akashicrecords.data.AkashicDatabase.get(context).openHelper.writableDatabase, n.id)
                }
                version++
            }
        }) { Text("Lu, effacer") }
    }
}
