package com.akashicrecords.style

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** « Personnalisation »: the colour maths of docs/look-tweaks/SPEC.md §3–§5 (LookColors.kt), the same as the PC's. */
class LookColorsTest {
    private val white = LookColors.WHITE
    private val black = LookColors.BLACK
    private fun c(hex: String) = LookColors.parse(hex)!!

    @Test
    fun parsesAndWritesHex() {
        assertEquals(0xFFFBF6EF.toInt(), c("#FBF6EF"))
        assertEquals("#FBF6EF", LookColors.hex(c("#fbf6ef")))
        assertNull(LookColors.parse("FBF6EF"))
        assertNull(LookColors.parse("#FBF6E"))
        assertNull(LookColors.parse("#GGGGGG"))
    }

    @Test
    fun contrastFollowsWcag() {
        assertEquals(21.0, LookColors.contrast(white, black), 0.01)
        assertEquals(1.0, LookColors.contrast(c("#777777"), c("#777777")), 0.0001)
        // Known pairs: #767676 on white is the classic 4.54:1.
        assertEquals(4.54, LookColors.contrast(c("#767676"), white), 0.01)
        assertEquals(LookColors.contrast(c("#3B2416"), c("#FBF6EF")), LookColors.contrast(c("#FBF6EF"), c("#3B2416")), 1e-9)
    }

    @Test
    fun mixIsLinearInSrgb() {
        assertEquals(c("#808080"), LookColors.mix(black, white, 0.5))
        assertEquals(black, LookColors.mix(black, white, 0.0))
        assertEquals(white, LookColors.mix(black, white, 1.0))
    }

    @Test
    fun fadedInksStopAtTheirThresholds() {
        val page = c("#FBF6EF")
        val ink = c("#3B2416")
        val muted = LookColors.fadedInk(ink, page, 5.5)
        val faint = LookColors.fadedInk(ink, page, 4.6)
        assertTrue(LookColors.contrast(muted, page) >= 5.5)
        assertTrue(LookColors.contrast(faint, page) >= 4.6)
        // The next step would be under the threshold: the faded ink is as faint as it may be.
        assertTrue(LookColors.contrast(faint, page) < LookColors.contrast(muted, page))
        // Dark set: the same rule toward a dark page.
        val darkFaint = LookColors.fadedInk(c("#FBF6EF"), c("#1C1510"), 4.6)
        assertTrue(LookColors.contrast(darkFaint, c("#1C1510")) >= 4.6)
    }

    @Test
    fun onAccentAndAccentText() {
        assertEquals(white, LookColors.onAccent(c("#2F6690")))
        assertEquals(LookColors.NEAR_BLACK, LookColors.onAccent(c("#F2C94C")))
        // A light yellow accent on a light page: moved toward the ink until it reads.
        val page = c("#FBF6EF")
        val text = LookColors.accentText(c("#F2C94C"), c("#3B2416"), page)
        assertTrue(LookColors.contrast(text, page) >= 4.5)
        // An accent that already reads stays as it is.
        assertEquals(c("#2F6690"), LookColors.accentText(c("#2F6690"), c("#3B2416"), page))
    }

    @Test
    fun refusalRule() {
        assertTrue(LookColors.inkPageOk(c("#3B2416"), c("#FBF6EF")))
        assertFalse(LookColors.inkPageOk(c("#8A8A8A"), c("#FFFFFF")))
        assertTrue(LookColors.accentOk(c("#2F6690")))
        // A mid grey reads under 4.5:1 with both white and #1A1A1A.
        assertFalse(LookColors.accentOk(c("#7A7A7A")))
    }

    @Test
    fun derivedTonesOnlyMoveWhatIsSet() {
        val o = OriginColours(
            page = c("#FBF6EF"), pageAlt = c("#F1E4D4"), bar = c("#F1E4D4"), divider = c("#E8D9C6"), card = white, outline = null,
            ink = c("#3B2416"), inkSoft = c("#5A3824"), inkMuted = c("#776251"), inkFaint = c("#806B59"),
            accent = c("#C25621"), onAccent = white, accentInk = c("#A64C27"), accentSoft = c("#FBE3D2"), chip = c("#EADCCB"), chipInk = c("#6B4A33"),
        )
        // Nothing set: the origin.
        val same = LookDerive.derive(o, LookValues())
        assertEquals(o.inkMuted, same.inkMuted)
        assertEquals(o.chip, same.chip)
        // Only the card: the inks and accents stay.
        val cardOnly = LookDerive.derive(o, LookValues(card = c("#F4F0FF")))
        assertEquals(c("#F4F0FF"), cardOnly.card)
        assertEquals(o.inkMuted, cardOnly.inkMuted)
        assertEquals(o.accentInk, cardOnly.accentInk)
        assertNull(cardOnly.outline) // light set: shadows, no outline
        // The accent: onAccent, accentInk, tints follow it.
        val blue = c("#2F6690")
        val acc = LookDerive.derive(o, LookValues(accent = blue))
        assertEquals(white, acc.onAccent)
        assertEquals(LookColors.mix(o.page, blue, 0.14), acc.accentSoft)
        assertEquals(acc.accentSoft, acc.chip)
        assertTrue(LookColors.contrast(acc.accentInk, o.page) >= 4.5)
        assertEquals(o.inkSoft, acc.inkSoft)
        // A new page: pageAlt, bar, the inks and the accent text follow.
        val page = c("#EEF3FA")
        val p = LookDerive.derive(o, LookValues(page = page))
        assertEquals(LookColors.mix(page, o.ink, 0.05), p.pageAlt)
        assertEquals(p.pageAlt, p.bar)
        assertEquals(LookColors.mix(o.ink, page, 0.15), p.inkSoft)
        assertEquals(p.inkSoft, p.chipInk)
        assertTrue(LookColors.contrast(p.inkMuted, page) >= 5.5)
        assertTrue(LookColors.contrast(p.inkFaint, page) >= 4.6)
    }

    @Test
    fun rowsResolveInOrderAndSkipBadValues() {
        val rows = listOf(
            TweakRow("*", "light", "accent", "#2F6690"),
            TweakRow("Recettes", "light", "accent", "#8E3B5A"),
            TweakRow("*", "", "titleFont", "Caveat"),
            TweakRow("Recettes", "dark", "page", "#101010"),
            TweakRow("Recettes", "", "cardRadius", "40"), // out of range: ignored
            TweakRow("Recettes", "", "textScale", "1.10"),
            TweakRow("Recettes", "", "sparkles", "yes"), // unknown key: ignored
            TweakRow("Recettes", "light", "titleFont", "Inter"), // wrong mode for this key: ignored
        )
        val light = LookValues.resolve(rows, "Recettes", dark = false)
        assertEquals(c("#8E3B5A"), light.accent) // the section beats "*"
        assertEquals("Caveat", light.titleFont)
        assertNull(light.page) // that one is for the dark mode
        assertNull(light.cardRadius)
        assertEquals(1.10, light.textScale!!, 1e-9)
        val other = LookValues.resolve(rows, "Notes", dark = false)
        assertEquals(c("#2F6690"), other.accent)
        assertEquals(c("#101010"), LookValues.resolve(rows, "Recettes", dark = true).page)
    }

    @Test
    fun draftOpsAndPreview() {
        val stored = listOf(TweakRow("Recettes", "light", "accent", "#8E3B5A"), TweakRow("Recettes", "", "buttonShape", "square"))
        // Section only: put / delete on the section.
        val d = LookDraft("Recettes", mapOf(("light" to "page") to "#EEF3FA", ("" to "buttonShape") to null))
        val after = d.applyTo(stored)
        assertTrue(after.contains(TweakRow("Recettes", "light", "page", "#EEF3FA")))
        assertTrue(after.none { it.key == "buttonShape" })
        // Toute l'app: written under "*", the section's own value for that key dropped so the choice shows.
        val all = LookDraft("Recettes", mapOf(("light" to "accent") to "#2F6690"), toAll = true)
        val v = LookValues.resolve(all.applyTo(stored), "Recettes", dark = false)
        assertEquals(c("#2F6690"), v.accent)
        assertEquals("square", v.buttonShape)
        // Revenir à l'origine pour cette section.
        val reset = LookDraft("Recettes", resetSection = true)
        assertTrue(LookValues.resolve(reset.applyTo(stored), "Recettes", dark = false).isEmpty)
        assertEquals(listOf<LookDraft.Op>(LookDraft.Op.DeleteScope("Recettes")), reset.ops())
    }

    @Test
    fun photoPaletteFromSyntheticPixels() {
        // A cream background (most pixels), a dark brown, a blue accent and a little grey.
        val cream = c("#F5EEDD")
        val brown = c("#3A2A1A")
        val blue = c("#2F6690")
        val grey = c("#888888")
        val pixels = IntArray(64 * 40) { i ->
            when {
                i % 10 < 6 -> cream
                i % 10 < 8 -> brown
                i % 10 < 9 -> blue
                else -> grey
            }
        }
        val light = LookColors.fromPhoto(pixels, dark = false)!!
        // The page: the cream bucket (quantised to 4 bits per channel, × 17).
        assertEquals(LookColors.rgb(0xF * 17, 0xE * 17, 0xD * 17), light.page)
        assertTrue(LookColors.lightness(light.page) >= 0.85)
        // The ink: the brown bucket 60 % toward black, readable on the page.
        assertEquals(LookColors.mix(LookColors.rgb(0x3 * 17, 0x2 * 17, 0x1 * 17), black, 0.6), light.ink)
        assertTrue(LookColors.inkPageOk(light.ink, light.page))
        // The accent: the blue (the most saturated with lightness 0.3–0.65).
        assertEquals(LookColors.rgb(0x2 * 17, 0x6 * 17, 0x9 * 17), light.accent)

        val dark = LookColors.fromPhoto(pixels, dark = true)!!
        // The brown bucket is dark enough (lightness ≤ 0.15) to be the page; the ink: the cream 60 % toward white.
        assertEquals(LookColors.rgb(0x3 * 17, 0x2 * 17, 0x1 * 17), dark.page)
        assertEquals(LookColors.mix(LookColors.rgb(0xF * 17, 0xE * 17, 0xD * 17), white, 0.6), dark.ink)
        assertTrue(LookColors.inkPageOk(dark.ink, dark.page))

        // A low-contrast picture: the ink is nudged to pure black so the pair stays readable.
        val dull = IntArray(100) { if (it < 70) c("#DDDDDD") else c("#AAAAAA") }
        val d = LookColors.fromPhoto(dull, dark = false)!!
        assertTrue(LookColors.inkPageOk(d.ink, d.page))
        assertNull(d.accent) // nothing saturated in it
        assertNull(LookColors.fromPhoto(IntArray(0), dark = false))
        assertNotNull(LookColors.fromPhoto(intArrayOf(cream), dark = false))
    }
}
