package com.akashicrecords.music

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.random.Random

/** « Blind test »: the draw, the points, the titles offered. Same cases as the PC (Storage.SmokeTest). */
class BlindTestTest {
    private val songs = listOf(
        BlindSong(1, "Marée basse", "Léna Orval"), BlindSong(2, "Marcher la nuit", "Les Persiennes"),
        BlindSong(3, "Le marchand de brume", "Atelier Nord"), BlindSong(4, "Cauchemar", "Tom Velin"),
        BlindSong(5, "Rue des Lampions", "Lena Orval feat. Tom Velin"), BlindSong(6, "Vent d'ouest", "Marc Aubin"),
    )

    @Test
    fun titleFoundGivesThePointsOfTheMoment() {
        BlindTest.POINTS.forEachIndexed { step, points ->
            val r = BlindRound(songs[0], true)
            repeat(step) { r.pass() }
            assertEquals(step, r.step)
            assertEquals(0, r.points)
            r.answer(BlindSong(99, "marée BASSE", "Léna Orval")) // another file of the same song
            assertTrue(r.done)
            assertEquals(points, r.points)
            assertEquals("Trouvé en ${BlindTest.STEPS[step]} s : $points points", r.resultText)
        }
    }

    @Test
    fun theArtistAloneKeepsHalf() {
        val r = BlindRound(songs[0], true)
        r.pass()
        r.answer(songs[4]) // same artist, a guest and an accent apart
        assertEquals(2, r.step)
        assertTrue(r.guesses.last().goodArtist)
        r.pass(); r.pass()
        assertFalse(r.done)
        r.answer(songs[4]) // again, later: no more, no less
        assertTrue(r.done)
        assertEquals(4, r.points)
        assertEquals("Bon artiste : 4 points", r.resultText)

        // The title found after that: the better of the two.
        val late = BlindRound(songs[0], true)
        late.answer(songs[4])
        repeat(3) { late.pass() }
        late.answer(songs[0])
        assertEquals(5, late.points)
        assertEquals("bon artiste", late.shortText)
    }

    @Test
    fun nothingFound() {
        val r = BlindRound(songs[0], true)
        r.answer(songs[1])
        repeat(4) { r.pass() }
        assertTrue(r.done)
        assertNull(r.foundAt)
        assertEquals(0, r.points)
        r.answer(songs[0]) // over: too late
        assertEquals("Pas trouvé", r.resultText)
        val oneArtist = BlindRound(songs[0], false)
        oneArtist.answer(songs[4])
        assertFalse(oneArtist.artistFound)
        val nobody = BlindRound(BlindSong(7, "a", ""), true)
        nobody.answer(BlindSong(8, "b", ""))
        assertFalse(nobody.artistFound)
    }

    @Test
    fun theDraw() {
        val many = (1..40).map { BlindSong(it, "t$it", "a") }
        val drawn = BlindTest.draw(many, Random(1)) { it.id <= 6 }
        assertEquals((1..6).toSet(), drawn.take(6).map { it.id }.toSet())
        assertEquals((1..40).toSet(), drawn.map { it.id }.toSet())
        assertTrue((0 until 20).map { BlindTest.draw(many, Random(it)).first().id }.toSet().size > 5)
        assertEquals(listOf(1, 4), BlindTest.pool(listOf(BlindSong(1, "x", "y"), BlindSong(2, "X", "ÿ"), BlindSong(3, " ", "y"), BlindSong(4, "long", "y", 20.0), BlindSong(5, "court", "y", 19.0))).map { it.id })
        assertEquals(50.0, BlindTest.startAt(200.0, false, 0.0), 0.0)
        assertEquals(100.0, BlindTest.startAt(200.0, false, 1.0), 0.0)
        assertEquals(5.0, BlindTest.startAt(20.0, false, 1.0), 0.0)
        assertEquals(0.0, BlindTest.startAt(10.0, false, 1.0), 0.0)
        assertEquals(0.0, BlindTest.startAt(200.0, true, 0.0), 0.0)
        assertEquals(185.0, BlindTest.startAt(200.0, true, 1.0), 0.0)
        assertEquals(0.0, BlindTest.startAt(10.0, true, 1.0), 0.0)
        assertEquals(listOf(1, 3), BlindTest.pool(listOf(BlindSong(1, "Fleuve", "A"), BlindSong(2, "Fleuve (Live)", "A"), BlindSong(3, "Fleuve", "B"))).map { it.id })
    }

    @Test
    fun theSameTitleIsARightAnswer() {
        fun same(p: List<String>) = BlindSong(1, p[0], p[1]).sameTitle(BlindSong(2, p[2], p[3])) to BlindSong(2, p[2], p[3]).sameTitle(BlindSong(1, p[0], p[1]))
        listOf(
            listOf("Numb", "Linkin Park", "Numb", "Nightcore"),
            listOf("Heroes (2017 Remaster)", "David Bowie", "[Nightcore] Heroes", "Nightcore"),
            listOf("Life On Mars_", "David Bowie", "Life on Mars?", "AURORA"),
            listOf("Artiste X - Numb - Album Y", "", "Numb", "Artiste X"),
            listOf("Fleuve - Remastered 2011", "A", "Fleuve (Live at Brixton)", "A"),
            listOf("Fleuve official video", "A", "Fleuve feat. Z", "B"),
        ).forEach { assertEquals(it.toString(), true to true, same(it)) }
        listOf(
            listOf("Fleuve - Humbug", "A", "Orage - Humbug", "A"),
            listOf("Zed - Orage lyrics", "", "Zed - Fleuve lyrics", ""),
            listOf("Song 2", "A", "Song 3", "A"),
            listOf("???", "A", "!!!", "A"),
            listOf("Film OST 4 - 3.14", "A", "Film OST 4 - Clutch", "A"),
        ).forEach { assertEquals(it.toString(), false to false, same(it)) }
    }

    @Test
    fun aGameFromStartToEnd() {
        val game = BlindTestGame((1..12).map { BlindSong(it, "t$it", "a$it") }, true)
        assertEquals(10, game.rounds.size)
        game.next()
        assertEquals(0, game.index) // not answered yet
        game.replace()
        assertEquals(11, game.current!!.song.id)
        game.replace(); game.replace() // the reserve is empty: one song fewer
        assertEquals(9, game.rounds.size)
        assertEquals(90, game.maxScore)
        while (!game.over) {
            game.current!!.let { it.answer(it.song) }
            game.replace() // answered: stays
            game.next()
        }
        assertEquals(90, game.score)
        assertEquals(9, game.played.size)
        assertNull(game.current)
    }

    @Test
    fun theArtistsOfferedAndTheLine() {
        val list = (1..4).map { BlindSong(it, "t$it", if (it == 1) "Léna Orval feat. X" else "Léna Orval") } +
            (5..9).map { BlindSong(it, "t$it", "Tom Velin") } + BlindSong(20, "z", "Seul") + BlindSong(21, "z", "")
        assertEquals(listOf("Tom Velin" to 5, "Léna Orval" to 4), BlindTest.artists(list, "", 9))
        assertEquals("Léna Orval", BlindTest.artists(list, "LENA", 9).single().first)
        assertEquals("6 morceaux : la partie en aura 6.", BlindTest.poolText(6))
        assertEquals("38 morceaux : la partie en tire 10 au hasard.", BlindTest.poolText(38))
    }

    @Test
    fun theTitlesOffered() {
        fun ids(typed: String, max: Int = 9) = BlindTest.suggest(songs, typed, max).map { it.id }
        assertEquals(listOf(2, 1, 3, 4, 6), ids("mar")) // begins, a word begins, inside, artist
        assertEquals(listOf(1), ids("MAREE"))
        assertEquals(listOf(2, 1), ids("mar", 2))
        listOf("dont stop", "don't", "queue stop", "stop queue").forEach { assertEquals(it, 1, BlindTest.suggest(listOf(BlindSong(1, "Don't Stop!", "La Queue")), it, 5).size) }
        assertTrue(ids("  ").isEmpty() && ids("zzz").isEmpty())
        assertEquals(listOf(2), BlindTest.suggest(songs + BlindSong(20, "Marcher la nuit", "Les Persiennes"), "marcher", 9).map { it.id })
        assertEquals(listOf(1), BlindTest.suggest(songs, "mar", 1) { it.id == 2 }.map { it.id })
    }
}
