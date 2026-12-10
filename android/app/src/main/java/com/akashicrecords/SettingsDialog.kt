package com.akashicrecords

import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Switch
import androidx.compose.material3.Checkbox
import androidx.compose.foundation.clickable
import androidx.compose.ui.Alignment
import androidx.compose.foundation.Image
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.ui.res.painterResource
import androidx.compose.foundation.background
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.ui.draw.clip
import com.akashicrecords.widgets.WidgetCatalog
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.height
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.ConfigStore
import com.akashicrecords.data.DesktopImport
import com.akashicrecords.data.Modules
import com.akashicrecords.data.PhoneExport
import com.akashicrecords.slot.ModuleToggleDebounce
import com.akashicrecords.slot.ProfileSlot
import com.akashicrecords.slot.ProfileSlotEntry
import com.akashicrecords.slot.ProfileSlotSession
import com.akashicrecords.slot.findActivity
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

@Composable
fun SettingsDialog(
    db: AkashicDatabase,
    config: ConfigStore,
    disabledModules: Set<String>,
    onModulesChanged: (Set<String>) -> Unit,
    bar: List<String> = DEFAULT_BAR,
    onBarChanged: (List<String>) -> Unit = {},
    onDismiss: () -> Unit,
    onImported: () -> Unit,
    onOpenBin: () -> Unit = {},
    onEditLook: (String) -> Unit = {},
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var picked by remember { mutableStateOf<Uri?>(null) }
    var busy by remember { mutableStateOf(false) }
    var status by remember { mutableStateOf<String?>(null) }

    var undoing by remember { mutableStateOf(false) }
    val toggleDebounce = remember { ModuleToggleDebounce() }
    var keyEntry by remember { mutableStateOf(false) }
    var showSpace by remember { mutableStateOf(false) }
    var showStyles by remember { mutableStateOf(false) }
    var showOldTransfers by remember { mutableStateOf(false) }
    var hasBackup by remember { mutableStateOf(DesktopImport.lastBackup(context) != null) }

    // The phone data as a .zip, written where the user says (Drive, Download…): read only, nothing changes here.
    val export = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/zip")) { uri ->
        if (uri != null) {
            busy = true
            status = "Export en cours…"
            scope.launch {
                status = withContext(NonCancellable + Dispatchers.IO) {
                    try {
                        val r = PhoneExport.run(context, uri, db)
                        "Export terminé : ${r.files} fichiers, ${r.bytes / 1024} Ko."
                    } catch (e: Exception) {
                        "Échec de l'export : ${e.message}"
                    }
                }
                busy = false
            }
        }
    }

    val pick = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (uri != null) picked = uri
    }

    // An import, or the way back from one. Not cancellable: closing the dialog (or rotating the phone) midway
    // would skip the relink that follows the database part. The two failures read differently, because after
    // the first step the data HAS been replaced.
    suspend fun replaceData(work: () -> DesktopImport.Result) {
        status = withContext(NonCancellable + Dispatchers.IO) {
            val r = try {
                work()
            } catch (e: Exception) {
                return@withContext "Échec, rien n'a été modifié dans la base : ${e.message}"
            }
            try {
                com.akashicrecords.reading.ReadingLinks.relinkAfterImport(context, db)
                "Terminé : ${r.rows} lignes dans ${r.tables} tables, ${r.mediaFiles} fichiers média."
            } catch (e: Exception) {
                "Données remplacées, mais les surlignages des livres n'ont pas pu être rattachés : ${e.message}"
            }
        }
        hasBackup = DesktopImport.lastBackup(context) != null
        if (status?.startsWith("Échec") != true) onImported()
        busy = false
    }

    AlertDialog(
        onDismissRequest = { if (!busy) onDismiss() },
        title = { Text("Réglages") },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                SettingsAccordion("Affichage", first = true) {
                    BarChoice(bar, disabledModules, onBarChanged)
                    Spacer(Modifier.height(10.dp))
                    AppStyleChoice()
                    Spacer(Modifier.height(10.dp))
                    AppThemeChoice()
                    if (com.akashicrecords.style.isNewLook() && !ProfileSlot.active) {
                        Spacer(Modifier.height(10.dp))
                        com.akashicrecords.look.LookSettingsBlock(db, disabledModules, onEditLook)
                    }
                }
                SettingsAccordion("Modules") {
                    ModuleSwitches(disabledModules) { key, on ->
                        onModulesChanged(config.setModuleEnabled(key, on))
                        if (key == ModuleToggleDebounce.MODULE && toggleDebounce.flip()) {
                            if (ProfileSlot.active) context.findActivity()?.let { ProfileSlotSession.restart(it, null) }
                            else keyEntry = true
                        }
                    }
                    if (keyEntry) ProfileSlotEntry { keyEntry = false }
                }
                // A profile slot keeps to itself: no launcher icons, widgets, pairing, import or export from there.
                if (!ProfileSlot.active) {
                    SettingsAccordion("Écran d'accueil") {
                        HomeIconButtons(disabledModules)
                        Spacer(Modifier.height(12.dp))
                        WidgetSwitches(disabledModules)
                    }
                }
                SettingsAccordion("Données") {
                    Text("Corbeille Akashic", fontSize = 15.sp)
                    Spacer(Modifier.height(4.dp))
                    Text(
                        "Ce que tu as supprimé dans l'app (pages, notes, photos, œuvres…) : 30 jours pour le restaurer." +
                            if (ProfileSlot.active) "" else " Les fichiers supprimés hors d'Akashic sont dans la corbeille du téléphone (Plus → Appareils).",
                        fontSize = 12.sp, color = Palette.TextMuted,
                    )
                    Spacer(Modifier.height(8.dp))
                    Button(onClick = onOpenBin) { Text("Ouvrir la corbeille Akashic") }
                    if (ProfileSlot.active) {
                        HorizontalDivider(color = Palette.BorderStrong, modifier = Modifier.padding(vertical = 12.dp))
                        Text("Espace", fontSize = 15.sp)
                        Spacer(Modifier.height(4.dp))
                        Text("Ce qui est gardé, sur le serveur et sur ce téléphone ; suppressions, cache.", fontSize = 12.sp, color = Palette.TextMuted)
                        Spacer(Modifier.height(8.dp))
                        Button(onClick = { showSpace = true }) { Text("Espace…") }
                        Spacer(Modifier.height(10.dp))
                        com.akashicrecords.sync.SlotSyncBlock()
                        HorizontalDivider(color = Palette.BorderStrong, modifier = Modifier.padding(vertical = 12.dp))
                        Text("Styles", fontSize = 15.sp)
                        Spacer(Modifier.height(4.dp))
                        Text("Les styles du profil pour Qwen (appelés par leur nom dans la demande) ; ils se gèrent sur le PC.", fontSize = 12.sp, color = Palette.TextMuted)
                        Spacer(Modifier.height(8.dp))
                        Button(onClick = { showStyles = true }) { Text("Styles…") }
                    } else {
                        HorizontalDivider(color = Palette.BorderStrong, modifier = Modifier.padding(vertical = 12.dp))
                        com.akashicrecords.sync.SyncSettingsBlock()
                        HorizontalDivider(color = Palette.BorderStrong, modifier = Modifier.padding(vertical = 12.dp))
                        TextButton(onClick = { showOldTransfers = !showOldTransfers }) {
                            Text(if (showOldTransfers) "▾ Anciens transferts de données" else "▸ Anciens transferts de données (avant la synchro)", fontSize = 13.sp)
                        }
                        if (showOldTransfers) {
                            Text("Importer les données du PC", fontSize = 15.sp)
                            Spacer(Modifier.height(4.dp))
                            Text(
                                "Choisis le fichier akashic.db du PC (dossier data\\ à côté de l'exe), ou un .zip du dossier " +
                                    "de l'app contenant data\\ et media\\ pour récupérer aussi les photos. Ferme l'app sur le PC " +
                                    "avant de copier le fichier. Le dossier music\\ est ignoré.",
                                fontSize = 12.sp,
                                color = Palette.TextMuted,
                            )
                            Spacer(Modifier.height(8.dp))
                            Button(onClick = { pick.launch(arrayOf("*/*")) }, enabled = !busy) { Text("Choisir un fichier…") }
                            if (hasBackup) {
                                TextButton(onClick = { undoing = true }, enabled = !busy) { Text("Revenir avant le dernier import") }
                            }
                            HorizontalDivider(color = Palette.BorderStrong, modifier = Modifier.padding(vertical = 12.dp))
                            Text("Exporter les données du téléphone", fontSize = 15.sp)
                            Spacer(Modifier.height(4.dp))
                            Text(
                                "Un .zip de tout ce qui est sur ce téléphone (base, photos), à déposer sur Drive pour le fusionner " +
                                    "avec les données du PC. Rien n'est modifié ici.",
                                fontSize = 12.sp,
                                color = Palette.TextMuted,
                            )
                            Spacer(Modifier.height(8.dp))
                            Button(
                                onClick = {
                                    val stamp = java.text.SimpleDateFormat("yyyy-MM-dd_HH-mm", java.util.Locale.US).format(java.util.Date())
                                    export.launch("akashic-telephone-$stamp.zip")
                                },
                                enabled = !busy,
                            ) { Text("Exporter…") }
                        }
                    }
                }
                status?.let {
                    Spacer(Modifier.height(8.dp))
                    Text(it, fontSize = 12.sp)
                }
            }
        },
        confirmButton = { TextButton(onClick = onDismiss, enabled = !busy) { Text("Fermer") } },
    )

    // Over the settings (drawn after them): « Espace », in a profile slot only.
    if (showSpace) com.akashicrecords.slot.SlotSpaceScreen(onClose = { showSpace = false })
    if (showStyles) com.akashicrecords.slot.SlotStylesScreen(onClose = { showStyles = false })

    picked?.let { uri ->
        AlertDialog(
            onDismissRequest = { picked = null },
            title = { Text("Remplacer les données du téléphone ?") },
            text = {
                Text(
                    "Toutes les données de l'app sur ce téléphone (journaux, recettes, poèmes, ambiances…) seront " +
                        "remplacées par celles du PC. Ce qui a été écrit uniquement sur le téléphone sera perdu. " +
                        "Les fichiers audio ne sont pas touchés.",
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    picked = null
                    busy = true
                    status = "Import en cours…"
                    scope.launch { replaceData { DesktopImport.run(context, uri, db) } }
                }) { Text("Remplacer") }
            },
            dismissButton = { TextButton(onClick = { picked = null }) { Text("Annuler") } },
        )
    }

    if (undoing) {
        AlertDialog(
            onDismissRequest = { undoing = false },
            title = { Text("Revenir avant le dernier import ?") },
            text = {
                Text(
                    "Journaux, recettes, poèmes, calendrier… reviennent à ce qu'ils étaient sur ce téléphone juste " +
                        "avant le dernier import. Ce qui a été écrit depuis sera perdu. Les photos remplacées par " +
                        "l'import ne sont pas restaurées.",
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    undoing = false
                    busy = true
                    status = "Retour en arrière…"
                    scope.launch { replaceData { DesktopImport.undo(context, db) } }
                }) { Text("Revenir") }
            },
            dismissButton = { TextButton(onClick = { undoing = false }) { Text("Annuler") } },
        )
    }
}

// One switch per section, its sub-tabs indented below it (greyed while the section itself is off).
// Each switch shows its own entry; a section left on with every sub-tab off is hidden all the same.
// The bottom bar: up to BAR_SIZE sections, ticked here; the others are reached through "Plus".
@Composable
private fun BarChoice(bar: List<String>, disabled: Set<String>, onChange: (List<String>) -> Unit) {
    Text("Barre du bas", fontSize = 15.sp)
    Text("Jusqu'à $BAR_SIZE sections ; les autres sont dans « Plus ».", fontSize = 12.sp, color = Palette.TextMuted)
    SECTION_LABELS.forEach { (key, label) ->
        // A section turned off stays listed, greyed: the switches below keep their place.
        val off = !Modules.isEnabled(disabled, key)
        val on = key in bar && !off
        val can = !off && (on || bar.size < BAR_SIZE)
        Row(
            Modifier.fillMaxWidth().clickable(enabled = can) {
                onChange(if (on) bar - key else SECTION_LABELS.keys.filter { it in bar || it == key })
            }.padding(vertical = 2.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Checkbox(checked = on, onCheckedChange = null, enabled = can)
            Spacer(Modifier.width(6.dp))
            Text(label, color = if (can) Palette.Text else Palette.TextFaint)
        }
    }
}

@Composable
private fun ModuleSwitches(disabled: Set<String>, onToggle: (String, Boolean) -> Unit) {
    Text("Modules de ce téléphone", fontSize = 15.sp)
    Text(
        "Désactive ce que tu n'utilises pas ici : la barre du bas, le menu Plus et les onglets s'adaptent. " +
            "Rien n'est supprimé, et le PC garde ses propres réglages.",
        fontSize = 12.sp,
        color = Palette.TextMuted,
    )
    Modules.catalog.forEach { section ->
        if (ProfileSlot.active && section.key in Modules.SLOT_OFF) return@forEach
        val sectionOn = section.key !in disabled
        ModuleRow(section.label, sectionOn, enabled = true, indent = 0) { onToggle(section.key, it) }
        section.children.forEach { child ->
            if (ProfileSlot.active && child.key in Modules.SLOT_OFF) return@forEach // Jeux.Vers: never in a slot
            ModuleRow(child.label, child.key !in disabled, enabled = sectionOn, indent = 20) { onToggle(child.key, it) }
        }
    }
}

@Composable
private fun ModuleRow(label: String, checked: Boolean, enabled: Boolean, indent: Int, onChange: (Boolean) -> Unit) {
    Row(
        Modifier.fillMaxWidth().padding(start = indent.dp, top = 0.dp, bottom = 0.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            label,
            fontSize = if (indent == 0) 14.sp else 13.sp,
            color = if (enabled) Palette.Text else Palette.TextFaint,
            modifier = Modifier.weight(1f),
        )
        Switch(checked = checked, enabled = enabled, onCheckedChange = onChange)
    }
}

// One switch per home-screen widget: off = hidden from the launcher's widget picker.
@Composable
private fun WidgetSwitches(disabled: Set<String>) {
    val context = LocalContext.current
    Text("Widgets", fontSize = 15.sp)
    Text(
        "Ceux activés apparaissent dans la liste des widgets du téléphone (appui long sur l'accueil → Widgets → Akashic).",
        fontSize = 12.sp,
        color = Palette.TextMuted,
    )
    // A widget of a module switched off on this phone shows « Module désactivé » (ModuleLinks), and is not listed.
    // Keyed per widget: a module switch shifts the list, and a row must not keep the state of the one before it.
    WidgetCatalog.all.filter { ModuleLinks.isOn(disabled, it.module) }.forEach { e -> key(e.receiver.name) {
        var on by remember(disabled) { mutableStateOf(WidgetCatalog.isEnabled(context, e)) }
        Row(Modifier.fillMaxWidth().padding(vertical = 2.dp), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text(e.label, fontSize = 14.sp)
                Text(e.description, fontSize = 12.sp, color = Palette.TextMuted)
            }
            Switch(checked = on, onCheckedChange = {
                on = it
                WidgetCatalog.setEnabled(context, e, it)
            })
        }
    } }
    WidgetStyleChoice()
}

// The look of every widget on this phone (never synced): « Nouveau » (each one in its own section's look, light or
// dark after « Thème »; stored as WIDGET_STYLE_OBJECTS) or « Classique » (the original dark cards). Placed widgets
// are redrawn at once.
@Composable
private fun WidgetStyleChoice() {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var style by remember { mutableStateOf(ConfigStore.widgetStyle(context)) }
    Spacer(Modifier.height(8.dp))
    Text("Style des widgets", fontSize = 15.sp)
    listOf(
        ConfigStore.WIDGET_STYLE_OBJECTS to "Nouveau",
        ConfigStore.WIDGET_STYLE_CLASSIC to "Classique",
    ).forEach { (key, label) ->
        Row(
            Modifier.fillMaxWidth().clickable {
                if (style != key) {
                    style = key
                    ConfigStore.saveWidgetStyle(context, key)
                    scope.launch(NonCancellable) { com.akashicrecords.widgets.Widgets.restyleAll(context.applicationContext) }
                }
            }.heightIn(min = 48.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            androidx.compose.material3.RadioButton(selected = style == key, onClick = null)
            Spacer(Modifier.width(6.dp))
            Text(label)
        }
    }
}

// « Style de l'app » of this phone (never synced): « Nouveau » (every section redesigned) or « Classique »
// (the screens as they were). The open screens follow at once (AppStyle).
@Composable
private fun AppStyleChoice() {
    val context = LocalContext.current
    val style = com.akashicrecords.style.AppStyle.current(context)
    Text("Style de l'app", fontSize = 15.sp)
    Text(
        "Nouveau : toutes les sections redessinées. Classique : les écrans d'avant.",
        fontSize = 12.sp,
        color = Palette.TextMuted,
    )
    listOf(
        ConfigStore.APP_STYLE_NEW to "Nouveau",
        ConfigStore.APP_STYLE_CLASSIC to "Classique",
    ).forEach { (key, label) ->
        Row(
            Modifier.fillMaxWidth().clickable {
                if (style != key) com.akashicrecords.style.AppStyle.save(context, key)
            }.heightIn(min = 48.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            androidx.compose.material3.RadioButton(selected = style == key, onClick = null)
            Spacer(Modifier.width(6.dp))
            Text(label)
        }
    }
}

// « Thème » of this phone (never synced): « Comme le système » (default), « Clair » or « Sombre ». It colours the
// redesigned sections (the Nouveau style) and the « Nouveau » widgets; the open screens follow at once (AppTheme),
// placed widgets are redrawn.
@Composable
private fun AppThemeChoice() {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val theme = com.akashicrecords.style.AppTheme.current(context)
    Text("Thème", fontSize = 15.sp)
    Text(
        "Clair ou sombre pour les sections redessinées (style Nouveau). Propre à ce téléphone.",
        fontSize = 12.sp,
        color = Palette.TextMuted,
    )
    listOf(
        ConfigStore.APP_THEME_SYSTEM to "Comme le système",
        ConfigStore.APP_THEME_LIGHT to "Clair",
        ConfigStore.APP_THEME_DARK to "Sombre",
    ).forEach { (key, label) ->
        Row(
            Modifier.fillMaxWidth().clickable {
                if (theme != key) {
                    com.akashicrecords.style.AppTheme.save(context, key)
                    scope.launch(NonCancellable) { com.akashicrecords.widgets.Widgets.restyleAll(context.applicationContext) }
                }
            }.heightIn(min = 48.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            androidx.compose.material3.RadioButton(selected = theme == key, onClick = null)
            Spacer(Modifier.width(6.dp))
            Text(label)
        }
    }
}

// Colored home-screen icons, one per section or tool (HomeIcons), without those of modules switched off here.
@Composable
private fun HomeIconButtons(disabled: Set<String>) {
    val context = LocalContext.current
    var message by remember { mutableStateOf<String?>(null) }
    Text("Icônes sur l'écran d'accueil", fontSize = 15.sp)
    Text("Une icône qui ouvre directement la section.", fontSize = 12.sp, color = Palette.TextMuted)
    HomeIcons.all.filter { ModuleLinks.isOn(disabled, it.module) }.forEach { icon ->
        Row(Modifier.fillMaxWidth().padding(vertical = 3.dp), verticalAlignment = Alignment.CenterVertically) {
            // Preview of the icon (the adaptive-icon resource itself is for the launcher only).
            androidx.compose.foundation.layout.Box(
                Modifier.size(36.dp).clip(CircleShape).background(androidx.compose.ui.graphics.Color(icon.color)),
                contentAlignment = Alignment.Center,
            ) {
                Image(painterResource(icon.glyphRes), contentDescription = null, modifier = Modifier.size(20.dp))
            }
            Spacer(Modifier.width(10.dp))
            Column(Modifier.weight(1f)) {
                Text(icon.label, fontSize = 14.sp)
                Text(icon.description, fontSize = 12.sp, color = Palette.TextMuted)
            }
            TextButton(onClick = {
                message = if (HomeIcons.pin(context, icon)) null else "Ton écran d'accueil ne permet pas d'ajouter des icônes."
            }) { Text("Ajouter") }
        }
    }
    message?.let { Text(it, fontSize = 12.sp, color = Palette.TextMuted) }
}

@Composable
private fun SettingsAccordion(title: String, first: Boolean = false, content: @Composable ColumnScope.() -> Unit) {
    var expanded by remember(title) { mutableStateOf(false) }
    Column {
        if (!first) HorizontalDivider(color = Palette.BorderStrong, modifier = Modifier.padding(top = 8.dp))
        Row(
            Modifier.fillMaxWidth().clickable(role = Role.Button) { expanded = !expanded }.padding(vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(if (expanded) "▾" else "▸", color = Palette.Accent, modifier = Modifier.padding(end = 8.dp))
            Text(
                title.uppercase(),
                fontSize = 12.sp,
                fontWeight = androidx.compose.ui.text.font.FontWeight.Bold,
                color = Palette.Accent,
                letterSpacing = 1.sp,
            )
        }
        if (expanded) {
            Column(Modifier.fillMaxWidth().padding(start = 16.dp, bottom = 10.dp), content = content)
        }
    }
}
