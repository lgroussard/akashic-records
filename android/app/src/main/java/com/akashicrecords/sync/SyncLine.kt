package com.akashicrecords.sync

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.Palette
import com.akashicrecords.slot.ProfileSlot
import com.akashicrecords.slot.SlotSync

/**
 * The sync in one small calm line, docked in the bottom bar above the sections (never over the page): « Synchro il y a
 * 2 min », « 3 changements à envoyer », « Hors ligne », « Synchro arrêtée — voir », « Musique : 12 fichiers à envoyer ».
 * Hidden when not paired. Same height as the folded mini-player strip; a tap opens the sync screen ([SyncScreen]).
 * In a profile slot it follows the slot's own sync ([SlotSync]).
 */
@Composable
fun SyncLineBar(set: com.akashicrecords.style.SectionStyle? = null, onOpen: () -> Unit) {
    val context = LocalContext.current
    val (text, attention) = if (ProfileSlot.active) slotLine() ?: return else {
        val state by SyncService.state.collectAsState()
        // The relative time moves on by itself; the notices count is read once.
        com.akashicrecords.WhileOnScreen {
            SyncService.refreshConflicts(context)
            while (true) { kotlinx.coroutines.delay(60_000); SyncService.refreshLine(context) }
        }
        (state.line ?: return) to state.lineAttention
    }
    Row(
        Modifier.fillMaxWidth().height(28.dp).background(set?.let { com.akashicrecords.navBarColor(it) } ?: Palette.Surface1).clickable(onClick = onOpen).padding(horizontal = 14.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.Center,
    ) {
        Text(
            text, fontSize = 12.sp, // In the section's colours with the bottom bar it sits on (Nouveau), navy otherwise.
            color = if (attention) set?.accentInk ?: SyncWarm else set?.inkMuted ?: Palette.TextMuted,
            maxLines = 1, overflow = TextOverflow.Ellipsis,
        )
    }
}

@Composable
private fun slotLine(): Pair<String, Boolean>? {
    val s by SlotSync.state.collectAsState()
    if (SlotSync.client() == null) return null
    return when {
        s.error != null && s.offline -> "Hors ligne" to false
        s.error != null -> "Synchro arrêtée — voir" to true
        s.lastSuccessAt != null -> "Synchro ${SyncNotices.relative(s.lastSuccessAt!!)}" to false
        else -> "Synchro en attente" to false
    }
}

/** Opened from the sync line: the synchronisation settings alone (in a slot, the profile's own block). */
@Composable
fun SyncScreen(onClose: () -> Unit) {
    Dialog(onDismissRequest = onClose, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Column(Modifier.fillMaxSize().background(Palette.AppBg)) {
            Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = onClose) { Text("Fermer") }
                Text("Synchronisation", fontWeight = FontWeight.Bold, textAlign = TextAlign.Center, color = Palette.Text, modifier = Modifier.weight(1f))
                Spacer(Modifier.padding(horizontal = 32.dp))
            }
            Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 16.dp, vertical = 8.dp)) {
                if (ProfileSlot.active) SlotSyncBlock() else SyncSettingsBlock()
                Spacer(Modifier.height(24.dp))
            }
        }
    }
}
