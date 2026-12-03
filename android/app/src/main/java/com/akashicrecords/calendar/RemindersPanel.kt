package com.akashicrecords.calendar

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette

/**
 * « Rappels »: how long before each kind its reminder rings, on this phone (the PC's calendar settings have the
 * same list). One line per kind, a menu of choices; saved at once, and the next reminder re-armed.
 */
@Composable
@OptIn(ExperimentalMaterial3Api::class)
internal fun RemindersPanel(onClose: () -> Unit) = com.akashicrecords.ClassicMaterial {
    val context = LocalContext.current
    var leads by remember { mutableStateOf(ReminderLeads.load(context)) }
    fun update(l: ReminderLeads) {
        leads = l
        ReminderLeads.save(context, l)
        Reminders.checkNow(context) // the alarm follows the new leads
    }
    ModalBottomSheet(onDismissRequest = onClose, containerColor = Palette.Surface1) {
        Row(Modifier.fillMaxWidth().padding(start = 16.dp, end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            Text("Rappels", fontWeight = FontWeight.Bold, fontSize = 17.sp, modifier = Modifier.weight(1f))
            TextButton(onClick = onClose) { Text("Fermer") }
        }
        Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(horizontal = 16.dp).padding(bottom = 24.dp)) {
            Text(
                "Combien de temps avant, pour chaque sorte. Sur ce téléphone seulement ; les journées entières comptent à partir de 9 h.",
                fontSize = 13.sp, color = Palette.TextMuted, modifier = Modifier.padding(bottom = 8.dp),
            )
            LeadRow("Anniversaires", BirthdayColor, leads.birthday, allDay = true) { update(leads.copy(birthday = it)) }
            LeadRow("Échéances de projets", DeadlineColor, leads.deadline, allDay = true) { update(leads.copy(deadline = it)) }
            EventKind.entries.forEach { k ->
                LeadRow(k.label, k.color, leads.of(k), allDay = false) { update(leads.copy(events = leads.events + (k to it))) }
            }
            LeadRow("Billets (avec une heure)", TicketColor, leads.ticket, allDay = false) { update(leads.copy(ticket = it)) }
            TextButton(onClick = { update(ReminderLeads.DEFAULT) }, modifier = Modifier.padding(top = 8.dp)) { Text("Valeurs d'origine") }
        }
    }
}

@Composable
private fun LeadRow(label: String, color: Color, minutes: Int, allDay: Boolean, onPick: (Int) -> Unit) {
    var open by remember { mutableStateOf(false) }
    Row(Modifier.fillMaxWidth().heightIn(min = 52.dp), verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.size(10.dp).clip(CircleShape).background(color))
        Spacer(Modifier.width(10.dp))
        Text(label, fontSize = 15.sp, modifier = Modifier.weight(1f))
        Box {
            OutlinedButton(onClick = { open = true }) { Text(ReminderLeads.label(minutes, allDay) + " ▾", fontSize = 13.sp) }
            DropdownMenu(expanded = open, onDismissRequest = { open = false }) {
                (ReminderLeads.CHOICES + minutes).distinct().sorted().forEach { m ->
                    DropdownMenuItem(
                        text = { Text(ReminderLeads.label(m, allDay), fontWeight = if (m == minutes) FontWeight.Bold else FontWeight.Normal) },
                        onClick = { open = false; onPick(m) },
                    )
                }
            }
        }
    }
}
