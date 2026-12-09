package com.akashicrecords.papers

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

/** The question before a document goes to the documents' bin (both looks). */
@Composable
internal fun ConfirmPaperToBin(doc: PaperDoc, onConfirm: () -> Unit, onDismiss: () -> Unit) = AlertDialog(
    onDismissRequest = onDismiss,
    text = { Text("Supprimer « ${doc.title} » ?\n\n${PapersStore.BIN_LINE}") },
    confirmButton = { TextButton(onClick = { onDismiss(); onConfirm() }) { Text("Supprimer") } },
    dismissButton = { TextButton(onClick = onDismiss) { Text("Annuler") } },
)

/**
 * « Corbeille des documents », at the bottom of the open vault (both looks): the papers deleted in the last 30 days,
 * still sealed, with « Restaurer » and « Supprimer définitivement ». Folded by default; shown only when it holds
 * something. Their titles only ever show here, inside the unlocked vault (never in the Corbeille Akashic).
 */
@Composable
internal fun PapersBinBlock(binned: List<PaperDoc>, ink: Color, muted: Color, inset: Dp, onRestore: (PaperDoc) -> Unit, onPurge: (PaperDoc) -> Unit) {
    if (binned.isEmpty()) return
    var open by remember { mutableStateOf(false) }
    var purging by remember { mutableStateOf<PaperDoc?>(null) }
    Column(Modifier.fillMaxWidth().padding(horizontal = inset, vertical = 8.dp)) {
        Row(
            Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable { open = !open },
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text((if (open) "▾ " else "▸ ") + "Corbeille des documents · ${binned.size}", color = muted, fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
        }
        if (open) binned.forEach { d ->
            Column(Modifier.fillMaxWidth().padding(vertical = 4.dp)) {
                Text(d.title, color = ink, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                val left = PapersStore.daysLeft(d)
                Text(
                    when (left) { 0L -> "Part pour de bon à la prochaine synchro"; 1L -> "Encore 1 jour dans la corbeille"; else -> "Encore $left jours dans la corbeille" },
                    color = muted, fontSize = 12.sp,
                )
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    TextButton(onClick = { onRestore(d) }, modifier = Modifier.heightIn(min = 48.dp)) { Text("Restaurer") }
                    TextButton(onClick = { purging = d }, modifier = Modifier.heightIn(min = 48.dp)) { Text("Supprimer définitivement") }
                }
            }
        }
    }
    purging?.let { d ->
        AlertDialog(
            onDismissRequest = { purging = null },
            text = { Text("Supprimer définitivement « ${d.title} » sur tous les appareils ?\n\nIl ne pourra pas être récupéré.") },
            confirmButton = { TextButton(onClick = { purging = null; onPurge(d) }) { Text("Supprimer") } },
            dismissButton = { TextButton(onClick = { purging = null }) { Text("Annuler") } },
        )
    }
}
