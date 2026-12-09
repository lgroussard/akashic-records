package com.akashicrecords.style

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** « Personnalisation », part 2: element names and rows (docs/look-tweaks/SPEC.md §7), the same rules as the PC's. */
class LookElementsTest {
    @Test
    fun labelDropsLeadingSymbolsAndCollapsesSpaces() {
        assertEquals("Nouvelle recette", LookElements.label("＋ Nouvelle recette"))
        assertEquals("Nouvelle recette", LookElements.label("+  Nouvelle   recette "))
        assertEquals("Terminé", LookElements.label("✓ Terminé"))
        assertEquals("a b", LookElements.label("a|b"))
        assertNull(LookElements.label("＋"))
        assertNull(LookElements.label("  "))
        assertEquals(LookElements.MAX_LABEL, LookElements.label("x".repeat(60))!!.length)
    }

    @Test
    fun foldIgnoresCaseAndAccents() {
        assertEquals(LookElements.fold("Évènements"), LookElements.fold("evenements"))
        assertEquals("terminé".let(LookElements::fold), LookElements.fold("TERMINE"))
    }

    @Test
    fun keysRoundTrip() {
        val key = LookElements.key(LookElements.BUTTON, "Nouvelle recette", "bg")
        assertEquals("el|button|Nouvelle recette|bg", key)
        assertEquals(Triple("button", "Nouvelle recette", "bg"), LookElements.parse(key))
        assertNull(LookElements.parse("accent"))
        assertNull(LookElements.parse("el|button||bg"))
        assertEquals("", LookElements.modeOf("shape", true))
        assertEquals(LookKeys.DARK, LookElements.modeOf("bg", true))
    }

    @Test
    fun groupKeepsTheThemeInUseAndMatchesFolded() {
        val rows = listOf(
            TweakRow("Recettes", "light", "el|button|Nouvelle recette|bg", "#8C3B2E"),
            TweakRow("Recettes", "dark", "el|button|Nouvelle recette|bg", "#EE8E5E"),
            TweakRow("Recettes", "", "el|button|nouvelle Recette|shape", "round"),
            TweakRow("Notes", "", "el|button|Nouvelle recette|shape", "square"),
            TweakRow("Recettes", "", "accent", "#000000"),
        )
        val light = LookElements.group(rows, "Recettes", dark = false)
        assertEquals(1, light.size)
        val look = light["button" to LookElements.fold("Nouvelle recette")]!!
        assertEquals("#8C3B2E", look.props["bg"])
        assertEquals("round", look.props["shape"])
        assertEquals("#EE8E5E", LookElements.group(rows, "Recettes", dark = true).values.single().props["bg"])
    }

    @Test
    fun elementRowsStayInTheSectionWithToutLApp() {
        val draft = LookDraft(
            "Recettes",
            values = mapOf(("" to "el|button|Nouvelle recette|shape") to "round", ("light" to LookKeys.ACCENT) to "#5E6B2E"),
            toAll = true,
        )
        val ops = draft.ops()
        assertTrue(ops.contains(LookDraft.Op.Put("Recettes", "", "el|button|Nouvelle recette|shape", "round")))
        assertTrue(ops.contains(LookDraft.Op.Put(LookKeys.ALL, "light", LookKeys.ACCENT, "#5E6B2E")))
        assertFalse(ops.any { it is LookDraft.Op.Put && it.scope == LookKeys.ALL && LookElements.isElementKey(it.key) })
    }

    @Test
    fun iconValues() {
        assertTrue(LookIcons.valid("app:cuisine"))
        assertFalse(LookIcons.valid("app:nope"))
        assertTrue(LookIcons.valid("emoji:🍋"))
        assertFalse(LookIcons.valid("emoji:"))
        assertTrue(LookIcons.valid("img:AAAA"))
        assertFalse(LookIcons.valid("img:" + "A".repeat(LookIcons.MAX_IMAGE_CHARS + 1)))
        assertFalse(LookIcons.valid("cuisine"))
        assertEquals(16, LookIcons.all.size)
        assertEquals("cuisine", LookElements.navIcon(listOf(TweakRow(LookKeys.ALL, "", "nav|Journaux|icon", "app:cuisine")), "Journaux")?.substring(4))
    }
}
