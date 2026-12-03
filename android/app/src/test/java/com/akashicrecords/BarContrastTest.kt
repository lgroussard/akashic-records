package com.akashicrecords

import com.akashicrecords.style.*
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * The bottom bar wears the colours of the section on screen (new look): its labels must stay readable on every
 * section's bar, light and dark — text ≥ 4.5:1 (inkMuted for the others, ink for the current one), the current
 * icon on its pill ≥ 3:1 (a mark, not text).
 */
class BarContrastTest {
    private val sets = mapOf(
        "Journal" to JournalStyles, "Recettes" to RecipesStyles, "Notes" to NotesStyles, "Courses" to CoursesStyles,
        "Documents" to DocumentsStyles, "Poésie" to PoetryStyles, "Musique" to MusicStyles, "Calendrier" to CalendarStyles,
        "Collections" to CollectionsStyles, "Lecture" to LectureStyles, "Photos" to PhotosStyles,
        "Organisation" to OrganisationStyles, "Mots croisés" to CrosswordStyles,
    )

    @Test
    fun barLabelsAreReadable() {
        val problems = mutableListOf<String>()
        for ((name, styles) in sets) for ((mode, s) in listOf("clair" to styles.light, "sombre" to styles.dark)) {
            val bar = navBarColor(s)
            val muted = contrastRatio(s.inkMuted, bar)
            val current = contrastRatio(s.ink, bar)
            val icon = contrastRatio(s.chipInk, s.chip)
            if (muted < 4.5f) problems += "$name $mode : inkMuted sur la barre ${"%.2f".format(muted)}"
            if (current < 4.5f) problems += "$name $mode : ink sur la barre ${"%.2f".format(current)}"
            if (icon < 3f) problems += "$name $mode : icône sur sa pastille ${"%.2f".format(icon)}"
            // The sync line above the bar: its warning (« Synchro arrêtée — voir ») in accentInk on the same colour.
            val warn = contrastRatio(s.accentInk, bar)
            if (warn < 4.5f) problems += "$name $mode : alerte de synchro sur la barre ${"%.2f".format(warn)}"
        }
        assertTrue(problems.joinToString("\n"), problems.isEmpty())
    }

    @Test
    fun crosswordFallsBackToItsTray() {
        // Its « bar » is the black clue strip: the bottom bar takes the light tray instead.
        assertTrue(navBarColor(CrosswordStyles.light) == CrosswordStyles.light.pageAlt)
        assertTrue(navBarColor(JournalStyles.light) == JournalStyles.light.bar)
    }
}
