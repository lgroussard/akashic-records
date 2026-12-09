package com.akashicrecords.collections

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test
import java.io.File
import com.akashicrecords.data.Inspirations
import com.akashicrecords.data.WishItem
import com.akashicrecords.data.WishLists

/** The cases the PC passes too (tests/collections-rules.tsv at the repository root), then the phone-only ones. */
class CollectionsRulesTest {
    @Test
    fun sharedCases() {
        val file = generateSequence(File("").absoluteFile) { it.parentFile }
            .map { File(it, "tests/collections-rules.tsv") }.first { it.exists() }
        var count = 0
        file.readLines(Charsets.UTF_8).filter { it.isNotEmpty() && !it.startsWith("#") }.forEach { line ->
            val p = line.split('\t')
            val (got, expected) = when (p[0]) {
                "axisorder" -> {
                    val axes = p[1].split('|').filter { it.isNotEmpty() }.map { it.split(':') }
                    AxisOrder.usedFirst(axes, { it[0] }, { it[1] == "1" }).joinToString("|") { it[0] } to p[2]
                }
                "filmshift" -> FilmPickShift.shiftFor(p[1].ifEmpty { null }, p[2].toInt(), p[3]).toString() to p[4]
                "watchmove" -> listOf("Film", "FilmAnimation", "Anime", "Livre", "VideoGame", "TvSeries")[watchSeenCategory(p[1].toInt())] to p[2]
                "wishkinds" -> WishLists.kinds(p[1]).joinToString("|") to p[2]
                "wishdone" -> (WishLists.doneCategory(p[1], p[2])?.let { listOf("Film", "FilmAnimation", "Anime", "Livre", "VideoGame", "TvSeries")[it] } ?: "-") to p[3]
                "wishtoread" -> (if (WishLists.offersToRead(p[1], p[2])) "yes" else "no") to p[3]
                "wishpick" -> {
                    val items = p[1].split('|').filter { it.isNotEmpty() }.map { it.split('~') }
                        .map { WishItem(List = WishLists.READ, Title = it[1], Kind = WishLists.LIVRE, Priority = it[2].toInt(), CreatedAt = it[0], UpdatedAt = it[0]) }
                    (WishLists.pick(items, java.time.LocalDate.parse(p[2]), p[3].toInt())?.Title ?: "") to p.getOrElse(4) { "" }
                }
                "inspmatch" -> (if (Inspirations.matches(p[1], p[2], p[3], p[4].ifEmpty { null }, p[5])) "yes" else "no") to p[6]
                else -> FilmPickShift.kinds(p[1] == "1", p[2] == "1").joinToString("|") { if (it == 0) "Film" else "Animation" } to p[3]
            }
            assertEquals(line, expected, got)
            count++
        }
        assert(count >= 39)
    }

    @Test
    fun priorityChipGoesRoundTheThree() {
        // « À voir un jour » no longer jumps to « Absolument » (the old two-way toggle).
        assertEquals(2, nextPriority(1))
        assertEquals(3, nextPriority(2))
        assertEquals(1, nextPriority(3))
        assertEquals("Un jour", priorityLabel(1))
        assertEquals("Envie", priorityLabel(2))
        assertEquals("Absolument", priorityLabel(3))
    }

    @Test
    fun duplicateWarning() {
        assertNull(watchDuplicate("Persepolis", listOf("Caramel"), listOf("Akira")))
        assertEquals(true, watchDuplicate("  persépolis ", listOf("Persepolis"), emptyList())?.contains("liste À voir"))
        assertEquals(true, watchDuplicate("AKIRA", emptyList(), listOf("Akira"))?.contains("Collections"))
    }
}

class WishesRulesTest {
    @Test
    fun wishTabsAndLabels() {
        assertEquals(listOf("À lire" to -2, "À jouer" to -3, "À acheter" to -4), wishTabChips())
        assertEquals("ToPlay", wishTabKey(-3))
        assertEquals(-4, wishTabOfKey("ToBuy"))
        assertEquals("Envie d'acheter", WishLists.priorityLabel(WishLists.BUY, 2))
        assertEquals("À lire absolument", WishLists.priorityLabel(WishLists.READ, 3))
        assertEquals("Lu ✓", WishLists.doneLabel(WishLists.READ))
        // « Lu ✓ » on a manga: Anime / manga, with the same cover file; « Joué ✓ »: Jeux vidéo.
        val manga = WishItem(List = WishLists.READ, Title = "Nana", Kind = WishLists.MANGA, CoverImagePath = "media/covers/nana.jpg", CreatedAt = "c", UpdatedAt = "u")
        val work = wishArtwork(manga, WishLists.doneCategory(manga.List, manga.Kind)!!, 1, "now")
        assertEquals(2, work.Category)
        assertEquals("media/covers/nana.jpg", work.CoverImagePath)
        assertEquals(4, WishLists.doneCategory(WishLists.PLAY, WishLists.JEU_SOCIETE))
    }

    @Test
    fun watchKindsFileInTheirLists() {
        assertEquals("Série", watchCategoryLabel(2))
        assertEquals(5, watchSeenCategory(2)) // Séries
        assertEquals(2, watchSeenCategory(3)) // Anime / manga
        assertEquals(3, watchCategoryFor(2)) // the Anime tab's hero picks « À voir » anime
        assertNull(watchCategoryFor(3))
    }
}
