package com.akashicrecords.search

import com.akashicrecords.data.Modules
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** Search hits from a module switched off on this phone are left out (PhoneSearch.moduleOf + Modules.isEnabled). */
class SearchModulesTest {
    private fun shown(disabled: Set<String>, kind: String, category: Int? = null) = Modules.isEnabled(disabled, PhoneSearch.moduleOf(kind, category))

    @Test
    fun hitsFollowTheModuleSwitches() {
        assertEquals("Collections.Livre", PhoneSearch.moduleOf("Artwork", 3))
        assertEquals("Collections", PhoneSearch.moduleOf("Artwork", null))
        assertFalse(shown(setOf("Collections.Livre"), "Artwork", 3))
        assertTrue(shown(setOf("Collections.Livre"), "Artwork", 0))
        assertFalse(shown(setOf("Collections"), "WatchlistItem"))
        assertFalse(shown(setOf("Journaux"), "JournalEntry"))
        assertFalse(shown(setOf("Journaux.Recipes"), "Recipe"))
        assertTrue(shown(setOf("Journaux.Recipes"), "QuickNote"))
        assertFalse(shown(setOf("Art.Artistic"), "ArtisticProject"))
        assertFalse(shown(setOf("Musique"), "MusicAlbum"))
        assertFalse(shown(setOf("Musique"), "MusicTrack"))
        assertFalse(shown(setOf("Calendrier"), "Birthday"))
        assertFalse(shown(setOf("Calendrier"), "Contact"))
        assertFalse(shown(setOf("Organisation.Transitions"), "Transition"))
        assertTrue(shown(setOf("Organisation.Transitions"), "PersonalProject"))
        assertFalse(shown(setOf("Archives.Photos"), "Photo"))
        assertTrue(shown(emptySet(), "Photo"))
    }
}
