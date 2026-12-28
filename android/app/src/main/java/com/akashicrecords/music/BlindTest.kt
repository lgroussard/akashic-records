package com.akashicrecords.music

import kotlin.random.Random

// Musique › « Blind test »: ten songs of the library to recognise from their first seconds. Same rules on the PC
// (Domain/BlindTest.cs): change both. Pure: unit-tested.

/** A song that may be asked or answered. [id]: its row in the library. */
data class BlindSong(val id: Int, val title: String, val artist: String, val seconds: Double? = null) {
    val artistKey = MusicPicker.artistKey(artist)
    val name = BlindTitle.of(title, artist)

    /** Two files of the same song (live, remaster, clip…) are asked and offered once. */
    val key = artistKey + "|" + name.main

    /** A right answer: the same title, whoever sings it and whatever the version. */
    fun sameTitle(other: BlindSong) = name.matches(other.name)
}

/** A title as it is compared: no capitals, accents, punctuation, brackets, guests nor « Remastered 2011 ». [main]: without
 * its artist nor its version. [parts]: what stands between the dashes, « Artist - Title - Album » is also « Title ». */
data class BlindTitle(val main: String, val parts: List<String>) {
    fun matches(other: BlindTitle) = main.isNotEmpty() && (main == other.main || main in other.parts || other.main in parts)

    companion object {
        // Said about a file, not part of the name.
        private val EXTRA = setOf("official", "officiel", "officielle", "video", "audio", "lyrics", "lyric", "paroles", "hd", "hq", "amv", "720p", "1080p")
        private val VERSION = EXTRA + setOf(
            "remaster", "remastered", "live", "version", "edit", "mix", "remix", "clip", "acoustic", "acoustique", "mono", "stereo",
            "explicit", "bonus", "track", "instrumental", "visualizer", "visualiser", "karaoke", "demo", "ost", "original", "studio",
            "single", "album", "extended", "radio", "music", "only", "nightcore",
        )
        private val BRACKETS = Regex("[(\\[{（【][^)\\]}）】]*([)\\]}）】]|$)")
        private val DASHES = Regex("\\s+[-–—|｜]+\\s+")
        private val GUESTS = Regex("\\s(feat|ft|featuring)[.\\s].*$")

        fun of(title: String, artist: String): BlindTitle {
            val by = MusicPicker.artistKey(artist)
            var raw = MusicPicker.fold(title).replace(BRACKETS, " ").split(DASHES).filter { words(it).isNotEmpty() }
            if (raw.size > 1) raw = raw.filter { by.isEmpty() || MusicPicker.artistKey(it) != by }.ifEmpty { raw }
            val parts = raw.map(::clean)
            if (parts.isEmpty()) return BlindTitle(words(MusicPicker.fold(title)), emptyList())
            val main = parts.filterIndexed { i, p -> i == 0 || p.split(' ').none { it in VERSION } || !p.split(' ').all { w -> w in VERSION || w.all(Char::isDigit) } }
            return BlindTitle(main.joinToString(" "), parts)
        }

        private fun clean(part: String): String {
            val words = words(part.replace(GUESTS, "")).split(' ').toMutableList()
            while (words.size > 1 && words.last() in EXTRA) words.removeAt(words.lastIndex)
            return words.joinToString(" ")
        }

        /** The words of a folded text, punctuation apart (a text without any word: as it is). */
        internal fun words(folded: String): String =
            folded.map { if (it.isLetterOrDigit()) it else ' ' }.joinToString("").split(' ').filter { it.isNotEmpty() }.joinToString(" ").ifEmpty { folded.trim() }
    }
}

object BlindTest {
    const val SONGS_PER_GAME = 10

    /** An artist with fewer songs than this makes no game. */
    const val MIN_ARTIST_SONGS = 4

    /** Seconds heard at each step, and what the title is worth there (the artist alone: half). */
    val STEPS = listOf(1, 2, 4, 8, 15)
    val POINTS = listOf(10, 8, 6, 4, 2)

    /** What a game was drawn from, as written in the results (a mood by its name: its number differs per device). */
    const val LIBRARY = ""
    fun artistSource(artist: String) = "artist:" + MusicPicker.artistKey(artist)
    fun moodSource(mood: String) = "mood:$mood"

    /** The songs that can be asked: with a title, long enough for the last excerpt, each song once. */
    fun pool(songs: List<BlindSong>): List<BlindSong> =
        songs.filter { it.title.isNotBlank() && !(it.seconds != null && it.seconds > 0 && it.seconds < 20) }.distinctBy { it.key }

    /** The whole pool in a random order, those [first] says yes to ahead: the game takes the first ten, the others
     * stand in for a song that cannot be played. */
    fun draw(pool: List<BlindSong>, random: Random = Random.Default, first: (BlindSong) -> Boolean = { true }): List<BlindSong> =
        pool.partition(first).let { (a, b) -> a.shuffled(random) + b.shuffled(random) }

    /** Where the excerpt starts, in seconds: once the song is under way (between a quarter and half of it), or « Mode
     * difficile » anywhere. [spot]: the chance, from 0 to 1. */
    fun startAt(seconds: Double, hard: Boolean, spot: Double): Double {
        val last = (seconds - STEPS.last()).coerceAtLeast(0.0)
        return if (hard) last * spot else minOf(last, seconds * (0.25 + 0.25 * spot))
    }

    /** The titles offered for what is typed (accents, capitals and punctuation do not count): titles beginning with it, then
     * titles with a word beginning with it, then titles holding it, then artists, then title and artist together. Each song once. */
    fun suggest(songs: List<BlindSong>, typed: String, max: Int, skip: (BlindSong) -> Boolean = { false }): List<BlindSong> {
        val q = BlindTitle.words(MusicPicker.fold(typed))
        if (q.isEmpty()) return emptyList()
        val joined = q.replace(" ", "") // « dont stop » finds « Don't Stop »
        val words = q.split(' ')
        fun rank(s: BlindSong): Int {
            val title = BlindTitle.words(MusicPicker.fold(s.title))
            val closed = title.replace(" ", "")
            if (closed.startsWith(joined)) return 0
            if (title.contains(" $q")) return 1
            if (closed.contains(joined)) return 2
            val artist = BlindTitle.words(MusicPicker.fold(s.artist))
            if (artist.contains(q)) return 3
            val both = " $title $artist"
            return if (words.all { both.contains(" $it") }) 4 else 5
        }
        return songs.map { it to rank(it) }.filter { it.second < 5 && !skip(it.first) }
            .sortedWith(compareBy({ it.second }, { MusicPicker.fold(it.first.title) })).map { it.first }
            .distinctBy { it.key }.take(max)
    }

    /** The artists a game can be made of (enough songs in the pool), the most present first; [typed] keeps those holding it. */
    fun artists(pool: List<BlindSong>, typed: String, max: Int): List<Pair<String, Int>> {
        val q = MusicPicker.fold(typed)
        return pool.filter { it.artistKey.isNotEmpty() }.groupBy { it.artistKey }
            .filter { (key, songs) -> songs.size >= MIN_ARTIST_SONGS && key.contains(q) }.entries
            .sortedWith(compareBy({ -it.value.size }, { it.key })).take(max)
            // The spelling without guests (« Léna Orval », not « Léna Orval feat. … »).
            .map { (_, songs) -> songs.map { it.artist.trim() }.minBy { it.length } to songs.size }
    }

    /** The line under the choices. */
    fun poolText(songs: Int): String = when {
        songs == 0 -> "Aucun morceau à faire deviner ici."
        songs < SONGS_PER_GAME -> "${songsText(songs)} : la partie en aura $songs."
        else -> "${songsText(songs)} : la partie en tire $SONGS_PER_GAME au hasard."
    }

    fun pointsText(points: Int) = if (points < 2) "$points point" else "$points points"
    fun songsText(songs: Int) = if (songs == 1) "1 morceau" else "$songs morceaux"
}

/** One answer: null [song] = « Passer ». */
data class BlindGuess(val step: Int, val song: BlindSong?, val goodArtist: Boolean)

/** One song of a game. */
class BlindRound(val song: BlindSong, private val artistCounts: Boolean) {
    private val given = mutableListOf<BlindGuess>()
    private var half = 0

    /** Where in the song its excerpts are taken ([BlindTest.startAt]): the same for the five. */
    val spot = Random.nextDouble()

    val guesses: List<BlindGuess> get() = given

    /** The excerpt being heard (index in [BlindTest.STEPS]). */
    var step = 0
        private set

    /** The step the title was found at. */
    var foundAt: Int? = null
        private set
    var done = false
        private set

    private val titlePoints get() = foundAt?.let { BlindTest.POINTS[it] } ?: 0

    /** Kept once the song is over: the title's points, or half of those of the moment the artist was given. */
    val points get() = if (done) maxOf(half, titlePoints) else 0
    val artistFound get() = half > 0

    fun pass() = answer(null)

    fun answer(guess: BlindSong?) {
        if (done) return
        if (guess?.sameTitle(song) == true) {
            foundAt = step
            done = true
            return
        }
        val artist = artistCounts && guess != null && guess.artistKey.isNotEmpty() && guess.artistKey == song.artistKey
        if (artist && half == 0) half = BlindTest.POINTS[step] / 2
        given += BlindGuess(step, guess, artist)
        if (step == BlindTest.STEPS.lastIndex) done = true else step++
    }

    /** « Trouvé en 4 s : 6 points ». */
    val resultText: String
        get() = when {
            foundAt != null && titlePoints >= half -> "Trouvé en ${BlindTest.STEPS[foundAt!!]} s : ${BlindTest.pointsText(points)}"
            half > 0 -> "Bon artiste : ${BlindTest.pointsText(points)}"
            else -> "Pas trouvé"
        }

    /** The same in the list of the end: « 4 s », « bon artiste », « pas trouvé ». */
    val shortText: String
        get() = when {
            foundAt != null && titlePoints >= half -> "${BlindTest.STEPS[foundAt!!]} s"
            half > 0 -> "bon artiste"
            else -> "pas trouvé"
        }
}

/** A game: the songs of [drawn] ([BlindTest.draw]), one after the other. [artistCounts]: false when every song is by the
 * same artist (naming them is no answer). */
class BlindTestGame(drawn: List<BlindSong>, private val artistCounts: Boolean) {
    private val list = drawn.take(BlindTest.SONGS_PER_GAME).map { BlindRound(it, artistCounts) }.toMutableList()
    private val reserve = ArrayDeque(drawn.drop(BlindTest.SONGS_PER_GAME))

    val rounds: List<BlindRound> get() = list
    var index = 0
        private set
    val current get() = list.getOrNull(index)
    val over get() = index >= list.size
    val score get() = list.sumOf { it.points }
    val maxScore get() = list.size * BlindTest.POINTS[0]

    /** The songs answered: all of them at the end, fewer when stopped. */
    val played get() = list.filter { it.done }

    fun next() { if (current?.done == true) index++ }

    /** The song cannot be played: another takes its place, or the game has one song fewer. */
    fun replace() {
        if (current?.done != false) return
        val other = reserve.removeFirstOrNull()
        if (other != null) list[index] = BlindRound(other, artistCounts) else list.removeAt(index)
    }
}
