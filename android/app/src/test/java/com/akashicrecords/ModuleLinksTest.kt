package com.akashicrecords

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
}
