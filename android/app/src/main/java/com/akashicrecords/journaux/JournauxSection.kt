package com.akashicrecords.journaux

import androidx.compose.foundation.layout.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.akashicrecords.SubTabs
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.ConfigStore
import com.akashicrecords.data.Modules

// What used to be one "Journaux" section with five tabs, split in two (2026-11) so each keeps two or three:
//  - "Quotidien" (section key still "Journaux"): the everyday, personal journal and recipes (with the shopping list);
//  - "Art": poetry, the artistic archive and references.
// Each tab keeps its own paradigm, as on the desktop.
@Composable
// [openDate]: the personal journal opens on that day (a journal hit of « Rechercher », a link); [openItem] = a recipe or
// note id for those tabs, an ArtisticProject id for « Archive artistique ». The caller picks the tab (restored).
fun JournauxSection(db: AkashicDatabase, config: ConfigStore, openItem: Int? = null, onOpenItem: (String, Int, Int?) -> Unit = { _, _, _ -> }, openDate: java.time.LocalDate? = null) =
    TabbedJournals(db, config, "Journaux", listOf("Journal personnel" to "Personal", "Recettes" to "Recipes", "Notes" to "Notes"), "Personal",
        restored = config.load().journauxActiveTab, save = config::saveJournauxTab, openItem = openItem, onOpenItem = onOpenItem, openDate = openDate)

@Composable
fun ArtSection(db: AkashicDatabase, config: ConfigStore, openTab: String? = null, openItem: Int? = null, onOpenItem: (String, Int, Int?) -> Unit = { _, _, _ -> }) =
    TabbedJournals(db, config, "Art", listOf("Poésie" to "Poetry", "Archive artistique" to "Artistic", "Références" to "References", "Inspirations" to "Inspirations"), "Poetry",
        restored = openTab ?: config.artTab(), save = config::saveArtTab, openItem = openItem, onOpenItem = onOpenItem)

/** True for the tabs that now live in "Art" (links and widgets that still say "Journaux" are sent there). */
fun isArtTab(tab: String?) = tab in setOf("Poetry", "Artistic", "References", "Inspirations")

@Composable
private fun TabbedJournals(
    db: AkashicDatabase, config: ConfigStore, section: String, tabs: List<Pair<String, String>>, default: String,
    restored: String?, save: (String?) -> Unit, openItem: Int?, onOpenItem: (String, Int, Int?) -> Unit, openDate: java.time.LocalDate? = null,
) {
    // Sub-tabs switched off in the settings are hidden; a saved tab that is now off (or now in the other section)
    // falls back to the first one on.
    val disabled = remember { config.disabledModules() }
    val own = tabs.map { it.second }
    var tab by remember(restored) { mutableStateOf(Modules.pickTab(disabled, section, restored?.takeIf { it in own }, default)) }
    // A search hit or a link (openItem / openDate) is meant for the tab the section was opened on, and applies once:
    // another tab never gets it (the same number is a poem in one tab, a recipe or a note in another), and leaving
    // the tab uses it up, so coming back shows the tab as usual (today's journal page, no editor reopened).
    val target = remember(openItem, openDate) { restored }
    var pending by remember(openItem, openDate) { mutableStateOf(true) }
    val pick: (String) -> Unit = { if (it != tab) pending = false; tab = it; save(it) }
    val item = openItem.takeIf { pending && tab == target }
    val date = openDate.takeIf { pending && tab == target }
    Column(Modifier.fillMaxSize()) {
        val styles = if (com.akashicrecords.style.isNewLook()) newLookOf(tab) else null
        if (styles != null) {
            com.akashicrecords.TintBottomBar(styles) // the bottom bar in the open tab's colours
            // New look: the tabs sit on the open tab's own paper, as pills of its tokens (no strip of the app's
            // background between them and the page).
            com.akashicrecords.style.ProvideSectionStyle(styles) { com.akashicrecords.style.StyleTabs(Modules.visibleTabs(disabled, section, tabs), tab, pick) }
        } else {
            SubTabs(Modules.visibleTabs(disabled, section, tabs), tab, pick)
            Spacer(Modifier.height(4.dp))
        }
        Box(Modifier.weight(1f)) {
            Column(Modifier.fillMaxSize()) {
                when (tab) {
                    "Personal" -> PersonalJournal(db, date)
                    "Recipes" -> RecipesJournal(db, item)
                    "Notes" -> NotesJournal(db, item)
                    "Poetry" -> PoetryJournal(db, item)
                    "Artistic" -> ArtisticJournal(db, onOpenItem, openProjectId = item)
                    "References" -> com.akashicrecords.references.ReferencesJournal(db)
                    "Inspirations" -> InspirationsJournal(db, item)
                }
            }
        }
    }
}

/** The token sets of a redesigned tab (null = a tab still in the classic look). */
private fun newLookOf(tab: String): com.akashicrecords.style.SectionStyles? = when (tab) {
    "Personal" -> com.akashicrecords.style.JournalStyles
    "Recipes" -> com.akashicrecords.style.RecipesStyles
    "Notes" -> com.akashicrecords.style.NotesStyles
    "Poetry" -> com.akashicrecords.style.PoetryStyles
    "Artistic" -> com.akashicrecords.style.ArtStyles
    "References" -> com.akashicrecords.style.ReferencesStyles
    "Inspirations" -> com.akashicrecords.style.ArtStyles // the Art archive's gold, as on the PC
    else -> null
}

