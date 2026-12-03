package com.akashicrecords.collections

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

// The title rules the cover lookup uses (the desktop's CoverTitleMatch has the same): tolerant enough for the way titles
// are typed, strict enough not to put a wrong cover.
class CoverTitleMatchTest {
    private fun matches(query: String, candidate: String) = CoverTitleMatch.score(query, candidate) >= CoverTitleMatch.MIN_SCORE

    @Test
    fun accentsCaseAndPunctuationDoNotMatter() {
        assertEquals(5, CoverTitleMatch.score("Princesse Mononoke", "Princesse Mononoké"))
        assertEquals(5, CoverTitleMatch.score("spider man", "Spider-Man"))
        assertEquals(5, CoverTitleMatch.score("Sayonara: Wild Hearts", "Sayonara Wild Hearts"))
        assertEquals(5, CoverTitleMatch.score("Garden of words", "The Garden of Words"))
        assertEquals(5, CoverTitleMatch.score("Etranger", "L'Étranger"))
        assertEquals(5, CoverTitleMatch.score("Akira", "Akira (film)"))
    }

    @Test
    fun smallTyposAreTolerated() {
        assertEquals(4, CoverTitleMatch.score("Farhenheit 451", "Fahrenheit 451"))
        assertEquals(4, CoverTitleMatch.score("Pirates of the Caribean", "Pirates of the Caribbean"))
        assertEquals(4, CoverTitleMatch.score("Spider-man: accross the spider-verse", "Spider-Man: Across the Spider-Verse"))
        assertFalse(matches("Nana", "Nina")) // too short for a typo
    }

    @Test
    fun subtitlesAndExtraWords() {
        assertEquals(3, CoverTitleMatch.score("Silksong", "Hollow Knight: Silksong"))
        assertEquals(3, CoverTitleMatch.score("Kaguya ghibli", "Kaguya"))
        assertEquals(3, CoverTitleMatch.score("Princess Kaguya Ghibli", "Princess Kaguya"))
        assertEquals(2, CoverTitleMatch.score("Iron blooded orphans", "Mobile Suit Gundam Iron Blooded Orphans"))
        assertTrue(matches("Tokyo Ghoul", "Tokyo Ghoul:re"))
    }

    @Test
    fun differentWorksDoNotMatch() {
        assertFalse(matches("Farhenheit 451", "Farhenheit")) // a redirect to the temperature scale
        assertFalse(matches("Brooklyn 99", "Brooklyn"))
        assertFalse(matches("Le robot qui rêvait", "Robot"))
        assertFalse(matches("Rainbow", "Rainbow Six Siege"))
        assertTrue(CoverTitleMatch.score("Raji", "Raji: Kaliyuga") < CoverTitleMatch.MIN_SCORE_STRICT) // Steam needs more
    }

    @Test
    fun qualifiersMustNameAWork() {
        assertTrue(CoverTitleMatch.qualifierFits("Akira (film)"))
        assertTrue(CoverTitleMatch.qualifierFits("Klaus (film, 2019)"))
        assertTrue(CoverTitleMatch.qualifierFits("Dune (roman)"))
        assertFalse(CoverTitleMatch.qualifierFits("Django (prénom)"))
        assertFalse(CoverTitleMatch.qualifierFits("Nana (chanteuse)"))
    }

    @Test
    fun kindOfWork() {
        assertEquals(0, CoverTitleMatch.kindRank("Dune (roman)", CoverSearch.Kind.Book))
        assertEquals(2, CoverTitleMatch.kindRank("Dune (film, 2021)", CoverSearch.Kind.Book))
        assertEquals(1, CoverTitleMatch.kindRank("Dune", CoverSearch.Kind.Book))
        assertTrue(CoverTitleMatch.mentionsKind("Hacksaw Ridge is a 2016 biographical war <span>film</span>", CoverSearch.Kind.Film))
        assertFalse(CoverTitleMatch.mentionsKind("Le Jardin des morts est un roman", CoverSearch.Kind.AnimatedFilm))
        assertTrue(CoverTitleMatch.namedIn("La légende de Klaus", "<span>Klaus</span>, parfois intitulé La Légende de Klaus, est", "Klaus (film)"))
        assertFalse(CoverTitleMatch.namedIn("Klaus", "Klaus, parfois intitulé La Légende de Klaus", "Klaus (film)"))
    }

    @Test
    fun mangaHint() {
        assertTrue(CoverTitleMatch.hasMangaHint("Rainbow manga"))
        assertEquals("Rainbow", CoverTitleMatch.stripMangaHint("Rainbow manga"))
        assertFalse(CoverTitleMatch.hasMangaHint("Mangaka"))
    }
}
