package com.akashicrecords.games.vers

import kotlin.random.Random

/** A poem as the game sees it: its plain text (Poem.Text, the words without the formatting). */
/** [key]: its LearnCard ItemKey (the poem's CreatedAt, the same on every device). */
data class VersPoem(val id: Int, val title: String, val text: String, val key: String = "")

/**
 * One question: [lines] = the poem's lines as written (blank ones kept, for the stanzas), [hidden] = the index of
 * the hidden line, [choices] = the real line and up to two decoys from other poems, shuffled.
 */
data class VersQuestion(val poemId: Int, val title: String, val lines: List<String>, val hidden: Int, val choices: List<String>) {
    val answer: String get() = lines[hidden].trim()
}

/**
 * « Vers manquant »: the rules, without any screen (unit-tested in VersRoundTest). Picks the poems of a round
 * (those missed before come back more often), the line to hide, and the decoys.
 *
 * The light spaced repetition: each poem has a miss count (0 to [MAX_MISS], kept in the phone's prefs by poem id);
 * a wrong answer or « Pas encore » raises it, a right one lowers it; a poem's chance to be drawn is 1 + 2 × misses.
 */
class VersRound(private val random: Random = Random.Default) {
    companion object {
        const val ROUND_SIZE = 5
        const val MIN_POEMS = 3
        const val MIN_LINES = 2
        /** A line worth hiding: at least this many letters, and two words. */
        const val MIN_CHARS = 12
        const val MAX_MISS = 3

        fun lines(text: String): List<String> = text.replace("\r\n", "\n").replace('\r', '\n').split('\n')

        private fun norm(s: String) = s.trim().lowercase().replace(Regex("\\s+"), " ")

        /** Indexes of the lines long enough to be meaningful (never a line that only repeats the title). */
        fun usable(poem: VersPoem): List<Int> {
            val title = norm(poem.title)
            return lines(poem.text).withIndex().filter { (_, l) ->
                val t = l.trim()
                t.length >= MIN_CHARS && t.contains(' ') && norm(t) != title
            }.map { it.index }
        }

        /** The poems a round can use: at least [MIN_LINES] usable lines. */
        fun eligible(poems: List<VersPoem>): List<VersPoem> = poems.filter { usable(it).size >= MIN_LINES }

        fun canPlay(poems: List<VersPoem>) = eligible(poems).size >= MIN_POEMS

        fun weight(misses: Int) = 1 + 2 * misses.coerceIn(0, MAX_MISS)

        /** After an answer: right lowers the poem's miss count, wrong (or « Pas encore ») raises it. */
        fun record(misses: Map<Int, Int>, poemId: Int, right: Boolean): Map<Int, Int> {
            val now = misses[poemId] ?: 0
            val next = if (right) now - 1 else now + 1
            return if (next <= 0) misses - poemId else misses + (poemId to next.coerceAtMost(MAX_MISS))
        }

        /** "12:2,40:1" (kept in prefs) to and from the map. Unreadable parts are skipped. */
        fun parseMisses(s: String?): Map<Int, Int> = s.orEmpty().split(',').mapNotNull { part ->
            val (k, v) = part.split(':').takeIf { it.size == 2 } ?: return@mapNotNull null
            val id = k.trim().toIntOrNull() ?: return@mapNotNull null
            val n = v.trim().toIntOrNull()?.coerceIn(0, MAX_MISS) ?: return@mapNotNull null
            if (n > 0) id to n else null
        }.toMap()

        fun formatMisses(m: Map<Int, Int>): String = m.filterValues { it > 0 }.entries.sortedBy { it.key }.joinToString(",") { "${it.key}:${it.value}" }
    }

    /** The poems of a round: up to [ROUND_SIZE] different ones, drawn by weight (misses), in drawing order. */
    fun pickPoems(poems: List<VersPoem>, misses: Map<Int, Int>, count: Int = ROUND_SIZE): List<VersPoem> {
        val pool = eligible(poems).toMutableList()
        val out = ArrayList<VersPoem>()
        while (out.size < count && pool.isNotEmpty()) {
            val total = pool.sumOf { weight(misses[it.id] ?: 0) }
            var r = random.nextInt(total)
            val i = pool.indexOfFirst { p -> r -= weight(misses[p.id] ?: 0); r < 0 }
            out += pool.removeAt(i)
        }
        return out
    }

    /**
     * A question on [poem]: one usable line hidden, and two decoys from [all] the other poems: usable lines of a
     * length close to the real one, different from it, from each other and from every line of [poem].
     * Fewer decoys only when the other poems have none to give.
     */
    fun question(poem: VersPoem, all: List<VersPoem>): VersQuestion {
        val lines = lines(poem.text)
        val hidden = usable(poem).let { it[random.nextInt(it.size)] }
        val answer = lines[hidden].trim()
        val taken = lines.map { norm(it) }.toMutableSet()
        val others = all.filter { it.id != poem.id }
        fun candidates(minChars: Int) = others.flatMap { o -> lines(o.text).map { it.trim() } }
            .filter { it.length >= minChars && it.isNotBlank() }
            .distinctBy { norm(it) }
            .filter { norm(it) !in taken }
        val decoys = ArrayList<String>()
        for (minChars in listOf(MIN_CHARS, 1)) {
            if (decoys.size >= 2) break
            // The closest lengths first; a little randomness among the nearest so the same decoys don't always come back.
            val near = candidates(minChars).filter { norm(it) !in decoys.map(::norm) }
                .shuffled(random).sortedBy { kotlin.math.abs(it.length - answer.length) }
            val pick = near.take(6).shuffled(random)
            for (d in pick) {
                if (decoys.size >= 2) break
                if (decoys.none { norm(it) == norm(d) }) { decoys += d; taken += norm(d) }
            }
        }
        return VersQuestion(poem.id, poem.title, lines, hidden, (decoys + answer).shuffled(random))
    }

    /** A whole round: the poems drawn, a question on each. */
    fun round(poems: List<VersPoem>, misses: Map<Int, Int>): List<VersQuestion> {
        val usable = eligible(poems)
        return pickPoems(usable, misses).map { question(it, poems) }
    }
}
