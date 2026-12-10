package com.akashicrecords

import com.akashicrecords.widgets.DefiWidget
import com.akashicrecords.widgets.JournalWidget
import com.akashicrecords.widgets.WidgetCatalog
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

// The long-press shortcuts never reuse an id of the old static ones (res/xml/shortcuts.xml): Android refuses any
// call that names a pinned copy of those, which used to empty the whole menu.
class ModuleLinksTest {
    private val oldStatic = setOf("poetry", "calendar", "music", "downloads", "reading", "tickets")

    @Test
    fun newIdsOnly() {
        assertTrue(ModuleLinks.shortcuts.none { it.id in oldStatic })
        assertTrue(ModuleLinks.shortcuts.mapNotNull { it.legacy }.all { it in oldStatic })
        assertTrue(ModuleLinks.shortcuts.first().id == "search") // « Rechercher » first, always within the launcher's limit
    }

    // A module switched off shows « Module désactivé » in its placed widgets (no receiver disabled, which deletes them).
    @Test
    fun widgetOffFollowsItsModule() {
        assertEquals(WidgetCatalog.all.size, WidgetCatalog.all.map { it.widget }.toSet().size) // one entry per widget class
        assertFalse(WidgetCatalog.moduleOff(emptySet(), JournalWidget::class.java))
        assertTrue(WidgetCatalog.moduleOff(setOf("Journaux.Personal"), JournalWidget::class.java))
        assertTrue(WidgetCatalog.moduleOff(setOf("Journaux"), JournalWidget::class.java))
        // Défi: off only when every learning game is.
        assertFalse(WidgetCatalog.moduleOff(setOf("Jeux.Mots"), DefiWidget::class.java))
        assertTrue(WidgetCatalog.moduleOff(setOf("Jeux"), DefiWidget::class.java))
        assertFalse(WidgetCatalog.moduleOff(setOf("Jeux"), String::class.java)) // not a widget
    }
}
