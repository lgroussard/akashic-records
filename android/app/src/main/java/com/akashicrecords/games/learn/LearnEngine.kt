package com.akashicrecords.games.learn

import com.akashicrecords.data.LearnCard
import java.text.Normalizer
import java.time.LocalDate
import kotlin.random.Random

// ---- The learning games' shared engine (Mots, Cuisine, Mes observations, Vers manquant, the « Défi » widget) ----
//
// Pure Kotlin, no Android (unit-tested in LearnEngineTest). The state of each item lives in the synced LearnCard table
// (one row per Game + ItemKey; ItemKey = the source row's CreatedAt or a built-in key, never a row id).

/** The LearnCard.Game names, the same on every device. */
object LearnGame {
    const val MOTS = "mots"
    const val CUISINE = "cuisine"
    const val OBSERVATIONS = "observations"
    const val VERS = "vers"
}

/**
 * SM-2-style scheduling, reduced to « right » / « wrong » (the games ask, they don't grade 0 to 5):
 * - right: 1 day, then 3 days, then the last interval × Ease; Ease rises a little (up to [MAX_EASE]);
 * - wrong: back to the start, asked again today (it comes back later in the same session), Ease drops (down to
 *   [MIN_EASE]), one more lapse;
 * - right on a card that was not due yet (extra practice): nothing moves but LastSeen, so playing more never pushes
 *   a card far away by luck.
 */
object LearnScheduler {
    const val MIN_EASE = 1.3
    const val MAX_EASE = 3.0
    const val START_EASE = 2.5
    private const val EASE_UP = 0.05
    private const val EASE_DOWN = 0.2
    /** No interval beyond this (a word seen once a year is still seen). */
    const val MAX_INTERVAL = 365.0

    fun day(d: LocalDate): String = d.toString()

    /** Due on [today] or before; a card never answered (Due null) is new, not due. */
    fun isDue(card: LearnCard?, today: LocalDate): Boolean {
        val due = card?.Due ?: return false
        return due <= day(today)
    }

    fun isNew(card: LearnCard?) = card == null || card.Due == null

    /** The card after an answer. [card] null: the item's first answer (a new row is made for [game] + [key]). */
    fun review(card: LearnCard?, game: String, key: String, right: Boolean, today: LocalDate, now: String): LearnCard {
        val c = card ?: LearnCard(Game = game, ItemKey = key, Ease = START_EASE, UpdatedAt = now)
        if (!right) {
            return c.copy(
                Due = day(today), IntervalDays = 0.0, Reps = 0, Lapses = c.Lapses + 1,
                Ease = (c.Ease - EASE_DOWN).coerceAtLeast(MIN_EASE), LastSeen = now, UpdatedAt = now,
            )
        }
        // Practice ahead of time: the schedule stays as it was.
        if (c.Due != null && c.Due > day(today) && c.Reps > 0) return c.copy(LastSeen = now, UpdatedAt = now)
        val reps = c.Reps + 1
        val interval = when (reps) {
            1 -> 1.0
            2 -> 3.0
            else -> (c.IntervalDays.coerceAtLeast(1.0) * c.Ease).coerceAtMost(MAX_INTERVAL)
        }
        return c.copy(
            Due = day(today.plusDays(Math.round(interval).coerceAtLeast(1))), IntervalDays = interval, Reps = reps,
            Ease = (c.Ease + EASE_UP).coerceAtMost(MAX_EASE), LastSeen = now, UpdatedAt = now,
        )
    }

    /** Items introduced on [today]: first answered today (seen today, and at most one answer in their history). */
    fun introducedToday(cards: Collection<LearnCard>, today: LocalDate): Int {
        val d = day(today)
        return cards.count { it.LastSeen?.startsWith(d) == true && it.Reps + it.Lapses <= 1 }
    }

    /**
     * How much an item wants to be asked, 0 to 3 (« Vers manquant » draws its poems with weight 1 + 2 × this):
     * 3 = due and missed before, 2 = due, 1 = new, 0 = not due yet.
     */
    fun urgency(card: LearnCard?, today: LocalDate): Int = when {
        card == null || card.Due == null -> 1
        isDue(card, today) -> if (card.Lapses > 0) 3 else 2
        else -> 0
    }
}

/**
 * Which item to ask next. Due cards first (the most overdue first, a little shuffled), then new items (at most
 * [newPerDay] a day, at random), else nothing: the day's work is done ([extra] then picks the already-seen card due
 * soonest, for someone who wants to keep playing, and the widget; never a new item past the day's limit).
 */
object LearnPicker {
    const val NEW_PER_DAY = 8

    data class Pick(val key: String, val isNew: Boolean, val ahead: Boolean = false)

    fun next(
        keys: List<String>, cards: Map<String, LearnCard>, today: LocalDate,
        recent: Collection<String> = emptyList(), newPerDay: Int = NEW_PER_DAY, extra: Boolean = false,
        random: Random = Random.Default,
    ): Pick? {
        if (keys.isEmpty()) return null
        val avoid = recent.toSet()
        // Never the same item twice in a row, unless it is the only one left.
        fun free(list: List<String>) = list.filter { it !in avoid }.ifEmpty { if (keys.size == 1) list else emptyList() }
        val due = free(keys.filter { LearnScheduler.isDue(cards[it], today) })
        if (due.isNotEmpty()) {
            // The oldest due dates first; among the 3 oldest, one at random (so a long backlog doesn't come in order).
            val sorted = due.shuffled(random).sortedBy { cards[it]?.Due }
            return Pick(sorted.take(3).random(random), isNew = false)
        }
        val fresh = free(keys.filter { LearnScheduler.isNew(cards[it]) })
        if (fresh.isNotEmpty() && LearnScheduler.introducedToday(cards.values, today) < newPerDay) {
            return Pick(fresh.random(random), isNew = true)
        }
        if (!extra) return null
        // Extra practice: only items already seen (new ones come in only within the day's limit, above).
        val seen = keys.filter { !LearnScheduler.isNew(cards[it]) }
        if (seen.isEmpty()) return null
        val ahead = seen.filter { it !in avoid }.ifEmpty { seen }
        val soonest = ahead.shuffled(random).sortedBy { cards[it]?.Due }
        return Pick(soonest.take(3).random(random), isNew = false, ahead = true)
    }

    /**
     * « Mots »: is the next step a dictionary card? Only when few of your own words are left for today ([left] under
     * [low]), every fourth step ([steps] taken so far). Once the day's words are done ([left] 0), none: the game says
     * « C'est tout pour aujourd'hui » first, and they come back only after « Continuer quand même » ([extra]).
     * No words of your own at all ([words] 0): the dictionary is all there is, every step.
     */
    fun dictionaryTurn(words: Int, left: Int, steps: Int, extra: Boolean, low: Int): Boolean =
        words == 0 || (left < low && steps % 4 == 3 && (left > 0 || extra))

    /** What is left for today: due cards and the new items still allowed. */
    fun leftToday(keys: List<String>, cards: Map<String, LearnCard>, today: LocalDate, newPerDay: Int = NEW_PER_DAY): Int {
        val due = keys.count { LearnScheduler.isDue(cards[it], today) }
        val room = (newPerDay - LearnScheduler.introducedToday(cards.values, today)).coerceAtLeast(0)
        return due + minOf(room, keys.count { LearnScheduler.isNew(cards[it]) })
    }
}

/** Accent / case folding, the comparisons of every game (duplicates, decoys, recipe matches). */
object Fold {
    private val marks = Regex("\\p{Mn}+")
    private val spaces = Regex("\\s+")

    fun of(s: String): String =
        Normalizer.normalize(s.lowercase().replace("œ", "oe").replace("æ", "ae"), Normalizer.Form.NFD)
            .replace(marks, "").replace('’', '\'').replace(spaces, " ").trim()

    /** [needle] as a whole word (or words) of [hay], accents and case ignored; an « s » / « x » plural matches too. */
    fun containsWord(hay: String, needle: String): Boolean {
        val n = of(needle)
        if (n.length < 3) return false
        val h = of(hay)
        val re = Regex("(?<![\\p{L}\\d])" + Regex.escape(n) + "(s|x|es)?(?![\\p{L}\\d])")
        return re.containsMatchIn(h)
    }
}

/**
 * Decoys for a three-choice question: [n] answers from [pool] that differ from [answer] and from each other once
 * folded, the closest in length first (a long definition among two short ones would give it away), with a little
 * randomness among the nearest so the same decoys don't always come back.
 */
object Decoys {
    fun pick(answer: String, pool: List<String>, n: Int = 2, random: Random = Random.Default): List<String> {
        val a = Fold.of(answer)
        val seen = HashSet<String>().apply { add(a) }
        val candidates = pool.map { it.trim() }.filter { it.isNotEmpty() }.filter { seen.add(Fold.of(it)) }
        val near = candidates.shuffled(random).sortedBy { kotlin.math.abs(it.length - answer.length) }
        return near.take(maxOf(n * 3, 6)).shuffled(random).take(n)
    }

    /** Same, picking from items of the same [group] first (works of the same category), then any. */
    fun <T> pickGrouped(answer: T, pool: List<T>, n: Int, label: (T) -> String, group: (T) -> Any?, random: Random = Random.Default): List<T> {
        val a = Fold.of(label(answer))
        val others = pool.filter { Fold.of(label(it)) != a }.distinctBy { Fold.of(label(it)) }
        val same = others.filter { group(it) == group(answer) }.shuffled(random)
        val rest = others.filter { group(it) != group(answer) }.shuffled(random)
        return (same + rest).take(n)
    }
}

/**
 * One question, as every screen and the widget show it.
 * [choices]: empty for a recall question (« Voir », then « Je savais » / « Pas encore »).
 * [reveal]: what is shown once answered (the definition, the work and the date…). [link]: an optional « Dans tes
 * recettes : » title and its recipe id.
 */
data class LearnQuestion(
    val game: String,
    val itemKey: String,
    val prompt: String,
    val body: String? = null,
    val choices: List<String> = emptyList(),
    val answer: String,
    val reveal: String? = null,
    val linkTitle: String? = null,
    val linkId: Int? = null,
    /** A picture per choice (covers), same order as [choices]; null = none. */
    val choiceImages: List<String?>? = null,
) {
    val isRecall: Boolean get() = choices.isEmpty()
}
